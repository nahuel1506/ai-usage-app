import assert from 'node:assert/strict';
import { mkdir, mkdtemp, rm, truncate, utimes, writeFile } from 'node:fs/promises';
import { zstdCompressSync } from 'node:zlib';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { analyticsSummary, interactionSummary, prepareQuotaReport } from './analytics/report.mjs';
import { recentHistory } from './providers/codex/rollouts.mjs';
import { quotaBuckets } from './shared/quota-pool.mjs';
import { readQuotaRecordings, recordedQuotaPoints } from './shared/quota-recordings.mjs';

const time = seconds => Date.UTC(2026, 11, 28) + seconds * 1000;
const at = seconds => new Date(time(seconds)).toISOString();
const reading = (s, usedPercent, source = 'rollout', reset = 600000) => ({
  time: time(s), usedPercent, scope: 'same', plan: 'prolite', source,
  pool: 'codex', minutes: 10080, resetsAt: at(reset),
});

function activity(snapshots, turns) {
  const history = { snapshots, turns: new Map(), requests: new Map(),
    selectedSession: 'a', sessionCatalog: [{ reference: 'a' }] };
  for (const [key, start, end, call, output = 100] of turns) {
    history.turns.set(key, { key, session: key, scope: 'same', composer: true,
      started: time(start), ended: time(end), first: time(start), last: time(end) });
    history.requests.set(key, { turn: key, scope: 'same', time: time(call),
      model: 'gpt-6.2-sol', usage: { input_tokens: 0, output_tokens: output } });
  }
  return history;
}

test('dos lecturas estables entre ráfagas de llamadas acotan el reparto paralelo en cada proveedor', () => {
  for (const [provider, pool, source, model] of [
    ['codex', 'codex', 'app-server', 'gpt-6.2-sol'],
    ['antigravity', 'gemini', 'agy-cli', 'gemini-2.5-pro'],
    ['claude', 'claude', 'claude-statusline', 'claude-opus-4-6'],
  ]) {
    const snapshots = [[1, 20], [30, 28], [60, 28], [125, 30]].map(([s, pp]) => ({
      ...reading(s, pp, source), pool,
    }));
    const h = activity(snapshots, [['a', 5, 120, 15], ['b', 6, 121, 90]]);
    for (const req of h.requests.values()) req.model = model;
    const options = provider === 'codex' ? undefined : quotaBuckets(provider, [pool]);
    const amounts = () => prepareQuotaReport(h, time(150), provider, [], options).windows[0].records
      .map(row => row.estimate?.pp);
    assert.deepEqual(amounts(), [8, 2], provider);
    snapshots[2].time = snapshots[1].time;
    assert.deepEqual(amounts(), [5, 5], 'una lectura repetida no alcanza');
    snapshots[2].time = time(60);
    h.requests.get('b').time = time(45);
    assert.deepEqual(amounts(), [5, 5], 'no hay una pausa verificable entre las dos lecturas');
  }
});

test('Claude Code no confunde su propio modelo con la cuota Claude/GPT de Antigravity', () => {
  const samples = [0, 20, 40, 60].map((s, i) => ({ ...reading(s, 10 + i * 2, 'claude-statusline'), pool: 'claude' }));
  const h = activity(samples, [['a', 5, 35, 12], ['b', 25, 55, 49]]);
  for (const req of h.requests.values()) req.model = 'claude-opus-4-6';
  const { windows } = prepareQuotaReport(h, time(80), 'claude', [], quotaBuckets('claude'));
  assert.ok(windows[0].records.every(row => row.simultaneous && row.impact.otherTurns === 1 && row.deltaPp === null));
  assert.deepEqual(windows[0].records.map(row => row.estimate?.pp), [2, 2]);
});

test('las consultas de Claude cada cinco minutos permiten estimar entre dos informes, sin inventar una medición directa', () => {
  const snapshots = [0, 320].map((s, i) => ({ ...reading(s, 10 + 4 * i, 'claude-usage'), pool: 'claude' }));
  const h = activity(snapshots, [['a', 20, 65, 35], ['b', 210, 280, 265, 300]]);
  for (const req of h.requests.values()) req.model = 'claude-opus-4-6';
  const report = () => prepareQuotaReport(h, time(800), 'claude', [], quotaBuckets('claude'));
  const { windows, impacts } = report();
  assert.deepEqual(windows[0].records.map(r => r.estimate?.pp), [1, 3]);
  assert.ok(windows[0].records.every(r => r.deltaPp === null));
  assert.equal(impacts.get('b').find(x => x.minutes === 10080).estimate.pp, 3);
  h.coverage = { quotaGapUnknown: true };
  assert.ok(report().windows[0].records.every(r => !r.estimate));
  delete h.coverage;
  snapshots[1].time = time(670);
  assert.ok(report().windows[0].records.every(r => !r.estimate));
  snapshots[1].time = time(320);
  snapshots[1].plan = 'otro';
  assert.ok(report().windows.every(w => w.records.every(r => !r.estimate)));
});

test('un eco local de Codex no borra la baja de un turno largo confirmada por la cuenta', () => {
  const history = activity([
    reading(9, 7), reading(30, 11), reading(44, 10), reading(58, 11, 'app-server'),
    reading(77, 11), reading(6520, 43), reading(6605, 43, 'app-server'),
  ], [['a', 10, 6600, 500]]);
  const until = time(6700);
  const report = prepareQuotaReport(history, until, 'codex', []);
  const { questions } = interactionSummary(history, 0, until, [], true, undefined, report).sessionQuotaHistory.weeks[0];
  assert.equal(questions.deltaPp, 36);
  assert.equal(questions.partial, 1);
  assert.equal(questions.estimatedPp, undefined);
  const week = analyticsSummary(history, until, 'codex', [], undefined, report).periods['30d'].quotaHierarchy[0];
  assert.equal(week.weeklyProjects[0].dropWeek, 36);
  assert.equal(week.usedPct, 43);
  assert.equal(week.unassignedPp, 7);
  // An actual regression in the account meter must still break the observation.
  history.snapshots.push(reading(80, 10, 'app-server'));
  assert.equal(prepareQuotaReport(history, until, 'codex', []).windows[0].records[0].deltaPp, null);
});

test('Codex recupera un tramo con una lectura local aislada solo si el servidor lo respalda', () => {
  const samples = [reading(0, 20, 'app-server'), reading(12, 22, 'app-server'), reading(17, 22),
    reading(18, 19), reading(25, 22), reading(44, 23, 'app-server'), reading(70, 24, 'app-server')];
  const measure = (rows, turns = [['a', 5, 60, 40]]) =>
    prepareQuotaReport(activity(rows, turns), time(90), 'codex', []).windows[0].records;
  const [one] = measure(samples);
  assert.equal(one.deltaPp, 4);
  assert.equal(one.status, 'partial');
  const pair = measure(samples, [['a', 5, 60, 30], ['b', 6, 61, 45, 300]]);
  assert.deepEqual(pair.map(row => row.estimate?.pp), [1, 3]);
  assert.ok(pair.every(row => row.deltaPp === null));

  const replace = (i, sample) => samples.with(i, sample);
  for (const altered of [
    replace(3, reading(18, 19, 'app-server')), replace(3, reading(18, 0)),
    replace(3, { ...reading(18, 19), accountComparable: false }),
    replace(3, reading(18, 19, 'rollout', 600900)), replace(4, reading(25, 19)),
    samples.filter(s => s.source === 'rollout'), replace(5, reading(44, 19, 'app-server')),
  ]) assert.ok(measure(altered).every(r => r.deltaPp == null && !r.estimate));
  // A plan switch splits the calendar. A partial reading within one window
  // remains valid, but the complete turn must never span both plans.
  const switched = activity(replace(3, { ...reading(18, 19), plan: 'otro' }), [['a', 5, 60, 40]]);
  const report = prepareQuotaReport(switched, time(90), 'codex', []);
  const week = report.impacts.get('a').find(i => i.minutes === 10080);
  assert.equal(week.status, 'discontinuity');
  assert.equal(week.deltaPp, null);
  assert.ok(report.windows.every(w => w.records.every(r => !r.estimate)));
});

test('una fecha de reinicio local desfasada unos segundos requiere saldo estable y dos lecturas de cuenta', () => {
  const sample = [reading(0, 10, 'app-server'), reading(18, 12, 'app-server'), reading(23, 12),
    reading(32, 12, 'rollout', 600005), reading(42, 12), reading(50, 12, 'app-server'), reading(70, 13)];
  const measure = rows => prepareQuotaReport(activity(rows, [['a', 5, 60, 15]]), time(90), 'codex', []).windows[0].records[0];
  assert.equal(measure(sample).deltaPp, 3);
  assert.equal(measure(sample).status, 'partial');
  for (const altered of [sample.with(3, reading(32, 12, 'rollout', 600030)),
    sample.with(5, reading(50, 13, 'app-server')), sample.filter(s => s.time !== time(50))])
    assert.equal(measure(altered).deltaPp, null);
});

test('un eco local justo al cerrar un turno paralelo no pierde el tramo compartido ni suma actividad posterior', () => {
  const samples = [reading(1, 16), reading(32, 20), reading(39.9, 19), reading(40.25, 20),
    reading(49, 22), reading(70, 22)];
  const h = activity(samples, [['a', 5, 40, 18], ['b', 7, 65, 21]]);
  const records = () => prepareQuotaReport(h, time(90), 'codex', []).windows[0].records;
  assert.deepEqual(records().map(r => r.estimate?.pp), [2, 2]);
  samples[3].resetsAt = at(601000);
  assert.ok(records().every(r => !r.estimate));
  samples[3].resetsAt = at(600000);
  samples[1].source = 'app-server';
  samples[2].source = 'app-server';
  assert.ok(records().every(r => !r.estimate));
});

test('las llamadas previas a un mensaje tardío del mismo turno también consumen cuota', () => {
  const history = activity([reading(9, 6), reading(180, 7), reading(370, 8)], [['a', 10, 369, 22]]);
  history.turns.get('a').messages = new Map([['m', { time: time(350) }]]);
  const detail = interactionSummary(history, 0, time(400), [], true);
  assert.equal(detail.turns[0].sentAt, at(350));
  assert.equal(detail.sessionQuotaHistory.weeks[0].questions.deltaPp, 2);
});

test('el cierre de un turno de Codex milisegundos después de su última lectura no bloquea el siguiente', () => {
  const history = activity([reading(8, 1), reading(20, 2), reading(205, 7)], [
    ['a', 10, 20.025, 19.995], ['b', 45, 200, 60],
  ]);
  const rows = () => prepareQuotaReport({ ...history }, time(210), 'codex', []).windows[0].records;
  assert.deepEqual(rows().map(r => r.deltaPp), [1, 5]);
  // A reading from the next prompt isn't needed to close the first one.
  history.snapshots.push(reading(60, 3));
  assert.deepEqual(rows().map(r => r.deltaPp), [1, 5]);
  // A real call after the reading keeps both candidates in the split.
  history.requests.get('a').time = time(20.020);
  assert.equal(rows()[1].deltaPp, null);
});

test('un cero semanal aislado seguido del mismo contador no duplica semanas ni oculta el reinicio real', () => {
  const history = activity([
    reading(10, 75, 'app-server'), reading(40, 76, 'app-server'),
    reading(70, 0, 'app-server', 604870), reading(75, 76), reading(100, 76, 'app-server'),
    reading(130, 0, 'app-server', 604930), reading(140, 0, 'rollout', 604933),
    reading(180, 2, 'app-server', 604933),
  ], [['a', 12, 95, 30], ['b', 135, 176, 167]]);
  const { windows } = prepareQuotaReport(history, time(200), 'codex', []);
  assert.deepEqual(windows.map(w => w.usedPct), [2, 76]);
  assert.equal(windows[1].earlyResetObservedAt, at(130));
  assert.equal(windows[1].records[0].deltaPp, 1);
  assert.equal(windows[0].records[0].deltaPp, 2);
});

test('el reparto tras la activación semanal tolera un eco local sin cobrar dos veces el aumento', () => {
  const history = activity([
    reading(1, 0, 'rollout', 604800), reading(7, 0, 'app-server', 604807),
    reading(90, 1, 'rollout', 604807), reading(94, 0, 'rollout', 604807),
    reading(98, 1, 'rollout', 604807), reading(150, 1, 'app-server', 604807),
  ], [['a', 3, 130, 33], ['b', 12, 135, 44, 300]]);
  const { records } = prepareQuotaReport(history, time(165), 'codex', []).windows[0];
  assert.deepEqual(records.map(r => r.estimate?.pp), [0.25, 0.75]);
  assert.ok(records.every(r => r.deltaPp === null));
});

test('una lectura local en cero sin confirmación tras activar la cuota no se puede atribuir', () => {
  const history = activity([
    reading(1, 0, 'app-server', 604800), reading(42, 1, 'app-server', 604807),
    reading(50, 0, 'rollout', 604807), reading(100, 3, 'app-server', 604807),
  ], [['a', 3, 95, 25]]);
  const { records } = prepareQuotaReport(history, time(120), 'codex', []).windows[0];
  assert.equal(records[0].status, 'discontinuity');
  assert.equal(records[0].deltaPp, null);
});

test('dos lecturas oficiales iguales descartan un contador local viejo, pero no una caída sin confirmar', () => {
  const history = activity([
    reading(8, 32, 'app-server'), reading(30, 35, 'app-server'), reading(40, 35),
    reading(48, 32), reading(55, 35, 'app-server'), reading(58, 35), reading(100, 37, 'app-server'),
  ], [['a', 10, 95, 22], ['b', 45, 98, 70]]);
  history.requests.set('next', { ...history.requests.get('a'), time: time(71) });
  const rows = () => prepareQuotaReport(history, time(120), 'codex', []).windows[0].records;
  assert.deepEqual(rows().map(r => r.estimate?.pp), [4, 1]);
  history.snapshots.splice(4, 1);
  assert.ok(rows().every(r => !r.estimate));
});

test('el cierre previo tampoco bloquea un reparto posterior entre otros dos chats', () => {
  const history = activity([reading(8, 1), reading(20, 2), reading(205, 7)], [
    ['a', 10, 20.025, 19.995], ['b', 45, 200, 60], ['c', 46, 201, 61, 400],
  ]);
  const { records } = prepareQuotaReport(history, time(210), 'codex', []).windows[0];
  assert.deepEqual(records.map(r => r.deltaPp ?? r.estimate?.pp), [1, 1, 4]);
  // A missing source cannot prove that the first turn had already closed.
  delete history.snapshots[1].source;
  const unresolved = prepareQuotaReport(history, time(210), 'codex', []).windows[0].records;
  assert.ok(unresolved.every(row => !row.estimate));
});

const agy = (s, used, minutes = 10080) => ({
  ...reading(s, used, 'agy-cli', minutes === 300 ? 17000 : 600000),
  pool: 'gemini', plan: 'Antigravity', minutes,
});

function geminiReport(samples, turns, until = 1100) {
  const h = activity(samples, turns);
  for (const req of h.requests.values()) req.model = 'gemini-2.5-pro';
  const options = quotaBuckets('antigravity', ['gemini', 'claude_gpt']);
  const report = prepareQuotaReport(h, time(until), 'antigravity', [], options);
  const summary = analyticsSummary(h, time(until), 'antigravity', [], options, report).periods['30d'];
  return { ...report, weeks: summary.quotaHierarchy.filter(w => w.hasOfficialWeek) };
}

test('Antigravity conserva la semana previa si vuelve a cero sin mover la fecha de vencimiento', () => {
  const samples = [agy(1, 34), agy(50, 36.6567), agy(90, 35.7519), agy(900, 0), agy(935, 0)];
  const prompts = [['a', 10, 42, 30], ['b', 940, 995, 970]];
  const { weeks } = geminiReport(samples, prompts);
  assert.deepEqual(weeks.map(w => w.usedPct), [0, 36.66]);
  assert.equal(weeks[0].active, true);
  assert.equal(weeks[0].resetsAt, weeks[1].resetsAt);
  assert.notEqual(weeks[0].windowId, weeks[1].windowId);
  assert.equal(weeks[1].earlyResetObservedAt, undefined);
  assert.deepEqual(weeks[1].earlyResetRange, { from: at(90), to: at(900) });
  assert.equal(weeks[0].startsAt, at(900));
  assert.ok(weeks[1].endsAt <= weeks[0].startsAt);
  const updated = geminiReport([...samples, agy(1005, 2)], prompts).weeks;
  assert.deepEqual(updated.map(w => w.windowId), weeks.map(w => w.windowId));
  assert.deepEqual(updated.map(w => w.weeklyProjects[0].dropWeek), [2, 2.66]);
  assert.deepEqual(updated.map(w => w.prompts), [1, 1]);
});

test('dos tramos con el mismo vencimiento se miden por separado en 5 horas y semanal', () => {
  for (const minutes of [300, 10080]) {
    const samples = [[5, 55], [35, 60], [65, 0], [95, 1], [125, 4]].map(([s, value]) => agy(s, value, minutes));
    const { windows, impacts } = geminiReport(samples, [['a', 8, 120, 32]]);
    assert.deepEqual(windows.map(w => w.usedPct), [4, 60]);
    assert.deepEqual(windows.map(w => w.records[0].deltaPp), [4, 5]);
    assert.ok(windows.every(w => w.records[0].spansWindowReset));
    assert.equal(windows[1].earlyResetObservedAt, at(65));
    assert.equal(impacts.get('a').find(r => r.minutes === minutes).deltaPp, null);
  }
});

test('una lectura aislada o repetida con la misma hora no confirma un reinicio', () => {
  for (const values of [[agy(50, 0), agy(80, 46)], [agy(50, 0), agy(50, 0)], [agy(50, 44.2), agy(80, 45)]]) {
    const { windows } = geminiReport([agy(5, 45), ...values], []);
    assert.equal(windows.length, 1);
  }
  const { windows } = geminiReport([agy(5, 0.4), agy(50, 0), agy(80, 0)], []);
  assert.equal(windows.length, 1);
});

test('el reparto de un turno en paralelo que cruza un reinicio usa solo las llamadas de cada lado', () => {
  for (const reset of [600000, 604880]) {
    const h = activity([
      reading(1, 50, 'app-server'), reading(60, 54, 'app-server'),
      reading(80, 0, 'app-server', reset), reading(110, 0, 'app-server', reset),
      reading(180, 6, 'app-server', reset),
    ], [['a', 5, 175, 25], ['b', 10, 50, 30, 300], ['c', 120, 172, 140, 100]]);
    h.requests.set('after', { ...h.requests.get('a'), time: time(150) });
    // This call is between the last old reading and the first new reading.
    h.requests.set('gap', { ...h.requests.get('b'), turn: 'a', time: time(65) });
    const { windows: [current, previous], impacts } = prepareQuotaReport(h, time(200), 'codex', []);
    assert.deepEqual(previous.records.map(r => r.estimate?.pp), [1, 3]);
    assert.deepEqual(current.records.map(r => r.estimate?.pp), [3, 3]);
    assert.ok([current, previous].every(w => w.records[0].spansWindowReset));
    assert.ok(!impacts.get('a').some(r => r.estimate || r.deltaPp != null));
  }
});

test('un bloque de 5 h conserva el reparto semanal a ambos lados de una recarga con la misma fecha', () => {
  const samples = [agy(1, 40), agy(40, 42), agy(80, 0), agy(120, 0), agy(160, 4),
    agy(1, 1, 300), agy(40, 3, 300), agy(120, 3, 300), agy(160, 8, 300)];
  const { windows } = geminiReport(samples, [
    ['a', 5, 35, 15], ['b', 6, 36, 20], ['c', 125, 156, 135], ['d', 126, 155, 145],
  ]);
  const short = windows.find(w => w.minutes === 300);
  assert.equal(short.weekly.length, 2);
  assert.notEqual(short.weekly[0].time, short.weekly[1].time);
  assert.deepEqual(short.weekly.map(w => w.records.map(r => r.estimate?.pp)), [[1, 1], [2, 2]]);
});

test('Codex exige confirmación oficial si no cambia el vencimiento y conserva el corte anterior', () => {
  const samples = [reading(5, 30, 'app-server'), reading(35, 40, 'app-server'),
    reading(65, 0, 'app-server'), reading(95, 0, 'app-server'), reading(125, 5, 'app-server')];
  const turns = [['a', 8, 30, 15], ['b', 100, 120, 105]];
  const rows = readings => prepareQuotaReport(activity(readings, turns), time(150), 'codex', []).windows;
  assert.deepEqual(rows(samples).map(w => w.records[0].deltaPp), [5, 10]);
  assert.equal(rows(samples.map(r => ({ ...r, source: 'rollout' }))).length, 1);
  assert.equal(rows([samples[0], samples[1], samples[2], { ...samples[3], usedPercent: 40 }]).length, 1);
});

test('las réplicas de Antigravity no vuelven a cargar el mismo consumo al recuperar el valor anterior', () => {
  const samples = [agy(1, 36.2817), agy(35, 36.0411), agy(70, 36.5303), agy(100, 36.5303),
    agy(130, 36.6567), agy(165, 36.0411), agy(210, 36.6567)];
  const { windows, weeks } = geminiReport(samples, [['a', 38, 68, 47], ['b', 110, 125, 118]]);
  assert.deepEqual(windows[0].records.map(r => r.deltaPp), [0.2486, 0.1264]);
  assert.ok(windows[0].records.every(r => r.status === 'partial'));
  assert.equal(weeks[0].unassignedReasons.initialPp, 36.28);
  assert.equal(weeks[0].unassignedReasons.unknownPp, 0);
  const incompatible = geminiReport([agy(1, 36), agy(10, 35.3), agy(20, 34.6), agy(40, 37)], []);
  assert.equal(incompatible.weeks[0].unassignedReasons.initialPp, 0);
});

test('al reiniciar el monitor se conserva el inicio de un archivo mensual grande de la misma cuenta', async t => {
  const folder = await mkdtemp(join(tmpdir(), 'quotalab-month-'));
  t.after(() => rm(folder, { recursive: true, force: true }));
  const capture = (s, pp, accountScope) => JSON.stringify({ type: 'sample', accountScope,
    quota: { source: 'codex-app-server', observedAt: at(s), windows: [reading(s, pp)] } });
  const other = capture(60, 88, 'other') + '\n';
  await writeFile(join(folder, 'codex-2026-12.jsonl'),
    capture(9, 7, 'mine') + '\n' + other.repeat(Math.ceil(4194304 / other.length)) + capture(200, 43, 'mine') + '\n{');
  const saved = await readQuotaRecordings(folder, 'mine');
  assert.equal(saved.length, 2);
  const points = recordedQuotaPoints(saved, 'mine', { snapshots: [] });
  assert.deepEqual(points.map(p => p.usedPercent), [7, 43]);
});

test('una sesión sin cuenta verificable interfiere solo donde hubo actividad y no presta su consumo', async t => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-isolation-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'sessions');
  await mkdir(dir);
  const session = (id, from, to, creator_account_id) => [
    { type: 'session_meta', payload: { id, creator_account_id } },
    { timestamp: at(from), type: 'event_msg', payload: { type: 'task_started', turn_id: id,
      turn_attribution: { turn_trigger: 'composer' } } },
    { timestamp: at(from + 1), type: 'token_usage_record', payload: { turn_id: id, response_id: id, usage: { input_tokens: 4 } } },
    { timestamp: at(to), type: 'event_msg', payload: { type: 'task_complete', turn_id: id } },
  ].map(row => JSON.stringify(row)).join('\n') + '\n';
  await writeFile(join(dir, 'rollout-a.jsonl'), session('a', 5, 10, 'mine'));
  await writeFile(join(dir, 'rollout-b.jsonl'), session('b', 25, 40, 'mine'));
  const other = join(dir, 'rollout-unknown.jsonl');
  await writeFile(other, session('unknown', 23, 38));
  const read = async () => {
    const history = await recentHistory(home, 'mine', Buffer.alloc(32));
    const live = [reading(3, 10), reading(12, 12), reading(22, 12), reading(45, 19)];
    return prepareQuotaReport(history, time(55), 'codex', live).windows[0].records
      .sort((a, b) => a.impact.before.at.localeCompare(b.impact.before.at));
  };
  const rows = await read();
  assert.deepEqual(rows.map(r => r.deltaPp), [2, null]);
  assert.ok(rows.every(r => !r.estimate));
  await writeFile(other, session('unknown', 23, 38) + '{bad}\n');
  assert.ok((await read()).every(r => r.deltaPp === null && !r.estimate));
});

test('un archivo zstd con varias partes aporta también las llamadas de la segunda', async t => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-multiframe-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'sessions');
  await mkdir(dir);
  const frames = [
    { type: 'session_meta', payload: { id: 'archive', creator_account_id: 'mine' } },
    { timestamp: at(10), type: 'token_usage_record', payload: { turn_id: 'turn', response_id: '1', usage: { input_tokens: 32 } } },
    { timestamp: at(15), type: 'token_usage_record', payload: { turn_id: 'turn', response_id: '2', usage: { input_tokens: 64 } } },
  ].map(row => zstdCompressSync(Buffer.from(JSON.stringify(row) + '\n')));
  await writeFile(join(dir, 'rollout-multi.jsonl.zst'), Buffer.concat(frames));
  const history = await recentHistory(home, 'mine', Buffer.alloc(32));
  assert.equal(history.coverage.skippedFiles, 0);
  assert.equal(history.requests.size, 2);
});

test('un archivo zstd grande se lee por streaming y no bloquea el historial', async t => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-stream-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'archived_sessions');
  await mkdir(dir);
  const file = join(dir, 'rollout-long.jsonl.zst');
  const body = zstdCompressSync(Buffer.from([
    { type: 'session_meta', payload: { id: 'long', creator_account_id: 'mine' } },
    { timestamp: at(10), type: 'token_usage_record', payload: { turn_id: 'turn', response_id: 'first', usage: { input_tokens: 32 } } },
  ].map(r => JSON.stringify(r)).join('\n') + '\n'));
  // A valid Zstandard skippable frame exercises the size boundary without allocating its payload.
  const skip = Buffer.alloc(8);
  const padding = 128 * 1024 * 1024;
  skip.writeUInt32LE(0x184D2A50, 0);
  skip.writeUInt32LE(padding, 4);
  await writeFile(file, Buffer.concat([body, skip]));
  await truncate(file, body.length + skip.length + padding);
  const result = await recentHistory(home, 'mine', Buffer.alloc(32));
  assert.equal(result.coverage.skippedFiles, 0);
  assert.equal(result.requests.size, 1);
  assert.equal(result.coverage.quotaGapThrough, null);
});

test('un chat reciente conserva su cuota al aparecer más de 128 archivos de Codex', async t => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-recent-'));
  t.after(() => rm(home, { recursive: true, force: true }));
  const dir = join(home, 'sessions');
  await mkdir(dir);
  const start = Date.now() - 2 * 86400000;
  const header = id => JSON.stringify({ type: 'session_meta', payload: { id, creator_account_id: 'mine' } }) + '\n';
  const event = (ms, type, payload) => JSON.stringify({ type, timestamp: new Date(start + ms),
    payload: { turn_id: 'one', ...payload } }) + '\n';
  const file = join(dir, 'rollout-first.jsonl');
  await writeFile(file, header('chat')
    + event(1000, 'event_msg', { type: 'task_started', turn_attribution: { turn_trigger: 'composer' } })
    + event(5000, 'token_usage_record', { response_id: 'a', usage: { input_tokens: 2 } })
    + event(9000, 'event_msg', { type: 'task_complete' }));
  await utimes(file, new Date(start), new Date(start + 9000));
  const workspace = { cache: new Map(), recentCache: new Map(), headerCache: new Map() };
  const live = [0, 10000].map((dt, i) => ({ ...reading(0, i * 4, 'app-server'),
    time: start + dt, resetsAt: new Date(start + 6 * 86400000).toISOString() }));
  const measured = async () => {
    const history = await recentHistory(home, 'mine', Buffer.alloc(32), false, workspace);
    return prepareQuotaReport(history, start + 11000, 'codex', live).windows[0].records[0]?.deltaPp;
  };
  assert.equal(await measured(), 4);
  for (let i = 0; i < 129; i++) await writeFile(join(dir, 'rollout-' + i + '.jsonl'), header('other-' + i));
  assert.equal(await measured(), 4);
  assert.equal(await measured(), 4);
  assert.ok(workspace.recentCache.has(file));
  const old = new Date(start - 40 * 86400000);
  await utimes(file, old, old);
  await measured();
  assert.ok(!workspace.recentCache.has(file));
});
