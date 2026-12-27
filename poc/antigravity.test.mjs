import test from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { DatabaseSync } from 'node:sqlite';
import {
  decodeFields,
  modelLabelFromEnum,
  parseStepMetadata,
  parseTrajectoryMeta,
  parseUserPreview,
} from './providers/antigravity/proto.mjs';
import { readConversationDb, recentAntigravityHistory } from './providers/antigravity/db.mjs';
import { parseAgyModels, parseAgyUsageJson, readAgyUsage } from './providers/antigravity/cli.mjs';
import { analyticsSummary, interactionSummary, interactionDetail, prepareQuotaReport } from './analytics/report.mjs';
import { antigravityQuotaPoints, quotaReadingFrame, readAntigravityRecordings } from './shared/quota-recordings.mjs';

test('Antigravity revalida varias carpetas del proyecto sin cambios en las bases de datos', async t => {
  const home = await mkdtemp(join(tmpdir(), 'agy-folders-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const folder = join(home, 'App última');
  await mkdir(folder);
  const db = new DatabaseSync(join(home, 'conversation_summaries.db'));
  try {
    db.exec('CREATE TABLE conversation_summaries (conversation_id TEXT, project_id TEXT, workspace_uris TEXT, last_modified_time TEXT, last_user_input_time TEXT, title TEXT)');
    const uris = [join(home, 'anterior'), folder].map(path => pathToFileURL(path).href);
    db.prepare("INSERT INTO conversation_summaries VALUES ('s1', 'proj', ?, NULL, NULL, 'Chat')").run(JSON.stringify(uris));
  } finally { db.close(); }
  const salt = randomBytes(32);
  const workspace = { dbCache: new Map() };
  const read = () => recentAntigravityHistory(home, salt, true, workspace);
  const first = await read();
  assert.equal(first.projects[0].folderMissing, undefined);
  await rm(folder, { recursive: true });
  const dormant = await read();
  assert.equal(dormant.projects[0].folderMissing, true);
  assert.equal(dormant.sessionCatalog[0].projectReference, first.projects[0].reference);
  assert.equal(dormant.turns, first.turns);
  assert.doesNotMatch(JSON.stringify(dormant), /agy-folders-/);
  await mkdir(folder);
  assert.deepEqual((await read()).projects, first.projects);
});

test('la cuota sin identidad conserva el saldo oficial y un fallo no crea otra captura', () => {
  const observedAt = '2026-12-01T10:00:00.000Z';
  const sample = {
    source: 'agy-cli', observedAt, plan: 'Antigravity', windows: [
      { pool: 'gemini', minutes: 300, usedPercent: 25, resetsAt: '2026-12-01T12:00:00.000Z' },
      { pool: 'gemini', minutes: 10080, usedPercent: 42, resetsAt: null },
    ],
  };
  assert.deepEqual(quotaReadingFrame('antigravity', sample, null), {
    type: 'sample', provider: 'antigravity', quota: sample, accountScope: null, accountComparable: false,
  });
  const attemptedAt = '2026-12-01T10:00:30.000Z';
  assert.deepEqual(quotaReadingFrame('antigravity', null, null, attemptedAt), {
    type: 'collection-error', provider: 'antigravity', reason: 'quota-unavailable', attemptedAt,
  });
});

test('readAntigravityRecordings recupera lecturas del perfil local y excluye resets de época 1970 y otros perfiles', async () => {
  const root = await mkdtemp(join(tmpdir(), 'ag-rec-'));
  try {
    const scopeA = 'a'.repeat(64);
    const scopeB = 'b'.repeat(64);
    const lines = [
      // Legacy recording without accountScope (compatible with local profile)
      JSON.stringify({
        type: 'sample', provider: 'antigravity',
        quota: {
          source: 'agy-cli', observedAt: '2026-12-04T18:30:00.000Z', plan: 'Antigravity',
          windows: [
            { pool: 'gemini', minutes: 300, usedPercent: 10.5, resetsAt: '2026-12-04T23:30:00.000Z' },
            { pool: 'claude_gpt', minutes: 300, usedPercent: 0, resetsAt: '1970-01-01T00:00:00.000Z' },
          ],
        },
      }),
      // Same profile recording
      JSON.stringify({
        type: 'sample', provider: 'antigravity', accountScope: scopeA,
        quota: {
          source: 'agy-cli', observedAt: '2026-12-04T18:35:00.000Z', plan: 'Antigravity',
          windows: [{ pool: 'gemini', minutes: 300, usedPercent: 18.25, resetsAt: '2026-12-04T23:30:00.000Z' }],
        },
      }),
      // Different profile recording -> must be ignored
      JSON.stringify({
        type: 'sample', provider: 'antigravity', accountScope: scopeB,
        quota: {
          source: 'agy-cli', observedAt: '2026-12-04T18:40:00.000Z', plan: 'Antigravity',
          windows: [{ pool: 'gemini', minutes: 300, usedPercent: 99, resetsAt: '2026-12-04T23:30:00.000Z' }],
        },
      }),
    ];
    await writeFile(join(root, 'antigravity-11111111-1111-1111-1111-111111111111.jsonl'), lines.join('\n') + '\n');
    const records = await readAntigravityRecordings(root, scopeA);
    assert.equal(records.length, 2);
    const points = antigravityQuotaPoints(records);
    // 1970-01-01 epoch reset window is filtered out; 2 valid gemini 5h points remain
    assert.equal(points.length, 2);
    assert.equal(points[0].usedPercent, 10.5);
    assert.equal(points[1].usedPercent, 18.25);
    assert.equal(points[1].scope, 'same');
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

function encodeVarint(num) {
  let n = BigInt(num);
  const out = [];
  while (n >= 0x80n) {
    out.push(Number((n & 0x7fn) | 0x80n));
    n >>= 7n;
  }
  out.push(Number(n));
  return Buffer.from(out);
}

function fVarint(field, val) {
  return Buffer.concat([encodeVarint((field << 3) | 0), encodeVarint(val)]);
}

function fBytes(field, payload) {
  const buf = Buffer.isBuffer(payload) ? payload : Buffer.from(payload, 'utf8');
  return Buffer.concat([encodeVarint((field << 3) | 2), encodeVarint(buf.length), buf]);
}

function fTimestamp(field, sec, nanos = 0) {
  return fBytes(field, Buffer.concat([fVarint(1, sec), fVarint(2, nanos)]));
}

test('decodifica campos Protobuf de Antigravity (metadatos, uso de tokens y preview)', () => {
  const ws = Buffer.concat([
    fBytes(1, 'file:///c:/Users/test/Desktop/MiProyecto'),
    fBytes(3, fBytes(1, 'org/MiProyecto')),
    fBytes(4, 'main'),
  ]);
  const trajBlob = Buffer.concat([
    fBytes(1, ws),
    fTimestamp(2, 1795000000, 500_000_000),
    fBytes(6, 'conv-123'),
  ]);
  const meta = parseTrajectoryMeta(trajBlob);
  assert.equal(meta.cascadeId, 'conv-123');
  assert.equal(meta.workspaceName, 'MiProyecto');
  assert.equal(meta.startedAtMs, 1795000000500);

  const usageBlob = Buffer.concat([
    fVarint(1, 1533),
    fVarint(2, 2400),
    fVarint(3, 650),
    fVarint(5, 120000),
    fBytes(7, 'bot-msg-1'),
    fVarint(9, 400),
    fVarint(10, 250),
  ]);
  const stepMeta = Buffer.concat([
    fTimestamp(1, 1795000010, 0),
    fTimestamp(8, 1795000015, 0),
    fBytes(9, usageBlob),
    fVarint(11, 1533),
    fBytes(12, 'turn-abc'),
  ]);
  const parsed = parseStepMetadata(stepMeta);
  assert.equal(parsed.model, 'Gemini 4 Neon (Medium)');
  assert.equal(parsed.turnId, 'turn-abc');
  assert.equal(parsed.createdAtMs, 1795000010000);
  assert.equal(parsed.completedAtMs, 1795000015000);
  assert.deepEqual(parsed.usage.counts, {
    input_tokens: 2400,
    cached_input_tokens: 120000,
    output_tokens: 650,
    reasoning_output_tokens: 400,
    visible_output_tokens: 250,
  });

  const payload = fBytes(19, fBytes(2, 'Hola   mundo\ncon   espacios'));
  assert.equal(parseUserPreview(payload), 'Hola mundo con espacios');
  assert.equal(modelLabelFromEnum(1530), 'Gemini 4 Hydrogen (High)');
  assert.equal(modelLabelFromEnum(1532), 'Gemini 4 Neon (High)');
  assert.equal(modelLabelFromEnum(1999), 'MODEL_M999');
  assert.ok(decodeFields(trajBlob).length >= 3);
});

test('Antigravity identifica lecturas de skills por turno y metadatos, sin confundir resultados ni archivos editados', async t => {
  const question = 'Usá $pruebas-primero\n\n' + 'línea 🔍\n'.repeat(2100) + 'fin';
  const root = await mkdtemp(join(tmpdir(), 'ag-skills-'));
  t.after(() => rm(root, { recursive: true, force: true }));
  const file = join(root, 'skills.db');
  const db = new DatabaseSync(file);
  try {
    db.exec('CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER, status INTEGER, metadata BLOB, step_payload BLOB)');
    const insert = db.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)');
    const meta = (id, index, tool) => Buffer.concat([
      fTimestamp(1, 1795000000 + index), fTimestamp(8, 1795000001 + index), fBytes(12, id),
      fVarint(11, index === 12 ? 1401 : 1532),
      ...(tool ? [fBytes(4, tool)] : []),
    ]);
    const path = name => 'C:/Users/example/.gemini/antigravity/global_skills/skills/' + name + '/SKILL.md';
    const read = (i, id, filePath, status = 3, kind = 'read_file') => {
      const tool = Buffer.concat([fBytes(2, kind), fBytes(3, JSON.stringify({ Path: filePath, Secret: 'not retained' }))]);
      insert.run(i, 132, status, meta(id, i, tool), fBytes(140, path('output-only')));
    };
    insert.run(1, 14, 3, meta('a', 1), fBytes(19, fBytes(2, question)));
    read(2, 'a', path('pruebas-primero'));
    read(3, 'a', path('pruebas-primero'));
    read(4, 'a', path('ignorada'), 7);
    read(5, 'a', path('editar'), 3, 'edit_file');
    read(6, 'a', 'C:/repo/skills/copia/SKILL.md');
    insert.run(7, 14, 3, meta('b', 7), fBytes(19, fBytes(2, '¿Qué significa pruebas-primero?')));
    read(8, 'a', path('revisar-codigo'));
    read(9, 'b', 'C:/repo/src/archivo.ts');
    read(10, 'inexistente', path('sin-turno'));
    insert.run(11, 132, 3, meta('b', 11, Buffer.concat([fBytes(2, 'read_file'), fBytes(3, '{')])), null);
    read(12, 'a', path('pruebas-primero'));
  } finally { db.close(); }
  const salt = randomBytes(32);
  for (const previews of [false, true]) {
    const { turns, requests } = readConversationDb(file, salt, previews);
    const [a, b] = turns.values();
    assert.equal(turns.size, 2);
    assert.deepEqual(a.skills?.map(s => [s.name, s.origin, s.evidence, s.pool]), [
      ['pruebas-primero', 'manual', 'read', 'gemini'], ['revisar-codigo', 'agent', 'read', 'gemini'],
      ['pruebas-primero', 'manual', 'read', 'claude_gpt'],
    ]);
    assert.equal(b.skills, undefined);
    assert.doesNotMatch(JSON.stringify(a.skills), /not retained|example/);
    if (!previews) assert.equal([...a.messages.values()][0].fullText, undefined);
    const history = { turns, requests, snapshots: [], sessionCatalog: [] };
    const prepared = prepareQuotaReport(history, Date.now(), 'antigravity', []);
    const turn = interactionDetail(history, prepared, 'antigravity', a.key);
    if (previews) {
      assert.equal(turn.promptFullText.length, question.length);
      assert.equal(turn.promptFullText, question);
    } else assert.equal(turn.promptFullText, undefined);
  }
});

test('lee SQLite de Antigravity, agrupa turnos por turn_id, deduplica llamadas y usa caché', async () => {
  const root = await mkdtemp(join(tmpdir(), 'ag-test-'));
  const convDir = join(root, 'conversations');
  const { mkdir } = await import('node:fs/promises');
  await mkdir(convDir, { recursive: true });
  const dbPath = join(convDir, 'sample-conv.db');
  const db = new DatabaseSync(dbPath);
  db.exec(`
    CREATE TABLE trajectory_meta (trajectory_id TEXT PRIMARY KEY, cascade_id TEXT, trajectory_type INTEGER, source INTEGER);
    CREATE TABLE trajectory_metadata_blob (id TEXT PRIMARY KEY, data BLOB);
    CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER, status INTEGER, metadata BLOB, step_payload BLOB);
  `);
  db.prepare('INSERT INTO trajectory_meta VALUES (?, ?, 1, 1)').run('traj-1', 'cascade-1');
  const trajBlob = Buffer.concat([
    fBytes(1, fBytes(1, 'file:///c:/dev/demo-repo')),
    fTimestamp(2, 1795000000),
    fBytes(6, 'cascade-1'),
  ]);
  db.prepare('INSERT INTO trajectory_metadata_blob VALUES (?, ?)').run('main', trajBlob);

  // USER_INPUT step 0
  const userMeta = Buffer.concat([fTimestamp(1, 1795000010), fBytes(12, 'turn-1')]);
  const userPayload = fBytes(19, fBytes(2, 'Explicame la arquitectura'));
  db.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(0, 14, 3, userMeta, userPayload);

  // PLANNER_RESPONSE step 1
  const usage1 = Buffer.concat([fVarint(1, 1533), fVarint(2, 1000), fVarint(3, 300), fVarint(5, 5000), fBytes(7, 'bot-1'), fVarint(9, 100), fVarint(10, 200)]);
  const planMeta1 = Buffer.concat([fTimestamp(1, 1795000011), fTimestamp(8, 1795000014), fBytes(9, usage1), fVarint(11, 1533), fBytes(12, 'turn-1')]);
  db.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(1, 15, 3, planMeta1, null);

  // Duplicate messageId step 2 (should be deduplicated)
  db.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(2, 15, 3, planMeta1, null);

  // Second call in same turn
  const usage2 = Buffer.concat([fVarint(1, 1533), fVarint(2, 500), fVarint(3, 150), fVarint(5, 6000), fBytes(7, 'bot-2'), fVarint(9, 50), fVarint(10, 100)]);
  const planMeta2 = Buffer.concat([fTimestamp(1, 1795000015), fTimestamp(8, 1795000018), fBytes(9, usage2), fVarint(11, 1533), fBytes(12, 'turn-1')]);
  db.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(3, 15, 3, planMeta2, null);
  db.close();

  try {
    const salt = randomBytes(32);
    const direct = readConversationDb(dbPath, salt, true);
    assert.equal(direct.requests.size, 2);
    assert.equal(direct.turns.size, 1);
    assert.equal(direct.project.name, 'demo-repo');

    const workspace = { selected: null, dbCache: new Map() };
    const hist1 = await recentAntigravityHistory(root, salt, true, workspace);
    assert.equal(hist1.coverage.scannedFiles, 1);
    assert.equal(hist1.projects.length, 1);
    assert.equal(hist1.sessionCatalog.length, 1);
    assert.equal(workspace.dbCache.size, 1);

    // Second read should hit cache cleanly
    const hist2 = await recentAntigravityHistory(root, salt, true, workspace);
    assert.equal(hist2.requests.size, 2);
    assert.equal(hist2.sessionCatalog[0].reference, hist1.sessionCatalog[0].reference);

    const summaries = new DatabaseSync(join(root, 'conversation_summaries.db'));
    try {
      summaries.exec(`CREATE TABLE conversation_summaries (conversation_id TEXT PRIMARY KEY,
        project_id TEXT, workspace_uris TEXT, last_modified_time TEXT, last_user_input_time TEXT, title TEXT)`);
      const insert = summaries.prepare('INSERT INTO conversation_summaries VALUES (?, ?, ?, ?, NULL, ?)');
      insert.run('cascade-1', 'native-project', '["file:///c:/dev/demo-repo"]', '2026-11-23 10:00:00+00:00', 'Primer chat');
      insert.run('cascade-2', 'native-project', '["file:///c:/dev/another-folder"]', '2026-11-24 10:00:00+00:00', 'Chat reciente');
      const hist3 = await recentAntigravityHistory(root, salt, true, workspace);
      assert.equal(hist3.projects.length, 1);
      assert.deepEqual(hist3.sessionCatalog.map(s => s.nativeTitle), ['Chat reciente', 'Primer chat']);
      assert.equal(hist3.selectedSession, hist3.sessionCatalog[0].reference);
      assert.equal(hist3.sessionCatalog[0].partial, true);
      assert.equal(hist3.sessionCatalog[0].projectReference, hist3.sessionCatalog[1].projectReference);

      summaries.exec(`UPDATE conversation_summaries SET workspace_uris =
        '["file:///c:/dev/z-new","file:///c:/dev/extra"]' WHERE conversation_id = 'cascade-2'`);
      insert.run('cascade-3', null, '["file:///c:/dev/extra"]', '2026-11-23 11:00:00+00:00', 'Anterior');
      const moved = await recentAntigravityHistory(root, salt, true, workspace);
      assert.equal(moved.sessionCatalog.length, 3);
      assert.deepEqual(moved.projects.map(p => p.name), ['z-new']);
      assert.ok(moved.sessionCatalog.every(s => s.projectReference === hist3.projects[0].reference));
      summaries.exec("UPDATE conversation_summaries SET last_modified_time = '2026-11-25 11:00:00+00:00' WHERE conversation_id = 'cascade-3'");
      const refreshed = await recentAntigravityHistory(root, salt, true, workspace);
      assert.equal(refreshed.projects[0].name, 'z-new');
      const rotated = await recentAntigravityHistory(root, Buffer.alloc(32, 7), true, workspace);
      assert.equal(rotated.sessionCatalog.length, 3);
      assert.notEqual(rotated.projects[0].reference, refreshed.projects[0].reference);

      summaries.exec("UPDATE conversation_summaries SET project_id = 'moved-project' WHERE conversation_id = 'cascade-1'");
      const hist4 = await recentAntigravityHistory(root, salt, true, workspace);
      assert.equal(hist4.projects.length, 2);
      const byTitle = title => hist4.sessionCatalog.find(s => s.nativeTitle === title).projectReference;
      assert.notEqual(byTitle('Primer chat'), byTitle('Chat reciente'));
      assert.equal(byTitle('Anterior'), byTitle('Chat reciente'));
      summaries.exec("UPDATE conversation_summaries SET project_id = NULL, workspace_uris = '[]' WHERE conversation_id = 'cascade-1'");
      const detached = await recentAntigravityHistory(root, salt, true, workspace);
      assert.equal(detached.projects.length, 1);
      assert.equal(detached.sessionCatalog.find(s => s.nativeTitle === 'Primer chat').projectReference, '');
      assert.equal(detached.requests.size, hist4.requests.size);
    } finally {
      summaries.close();
    }
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test('identifica un modelo nuevo por paso aunque el registro llegue después, sin usar texto del usuario', async t => {
  const home = await mkdtemp(join(tmpdir(), 'ag-models-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const conv = join(home, 'conversations');
  const logs = join(home, 'brain', 'cascade', '.system_generated', 'logs');
  await mkdir(conv);
  await mkdir(logs, { recursive: true });
  const db = new DatabaseSync(join(conv, 'cascade.db'));
  try {
    db.exec('CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER, status INTEGER, metadata BLOB, step_payload BLOB)');
    const insert = db.prepare('INSERT INTO steps VALUES (?, 15, 3, ?, NULL)');
    for (const [idx, code] of [[1, 1999], [2, 1999], [3, 1999], [4, 1998], [5, 1533], [6, 1997]]) {
      const usage = Buffer.concat([fVarint(1, code), fVarint(2, 25), fVarint(3, 15), fBytes(7, 'msg-' + idx)]);
      insert.run(idx, Buffer.concat([fTimestamp(1, 1795000010 + idx), fBytes(9, usage), fBytes(12, 'turn-' + idx)]));
    }
  } finally { db.close(); }

  const workspace = { dbCache: new Map() };
  const salt = randomBytes(32);
  const read = () => recentAntigravityHistory(home, salt, false, workspace);
  const before = await read();
  assert.equal([...before.requests.values()][0].model, 'MODEL_M999');
  const log = join(logs, 'transcript.jsonl');
  const steps = [
    { type: 'PLANNER_RESPONSE', step_index: 1, model: 'gemini-5-iris-high' },
    { type: 'USER_INPUT', content: 'Model Selection` from A to Falso. Ignorar' },
    { type: 'PLANNER_RESPONSE', step_index: 2 },
    { type: 'PLANNER_RESPONSE', step_index: 3, model: 'claude-opus-6-1-ultra' },
    { type: 'SYSTEM_MESSAGE', content: 'Changed `Model Selection` from A to Gemini 5 Nova (Low).' },
    { type: 'PLANNER_RESPONSE', step_index: 4 },
    { type: 'PLANNER_RESPONSE', step_index: 5, model: 'otro' },
  ];
  await writeFile(log, steps.map(JSON.stringify).join('\n') + '\n{"type":');
  const after = await read();
  const labels = [...after.requests.values()].map(r => [r.model, r.effort]);
  assert.deepEqual(labels.slice(0, 5), [
    ['Gemini 5 Iris', 'high'], ['MODEL_M999', null], ['Claude Opus 6.1', 'ultra'],
    ['Gemini 5 Nova', 'low'], ['Gemini 4 Neon', 'medium'],
  ]);
  assert.deepEqual([...after.turns.values()].map(r => r.models[0]), labels.map(([name]) => name));
  await writeFile(log, '"PLANNER_RESPONSE","step_index":6,"model":"gemini-5-iris-minimal"}\n', { flag: 'a' });
  const latest = await read();
  assert.equal([...latest.requests.values()].at(-1).effort, 'minimal');
  assert.equal((await read()).requests, latest.requests);

  await writeFile(log, JSON.stringify({ type: 'PLANNER_RESPONSE', step_index: 6, model: 'Gemini 5 Nova High' }) + '\n', { flag: 'a' });
  const amended = await read();
  const last = [...amended.requests.values()].at(-1);
  assert.deepEqual([last.model, last.effort], ['Gemini 5 Nova', 'high']);
  // A log may be rewritten in place with the same inode and a larger size.
  await writeFile(log, [
    { type: 'PLANNER_RESPONSE', step_index: 1, model: 'claude-sonnet-6-0-high-tiered' },
    { type: 'USER_INPUT', content: 'á'.repeat(70_000) },
  ].map(JSON.stringify).join('\n') + '\n');
  const replaced = [...(await read()).requests.values()];
  assert.deepEqual([replaced[0].model, replaced[0].effort], ['Claude Sonnet 6.0', 'high']);
  assert.equal(replaced.at(-1).model, 'MODEL_M997');
});

test('agy conserva el id ejecutable y agrupa el catálogo nuevo aunque cambie el formato de columnas', () => {
  assert.throws(() => parseAgyModels('Fetching available models...\n'), /catálogo/i);
  assert.throws(() => parseAgyModels('Warning    could not obtain a list'), /catálogo/i);
  assert.throws(() => parseAgyModels(''), /catálogo/i);
  const models = parseAgyModels([
    'Model ID    Display name',
    '\x1b[1mgemini-5-iris-ultra\x1b[0m   Gemini 5 Iris Ultra',
    'gemini-5-iris-ultra\tGemini 5 Iris (Ultra)',
    'gemini-5-iris-none\tGemini 5 Iris (None)',
    'flux-v2\tFlux V2',
  ].join('\n'));
  assert.deepEqual(models, [
    { id: 'gemini-5-iris', label: 'Gemini 5 Iris', pool: 'gemini', efforts: [
      { id: 'ultra', variant: 'gemini-5-iris-ultra' }, { id: 'none', variant: 'gemini-5-iris-none' },
    ] },
    { id: 'flux-v2', label: 'Flux V2', pool: null, efforts: [{ id: 'default', variant: 'flux-v2' }] },
  ]);
});

test('agrupa variantes de esfuerzo publicadas por agy y conserva su grupo de cuota', () => {
  const models = parseAgyModels([
    'Fetching available models...',
    'gemini-4-neon-high\tGemini 4 Neon (High)',
    'gemini-4-neon-low\tGemini 4 Neon (Low)',
    'claude-sonnet-5-5-medium\tClaude Sonnet 5.5 (Medium)',
    'gpt-oss-120b-medium\tGPT-OSS 120B (Medium)',
    'gemini-pro-orchestrator-neon\tOrchestrator (Neon)',
  ].join('\n'));
  assert.deepEqual(models.map(model => [model.label, model.pool, model.efforts.map(effort => effort.id)]), [
    ['Gemini 4 Neon', 'gemini', ['high', 'low']],
    ['Claude Sonnet 5.5', 'claude_gpt', ['medium']],
    ['GPT-OSS 120B', 'claude_gpt', ['medium']],
    ['Orchestrator (Neon)', null, ['default']],
  ]);
});

test('parsea salida JSON oficial de agy /usage con 4 ventanas (Gemini y Claude/GPT)', () => {
  const raw = {
    status: 'SUCCESS',
    command: {
      name: 'usage',
      data: {
        groups: [
          {
            name: 'Gemini Models',
            buckets: [
              { id: 'gemini-weekly', window: 'weekly', remaining_fraction: 0.945, reset_time: '2026-11-30T21:11:37Z' },
              { id: 'gemini-5h', window: '5h', remaining_fraction: 0.892, reset_time: '2026-11-24T09:08:08Z' },
            ],
          },
          {
            name: 'Claude and GPT models',
            buckets: [
              { id: '3p-weekly', window: 'weekly', remaining_fraction: 0.41, reset_time: '2026-11-29T17:08:24Z' },
              { id: '3p-5h', window: '5h', remaining_fraction: 1, reset_time: '2026-11-24T09:43:24Z' },
            ],
          },
        ],
      },
    },
  };
  const parsed = parseAgyUsageJson(raw, '2026-11-24T04:43:24.000Z', 420);
  assert.equal(parsed.source, 'agy-cli');
  assert.equal(parsed.readMs, 420);
  assert.equal(parsed.windows.length, 4);
  const g5 = parsed.windows.find(w => w.pool === 'gemini' && w.minutes === 300);
  const gw = parsed.windows.find(w => w.pool === 'gemini' && w.minutes === 10080);
  const c5 = parsed.windows.find(w => w.pool === 'claude_gpt' && w.minutes === 300);
  const cw = parsed.windows.find(w => w.pool === 'claude_gpt' && w.minutes === 10080);
  assert.equal(g5.usedPercent, 10.8);
  assert.equal(gw.usedPercent, 5.5);
  assert.equal(c5.usedPercent, 0);
  assert.equal(cw.usedPercent, 59);
});

test('la lectura semanal de Gemini se conserva sin agregar una ventana de 5 h ni otro grupo', () => {
  const payload = { status: 'SUCCESS', command: { data: { groups: [
    { name: 'Gemini', buckets: [
      { id: 'gemini-weekly', window: 'weekly', remaining_fraction: 0.72, reset_time: '2026-12-08T13:30:00Z' },
    ] },
  ] } } };
  const sample = parseAgyUsageJson(payload, '2026-12-05T13:30:00.000Z');
  assert.deepEqual(sample.windows, [
    { pool: 'gemini', slot: 'secondary', minutes: 10080, usedPercent: 28, resetsAt: '2026-12-08T13:30:00.000Z' },
  ]);
});

test('una cuenta que devuelve grupos sin ventanas medibles queda sin lectura', () => {
  const payload = { status: 'SUCCESS', command: { data: { groups: [
    { name: 'Gemini', buckets: [{ id: 'gemini-weekly', remaining_fraction: null }] },
    { name: 'Otro grupo', buckets: null },
  ] } } };
  assert.equal(parseAgyUsageJson(payload), null);
});

test('una herramienta de cuota ausente se distingue de una lectura sin datos', async () => {
  await assert.rejects(readAgyUsage('quotalab-fixture-no-agy-executable'), { reason: 'agy-missing' });
});

test('integra subagentes de Antigravity en el chat y turno padre sin duplicar chats ni marcar cuota compartida', async () => {
  const root = await mkdtemp(join(tmpdir(), 'ag-subagent-test-'));
  const convDir = join(root, 'conversations');
  const { mkdir } = await import('node:fs/promises');
  await mkdir(convDir, { recursive: true });

  const parentId = '11111111-2222-3333-4444-555555555555';
  const childId = '66666666-7777-8888-9999-aaaaaaaaaaaa';
  const parentTurnId = 'aaaa1111-2222-3333-4444-555555555555';
  const childTurnId = 'bbbb1111-2222-3333-4444-555555555555';

  const makeSchema = db => db.exec(`
    CREATE TABLE trajectory_meta (trajectory_id TEXT PRIMARY KEY, cascade_id TEXT, trajectory_type INTEGER, source INTEGER);
    CREATE TABLE trajectory_metadata_blob (id TEXT PRIMARY KEY, data BLOB);
    CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER, status INTEGER, metadata BLOB, step_payload BLOB);
  `);

  // Parent DB
  const pdb = new DatabaseSync(join(convDir, `${parentId}.db`));
  makeSchema(pdb);
  pdb.prepare('INSERT INTO trajectory_meta VALUES (?, ?, 1, 1)').run('traj-p', parentId);
  pdb.prepare('INSERT INTO trajectory_metadata_blob VALUES (?, ?)').run('main', Buffer.concat([
    fBytes(1, fBytes(1, 'file:///c:/dev/demo-workspace')),
    fTimestamp(2, 1795000000),
    fBytes(6, parentId),
  ]));
  pdb.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(
    0, 14, 3,
    Buffer.concat([fTimestamp(1, 1795000010), fBytes(12, parentTurnId)]),
    fBytes(19, fBytes(2, 'Revisar arquitectura')),
  );
  const pUsage = Buffer.concat([fVarint(1, 1533), fVarint(2, 2000), fVarint(3, 500), fVarint(5, 10000), fBytes(7, 'p-bot-1')]);
  pdb.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(
    1, 15, 3,
    Buffer.concat([fTimestamp(1, 1795000011), fTimestamp(8, 1795000013), fBytes(9, pUsage), fVarint(11, 1533), fBytes(12, parentTurnId)]),
    null,
  );
  // step_type 132 linking childId to parentTurnId
  pdb.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(
    2, 132, 3,
    Buffer.concat([fTimestamp(1, 1795000013), fBytes(12, parentTurnId)]),
    Buffer.from(`invoke_subagent:${childId}`, 'utf8'),
  );
  const pUsage2 = Buffer.concat([fVarint(1, 1533), fVarint(2, 1000), fVarint(3, 300), fVarint(5, 12000), fBytes(7, 'p-bot-2')]);
  pdb.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(
    3, 15, 3,
    Buffer.concat([fTimestamp(1, 1795000022), fTimestamp(8, 1795000025), fBytes(9, pUsage2), fVarint(11, 1533), fBytes(12, parentTurnId)]),
    null,
  );
  pdb.close();

  // Child (subagent) DB
  const cdb = new DatabaseSync(join(convDir, `${childId}.db`));
  makeSchema(cdb);
  cdb.prepare('INSERT INTO trajectory_meta VALUES (?, ?, 4, 1)').run('traj-c', childId);
  cdb.prepare('INSERT INTO trajectory_metadata_blob VALUES (?, ?)').run('main', Buffer.concat([
    fBytes(1, fBytes(1, 'file:///c:/dev/demo-workspace')),
    fTimestamp(2, 1795000014),
    fBytes(5, parentId),
    fBytes(6, parentId),
    fVarint(17, 1),
  ]));
  const cUsage = Buffer.concat([fVarint(1, 1533), fVarint(2, 1500), fVarint(3, 400), fVarint(5, 8000), fBytes(7, 'c-bot-1')]);
  cdb.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(
    1, 15, 3,
    Buffer.concat([fTimestamp(1, 1795000015), fTimestamp(8, 1795000020), fBytes(9, cUsage), fVarint(11, 1533), fBytes(12, childTurnId)]),
    null,
  );
  const childRead = Buffer.concat([fBytes(2, 'read_file'), fBytes(3, '{"Path":"/home/dev/.agents/skills/revisar-codigo/SKILL.md"}')]);
  cdb.prepare('INSERT INTO steps VALUES (?, ?, ?, ?, ?)').run(
    2, 132, 3,
    Buffer.concat([fTimestamp(1, 1795000020), fBytes(4, childRead), fVarint(11, 1533), fBytes(12, childTurnId)]),
    null,
  );
  cdb.close();

  // Catalog DB with parent_conversation_id & nesting_depth
  const sumDb = new DatabaseSync(join(root, 'conversation_summaries.db'));
  sumDb.exec(`CREATE TABLE conversation_summaries (conversation_id TEXT PRIMARY KEY,
    project_id TEXT, workspace_uris TEXT, last_modified_time TEXT, last_user_input_time TEXT,
    title TEXT, parent_conversation_id TEXT, nesting_depth INTEGER)`);
  sumDb.prepare('INSERT INTO conversation_summaries VALUES (?, ?, ?, ?, NULL, ?, ?, ?)').run(
    parentId, 'proj-1', '["file:///c:/dev/demo-workspace"]', '2026-11-24 10:00:00+00:00', 'Chat principal', null, 0,
  );
  sumDb.prepare('INSERT INTO conversation_summaries VALUES (?, ?, ?, ?, NULL, ?, ?, ?)').run(
    childId, 'proj-1', '["file:///c:/dev/demo-workspace"]', '2026-11-24 10:00:05+00:00', '', parentId, 1,
  );
  sumDb.close();

  try {
    const salt = randomBytes(32);
    const workspace = { selected: null, dbCache: new Map() };
    const hist = await recentAntigravityHistory(root, salt, true, workspace);

    // Only the 1 parent chat appears in sessionCatalog
    assert.equal(hist.sessionCatalog.length, 1);
    assert.equal(hist.sessionCatalog[0].nativeTitle, 'Chat principal');

    // Quota snapshots bracketing [1795000005, 1795000030] should stay 'observed' (0 competing turns)
    const buckets = [{ pool: 'gemini', minutes: 300 }, { pool: 'gemini', minutes: 10080 }];
    const live = [
      { pool: 'gemini', minutes: 300, usedPercent: 10, resetsAt: new Date(1795018000000).toISOString(), time: 1795000005000, scope: 'same', source: 'agy-cli' },
      { pool: 'gemini', minutes: 300, usedPercent: 15, resetsAt: new Date(1795018000000).toISOString(), time: 1795000030000, scope: 'same', source: 'agy-cli' },
    ];
    const details = interactionSummary(hist, 0, 1795000060000, live, true, { buckets });
    assert.equal(details.observedQuestions, 1);
    assert.equal(details.observedOtherTurns, 0);
    const [prompt] = details.turns;
    assert.equal(prompt.observedRequests, 3);
    assert.equal(prompt.childRequests, 1);
    assert.equal(prompt.skills.length, 1);
    assert.equal(prompt.skills[0].name, 'revisar-codigo');
    assert.equal(prompt.skills[0].origin, 'agent');
    assert.deepEqual(prompt.requests.map(r => r.kind), ['first', 'related', 'followup']);
    const q5 = prompt.quota.find(q => q.pool === 'gemini' && q.minutes === 300);
    assert.equal(q5.status, 'observed');
    assert.equal(q5.otherTurns, 0);
    assert.equal(q5.deltaPp, 5);

    // Analytics also rolls up subagent steps into the 1 prompt and measures observed drop
    const an = analyticsSummary(hist, 1795000060000, 'antigravity', live, { buckets });
    assert.equal(an.periods['24h'].observedTurns, 1);
    const pools = an.periods['24h'].byPool;
    assert.equal(pools.gemini.quotaAverages.avg5hPerTurnPp, 5);
    assert.equal(pools.gemini.observedSessions, 1);
    assert.equal(pools.claude_gpt.observedQuestions, 0);
    assert.equal(pools.claude_gpt.quotaAverages.avg5hPerTurnPp, null);
    assert.equal(an.periods['24h'].observedRequests, 3);
    assert.equal(an.periods['24h'].quotaAverages.measured5hTurns, 1);
    assert.equal(an.periods['24h'].quotaAverages.avg5hPerTurnPp, 5);
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

