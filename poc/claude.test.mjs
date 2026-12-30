import test from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';
import { execFile, spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { access, appendFile, copyFile, mkdir, mkdtemp, readFile, rm, utimes, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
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
import { nextRefresh } from './analytics/desktop-refresh.mjs';
import { createUsagePoller } from './providers/claude/usage-command.mjs';
import { priceRequest } from './analytics/pricing.mjs';
import { priceBenchmarkTokens } from './analytics/benchmark-value.mjs';
import { analyticsSummary, interactionDetail, interactionSummary, prepareQuotaReport } from './analytics/report.mjs';
import { claudeQuotaPoints, readClaudeRecordings } from './shared/quota-recordings.mjs';

const execFileAsync = promisify(execFile);

async function claudeTranscript(t) {
  const home = await mkdtemp(join(tmpdir(), 'claude-chat-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'projects', 'demo');
  await mkdir(dir, { recursive: true });
  const file = join(dir, 'chat.jsonl');
  const salt = randomBytes(32);
  const workspace = { fileCache: new Map() };
  const start = 1795000000000;
  let seq = 0;
  const row = (type, content, message = {}, extra = {}) => JSON.stringify({
    type, sessionId: 'chat', uuid: 'row-' + ++seq, cwd: '/demo',
    timestamp: new Date(start + seq * 1000).toISOString(),
    message: { role: type, content, ...message }, ...extra,
  }) + '\n';
  return {
    file, until: start + 60000,
    user: (content, extra) => row('user', content, {}, extra),
    assistant: (id, input_tokens, { content = [], model = 'claude-sonnet-4-6', output_tokens = 2 } = {}) =>
      row('assistant', content, { id, model, usage: { input_tokens, output_tokens } }),
    read: (previews = true, cache = workspace) => recentClaudeHistory(home, salt, previews, cache),
  };
}

test('Claude actualiza una skill confirmada sin tokens nuevos y mantiene intactos los demás turnos', async t => {
  const { file, until, user, assistant, read } = await claudeTranscript(t);
  const tool = { type: 'tool_use', name: 'Skill', id: 'a', input: { skill: 'implementar' } };
  await writeFile(file, user('Primera') + assistant('a1', 30) + user('Segunda') + assistant('a2', 40, { content: [tool] }));
  let refreshCache;
  function summary(history) {
    refreshCache = nextRefresh(refreshCache, history, until, 'claude');
    const options = { provider: 'claude' };
    const prepared = prepareQuotaReport(history, until, 'claude', [], options, new WeakMap(), refreshCache);
    return interactionSummary(history, 0, until, [], true, options, prepared, { summariesOnly: true, refreshCache });
  }
  const before = await read();
  const [first, second] = before.turns.values();
  const prior = summary(before);
  await appendFile(file, user([{ type: 'tool_result', tool_use_id: 'a', content: 'ok' }]));
  const after = await read();
  const updated = summary(after);
  const skills = report => report.turns.find(row => row.reference === second.key).skills?.map(s => s.name) ?? [];
  assert.deepEqual(skills(updated), ['implementar']);
  assert.deepEqual(skills(prior), []);
  assert.equal(second.skills, undefined);
  assert.equal(after.turns.get(first.key), first);
  assert.equal(after.requests.size, before.requests.size);
});

test('Claude mantiene las llamadas y herramientas en el prompt humano al recibir avisos internos', async t => {
  const { file, until, user, assistant, read } = await claudeTranscript(t);
  const task = '<task-notification>\n<task-id>demo</task-id>\n<status>completed</status>\n</task-notification>';
  const reminder = '<system-reminder>\nThe user started a new task.\n</system-reminder>';
  const prompt = 'Usá la skill probar';
  await writeFile(file, user(reminder) + user(prompt) + assistant('m1', 10, { content: [
    { type: 'tool_use', name: 'Skill', id: 's1', input: { skill: 'probar' } },
  ] }));
  const first = await read();
  const original = first.turns.keys().next().value;
  await appendFile(file, user('  ' + task, { cwd: 'C:/otra' }) +
    user([{ type: 'tool_result', tool_use_id: 's1', content: 'privado' }, { type: 'text', text: reminder }]) +
    assistant('m2', 20) + user(task) + user([{ type: 'text', text: reminder }]));
  for (const history of [await read(), await read(), await read(true, null), await read(false)]) {
    const prepared = prepareQuotaReport(history, until, 'claude', []);
    const chats = interactionSummary(history, 0, until, [], true, { provider: 'claude' }, prepared, { summariesOnly: true });
    assert.equal(chats.observedQuestions, 1);
    assert.equal(chats.observedTurns, 1);
    assert.deepEqual(chats.projects.map(p => p.name), ['demo']);
    assert.equal(chats.turns[0].reference, original);
    assert.equal(chats.turns[0].messageCount, 1);
    assert.deepEqual(chats.turns[0].configuredModels, ['claude-sonnet-4-6']);
    const detail = interactionDetail(history, prepared, 'claude', original);
    assert.equal(detail.observedRequests, 2);
    assert.equal(detail.tokensObserved, 34);
    assert.equal(detail.apiCost.pricedRequests, 2);
    assert.equal(detail.observedTools, 1);
    assert.equal(detail.skills[0].origin, 'manual');
    const report = analyticsSummary(history, until, 'claude', [], undefined, prepared, { desktopLean: true });
    assert.deepEqual(report.modelHistory30d.account.map(row => [row.model, row.prompts]), [['claude-sonnet-4-6', 1]]);
    assert.doesNotMatch(JSON.stringify([chats, detail, report]), /task-notification|system-reminder|privado/);
  }
  assert.equal(first.sessionCatalog[0].nativeTitle, prompt);
});

test('Claude separa recordatorios y texto humano sin eliminar ejemplos ni párrafos del mensaje', async t => {
  const { file, until, user, read } = await claudeTranscript(t);
  const reminder = '<system-reminder>The user started a new task.</system-reminder>';
  const task = '<task-notification><task-id>demo</task-id></task-notification>';
  const quote = '¿Por qué aparece ' + task + ' en Chats?';
  const body = 'Primera línea\n\nSegunda línea';
  await writeFile(file, user([reminder, { type: 'text', text: body }, { type: 'text', text: task }]) +
    user(reminder + '\n' + task + '\n\nContinuá') + user(quote) +
    user('Resumen automático', { isCompactSummary: true }) + user('[Request interrupted by user for tool use]'));
  const history = await read();
  const chats = interactionSummary(history, 0, until, [], true, { provider: 'claude' });
  assert.deepEqual(chats.turns.map(turn => turn.promptFullText), [quote, 'Continuá', body]);
  assert.equal(chats.sessions[0].title, 'Primera línea Segunda línea');
});

test('Claude conserva el consumo automático sin inventar un prompt si falta la pregunta original', async t => {
  const { file, until, user, assistant, read } = await claudeTranscript(t);
  await writeFile(file, user('<task-notification><task-id>demo</task-id></task-notification>') +
    assistant('m1', 12) + user('Ahora sí') + assistant('m2', 8));
  const history = await read();
  const chats = interactionSummary(history, 0, until, [], true, { provider: 'claude' });
  assert.deepEqual(chats.turns.map(turn => [turn.kind, turn.promptPreview, turn.tokensObserved]), [
    ['question', 'Ahora sí', 10], ['other', undefined, 14],
  ]);
  assert.equal(chats.sessions[0].title, 'Ahora sí');
});

test('Claude cuenta los subagentes anidados una vez y los vincula por herramienta, incluso con metadatos tardíos', async t => {
  const { file, read, until, user, assistant } = await claudeTranscript(t);
  const agents = join(dirname(file), 'chat', 'subagents');
  await mkdir(agents, { recursive: true });
  const launch = id => ({ content: [{ type: 'tool_use', name: 'Agent', id }] });
  const child = (agentId, row, extra) =>
    JSON.stringify({ ...JSON.parse(row), agentId, isSidechain: true, ...extra }) + '\n';
  const sidecar = (id, toolUseId) => writeFile(join(agents, `agent-${id}.meta.json`),
    JSON.stringify({ toolUseId, description: 'privada' }));
  const first = user('Primero');
  const parent = assistant('main1', 10, launch('tool-one'));
  await writeFile(file, first + parent + user('Segundo') + assistant('main2', 20));
  await writeFile(join(agents, 'agent-a.jsonl'), first + parent +
    child('a', user('orden privada')) + child('a', assistant('child1', 30, launch('tool-two'))) +
    child('a', assistant('child1', 30, { output_tokens: 6 })));
  await writeFile(join(agents, 'agent-b.jsonl'), child('b', assistant('child2', 40)));
  await sidecar('b', 'tool-two');
  const inspect = history => interactionSummary(history, 0, until, [], true, { provider: 'claude' });
  const before = await read();
  assert.equal(before.requests.size, 4);
  assert.equal(inspect(before).observedQuestions, 2);
  assert.equal(inspect(before).turns.find(r => r.promptPreview === 'Primero').childRequests, 0);
  await sidecar('a', 'tool-one');
  for (const history of [await read(), await read(), await read(true, null)]) {
    assert.equal(history.coverage.scannedFiles, 3);
    assert.equal(history.sessionCatalog.length, 1);
    const summary = inspect(history);
    assert.equal(summary.observedQuestions, 2);
    assert.equal(summary.observedTurns, 2);
    const earlier = summary.turns.find(row => row.promptPreview === 'Primero');
    assert.equal(earlier.observedRequests, 3);
    assert.equal(earlier.tokensObserved, 12 + 36 + 42);
    assert.deepEqual(earlier.activity.map(a => a.kind), ['main', 'subagent', 'subagent']);
    assert.equal(summary.turns.find(row => row.promptPreview === 'Segundo').childRequests, 0);
    assert.doesNotMatch(JSON.stringify(summary), /privada|child1|tool-one|tool-two/);
  }
  await rm(join(agents, 'agent-a.meta.json'));
  assert.equal(inspect(await read()).turns.find(r => r.promptPreview === 'Primero').childRequests, 0);
});

test('Claude usa resultados de Agent inequívocos y nunca presta un vínculo a otra sesión o a un archivo copiado', async t => {
  const { file, read, until, user, assistant } = await claudeTranscript(t);
  const agents = join(dirname(file), 'chat', 'subagents');
  await mkdir(agents, { recursive: true });
  const result = (id, agentId) => user([{ type: 'tool_result', tool_use_id: id }], { toolUseResult: { agentId } });
  const launch = id => ({ content: [{ type: 'tool_use', name: 'Agent', id }] });
  await writeFile(file, user('Primero') + assistant('m1', 10, launch('tool-one')) + result('tool-one', 'a')
    + user('Segundo') + assistant('m2', 20, launch('tool-two')));
  const delegated = (id, extra) => JSON.stringify({ ...JSON.parse(assistant(id, 30)),
    agentId: 'a', isSidechain: true, ...extra }) + '\n';
  await writeFile(join(agents, 'agent-a.jsonl'), delegated('unique') +
    delegated('copied', { sessionId: 'other' }) + delegated('foreign', { agentId: 'b' }));
  const inspect = async () => interactionSummary(await read(), 0, until, [], true, { provider: 'claude' });
  const summary = await inspect();
  assert.equal(summary.turns.find(r => r.promptPreview === 'Primero').childRequests, 1);
  assert.equal(summary.turns.find(r => r.promptPreview === 'Segundo').childRequests, 0);
  await appendFile(file, result('tool-two', 'a'));
  assert.ok((await inspect()).turns.every(row => row.childRequests === 0));
});

test('Claude omite la instrucción automática de leer la salida de una tarea y respeta el texto posterior', async t => {
  const { file, until, user, read } = await claudeTranscript(t);
  const path = 'C:\\tmp\\tasks\\demo.output';
  const instruction = 'Read the output file to retrieve the result: ' + path;
  const notice = '<task-notification>\n<task-id>demo</task-id>\n<output-file>' + path +
    '</output-file>\n</task-notification>\r\n' + instruction;
  await writeFile(file, user(notice) + user(notice + '\n\nRevisá el error') + user(instruction));
  const chats = interactionSummary(await read(), 0, until, [], true, { provider: 'claude' });
  assert.deepEqual(chats.turns.map(turn => turn.promptFullText), [instruction, 'Revisá el error']);
  assert.equal(chats.sessions[0].title, 'Revisá el error');
});

test('Claude ignora el modelo de los avisos sintéticos al identificar las llamadas de un turno', async t => {
  const { file, until, user, assistant, read } = await claudeTranscript(t);
  const notice = assistant('status', 0, { model: '<synthetic>', output_tokens: 0 });
  await writeFile(file, user('Reintentá') + notice + assistant('m1', 12, { model: null }) + assistant('m2', 8));
  const chats = interactionSummary(await read(), 0, until, [], true, { provider: 'claude' });
  const [turn] = chats.turns;
  assert.deepEqual(turn.configuredModels, ['claude-sonnet-4-6']);
  assert.deepEqual(turn.requests.map(r => r.model), ['claude-sonnet-4-6', 'claude-sonnet-4-6']);
  assert.equal(turn.tokensObserved, 24);
  assert.equal(turn.apiCost.pricedRequests, 2);
});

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
  const profile = await mkdtemp(join(tmpdir(), 'claude-quota-'));
  t.after(() => rm(profile, { recursive: true, force: true }));
  const home = join(profile, '.claude');
  const roaming = join(profile, 'AppData', 'Roaming');
  const local = join(profile, 'AppData', 'Local');
  const dir = join(home, 'projects', 'demo');
  await mkdir(dir, { recursive: true });
  const win = process.platform === 'win32';
  const cli = join(home, win ? 'claude.cmd' : 'claude');
  async function login(accountId, orgId) {
    const auth = JSON.stringify({ loggedIn: true, authMethod: 'claude.ai', subscriptionType: 'pro', accountId, orgId });
    await writeFile(cli, win ? '@echo off\r\necho ' + auth + '\r\n' : "#!/bin/sh\necho '" + auth + "'\n", { mode: 0o700 });
  }
  await login('demo');
  const command = ['poc/claude-poc.mjs', '--json', '--home', home, '--claude', cli];
  const options = {
    windowsHide: true, timeout: 15000,
    env: { ...process.env, CLAUDE_CONFIG_DIR: undefined, APPDATA: roaming, LOCALAPPDATA: local, HOME: profile, USERPROFILE: profile,
      QUOTALAB_DATA_DIR: home, QUOTALAB_PRICING_URL: 'disabled:' },
  };
  async function run(...args) {
    const { stdout } = await execFileAsync(process.execPath, [...command, ...args], options);
    return JSON.parse(stdout.split('\n')[0]);
  }
  async function desktop(samples, packaged = false) {
    const folder = packaged ? join(local, 'Packages', 'Claude_pzs8sxrjxfjjc', 'LocalCache', 'Roaming', 'Claude')
      : join(roaming, 'Claude');
    await mkdir(folder, { recursive: true });
    await writeFile(join(folder, 'plan-usage-history.json'), JSON.stringify({ version: 2, samples }));
  }
  return { home, dir, profile, login, run, desktop, cli, command, options };
}

const monitorArgs = ['--desktop-stream', '--watch', '--samples', '1', '--details', '--session-view'];

function cliReport(now = Date.now()) {
  const limits = [
    { kind: 'weekly_scoped', percent: 93, resets_at: new Date(now + 600_000).toISOString() },
    { kind: 'weekly_all', percent: 46.25, resets_at: new Date(now + 86400_000).toISOString() },
    { kind: 'session', percent: 0.8, resets_at: new Date(now + 3600_000).toISOString() },
  ];
  return [
    { type: 'system', subtype: 'init', session_id: 'private-session' },
    { type: 'assistant', local_command_run: { command: 'usage', args: '' }, message: { model: '<synthetic>' },
      usage_report: { session: { total_cost_usd: 0, total_api_duration_ms: 0 }, rate_limits: { limits } } },
    { type: 'result', subtype: 'success', local_command: 'usage', is_error: false, num_turns: 0, duration_api_ms: 0,
      total_cost_usd: 0, result: 'private-output 99% used' },
  ];
}

async function usageFixture(t) {
  const fixture = await claudeFixture(t);
  const { home, cli, run } = fixture;
  const auth = { loggedIn: true, authMethod: 'claude.ai', subscriptionType: 'max', accountId: 'alice', orgId: 'org' };
  const save = (name, value) => writeFile(join(home, name), value + '\n');
  const signIn = details => save('auth.txt', JSON.stringify({ ...auth, ...details }));
  const respond = frames => save('response.txt', frames.map(f => JSON.stringify(f)).join('\n'));
  await signIn();
  await respond(cliReport());
  await save('calls.txt', '');
  await save('version.txt', '2.1.358 (Claude Code)');
  const program = process.platform === 'win32' ? [
    '@echo off',
    'if "%~1"=="auth" (type "%~dp0auth.txt" & exit /b 0)',
    'if "%~1"=="--version" (type "%~dp0version.txt" & exit /b 0)',
    'echo %*>>"%~dp0calls.txt"',
    'cd >"%~dp0cwd.txt"',
    'type "%~dp0response.txt"',
  ].join('\r\n') + '\r\n' : [
    '#!/bin/sh', 'd=$(dirname "$0")',
    'if [ "$1" = auth ]; then cat "$d/auth.txt"; exit; fi',
    'if [ "$1" = --version ]; then cat "$d/version.txt"; exit; fi',
    'echo "$@" >> "$d/calls.txt"', 'pwd > "$d/cwd.txt"', 'cat "$d/response.txt"',
  ].join('\n') + '\n';
  await writeFile(cli, program, { mode: 0o700 });
  const calls = async () => (await readFile(join(home, 'calls.txt'), 'utf8')).trim().split(/\r?\n/).filter(Boolean);
  const enable = (value = true) => save('settings.json', JSON.stringify({ ClaudeAutoUsage: value }));
  return { ...fixture, calls, enable, signIn, respond, save, monitor: () => run(...monitorArgs) };
}

test('Cuota automática de Claude requiere activación, sesión de suscripción y monitor de escritorio', async t => {
  const f = await usageFixture(t);
  await f.monitor();
  await f.enable('true');
  await f.monitor();
  await f.enable();
  await f.run('--quota-only');
  await f.run('--desktop-stream', '--details');
  await f.run('--watch', '--samples', '1');
  await f.signIn({ authMethod: 'api_key', subscriptionType: 'api' });
  assert.equal((await f.monitor()).usageStatus, 'login');
  await f.signIn({ accountId: '' });
  assert.equal((await f.monitor()).usageStatus, 'login');
  await f.signIn();
  await f.save('version.txt', '2.1.90 (Claude Code)');
  assert.equal((await f.monitor()).usageStatus, 'unsupported');
  await f.save('version.txt', '2.1.300 (Claude Code)');
  await f.desktop([{ t: Date.now() - 1000, org: 'other', u: { sd: 13 } }]);
  assert.equal((await f.monitor()).reason, 'claude-account-mismatch');
  assert.deepEqual(await f.calls(), []);
});

test('Cuota automática de Claude obtiene ambos períodos sin abrir Uso, conserva la hora y responde al desactivar', async t => {
  const f = await usageFixture(t);
  const prior = Date.now() - 4 * 3600_000;
  await f.desktop([{ t: prior, org: 'org', u: { sd: 11 } }]);
  const monitor = spawn(process.execPath, [...f.command, '--watch', '--desktop-stream', '--stop-on-stdin-close',
    '--details', '--session-view', '--interval', '120', '--samples', '4'], f.options);
  t.after(() => { if (monitor.exitCode === null) monitor.kill(); });
  const frames = [];
  for await (const line of createInterface({ input: monitor.stdout })) {
    const msg = JSON.parse(line);
    if (!['sample', 'collection-error'].includes(msg.type)) continue;
    frames.push(msg);
    if (frames.length === 1) await f.enable();
    if (frames.length === 3) await f.enable(false);
    if (frames.length < 4) monitor.stdin.write('sample\n');
    else monitor.stdin.end();
  }
  assert.equal(frames.length, 4);
  assert.equal(frames[0].reason, 'claude-desktop-stale');
  const { quota, accountComparable } = frames[1];
  assert.equal(quota?.source, 'claude-usage');
  assert.equal(accountComparable, true);
  assert.deepEqual(quota.windows.map(w => [w.minutes, w.usedPercent]), [[300, 0.8], [10080, 46.25]]);
  assert.ok(quota.windows.every(w => Date.parse(w.resetsAt) > Date.parse(quota.observedAt)));
  assert.equal(frames[2].quota.observedAt, quota.observedAt);
  assert.equal(frames[3].reason, 'claude-desktop-stale');
  assert.equal(frames[3].usageStatus, undefined);
  assert.doesNotMatch(JSON.stringify(frames), /private-|alice/);
  const samples = await readClaudeRecordings(join(f.home, 'poc'));
  assert.equal(samples.length, 1, 'Una consulta repetida no debe crear nuevas lecturas en el historial');
  const calls = await f.calls();
  assert.equal(calls.length, 1);
  const args = calls[0].replaceAll('"', '');
  assert.match(args, /^-p \/usage /);
  for (const arg of ['--safe-mode', '--max-turns 0', '--setting-sources local', '--no-session-persistence',
    '--strict-mcp-config', '--output-format stream-json', '--verbose', '--tools']) assert.ok(args.includes(arg), args);
  const work = (await readFile(join(f.home, 'cwd.txt'), 'utf8')).trim();
  assert.match(work, /quotalab-usage-/i);
  await assert.rejects(access(work), { code: 'ENOENT' });
});

test('Cuota automática de Claude renueva a los 5 min y deja de usar la última lectura tras fallos', async t => {
  const f = await usageFixture(t);
  const now = Date.now();
  t.mock.timers.enable({ apis: ['Date'], now });
  await f.enable();
  const auth = await readClaudeAuthStatus(f.cli);
  const poll = createUsagePoller(f.cli, f.home);
  const first = await poll(auth, 'scope', false);
  assert.equal(first.status, 'ok');
  assert.equal(Date.parse(first.quota.observedAt), now);
  t.mock.timers.tick(299_999);
  assert.deepEqual(await poll(auth, 'scope', false), first);
  assert.equal((await f.calls()).length, 1);
  t.mock.timers.tick(1);
  const next = await poll(auth, 'scope', false);
  assert.equal(Date.parse(next.quota.observedAt), now + 300_000);
  assert.equal((await f.calls()).length, 2);
  await f.respond([]);
  t.mock.timers.tick(300_000);
  const stale = await poll(auth, 'scope', false);
  assert.equal(stale.status, 'unavailable');
  assert.deepEqual(stale.quota, next.quota);
  t.mock.timers.tick(600_000);
  assert.equal((await poll(auth, 'scope', false)).quota, undefined);
});

test('Cuota automática de Claude descarta una respuesta si cambia la sesión y distingue un ejecutable faltante', async t => {
  const f = await usageFixture(t);
  await f.enable();
  const auth = await readClaudeAuthStatus(f.cli);
  const poll = createUsagePoller(f.cli, f.home);
  await f.signIn({ accountId: 'bob' });
  const changed = await poll(auth, 'first', false);
  assert.equal(changed.status, 'changed');
  assert.equal(changed.quota, undefined);
  const bob = await readClaudeAuthStatus(f.cli);
  assert.equal((await poll(bob, 'second', false)).status, 'ok');
  assert.deepEqual(await poll(bob, 'second', true), {});
  const missing = createUsagePoller('claude', f.home);
  assert.equal((await missing({ ok: false, reason: 'claude-missing' }, 'first', false)).status, 'missing');
  assert.equal((await f.calls()).length, 2);
});

test('Cuota automática de Claude muestra un saldo sin inventar la fecha de reinicio de una ventana inactiva', async t => {
  const f = await usageFixture(t);
  const report = cliReport();
  report[1].usage_report.rate_limits.limits[2] = { kind: 'session', percent: 0, resets_at: null };
  await f.respond(report);
  await f.enable();
  const { quota } = await f.monitor();
  assert.equal(quota?.source, 'claude-usage');
  assert.deepEqual(quota.windows.map(w => w.minutes), [300, 10080]);
  assert.equal(quota.windows[0].usedPercent, 0);
  assert.equal(quota.windows[0].resetsAt, undefined);
  assert.equal(Date.parse(quota.validUntil) - Date.parse(quota.observedAt), 900_000);
  assert.deepEqual(claudeQuotaPoints([{ quota }]).map(w => w.minutes), [10080]);
});

test('Cuota automática de Claude nunca reemplaza un informe válido con texto, errores o datos de otro medidor', async t => {
  const f = await usageFixture(t);
  await f.enable();
  const at = Date.now() - 30_000;
  await f.desktop([{ t: at, org: 'org', u: { sd: 37 } }]);
  for (const mutate of [
    frames => { frames[1].usage_report.rate_limits = null; },
    frames => { frames[1].usage_report.rate_limits.limits = null; },
    frames => { frames[1].local_command_run.command = 'other'; },
    frames => { frames[2].num_turns = 1; },
    frames => { frames[1].usage_report.session.total_cost_usd = 0.25; },
    frames => { frames[2].is_error = true; },
    frames => { frames[1].usage_report.rate_limits.limits.forEach(row => { row.scope = { model: {} }; }); },
    frames => { frames[1].usage_report.rate_limits.limits.forEach(row => { row.scope = { futureMeter: {} }; }); },
    frames => { frames[1].usage_report.rate_limits.limits.forEach(row => { row.resets_at = new Date(at).toISOString(); }); },
  ]) {
    const report = cliReport();
    mutate(report);
    await f.respond(report);
    const result = await f.monitor();
    assert.equal(result.usageStatus, 'unavailable');
    assert.equal(result.quota.source, 'claude-desktop');
    assert.equal(result.quota.observedAt, new Date(at).toISOString());
    assert.equal(result.quota.windows[0].usedPercent, 37);
    assert.doesNotMatch(JSON.stringify(result), /private-output|private-session/);
  }
});

test('La caché de Claude con limits conserva la fecha original y descarta duplicados y cuotas particulares', async t => {
  const { home, run } = await claudeFixture(t);
  const { limits } = cliReport()[1].usage_report.rate_limits;
  const fetchedAtMs = Date.now() - 360_000;
  await writeFile(join(home, '.claude.json'), JSON.stringify({
    cachedUsageUtilization: { fetchedAtMs, utilization: { limits: [...limits, { ...limits[1], percent: 28 }] } },
  }));
  const { quota } = await run('--quota-only');
  assert.equal(quota?.source, 'claude-cache');
  assert.equal(quota.observedAt, new Date(fetchedAtMs).toISOString());
  assert.deepEqual(quota.windows.map(w => [w.minutes, w.usedPercent]), [[300, 0.8]]);
});

test('Consultar vuelve a verificar la cuenta de Claude sin esperar a que venza la caché de la CLI', async t => {
  const { command, options, login, desktop } = await claudeFixture(t);
  const now = Date.now();
  await login('first', 'org-a');
  await desktop([{ t: now - 5000, org: 'org-a', u: { sd: 25 } }]);
  const monitor = spawn(process.execPath,
    [...command, '--watch', '--stop-on-stdin-close', '--interval', '120', '--samples', '2'], options);
  t.after(() => { if (monitor.exitCode === null) monitor.kill(); });
  const frames = [];
  for await (const line of createInterface({ input: monitor.stdout })) {
    frames.push(JSON.parse(line));
    if (frames.length === 1) {
      await login('second', 'org-b');
      await desktop([{ t: now, org: 'org-b', u: { sd: 61 } }]);
      monitor.stdin.write('sample\n');
    } else monitor.stdin.end();
  }
  assert.equal(frames.length, 2);
  assert.notEqual(frames[0].accountScope, frames[1].accountScope);
  assert.deepEqual(frames.map(f => f.quota?.windows[0].usedPercent), [25, 61]);
});

test('Claude cambia de perfil antes de leer chats y medidores en la misma actualización', async t => {
  const { home, profile, cli, options } = await claudeFixture(t);
  const now = Date.now();
  async function select(configDirectory, accountId, used_percentage, offset) {
    const project = join(configDirectory, 'projects', 'demo');
    await mkdir(project, { recursive: true });
    const rec = { type: 'assistant', sessionId: 'chat', timestamp: now + offset,
      rate_limits: { seven_day: { used_percentage, resets_at: now + 3600_000 } },
      message: { role: 'assistant', id: 'msg', model: 'claude-sonnet-4-6', usage: { input_tokens: used_percentage } } };
    await writeFile(join(project, 'chat.jsonl'), JSON.stringify(rec) + '\n');
    const auth = JSON.stringify({ loggedIn: true, authMethod: 'claude.ai', accountId, configDirectory });
    await writeFile(cli, process.platform === 'win32' ? '@echo off\r\necho ' + auth + '\r\n'
      : "#!/bin/sh\necho '" + auth + "'\n", { mode: 0o700 });
  }
  await select(home, 'a', 12, -5000);
  const monitor = spawn(process.execPath, ['poc/claude-poc.mjs', '--json', '--claude', cli,
    '--watch', '--stop-on-stdin-close', '--interval', '120', '--samples', '2'], options);
  t.after(() => { if (monitor.exitCode === null) monitor.kill(); });
  const frames = [];
  for await (const line of createInterface({ input: monitor.stdout })) {
    const result = JSON.parse(line);
    frames.push([result.quota?.windows[0].usedPercent, result.tokenRecords?.sameAccount.tokensObserved]);
    if (frames.length === 1) {
      await select(join(profile, 'another'), 'b', 35, -1000);
      monitor.stdin.write('sample\n');
    } else monitor.stdin.end();
  }
  assert.deepEqual(frames, [[12, 12], [35, 35]]);
});

test('La CLI respeta el perfil predeterminado sin imponer un CLAUDE_CONFIG_DIR distinto', async t => {
  const { cli, run, home } = await claudeFixture(t);
  const auth = JSON.stringify({ loggedIn: true, email: 'owner@example.test', orgId: 'demo', subscriptionType: 'pro' });
  await writeFile(cli, process.platform === 'win32'
    ? '@echo off\r\nif defined CLAUDE_CONFIG_DIR exit /b 1\r\necho ' + auth + '\r\n'
    : "#!/bin/sh\n[ -z \"$CLAUDE_CONFIG_DIR\" ] || exit 1\necho '" + auth + "'\n", { mode: 0o700 });
  const now = Date.now();
  await writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: now, rate_limits: { seven_day: { used_percentage: 25, resets_at: now + 86400_000 } },
  }));
  const result = await run('--quota-only');
  assert.equal(result.accountComparable, true);
  assert.doesNotMatch(JSON.stringify(result), /owner@example/);
});

test('Los eventos de límites de la CLI usan fracciones y excluyen los límites particulares de un modelo', async t => {
  const { dir, run } = await claudeFixture(t);
  const now = Math.floor(Date.now() / 1000);
  const event = (info, time = now - 60) => ({ type: 'rate_limit_event', timestamp: time, rate_limit_info: info });
  const week = { rateLimitType: 'seven_day', resetsAt: now + 86400, utilization: 0.635 };
  const events = [
    event({ rate_limit_type: 'five_hour', resets_at: now + 7200, utilization: 0.008 }),
    event(week), event({ ...week, rateLimitType: 'seven_day_opus' }, now - 30),
    event({ ...week, utilization: 63.5 }, now - 20), event({ ...week, rateLimitType: 'overage' }, now - 10),
    event({ utilization: 0.8, resetsAt: now + 35 }, now - 5), event({ ...week, resetsAt: now - 600 }, now - 1),
  ];
  await writeFile(join(dir, 'demo.jsonl'), events.map(e => JSON.stringify(e)).join('\n') + '\n');
  const report = await run('--details', '--session-view');
  assert.equal(report.quota?.source, 'claude-jsonl');
  assert.deepEqual(report.quota.windows.map(w => [w.minutes, w.usedPercent]), [[300, 0.8], [10080, 63.5]]);
  assert.equal(report.quota.observedAt, new Date((now - 60) * 1000).toISOString());
  assert.equal(report.quota.windows[1].resetsAt, new Date(week.resetsAt * 1000).toISOString());
});

test('Claude Desktop lee el saldo más reciente en Windows, también en MSIX, sin inventar reinicios', async t => {
  const { run, desktop, home } = await claudeFixture(t);
  const now = Date.now();
  const t1 = now - 15 * 60_000;
  const t2 = now - 5 * 60_000;
  const old = new Date(now - 17 * 86400_000).toISOString();
  await writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: old, rate_limits: { seven_day: { used_percentage: 72, resets_at: now - 86400_000 } },
  }));
  await desktop([{ t: t1, org: 'private-org', u: { fh: 32, sd: 46 } }]);
  assert.equal((await run('--quota-only')).quota?.observedAt, new Date(t1).toISOString());
  await desktop([
    { t: t2, org: 'private-org', u: { fh: 0, sd: 47.5, xu: 81 } },
    { t: t1, org: 'private-org', u: { fh: 6, sd: 42 } },
    { t: now + 900_000, u: { fh: 30, sd: 100 } },
    { t: now, u: { fh: -12, sd: 124 } },
  ], true);
  const result = await run('--details', '--session-view');
  assert.equal(result.quota?.source, 'claude-desktop');
  assert.equal(result.quota.observedAt, new Date(t2).toISOString());
  assert.deepEqual(result.quota.windows.map(w => [w.minutes, w.usedPercent]), [[300, 0], [10080, 47.5]]);
  assert.ok(result.quota.windows.every(w => !w.resetsAt));
  assert.ok(Date.parse(result.quota.validUntil) > now);
  assert.equal(result.accountComparable, false);
  assert.deepEqual(claudeQuotaPoints([result]), []);
  assert.doesNotMatch(JSON.stringify(result), /private-org/);
});

test('Claude Desktop prefiere el informe vigente del directorio Claude-Data al de la instalación anterior', async t => {
  const { run, login, desktop, profile } = await claudeFixture(t);
  const now = Date.now();
  await login('user1', 'org1');
  await desktop([{ t: now - 60000, org: 'org1', u: { fh: 5, sd: 12 } }], true);
  const folder = join(profile, 'AppData', 'Local', 'Claude-Data', 'claude_pzs8sxrjxfjjc');
  await mkdir(folder, { recursive: true });
  const samples = [{ t: now, org: 'org1', u: { fh: 34, sd: 56 } }];
  await writeFile(join(folder, 'plan-usage-history.json'), JSON.stringify({ version: 2, samples }));
  const result = await run('--quota-only');
  assert.deepEqual(result.quota.windows.map(w => w.usedPercent), [34, 56]);
  assert.equal(result.quota.observedAt, new Date(now).toISOString());
});

test('Claude Desktop no mezcla organizaciones, perfiles, capturas vencidas ni cuentas recién cambiadas', async t => {
  const { run, login, desktop, home, profile } = await claudeFixture(t);
  const now = Date.now();
  const sample = { t: now - 60000, org: 'primary-org', u: { sd: 27 } };
  await login('demo', sample.org);
  await desktop([{ ...sample, t: now - 17 * 86400_000 }]);
  assert.equal((await run('--quota-only')).reason, 'claude-desktop-stale');
  await desktop([{ ...sample, org: 'other-org' }]);
  assert.equal((await run('--quota-only')).reason, 'claude-account-mismatch');
  await desktop([sample]);
  const monitor = () => run('--desktop-stream', '--watch', '--samples', '1', '--details', '--session-view');
  assert.equal((await monitor()).quota?.windows[0].usedPercent, 27);
  const custom = join(profile, 'other-home');
  await mkdir(custom);
  assert.equal((await run('--quota-only', '--home', custom)).type, 'collection-error');
  await login('second', sample.org);
  assert.equal((await monitor()).type, 'collection-error');
  await desktop([{ ...sample, t: Date.now() }]);
  assert.equal((await monitor()).quota?.source, 'claude-desktop');
  await writeFile(join(home, STATUSLINE_QUOTA_FILENAME), '{');
  assert.equal((await run('--quota-only')).quota?.source, 'claude-desktop');
});

test('Claude Desktop lee su propio informe cuando Roaming también contiene los chats', async t => {
  const { run, desktop, profile } = await claudeFixture(t);
  const roamingHome = join(profile, 'AppData', 'Roaming', 'Claude');
  const now = Date.now();
  await desktop([{ t: now - 5000, u: { sd: 43 } }]);
  await desktop([{ t: now - 1000, u: { sd: 75 } }], true);
  const report = await run('--quota-only', '--home', roamingHome);
  assert.equal(report.quota?.source, 'claude-desktop');
  assert.equal(report.quota.windows[0].usedPercent, 43);
  assert.equal((await run('--quota-only')).quota.windows[0].usedPercent, 75);
  const unrelated = join(profile, 'custom');
  await mkdir(unrelated);
  await writeFile(join(unrelated, 'plan-usage-history.json'), JSON.stringify({ samples: [{ t: now, u: { sd: 11 } }] }));
  assert.equal((await run('--quota-only', '--home', unrelated)).type, 'collection-error');
});

test('Claude Desktop espera el primer informe en las tres instalaciones de Windows', async t => {
  const { run, cli, profile } = await claudeFixture(t);
  const local = join(profile, 'AppData', 'Local');
  for (const root of [
    join(profile, 'AppData', 'Roaming', 'Claude'),
    join(local, 'Packages', 'Claude_pzs8sxrjxfjjc', 'LocalCache', 'Roaming', 'Claude'),
    join(local, 'Claude-Data', 'claude_pzs8sxrjxfjjc'),
  ]) {
    const bin = join(root, 'claude-code', '2.1.310');
    await mkdir(bin, { recursive: true });
    const path = join(bin, process.platform === 'win32' ? 'claude.cmd' : 'claude');
    await copyFile(cli, path);
    const waiting = await run('--quota-only', '--claude', path);
    assert.equal(waiting.reason, 'claude-desktop-waiting');
    assert.equal(waiting.quota, undefined);
  }
  assert.equal((await run('--quota-only')).reason, 'claude-statusline-required');
});

test('Claude Desktop recupera el mismo informe al volver la CLI sin cruzar cuentas', async t => {
  const { login, run, desktop, cli } = await claudeFixture(t);
  const monitor = () => run('--desktop-stream', '--watch', '--samples', '1', '--details', '--session-view');
  const t0 = Date.now() - 60000;
  await desktop([{ t: t0, org: 'personal', u: { sd: 39 } }]);
  await writeFile(cli, process.platform === 'win32' ? '@echo off\r\nexit /b 1\r\n' : '#!/bin/sh\nexit 1\n');
  const anonymous = await monitor();
  assert.equal(anonymous.quota?.source, 'claude-desktop');
  assert.equal(anonymous.accountComparable, false);
  await login('first', 'personal');
  const recovered = await monitor();
  assert.equal(recovered.quota?.observedAt, new Date(t0).toISOString());
  assert.notEqual(recovered.accountScope, anonymous.accountScope);
  assert.equal(recovered.accountComparable, false);
  await login('second', 'personal');
  assert.equal((await monitor()).reason, 'claude-account-changed');
  await desktop([{ t: t0 + 1000, org: 'personal', u: { sd: 14 } }]);
  assert.equal((await monitor()).quota?.windows[0].usedPercent, 14);
});

test('Claude Desktop diferencia un informe ilegible y una organización distinta de la espera normal', async t => {
  const { login, run, desktop } = await claudeFixture(t);
  await login('demo', 'mine');
  const now = Date.now();
  const read = () => run('--quota-only');
  await desktop([]);
  assert.equal((await read()).reason, 'claude-desktop-waiting');
  await desktop([{ t: now, u: { sd: 101 } }]);
  assert.equal((await read()).reason, 'claude-desktop-unreadable');
  await desktop([{ t: now - 3 * 3600000, org: 'mine', u: { sd: 21 } }]);
  const previous = await read();
  assert.equal(previous.reason, 'claude-desktop-stale');
  assert.equal(previous.lastReportAt, new Date(now - 3 * 3600000).toISOString());
  assert.equal(previous.quota, undefined);
  await desktop([{ t: now, org: 'different', u: { sd: 99 } }], true);
  const rejected = await read();
  assert.equal(rejected.reason, 'claude-account-mismatch');
  assert.equal(rejected.lastReportAt, undefined);
  assert.equal(rejected.quota, undefined);
  assert.ok(!JSON.stringify(rejected).includes('different'));
});

test('Claude usa la hora de cachedUsageUtilization y la captura más nueva sin mezclar ventanas', async t => {
  const { profile, home, desktop, run } = await claudeFixture(t);
  const now = Date.now();
  const fetchedAtMs = now - 60000;
  const reset = new Date(now + 3600_000).toISOString();
  const cache = (time, accountUuid) => writeFile(join(profile, '.claude.json'), '\ufeff' + JSON.stringify({
    oauthAccount: { accountUuid }, other: 'private-data',
    cachedUsageUtilization: { fetchedAtMs: time, utilization: {
      five_hour: { utilization: 11, resets_at: reset },
      seven_day: { utilization: 51, resets_at: new Date(now + 86400_000).toISOString() },
      seven_day_sonnet: { utilization: 66, resets_at: reset },
    } },
  }));
  await cache(fetchedAtMs, 'demo');
  await desktop([{ t: now - 9 * 60000, u: { sd: 46 } }]);
  const result = await run('--quota-only');
  assert.equal(result.quota?.source, 'claude-cache');
  assert.equal(result.quota.observedAt, new Date(fetchedAtMs).toISOString());
  assert.deepEqual(result.quota.windows.map(w => w.usedPercent), [11, 51]);
  assert.equal(result.quota.windows[0].resetsAt, reset);
  assert.doesNotMatch(JSON.stringify(result), /private-data/);
  await writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: now - 5000, rate_limits: { seven_day: { used_percentage: 54, resets_at: reset } },
  }));
  assert.equal((await run('--quota-only')).quota.source, 'claude-statusline');
  await cache(now, 'other');
  assert.equal((await run('--quota-only')).quota.source, 'claude-statusline');
  await cache(undefined, 'demo');
  assert.equal((await run('--quota-only')).quota.source, 'claude-statusline');
  await cache(now, 'demo');
  assert.equal((await run('--quota-only')).quota.source, 'claude-cache');
});

test('La identidad de Claude separa usuarios con una misma organización', () => {
  const status = email => parseClaudeAuthStatus(JSON.stringify({ loggedIn: true, email, orgId: 'team' }));
  assert.notEqual(status('owner@example.test').accountId, status('other@example.test').accountId);
});

test('El lector local de Claude descarta conflictos de organización antes de elegir una captura', async t => {
  const { login, profile, desktop, run } = await claudeFixture(t);
  const now = Date.now();
  await login('demo', 'team');
  const cache = oauthAccount => writeFile(join(profile, '.claude.json'), JSON.stringify({
    oauthAccount, cachedUsageUtilization: { fetchedAtMs: now,
      utilization: { seven_day: { utilization: 77, resets_at: now + 3600_000 } } },
  }));
  await cache({ accountUuid: 'demo', organizationUuid: 'other' });
  assert.equal((await run('--quota-only')).reason, 'claude-account-mismatch');
  await desktop([{ t: now - 20_000, org: 'team', u: { sd: 18 } }]);
  await desktop([{ t: now - 10_000, org: 'other', u: { sd: 31 } }], true);
  assert.equal((await run('--quota-only')).quota?.windows[0].usedPercent, 18);
  await cache({ organizationUuid: 'team' });
  assert.equal((await run('--quota-only')).quota?.source, 'claude-cache');
});

test('Claude conserva las ventanas vencidas de statusLine y caché sin mostrarlas como saldo actual', async t => {
  const { home, profile, run, login } = await claudeFixture(t);
  const day = 86400_000;
  const now = Date.now();
  const time = now - 18 * day;
  const weekly = { used_percentage: 68, resets_at: time + day };
  const bridge = seven_day => writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: time, rate_limits: { seven_day },
  }));
  const cache = async seven_day => writeFile(join(profile, '.claude.json'), JSON.stringify({
    oauthAccount: { accountUuid: 'demo' }, cachedUsageUtilization: {
      fetchedAtMs: now - 6 * 3600_000, utilization: {
        five_hour: { utilization: 42, resets_at: now - 3 * 3600_000 }, seven_day,
      },
    },
  }));
  const weeks = r => r.analytics.periods['30d'].quotaHierarchy;
  await bridge(weekly);
  await cache();
  const closed = await run();
  assert.equal(closed.type, 'collection-error');
  assert.equal(closed.quota, undefined);
  assert.equal((await run('--quota-only')).quota, undefined);
  assert.equal(weeks(closed).find(w => w.hasOfficialWeek)?.usedPct, 68);
  assert.deepEqual(weeks(closed).flatMap(w => w.blocks5h).map(w => w.usedPct), [42]);
  await cache({ utilization: 12, resets_at: now + day });
  const mixed = await run();
  assert.deepEqual(mixed.quota.windows.map(w => w.minutes), [10080]);
  assert.deepEqual(weeks(mixed).flatMap(w => w.blocks5h).map(w => w.usedPct), [42]);
  await run(...monitorArgs);
  await rm(join(home, STATUSLINE_QUOTA_FILENAME));
  await rm(join(profile, '.claude.json'));
  const restored = await run();
  assert.equal(restored.quota, undefined);
  assert.deepEqual(weeks(restored).filter(w => w.hasOfficialWeek).map(w => w.usedPct).sort(), [12, 68]);
  assert.deepEqual(weeks(restored).flatMap(w => w.blocks5h).map(w => w.usedPct), [42]);
  await bridge(weekly);
  await login('second');
  const switched = await run();
  assert.equal(weeks(switched).filter(w => w.hasOfficialWeek || w.blocks5h.length).length, 0);
});

test('Un saldo de Desktop conserva las ventanas fechadas de Claude Code con su medición original', async t => {
  const { home, profile, desktop, dir, run } = await claudeFixture(t);
  const now = Date.now();
  const hour = 3600_000;
  const week = new Date(now + 3 * 24 * hour).toISOString();
  await desktop([{ t: now - 1000, u: { fh: 25, sd: 78 } }], true);
  await writeFile(join(profile, '.claude.json'), JSON.stringify({
    cachedUsageUtilization: { fetchedAtMs: now - 10_000, utilization: { seven_day: { utilization: 72, resets_at: week } } },
  }));
  await writeFile(join(home, STATUSLINE_QUOTA_FILENAME), JSON.stringify({
    observedAt: now - 60_000, rate_limits: { five_hour: { used_percentage: 5, resets_at: now + hour } },
  }));
  await writeFile(join(dir, 'historic.jsonl'), JSON.stringify({
    timestamp: now - 6 * hour, rate_limits: { five_hour: { used_percentage: 83, resets_at: now - 5 * hour } },
  }) + '\n');
  const result = await run('--details', '--session-view');
  assert.equal(result.quota.source, 'claude-desktop');
  const weeks = result.analytics.periods['30d'].quotaHierarchy;
  assert.equal(weeks.find(w => w.hasOfficialWeek)?.usedPct, 72);
  assert.deepEqual(weeks.flatMap(w => w.blocks5h).map(w => w.usedPct).sort((a, b) => a - b), [5, 83]);
});

test('Desktop reparte solo cambios observados entre informes de la misma organización y los marca como estimados', async t => {
  const { login, dir, desktop, run } = await claudeFixture(t);
  await login('demo', 'org1');
  const end = Date.now() - 1000;
  const start = end - 300_000;
  const row = (t, sd, org = 'org1') => ({ t, org, u: { sd, fh: 35 } });
  const capture = async samples => {
    await desktop(samples, true);
    return run('--details', '--session-view');
  };
  const chat = async (sessionId, input_tokens, model = 'claude-sonnet-4-6') => {
    const message = (type, offset, fields) => JSON.stringify({ type, sessionId, cwd: dir, uuid: sessionId + type,
      timestamp: new Date(start + offset).toISOString(), message: { role: type, ...fields } }) + '\n';
    await writeFile(join(dir, sessionId + '.jsonl'), message('user', 5000, { content: 'Hola' })
      + message('assistant', 30000, { model, id: sessionId + '-call', content: [{ type: 'text', text: 'Listo' }],
        usage: { input_tokens, output_tokens: 0 } }));
  };
  await chat('a', 1000);
  await chat('b', 3000);
  const weekly = result => result.analytics.periods['30d'].quotaHierarchy;
  const turns = result => weekly(result).flatMap(w => w.directProjects.flatMap(p => p.chats.flatMap(chat => chat.items)));
  const samples = [row(end, 42), row(start, 38)];
  const result = await capture(samples);
  assert.equal(result.quota.windows[1].usedPercent, 42);
  const audit = await run('--audit-quota');
  assert.deepEqual(audit.undatedWeekly, { prompts: 2, estimatedPp: 4 });
  assert.ok(!audit.meters.some(row => row.minutes === 10080));
  assert.deepEqual(turns(result).map(t => t.estimatedWeekPp).sort(), [1, 3]);
  assert.ok(turns(result).every(t => t.dropWeek == null && t.estimateWeek.method === 'desktop-api'));
  assert.ok(weekly(result).every(w => !w.hasOfficialWeek && w.usedPct == null));
  assert.equal(weekly(result).flatMap(w => w.directProjects).reduce((s, p) => s + p.estimatedWeekPp, 0), 4);
  assert.ok(result.interactionDetails.turns.length > 0);
  for (const turn of result.interactionDetails.turns) {
    const impact = turn.quota.find(s => s.minutes === 10080);
    assert.equal(impact.estimate.method, 'desktop-api');
    assert.equal(impact.deltaPp, null);
    assert.equal(impact.accountDeltaPp, 4);
  }
  for (const invalid of [
    [row(start, 38), row(end, 20)],
    [row(start, 38, 'other'), row(end, 42)],
    [row(start, 38), row(start + 100000, 39, 'other'), row(end, 42)],
    [row(start - 3600_000, 38), row(end, 42)],
    [row(start, 38), row(start, 39), row(end, 42)],
    [row(start, 38), row(end, 38)],
  ]) assert.ok(turns(await capture(invalid)).every(t => !t.estimatedWeekPp));
  await chat('b', 3000, 'claude-unpriced-model');
  assert.ok(turns(await capture(samples)).every(t => !t.estimatedWeekPp));
  await chat('b', 3000);
  await login('demo');
  assert.ok(turns(await capture(samples)).every(t => !t.estimatedWeekPp));
});

test('Desktop conserva los intervalos previos a una migración sin unir, duplicar ni mezclar informes', async t => {
  const { login, dir, desktop, run } = await claudeFixture(t);
  await login('demo', 'org');
  const start = Date.now() - 600_000;
  const row = (type, offset, fields) => JSON.stringify({ type, sessionId: 'a', cwd: dir, uuid: type,
    timestamp: start + offset, message: { role: type, ...fields } }) + '\n';
  await writeFile(join(dir, 'a.jsonl'), row('user', 5000, { content: 'Hola' }) +
    row('assistant', 30000, { id: 'a-call', model: 'claude-sonnet-4-6', usage: { input_tokens: 1000 } }));
  const sample = (dt, sd, org = 'org') => ({ t: start + dt, org, u: { sd } });
  const old = [sample(0, 22), sample(120000, 24)];
  const newer = sample(240000, 29);
  const estimate = async (first, second) => {
    await desktop(first);
    await desktop(second, true);
    const result = await run('--details', '--session-view');
    assert.equal(result.quota.windows[0].usedPercent, 29);
    return result.interactionDetails.turns[0].quota.find(q => q.minutes === 10080).estimate?.pp;
  };
  assert.equal(await estimate(old, [newer]), 2);
  assert.equal(await estimate(old, [...old, newer]), 2);
  assert.equal(await estimate([old[0]], [old[1], newer]), undefined);
  assert.equal(await estimate([sample(0, 21)], [...old, newer]), undefined);
  assert.equal(await estimate(old, [sample(160000, 10, 'other'), newer]), undefined);
});

test('Desktop conserva el gasto histórico al vencer el saldo o reiniciarse el contador', async t => {
  const { login, dir, desktop, run } = await claudeFixture(t);
  await login('demo', 'org1');
  const start = Date.now() - 3 * 3600_000;
  const row = (type, offset, fields) => JSON.stringify({ type, sessionId: 'a', cwd: dir, uuid: type,
    timestamp: new Date(start + offset).toISOString(), message: { role: type, ...fields } }) + '\n';
  await writeFile(join(dir, 'a.jsonl'), row('user', 5000, { content: 'Hola' })
    + row('assistant', 30_000, { id: 'a-call', model: 'claude-sonnet-4-6', content: [{ type: 'text', text: 'Listo' }],
      usage: { input_tokens: 1000, output_tokens: 0 } }));
  const sample = (t, sd) => ({ t, org: 'org1', u: { sd } });
  const samples = [sample(start, 89), sample(start + 120_000, 91)];
  const read = async () => {
    await desktop(samples);
    const result = await run('--details', '--session-view');
    const weeks = result.analytics.periods['30d'].quotaHierarchy;
    assert.equal(weeks.flatMap(w => w.directProjects).reduce((sum, p) => sum + (p.estimatedWeekPp ?? 0), 0), 2);
    assert.ok(weeks.every(w => !w.hasOfficialWeek && w.usedPct == null));
    return result;
  };
  const stale = await read();
  assert.equal(stale.reason, 'claude-desktop-stale');
  assert.equal(stale.quota, undefined);
  samples.push(sample(Date.now() - 1000, 1));
  assert.equal((await read()).quota.windows[0].usedPercent, 1);
});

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
  await writeFile(join(home, 'claude-aabb.jsonl'), JSON.stringify({ ...frame, type: 'sample' }) + '\n');
  const saved = await readClaudeRecordings(home);
  assert.equal(saved.length, 1);
  assert.deepEqual(claudeQuotaPoints(saved), []);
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

test('Claude completa el mes por tandas y solo bloquea intervalos afectados por archivos pendientes', async t => {
  const { home, dir } = await claudeFixture(t);
  const now = Date.now();
  const day = 86400_000;
  const salt = randomBytes(32);
  const workspace = { fileCache: new Map() };
  const read = () => recentClaudeHistory(home, salt, false, workspace);
  const older = join(dir, 'previous.jsonl');
  await writeFile(older, JSON.stringify({ timestamp: now - 33 * day,
    rate_limits: { seven_day: { used_percentage: 11, resets_at: now - 28 * day } } }) + '\n');
  const date = new Date(now - 33 * day);
  await utimes(older, date, date);
  for (let i = 0; i < 512; i += 16) {
    await Promise.all(Array.from({ length: 16 }, (_, j) =>
      writeFile(join(dir, 'chat-' + (i + j) + '.jsonl'), '{}\n')));
  }
  const first = await read();
  assert.equal(first.coverage.discoveredFiles, 513);
  assert.ok(first.coverage.scannedFiles < first.coverage.discoveredFiles);
  assert.ok(Math.abs(first.coverage.quotaGapThrough - date.getTime()) < 2);
  const next = await read();
  assert.equal(next.coverage.scannedFiles, 513);
  assert.equal(next.coverage.quotaGapThrough, null);
  assert.deepEqual(next.snapshots.map(s => s.usedPercent), [11]);
  assert.equal((await read()).turns, next.turns);
  const old = new Date(now - 40 * day);
  await utimes(older, old, old);
  assert.equal((await read()).snapshots.length, 0);
  assert.ok(!workspace.fileCache.has(older));
});

test('Claude reconoce la cobertura incompleta hasta que termine la escritura del último evento', async t => {
  const { file, read, user, assistant } = await claudeTranscript(t);
  const row = assistant('a', 20);
  await writeFile(file, user('prompt') + row.slice(0, 30));
  const partial = await read();
  assert.ok(Number.isFinite(partial.coverage.quotaGapThrough));
  assert.equal(partial.requests.size, 0);
  await appendFile(file, row.slice(30));
  const whole = await read();
  assert.equal(whole.coverage.quotaGapThrough, null);
  assert.equal(whole.requests.size, 1);
  await appendFile(file, '{invalid}\n');
  const invalid = await read();
  assert.equal(invalid.coverage.malformedLines, 1);
  assert.ok(Number.isFinite(invalid.coverage.quotaGapThrough));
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

test('los benchmarks distinguen Muy alto de Máximo según la familia y versión de Claude Code', async () => {
  const levels = ['low', 'medium', 'high', 'xhigh', 'max'];
  const models = readClaudeModels();
  const efforts = id => models.find(model => model.id === id)?.efforts.map(e => e.id);
  for (const id of ['claude-opus-5-5', 'claude-sonnet-5-5', 'claude-fable-5-2', 'claude-haiku-5-5'])
    assert.deepEqual(efforts(id), levels, id);
  for (const id of ['claude-opus-4-6', 'claude-sonnet-4-6'])
    assert.deepEqual(efforts(id), ['low', 'medium', 'high', 'max'], id);
  assert.deepEqual(efforts('claude-haiku-4-5'), ['low', 'medium', 'high']);

  for (const id of ['claude-opus-4-7', 'claude-sonnet-5']) {
    const discovered = await discoverClaudeModels({ env: { ANTHROPIC_MODEL: id } });
    assert.deepEqual(discovered.find(model => model.id === id)?.efforts.map(e => e.id), levels, id);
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
        'claude-sonnet-5-6': { standard: { input: 3, output: 15 } },
        'claude-mythos-preview': { standard: { input: 8, output: 40 } },
      },
    }), 'utf8');

    // Local settings.json + recent JSONL session with brand-new user-active models
    await writeFile(join(claudeHome, 'settings.json'), JSON.stringify({
      model: 'claude-sonnet-6-0-20270115',
    }), 'utf8');
    await writeFile(join(projDir, 'recent.jsonl'), [
      JSON.stringify({ type: 'assistant', message: { model: 'claude-opus-5-6' } }),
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
    for (const [id, source] of [['claude-opus-5-6', 'local'], ['claude-sonnet-5-6', 'pricing']]) {
      const model = parsed.models.find(m => m.id === id);
      assert.equal(model.source, source);
      assert.deepEqual(model.efforts.map(e => e.id), ['low', 'medium', 'high', 'xhigh', 'max'], id);
      assert.ok(model.efforts.every(e => e.variant === id));
    }
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});
