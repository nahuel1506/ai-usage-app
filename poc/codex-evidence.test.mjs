import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rm, writeFile, appendFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { requestSummary } from './analytics/report.mjs';
import { windowsFrom } from './providers/codex/app-server.mjs';
import { recentHistory, summarizeRollout } from './providers/codex/rollouts.mjs';

const salt = Buffer.alloc(32);
const line = (second, type, payload) => JSON.stringify({ timestamp: new Date(second * 1000), type, payload });
const meta = line(0, 'session_meta', { id: 'thread', creator_account_id: 'account' });
const start = (second, turn_id) => line(second, 'event_msg', { type: 'task_started', turn_id });
const usage = n => ({ input_tokens: 7 * n, cached_input_tokens: 4 * n, output_tokens: 3 * n,
  reasoning_output_tokens: n, total_tokens: 10 * n });
const counter = (second, total, last = usage(1)) => line(second, 'event_msg', {
  type: 'token_count', info: { total_token_usage: usage(total), last_token_usage: last },
  rate_limits: { limit_id: 'codex', primary: { used_percent: second, window_minutes: 300, resets_at: 18000 } },
});
const native = (second, turn_id) => line(second, 'token_usage_record', {
  turn_id, response_id: 'response', usage: usage(1), model: 'gpt-native',
});
const parse = rows => summarizeRollout([meta], rows, 'account', salt);

test('Codex recupera solo incrementos comprobables del contador antiguo y conserva las lecturas de cuota repetidas', () => {
  const result = parse([
    start(1, 'old'), line(2, 'turn_context', { turn_id: 'old', model: 'gpt-old', effort: 'high' }),
    counter(3, 1), counter(4, 1), counter(5, 2),
    line(6, 'event_msg', { type: 'task_complete', turn_id: 'old' }), counter(7, 3),
    start(8, 'modern'), native(9, 'modern'), counter(10, 4),
  ]);
  const summary = requestSummary(result, 0, 11000).sameAccount;
  assert.deepEqual(summary.observedCounts, usage(3));
  assert.deepEqual([...result.requests.values()].map(r => [r.time, r.model, r.effort]), [
    [3000, 'gpt-old', 'high'], [5000, 'gpt-old', 'high'], [9000, 'gpt-native', undefined],
  ]);
  assert.deepEqual(result.snapshots.map(s => s.usedPercent), [3, 4, 5, 7, 10]);
});

test('Codex no inventa llamadas al truncar el contador, llenar el contexto o cambiar de segmento', () => {
  const result = parse([
    start(1, 'a'), counter(2, 8), counter(3, 10), counter(4, 11, { ...usage(1), cached_input_tokens: 2 }),
    counter(5, 12, { total_tokens: 10, input_tokens: 0, output_tokens: 0 }),
    counter(6, 1), counter(7, 2),
  ]);
  assert.deepEqual([...result.requests.values()].map(r => r.time), [7000]);
  assert.equal(result.snapshots.length, 6);
});

test('el mismo acumulado puede volver a alcanzarse después de un reinicio del hilo', () => {
  const result = parse([start(1, 'a'), counter(2, 1), counter(3, 2), counter(4, 1), counter(5, 2)]);
  assert.deepEqual([...result.requests.values()].map(r => r.time), [2000, 3000, 5000]);
});

test('una respuesta con identidad incompleta no se interpreta como llamada del formato antiguo', () => {
  for (const partial of [{ turn_id: 'a' }, { response_id: 'r' }]) {
    const result = parse([
      start(1, 'a'), line(2, 'token_usage_record', { ...partial, usage: usage(1) }), counter(3, 1),
    ]);
    assert.equal(result.omittedRequests, 1);
    assert.equal(result.requests.size, 0);
  }
});

test('los contadores sin inicio explícito siguen el contexto actual del hilo y respetan la cuenta verificada', () => {
  const header = line(0, 'session_meta', { id: 'legacy' });
  const rows = [line(1, 'turn_context', { turn_id: 'a', model: 'gpt-a' }), counter(2, 1),
    line(3, 'turn_context', { turn_id: 'b', model: 'gpt-b' }), counter(4, 2)];
  const unverified = summarizeRollout([header], rows, 'account', salt);
  assert.equal(requestSummary(unverified, 0, 5000).sameAccount.observedRequests, 0);
  const verified = summarizeRollout([header], rows, 'account', salt, false, new Set(['legacy']));
  assert.deepEqual([...verified.requests.values()].map(r => [r.model, r.scope]), [['gpt-a', 'same'], ['gpt-b', 'same']]);
});

test('la cuota de Codex del formato antiguo conserva el grupo predeterminado sin confundir alias', () => {
  const primary = { used_percent: 13.5, window_minutes: 300, resets_at: 8000 };
  const snapshot = (s, limit) => line(s, 'event_msg', { type: 'token_count', rate_limits: { primary, ...limit } });
  const history = parse([snapshot(1, {}), snapshot(2, { limit_name: 'unknown' }), snapshot(3, { limit_id: 'other' })]);
  assert.deepEqual(history.snapshots.map(r => [r.time, r.pool]), [[1000, 'codex'], [3000, 'other']]);
  assert.equal(windowsFrom({ rateLimits: { primary } })[0].pool, 'codex');
  assert.deepEqual(windowsFrom({ rateLimits: { primary }, rateLimitsByLimitId: { other: { primary } } })
    .map(row => row.pool), ['other']);
});

test('una respuesta explícita reemplaza el contador del turno al crecer el archivo o duplicarse en el archivo histórico', async t => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-counters-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const sessions = join(home, 'sessions');
  const archived = join(home, 'archived_sessions');
  await mkdir(sessions);
  await mkdir(archived);
  const initial = [meta, start(1, 'a'), counter(2, 1)].join('\n') + '\n';
  const current = join(sessions, 'rollout-test.jsonl');
  await writeFile(current, initial);
  const workspace = { cache: new Map(), recentCache: new Map() };
  const read = () => recentHistory(home, 'account', salt, false, workspace);
  assert.deepEqual([...(await read()).requests.values()].map(r => r.time), [2000]);
  await appendFile(current, native(3, 'a') + '\n');
  assert.deepEqual([...(await read()).requests.values()].map(r => r.time), [3000]);
  await writeFile(join(archived, 'rollout-copy.jsonl'), initial);
  assert.deepEqual([...(await read()).requests.values()].map(r => r.time), [3000]);
});

test('Codex conserva la ventana semanal ausente en la vista por grupo sin duplicar la ventana corta', () => {
  const primary = { windowDurationMins: 300, usedPercent: 2, resetsAt: 1000 };
  const secondary = { windowDurationMins: 10080, usedPercent: 20, resetsAt: 8000 };
  const result = windowsFrom({
    rateLimits: { limitId: 'codex', primary, secondary },
    rateLimitsByLimitId: { codex: { primary: { ...primary, usedPercent: 3 } }, other: { primary } },
  });
  assert.deepEqual(result.map(r => [r.pool, r.minutes, r.usedPercent]), [
    ['codex', 300, 3], ['codex', 10080, 20], ['other', 300, 2],
  ]);
});
