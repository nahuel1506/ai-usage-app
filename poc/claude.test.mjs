import test from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';
import { execFile } from 'node:child_process';
import { appendFile, mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { promisify } from 'node:util';

import {
  discoverClaudeModels,
  parseClaudeAuthStatus,
  parseClaudeRateLimits,
  readClaudeAuthStatus,
  readClaudeModels,
  readClaudeStatusLineQuota,
  STATUSLINE_QUOTA_FILENAME,
} from './providers/claude/cli.mjs';
import { recentClaudeHistory } from './providers/claude/sessions.mjs';
import { priceRequest } from './analytics/pricing.mjs';
import { priceBenchmarkTokens } from './analytics/benchmark-value.mjs';
import { analyticsSummary, interactionDetail, prepareQuotaReport } from './analytics/report.mjs';
import { claudeQuotaPoints } from './shared/quota-recordings.mjs';

const execFileAsync = promisify(execFile);

test('Claude conserva párrafos y bloques largos de usuario en la ficha sin intercalar resultados de herramientas', async t => {
  const home = await mkdtemp(join(tmpdir(), 'claude-skill-turn-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'projects', 'demo');
  await mkdir(dir, { recursive: true });
  const body = 'Primera línea\n\nSegunda línea';
  const end = 'b'.repeat(12000) + ' final';
  const row = { type: 'user', timestamp: new Date(1234567890000).toISOString(), sessionId: 'demo', uuid: 'q',
    message: {role: 'user', content: [{ type: 'text', text: body }, { type: 'tool_result', content: 'privado' }, { type: 'text', text: end }] } };
  await writeFile(join(dir, 'a.jsonl'), JSON.stringify(row) + '\n');
  const history = await recentClaudeHistory(home, randomBytes(32), true);
  const prepared = prepareQuotaReport(history, Date.now(), 'claude', []);
  const detail = interactionDetail(history, prepared, 'claude', history.turns.keys().next().value);
  assert.equal(detail.promptFullText.length, body.length + 2 + end.length);
  assert.equal(detail.promptFullText, body + '\n\n' + end);
});

test('Claude reconoce Skill y Read confirmados aunque llegue la respuesta más tarde, sin guardar argumentos', async t => {
  const home = await mkdtemp(join(tmpdir(), 'claude-skill-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'projects', 'demo');
  await mkdir(dir, { recursive: true });
  const file = join(dir, 'a.jsonl');
  const workspace = { fileCache: new Map() };
  const salt = randomBytes(32);
  let seq = 0;
  const row = (type, content, extra = {}) => JSON.stringify({
    type, sessionId: 'a', uuid: 'row-' + ++seq, cwd: '/demo',
    timestamp: new Date(1795000000000 + seq * 1000).toISOString(),
    message: { role: type, content }, ...extra,
  }) + '\n';
  const use = (id, skill) => ({ type: 'tool_use', name: 'Skill', id, input: { skill, args: 'private' } });
  const result = (id, is_error = false) => ({ type: 'tool_result', tool_use_id: id, is_error, content: 'private' });
  const call = use('s1', 'pruebas-primero');
  await writeFile(file, row('user', '/pruebas-primero') +
    row('assistant', [call, use('s2', 'fallida'), use('s3', '../inválida'), use('s4', 'sin-respuesta'),
      { type: 'tool_use', name: 'Read', id: 'r1', input: { file_path: '/home/me/.claude/skills/revisar-codigo/SKILL.md' } },
      { type: 'tool_use', name: 'Read', id: 'r2', input: { file_path: '/home/me/.claude/skills/ausente/SKILL.md' } },
    ]) + row('assistant', [call]));
  const before = await recentClaudeHistory(home, salt, false, workspace);
  assert.equal([...before.turns.values()][0].skills, undefined);
  await appendFile(file, row('user', '¿Qué hace revisar-codigo?') +
    row('user', [result('s1'), result('s2', true), result('s3'), result('r1'), result('r2', true)]) +
    row('user', [result('s1')]));
  for (const previews of [false, true]) {
    const history = await recentClaudeHistory(home, salt, previews, workspace);
    const [a, b] = history.turns.values();
    assert.equal(history.turns.size, 2);
    assert.deepEqual(a.skills?.map(s => [s.name, s.origin, s.evidence]), [
      ['pruebas-primero', 'manual', 'invoked'], ['revisar-codigo', 'agent', 'read'],
    ]);
    assert.equal(b.skills, undefined);
    assert.doesNotMatch(JSON.stringify(a.skills), /private|home|SKILL\.md/);
  }
});

test('un comando de Claude solo cuenta si hay una carga de la misma skill', async t => {
  const home = await mkdtemp(join(tmpdir(), 'claude-slash-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'projects', 'demo');
  await mkdir(dir, { recursive: true });
  const lines = [
    ['<command-message>implementar</command-message>\n<command-name>/implementar</command-name>', false],
    [[{type: 'text', text: 'Base directory for this skill: /home/me/.claude/skills/implementar\n\ncontenido privado'}], true],
    ['<command-name>/deploy</command-name>', false],
    ['Base directory for this skill: /home/me/.claude/skills/otra', true],
    ['¿Cómo uso /implementar?', false],
  ];
  await writeFile(join(dir, 'b.jsonl'), lines.map(([content, isMeta], i) => JSON.stringify({
    type: 'user', isMeta, message: { content }, timestamp: new Date(1795000000000 + i * 1000).toISOString(),
  })).join('\n'));
  const history = await recentClaudeHistory(home, randomBytes(32), true);
  const [a, b, c] = history.turns.values();
  assert.equal(history.turns.size, 3);
  assert.deepEqual(a.skills, [{ name: 'implementar', time: 1795000001000, origin: 'manual', evidence: 'injected' }]);
  assert.equal(b.skills, undefined);
  assert.equal(c.skills, undefined);
});

test('parseClaudeAuthStatus extrae estado de sesión, plan y configDirectory sin leer credenciales', () => {
  const parsed = parseClaudeAuthStatus(JSON.stringify({
    loggedIn: true,
    subscriptionType: 'max_5x',
    configDirectory: 'C:\\Users\\demo\\.claude',
    accountId: 'acct_123',
  }));
  assert.equal(parsed.loggedIn, true);
  assert.equal(parsed.plan, 'max5x');
  assert.equal(parsed.configDirectory, 'C:\\Users\\demo\\.claude');
  assert.equal(parsed.accountId, 'claude:acct_123');

  const loggedOut = parseClaudeAuthStatus('{"loggedIn":false}');
  assert.equal(loggedOut.loggedIn, false);
});

test('parseClaudeRateLimits y readClaudeStatusLineQuota leen ventanas 5 h y semanal del statusLine oficial', async () => {
  const future5h = Math.floor((Date.now() + 3 * 3600 * 1000) / 1000);
  const future7d = Math.floor((Date.now() + 4 * 86400 * 1000) / 1000);
  const sample = parseClaudeRateLimits({
    rate_limits: {
      five_hour: { used_percentage: 27.5, resets_at: future5h },
      seven_day: { used_percentage: 42.0, resets_at: future7d },
    },
  }, 'pro');
  assert.equal(sample.source, 'claude-statusline');
  assert.equal(sample.plan, 'pro');
  assert.equal(sample.windows.length, 2);
  assert.equal(sample.windows[0].pool, 'claude');
  assert.equal(sample.windows[0].minutes, 300);
  assert.equal(sample.windows[0].usedPercent, 27.5);
  assert.equal(sample.windows[1].minutes, 10080);
  assert.equal(sample.windows[1].usedPercent, 42.0);

  const dir = await mkdtemp(join(tmpdir(), 'claude-sl-'));
  try {
    await writeFile(join(dir, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
      source: 'claude-statusline',
      observedAt: new Date().toISOString(),
      rate_limits: {
        five_hour: { used_percentage: 15, resets_at: future5h },
      },
    }));
    const read = await readClaudeStatusLineQuota(dir, 'max');
    assert.ok(read);
    assert.equal(read.windows.length, 1);
    assert.equal(read.windows[0].usedPercent, 15);
  } finally {
    await rm(dir, { recursive: true, force: true });
  }
});

async function claudeFixture(t) {
  const home = await mkdtemp(join(tmpdir(), 'claude-quota-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'projects', 'demo');
  await mkdir(dir, { recursive: true });
  const win = process.platform === 'win32';
  const cli = join(home, win ? 'claude.cmd' : 'claude');
  async function login(accountId) {
    const auth = JSON.stringify({ loggedIn: true, authMethod: 'claude.ai', subscriptionType: 'pro', accountId });
    await writeFile(cli, win ? '@echo off\r\necho ' + auth + '\r\n' : "#!/bin/sh\necho '" + auth + "'\n", { mode: 0o700 });
  }
  await login('demo');
  async function run(...args) {
    const { stdout } = await execFileAsync(process.execPath,
      ['poc/claude-poc.mjs', '--json', '--home', home, '--claude', cli, ...args], {
        windowsHide: true, timeout: 15000,
        env: { ...process.env, QUOTALAB_DATA_DIR: home, QUOTALAB_PRICING_URL: 'disabled:' },
      });
    return JSON.parse(stdout.split('\n')[0]);
  }
  return { home, dir, login, run };
}

test('Claude elige la última captura válida entre statusLine y los chats sin mezclar fechas', async t => {
  const { home, dir, run } = await claudeFixture(t);
  const collect = async () => (await run()).quota;
  const now = Date.now();
  const iso = offset => new Date(now + offset).toISOString();
  const short = { used_percentage: 20, resets_at: iso(3600000) };
  const week = { used_percentage: 42, resets_at: iso(86400000) };
  const bridge = offset => writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: iso(offset), rate_limits: { seven_day: { ...week, used_percentage: 11 } },
  }));
  const file = join(dir, 'chat.jsonl');
  const event = (offset, rate_limits) => JSON.stringify({ timestamp: iso(offset), rate_limits }) + '\n';
  await writeFile(file, event(-10000, { five_hour: short, seven_day: week }));
  await bridge(-600000);
  const latest = await collect();
  assert.equal(latest.source, 'claude-jsonl');
  assert.equal(latest.observedAt, iso(-10000));
  assert.deepEqual(latest.windows.map(w => w.usedPercent), [20, 42]);
  await bridge(-10000);
  assert.equal((await collect()).source, 'claude-statusline');
  await appendFile(file, event(-2000, { five_hour: { used_percentage: 7 } }));
  assert.equal((await collect()).source, 'claude-statusline');
  await appendFile(file, event(-1000, { five_hour: short }));
  const next = await collect();
  assert.equal(next.observedAt, iso(-1000));
  assert.deepEqual(next.windows.map(w => w.minutes), [300]);
  await bridge(0);
  assert.equal((await collect()).windows[0].usedPercent, 11);
});

test('Claude no reasigna una captura de otra cuenta al cambiar de sesión', async t => {
  const { home, login, run } = await claudeFixture(t);
  const now = Date.now();
  const capture = offset => writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: new Date(now + offset).toISOString(),
    rate_limits: { five_hour: { used_percentage: 31, resets_at: (now + 3600000) / 1000 } },
  }));
  const monitor = () => run('--desktop-stream', '--watch', '--samples', '1', '--details', '--session-view');
  await capture(-5000);
  const first = await monitor();
  assert.equal(first.type, 'sample');
  assert.equal((await monitor()).quota.observedAt, first.quota.observedAt);
  await login('second');
  const waiting = await monitor();
  assert.notEqual(waiting.accountScope, first.accountScope);
  assert.equal(waiting.type, 'collection-error');
  assert.equal(waiting.reason, 'claude-statusline-required');
  assert.equal((await run('--quota-only')).type, 'collection-error');
  await capture(-2000);
  assert.equal((await monitor()).quota.windows[0].usedPercent, 31);
});

test('Sin identidad de Claude se puede ver la captura local pero no atribuirla a una cuenta', async t => {
  const { home, login, run } = await claudeFixture(t);
  await login(null);
  await writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: new Date().toISOString(),
    rate_limits: { seven_day: { used_percentage: 12, resets_at: (Date.now() + 86400000) / 1000 } },
  }));
  const frame = await run();
  assert.equal(frame.quota.windows[0].usedPercent, 12);
  assert.equal(frame.accountComparable, false);
});

test('La cuota de Claude conserva el historial y descarta fechas inválidas, futuras o reiniciadas para el saldo', async t => {
  const home = await mkdtemp(join(tmpdir(), 'claude-quota-time-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const now = Math.floor(Date.now() / 1000);
  const window = resets_at => ({ five_hour: { used_percentage: 26, resets_at } });
  for (const [observedAt, reset] of [[undefined, now + 500], ['fecha inválida', now + 500],
    [now + 600, now + 1000], [now - 90, now - 10], [now - 90, 1e20]]) {
    await writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({ observedAt, rate_limits: window(reset) }));
    assert.equal(await readClaudeStatusLineQuota(home), null);
  }
  const dir = join(home, 'projects', 'demo');
  await mkdir(dir, { recursive: true });
  const events = [
    { timestamp: now - 600, rate_limits: window(now - 300) },
    { timestamp: now - 10, rateLimits: window(now + 1800) },
    { rate_limits: window(now + 3600) },
    { timestamp: now + 600, rate_limits: window(now + 3600) },
    { timestamp: now - 1, rate_limits: window(1e20) },
  ];
  await writeFile(join(dir, 'demo.jsonl'), events.map(e => JSON.stringify(e)).join('\n') + '\n');
  const history = await recentClaudeHistory(home, randomBytes(32), false);
  assert.equal(history.coverage.scannedFiles, 1);
  assert.equal(Date.parse(history.sessionCatalog[0].updatedAt), (now - 1) * 1000);
  assert.deepEqual(history.snapshots.map(s => s.time), [(now - 600) * 1000, (now - 10) * 1000]);
});

test('Claude revalida la carpeta raíz al borrar y restaurar, sin tocar el JSONL en caché', async t => {
  const home = await mkdtemp(join(tmpdir(), 'claude-folder-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const folder = join(home, 'App Mixta');
  const dir = join(home, 'projects', folder.replace(/[^a-z0-9]/gi, '-'));
  await mkdir(dir, { recursive: true });
  await mkdir(folder);
  await writeFile(join(dir, 'chat.jsonl'), JSON.stringify({
    type: 'user', sessionId: 'chat', uuid: 'turn-1', cwd: join(folder, 'subcarpeta-borrada'),
    timestamp: '2026-11-24T11:00:00Z', message: { role: 'user', content: 'consulta' },
  }) + '\n');
  const salt = randomBytes(32);
  const workspace = { fileCache: new Map() };
  const read = () => recentClaudeHistory(home, salt, false, workspace);
  const first = await read();
  assert.equal(first.projects[0].folderMissing, undefined);
  await rm(folder, { recursive: true });
  const dormant = await read();
  assert.equal(dormant.projects[0].folderMissing, true);
  assert.equal(dormant.sessionCatalog[0].projectReference, first.projects[0].reference);
  assert.equal(dormant.turns, first.turns);
  assert.doesNotMatch(JSON.stringify(dormant), /claude-folder-/);
  await mkdir(folder);
  assert.deepEqual((await read()).projects, first.projects);
  assert.equal(dormant.projects[0].folderMissing, true);
});

test('Claude actualiza la carpeta al reanudar y elimina proyectos fantasma de copias antiguas', async t => {
  const root = await mkdtemp(join(tmpdir(), 'claude-move-'));
  t.after(() => rm(root, { recursive: true, force: true }));
  const salt = randomBytes(32);
  const workspace = { fileCache: new Map() };
  const read = () => recentClaudeHistory(root, salt, true, workspace);
  const record = (cwd, n) => JSON.stringify({
    type: 'user', sessionId: 'resumed', uuid: 'turn-' + n, cwd,
    timestamp: new Date(1730000000000 + n * 1000).toISOString(),
    message: { role: 'user', content: 'consulta' },
  }) + '\n';
  const dir = join(root, 'projects', 'C--old');
  await mkdir(dir, { recursive: true });
  const file = join(dir, 'resumed.jsonl');
  await writeFile(file, record('C:/old', 1));
  const before = await read();
  await appendFile(file, record('D:/new', 3) + record('C:/old', 2));
  const moved = await read();
  assert.equal(moved.sessionCatalog[0].reference, before.sessionCatalog[0].reference);
  assert.deepEqual(moved.projects.map(p => p.name), ['new']);
  const dest = join(root, 'projects', 'E--final');
  await mkdir(dest);
  await writeFile(join(dest, 'resumed.jsonl'), record('E:/final/src', 4));
  const copied = await read();
  assert.equal(copied.sessionCatalog.length, 1);
  assert.deepEqual(copied.projects.map(p => p.name), ['final']);
});

test('recentClaudeHistory lee proyectos JSONL de Claude Code, deduplica chunks de streaming y calcula costos exclusivos de caché', async () => {
  const root = await mkdtemp(join(tmpdir(), 'claude-home-'));
  try {
    const projDir = join(root, 'projects', 'C--dev-mi-app');
    await mkdir(projDir, { recursive: true });
    const t0 = new Date(Date.now() - 120_000).toISOString();
    const t1 = new Date(Date.now() - 110_000).toISOString();
    const t2 = new Date(Date.now() - 100_000).toISOString();
    const jsonl = [
      JSON.stringify({
        type: 'user',
        uuid: 'u-1',
        sessionId: 'sess-abc',
        cwd: 'C:\\dev\\mi-app',
        timestamp: t0,
        message: { role: 'user', content: 'Optimizá el algoritmo de búsqueda' },
      }),
      // Streaming partial chunk (same message.id, lower output_tokens)
      JSON.stringify({
        type: 'assistant',
        uuid: 'a-1a',
        sessionId: 'sess-abc',
        cwd: 'C:\\dev\\mi-app',
        timestamp: t1,
        message: {
          id: 'msg_01',
          role: 'assistant',
          model: 'claude-sonnet-4-6',
          content: [{ type: 'tool_use', id: 'tu_1', name: 'Read', input: { file_path: 'src/app.js' } }],
          usage: { input_tokens: 1000, cache_read_input_tokens: 50000, cache_creation_input_tokens: 2000, output_tokens: 50 },
        },
      }),
      // Final chunk for msg_01 (higher output_tokens — should replace partial chunk)
      JSON.stringify({
        type: 'assistant',
        uuid: 'a-1b',
        sessionId: 'sess-abc',
        cwd: 'C:\\dev\\mi-app',
        timestamp: t2,
        message: {
          id: 'msg_01',
          role: 'assistant',
          model: 'claude-sonnet-4-6',
          content: [
            { type: 'thinking', thinking: 'Checking complexity...' },
            { type: 'text', text: 'Listo.' },
          ],
          usage: { input_tokens: 1000, cache_read_input_tokens: 50000, cache_creation_input_tokens: 2000,
            cache_creation: { ephemeral_1h_input_tokens: 500, ephemeral_5m_input_tokens: 1500 }, output_tokens: 400 },
        },
      }),
    ].join('\n');

    await writeFile(join(projDir, 'sess-abc.jsonl'), jsonl, 'utf8');

    const salt = randomBytes(32);
    const history = await recentClaudeHistory(root, salt, true, { selected: null, fileCache: new Map() });
    assert.equal(history.coverage.scannedFiles, 1);
    assert.equal(history.projects.length, 1);
    assert.equal(history.projects[0].name, 'mi-app');
    assert.equal(history.sessionCatalog.length, 1);
    assert.equal(history.requests.size, 1); // deduplicated msg_01!

    const req = [...history.requests.values()][0];
    assert.equal(req.usage.input_tokens, 1000);
    assert.equal(req.usage.cached_input_tokens, 50000);
    assert.equal(req.usage.cache_write_input_tokens, 2000);
    assert.equal(req.usage.output_tokens, 400);
    assert.equal(req.usage.total_tokens, 53400);

    // Verify exclusive-input pricing for Claude Code
    const priced = priceRequest(req.usage, 'claude-sonnet-4-6', { provider: 'claude' });
    assert.equal(priced.available, true);
    assert.equal(priced.freshInputTokens, 1000);
    assert.equal(priced.contextTokens, 53000);
    assert.equal(priced.breakdown.cacheWriteUsd, (1500 * 3.75 + 500 * 6) / 1e6);
    assert.equal(priced.usd, 0.032625);

    // Verify benchmark-value pricing supports ClaudeCode
    const bmPrice = priceBenchmarkTokens(
      { Input: 1000, CacheRead: 50000, CacheWrite: 2000, Output: 400 },
      'Claude Opus 4.6',
      'ClaudeCode',
      3,
      Date.now(),
    );
    assert.ok(bmPrice && bmPrice.low > 0 && bmPrice.high >= bmPrice.low);

    // Verify analyticsSummary produces full 24h/7d/30d report for provider 'claude'
    const summary = analyticsSummary(history, Date.now(), 'claude', claudeQuotaPoints([]));
    assert.equal(summary.periods['24h'].observedRequests, 1);
    assert.ok(summary.periods['24h'].apiCost.usd > 0);
    assert.ok('quotaRankings' in summary.periods['24h']);

    // Verify desktopLean omits dead subtrees while keeping all active desktop analytics
    const lean = analyticsSummary(history, Date.now(), 'claude', claudeQuotaPoints([]), undefined, undefined, { desktopLean: true });
    assert.equal(lean.periods['30d'].observedRequests, 1);
    assert.ok(lean.periods['30d'].apiCost.usd > 0);
    assert.ok(Array.isArray(lean.periods['30d'].quotaHierarchy));
    assert.deepEqual(Object.keys(lean.periods['24h']), ['quotaAverages']);
    assert.equal('quotaRankings' in lean.periods['24h'], false);
    assert.equal('topPrompts' in lean.periods['24h'], false);
    assert.equal('topChats' in lean.periods['24h'], false);
    assert.ok(Array.isArray(lean.periods['30d'].byModelEffort));

    // Verify incremental byte-offset append parsing picks up newly appended lines without losing earlier turns
    const workspace = { selected: null, fileCache: new Map() };
    const pass1 = await recentClaudeHistory(root, salt, true, workspace);
    assert.equal(pass1.requests.size, 1);
    const appendedLine = JSON.stringify({
      type: 'assistant',
      sessionId: 'sess-abc',
      timestamp: new Date(Date.now() - 5_000).toISOString(),
      message: {
        id: 'msg_02',
        role: 'assistant',
        model: 'claude-sonnet-4-6',
        content: [{ type: 'text', text: 'Segundo turno incremental' }],
        usage: { input_tokens: 400, cache_read_input_tokens: 1200, output_tokens: 150 },
      },
    }) + '\n';
    await writeFile(join(projDir, 'sess-abc.jsonl'), jsonl + '\n' + appendedLine, 'utf8');
    const pass2 = await recentClaudeHistory(root, salt, true, workspace);
    assert.equal(pass2.requests.size, 2);
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test('parseClaudeAuthStatus soporta JSON multilínea con avisos/ANSI, salida --text y no confunde ayuda con sesión cerrada', () => {
  const noisy = '\x1b[33mUpdate available: 2.1.400\x1b[0m\n{\n  "loggedIn": true,\n  "authMethod": "claude.ai",\n  "subscriptionType": "pro",\n  "configDirectory": "C:\\\\Users\\\\demo\\\\AppData\\\\Roaming\\\\claude"\n}\n';
  const parsed = parseClaudeAuthStatus(noisy);
  assert.ok(parsed);
  assert.equal(parsed.loggedIn, true);
  assert.equal(parsed.plan, 'pro');
  assert.equal(parsed.authMethod, 'claude.ai');
  assert.equal(parsed.configDirectory, 'C:\\Users\\demo\\AppData\\Roaming\\claude');

  const textOutput = 'Logged in: yes\nAuth method: claude.ai\nSubscription: Max 20x\nConfig directory: C:\\Users\\demo\\.claude\n';
  const parsedText = parseClaudeAuthStatus(textOutput);
  assert.ok(parsedText);
  assert.equal(parsedText.loggedIn, true);
  assert.equal(parsedText.plan, 'max20x');
  assert.equal(parsedText.configDirectory, 'C:\\Users\\demo\\.claude');

  const helpOutput = 'Usage: claude [options] [command]\n  auth login   Sign in to your Anthropic account\n';
  assert.equal(parseClaudeAuthStatus(helpOutput), null);
});

test('readClaudeAuthStatus maneja .cmd con espacios, reintenta con CLAUDE_CONFIG_DIR y evita falsos positivos de ayuda', async () => {
  if (process.platform !== 'win32') return;
  const root = await mkdtemp(join(tmpdir(), 'claude cli test '));
  const homeDir = join(root, 'custom home');
  const dataDir = join(root, 'data');
  await mkdir(homeDir, { recursive: true });
  await mkdir(dataDir, { recursive: true });
  try {
    // 1) CLI .cmd inside path with spaces that only authenticates when CLAUDE_CONFIG_DIR points to homeDir
    const authCmd = join(root, 'claude.cmd');
    await writeFile(
      authCmd,
      `@echo off\r\nif "%CLAUDE_CONFIG_DIR%"=="${homeDir}" (\r\n  echo {"loggedIn":true,"authMethod":"claude.ai","subscriptionType":"pro"}\r\n  exit /b 0\r\n)\r\necho {"loggedIn":false,"authMethod":"none","configDirectory":"C:\\\\other\\\\.claude"}\r\nexit /b 1\r\n`,
      'utf8',
    );
    const status = await readClaudeAuthStatus(authCmd, 10000, { claudeHome: homeDir, explicitHome: false });
    assert.equal(status.ok, true);
    assert.equal(status.loggedIn, true);
    assert.equal(status.plan, 'pro');

    // 2) Older CLI printing help text mentioning "Sign in" must NOT be flagged as claude-sign-in-required
    const helpCmd = join(root, 'claude-help.cmd');
    await writeFile(
      helpCmd,
      '@echo off\r\necho Usage: claude [options] 1>&2\r\necho   login  Sign in to your account 1>&2\r\nexit /b 1\r\n',
      'utf8',
    );
    const helpStatus = await readClaudeAuthStatus(helpCmd, 10000);
    assert.equal(helpStatus.ok, false);
    assert.equal(helpStatus.reason, 'claude-auth-unsupported');

    // 3) claude-poc.mjs --quota-only must not block with claude-sign-in-required when .credentials.json exists in homeDir
    const falseNegCmd = join(root, 'claude-falseneg.cmd');
    await writeFile(
      falseNegCmd,
      '@echo off\r\necho {"loggedIn":false,"authMethod":"none"}\r\nexit /b 1\r\n',
      'utf8',
    );
    await writeFile(join(homeDir, '.credentials.json'), '{}', 'utf8');
    const { stdout } = await execFileAsync(
      process.execPath,
      ['poc/claude-poc.mjs', '--quota-only', '--home', homeDir, '--claude', falseNegCmd],
      {
        windowsHide: true,
        timeout: 15000,
        env: { ...process.env, QUOTALAB_DATA_DIR: dataDir },
      },
    );
    const frame = JSON.parse(stdout);
    assert.equal(frame.reason, 'claude-statusline-required');
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test('claude-poc.mjs --benchmark-models expone el catálogo actualizado y descubre modelos nuevos automáticamente', async () => {
  const models = readClaudeModels();
  assert.ok(models.some(m => m.id === 'claude-opus-5-5'));
  assert.ok(models.some(m => m.id === 'claude-sonnet-5-5'));
  assert.ok(models.some(m => m.id === 'claude-fable-5-2'));
  assert.ok(models.some(m => m.id === 'claude-haiku-5-5'));
  assert.ok(models.some(m => m.id === 'claude-opus-4-6'));
  assert.ok(models.some(m => m.id === 'claude-sonnet-4-6'));
  assert.equal(models[0].id, 'claude-opus-5-5');

  const root = await mkdtemp(join(tmpdir(), 'claude-models-'));
  try {
    const dataDir = join(root, 'data');
    const claudeHome = join(root, 'claude-home');
    const projDir = join(claudeHome, 'projects', 'demo-proj');
    await mkdir(dataDir, { recursive: true });
    await mkdir(projDir, { recursive: true });

    // Simulated synced LiteLLM pricing cache with a future generation + legacy/dated clutter
    await writeFile(join(dataDir, 'pricing-cache.json'), JSON.stringify({
      updatedAt: new Date().toISOString(),
      models: {
        'claude-3-5-sonnet': { standard: { input: 3, output: 15 } },
        'claude-opus-4-5-20251101': { standard: { input: 5, output: 25 } },
        'claude-opus-6-0': { standard: { input: 4, output: 20 } },
        'claude-opus-6-0@default': { standard: { input: 4, output: 20 } },
        'claude-mythos-preview': { standard: { input: 8, output: 40 } },
      },
    }), 'utf8');

    // Local settings.json + recent JSONL session with brand-new user-active models
    await writeFile(join(claudeHome, 'settings.json'), JSON.stringify({
      model: 'claude-sonnet-6-0-20270115',
    }), 'utf8');
    await writeFile(join(projDir, 'recent.jsonl'), [
      JSON.stringify({ type: 'assistant', message: { model: 'claude-haiku-6-0' } }),
      JSON.stringify({ type: 'assistant', message: { model: '<synthetic>' } }),
      JSON.stringify({ type: 'user', message: { model: 'claude-opus-95' } }),
      JSON.stringify({ type: 'assistant', message: { content: [{ type: 'tool_use', input: { model: 'claude-falso-94' } }] } }),
      JSON.stringify({ type: 'assistant', message: { model: 'claude-sonnet-6-0-20270115' } }),
      '{"type":"assistant","message":{"model":"claude-sonnet-95",',
    ].join('\n'), 'utf8');

    const discovered = await discoverClaudeModels({ dataFolder: dataDir, claudeHome, env: { ANTHROPIC_MODEL: 'claude-custom-5-1' } });
    assert.ok(discovered.some(m => m.id === 'claude-opus-6-0' && m.label === 'Claude Opus 6.0'));
    assert.ok(discovered.some(m => m.id === 'claude-sonnet-6-0' && m.label === 'Claude Sonnet 6.0'));
    assert.ok(discovered.some(m => m.id === 'claude-haiku-6-0' && m.label === 'Claude Haiku 6.0'));
    assert.equal(discovered.some(m => m.id.includes('95') || m.id.includes('falso')), false);
    assert.equal(discovered.find(m => m.id === 'claude-opus-6-0').source, 'pricing');
    assert.equal(discovered.find(m => m.id === 'claude-haiku-6-0').source, 'local');
    assert.equal(discovered.find(m => m.id === 'claude-sonnet-6-0').source, 'local'); // a real response outranks preferences
    assert.equal(discovered.find(m => m.id === 'claude-custom-5-1').source, 'configured');
    // Must filter legacy 3.x, preview codenames, and duplicate dated/vertex tags
    assert.equal(discovered.some(m => m.id.includes('3-5')), false);
    assert.equal(discovered.some(m => m.id.includes('mythos')), false);
    assert.equal(discovered.some(m => m.id.includes('@default')), false);
    // Newest generation sorts first
    assert.equal(discovered[0].id, 'claude-opus-6-0');

    const { stdout } = await execFileAsync(
      process.execPath,
      ['poc/claude-poc.mjs', '--benchmark-models', '--home', claudeHome],
      {
        windowsHide: true,
        timeout: 10000,
        env: { ...process.env, QUOTALAB_DATA_DIR: dataDir },
      },
    );
    const parsed = JSON.parse(stdout);
    assert.ok(Array.isArray(parsed.models) && parsed.models.some(m => m.id === 'claude-opus-6-0'));
    assert.ok(parsed.models.some(m => m.id === 'claude-sonnet-6-0'));
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});
