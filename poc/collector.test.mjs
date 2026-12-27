import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { mkdtemp, readFile, readdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { PassThrough } from 'node:stream';
import test from 'node:test';
import { promisify } from 'node:util';
import { runCollector } from './shared/collector.mjs';
import { MonitorStream } from './shared/monitor-stream.mjs';
import { quotaBuckets } from './shared/quota-pool.mjs';
import { quotaReadingFrame } from './shared/quota-recordings.mjs';

const run = promisify(execFile);

test('los tres CLI conservan sus banderas, intervalos y validación antes de consultar una cuenta', async () => {
  for (const [provider, flag, min] of [['codex', 'codex', 30], ['antigravity', 'agy', 5], ['claude', 'claude', 5]]) {
    const invoke = (...args) => run(process.execPath, [`poc/${provider}-poc.mjs`, ...args]);
    const { stdout } = await invoke('--help');
    assert.ok(stdout.includes('--' + flag + ' RUTA_ABSOLUTA'));
    await assert.rejects(invoke('--interval', String(min - 1)), new RegExp('--interval admite de ' + min));
    await assert.rejects(invoke('--' + flag, 'relative'), /requiere una ruta absoluta/);
  }
  await assert.rejects(run(process.execPath, ['poc/codex-poc.mjs', '--samples', '1']), /--samples requiere --watch/);
});

const session = '1234567890abcdef';
const prompt = 'Mensaje local reservado';
function history(selectedSession, partial = false) {
  const now = Date.now() - 10_000;
  return {
    selectedSession, projects: [], snapshots: [], sessionCatalog: [{ reference: session, partial }],
    turns: new Map([['a', {
      key: 'a', scope: 'same', session, composer: true, first: now, last: now + 2000,
      started: now, ended: now + 2000, models: ['gpt-6.3-astra'], efforts: ['persistent'],
      messages: new Map([[1, { time: now, preview: prompt }]]),
    }]]),
    requests: new Map([[1, {
      scope: 'same', time: now + 1000, turn: 'a', usage: { input_tokens: 11, output_tokens: 5 },
    }]]),
  };
}

function quota(provider, pool, scope) {
  const now = Date.now();
  const window = { pool, minutes: 10080, usedPercent: 12, resetsAt: new Date(now + 86400000).toISOString() };
  const frame = quotaReadingFrame(provider, { observedAt: new Date(now).toISOString(), windows: [window] }, scope);
  return { frame, livePoints: [{ ...window, scope: 'same', time: now, source: 'test' }] };
}

async function fixture(t, provider, afterMessage) {
  const dir = await mkdtemp(join(tmpdir(), 'ql-monitor-'));
  const commands = new PassThrough();
  t.after(async () => {
    commands.destroy();
    await rm(dir, { recursive: true, force: true });
  });
  const frames = [];
  const stream = new MonitorStream(line => {
    const message = JSON.parse(line);
    frames.push(message);
    afterMessage?.(message, commands);
  });
  const options = {
    provider, recordingsFolder: dir, watch: true, samples: 2, intervalMs: 60_000,
    sessionView: true, details: true, hours: 24,
  };
  const services = { stream, commands, pricingSync: { async maybeRefresh() {} } };
  return { options, services, frames, dir };
}

test('una lectura sobrevive a un fallo de historial y se descarta al cambiar de cuenta',
  { timeout: 4000 }, async t => {
    const { options, services } = await fixture(t, 'codex', (message, commands) => {
      if (message.type === 'analysis-error' || message.type === 'analytics') commands.write('sample\n');
    });
    options.samples = 3;
    const errors = t.mock.method(console, 'error', () => {});
    const seen = [];
    services.stream.publishChats = (_, { prepared }) => {
      seen.push(prepared.series.get(10080).map(row => row.usedPercent));
    };
    let sample = 0;
    await runCollector(options, {
      workspace: {}, recordedPoints: () => [],
      readHistory() {
        if (sample === 1) throw new Error('historial temporalmente inaccesible');
        return history(session);
      },
      async collect({ begin, readHistory }) {
        const scope = ++sample < 3 ? 'a' : 'b';
        const { frame, livePoints } = quota('codex', 'codex', scope);
        livePoints[0].time -= (4 - sample) * 60_000;
        livePoints[0].usedPercent = sample;
        begin(frame, livePoints, scope);
        return readHistory();
      },
    }, services);
    assert.deepEqual(errors.mock.calls.map(call => call.arguments[0]), ['historial temporalmente inaccesible']);
    assert.deepEqual(seen, [[1, 2], [3]]);
  });

for (const [provider, pool] of [['codex', 'codex'], ['claude', 'claude'], ['antigravity', 'gemini']]) {
  test(`${provider} publica el detalle de una selección sin volver a consultar cuota ni guardar el mensaje`,
    { timeout: 4000 }, async t => {
      const { options, services, frames, dir } = await fixture(t, provider, (message, commands) => {
        if (message.type === 'analytics' && message.revision === 1) commands.write('session ' + session + ' 7\n');
        if (message.type === 'interaction-index' && message.payload.selectionId === '7' && message.revision === 1) {
          commands.write('turn a 9 1\n');
          commands.write('sample\n');
        }
      });
      const workspace = { selected: null };
      let reads = 0;
      let samples = 0;
      await runCollector(options, {
        workspace, quotaOptions: provider === 'codex' ? undefined : quotaBuckets(provider, [pool]),
        recordedPoints: () => [],
        readHistory() { reads++; return history(workspace.selected); },
        async collect({ begin, readHistory }) {
          samples++;
          const { frame, livePoints } = quota(provider, pool, 'scope');
          begin(frame, livePoints);
          return readHistory();
        },
      }, services);
      assert.equal(samples, 2);
      assert.equal(reads, 2);
      assert.deepEqual(frames.map(f => f.type), [
        'sample', 'interaction-index', 'analytics', 'interaction-index', 'turn-detail',
        'sample', 'interaction-index', 'analytics',
      ]);
      assert.equal(frames[3].payload.selectedSession, session);
      assert.equal(frames[4].payload.turn.promptPreview, prompt);
      assert.equal(frames[4].revision, 1);
      assert.equal(frames.at(-1).revision, 2);
      const lines = (await Promise.all((await readdir(dir)).map(file => readFile(join(dir, file), 'utf8')))).join('');
      assert.ok(!lines.includes(prompt));
      const saved = lines.trim().split('\n').map(JSON.parse);
      assert.equal(saved.length, 2);
      for (const row of saved) {
        assert.equal(row.tokenRecords.sameAccount.tokensObserved, 16);
        assert.ok(!('analytics' in row || 'interactionDetails' in row));
      }
    });
}

test('un chat parcial se vuelve a leer y un cambio de cuenta descarta el detalle anterior',
  { timeout: 4000 }, async t => {
    const { options, services, frames } = await fixture(t, 'codex', (message, commands) => {
      if (message.type === 'analytics' && message.revision === 1) commands.write('session ' + session + ' 11\n');
      if (message.type === 'interaction-index' && message.payload.selectionId === '11' && message.revision === 1)
        commands.write('sample\n');
      if (message.type === 'sample' && message.revision === 2) commands.write('turn a 12 1\n');
    });
    const workspace = { selected: null };
    let reads = 0;
    let samples = 0;
    await runCollector(options, {
      workspace, recordedPoints: () => [],
      readHistory() { return history(workspace.selected, ++reads === 1); },
      async collect({ begin, readHistory }) {
        const { frame, livePoints } = quota('codex', 'codex', 'account' + ++samples);
        begin(frame, livePoints);
        return readHistory();
      },
    }, services);
    assert.equal(reads, 3);
    assert.equal(samples, 2);
    assert.equal(frames.find(row => row.type === 'turn-detail').payload.turn, null);
  });
