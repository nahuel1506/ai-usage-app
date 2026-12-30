import assert from 'node:assert/strict';
import { appendFile, mkdtemp, rename, rm, truncate, utimes, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import * as records from './shared/quota-recordings.mjs';

const when = n => new Date(Date.UTC(2026, 11, 1, 0, 0, n)).toISOString();
const readers = { codex: records.readQuotaRecordings, claude: records.readClaudeRecordings,
  antigravity: records.readAntigravityRecordings };

test('la auditoría cubre en una pasada los archivos recientes que el monitor lee por tandas', () => {
  const files = [5, 4, 3, 2, 1].map(mtime => ({ mtime, size: 64 * 1024 * 1024 }));
  const pending = f => f.size;
  assert.equal(records.recentFileCount(files, 1, 2, pending), 2);
  assert.equal(records.recentFileCount(files, 1, 2, pending, true), 4);
  assert.equal(records.recentFileCount(files, 1, 2, undefined, true), 4);
});

async function scratch(t) {
  const dir = await mkdtemp(join(tmpdir(), 'quota-reader-'));
  t.after(() => rm(dir, { force: true, recursive: true }));
  return dir;
}

function sample(provider, n, accountScope = 'mine') {
  return records.quotaReadingFrame(provider, {
    observedAt: when(n), source: { codex: 'codex-app-server', claude: 'claude-statusline', antigravity: 'agy-cli' }[provider],
    windows: [{ pool: provider === 'antigravity' ? 'gemini' : provider,
      minutes: 10080, resetsAt: when(604800), usedPercent: n }],
  }, accountScope);
}

test('la lectura de cada proveedor aísla cuentas y rechaza capturas de otro proveedor en el mismo archivo', async t => {
  const dir = await scratch(t);
  for (const [provider, read] of Object.entries(readers)) {
    const old = sample(provider, 2);
    delete old.provider;
    const mixed = { ...sample(provider, 3), provider: provider === 'codex' ? 'claude' : 'codex' };
    const file = join(dir, provider + '-2026-12.jsonl');
    await writeFile(file, [sample(provider, 1, 'other'), old, mixed, sample(provider, 4)]
      .map(row => JSON.stringify(row)).join('\r\n'));
    const mine = await read(dir, 'mine');
    assert.deepEqual(mine.map(r => r.quota.observedAt), [when(2), when(4)], provider);
    mine[0].quota.windows[0].usedPercent = 99;
    assert.equal((await read(dir, 'mine'))[0].quota.windows[0].usedPercent, 2);
    assert.deepEqual((await read(dir, 'other')).map(r => r.quota.observedAt), [when(1)]);
  }
});

test('reabrir el historial detecta líneas completadas, cambio de mes, truncado y reemplazo', async t => {
  const dir = await scratch(t);
  const nov = join(dir, 'codex-2026-11.jsonl'), dec = join(dir, 'codex-2026-12.jsonl');
  const line = n => JSON.stringify(sample('codex', n));
  const read = async () => (await records.readQuotaRecordings(dir, 'mine')).map(r => r.quota.observedAt);
  await writeFile(nov, line(-1) + '\n');
  const partial = line(2);
  await writeFile(dec, line(1) + '\n' + partial.slice(0, -4));
  assert.deepEqual(await read(), [when(-1), when(1)]);
  await appendFile(dec, partial.slice(-4) + '\n');
  assert.deepEqual(await read(), [when(-1), when(1), when(2)]);
  await truncate(dec);
  assert.deepEqual(await read(), [when(-1)]);
  await writeFile(dec, line(3));
  assert.deepEqual(await read(), [when(-1), when(3)]);
  const replacement = join(dir, 'new');
  await writeFile(replacement, line(4));
  await rename(replacement, dec);
  assert.deepEqual(await read(), [when(-1), when(4)]);
});

test('un monitor abierto puede seguir guardando después de que se trunque una línea', async t => {
  const dir = await scratch(t);
  const write = records.createQuotaRecorder(dir, 'claude', false);
  await write(sample('claude', 1));
  await truncate(records.monthlyRecordingPath(dir, 'claude'), 12);
  await write(sample('claude', 2));
  await write(sample('claude', 2));
  assert.deepEqual((await records.readClaudeRecordings(dir, 'mine')).map(r => r.quota.observedAt), [when(2)]);
});

test('un archivo archivado conserva la primera línea completa justo en el límite de lectura', async t => {
  const dir = await scratch(t);
  const path = join(dir, 'codex-2025-11.jsonl');
  const first = JSON.stringify(sample('codex', 1)) + '\n';
  const last = JSON.stringify(sample('codex', 2)) + '\n';
  const line = JSON.stringify({ type: 'collection-error' }) + '\n';
  const padding = 4 * 1024 * 1024 - Buffer.byteLength(first + last);
  const tail = first + line.repeat(Math.floor(padding / line.length)) + ' '.repeat(padding % line.length) + last;
  await writeFile(path, line + tail);
  const old = new Date(Date.now() - 90 * 86_400_000);
  await utimes(path, old, old);
  const rows = await records.readQuotaRecordings(dir, 'mine');
  assert.deepEqual(rows.map(r => r.quota.observedAt), [when(1), when(2)]);
});

test('las capturas antiguas requieren evidencia actual en cada consulta, las identificadas conservan su consumo', async t => {
  const dir = await scratch(t);
  const legacy = sample('codex', 3);
  delete legacy.accountScope;
  const [window] = legacy.quota.windows;
  legacy.reconciliation = [{ pool: 'codex', minutes: 10080,
    historical: { ...window, source: 'codex-rollout', observedAt: when(2) } }];
  const rows = [sample('codex', 1), legacy, sample('codex', 4, 'other'), sample('codex', 5)];
  await writeFile(join(dir, 'codex-2026-12.jsonl'), rows.map(r => JSON.stringify(r)).join('\n'));
  const read = await records.loadCodexRecordings(dir, 'mine');
  const withEvidence = { snapshots: [{ ...window, time: Date.parse(when(2)), scope: 'same' }] };
  const amounts = history => read(history).map(r => r.usedPercent);
  assert.deepEqual(amounts({ snapshots: [] }), [1, 5]);
  assert.deepEqual(amounts(withEvidence), [1, 3, 5]);
  const previous = read(withEvidence);
  Reflect.set(previous[0], 'usedPercent', 90);
  Reflect.set(read({ snapshots: [] }), 'length', 0);
  assert.deepEqual(amounts({ snapshots: [] }), [1, 5]);
  assert.deepEqual((await records.loadCodexRecordings(dir, 'other'))({ snapshots: [] }).map(r => r.usedPercent), [4]);
  assert.deepEqual((await records.loadCodexRecordings(dir, null))(withEvidence), []);
});

test('Claude conserva las lecturas del mismo historial y vuelve a comprobar identidad, corte y plan', () => {
  const read = records.createClaudeRecordingReader([sample('claude', 1)], Date.parse(when(2)));
  const snapshots = [2, 3].map(n => ({ time: Date.parse(when(n)), usedPercent: n, plan: 'Claude' }));
  const auth = { ok: true, accountUuid: 'account', plan: 'Pro' };
  const points = read(snapshots, auth);
  assert.deepEqual(points.map(p => p.usedPercent), [1, 3]);
  assert.equal(read(snapshots, auth), points);
  const extra = { time: Date.parse(when(4)), usedPercent: 4 };
  const updated = read([...snapshots, extra], auth);
  assert.equal(updated[1], points[1]);
  assert.equal(updated[2].usedPercent, 4);
  assert.equal(read(snapshots, null).length, 1);
  assert.equal(read(snapshots, { ok: true }).length, 1);
  assert.equal(read(snapshots, { ...auth, plan: 'Max' }).at(-1).plan, 'Max');
  assert.equal(points.at(-1).plan, 'Pro');
  assert.equal(read(snapshots.slice(0, 1), auth).length, 1);
});

test('una ventana dañada no oculta el resto del archivo ni las otras ventanas de su captura', async t => {
  const dir = await scratch(t);
  for (const [provider, read] of Object.entries(readers)) {
    const damaged = sample(provider, 1);
    damaged.quota.windows.unshift(null);
    const path = join(dir, provider + '-2026-12.jsonl');
    await writeFile(path, [damaged, sample(provider, 2)].map(row => JSON.stringify(row)).join('\n'));
    const points = provider === 'codex' ? (await records.loadCodexRecordings(dir, 'mine'))({ snapshots: [] })
      : (provider === 'claude' ? records.claudeQuotaPoints : records.antigravityQuotaPoints)(await read(dir, 'mine'));
    assert.deepEqual(points.map(r => r.usedPercent), [1, 2]);
  }
});

test('el límite conserva las lecturas más recientes de la cuenta aunque lleguen fuera de orden', async t => {
  const dir = await scratch(t);
  const path = join(dir, 'codex-2026-12.jsonl');
  const line = n => JSON.stringify({ type: 'sample', accountScope: 'mine',
    quota: { source: 'codex-app-server', observedAt: when(n), windows: [] } }) + '\n';
  await writeFile(path, line(3) + line(1) + line(2).repeat(records.MAX_CAPTURE_COUNT - 1));
  const rows = await records.readQuotaRecordings(dir, 'mine');
  assert.equal(rows.length, records.MAX_CAPTURE_COUNT);
  assert.equal(rows[0].time, Date.parse(when(2)));
  assert.equal(rows.at(-1).time, Date.parse(when(3)));
});
