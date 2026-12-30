import assert from 'node:assert/strict';
import { appendFile, copyFile, mkdir, mkdtemp, rename, rm, utimes, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { zstdCompressSync } from 'node:zlib';
import { recentHistory, summarizeRollout } from './providers/codex/rollouts.mjs';
import { prepareProjectIndex } from './shared/projects.mjs';
import { messageFullText } from './shared/prompt-text.mjs';

const salt = Buffer.alloc(32);
const line = (type, payload) => JSON.stringify({ timestamp: new Date(12000), type, payload }) + '\n';
const header = (id = 'one', creator_account_id = 'me') => line('session_meta', { id, creator_account_id });
const request = (response_id, input_tokens = 23) => line('token_usage_record', {
  turn_id: 'a', response_id, usage: { input_tokens, output_tokens: 8 },
});
const prompt = message => line('event_msg', { type: 'user_message', turn_id: 'a', message });
const tool = call_id => line('response_item', { type: 'function_call', turn_id: 'a', call_id, name: 'test' });
const quota = line('event_msg', { type: 'token_count', rate_limits: {
  limit_id: 'codex', primary: { used_percent: 12, window_minutes: 300, resets_at: 18000 },
} });

async function fixture(t) {
  const home = await mkdtemp(join(tmpdir(), 'codex-rollout-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'sessions');
  await mkdir(dir);
  const workspace = { cache: new Map(), recentCache: new Map(), headerCache: new Map() };
  const read = (account = 'me', key = salt, previews = true) =>
    recentHistory(home, account, key, previews, { ...workspace });
  return { workspace, read, dir, file: join(dir, 'rollout-live.jsonl') };
}

test('Codex con ordinal descarta las copias de contexto sin decodificarlas ni perder eventos del turno', async t => {
  const { file, read } = await fixture(t);
  let ordinal = 0;
  const event = (type, payload) => JSON.stringify({ timestamp: new Date(12000), ordinal: ordinal++, type, payload }) + '\n';
  const extra = 'x'.repeat(1100);
  const rows = [
    header(), event('event_msg', { type: 'task_started', turn_id: 'a' }),
    event('compacted', { replacement_history: [{ type: 'token_usage_record', usage: { input_tokens: 100 } }],
      message: 'ignored-record-' + extra.repeat(2100) }),
    event('response_item', { type: 'message', status: 'completed', id: 'item', role: 'assistant', content: 'ignored-record-' + extra }),
    event('event_msg', { type: 'item_completed', output: 'ignored-record-' + extra }),
    event('response_item', { type: 'custom_tool_call_output', output: 'ignored-record-' + extra }),
    event('response_item', { type: 'message', status: 'completed', id: 'u', role: 'user', content: [{ type: 'input_text', text: 'Primera' }],
      internal_chat_message_metadata_passthrough: { turn_id: 'a', content_item_kinds: ['user.text'] }, extra }),
    event('response_item', { type: 'context', extra, role: 'user',
      content: [{ text: '<path>.agents/skills/planificar/SKILL.md</path>' }],
      internal_chat_message_metadata_passthrough: { turn_id: 'a', content_item_kinds: ['skills.selected_skill_instructions'] } }),
    event('response_item', { type: 'function_call', name: 'read_file', call_id: 's',
      arguments: 'cat .agents/skills/revisar/SKILL.md', extra }),
    event('response_item', { type: 'function_call_output', call_id: 's', output: '---\nname: revisar\n---\n' + extra }),
    event('token_usage_record', { turn_id: 'a', response_id: 'r', usage: { input_tokens: 123 }, extra }),
    event('event_msg', { type: 'token_count', rate_limits: { primary: { used_percent: 12, window_minutes: 300, resets_at: 18000 } }, extra }),
    event('event_msg', { type: 'task_complete', turn_id: 'a', extra }),
  ];
  await writeFile(file, rows.join(''));
  const parse = JSON.parse;
  let decoded = 0;
  const spy = t.mock.method(JSON, 'parse', (text, ...args) => {
    if (text.includes('ignored-record-')) decoded++;
    return parse(text, ...args);
  });
  const actual = await read();
  spy.mock.restore();
  assert.equal(decoded, 0);
  const expected = summarizeRollout([rows[0]], rows, 'me', salt, true);
  assert.deepEqual(actual.turns, expected.turns);
  assert.deepEqual(actual.requests, expected.requests);
  assert.deepEqual(actual.snapshots, expected.snapshots.map(s => ({ ...s, scope: 'same' })));
});

test('Codex conserva el índice de uso en reposo y refresca el catálogo y la selección por separado', async t => {
  const { workspace, read, dir, file } = await fixture(t);
  await writeFile(file, header() + prompt('Primero') + request('r') + quota);
  await writeFile(join(dir, 'rollout-other.jsonl'), header('two') + request('r') + quota);
  const first = await read();
  workspace.projectIndex = prepareProjectIndex({ projects: [], threads: [{ id: 'one', name: 'Título nuevo' }] }, salt);
  workspace.selected = first.sessionCatalog.find(s => s.reference !== first.selectedSession).reference;
  const second = await read('me', Buffer.from(salt));
  assert.equal(second.selectedSession, workspace.selected);
  assert.ok(second.sessionCatalog.some(s => s.nativeTitle === 'Título nuevo'));
  for (const field of ['turns', 'requests', 'snapshots']) assert.equal(second[field], first[field], field);
  assert.equal(second.requests.size, 2);
});

test('al anexar eventos no se mutan las fotos anteriores ni se mezclan copias de un turno', async t => {
  const { read, dir, file } = await fixture(t);
  await writeFile(file, header() + prompt('Fijate') + tool('first') + request('r') + quota);
  const before = await read();
  const copy = join(dir, 'rollout-duplicate.jsonl');
  await writeFile(copy, header() + tool('second') + request('r'));
  const during = await read();
  assert.equal(during.requests.size, 1);
  assert.equal(during.turns.values().next().value.tools.size, 2);
  await rm(copy);
  await appendFile(file, tool('third') + request('s') + quota);
  const after = await read();
  assert.equal(after.turns.values().next().value.tools.size, 2);
  assert.equal(after.requests.size, 2);
  assert.equal(after.snapshots.length, 2);
  assert.equal(before.turns.values().next().value.tools.size, 1);
  assert.equal(before.requests.size, 1);
  assert.equal(before.snapshots.length, 1);
});

test('Codex invalida identificadores, alcance y textos al cambiar la sal, la cuenta o las vistas previas', async t => {
  const { read, file } = await fixture(t);
  await writeFile(file, header() + prompt('Reservado') + request('r') + quota);
  const active = await read();
  const rotated = await read('me', Buffer.alloc(32, 5));
  assert.notEqual(active.requests.keys().next().value, rotated.requests.keys().next().value);
  assert.equal(rotated.turns.values().next().value.session, rotated.selectedSession);
  const hidden = await read('me', salt, false);
  assert.equal(hidden.turns.values().next().value.messages.values().next().value.preview, undefined);
  const other = await read('other');
  assert.equal(other.turns.size, 0);
  assert.equal(other.requests.size, 0);
  assert.equal(other.snapshots.length, 0);
  assert.equal(other.coverage.otherAccountFiles, 1);
});

test('Codex distingue una línea UTF-8 pendiente de una reescritura o un reemplazo', async t => {
  const { file, read } = await fixture(t);
  const msg = Buffer.from(prompt('áéíóú'));
  const split = msg.indexOf('í') + 1;
  await writeFile(file, Buffer.concat([Buffer.from(header() + request('a')), msg.subarray(0, split)]));
  const pending = await read();
  assert.equal(pending.turns.values().next().value.messages, undefined);
  await appendFile(file, msg.subarray(split));
  const complete = await read();
  assert.equal(complete.turns.values().next().value.messages.values().next().value.preview, 'áéíóú');
  await writeFile(file, header() + request('a'));
  assert.equal((await read()).turns.values().next().value.messages, undefined);
  await writeFile(file, header() + request('b', 42));
  const stamp = new Date(Date.now() - 10000);
  await utimes(file, stamp, stamp);
  assert.equal((await read()).requests.values().next().value.usage.input_tokens, 42);
  await writeFile(file, header('two', 'other') + request('b', 42) + quota);
  const rewritten = await read();
  assert.equal(rewritten.requests.size, 0);
  const fresh = file + '.new';
  await writeFile(fresh, header() + request('c'));
  await rename(fresh, file);
  assert.equal((await read()).requests.size, 1);
});

test('las líneas largas y los marcos Zstd conservan los eventos relevantes del lector sin filtros', async t => {
  const { file, read } = await fixture(t);
  const large = 'x'.repeat(900);
  const event = (type, payload) => line(type, { ...payload, extra: large });
  const rows = [header(), event('event_msg', { type: 'task_started', turn_id: 'a' }),
    event('turn_context', { turn_id: 'a', model: 'gpt-demo', effort: 'high' }),
    event('event_msg', { type: 'user_message', id: 'first', message: 'Explicá el cambio' }),
    event('response_item', {
      type: 'message', role: 'user', id: 'second', content: [{ type: 'input_text', text: 'Hola' }],
      internal_chat_message_metadata_passthrough: { turn_id: 'a', content_item_kinds: ['user.text'] },
    }),
    ...['function_call', 'custom_tool_call', 'web_search_call', 'mcp_call'].map(type =>
      event('response_item', { type, name: type, call_id: type })),
    event('response_item', { type: 'function_call', name: 'read_file', call_id: 'skill',
      arguments: 'cat .agents/skills/revisar/SKILL.md' }),
    event('response_item', { type: 'function_call_output', call_id: 'skill', output: '---\nname: revisar\n---' }),
    event('token_usage_record', { turn_id: 'a', response_id: '1', usage: { input_tokens: 7 } }),
    event('event_msg', { type: 'token_count', rate_limits: { primary: { used_percent: 2 } } }),
    event('event_msg', { type: 'task_complete', turn_id: 'a' }),
    // Field order may change. A late discriminator is not proof of an irrelevant event.
    line('event_msg', { padding: large, type: 'task_started', turn_id: 'b' }),
    event('event_msg', { type: 'turn_aborted', turn_id: 'b' })];
  const expected = summarizeRollout([rows[0]], rows, 'me', salt, true);
  for (const turn of expected.turns.values()) turn.messages ??= undefined;
  const body = Buffer.from(rows.join(''));
  const compressed = Buffer.concat([zstdCompressSync(body.subarray(0, 66)), zstdCompressSync(body.subarray(66))]);
  for (const [path, data] of [[file, body], [file + '.zst', compressed]]) {
    await writeFile(path, data);
    const result = await read();
    assert.deepEqual(result.turns, expected.turns);
    assert.deepEqual(result.requests, expected.requests);
    assert.deepEqual(result.snapshots, expected.snapshots.map(row => ({ ...row, scope: 'same' })));
    await rm(path);
  }
});

test('el texto auxiliar y los fragmentos sin finalizar no invalidan el índice de uso', async t => {
  const { file, read } = await fixture(t);
  await writeFile(file, header() + request('x') + quota);
  const before = await read();
  await appendFile(file, line('response_item', { type: 'message', role: 'assistant', content: [] })
    + request('new').trimEnd());
  const partial = await read();
  for (const field of ['turns', 'requests', 'snapshots']) assert.equal(partial[field], before[field], field);
  await appendFile(file, '\n');
  const after = await read();
  assert.equal(after.requests.size, 2);
  assert.equal(before.requests.size, 1);
});

test('un arranque grande conserva mensajes comprimidos y al reabrir un archivo frío actualiza la sesión', async t => {
  const { dir, read, file } = await fixture(t);
  const long = 'Descripción '.repeat(900);
  const padding = line('response_item', { type: 'message', role: 'assistant', content: 'x'.repeat(2 * 1024 * 1024) });
  await writeFile(file, header('cold') + prompt(long) + request('first') + quota + padding);
  await Promise.all(Array.from({ length: 21 }, (_, i) => copyFile(file, join(dir, 'rollout-' + i + '.jsonl'))));
  const earlier = new Date(Date.now() - 300000);
  await utimes(file, earlier, earlier);
  const cold = await read();
  assert.equal(cold.coverage.scannedFiles, 22);
  assert.equal(cold.coverage.skippedFiles, 0);
  assert.equal(cold.requests.size, 1);
  assert.equal(cold.snapshots.length, 22);
  const message = cold.turns.values().next().value.messages.values().next().value;
  assert.equal(messageFullText(message), long.trim());
  assert.equal(message.fullText, undefined);
  await appendFile(file, request('second'));
  const changed = await read();
  assert.equal(changed.requests.size, 2);
  assert.equal(changed.snapshots.length, 22);
  assert.equal(changed.turns.size, 1);
  assert.equal((await read()).requests, changed.requests);
});

test('al continuar un chat largo de Codex solo cambia el turno que recibió actividad', async t => {
  const { file, read } = await fixture(t);
  const live = name => line('response_item', { type: 'function_call', turn_id: 'b', call_id: name, name });
  await writeFile(file, header() + prompt('Inicio') + request('a') + live('first'));
  const before = await read();
  const [closed, active] = before.turns.values();
  await appendFile(file, live('second'));
  const current = await read();
  assert.equal(current.turns.get(closed.key), closed);
  assert.notEqual(current.turns.get(active.key), active);
  assert.equal(current.turns.get(active.key).tools.size, 2);
  assert.equal(active.tools.size, 1);
});

test('una lectura de cuota sin actividad nueva conserva las llamadas pero invalida las mediciones', async t => {
  const { file, read } = await fixture(t);
  await writeFile(file, header() + request('r') + quota);
  const first = await read();
  await appendFile(file, quota);
  const second = await read();
  assert.equal(second.turns, first.turns);
  assert.equal(second.requests, first.requests);
  assert.notEqual(second.snapshots, first.snapshots);
  assert.equal(second.snapshots.length, 2);
  assert.equal(first.snapshots.length, 1);
});

test('un archivo que se reescribe con la misma cabecera y crece no arrastra llamadas anteriores', async t => {
  const { file, read } = await fixture(t);
  const base = header();
  const ignored = line('response_item', { type: 'message', role: 'assistant', content: 'x'.repeat(5000) });
  await writeFile(file, base + request('old') + ignored);
  const previous = await read();
  await writeFile(file, base + request('new') + ignored + request('last'));
  const current = await read();
  assert.equal(current.requests.size, 2);
  assert.ok(!current.requests.has(previous.requests.keys().next().value));
});

test('un hilo sin propietario deja de mostrar sus textos al desaparecer la verificación de Codex', async t => {
  const { file, workspace, read } = await fixture(t);
  await writeFile(file, header('legacy', null) + prompt('Hola') + request('r') + quota);
  workspace.projectIndex = prepareProjectIndex({ projects: [], threads: [{ id: 'legacy' }] }, salt);
  const verified = await read();
  assert.equal(verified.sessionCatalog.length, 1);
  assert.equal(verified.snapshots[0].scope, 'same');
  workspace.projectIndex.threads.delete('legacy');
  const unknown = await read();
  assert.equal(unknown.sessionCatalog.length, 0);
  assert.equal(unknown.snapshots[0].scope, 'unverified');
  assert.equal(unknown.turns.values().next().value.messages.values().next().value.preview, undefined);
  assert.equal(verified.turns.values().next().value.messages.values().next().value.preview, 'Hola');
});

test('el índice vacío también se invalida entre cuentas aunque se conserve el espacio de trabajo', async t => {
  const { read } = await fixture(t);
  const first = await read();
  assert.equal((await read()).requests, first.requests);
  assert.notEqual((await read('other')).requests, first.requests);
});
