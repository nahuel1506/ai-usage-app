
import assert from 'node:assert/strict';
import test from 'node:test';
import { appendFile, mkdir, mkdtemp, rm, rmdir, utimes, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { PassThrough } from 'node:stream';
import { join } from 'node:path';
import { zstdCompressSync } from 'node:zlib';
import { prepareProjectIndex, projectPath, sessionProject } from './shared/projects.mjs';
import { withDesktopMembership } from './providers/codex/project-membership.mjs';
import { DatabaseSync } from 'node:sqlite';
import { recordedQuotaPoints, readQuotaRecordings, recordingScope } from './shared/quota-recordings.mjs';
import { parseAccountUsage, parseCodexModels, parseRateLimitMeta, windowsFrom } from './providers/codex/app-server.mjs';
import { analyticsSummary, changesBetween, interactionDetail, interactionSummary, prepareQuotaReport, reconcile, requestSummary, summarizeAccountUsage } from './analytics/report.mjs';
import { createMonitorLifecycle } from './shared/collector-runtime.mjs';
import { MonitorCadence, MonitorStream } from './shared/monitor-stream.mjs';
import { recentHistory, summarizeRollout } from './providers/codex/rollouts.mjs';
import { promptQuotaProfile } from './analytics/quota-explorer.mjs';
import { interactionQuota, liveQuotaPoints, quotaObservations, quotaWindowHistory } from './analytics/interaction-quota.mjs';

const at = seconds => new Date(Date.UTC(2026, 0, 1) + seconds * 1000).toISOString();
const row = (usedPercent, resetsAt = at(60)) => ({ pool: 'codex', minutes: 300, usedPercent, resetsAt });
const sample = (seconds, window, accountId = 'test-account') => ({
  accountId, sample: { plan: 'plus', observedAt: at(seconds), windows: [window] },
});
const emptyHistory = { turns: new Map(), requests: new Map(), snapshots: [] };

test('la pausa suspende consultas automáticas y admite una lectura puntual sin reanudar', async () => {
  const cadence = new MonitorCadence();
  const stop = new AbortController();
  cadence.pause(true);
  let ready = false;
  const manual = cadence.next(0, stop.signal).then(result => { ready = result; });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(ready, false);
  cadence.refresh();
  await manual;
  assert.equal(ready, true);
  ready = false;
  const next = cadence.next(0, stop.signal).then(result => { ready = result; });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(ready, false);
  cadence.pause(false);
  await next;
  assert.equal(ready, true);
  cadence.refresh();
  cadence.pause(true);
  const timeout = setTimeout(() => { stop.abort(); cadence.wake(); }, 100);
  try { assert.equal(await cadence.next(0, stop.signal), true); }
  finally { clearTimeout(timeout); }
});

test('seleccionar chats no reemplaza la próxima lectura ni una actualización manual', async () => {
  const commands = new PassThrough();
  const stream = new MonitorStream(() => {});
  const selections = [];
  const monitor = createMonitorLifecycle({
    watch: true, stream, commands, intervalMs: 30_000,
    onSession: (session, id) => selections.push([session, id]),
  });
  try {
    assert.equal(await monitor.nextCycle(), 'full');
    monitor.finishFullCycle();
    commands.write('session 0000000000000001 1\nsession 0000000000000002 2\n');
    assert.equal(await monitor.nextCycle(), 'session');
    assert.deepEqual(selections.at(-1), ['0000000000000002', '2']);
    commands.write('sample\nsession 0000000000000001 3\n');
    assert.equal(await monitor.nextCycle(), 'full');
    monitor.finishFullCycle();
    commands.write('pause\nsession 0000000000000002 4\n');
    assert.equal(await monitor.nextCycle(), 'session');
    commands.write('resume\n');
    assert.equal(await monitor.nextCycle(), 'full');
    commands.end();
    assert.equal(await monitor.nextCycle(), null);
  } finally {
    monitor.cleanup();
    commands.destroy();
  }
});

test('una selección pendiente al vencer el intervalo mantiene la lectura de cuota', async () => {
  const commands = new PassThrough();
  const monitor = createMonitorLifecycle({ watch: true, stream: new MonitorStream(() => {}), commands, intervalMs: 0 });
  try {
    assert.equal(await monitor.nextCycle(), 'full');
    monitor.finishFullCycle();
    commands.write('session 0000000000000001 1\n');
    assert.equal(await monitor.nextCycle(), 'full');
  } finally {
    monitor.cleanup();
    commands.destroy();
  }
});

test('el stream entrega cuota, índice liviano y detalle paginado en eventos independientes y limitados', () => {
  const history = quotaLedgerFixture([{ key: 'a', start: 120, end: 160 }], [
    [119, 0, 18000], [161, 30, 18000],
  ]);
  const until = Date.parse(at(200));
  const prepared = prepareQuotaReport(history, until, 'codex', [], undefined);
  const details = interactionSummary(history, 0, until, [], true, undefined, prepared, { summariesOnly: true });
  assert.equal(details.turns[0].observedRequests, 1);
  assert.equal(details.turns[0].requests, undefined);
  const lines = [];
  const stream = new MonitorStream(line => lines.push(line));
  stream.begin({ type: 'sample', quota: { observedAt: at(200), windows: [row(30, at(18000))] }, accountScope: 'demo' });
  const largeReport = { value: 'ç'.repeat(130_000) };
  stream.report('analytics', largeReport);
  stream.publishChats(details, { prepared, history, provider: 'codex' });
  assert.equal(stream.handle('turn a 1 1'), true);
  const frames = lines.map(line => JSON.parse(line));
  assert.equal(frames[0].type, 'sample');
  const parts = frames.filter(frame => frame.type === 'report-part');
  assert.ok(parts.length > 1);
  assert.ok(lines.every(line => Buffer.byteLength(line) < 256 * 1024));
  assert.deepEqual(JSON.parse(Buffer.concat(parts.map(part => Buffer.from(part.data, 'base64')))), largeReport);
  assert.equal(frames.at(-2).type, 'interaction-index');
  assert.equal(frames.at(-1).type, 'turn-detail');
  assert.equal(frames.at(-1).payload.turn.requests.length, 1);
  assert.equal(frames.at(-1).payload.turn.session, 'chat');
  const unscopedHistory = { ...history, selectedSession: undefined };
  stream.publishChats(details, { prepared, history: unscopedHistory, provider: 'codex' });
  assert.equal(stream.handle('turn a 3 1'), true);
  assert.equal(JSON.parse(lines.at(-1)).payload.turn.requests.length, 1);
  stream.begin({ type: 'collection-error', reason: 'quota-unavailable', accountScope: 'another' });
  stream.handle('turn a 2 1');
  assert.equal(JSON.parse(lines.at(-1)).payload.turn, null);
});

function quotaLedgerFixture(entries, readings, plan = 'plus') {
  return {
    ...emptyHistory, selectedSession: 'chat', sessionCatalog: [{ reference: 'chat', title: 'Chat de prueba' }],
    turns: new Map(entries.map(({ key, start, end, automatic }) => [key, {
      key, scope: 'same', session: 'chat', composer: !automatic, models: ['gpt-6.2-sol'],
      started: Date.parse(at(start)), first: Date.parse(at(start + 1)),
      last: Date.parse(at(end - 1)), ended: Date.parse(at(end)),
    }])),
    requests: new Map(entries.map(({ key, start }) => [key, {
      turn: key, scope: 'same', model: 'gpt-6.2-sol', time: Date.parse(at(start + 1)), usage: { input_tokens: 100 },
    }])),
    snapshots: readings.map(([time, value, reset, tier]) => ({
      ...row(value, at(reset)), time: Date.parse(at(time)), source: 'app-server', scope: 'same', plan: tier ?? plan,
    })),
  };
}

test('el ranking usa la misma ventana que el desglose e ignora automatizaciones en el promedio por pregunta', () => {
  const history = quotaLedgerFixture([
    { key: 'a', start: 120, end: 160 },
    { key: 'b', start: 500, end: 550 },
    { key: 'automatic', start: 900, end: 950, automatic: true },
  ], [[119, 0, 18059], [161, 30, 18059], [499, 30, 18061],
    [551, 70, 18061], [899, 70, 18061], [951, 100, 18061]]);
  const period = analyticsSummary(history, Date.parse(at(1100))).periods['24h'];
  const chat = period.quotaRankings[0].chats[0];
  assert.equal(period.quotaBlocks[0].blocks.length, 1);
  assert.equal(period.quotaBlocks[0].blocks[0].exactPp, 70);
  assert.deepEqual([chat.blocks, chat.maxBlockDrop], [1, 70]);
  assert.equal(period.quotaAverages.avg5hPerTurnPp, 35);
  assert.equal(period.quotaAverages.measured5hTurns, 2);
});

test('la comparación y el promedio por proyecto cuentan preguntas raíz y conservan bajas de 0 %', () => {
  const history = quotaLedgerFixture([
    { key: 'alpha1', start: 120, end: 160 },
    { key: 'alpha2', start: 500, end: 550 },
    { key: 'beta', start: 700, end: 750 },
    { key: 'automatic', start: 900, end: 950, automatic: true },
  ], [
    [119, 0, 18000], [161, 30, 18000],
    [499, 30, 18000], [551, 30, 18000],
    [699, 30, 18000], [751, 90, 18000],
    [899, 90, 18000], [951, 100, 18000],
  ]);
  history.projects = [{ reference: 'p1', name: 'Proyecto' }, { reference: 'p2', name: 'Proyecto' }];
  history.sessionCatalog = [
    { reference: 'chat', projectReference: 'p1' },
    { reference: 'other-chat', projectReference: 'p2' },
  ];
  history.turns.get('alpha1').family = 'family';
  history.turns.get('beta').session = 'other-chat';
  history.turns.get('automatic').session = 'ungrouped-chat';
  history.requests.get('beta').effort = 'high';
  history.turns.set('child', {
    ...history.turns.get('alpha1'), key: 'child', session: 'other-chat',
    composer: false, child: true, started: Date.parse(at(130)), ended: Date.parse(at(150)),
  });
  history.requests.set('child', {
    ...history.requests.get('alpha1'), turn: 'child', time: Date.parse(at(140)),
  });
  history.snapshots.push(...history.snapshots.map(reading => ({
    ...reading, minutes: 10080, resetsAt: at(604800), usedPercent: reading.usedPercent / 2,
  })));

  const { periods } = analyticsSummary(history, Date.parse(at(1100)));
  for (const period of Object.values(periods)) {
    const rows = period.byModelEffort;
    const count = property => rows.reduce((sum, row) => sum + row[property], 0);
    assert.equal(count('turns'), 3);
    assert.equal(period.observedQuestions, 3);
    assert.equal(count('measured5hTurns'), 3);
    assert.equal(period.quotaAverages.avg5hPerTurnPp, 30);
    assert.equal(period.quotaAverages.measured5hTurns, 3);
    assert.equal(count('measuredWeekTurns'), 3);
    assert.equal(period.quotaAverages.avgWeekPerTurnPp, 15);

    const projects = period.quotaHierarchy[0].weeklyProjects;
    assert.deepEqual(projects.map(p => [p.projectReference, p.project, p.dropWeek]).sort(),
      [['p1', 'Proyecto', 15], ['p2', 'Proyecto', 30]]);
    const { p1, p2, '': ungrouped } = period.byProjectModelEffort;
    assert.deepEqual([p1.observedSessions, p1.observedQuestions, p1.quotaAverages.avg5hPerTurnPp], [1, 2, 15]);
    assert.deepEqual([p2.observedSessions, p2.observedQuestions, p2.quotaAverages.avg5hPerTurnPp], [1, 1, 60]);
    assert.equal(p1.byModelEffort[0].requests, 3);
    assert.equal(p1.byModelEffort[0].avgDurationMs, 45000);
    assert.equal(p1.byModelEffort[0].durationSamples, 2);
    assert.equal(ungrouped.byModelEffort[0].avgDurationMs, null);
    assert.equal(p2.byModelEffort[0].requests, 1);
    assert.equal(ungrouped.observedQuestions, 0);
    assert.equal(ungrouped.byModelEffort[0].measured5hTurns, 0);
  }
});

test('la mediana por turno usa bajas aisladas, incluidos ceros, sin promediar grupos ni inventar cuota semanal', () => {
  const history = quotaLedgerFixture([
    { key: 'a', start: 120, end: 160 },
    { key: 'b', start: 500, end: 550 },
    { key: 'c', start: 700, end: 750 },
    { key: 'automatic', start: 900, end: 950, automatic: true },
  ], [
    [119, 0, 18000], [161, 0, 18000],
    [499, 0, 18000], [551, 2, 18000],
    [699, 2, 18000], [751, 82, 18000],
    [899, 82, 18000], [951, 100, 18000],
  ]);
  history.requests.get('c').effort = 'high';
  history.projects = [{ reference: 'p1', name: 'Proyecto' }];
  history.sessionCatalog[0].projectReference = 'p1';
  const period = analyticsSummary(history, Date.parse(at(1100))).periods['7d'];
  for (const scope of [period, period.byProjectModelEffort.p1]) {
    assert.equal(scope.quotaAverages.median5hPerTurnPp, 2);
    assert.equal(scope.quotaAverages.medianWeekPerTurnPp, null);
    assert.equal(scope.quotaAverages.measured5hTurns, 3);
    assert.equal(scope.byModelEffort.find(row => row.turns === 2).median5hDropPp, 1);
    assert.equal(scope.byModelEffort.find(row => row.effort === 'high').median5hDropPp, 80);
  }
});

test('el reparto preserva el orden y atribuye un turno a cada ventana que toca en el reinicio', () => {
  const time = seconds => Date.parse(at(seconds));
  const snapshots = [
    sample(60, row(6, at(18000))),
    sample(18060, row(1, at(36000))),
    sample(18060, { ...row(9, at(604800)), minutes: 10080 }),
  ];
  const series = quotaObservations(emptyHistory, liveQuotaPoints(snapshots, 'test-account'), time(18100));
  const turns = [
    ['nuevo', 18000, 18010], ['cruza', 17990, 18010], ['anterior', 300, 350],
    ['justo', 17999, 18000], ['fuera', 36000, 36005],
  ].map(([reference, start, end]) => ({ reference, firstRequest: time(start), lastRequest: time(end) }));
  const windows = quotaWindowHistory(series, turns, emptyHistory, time(18100)).filter(w => w.minutes === 300);
  const expected = [['nuevo', 'cruza', 'justo'], ['cruza', 'anterior', 'justo']];
  assert.deepEqual(windows.map(w => w.records.map(r => r.reference)), expected);
  assert.deepEqual(windows.map(w => w.weekly.flatMap(week => week.records.map(r => r.reference))), expected);
});

test('el período conserva el pico aunque haya más de 32 ventanas de 5 h', () => {
  const history = quotaLedgerFixture([], Array.from({ length: 40 }, (_, i) =>
    [i * 18000 + 3600, i === 0 ? 100 : 10, (i + 1) * 18000]));
  const period = analyticsSummary(history, Date.parse(at(40 * 18000 - 10))).periods['30d'];
  assert.equal(period.quotaBlocks[0].blocks.length, 40);
  assert.equal(Math.max(...period.quotaBlocks[0].blocks.map(b => b.usedPct)), 100);
});

test('una lectura válida dentro del margen de reinicio conserva la misma baja en detalle y ranking', () => {
  const history = quotaLedgerFixture([{ key: 'edge', start: 17910, end: 18000.45 }], [
    [300, 2, 18000], [17900, 10, 18001], [18000.5, 13, 18001],
  ]);
  const until = Date.parse(at(18001.2));
  const detail = interactionSummary(history, 0, until, [], true);
  const overview = analyticsSummary(history, until).periods['24h'];
  assert.equal(detail.turns[0].quota[0].deltaPp, 3);
  assert.equal(overview.quotaBlocks[0].blocks[0].usedPct, 13);
  assert.equal(overview.quotaBlocks[0].blocks[0].exactPp, 3);
  assert.equal(overview.quotaRankings[0].chats[0].maxBlockDrop, 3);
});

test('separa un cambio de plan con el mismo reinicio y degrada una baja con cobertura incompleta', () => {
  const history = quotaLedgerFixture([{ key: 'a', start: 550, end: 650 }], [
    [100, 80, 18000, 'plus'], [499, 5, 18000, 'pro'], [651, 9, 18000, 'pro'],
  ]);
  history.coverage = { discoveredFiles: 150, scannedFiles: 128 };
  const until = Date.parse(at(1000));
  const details = interactionSummary(history, 0, until, [], true);
  assert.equal(details.turns[0].quota[0].status, 'coverage-incomplete');
  assert.equal(details.turns[0].quota[0].deltaPp, null);
  const windows = analyticsSummary(history, until).periods['24h'].quotaBlocks[0].blocks;
  assert.deepEqual(windows.map(b => [b.usedPct, b.active, b.exactPp]), [[80, false, 0], [9, true, 0]]);
  assert.notEqual(windows[0].windowId, windows[1].windowId);
});

test('cuenta tokens de caché una sola vez y conserva la cobertura de los totales', () => {
  const usage = [
    { input_tokens: 100, cached_input_tokens: 70, output_tokens: 20 },
    { input_tokens: 100, cached_input_tokens: 70, output_tokens: 20, total_tokens: 122 },
    { input_tokens: 100 },
  ];
  const history = { ...emptyHistory, requests: new Map(usage.map((value, i) => [i, {
    time: Date.parse(at(i + 1)), scope: 'same', usage: value,
  }])) };
  for (const [provider, expected] of [['codex', 242], ['antigravity', 312]]) {
    const { sameAccount } = requestSummary(history, Date.parse(at(0)), Date.parse(at(10)), provider);
    assert.equal(sameAccount.tokensObserved, expected);
    assert.equal(sameAccount.tokenSamples, 2);
  }
});

test('estima un rango con prompts aislados del plan actual y excluye envíos combinados', () => {
  const history = { turns: new Map(), requests: new Map(), snapshots: [] };
  for (let i = 1, used = 0; i <= 12; i++) {
    const start = i * 250;
    const plan = i === 1 ? 'old-plan' : 'plus';
    const time = offset => Date.parse(at(start + offset));
    const key = String(i);
    const messages = new Map([['first', { time: time(0) }]]);
    if (i === 2) messages.set('second', { time: time(1) });
    history.turns.set(key, { key, scope: 'same', composer: true, messages,
      started: time(0), ended: time(10), first: time(2), last: time(8) });
    history.requests.set(key, { turn: key, scope: 'same', time: time(8), usage: { input_tokens: 100 } });
    for (const [offset, usedPercent] of [[-1, used], [11, used + i]]) {
      history.snapshots.push({ ...row(usedPercent, at(4000)), time: time(offset),
        source: 'app-server', scope: 'same', plan });
    }
    used += i;
  }
  const analytics = analyticsSummary(history, Date.parse(at(2650)));
  assert.deepEqual(analytics.promptQuota, [{ pool: 'codex', minutes: 300, count: 8, typical: 6.5, low: 4.75, high: 8.25 }]);
  // The later two drops exceed the ranges learned from earlier prompts in this fixture.
  const validated = analyticsSummary(history, Date.parse(at(3300))).promptQuota[0];
  assert.deepEqual(validated.validation, {
    inside: 0, checked: 2, meanAbsoluteErrorPp: 4.75, meanActualMinusEstimatePp: 4.75,
    latest: { predictedPp: 7, actualPp: 12 },
  });
});

test('estima solo con el plan más reciente del grupo aunque el otro límite de Claude siga mostrando un plan anterior', () => {
  const groups = [], impacts = new Map();
  for (let i = 0; i < 9; i++) {
    const start = i * 60;
    groups.push({ messages: [1], requests: [1], sent: Date.parse(at(start)), knownEnd: Date.parse(at(start + 5)),
      quotaTurn: { question: true, reference: i, pool: 'claude', startedAt: at(start), lastRequest: Date.parse(at(start + 3)) } });
    impacts.set(i, [{ status: 'observed', pool: 'claude', minutes: 300, deltaPp: i === 8 ? 8 : 2,
      plan: i === 8 ? 'Max' : 'Pro', before: { at: at(start - 1) }, after: { at: at(start + 6) } }]);
  }
  const series = new Map([['claude/300', { pool: 'claude', samples: [{ time: Date.parse(at(490)), plan: 'Max' }] }],
    ['claude/10080', { pool: 'claude', samples: [{ time: Date.parse(at(470)), plan: 'Pro' }] }]]);
  const current = promptQuotaProfile(series, groups, impacts, Date.parse(at(500)), 'claude');
  assert.deepEqual(current, [{ pool: 'claude', minutes: 300, count: 1, typical: 8, low: 8, high: 8 }]);
});

test('separa prompts simultáneos de grupos distintos y excluye los envíos fuera del período', () => {
  const time = seconds => Date.parse(at(seconds));
  const until = time(86405);
  const types = [
    ['gemini', 'gemini-test', 3, 'gemini-chat'],
    ['claude_gpt', 'claude-test', 6, 'claude-chat'],
  ];
  const history = {
    ...emptyHistory,
    turns: new Map(types.map(([pool, model, start, session]) => [pool, {
      key: pool, session, scope: 'same', composer: true,
      started: time(start), first: time(8), last: time(10), ended: time(12), models: [model],
    }])),
    requests: new Map(types.map(([pool, model]) => [pool, {
      turn: pool, model, time: time(9), scope: 'same', usage: { input_tokens: 20 },
    }])),
    snapshots: types.flatMap(([pool]) => [[2, 20], [13, 27]].map(([seconds, usedPercent]) => ({
      ...row(usedPercent, at(600)), pool, source: 'agy-cli', scope: 'same', time: time(seconds),
    }))),
    sessionCatalog: types.map(([, , , reference]) => ({ reference, title: reference })),
  };
  const options = { buckets: types.map(([pool]) => ({ pool, minutes: 300 })) };
  const details = interactionSummary(history, 0, until, [], false, options);
  assert.deepEqual(details.turns.map(turn => [turn.quota[0].pool, turn.quota[0].status, turn.quota[0].deltaPp]),
    [['claude_gpt', 'observed', 7], ['gemini', 'observed', 7]]);
  const period = analyticsSummary(history, until, 'antigravity', [], options).periods['24h'];
  assert.deepEqual(period.quotaRankings[0].chats.map(chat => chat.title), ['claude-chat']);
});

test('excluye de la cuota por modelo una pregunta mixta con un subagente a ambos lados del corte', () => {
  const time = seconds => Date.parse(at(seconds));
  const history = {
    turns: new Map([
      ['root', { key: 'root', session: 'chat', scope: 'same', composer: true, family: 'family',
        started: time(3), first: time(4), last: time(4), ended: time(12) }],
      ['child', { key: 'child', session: 'child-chat', scope: 'same', child: true, family: 'family',
        started: time(6), first: time(8), last: time(8), ended: time(11) }],
    ]),
    requests: new Map([['root', 'gpt-6.2-sol', 4], ['child', 'gpt-6.2-astra', 8]].map(([turn, model, seconds]) =>
      [turn, { turn, model, time: time(seconds), scope: 'same', usage: { input_tokens: 20 } }])),
    snapshots: [[2, 20], [13, 27]].map(([seconds, usedPercent]) => ({
      ...row(usedPercent, at(600)), source: 'app-server', scope: 'same', time: time(seconds),
    })),
  };
  const { periods } = analyticsSummary(history, time(86405));
  assert.equal(periods['24h'].byModel[0].measured5hTurns, 0);
  assert.ok(periods['7d'].byModel.every(model => model.measured5hTurns === 0));
  assert.equal(periods['24h'].observedQuestions, 1);
  assert.equal(periods['24h'].byModelEffort.find(row => row.model === 'gpt-6.2-sol').turns, 1);
  assert.equal(periods['24h'].byModelEffort.find(row => row.model === 'gpt-6.2-astra').turns, 0);
  assert.equal(periods['7d'].quotaAverages.measured5hTurns, 0);
  assert.equal(periods['7d'].quotaRankings[0].prompts[0].drop, 7);
});

test('separa bloques reales de 5 horas sin sumar reinicios por encima de 100 %', () => {
  const base = Date.parse('2026-12-01T10:00:00Z');
  const iso = offsetMin => new Date(base + offsetMin * 60_000).toISOString();
  const ts = offsetMin => base + offsetMin * 60_000;
  const reset1 = iso(300);  // Block 1 ends at +5h
  const reset2 = iso(660);  // Block 2 ends at +11h (different real 5h block)
  const history = {
    turns: new Map([
      ['t1', { key: 't1', session: 'heavy-chat', scope: 'same', composer: true,
        started: ts(10), first: ts(11), last: ts(12), ended: ts(13),
        messages: new Map([[1, { time: ts(10), preview: 'bloque 1' }]]) }],
      ['t2', { key: 't2', session: 'heavy-chat', scope: 'same', composer: true,
        started: ts(370), first: ts(371), last: ts(372), ended: ts(373),
        messages: new Map([[1, { time: ts(370), preview: 'bloque 2' }]]) }],
    ]),
    requests: new Map([
      ['r1', { turn: 't1', model: 'gpt-6.2-sol', time: ts(11), scope: 'same', usage: { input_tokens: 100 } }],
      ['r2', { turn: 't2', model: 'gpt-6.2-sol', time: ts(371), scope: 'same', usage: { input_tokens: 100 } }],
    ]),
    snapshots: [
      { ...row(10, reset1), source: 'app-server', scope: 'same', time: ts(9) },
      { ...row(72, reset1), source: 'app-server', scope: 'same', time: ts(14) },
      { ...row(5, reset2), source: 'app-server', scope: 'same', time: ts(369) },
      { ...row(65, reset2), source: 'app-server', scope: 'same', time: ts(374) },
    ],
    sessionCatalog: [{ reference: 'heavy-chat', title: 'Chat Multi-Bloque' }],
  };
  const period = analyticsSummary(history, ts(400)).periods['24h'];
  const blocks5h = period.quotaBlocks.find(b => b.minutes === 300).blocks;
  assert.equal(blocks5h.length, 2);
  assert.equal(blocks5h[0].usedPct, 72);
  assert.equal(blocks5h[0].attributedDropPp, 62);
  assert.equal(blocks5h[0].topChat, 'Chat Multi-Bloque');
  assert.equal(blocks5h[1].usedPct, 65);
  assert.equal(blocks5h[1].attributedDropPp, 60);

  const chatRow = period.quotaRankings.find(r => r.minutes === 300).chats[0];
  assert.equal(chatRow.title, 'Chat Multi-Bloque');
  assert.equal(chatRow.blocks, 2);
  assert.equal(chatRow.maxBlockDrop, 62);
  assert.equal(chatRow.avgBlockDrop, 61);
  assert.equal(period.topChats[0].drop5hPp, null);
  assert.equal(period.quotaAverages.avg5hPerSessionPp, null);
  assert.equal(period.quotaAverages.measured5hSessions, 0);
  assert.equal(period.quotaAverages.avg5hPerChatBlockPp, 61);
  assert.ok(chatRow.drop <= 100, 'El consumo por chat en un bloque nunca debe superar 100 %');
});

test('ignora sondeos ociosos al 0 % de Codex y arma jerarquía semana → 5 h → proyecto → chat → prompt', () => {
  const base = Date.parse('2026-12-01T10:00:00Z');
  const iso = offsetMin => new Date(base + offsetMin * 60_000).toISOString();
  const ts = offsetMin => base + offsetMin * 60_000;
  const reset5h = iso(300);
  const resetWeek = iso(10080);
  const idleSnapshots = Array.from({ length: 12 }, (_, i) => ({
    ...row(0, iso(360 + i * 10)),
    source: 'app-server',
    scope: 'same',
    time: ts(60 + i * 10),
  }));
  const history = {
    projects: [{ reference: 'proj-a', name: 'Proyecto Alpha' }],
    sessionCatalog: [{ reference: 'chat-1', title: 'Feature Login', projectReference: 'proj-a' }],
    turns: new Map([
      ['t1', {
        key: 't1', session: 'chat-1', scope: 'same', composer: true,
        started: ts(10), first: ts(11), last: ts(12), ended: ts(13),
        models: ['gpt-6.2-sol'], efforts: ['high'],
        messages: new Map([[1, { time: ts(10), preview: 'Implementar OAuth' }]]),
      }],
    ]),
    requests: new Map([
      ['r1', { turn: 't1', model: 'gpt-6.2-sol', time: ts(11), scope: 'same', usage: { input_tokens: 5000, output_tokens: 500 } }],
    ]),
    snapshots: [
      { ...row(5, reset5h), source: 'app-server', scope: 'same', time: ts(9) },
      { ...row(45, reset5h), source: 'app-server', scope: 'same', time: ts(14) },
      { pool: 'codex', minutes: 10080, usedPercent: 10, resetsAt: resetWeek, plan: 'plus', source: 'app-server', scope: 'same', time: ts(9) },
      { pool: 'codex', minutes: 10080, usedPercent: 18, resetsAt: resetWeek, plan: 'plus', source: 'app-server', scope: 'same', time: ts(14) },
      ...idleSnapshots,
    ],
  };
  const period = analyticsSummary(history, ts(200)).periods['24h'];
  const blocks5h = period.quotaBlocks.find(b => b.minutes === 300).blocks;
  // Should have ONLY 1 real used block (45%) + at most 1 current active idle block (0%), NOT 12 idle polls!
  assert.ok(blocks5h.length <= 2, `Demasiados bloques 5h: ${blocks5h.length}`);
  assert.equal(blocks5h[0].usedPct, 45);
  assert.equal(blocks5h.filter(b => b.active).length, 1);

  assert.equal(period.quotaHierarchy.length, 1);
  const wk = period.quotaHierarchy[0];
  assert.equal(wk.usedPct, 18);
  assert.ok(wk.blocks5h.length >= 1);
  const b5 = wk.blocks5h.find(b => b.usedPct === 45);
  assert.ok(b5);
  assert.equal(b5.projects[0].project, 'Proyecto Alpha');
  assert.equal(b5.projects[0].projectReference, 'proj-a');
  assert.equal(b5.projects[0].chats[0].title, 'Feature Login');
  assert.equal(b5.projects[0].chats[0].items[0].preview, 'Implementar OAuth');
  assert.equal(b5.projects[0].chats[0].items[0].drop5h, 40);
  assert.equal(b5.projects[0].chats[0].items[0].dropWeek, 8);

  const removed = { ...history, projects: [{ ...history.projects[0], folderMissing: true }] };
  const updated = analyticsSummary(removed, ts(200)).periods['24h'].quotaHierarchy[0];
  const prior = updated.blocks5h.find(b => b.usedPct === 45).projects[0];
  assert.equal(prior.project, 'Proyecto Alpha · carpeta ausente');
  assert.equal(prior.projectReference, 'proj-a');
  assert.deepEqual(prior.chats, b5.projects[0].chats);
});

test('plan solo semanal (sin ventana de 5 h) arma jerarquía semanal directa con proyectos, chats y prompts', () => {
  const base = Date.parse('2026-06-15T12:00:00.000Z');
  const iso = min => new Date(base + min * 60_000).toISOString();
  const resetWeek = iso(10080);

  const history = {
    turns: new Map([
      ['t1', {
        key: 't1', session: 's1', composer: true, scope: 'same',
        started: base + 10 * 60_000, ended: base + 12 * 60_000,
        first: base + 10 * 60_000, last: base + 12 * 60_000,
        models: ['gpt-6.2-sol'], efforts: ['high'],
        messages: new Map([['m1', { time: base + 10 * 60_000, preview: 'Refactorizar módulo de pagos' }]]),
      }],
      ['t2', {
        key: 't2', session: 's1', composer: true, scope: 'same',
        started: base + 20 * 60_000, ended: base + 21 * 60_000,
        first: base + 20 * 60_000, last: base + 21 * 60_000,
        models: ['gpt-6.2-sol'], efforts: ['medium'],
        messages: new Map([['m2', { time: base + 20 * 60_000, preview: 'Agregar tests' }]]),
      }],
    ]),
    requests: new Map([
      ['r1', { turn: 't1', time: base + 11 * 60_000, scope: 'same', model: 'gpt-6.2-sol', usage: { input_tokens: 4000, output_tokens: 600 } }],
      ['r2', { turn: 't2', time: base + 20.5 * 60_000, scope: 'same', model: 'gpt-6.2-sol', usage: { input_tokens: 2000, output_tokens: 300 } }],
    ]),
    sessionCatalog: [{ reference: 's1', nativeTitle: 'Pagos SaaS', projectReference: 'p1' }],
    projects: [{ reference: 'p1', name: 'Backend Core' }],
    snapshots: [
      { pool: 'codex', minutes: 10080, usedPercent: 12, resetsAt: resetWeek, plan: 'prolite', source: 'app-server', scope: 'same', time: base + 9.5 * 60_000 },
      { pool: 'codex', minutes: 10080, usedPercent: 16, resetsAt: resetWeek, plan: 'prolite', source: 'app-server', scope: 'same', time: base + 12.5 * 60_000 },
    ],
  };

  const result = analyticsSummary(history, base + 60 * 60_000, 'codex', []);
  const period = result.periods['24h'];
  assert.equal(period.quotaBlocks.find(b => b.minutes === 300).blocks.length, 0);
  const weekBlocks = period.quotaBlocks.find(b => b.minutes === 10080).blocks;
  assert.equal(weekBlocks.length, 1);
  assert.equal(weekBlocks[0].usedPct, 16);

  assert.equal(period.quotaHierarchy.length, 1);
  const wk = period.quotaHierarchy[0];
  assert.equal(wk.blocks5h.length, 0);
  assert.equal(wk.directProjects.length, 1);
  assert.equal(wk.directProjects[0].project, 'Backend Core');
  assert.equal(wk.directProjects[0].chats[0].title, 'Pagos SaaS');
  assert.equal(wk.directProjects[0].chats[0].items.length, 2);
  assert.equal(wk.directProjects[0].chats[0].items[0].dropWeek, 4);
});

test('la ventana del chat y la general comparten total, bajas exactas y parciales sin duplicar actividad simultánea', () => {
  const time = seconds => Date.parse(at(seconds));
  const until = time(1800);
  const resetsAt = at(17939);
  const weekReset = at(604800);
  const turns = [
    { key: 'exact', session: 'chat-a', started: 60, ended: 120, first: 65, last: 115 },
    { key: 'partial', session: 'chat-a', started: 420, ended: 480, first: 425, last: 475 },
    { key: 'shared', session: 'chat-a', started: 780, ended: 840, first: 785, last: 835 },
    { key: 'another', session: 'chat-b', started: 800, ended: 855, first: 805, last: 850 },
  ];
  const history = {
    selectedSession: 'chat-a',
    sessionCatalog: [{ reference: 'chat-a', title: 'Chat A' }, { reference: 'chat-b', title: 'Chat B' }],
    turns: new Map(turns.map(({ key, session, started, ended, first, last }) => [key, {
      key, session, scope: 'same', composer: true, models: ['gpt-6.2-sol'],
      started: time(started), ended: time(ended), first: time(first), last: time(last),
      messages: new Map((key === 'exact' ? [started, started + 5, started + 10] : [started])
        .map((sent, i) => [i, { time: time(sent), preview: key }])),
    }])),
    requests: new Map(turns.map(({ key, first }) => [key, {
      turn: key, model: 'gpt-6.2-sol', time: time(first), scope: 'same', usage: { input_tokens: 100 },
    }])),
    snapshots: [
      [59, 0, 0], [125, 63, 10], [440, 63, 10], [481, 70, 12],
      [775, 70, 12], [856, 90, 15], [950, 98, 17],
    ].flatMap(([seconds, short, weekly]) => [
      row(short, seconds === 125 ? at(17941) : resetsAt),
      { ...row(weekly, weekReset), minutes: 10080 },
    ].map(window => ({ ...window, source: 'app-server', scope: 'same', time: time(seconds) }))),
  };

  const analytics = analyticsSummary(history, until).periods['24h'];
  const general = analytics.quotaHierarchy[0].blocks5h[0];
  const chart = analytics.quotaBlocks.find(w => w.minutes === 300).blocks;
  const details = interactionSummary(history, 0, until, [], true);
  const block = details.sessionQuotaHistory.blocks[0];
  const chat = general.projects[0].chats.find(c => c.session === 'chat-a');
  assert.equal(chart.length, 1, 'dos segundos de variación del reset no crean otra ventana');
  assert.deepEqual([general.resetsAt, chart[0].resetsAt], [block.resetsAt, block.resetsAt]);
  const breakdown = ({ usedPct, exactPp, partialPp, unassignedPp }) => [usedPct, exactPp, partialPp, unassignedPp];
  assert.deepEqual(breakdown(general), [98, 63, 7, 28]);
  assert.deepEqual(breakdown(chart[0]), breakdown(general));
  assert.deepEqual(general.unassignedReasons, {
    sharedTurns: 2, simultaneousTurns: 2, missingReadings: 0, crossedResets: 0, sharedPp: 20, initialPp: 0, unknownPp: 8,
  }, 'los dos prompts comparten la misma caída, y el 8 % posterior no tiene causa conocida');
  assert.deepEqual(chart[0].unassignedReasons, general.unassignedReasons);
  assert.deepEqual(breakdown(block.short.questions), breakdown(general));
  assert.equal(chat.drop5h, block.short.questions.deltaPp);
  assert.equal(chat.prompts, 3);
  assert.equal(details.turns.find(t => t.reference === 'exact').messageCount, 3);
  assert.deepEqual(chat.items.map(t => [t.preview, t.drop5h, t.status5h]),
    [['exact', 63, 'observed'], ['partial', 7, 'partial'], ['shared', null, 'shared']]);
});

test('95 % de uso de la cuenta conserva la baja del chat sin lectura y distingue un cero observado', () => {
  const time = seconds => Date.parse(at(seconds));
  const history = {
    selectedSession: 'chat',
    sessionCatalog: [{ reference: 'chat', title: 'Chat de prueba' }],
    turns: new Map([['turn', {
      key: 'turn', session: 'chat', scope: 'same', composer: true,
      started: time(900), first: time(920), last: time(930), ended: time(950),
    }]]),
    requests: new Map([['request', { turn: 'turn', time: time(920), scope: 'same', usage: { input_tokens: 1 } }]]),
    snapshots: [100].map(seconds => ({
      ...row(95, at(18000)), time: time(seconds), source: 'app-server', scope: 'same',
    })),
  };
  const inspect = () => {
    const until = time(1200);
    const overview = analyticsSummary(history, until).periods['24h'].quotaHierarchy[0].blocks5h[0];
    const session = interactionSummary(history, 0, until, [], true).sessionQuotaHistory.blocks[0];
    assert.equal(overview.usedPct, 95);
    assert.equal(overview.unassignedPp, 95);
    assert.deepEqual(overview.unassignedReasons, {
      initialPp: 95, sharedPp: 0, unknownPp: 0, sharedTurns: 0, simultaneousTurns: 0, crossedResets: 0,
      missingReadings: history.snapshots.length === 1 ? 1 : 0,
    });
    assert.equal(overview.prompts, 1);
    assert.equal(overview.projects[0].chats[0].drop5h, session.short.questions.deltaPp);
    return session.short.questions;
  };
  assert.equal(inspect().deltaPp, null);
  history.snapshots.push(...[890, 955].map(seconds => ({ ...history.snapshots[0], time: time(seconds) })));
  assert.equal(inspect().deltaPp, 0);
  assert.equal(inspect().measured, 1);
});

test('dos turnos consecutivos entre las mismas lecturas comparten cuota sin ser simultáneos', () => {
  const time = seconds => Date.parse(at(seconds));
  const turns = [[10, 20], [40, 50]].map(([start, end], i) => ({
    key: String(i), session: 'chat', scope: 'same', composer: true, started: time(start), ended: time(end),
    first: time(start + 1), last: time(end - 1),
  }));
  const history = {
    turns: new Map(turns.map(t => [t.key, t])),
    requests: new Map(turns.map(t => [t.key, { turn: t.key, time: t.first, scope: 'same', usage: { input_tokens: 1 } }])),
    snapshots: [[1, 0], [65, 10]].map(([s, pct]) => ({ ...row(pct, at(18000)), time: time(s), source: 'app-server', scope: 'same' })),
  };
  const block = analyticsSummary(history, time(100)).periods['24h'].quotaBlocks.find(w => w.minutes === 300).blocks[0];
  assert.equal(block.unassignedReasons.sharedPp, 10);
  assert.equal(block.unassignedReasons.sharedTurns, 2);
  assert.equal(block.unassignedReasons.simultaneousTurns, 0);
  const chat = interactionSummary({ ...history, selectedSession: 'chat', sessionCatalog: [{ reference: 'chat' }] }, 0, time(100), [], true).sessionQuotaHistory.blocks[0].short;
  assert.deepEqual(chat.turns.map(t => [t.deltaPp, t.accountDeltaPp]), [[null, 10], [null, 10]]);
  assert.equal(chat.measured, 0);
});

test('un turno entre dos ventanas informa el reinicio sin atribuirle la diferencia entre contadores', () => {
  const time = seconds => Date.parse(at(seconds));
  const history = {
    turns: new Map([['turn', { key: 'turn', session: 'chat', scope: 'same', composer: true,
      started: time(17985), first: time(17990), last: time(18010), ended: time(18030) }]]),
    requests: new Map([['request', { turn: 'turn', time: time(17990), scope: 'same', usage: { input_tokens: 1 } }]]),
    snapshots: [[17980, 71, 18000], [18035, 3, 36000]].map(([t, used, reset]) =>
      ({ ...row(used, at(reset)), time: time(t), source: 'app-server', scope: 'same' })),
  };
  const blocks = analyticsSummary(history, time(18100)).periods['24h'].quotaBlocks.find(w => w.minutes === 300).blocks;
  assert.equal(blocks.length, 2);
  for (const block of blocks) {
    assert.equal(block.unassignedReasons.crossedResets, 1);
    assert.equal(block.attributedDropPp, null);
    assert.equal(block.unassignedPp, block.usedPct);
  }
  // A turn straddling a reset can still have a measurable segment in each counter.
  history.snapshots = [[17980, 20, 18000], [17995, 24, 18000], [18005, 1, 36000], [18035, 6, 36000]]
    .map(([t, used, reset]) => ({ ...row(used, at(reset)), time: time(t), source: 'app-server', scope: 'same' }));
  const measured = analyticsSummary(history, time(18100)).periods['24h'].quotaBlocks.find(w => w.minutes === 300).blocks;
  assert.deepEqual(measured.map(w => [w.partialPp, w.unassignedPp, w.unassignedReasons.crossedResets]),
    [[4, 20, 1], [5, 1, 1]]);
});

test('cuotas por pool deduplican la copia principal y mantienen las ventanas devueltas', () => {
  const primary = { usedPercent: 0, windowDurationMins: 10080, resetsAt: 1767225660 };
  const limit = { limitId: 'codex', primary };
  assert.deepEqual(windowsFrom({rateLimits: limit, rateLimitsByLimitId: { codex: limit }}), [{
    pool: 'codex', slot: 'primary', minutes: 10080, usedPercent: 0, resetsAt: at(60),
  }]);
});

test('reconciliación exige cuenta, pool, duración y reinicio en común', () => {
  const snapshots = [
    { ...row(2), scope: 'same', time: Date.parse(at(5)) },
    { ...row(99), scope: 'unverified', time: Date.parse(at(9)) },
    { ...row(99, at(57)), scope: 'same', time: Date.parse(at(9)) },
  ];
  const result = reconcile(sample(10, row(4)).sample, { snapshots });
  assert.equal(result[0].historical.differencePp, 2);
  assert.equal(reconcile(sample(4, row(4)).sample, { snapshots })[0].historical, null);
});

test('reconciliación preserva el primer empate y excluye lecturas futuras o con otro reinicio', () => {
  const capture = (time, used, reset = 60) => ({ ...row(used, at(reset)), scope: 'same', time: Date.parse(at(time)) });
  const snapshots = [capture(12, 87), capture(7, 8), capture(5, 4), capture(7, 22), capture(8, 31, 120)];
  const current = { observedAt: at(10), windows: [row(14), row(38, at(120)), row(16, at(9))] };
  const result = reconcile(current, { snapshots });
  assert.deepEqual(result.map(item => item.historical?.differencePp), [6, 7, undefined]);
  assert.equal(result[0].historical.observedAt, at(7));
});

test('al deduplicar pesan la fuente, la hora y el plan sin esconder lecturas contradictorias', () => {
  const capture = (t, used, plan = 'plan', source = 'rollout') =>
    ({ ...row(used), source, scope: 'same', time: Date.parse(at(t)), plan });
  const reads = [capture(5, 24), capture(3, 24), capture(5, 21), capture(5, 24, 'nuevo'), capture(5, 24)];
  const official = capture(5, 24, 'plan', 'app-server');
  const series = quotaObservations({ snapshots: reads }, [official], Date.parse(at(5)));
  assert.deepEqual(series.get(300), [reads[1], official, reads[2], reads[3]]);
});

test('aumento simultáneo queda sin asignar incluso si hay un candidato identificable', () => {
  const turns = new Map([
    ['a', { key: 'a', scope: 'same', started: Date.parse(at(3)), ended: null }],
    ['b', { key: 'b', scope: 'unverified', first: Date.parse(at(13)), started: null, ended: null }],
  ]);
  const changes = changesBetween(sample(10, row(1)), sample(20, row(7)), { turns });
  assert.equal(changes[0].deltaPp, 6);
  assert.equal(changes[0].attribution, 'unassigned');
  assert.equal(changes[0].candidateTurns.length, 2);
});

test('reinicio, retroceso y cambios de cuenta no generan consumo', () => {
  const previous = sample(10, row(7));
  for (const current of [sample(20, row(8, at(70))), sample(20, row(5))]) {
    assert.equal(changesBetween(previous, current, emptyHistory)[0].status, 'discontinuity');
  }
  assert.deepEqual(changesBetween(previous, sample(20, row(8), 'another-account'), emptyHistory), []);
});

test('catálogo de Codex con esfuerzos, filas repetidas y modelos sin esfuerzo', () => {
  const models = parseCodexModels([
    { model: 'gpt-nuevo', displayName: 'GPT Nuevo', supportedReasoningEfforts: ['low', { reasoningEffort: 'high' }, null] },
    { model: 'gpt-nuevo', supportedReasoningEfforts: ['high', 'ultra'] },
    { model: 'gpt-simple', displayName: '  ' },
    { id: 'gpt-alterno', defaultReasoningEffort: 'medium' },
    { model: 'gpt-oculto', hidden: true }, { model: 'fallo de lectura' }, null,
  ]);
  assert.deepEqual(models.map(m => [m.id, m.label, m.efforts.map(e => e.id)]), [
    ['gpt-nuevo', 'GPT Nuevo', ['low', 'high', 'ultra']],
    ['gpt-simple', 'gpt-simple', ['default']],
    ['gpt-alterno', 'gpt-alterno', ['medium']],
  ]);
  assert.ok(models.every(m => m.efforts.every(e => e.variant === m.id)));
  assert.throws(() => parseCodexModels([{ model: 'incorrecto /' }]), /catálogo/i);
  assert.deepEqual(parseCodexModels([{ model: 'gpt-oculto', hidden: true }]), []);
});

test('Codex conserva el modo persistente de Astra en llamadas e historial sin extenderlo a otros turnos', () => {
  const line = (type, seconds, payload) => JSON.stringify({ type, timestamp: at(seconds), payload });
  const meta = line('session_meta', 0, { id: 'thread-a', creator_account_id: 'account-a' });
  const model = 'gpt-6.3-astra';
  const request = (turn_id, seconds) => line('token_usage_record', seconds, {
    turn_id, model, response_id: String(seconds), usage: { input_tokens: 12, output_tokens: 3 },
  });
  const history = summarizeRollout([meta], [
    line('turn_context', 1, { turn_id: 'a', model, effort: 'persistent' }), request('a', 2),
    line('turn_context', 3, { turn_id: 'b', model, effort: 'high' }), request('b', 4),
    line('turn_context', 5, { turn_id: 'c', model, collaboration_mode: {
      mode: 'default', settings: { reasoning_effort: 'persistent' },
    } }), request('c', 6),
    line('turn_context', 7, { turn_id: 'd', model, effort: 'unknown-mode' }), request('d', 8),
  ], 'account-a', Buffer.alloc(32));
  assert.deepEqual([...history.requests.values()].map(r => r.effort ?? null), ['persistent', 'high', 'persistent', null]);
  const { turns } = interactionSummary(history, Date.parse(at(0)), Date.parse(at(9)));
  assert.deepEqual(turns.map(t => t.reasoningEfforts), [[], ['persistent'], ['high'], ['persistent']]);
  const onlyResponse = summarizeRollout([meta], [
    line('token_usage_record', 1, { turn_id: 'e', response_id: 'r', model,
      reasoning_effort: 'persistent', usage: { input_tokens: 4 } }),
  ], 'account-a', Buffer.alloc(32));
  assert.deepEqual(interactionSummary(onlyResponse, 0, Date.parse(at(3))).turns[0].reasoningEfforts, ['persistent']);
});

test('Codex conserva el contexto vigente después de alternar modelos y prioriza el esfuerzo de la respuesta', () => {
  const meta = JSON.stringify({ type: 'session_meta', payload: { id: 'tid', creator_account_id: 'a' } });
  const context = (i, model, effort) => JSON.stringify({ type: 'turn_context', timestamp: at(i),
    payload: { turn_id: 'a', collaboration_mode: { settings: { model, reasoning_effort: effort, developer_instructions: 'privado' } } } });
  const request = (i, fields = {}) => JSON.stringify({ type: 'token_usage_record', timestamp: at(i),
    payload: { turn_id: 'a', response_id: String(i), usage: { input_tokens: 2, output_tokens: 1 }, ...fields } });
  const history = summarizeRollout([meta], [
    context(1, 'gpt-futuro', 'high'), request(2), context(3, 'gpt-mini', 'low'), request(4),
    context(5, 'gpt-futuro', 'high'), request(6), request(7, { model: 'gpt-final', reasoning_effort: 'ultra' }),
  ], 'a', Buffer.alloc(32));
  const records = [...history.requests.values()];
  assert.deepEqual(records.map(r => [r.model, r.effort]), [
    ['gpt-futuro', 'high'], ['gpt-mini', 'low'], ['gpt-futuro', 'high'], ['gpt-final', 'ultra'],
  ]);
  assert.doesNotMatch(JSON.stringify(records), /privado/);
});

test('Codex usa el modelo de la respuesta aunque cambie respecto al contexto configurado', () => {
  const meta = JSON.stringify({ type: 'session_meta', payload: { id: 'tid', creator_account_id: 'account-a' } });
  const history = summarizeRollout([meta], [
    JSON.stringify({ type: 'turn_context', timestamp: at(1), payload: { turn_id: 'a', model: 'gpt-6-sol' } }),
    JSON.stringify({ type: 'token_usage_record', timestamp: at(2), payload: { turn_id: 'a', response_id: '1',
      model: 'gpt-6.3-astra', usage: { input_tokens: 100, output_tokens: 20 } } }),
  ], 'account-a', Buffer.alloc(32));
  assert.equal([...history.requests.values()][0].model, 'gpt-6.3-astra');
});

test('solicitudes deduplicadas; ausencias quedan fuera de la suma y de la cobertura', () => {
  const meta = JSON.stringify({type: 'session_meta', payload: {id:'thread-a', creator_account_id: 'account-a'}});
  const record = (seconds, id, usage) => JSON.stringify({type:'token_usage_record', timestamp:at(seconds),
    payload:{turn_id:'turn-a', response_id:id, usage, thread_token_usage:{input_tokens:999}}});
  const history = summarizeRollout([meta], [
    record(2, 'req-a', { input_tokens: 8, cached_input_tokens: 0 }),
    record(2, 'req-a', { input_tokens: 8 }),
    record(3, 'req-b', { input_tokens: 5 }),
    record(4, null, { input_tokens: 10 }),
    '{',
  ], 'account-a', Buffer.alloc(32));
  const summary = requestSummary(history, Date.parse(at(0)), Date.parse(at(4)));
  assert.deepEqual(summary.sameAccount.observedCounts, { input_tokens: 13, cached_input_tokens: 0 });
  assert.deepEqual(summary.sameAccount.fieldCoverage, { input_tokens: 2, cached_input_tokens: 1 });
  assert.equal(history.malformed, 1);
  assert.equal(history.omittedRequests, 1);
  assert.equal(summary.sameAccount.observedRequests, 2);
});

test('una solicitud sin identidad que se omite del rollout deja el tramo sin atribución', async () => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-quota-gap-'));
  const sessions = join(home, 'sessions');
  const file = join(sessions, 'rollout-fixture.jsonl');
  try {
    await mkdir(sessions);
    const rows = [
      { type: 'session_meta', timestamp: at(0), payload: { id: 'fixture', creator_account_id: 'fixture-account' } },
      { type: 'token_usage_record', timestamp: at(130), payload: { response_id: 'req-a', usage: { input_tokens: 3 } } },
    ];
    await writeFile(file, rows.map(row => JSON.stringify(row)).join('\n') + '\n');
    const { coverage } = await recentHistory(home, 'fixture-account', Buffer.alloc(32));
    assert.equal(coverage.requestsWithoutIdentity, 1);
    const chat = quotaLedgerFixture([{ key: 'a', start: 120, end: 160 }], [
      [119, 10, 18000], [161, 13, 18000],
    ]);
    const { turns } = interactionSummary({ ...chat, coverage }, 0, Date.parse(at(200)), [], true);
    assert.equal(turns[0].quota[0].status, 'coverage-incomplete');
    assert.equal(turns[0].quota[0].deltaPp, null);
  } finally {
    await rm(file, { force: true });
    await rmdir(sessions);
    await rmdir(home);
  }
});


test('una variación de un segundo en el reinicio futuro conserva la ventana', () => {
  const previous = sample(10, row(1, at(60)));
  const current = sample(20, row(2, at(61)));
  assert.equal(changesBetween(previous, current, emptyHistory)[0].deltaPp, 1);
});

test('el detalle de interacción presenta solicitudes de la cuenta verificada, sin texto de conversación', () => {
  const line = (type, seconds, payload) => JSON.stringify({ type, timestamp: at(seconds), payload });
  const meta = line('session_meta', 0, { id: 'thread-a', creator_account_id: 'account-a' });
  const context = line('turn_context', 2, { turn_id: 'turn-a', model: 'gpt-6.2-sol', effort: 'low', summary: 'private text' });
  const request = line('token_usage_record', 4, { turn_id: 'turn-a', response_id: 'req-a', usage: { input_tokens: 12, output_tokens: 0 } });
  const end = line('event_msg', 5, { type: 'task_complete', turn_id: 'turn-a', duration_ms: 3000, last_agent_message: 'private text' });
  const late = line('token_usage_record', 10, { turn_id: 'turn-a', response_id: 'req-late', usage: { input_tokens: 1 } });
  const result = summarizeRollout([meta], [context, request, request, end, late], 'account-a', Buffer.alloc(32));
  const detail = interactionSummary(result, Date.parse(at(0)), Date.parse(at(7)));
  assert.equal(detail.observedTurns, 1);
  const [turn] = detail.turns;
  assert.deepEqual(turn.configuredModels, ['gpt-6.2-sol']);
  assert.deepEqual(turn.reasoningEfforts, ['low']);
  assert.equal(turn.durationMs, 3000);
  assert.equal(turn.status, 'completed');
  assert.equal(turn.observedRequests, 1);
  assert.deepEqual(turn.requests, [{ at: at(4), usage: { input_tokens: 12, output_tokens: 0 }, costUsd: 0.000024, tier: 'standard', contextTokens: 12 }]);
  assert.doesNotMatch(JSON.stringify(detail), /private text|thread-a|account-a|req-a/);
  assert.equal(interactionSummary(result, Date.parse(at(0)), Date.parse(at(4))).turns[0].status, 'end-unobserved');
  const unverified = summarizeRollout([meta], [context, request, end], null, Buffer.alloc(32));
  assert.equal(interactionSummary(unverified, Date.parse(at(0)), Date.parse(at(7))).observedTurns, 0);
});

function impactFixture(options = {}) {
  const observed = (seconds, usage, extra) => ({
    ...row(usage, at(600)), time: Date.parse(at(seconds)), scope: 'same', source: 'rollout', ...extra,
  });
  const turn = {
    reference: 'a', startedAt: at(10), endedAt: at(20), firstRequest: Date.parse(at(13)), lastRequest: Date.parse(at(19)),
    ...options.turn,
  };
  const history = {
    snapshots: options.snapshots?.(observed) ?? [
      observed(8, 9), observed(13, 10), observed(21, 11),
      observed(8, 20, { minutes: 10080 }), observed(22, 20, { minutes: 10080 }),
    ],
    turns: new Map((options.others ?? []).map(other => [other.key, other])),
  };
  const series = quotaObservations(history, options.live ?? [], options.until ?? Date.parse(at(30)));
  return interactionQuota(series, turn, history);
}

test('mide puntos porcentuales por ventana y conserva las lecturas exactas', () => {
  const [short, week] = impactFixture();
  assert.equal(short.status, 'observed');
  assert.equal(short.deltaPp, 2);
  assert.equal(short.before.at, at(8));
  assert.equal(short.after.at, at(21));
  assert.equal(short.resetsAt, at(600));
  assert.equal(week.deltaPp, 0);
});

test('un intervalo con otro turno queda sin repartir', () => {
  const [short] = impactFixture({ others: [{key:'b', started:Date.parse(at(15)), ended:Date.parse(at(22))}] });
  assert.equal(short.status, 'shared');
  assert.equal(short.deltaPp, 2);
  assert.equal(short.otherTurns, 1);
});

test('Codex conserva la baja neta como parcial ante un eco breve confirmado en el mismo período', () => {
  const snapshots = add => [add(8, 9), add(12, 10), add(13, 9), add(14, 9), add(21, 10)];
  const [impact] = impactFixture({ snapshots });
  assert.equal(impact.deltaPp, 1);
  assert.equal(impact.fluctuated, true);
  for (const invalid of [
    add => [add(8, 9), add(12, 11), add(13, 9), add(21, 11)],
    add => [add(8, 9), add(12, 10), add(21, 9)],
    add => [add(8, 9), add(12, 10), add(13, 9, { resetsAt: at(800) }), add(21, 10)],
    add => [add(8, 9), add(12, 10), add(13, 9), add(21, 10)].map(p => ({ ...p, source: 'app-server' })),
  ]) assert.equal(impactFixture({ snapshots: invalid })[0].status, 'discontinuity');
});

test('el turno abierto muestra un intervalo parcial, aun si la cuenta se consultó después', () => {
  const [short] = impactFixture({ turn: { endedAt: null } });
  assert.equal(short.status, 'partial');
  assert.equal(short.hasEnd, false);
  assert.equal(short.deltaPp, 2);
});

test('rechaza reinicios, descensos y lecturas no verificadas', () => {
  for (const snapshots of [
    add => [add(8, 9), add(21, 10, { resetsAt: at(590) })],
    add => [add(8, 9), add(21, 8)],
  ]) assert.equal(impactFixture({ snapshots })[0].status, 'discontinuity');
  const [short] = impactFixture({ snapshots: add => [add(8, 9, { scope: 'unverified' }), add(21, 11)] });
  assert.equal(short.status, 'unavailable');
  assert.equal(short.deltaPp, null);
});

test('prioriza la lectura oficial posterior más reciente y separa cuentas', () => {
  const captures = [
    sample(22, row(11, at(600))),
    sample(25, row(12, at(601))),
    sample(26, row(99, at(600)), 'another-account'),
  ];
  const live = liveQuotaPoints(captures, 'test-account');
  const [short] = impactFixture({ live });
  assert.equal(short.after.at, at(25));
  assert.equal(short.after.source, 'app-server');
  assert.equal(short.deltaPp, 3);
});


test('usa la lectura posterior anterior a la siguiente pregunta cuando está disponible', () => {
  const live = liveQuotaPoints([
    sample(25, row(13, at(600))),
  ], 'test-account');
  const [short] = impactFixture({
    live, others: [{key:'b', started:Date.parse(at(24)), ended:Date.parse(at(27))}],
  });
  assert.equal(short.after.at, at(21));
  assert.equal(short.status, 'observed');
  assert.equal(short.deltaPp, 2);
});

test('actualiza la baja cuando aparece una lectura posterior a la consulta oficial', () => {
  const live = liveQuotaPoints([sample(22, row(11, at(600)))], 'test-account');
  const [impact] = impactFixture({
    live, snapshots: add => [add(8, 9), add(24, 12)],
  });
  assert.equal(impact.after.at, at(24));
  assert.equal(impact.deltaPp, 3);
});

test('Antigravity conserva la baja neta aunque fluctúen lecturas oficiales de la misma ventana', () => {
  const agy = { source: 'agy-cli' };
  const [impact] = impactFixture({ snapshots: add => [
    add(8, 36.4808, agy), add(13, 35.6112, agy), add(21, 41.3108, agy),
  ] });
  assert.equal(impact.status, 'observed');
  assert.equal(impact.deltaPp, 4.83);
  assert.equal(impact.fluctuated, true);

  const [reset] = impactFixture({ snapshots: add => [
    add(8, 36.4808, agy), add(13, 35.6112, agy), add(21, 41.3108, { ...agy, resetsAt: at(900) }),
  ] });
  assert.equal(reset.status, 'discontinuity');
  assert.equal(reset.deltaPp, null);
});

test('si ya empezó otra pregunta, usa la lectura posterior más cercana al cierre', () => {
  const live = liveQuotaPoints([
    sample(23, row(12, at(600))), sample(26, row(16, at(600))),
  ], 'test-account');
  const [impact] = impactFixture({
    live, snapshots: add => [add(8, 9)],
    others: [{ key: 'b', started: Date.parse(at(21)), ended: Date.parse(at(27)) }],
  });
  assert.equal(impact.after.at, at(23));
  assert.equal(impact.status, 'shared');
  assert.equal(impact.deltaPp, 3);
});

test('resume bloques de 5 horas y semanas reales por chat, sin duplicar bajas compartidas ni reinicios', () => {
  const turn = (key, started, ended, session = 'chat-a', composer = true) => ({
    key, session, composer, scope: 'same', started: Date.parse(at(started)), ended: Date.parse(at(ended)),
    first: Date.parse(at(started + 1)), last: Date.parse(at(ended - 1)),
  });
  const turns = [
    turn('first', 100, 120),
    turn('shared', 700, 730),
    turn('other-chat', 715, 750, 'chat-b'),
    turn('crosses-reset', 17990, 18015),
    turn('automatic', 18200, 18220, 'chat-a', false),
    turn('next-week', 32000, 32020),
    turn('idle-short-window', 36100, 36120),
  ];
  const snapshots = [
    [95,     0, 18000, 10], [125,   70, 18001, 20],
    [695,   70, 18000, 20], [735,   98, 18001, 40],
    [17985, 98, 18000, 55], [17995, 99, 18001, 56],
    [18002,  1, 36000, 57], [18020,  3, 36000, 58],
    [18195,  3, 36000, 58], [18225, 24, 36000, 62],
    [31995, 25, 36000,  1], [32025, 30, 36000,  4],
    [36095,  0, 54095,  4], [36125,  0, 54125,  6],
  ].flatMap(([time, short, reset, weekly]) => [
    row(short, at(reset)),
    { ...row(weekly, at(time < 30000 ? 30500 : 634800)), minutes: 10080 },
  ].map(window => ({ ...window, time: Date.parse(at(time)), scope: 'same', source: 'rollout' })));
  const history = {
    selectedSession: 'chat-a', sessionCatalog: [{ reference: 'chat-a' }], snapshots,
    turns: new Map(turns.map(t => [t.key, t])),
    requests: new Map(turns.map(t => [t.key, { turn: t.key, time: t.last, scope: 'same', usage: { input_tokens: 1 } }])),
  };
  const { sessionQuotaHistory: summary } = interactionSummary(history, Date.parse(at(300)), Date.parse(at(37000)), [], true);
  assert.deepEqual(summary.blocks.map(block => [
    block.startsAt, block.resetsAt, block.short.deltaPp, block.short.measured, block.short.partial,
    block.weekly.map(part => part.deltaPp),
  ]), [
    [at(18000), at(36000), 28, 3, 1, [5, 3]],
    [at(0), at(18000), 71, 2, 1, [11]],
  ]);
  assert.deepEqual(summary.weeks.map(week => [week.active, week.deltaPp]), [[true, 5], [false, 17]]);
  assert.equal(summary.weeks[1].endsAt, summary.weeks[0].startsAt);

  const buckets = [{ pool: 'gemini', minutes: 300 }, { pool: 'gemini', minutes: 10080 }, { pool: 'claude_gpt', minutes: 300 }];
  const agHistory = { ...history,
    requests: new Map([...history.requests].map(([key, req]) => [key, { ...req, model: 'gemini-test' }])),
    snapshots: snapshots.flatMap(point => ['gemini', 'claude_gpt'].map(pool => ({ ...point, pool }))),
  };
  const ag = interactionSummary(agHistory, 0, Date.parse(at(37000)), [], true, { buckets });
  assert.ok(ag.turns.every(turn => turn.quota.every(impact => impact.pool === 'gemini')));
  assert.deepEqual(ag.sessionQuotaHistory.blocks.map(block => [block.pool, block.short.deltaPp]), [['gemini', 28], ['gemini', 71]]);
});


test('un subagente de Codex no vuelve a ejecutar el historial heredado al crearse', async () => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-fork-'));
  try {
    await mkdir(join(home, 'sessions'));
    const line = (type, payload) => JSON.stringify({ type, timestamp: at(20), payload });
    const event = (type, id) => line('event_msg', { type, turn_id: id, root_turn_id: id });
    const lines = [
      line('session_meta', { id: 'child', parent_thread_id: 'parent', creator_account_id: 'account-a', subagent_history_start_ordinal: 5 }),
      event('task_started', 'old'), line('response_item', { type: 'reasoning', text: 'x'.repeat(1000) }),
      event('task_complete', 'old'), event('turn_aborted', 'parent'),
      line('event_msg', { type: 'task_started', turn_id: 'fresh', root_turn_id: 'parent' }),
      line('token_usage_record', { turn_id: 'fresh', response_id: 'req', usage: { input_tokens: 1 } }),
      event('task_complete', 'fresh'),
    ];
    await writeFile(join(home, 'sessions', 'rollout-child.jsonl'), lines.join('\n') + '\n');
    const history = await recentHistory(home, 'account-a', Buffer.alloc(32));
    assert.equal(history.turns.size, 1);
    assert.equal(history.requests.size, 1);
    assert.ok(history.turns.get([...history.requests.values()][0].turn)?.ended);
  } finally { await rm(home, { recursive: true, force: true }); }
});

test('el chat y el detalle reúnen las skills de la familia una vez, sin exponer comandos ni otras cuentas', () => {
  const base = { scope: 'same', family: 'job', first: 1000, last: 7000, started: 1000, ended: 7000 };
  const skill = { name: 'implementar', time: 2200, origin: 'manual', evidence: 'injected', raw: 'private' };
  const review = { name: 'revisar-codigo', time: 3000, origin: 'agent', evidence: 'read' };
  const history = { turns: new Map([
    ['t', { ...base, key: 't', session: 'chat', composer: true, skills: [skill, { ...skill, name: 'future', time: 9000 }] }],
    ['c', { ...base, key: 'c', session: 'child', child: true, skills: [review, { ...review, time: 4000 }] }],
    ['u', { ...base, key: 'u', scope: 'unverified', skills: [{ ...review, name: 'unverified' }] }],
  ]), requests: new Map(), snapshots: [], selectedSession: 'chat', sessionCatalog: [] };
  const prepared = prepareQuotaReport(history, 8000, 'codex', []);
  const summary = interactionSummary(history, 0, 8000, [], true, undefined, prepared, { summariesOnly: true });
  const expected = [
    { name: 'implementar', at: new Date(2200).toISOString(), origin: 'manual', evidence: 'injected' },
    { name: 'revisar-codigo', at: new Date(3000).toISOString(), origin: 'agent', evidence: 'read' },
  ];
  assert.deepEqual(summary.turns[0].skills, expected);
  assert.deepEqual(interactionDetail(history, prepared, 'codex', 't').skills, expected);
  assert.equal(interactionSummary(history, 0, 8000).turns[0].skills, undefined);
  for (const provider of ['codex', 'claude']) {
    const { quotaHierarchy: [week] } = analyticsSummary(history, 8000, provider, [], undefined, undefined,
      { desktopLean: true }).periods['30d'];
    assert.equal(week.hasOfficialWeek, false);
    assert.deepEqual(week.directProjects[0].chats[0].items[0].skills, expected);
  }
});

test('las skills de Antigravity respetan el grupo de cada llamada en un prompt mixto', () => {
  const read = { name: 'implementar', time: 2100, evidence: 'read', origin: 'agent' };
  const turn = { key: 'a', session: 'c', scope: 'same', first: 1000, last: 5000, started: 1000, ended: 5000, composer: true,
    skills: [{ ...read, pool: 'gemini' }, { ...read, pool: 'claude_gpt', time: 3400 },
      { ...read, name: 'revisar-codigo', pool: 'gemini' }, { ...read, name: 'ambiguo' }] };
  const requests = new Map(['Gemini 4 Neon', 'Claude Opus 5.5'].map((model, i) =>
    [model, { turn: 'a', model, scope: 'same', time: 2000 + i * 1000, usage: {} }]));
  const history = { turns: new Map([['a', turn]]), requests, snapshots: [], selectedSession: 'c', sessionCatalog: [] };
  const { turns: [result] } = interactionSummary(history, 0, 6000, [], true, { buckets: [] }, undefined, { summariesOnly: true });
  assert.equal(result.skills.length, 3);
  assert.deepEqual(result.byPool.gemini.skills.map(s => s.name), ['implementar', 'revisar-codigo']);
  assert.deepEqual(result.byPool.claude_gpt.skills.map(s => s.name), ['implementar']);
  const { quotaHierarchy } = analyticsSummary(history, 6000, 'antigravity', [], { buckets: [] }, undefined,
    { desktopLean: true }).periods['30d'];
  assert.equal(quotaHierarchy.length, 2);
  for (const week of quotaHierarchy)
    assert.deepEqual(week.directProjects[0].chats[0].items[0].skills, result.byPool[week.pool].skills);
});

test('una pregunta agrupa llamadas propias y delegadas sin convertirlas en otros envíos', () => {
  const line = (type, seconds, payload) => JSON.stringify({ type, timestamp: at(seconds), payload });
  const head = id => [line('session_meta', 0, { id, creator_account_id: 'account-a' })];
  const begin = (seconds, turn, root, trigger, parent) => line('event_msg', seconds, {
    type: 'task_started', turn_id: turn, root_turn_id: root,
    turn_attribution: { turn_trigger: trigger, parent_turn_id: parent },
  });
  const user = (seconds, kind, provenance, value) => line('response_item', seconds, {
    type: 'message', role: 'user', id: 'id-' + seconds,
    content: [{ type: 'input_text', text: value }],
    internal_chat_message_metadata_passthrough: {
      turn_id: 'main', content_item_kinds: [kind], content_item_metadata: [{ provenance: { type: provenance } }],
    },
  });
  const request = (seconds, turn, root) => line('token_usage_record', seconds, {
    turn_id: turn, root_turn_id: root, response_id: 'req-' + seconds, usage: { input_tokens: 100 },
  });
  const end = (seconds, turn) => line('event_msg', seconds, { type: 'task_complete', turn_id: turn });
  const salt = Buffer.alloc(32);
  const main = summarizeRollout(head('thread-a'), [
    begin(10, 'main', 'main', 'composer'),
    line('turn_context', 10, { turn_id: 'main', effort: 'persistent' }),
    user(11, 'environments.environment_context', 'harness', 'contexto interno'),
    user(12, 'user.text', 'user', 'Una pregunta real'),
    request(13, 'main', 'main'),
    line('response_item', 14, { type: 'function_call', name: 'shell_command', call_id: 'tool-1', arguments: 'test-private' }),
    line('response_item', 15, { type: 'function_call', name: 'shell_command', call_id: 'tool-1', arguments: 'test-private' }),
    request(16, 'main', 'main'),
    user(17, 'user.text', 'user', 'Aclaración'), end(19, 'main'),
  ], 'account-a', salt, true);
  const childHead = [line('session_meta', 0, { id: 'thread-b', creator_account_id: 'account-a',
    source: { subagent: { thread_spawn: { parent_thread_id: 'thread-a', agent_nickname: 'Fixture Agent' } } } })];
  const child = summarizeRollout(childHead, [
    begin(14, 'child', 'main', 'agent', 'main'),
    line('turn_context', 15, { turn_id: 'child', effort: 'high' }),
    request(18, 'child', 'main'), end(20, 'child'),
  ], 'account-a', salt);
  const unknown = summarizeRollout(head('thread-c'), [
    request(23, 'separate', 'separate'), end(25, 'separate'),
  ], 'account-a', salt);
  const history = {
    turns: new Map([...main.turns, ...child.turns, ...unknown.turns]),
    requests: new Map([...main.requests, ...child.requests, ...unknown.requests]),
    snapshots: [8, 21].map((seconds, index) => ({
      ...row(10 + index * 2, at(600)), time: Date.parse(at(seconds)), scope: 'same', source: 'rollout',
    })),
  };
  const result = interactionSummary(history, Date.parse(at(0)), Date.parse(at(30)));
  assert.equal(result.observedQuestions, 1);
  assert.equal(result.observedOtherTurns, 1);
  const [question, other] = result.turns;
  const selectedSession = [...main.turns.values()][0].session;
  const chat = interactionSummary({ ...history, selectedSession, sessionCatalog: [] }, 0, Date.parse(at(30)), [], true);
  const measured = chat.turns[0];
  assert.deepEqual(measured.reasoningEfforts, ['persistent']);
  assert.deepEqual(measured.requests.map(r => r.effort), ['persistent', 'persistent', 'high']);
  assert.deepEqual(measured.activity.map(actor => [actor.label, actor.calls, actor.quota.length]),
    [['Agente principal', 2, 0], ['Fixture Agent', 1, 0]]);
  assert.deepEqual(measured.toolCalls, [{ name: 'shell_command', actor: 'Agente principal', at: at(14) }]);
  assert.equal(measured.observedTools, 1);
  assert.equal(measured.quota[0].deltaPp, 2);
  assert.ok(!JSON.stringify(chat).includes('test-private'));

  const requests = new Map([...history.requests].map(([key, request]) => [key, {
    ...request, model: history.turns.get(request.turn)?.child ? 'claude-test' : 'gemini-test',
  }]));
  const buckets = ['gemini', 'claude_gpt'].map(pool => ({ pool, minutes: 300 }));
  const ag = interactionSummary({ ...history, selectedSession, sessionCatalog: [], requests,
    snapshots: buckets.flatMap(({ pool }) => history.snapshots.map(point => ({ ...point, pool, source: 'agy-cli' }))),
  }, 0, Date.parse(at(30)), [], true, { buckets });
  assert.deepEqual(ag.turns[0].activity.map(actor => [actor.label, actor.quota[0]?.pool, actor.quota[0]?.deltaPp]),
    [['Agente principal', 'gemini', 2], ['Fixture Agent', 'claude_gpt', 2]]);
  assert.equal(question.promptPreview, 'Una pregunta real');
  assert.equal(question.messageCount, 2);
  assert.equal(question.sentAt, at(12));
  assert.equal(question.endedAt, at(20));
  assert.equal(question.observedRequests, 3);
  assert.equal(question.additionalRequests, 2);
  assert.equal(question.childRequests, 1);
  assert.deepEqual(question.requests.map(r => r.kind), ['first', 'followup', 'related']);
  assert.equal(question.quota[0].status, 'observed');
  assert.equal(question.quota[0].otherTurns, 0);
  assert.equal(question.quota[0].deltaPp, 2);
  assert.equal(other.kind, 'other');
  assert.doesNotMatch(JSON.stringify(result), /contexto interno|Aclaración|thread-a/);
});

test('la sesión elegida recupera mensajes fuera de la cola, procesa anexos y separa otros chats', async () => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-session-test-'));
  try {
    const sessions = join(home, 'sessions');
    const archives = join(home, 'archived_sessions');
    await mkdir(sessions);
    await mkdir(archives);
    const file = join(sessions, 'rollout-first.jsonl');
    const archive = join(archives, 'rollout-second.jsonl.zst');
    const line = (type, seconds, payload) => JSON.stringify({ type, timestamp: at(seconds), payload });
    const header = id => line('session_meta', -200000, { id, creator_account_id: 'account' });
    const question = (start, id) => [
      line('event_msg', start, { type:'task_started', turn_id:id, root_turn_id:id, turn_attribution:{ turn_trigger:'composer' } }),
      line('token_usage_record', start+1, { turn_id:id, root_turn_id:id, response_id:'res-'+id, usage:{ input_tokens:3 } }),
      line('event_msg', start+2, { type:'task_complete', turn_id:id }),
    ];
    await writeFile(archive, zstdCompressSync(Buffer.from([header('archive'), ...question(-100, 'archive-turn')].join('\n')+'\n')));
    await utimes(archive, new Date(0), new Date(0));
    const last = question(12, 'last');
    await writeFile(file, [header('active'), ...question(-100000, 'old'),
      line('ignored', -90000, { padding:'a'.repeat(2.1 * 1024 * 1024) }),
      ...last.slice(0, 2)].join('\n')+'\n'+last[2].slice(0,15));
    const opts = { selected: null, cache: new Map() };
    const collect = async () => {
      const history = await recentHistory(home, 'account', Buffer.alloc(32), false, opts);
      return interactionSummary(history, Date.parse(at(0)), Date.parse(at(90)), [], true);
    };

    const first = await collect();
    assert.equal(first.sessions.length, 2);
    assert.equal(first.observedQuestions, 2);
    assert.equal(first.turns[0].status, 'end-unobserved');
    assert.equal(first.turns[1].sentAt, at(-100000));
    await appendFile(file, last[2].slice(15)+'\n');
    const updated = await collect();
    assert.equal(updated.observedQuestions, 2);
    assert.equal(updated.turns[0].status, 'completed');

    opts.selected = updated.sessions.find(session => session.reference !== updated.selectedSession).reference;
    const switched = await collect();
    assert.equal(switched.selectedSession, opts.selected);
    assert.equal(switched.observedQuestions, 1);
    assert.equal(switched.turns[0].sentAt, at(-100));

    opts.selected = null;
    opts.projectIndex = prepareProjectIndex({ projects: [], threads: [
      { id: 'active', updatedAt: Date.parse(at(15)) / 1000 },
      { id: 'archive', updatedAt: Date.parse(at(20)) / 1000 },
    ] }, Buffer.alloc(32));
    const ordered = await collect();
    assert.equal(ordered.sessions[0].reference, switched.selectedSession);
    assert.equal(ordered.selectedSession, switched.selectedSession);
  } finally {
    await rm(join(home, 'sessions', 'rollout-first.jsonl'), { force: true });
    await rm(join(home, 'archived_sessions', 'rollout-second.jsonl.zst'), { force: true });
    for (const folder of [join(home, 'sessions'), join(home, 'archived_sessions'), home])
      await rmdir(folder).catch(error => { if (error.code !== 'ENOENT') throw error; });
  }
});

test('Codex Desktop sigue el proyecto al moverlo y respeta cuenta, host y chats desvinculados', async t => {
  const home = await mkdtemp(join(tmpdir(), 'codex-projects-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const catalog = {
    projects: ['a', 'b'].map(id => ({ id, name: 'App', roots: [{ path: 'C:/' + id }] })),
    threads: ['moved', 'native', 'loose', 'remote', 'legacy', 'ambiguous'].map(id => ({
      id, cwd: ['legacy', 'ambiguous'].includes(id) ? 'C:/old' : 'C:/a',
      projectId: id === 'native' ? 'a' : undefined,
    })),
  };
  assert.equal(await withDesktopMembership(home, catalog), catalog);
  const db = new DatabaseSync(join(home, '.codex-global-state.sqlite'));
  try {
    db.exec('CREATE TABLE settings(scope TEXT, key TEXT, value TEXT)');
    const put = (key, value) => db.prepare("INSERT INTO settings VALUES ('global', ?, ?)").run(key, JSON.stringify(value));
    put('thread-project-assignments', Object.fromEntries(
      ['moved', 'native', 'remote', 'legacy', 'ambiguous', 'foreign'].map(id =>
        [id, { projectKind: 'local', projectId: ['legacy', 'ambiguous'].includes(id) ? id : 'desktop' }])));
    put('thread-project-membership-host-ids', { moved: 'local', remote: 'ssh' });
    put('projectless-thread-ids', ['loose']);
    put('local-projects', { legacy: { rootPaths: ['C:/b'] }, ambiguous: { rootPaths: ['C:/a', 'C:/b'] } });
    put('app-server-project-id-by-legacy-project-id-by-host', { ['local:' + home]: { desktop: 'b' } });
  } finally { db.close(); }
  const read = async () => prepareProjectIndex(await withDesktopMembership(home, catalog), Buffer.alloc(32));
  const index = await read();
  const ref = id => sessionProject(index, id).projectReference;
  assert.equal(ref('moved'), index.projects.get('b').reference);
  assert.equal(ref('native'), index.projects.get('a').reference);
  assert.equal(ref('remote'), index.projects.get('a').reference);
  assert.equal(ref('loose'), undefined);
  assert.equal(ref('legacy'), ref('moved'));
  assert.equal(ref('ambiguous'), undefined);
  assert.ok(!index.threads.has('foreign'));
  catalog.projects[1].roots = [{ path: 'D:/renamed' }];
  assert.equal(sessionProject(await read(), 'moved').projectReference, ref('moved'));
  catalog.projects.pop();
  const withoutProject = await read();
  assert.equal(sessionProject(withoutProject, 'moved').projectReference, undefined);
  assert.equal(sessionProject(withoutProject, 'native').projectReference, ref('native'));
});

test('Codex retira proyectos borrados aunque la lista de chats archivados sea parcial', () => {
  const salt = Buffer.alloc(32);
  const first = prepareProjectIndex({
    projects: [{ id: 'old', name: 'Antes' }],
    threads: [{ id: 'archived', projectId: 'old', name: 'Anterior' }, { id: 'active', projectId: 'old' }],
  }, salt);
  const latest = prepareProjectIndex({
    projects: [{ id: 'new', name: 'Ahora' }],
    threads: [{ id: 'active', projectId: 'new' }],
    partial: true, projectsPartial: false,
  }, salt, {}, first);
  assert.deepEqual(latest.projectList.map(p => p.name), ['Ahora']);
  assert.equal(sessionProject(latest, 'archived').nativeTitle, 'Anterior');
  assert.equal(sessionProject(latest, 'archived').projectReference, undefined);
  assert.equal(sessionProject(latest, 'active').projectReference, latest.projects.get('new').reference);
  const complete = prepareProjectIndex({ projects: [], threads: [] }, salt, {}, latest);
  assert.equal(complete.threads.size, 0);
});

test('agrupa por el proyecto de Codex y solo usa una carpeta raíz inequívoca como respaldo', () => {
  const data = {
    projects: [
      { id: 'p1', name: 'Principal', roots: [{path:'C:/Trabajo'}] },
      { id: 'p2', name: 'Subproyecto', roots: [{path:'C:/Trabajo/Sub'}] },
      { id: 'p3', name: 'Duplicado A', roots: [{path:'C:/Compartido'}] },
      { id: 'p4', name: 'Duplicado B', roots: [{path:'C:/Compartido/'}] },
    ],
    threads: [
      { id:'native', name:'Nombre en Codex', projectId:'p1', cwd:'C:/Trabajo/Sub', path:'C:/datos/rollout.jsonl' },
      { id:'legacy', projectId:null, cwd:'\\\\?\\C:\\TRABAJO\\Sub\\Codigo' },
      { id:'removed', projectId:'unknown', cwd:'C:/Trabajo/Sub' },
    ],
  };
  const index = prepareProjectIndex(data, Buffer.alloc(32));
  assert.equal(projectPath('\\\\?\\UNC\\Servidor\\Share\\Folder'), '\\\\servidor\\share\\folder');
  assert.equal(index.files.has(projectPath('\\\\?\\C:\\DATOS\\rollout.jsonl')), true);
  assert.deepEqual(sessionProject(index, 'native'), {
    nativeTitle:'Nombre en Codex', projectReference:index.projects.get('p1').reference, projectSource:'codex',
  });
  assert.equal(sessionProject(index, 'legacy').projectReference, index.projects.get('p2').reference);
  assert.equal(sessionProject(index, 'legacy').projectSource, 'folder');
  assert.equal(sessionProject(index, 'removed').projectReference, undefined);
  assert.equal(sessionProject(index, 'missing', 'C:/TrabajoAux').projectReference, undefined);
  assert.equal(sessionProject(index, 'missing', 'C:/Compartido/Otro').projectReference, undefined);
});


test('vincula carpetas movidas y agrupa carpetas históricas sin cambiar asignaciones nativas', () => {
  const data = {
    projects: [
      { id:'tools', name:'Herramientas', roots:[{path:'C:/Actual'}] },
      { id:'other', name:'Otro', roots:[{path:'C:/Otro'}] },
    ],
    threads: [
      {id:'moved', cwd:'C:/Antigua'},
      {id:'legacy', cwd:'C:/SKILLS/Subcarpeta'},
      {id:'native', cwd:'C:/Antigua', projectId:'other'},
    ],
  };
  const index = prepareProjectIndex(data, Buffer.alloc(32), {
    aliases:[{from:'C:/Antigua', to:'C:/Actual'}],
    groups:[{name:'SKILLS',root:'C:/SKILLS'}],
  });
  assert.equal(sessionProject(index, 'moved').projectReference, index.projects.get('tools').reference);
  assert.equal(sessionProject(index, 'moved').projectSource, 'folder-alias');
  assert.equal(sessionProject(index, 'legacy').projectReference, index.projectList.find(item => item.local).reference);
  assert.equal(sessionProject(index, 'legacy').projectSource, 'local-folder');
  assert.equal(sessionProject(index, 'native').projectReference, index.projects.get('other').reference);
});

test('recupera una lectura anterior de la misma cuenta aunque se reinicie el monitor', async () => {
  const folder = await mkdtemp(join(tmpdir(), 'quotalab-recording-test-'));
  const file = join(folder, 'codex-0123.jsonl');
  try {
    const scope = await recordingScope(folder, 'account-a');
    const other = await recordingScope(folder, 'account-b');
    assert.equal(await recordingScope(folder, 'account-a'), scope);
    assert.notEqual(scope, other);
    const window = row(22, at(600));
    const capture = (observedAt, accountScope) => ({
      type:'sample', accountScope, quota:{source:'codex-app-server', observedAt, windows:[window], plan:'plus'},
    });
    await writeFile(file, [capture(at(8), scope), capture(at(9), other), '{'].map(item =>
      typeof item === 'string' ? item : JSON.stringify(item)).join('\n'));
    const loaded = await readQuotaRecordings(folder);
    const points = recordedQuotaPoints(loaded, scope, {snapshots:[]});
    assert.equal(points.length, 1);
    assert.equal(points[0].time, Date.parse(at(8)));
    assert.equal(points[0].recorded, true);
    const [result] = impactFixture({ live:points, snapshots:add => [add(21, 25)] });
    assert.equal(result.status, 'observed');
    assert.equal(result.deltaPp, 3);
    assert.equal(result.before.recorded, true);
  } finally {
    await rm(file, { force:true });
    await rm(join(folder, 'quota-scope.key'), { force:true });
    await rmdir(folder);
  }
});

test('una grabación anterior sin identificador solo se reutiliza si coincide en ambas ventanas verificadas', () => {
  const reset = at(600);
  const recordedTime = Date.parse(at(9));
  const observed = [300, 10080].map(minutes => ({
    ...row(20, reset), minutes, time:Date.parse(at(5)), scope:'same',
  }));
  const legacy = {
    time:recordedTime, accountComparable:true,
    quota:{windows:observed.map(row => ({...row,usedPercent:21}))},
    reconciliation:observed.map(row => ({
      pool:row.pool, minutes:row.minutes,
      historical:{source:'codex-rollout', observedAt:at(5), resetsAt:reset, usedPercent:row.usedPercent},
    })),
  };
  assert.equal(recordedQuotaPoints([legacy], 'account-scope', {snapshots:observed}).length, 2);
  assert.equal(recordedQuotaPoints([legacy], 'account-scope', {snapshots:observed.slice(0,1)}).length, 0);
  assert.equal(recordedQuotaPoints([{...legacy,accountScope:'another-account'}], 'account-scope', {snapshots:observed}).length, 0);
});

test('un registro local que llega con retraso no invalida dos lecturas comparables del servidor', () => {
  const live = liveQuotaPoints([sample(8, row(10, at(600))), sample(22, row(12, at(600)))], 'test-account');
  const [impact] = impactFixture({ live, snapshots:add => [add(12, 9), add(19, 10)] });
  assert.equal(impact.status, 'observed');
  assert.equal(impact.deltaPp, 2);
});

test('detecta mensajes de usuario sin content_item_metadata, envíos en medio de un turno activo y plan semanal único', async () => {
  const line = (type, seconds, payload) => JSON.stringify({ type, timestamp: at(seconds), payload });
  const head = [line('session_meta', 0, { id: 'thread-steer', creator_account_id: 'account-a' })];
  const parsed = summarizeRollout(head, [
    line('event_msg', 10, { type: 'task_started', turn_id: 't1', root_turn_id: 't1', turn_attribution: { turn_trigger: 'composer' } }),
    line('response_item', 11, {
      type: 'message', role: 'user', id: 'm1',
      content: [{ type: 'input_text', text: 'Primer mensaje sin metadata' }],
      internal_chat_message_metadata_passthrough: { turn_id: 't1', content_item_kinds: ['user.text'] },
    }),
    line('token_usage_record', 12, { turn_id: 't1', response_id: 'r1', usage: { input_tokens: 50, output_tokens: 10 } }),
    line('event_msg', 14, { type: 'user_message', id: 'm2', message: 'Mensaje en medio del turno activo' }),
    line('token_usage_record', 16, { turn_id: 't1', response_id: 'r2', usage: { input_tokens: 80, output_tokens: 20 } }),
    line('event_msg', 18, { type: 'task_complete', turn_id: 't1' }),
  ], 'account-a', Buffer.alloc(32), true);
  const det = interactionSummary(parsed, Date.parse(at(0)), Date.parse(at(30)), [], false);
  assert.equal(det.observedQuestions, 1);
  assert.equal(det.turns[0].promptPreview, 'Primer mensaje sin metadata');
  assert.equal(det.turns[0].messageCount, 2);
  assert.equal(det.turns[0].observedRequests, 2);

  // Weekly-only legacy recording should verify against the weekly window when 5h is absent
  const reset = at(600);
  const weekObs = [{ ...row(20, reset), minutes: 10080, time: Date.parse(at(5)), scope: 'same' }];
  const legacyWeeklyOnly = {
    time: Date.parse(at(9)), accountComparable: true,
    quota: { windows: [{ ...row(21, reset), minutes: 10080 }] },
    reconciliation: [{
      pool: 'codex', minutes: 10080,
      historical: { source: 'codex-rollout', observedAt: at(5), resetsAt: reset, usedPercent: 20 },
    }],
  };
  assert.equal(recordedQuotaPoints([legacyWeeklyOnly], 'account-scope', { snapshots: weekObs }).length, 1);

  // Incremental cache detects appended bytes even when mtime stays identical (Windows NTFS behavior)
  const home = await mkdtemp(join(tmpdir(), 'quotalab-mtime-test-'));
  try {
    const sessions = join(home, 'sessions');
    await mkdir(sessions);
    const file = join(sessions, 'rollout-live.jsonl');
    const stamp = new Date(Date.UTC(2026, 5, 1, 12, 0, 0));
    await writeFile(file, [
      head[0],
      line('event_msg', 10, { type: 'task_started', turn_id: 't1', turn_attribution: { turn_trigger: 'composer' } }),
      line('token_usage_record', 12, { turn_id: 't1', response_id: 'r1', usage: { input_tokens: 10 } }),
    ].join('\n') + '\n');
    await utimes(file, stamp, stamp);
    const ws = { selected: null, cache: new Map(), recentCache: new Map(), headerCache: new Map() };
    const h1 = await recentHistory(home, 'account-a', Buffer.alloc(32), true, ws);
    assert.equal(h1.requests.size, 1);

    await appendFile(file, [
      line('event_msg', 14, { type: 'user_message', id: 'm2', message: 'Aclaración en vivo' }),
      line('token_usage_record', 15, { turn_id: 't1', response_id: 'r2', usage: { input_tokens: 20 } }),
    ].join('\n') + '\n');
    await utimes(file, stamp, stamp); // Force identical mtime with larger size
    const h2 = await recentHistory(home, 'account-a', Buffer.alloc(32), true, ws);
    assert.equal(h2.requests.size, 2);
    const [turn] = [...h2.turns.values()];
    assert.equal(turn.messages.size, 1);
  } finally {
    await rm(home, { recursive: true, force: true });
  }
});

test('Codex revalida carpetas aun con el índice en caché y preserva chats y proyectos sin ruta local', async t => {
  const home = await mkdtemp(join(tmpdir(), 'codex-folders-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const folder = join(home, 'Proyecto');
  const missing = join(home, 'borrado');
  await mkdir(folder);
  await mkdir(join(home, 'sessions'));
  await writeFile(join(home, 'sessions', 'rollout-main.jsonl'), JSON.stringify({
    type: 'session_meta', timestamp: at(1), payload: { id: 'main', source: 'vscode', creator_account_id: 'account' },
  }) + '\n');
  const salt = Buffer.alloc(32);
  const project = (name, ...paths) => ({ id: name, name, roots: paths.map(path => ({ path })) });
  const projectIndex = prepareProjectIndex({
    projects: [project('App', folder), project('Vacío', home), project('Fantasma', missing),
      project('Remoto', missing, 'vscode-remote://host/work'), project('Virtual'), project('Red', '//host/share/path')],
    threads: [{ id: 'main', projectId: 'App' }],
  }, salt);
  const workspace = { cache: new Map(), recentCache: new Map(), headerCache: new Map(), projectIndex };
  const read = () => recentHistory(home, 'account', salt, false, workspace);
  const first = await read();
  assert.deepEqual(first.projects.map(p => p.name), ['App', 'Vacío', 'Remoto', 'Virtual', 'Red']);
  assert.equal(first.projects[0].folderMissing, undefined);
  await rmdir(folder);
  const dormant = interactionSummary(await read(), 0, Date.parse(at(10)), [], true);
  assert.equal(dormant.projects[0].folderMissing, true);
  assert.equal(dormant.sessions[0].projectReference, first.projects[0].reference);
  assert.doesNotMatch(JSON.stringify(dormant), /codex-folders-/);
  await mkdir(folder);
  assert.deepEqual((await read()).projects, first.projects);
});

test('oculta subagentes guardian de Codex del catálogo, recupera chats legacy verificados por thread/list y filtra bloques ambientales', async () => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-codex-subagent-test-'));
  try {
    const sessions = join(home, 'sessions');
    await mkdir(sessions);
    const line = (type, seconds, payload) => JSON.stringify({ type, timestamp: at(seconds), payload });

    // 1. Legacy parent chat WITHOUT creator_account_id (verified via projectIndex.threads)
    await writeFile(join(sessions, 'rollout-parent.jsonl'), [
      line('session_meta', 0, { id: 'thread-parent', source: 'vscode' }),
      line('event_msg', 10, { type: 'task_started', turn_id: 't1', root_turn_id: 't1', turn_attribution: { turn_trigger: 'composer' } }),
      line('response_item', 11, {
        type: 'message', role: 'user', id: 'm-amb',
        content: [{ type: 'input_text', text: '<in-app-browser-context source="ambient-ui-state">This block is automatically supplied</in-app-browser-context>' }],
        internal_chat_message_metadata_passthrough: { turn_id: 't1', content_item_kinds: ['user.text'] },
      }),
      line('response_item', 12, {
        type: 'message', role: 'user', id: 'm-real',
        content: [{ type: 'input_text', text: 'Explicar sistemas distribuidos' }],
        internal_chat_message_metadata_passthrough: { turn_id: 't1', content_item_kinds: ['user.text'] },
      }),
      line('token_usage_record', 13, { turn_id: 't1', root_turn_id: 't1', response_id: 'r-parent', usage: { input_tokens: 100, output_tokens: 20 } }),
      line('event_msg', 18, { type: 'task_complete', turn_id: 't1' }),
    ].join('\n') + '\n');

    // 2. Guardian subagent rollout with creator_account_id & parent_thread_id
    await writeFile(join(sessions, 'rollout-guardian.jsonl'), [
      line('session_meta', 14, {
        id: 'thread-guardian', parent_thread_id: 'thread-parent',
        creator_account_id: 'account-a', source: { subagent: { other: 'guardian' } },
      }),
      line('token_usage_record', 15, { turn_id: 't-sub', root_turn_id: 't1', response_id: 'r-sub', usage: { input_tokens: 40, output_tokens: 10 } }),
      line('event_msg', 16, { type: 'task_complete', turn_id: 't-sub' }),
    ].join('\n') + '\n');

    // 3. Foreign account rollout must still be excluded even if listed
    await writeFile(join(sessions, 'rollout-foreign.jsonl'), [
      line('session_meta', 20, { id: 'thread-foreign', creator_account_id: 'other-account', source: 'vscode' }),
      line('token_usage_record', 21, { turn_id: 'tf', response_id: 'rf', usage: { input_tokens: 50 } }),
    ].join('\n') + '\n');

    const salt = Buffer.alloc(32);
    const projectIndex = prepareProjectIndex({
      projects: [],
      threads: [
        { id: 'thread-parent', name: 'Chat real', updatedAt: Date.parse(at(25)) / 1000 },
        { id: 'thread-foreign', name: 'Otro usuario', updatedAt: Date.parse(at(26)) / 1000 },
      ],
    }, salt);
    const ws = { selected: null, cache: new Map(), recentCache: new Map(), headerCache: new Map(), projectIndex };
    const hist = await recentHistory(home, 'account-a', salt, true, ws);

    // Only the 1 real parent chat should appear in sessionCatalog (no guardian subagent, no foreign account)
    assert.equal(hist.sessionCatalog.length, 1);
    assert.equal(hist.sessionCatalog[0].nativeTitle, 'Chat real');

    const det = interactionSummary(hist, Date.parse(at(0)), Date.parse(at(30)), [], true);
    assert.equal(det.observedQuestions, 1);
    assert.equal(det.turns[0].promptPreview, 'Explicar sistemas distribuidos');
    assert.equal(det.turns[0].messageCount, 1);
    assert.equal(det.turns[0].observedRequests, 2);
    assert.equal(det.turns[0].childRequests, 1);
  } finally {
    await rm(home, { recursive: true, force: true });
  }
});

test('quotaRankings incluye session y project en chats y prompts para drill-down directo y paginación real', () => {
  const base = Date.parse('2026-06-15T12:00:00.000Z');
  const iso = sec => new Date(base + sec * 1000).toISOString();
  const ts = sec => base + sec * 1000;
  const reset = iso(18000);
  const requests = new Map();
  const turns = new Map();
  const sessionCatalog = [];
  const snapshots = [{ ...row(0, reset), source: 'app-server', scope: 'same', time: ts(0) }];

  for (let i = 1; i <= 15; i++) {
    const t0 = ts(i * 60);
    const ref = `turn-${i}`;
    const sess = `sess-${i}`;
    const projRef = i <= 8 ? 'proj-a' : 'proj-b';
    sessionCatalog.push({ reference: sess, title: `Chat #${i}`, projectReference: projRef });
    turns.set(ref, {
      key: ref, session: sess, scope: 'same', composer: true,
      started: t0, first: t0 + 2_000, last: t0 + 8_000, ended: t0 + 10_000,
      models: ['gpt-6.2-sol'], efforts: ['medium'],
      messages: new Map([[1, { time: t0, preview: `Prompt de prueba ${i}` }]]),
    });
    requests.set(`req-${i}`, {
      turn: ref, model: 'gpt-6.2-sol', time: t0 + 5_000,
      scope: 'same', usage: { input_tokens: 1000, output_tokens: 200 },
    });
    snapshots.push(
      { ...row((i - 1) * 2, reset), source: 'app-server', scope: 'same', time: t0 - 1_000 },
      { ...row(i * 2, reset), source: 'app-server', scope: 'same', time: t0 + 11_000 },
    );
  }
  const history = {
    projects: [
      { reference: 'proj-a', name: 'Proyecto Alpha' },
      { reference: 'proj-b', name: 'Proyecto Beta' },
    ],
    sessionCatalog,
    turns,
    requests,
    snapshots,
  };
  const summary = analyticsSummary(history, ts(1200));
  const rank5h = summary.periods['30d'].quotaRankings.find(r => r.minutes === 300);
  assert.ok(rank5h, 'must include 5h rankings');
  assert.equal(rank5h.chats.length, 15, 'must not artificially truncate at 10 chats');
  assert.equal(rank5h.prompts.length, 15, 'must not artificially truncate at 10 prompts');
  assert.ok(rank5h.chats.every(c => c.session && c.project), 'every chat ranking row must include session and project');
  assert.ok(rank5h.prompts.every(p => p.session && p.project), 'every prompt ranking row must include session and project');
  assert.equal(rank5h.chats.filter(c => c.project === 'Proyecto Alpha').length, 8);
  assert.equal(rank5h.chats.filter(c => c.project === 'Proyecto Beta').length, 7);
});

test('primer prompt tras reinicio (0 % ocioso con reset deslizante) mide la baja completa', () => {
  const [impact] = impactFixture({
    until: Date.parse(at(200)),
    turn: { startedAt: at(100), endedAt: at(120), firstRequest: Date.parse(at(102)), lastRequest: Date.parse(at(118)) },
    snapshots: add => [
      add(95, 0, { resetsAt: at(18095), source: 'agy-cli' }),
      add(125, 3.45, { resetsAt: at(18102), source: 'agy-cli' }),
    ],
  });
  assert.equal(impact.status, 'observed');
  assert.equal(impact.deltaPp, 3.45);
  assert.equal(impact.activatedFromIdle, true);
  assert.equal(impact.resetsAt, at(18102));
});

test('turno que cruza un reinicio programado suma tramo previo y posterior si hay muestreo cercano, y rechaza brecha ciega', () => {
  // Tight pre-reset sampling: reset at 18000, last pre-reset reading at 17970 (30s gap <= 95s)
  const [tight] = impactFixture({
    until: Date.parse(at(18200)),
    turn: { startedAt: at(17900), endedAt: at(18050), firstRequest: Date.parse(at(17905)), lastRequest: Date.parse(at(18045)) },
    snapshots: add => [
      add(17890, 80, { resetsAt: at(18000) }),
      add(17970, 83, { resetsAt: at(18000) }),
      add(18020, 2, { resetsAt: at(36000) }),
      add(18060, 4, { resetsAt: at(36000) }),
    ],
  });
  assert.equal(tight.status, 'observed');
  assert.equal(tight.crossedReset, true);
  assert.equal(tight.deltaPp, 7);

  // Blind gap > 120s before reset: must reject as discontinuity instead of undercounting
  const [blind] = impactFixture({
    until: Date.parse(at(18200)),
    turn: { startedAt: at(17800), endedAt: at(18050), firstRequest: Date.parse(at(17805)), lastRequest: Date.parse(at(18045)) },
    snapshots: add => [
      add(17790, 80, { resetsAt: at(18000) }),
      add(18060, 4, { resetsAt: at(36000) }),
    ],
  });
  assert.equal(blind.status, 'discontinuity');
  assert.equal(blind.deltaPp, null);
});

test('cambio de cuenta (salto prematuro de reset) separa regímenes y no ensucia turnos que lo cruzan', () => {
  const time = seconds => Date.parse(at(seconds));
  const turn = (key, s, e) => ({
    key, session: 'chat-a', composer: true, scope: 'same',
    started: time(s), ended: time(e), first: time(s + 1), last: time(e - 1),
  });
  const turns = [
    turn('acct-a-1', 100, 120),
    turn('switch-straddle', 200, 260),
    turn('acct-b-1', 320, 340),
    turn('acct-a-return', 500, 520),
  ];
  const resetA = at(500000); // ~5.8 days ahead (within 7d window)
  const resetB = at(580000); // Different account's weekly reset (~6.7 days ahead, within 7d window)
  const snapshots = [
    [95, 40, resetA], [125, 42, resetA],
    [195, 42, resetA], [265, 25, resetB], // Account switch A -> B mid-turn!
    [315, 25, resetB], [345, 27, resetB],
    [495, 42, resetA], [525, 45, resetA], // Switched back B -> A
  ].map(([t, used, r]) => ({
    pool: 'gemini', minutes: 10080, usedPercent: used, resetsAt: r,
    time: time(t), scope: 'same', source: 'agy-cli', plan: 'Antigravity',
  }));
  const history = {
    selectedSession: 'chat-a', sessionCatalog: [{ reference: 'chat-a' }],
    snapshots,
    turns: new Map(turns.map(t => [t.key, t])),
    requests: new Map(turns.map(t => [t.key, { turn: t.key, time: t.last, scope: 'same', model: 'gemini-4', usage: { input_tokens: 1 } }])),
  };
  const buckets = [{ pool: 'gemini', minutes: 10080 }];
  const res = interactionSummary(history, 0, time(600), [], true, { buckets });
  const byRef = new Map(res.turns.map(t => [t.reference, t.quota[0]]));
  assert.equal(byRef.get('acct-a-1').deltaPp, 2);
  assert.equal(byRef.get('switch-straddle').status, 'discontinuity');
  assert.equal(byRef.get('switch-straddle').deltaPp, null);
  assert.equal(byRef.get('acct-b-1').deltaPp, 2);
  assert.equal(byRef.get('acct-a-return').deltaPp, 3);
  // A -> B -> A must produce 3 separate chronological weekly episodes (never merging A before and after B)
  assert.equal(res.sessionQuotaHistory.weeks.length, 3);
});

test('jitter de réplicas en Antigravity (<= 1 pp) no produce discontinuidad falsa pero caídas reales sí', () => {
  const agy = { source: 'agy-cli' };
  const [jitterSmall] = impactFixture({ snapshots: add => [
    add(8, 36.079, agy), add(21, 35.8665, agy),
  ] });
  assert.equal(jitterSmall.status, 'observed');
  assert.equal(jitterSmall.deltaPp, 0);
  assert.equal(jitterSmall.fluctuated, true);

  // Real observed Antigravity replica desync reaches ~0.92 pp between Replica A & Replica B on same resetsAt
  const [jitterReplica] = impactFixture({ snapshots: add => [
    add(8, 45.2976, agy), add(21, 44.7004, agy),
  ] });
  assert.equal(jitterReplica.status, 'observed');
  assert.equal(jitterReplica.deltaPp, 0);
  assert.equal(jitterReplica.fluctuated, true);

  const [realDrop] = impactFixture({ snapshots: add => [
    add(8, 36.0, agy), add(21, 30.0, agy),
  ] });
  assert.equal(realDrop.status, 'discontinuity');
});

test('empiricalWeeklyCalibration calibra con precisión tick-a-tick en Codex y rechaza muestras chicas', async () => {
  const { empiricalWeeklyCalibration } = await import('./analytics/interaction-quota.mjs');
  const base = Date.parse('2026-12-06T20:00:00Z');
  const r5 = new Date(base + 300 * 60_000).toISOString();
  const rw = new Date(base + 10080 * 60_000).toISOString();
  const mk = (mins, pts) => pts.map(([sec, used]) => ({
    pool: 'codex', minutes: mins, plan: 'plus', time: base + sec * 1000,
    usedPercent: used, resetsAt: mins === 300 ? r5 : rw,
  }));

  // Small sample (< 5% weekly) must refuse to calibrate rather than fabricate a noisy ratio.
  const weakSeries = new Map([
    [300, mk(300, [[0, 6], [60, 18]])],
    [10080, mk(10080, [[0, 88], [60, 90]])],
  ]);
  assert.deepEqual(empiricalWeeklyCalibration(weakSeries), []);

  // Real Codex Plus tick sequence: wk 89->95 (+6%) over 5h 11->50 (+39%) => 1 wk% = 6.50 5h%.
  const strongSeries = new Map([
    [300, mk(300, [[0, 6], [10, 11], [20, 18], [30, 25], [40, 31], [50, 37], [60, 44], [70, 50], [80, 51]])],
    [10080, mk(10080, [[0, 88], [10, 89], [20, 90], [30, 91], [40, 92], [50, 93], [60, 94], [70, 95], [80, 95]])],
  ]);
  const [cal] = empiricalWeeklyCalibration(strongSeries);
  assert.ok(cal);
  assert.equal(cal.pool, 'codex');
  assert.equal(cal.plan, 'plus');
  assert.equal(cal.isIntegerMeter, true);
  assert.equal(cal.sum5h, 39);
  assert.equal(cal.sumWeek, 6);
  assert.equal(cal.ratio5hPer1PctWeek, 6.5);
  assert.ok(cal.maxRelativeErrorPct <= 20);
});

test('estimateBenchmarkValue incluye corridas observadas con 0 % semanal para evitar sesgo en medidores enteros', async () => {
  const { estimateBenchmarkValue } = await import('./analytics/benchmark-value.mjs');
  // 4 Codex runs at $0.50 each: drops [0, 1, 0, 1] -> total $2.00 / 2% = $1.00 per 1% ($100/week), NOT $0.50 per 1% ($50/week)
  const summary = estimateBenchmarkValue([
    { usd: { low: 0.5, high: 0.5 }, hours: { Status: 'observed', Drop: 4 }, week: { Status: 'observed', Drop: 0 }, durationMs: 300_000 },
    { usd: { low: 0.5, high: 0.5 }, hours: { Status: 'observed', Drop: 4 }, week: { Status: 'observed', Drop: 1 }, durationMs: 300_000 },
    { usd: { low: 0.5, high: 0.5 }, hours: { Status: 'observed', Drop: 4 }, week: { Status: 'observed', Drop: 0 }, durationMs: 300_000 },
    { usd: { low: 0.5, high: 0.5 }, hours: { Status: 'observed', Drop: 4 }, week: { Status: 'observed', Drop: 1 }, durationMs: 300_000 },
  ]);
  assert.equal(summary.week.samples, 4);
  assert.equal(summary.week.low, 100);
  assert.equal(summary.week.attempts, 200);
});

test('deriva de resetsAt y ecos viejos de rollout no fragmentan una semana de Codex en barras repetidas del mismo día', () => {
  const time = seconds => Date.parse(at(seconds));
  const turn = (key, s, e) => ({
    key, session: 'chat-wk', composer: true, scope: 'same',
    started: time(s), ended: time(e), first: time(s + 1), last: time(e - 1),
  });
  const turns = [
    turn('w-1', 100, 120),
    turn('w-2', 400, 420),
  ];
  const baseResetSec = 604800; // 7d ahead
  const stalePrevWeekSec = 300000; // Older open tab emitting stale previous-week resets_at
  const snapshots = [
    // Drift of +4s, +18s, +45s, +4 min at 99%->100% must stay ONE single weekly period
    [95, 99, baseResetSec, 'rollout'],
    [125, 100, baseResetSec + 4, 'rollout'],
    [200, 100, baseResetSec + 18, 'rollout'],
    // Interleaved stale rollout echo burst from an older open session within 15 min
    [240, 100, stalePrevWeekSec, 'rollout'],
    [250, 100, stalePrevWeekSec, 'rollout'],
    [260, 100, baseResetSec + 45, 'rollout'],
    [395, 100, baseResetSec + 240, 'rollout'],
    [425, 100, baseResetSec + 300, 'app-server'],
  ].map(([t, used, resetSec, source]) => ({
    pool: 'codex', minutes: 10080, usedPercent: used, resetsAt: at(resetSec),
    time: time(t), scope: 'same', source, plan: 'plus',
  }));
  const history = {
    selectedSession: 'chat-wk', sessionCatalog: [{ reference: 'chat-wk' }],
    snapshots,
    turns: new Map(turns.map(t => [t.key, t])),
    requests: new Map(turns.map(t => [t.key, { turn: t.key, time: t.last, scope: 'same', model: 'gpt-6.2-sol', usage: { input_tokens: 1 } }])),
  };
  const res = interactionSummary(history, 0, time(500), [], true, { buckets: [{ pool: 'codex', minutes: 10080 }] });
  assert.equal(res.sessionQuotaHistory.weeks.length, 1);
  assert.equal(res.sessionQuotaHistory.weeks[0].usedPct, 100);
});

test('parseRateLimitMeta y parseAccountUsage extraen créditos de reset, estado del cupo y tokens diarios oficiales', () => {
  const meta = parseRateLimitMeta({
    accountId: 'acc-123',
    ordinaryUsageAllowed: false,
    rateLimits: { planType: 'prolite', rateLimitReachedType: 'rate_limit_reached' },
    rateLimitResetCredits: {
      availableCount: 2,
      credits: [
        { id: 'c1', title: 'Reset mensual', status: 'available', grantedAt: 1796000000, expiresAt: 1798000000 },
      ],
    },
  });
  assert.equal(meta.accountId, 'acc-123');
  assert.equal(meta.ordinaryUsageAllowed, false);
  assert.equal(meta.rateLimitReachedType, 'rate_limit_reached');
  assert.equal(meta.resetCredits.availableCount, 2);
  assert.equal(meta.resetCredits.credits.length, 1);
  assert.equal(meta.resetCredits.credits[0].title, 'Reset mensual');
  assert.ok(meta.resetCredits.credits[0].expiresAt.startsWith('2026-'));

  const usage = parseAccountUsage({
    summary: { lifetimeTokens: 6000000000, peakDailyTokens: 370000000, currentStreakDays: 20, longestStreakDays: 29, longestRunningTurnSec: 5600 },
    dailyUsageBuckets: [
      { startDate: '2026-12-08', tokens: 250000000 },
      { startDate: '2026-12-07', tokens: 100000000 },
      { startDate: 'bad-date', tokens: 10 },
    ],
  });
  assert.equal(usage.summary.currentStreakDays, 20);
  assert.deepEqual(usage.dailyUsageBuckets.map(b => b.startDate), ['2026-12-07', '2026-12-08']);
  assert.equal(parseAccountUsage({}), null);

  const until = Date.parse('2026-12-09T12:00:00Z');
  const history = {
    requests: new Map([
      ['r1', { scope: 'same', time: Date.parse('2026-12-07T15:00:00Z'), usage: { input_tokens: 40000000, output_tokens: 10000000 } }],
      ['r2', { scope: 'same', time: Date.parse('2026-12-08T15:00:00Z'), usage: { input_tokens: 200000000, output_tokens: 50000000 } }],
      ['r-other', { scope: 'other', time: Date.parse('2026-12-07T16:00:00Z'), usage: { input_tokens: 99999999 } }],
    ]),
  };
  const compared = summarizeAccountUsage(usage, history, until, 'codex');
  assert.equal(compared.last7d.serverTokens, 350000000);
  assert.equal(compared.last7d.localTokens, 300000000);
  assert.equal(compared.last7d.remoteTokens, 50000000);
  assert.equal(compared.last7d.remoteSharePct, 14.3);
});

function concurrentUsage(training = 0) {
  const time = s => Date.parse(at(s));
  const turns = new Map(), requests = new Map(), snapshots = [];
  const sessionCatalog = ['a', 'b'].map(reference => ({ reference, projectReference: reference }));
  const history = { turns, requests, snapshots, sessionCatalog, selectedSession: 'a' };
  function reading(s, used) {
    snapshots.push({ ...row(used, at(18000)), time: time(s), source: 'app-server', plan: 'plus', scope: 'same' });
  }
  function turn(key, session, s, output) {
    turns.set(key, { key, session, scope: 'same', composer: true, started: time(s), ended: time(s + 10),
      first: time(s + 4), last: time(s + 4) });
    requests.set(key, { turn: key, time: time(s + 4), scope: 'same', model: 'gpt-6.2-sol',
      effort: session === 'a' ? 'low' : 'high', usage: { input_tokens: 0, output_tokens: output } });
  }
  let used = 0;
  for (let i = 0; i < training; i++) {
    for (const id of ['a', 'b']) {
      const start = 10 + 100 * i + (id === 'a' ? 0 : 45);
      reading(start - 2, used);
      turn(id + i, id, start, 100);
      used += id === 'a' ? 1 : 2;
      reading(start + 12, used);
    }
  }
  const s = 100 * training + 30;
  reading(s - 2, used);
  turn('a', 'a', s, 100);
  turn('b', 'b', s + 1, 300);
  reading(s + 15, used + 7);
  return { history, until: time(s + 30) };
}

test('reparto estimado conserva el saldo entre chats y excluye las estimaciones de las mediciones', () => {
  const { history, until } = concurrentUsage();
  const prepared = prepareQuotaReport(history, until, 'codex', []);
  const details = interactionSummary(history, 0, until, [], true, undefined, prepared);
  const view = details.sessionQuotaHistory.blocks[0].short;
  assert.equal(view.questions.estimatedPp, 1.75);
  assert.equal(view.turns[0].estimate.pp, 1.75);
  assert.equal(view.questions.measured, 0);
  assert.equal(view.questions.deltaPp, null);
  const report = analyticsSummary(history, until, 'codex', [], undefined, prepared);
  const block = report.periods['24h'].quotaHierarchy[0].blocks5h[0];
  assert.equal(block.estimatedPp, 7);
  assert.equal(block.usedPct, 7);
  assert.equal(block.unassignedPp, 7);
  assert.equal(block.projects.reduce((s, p) => s + p.estimated5hPp, 0), 7);
  assert.deepEqual(block.projects.flatMap(p => p.chats.map(c => c.estimated5hPp)).sort(), [1.75, 5.25]);
  assert.equal(report.modelHistory30d.account.find(m => m.effort === 'low').fiveHours.estimatedPp, 1.75);
  assert.equal(prepared.impacts.get('a')[0].estimate.method, 'api');
  history.requests.get('b').model = 'unknown-model';
  assert.equal(prepareQuotaReport(history, until, 'codex', []).impacts.get('a')[0].estimate, undefined);
});

test('reparto estimado calibra por esfuerzo y valida con lecturas posteriores sin mezclar ventanas', () => {
  const { history, until } = concurrentUsage(10);
  history.snapshots.push(...history.snapshots.slice(-2).map(p => ({ ...p, minutes: 10080, resetsAt: at(604800) })));
  const prepared = prepareQuotaReport(history, until, 'codex', []);
  const { impacts } = prepared;
  const [short, week] = impacts.get('a');
  assert.equal(short.estimate.method, 'calibrated');
  assert.equal(short.estimate.pp, 1);
  assert.equal(impacts.get('b')[0].estimate.pp, 6);
  assert.ok(short.estimate.validation >= 3 && short.estimate.validation < 10);
  assert.equal(short.estimate.maePp, 0);
  assert.equal(week.estimate.method, 'api');
  assert.equal(week.estimate.pp, 1.75);
  assert.equal(week.estimate.validation, 0);
  assert.equal(impacts.get('a0')[0].estimate, undefined);
  const lean = analyticsSummary(history, until, 'codex', [], undefined, prepared, { desktopLean: true });
  const period = lean.periods['30d'].quotaHierarchy.find(w => w.hasOfficialWeek);
  const item = projects => projects.flatMap(p => p.chats.flatMap(c => c.items)).find(i => i.reference === 'a');
  for (const prompt of [item(period.weeklyProjects), item(period.blocks5h.flatMap(b => b.projects))]) {
    assert.deepEqual(prompt.estimate5h, short.estimate);
    assert.deepEqual(prompt.estimateWeek, week.estimate);
    assert.equal(prompt.estimated5hPp, 1);
    assert.equal(prompt.estimatedWeekPp, 1.75);
    assert.ok(prompt.apiCost?.breakdown?.outputUsd > 0);
    assert.equal(prompt.apiCost.breakdown.inputUsd, 0);
  }
  assert.equal(period.through, new Date(until).toISOString());
});

test('reparto estimado no reutiliza la caída de una lectura para tres turnos con solapamientos distintos', () => {
  const { history } = concurrentUsage();
  const time = s => Date.parse(at(s));
  history.turns.get('b').ended = time(80);
  history.turns.get('b').last = time(75);
  history.turns.set('c', { ...history.turns.get('a'), key: 'c', started: time(60), ended: time(82), first: time(65), last: time(65) });
  history.requests.set('b2', { ...history.requests.get('b'), time: time(75) });
  history.requests.set('c', { ...history.requests.get('a'), turn: 'c', time: time(65) });
  history.snapshots.push({ ...history.snapshots[1], time: time(85), usedPercent: 11 });
  const { windows } = prepareQuotaReport(history, time(100), 'codex', []);
  const shares = Object.fromEntries(windows[0].records.map(r => [r.reference, r.estimate?.pp]));
  assert.deepEqual(shares, { a: 1.75, b: 8.25, c: 1 });
  history.coverage = { quotaGapUnknown: true };
  assert.ok(prepareQuotaReport(history, time(100), 'codex', []).windows[0].records.every(row => !row.estimate));
});

test('reparto estimado deja fuera la cobertura incierta y el error histórico impide usar una calibración mala', () => {
  const { history, until } = concurrentUsage(10);
  history.requests.get('a9').usage.output_tokens = 100000;
  const estimate = prepareQuotaReport(history, until, 'codex', []).impacts.get('a')[0].estimate;
  assert.equal(estimate.method, 'api');
  assert.ok(estimate.maePp > 1);
  assert.equal(estimate.pp, 1.75);
  history.snapshots.at(-1).plan = 'other';
  assert.equal(prepareQuotaReport(history, until, 'codex', []).impacts.get('a')[0].estimate, undefined);
});

test('reparto estimado preserva exactamente el presupuesto al redondear tres partes iguales', () => {
  const { history, until } = concurrentUsage();
  history.requests.get('b').usage.output_tokens = 100;
  history.turns.set('c', { ...history.turns.get('b'), key: 'c' });
  history.requests.set('c', { ...history.requests.get('b'), turn: 'c' });
  history.snapshots[1].usedPercent = 2;
  const { windows } = prepareQuotaReport(history, until, 'codex', []);
  const shares = windows[0].records.map(row => row.estimate.pp);
  assert.equal(shares.reduce((s, v) => s + Math.round(v * 1e6), 0), 2e6);
});

test('reparto estimado requiere cobertura del tramo y de los turnos simultáneos', () => {
  for (const missing of ['files', 'turn']) {
    const { history, until } = concurrentUsage();
    if (missing === 'files') history.coverage = { discoveredFiles: 3, scannedFiles: 2 };
    else history.turns.set('c', { ...history.turns.get('b'), key: 'c', composer: false });
    const { windows } = prepareQuotaReport(history, until, 'codex', []);
    assert.ok(windows[0].records.every(row => !row.estimate), missing);
  }
});

test('reparto estimado distingue caché de entrada y evita duplicar el razonamiento', () => {
  const { history, until } = concurrentUsage();
  history.requests.get('a').usage = { input_tokens: 2000, cached_input_tokens: 2000, output_tokens: 100, reasoning_output_tokens: 80 };
  history.requests.get('b').usage = { input_tokens: 2000, cached_input_tokens: 0, output_tokens: 100 };
  const share = () => prepareQuotaReport(history, until, 'codex', []).impacts.get('a')[0].estimate.pp;
  assert.ok(share() > 0 && share() < 3.5);
  history.requests.get('b').usage.cached_input_tokens = 2000;
  assert.equal(share(), 3.5);
});
