import assert from 'node:assert/strict';
import test from 'node:test';
import { quotaExplorer } from './analytics/quota-explorer.mjs';
import { analyticsSummary, prepareQuotaReport, interactionSummary } from './analytics/report.mjs';
import { quotaObservations, quotaWindowHistory, sessionQuotaHistory } from './analytics/interaction-quota.mjs';

const row = (reference, deltaPp, status = 'observed') => ({ reference, deltaPp, status });
const block = (start, end, records, pool = 'codex') => ({
  minutes: 300, start, end, time: end, pool, usedPct: 45, records,
});

function weekAndChat(records, blocks) {
  const prompts = new Map(records.map((r, i) => [r.reference, {
    reference: r.reference, session: 'one', time: i + 2, pool: 'codex', durationMs: 500 + i,
  }]));
  const weekly = { ...block(0, 300, records), minutes: 10080 };
  const { quotaHierarchy } = quotaExplorer([weekly, ...blocks], prompts, 0, 299);
  const week = quotaHierarchy.find(w => w.hasOfficialWeek);
  return { week, chat: week.weeklyProjects[0].chats[0] };
}

test('el historial conserva el pico de la cuenta y marca un reinicio anticipado observado entre lecturas', () => {
  const reset = Date.parse('2026-12-26T22:33:12Z');
  const week = 7 * 86400000;
  function periods(previousDeadline, plan = 'lite', gap = 5000) {
    const sample = (time, usedPercent, deadline, source, plan) => ({
      time, usedPercent, resetsAt: new Date(deadline).toISOString(), source, plan,
      scope: 'same', minutes: 10080, pool: 'codex',
    });
    const history = { turns: new Map(), requests: new Map(), snapshots: [
      sample(reset - 3600000, 60, previousDeadline, 'app-server', 'lite'),
      sample(reset - gap, 65, previousDeadline, 'rollout', 'lite'),
      sample(reset, 0, reset + week, 'rollout', plan),
      sample(reset + 600000, 18, reset + week, 'app-server', plan),
    ] };
    const until = reset + 900000;
    const windows = quotaWindowHistory(quotaObservations(history, [], until), [], history, until);
    return quotaExplorer(windows, new Map(), reset - week, until).quotaHierarchy;
  }
  const [current, previous] = periods(reset + 5 * 86400000);
  assert.equal(current.usedPct, 18);
  assert.equal(previous.usedPct, 65);
  assert.equal(previous.earlyResetObservedAt, new Date(reset).toISOString());
  assert.equal(current.earlyResetObservedAt, undefined);
  assert.equal(periods(reset)[1].earlyResetObservedAt, undefined);
  assert.equal(periods(reset + 5 * 86400000, 'other')[1].earlyResetObservedAt, undefined);
  assert.equal(periods(reset + 5 * 86400000, 'lite', 600000)[1].earlyResetObservedAt, undefined);
});

test('Actividad conserva duración y baja de 5 h por prompt sin sumar ventanas en la semana', () => {
  const { week, chat } = weekAndChat([row('a', 1), row('b', 2)], [
    block(0, 100, [row('a', 9, 'partial')]),
    block(100, 200, [row('b', 0)]),
    block(0, 100, [row('a', 25)], 'gemini'),
  ]);
  assert.equal(week.weeklyProjects[0].drop5h, null);
  assert.equal(chat.drop5h, null);
  assert.equal(chat.dropWeek, 3);
  assert.equal(week.blocks5h[0].projects[0].chats[0].items[0].durationMs, 500);
  const items = Object.fromEntries(chat.items.map(item => [item.reference, item]));
  assert.deepEqual([items.a.drop5h, items.a.status5h, items.a.durationMs], [9, 'partial', 500]);
  assert.deepEqual([items.b.drop5h, items.b.status5h], [0, 'observed']);
});

test('Actividad excluye el total de 5 h ante reinicios o cruce de semanas y conserva el estado compartido', () => {
  const { chat } = weekAndChat([row('a', 1), row('b', 1), row('c', 1), row('d', 1)], [
    block(0, 100, [row('a', 1), row('b', null, 'shared')]),
    block(100, 200, [row('a', 8)]),
    block(200, 350, [{ ...row('c', 4), spansWindowReset: true }]),
  ]);
  const items = Object.fromEntries(chat.items.map(item => [item.reference, item]));
  assert.equal(items.a.drop5h, null);
  assert.equal(items.b.status5h, 'shared');
  assert.equal(items.c.drop5h, null);
  assert.equal(items.d.drop5h, null);
});

test('una ventana corta anterior al rango se vincula solo a su semana, plan y grupo de cuota', () => {
  const weeks = [
    { ...block(0, 300, [row('a', 1), row('b', 2), row('c', 3)]), minutes: 10080, plan: 'plus' },
    { ...block(300, 600, [row('c', 1)]), minutes: 10080, plan: 'plus' },
  ];
  const blocks = [
    { ...block(0, 100, [row('a', 4)]), plan: 'plus' },
    { ...block(100, 200, [row('b', 7)]), plan: 'pro' },
    { ...block(200, 350, [row('c', 10)]), plan: 'plus' },
  ];
  const prompts = new Map(['a', 'b', 'c'].map((reference, i) => [reference, {
    reference, session: 'one', time: 10 + i * 140, pool: 'codex',
  }]));
  const { quotaHierarchy } = quotaExplorer([...weeks, ...blocks], prompts, 250, 400);
  const items = quotaHierarchy.filter(w => w.hasOfficialWeek).flatMap(w => w.weeklyProjects[0].chats[0].items);
  assert.equal(items.find(i => i.reference === 'a').drop5h, 4);
  assert.equal(items.find(i => i.reference === 'b').drop5h, null);
  assert.deepEqual(items.filter(i => i.reference === 'c').map(i => i.drop5h), [null, null]);
});

test('las dos vistas conservan identidad de ventana, cuota y duración real del turno', () => {
  const start = Date.UTC(2026, 0, 7);
  const at = s => start + s * 1000;
  const snapshots = [300, 10080].flatMap(minutes => [119, 161].map((s, i) => ({
    pool: 'codex', minutes, time: at(s), resetsAt: new Date(at(minutes * 60)).toISOString(),
    usedPercent: i * (minutes === 300 ? 8 : 2), source: 'app-server', scope: 'same', plan: 'plus',
  })));
  const history = {
    snapshots,
    turns: new Map([['p', { key: 'p', scope: 'same', session: 'a', composer: true, models: ['gpt-6.2-sol'],
      started: at(120), first: at(121), last: at(159), ended: at(160) }]]),
    requests: new Map([['r', { turn: 'p', model: 'gpt-6.2-sol', scope: 'same', time: at(121),
      usage: { input_tokens: 12 } }]]),
  };
  const prepared = prepareQuotaReport(history, at(200), 'codex', []);
  const period = analyticsSummary(history, at(200), 'codex', [], undefined, prepared, { desktopLean: true }).periods['30d'];
  const session = sessionQuotaHistory(prepared.windows, 'a');
  const week = period.quotaHierarchy.find(w => w.hasOfficialWeek);
  assert.equal(week.windowId, session.weeks[0].windowId);
  assert.equal(week.blocks5h[0].windowId, session.blocks[0].windowId);
  const item = week.weeklyProjects[0].chats[0].items[0];
  assert.deepEqual([item.drop5h, item.dropWeek, item.durationMs, item.steps], [8, 2, 40000, 1]);
});

test('un prompt que cruza un reinicio solo cuenta las llamadas de cada tramo y conserva la semana completa', () => {
  const at = seconds => Date.UTC(2026, 10, 15) + seconds * 1000;
  const reading = (seconds, reset, minutes = 300) => ({
    pool: 'codex', time: at(seconds), minutes, resetsAt: new Date(at(reset)).toISOString(),
    usedPercent: 12, source: 'app-server', scope: 'same', plan: 'plus',
  });
  const model = 'gpt-6.2-sol';
  const call = (time, tokens, name = model) => ({
    model: name, turn: 'q', scope: 'same', time: at(time),
    usage: tokens === null ? {} : { input_tokens: tokens, output_tokens: 100 },
  });
  const history = {
    selectedSession: 'chat',
    sessionCatalog: [{ reference: 'chat' }],
    snapshots: [reading(20, 100), reading(90, 100), reading(110, 18100), reading(190, 18100),
      reading(20, 50000, 10080), reading(190, 50000, 10080)],
    turns: new Map([['q', { key: 'q', session: 'chat', scope: 'same', composer: true,
      skills: [{ name: 'implementar', time: at(60), origin: 'manual', evidence: 'injected' },
        { name: 'revisar-codigo', time: at(100), origin: 'agent', evidence: 'read' }],
      models: [model], efforts: ['high'], started: at(40), first: at(50), last: at(140), ended: at(160) }]]),
    requests: new Map([['a', call(50, 1000)], ['b', call(100, 2500)], ['c', call(140, null, 'unknown')]]),
  };
  const until = at(220);
  const prepared = prepareQuotaReport(history, until, 'codex', []);
  const chat = interactionSummary(history, at(0), until, [], true, undefined, prepared, { summariesOnly: true });
  const period = analyticsSummary(history, until, 'codex', [], undefined, prepared, { desktopLean: true }).periods['30d'];
  const week = period.quotaHierarchy.find(w => w.hasOfficialWeek);
  const weekly = week.weeklyProjects[0].chats[0].items[0];
  assert.deepEqual(weekly.skills, chat.turns[0].skills);
  assert.equal(weekly.apiCost.usd, chat.turns[0].apiCost.usd);
  assert.ok(weekly.apiCost.breakdown?.inputUsd > 0);
  assert.deepEqual(weekly.apiCost.breakdown, chat.turns[0].apiCost.breakdown);
  assert.deepEqual([weekly.steps, weekly.tokenSamples, weekly.tokens], [3, 2, 3700]);
  assert.equal(chat.sessionQuotaHistory.weeks[0].turns[0].usage, undefined);
  const items = week.blocks5h.map(b => b.projects[0].chats[0].items[0]);
  assert.deepEqual(items.map(item => item.skills), [[weekly.skills[1]], [weekly.skills[0]]]);
  assert.deepEqual(items.map(i => [i.steps, i.tokenSamples, i.tokens]), [[2, 1, 2600], [1, 1, 1100]]);
  assert.equal(Number(items.reduce((n, i) => n + i.apiCost.usd, 0).toFixed(6)), weekly.apiCost.usd);
  for (const [index, item] of items.entries()) {
    const usage = chat.sessionQuotaHistory.blocks[index].short.turns[0].usage;
    const missing = index === 0 ? { missingReasons: ['unpriced-model'] } : {};
    assert.deepEqual(item.apiCost, { usd: usage.apiCost.usd, pricedRequests: 1, totalRequests: item.steps,
      breakdown: usage.apiCost.breakdown, ...missing });
    assert.deepEqual(usage.apiCost.missingReasons, missing.missingReasons);
    assert.equal(usage.tokensObserved, item.tokens);
    assert.ok(usage.apiCost.breakdown.inputUsd > 0);
    assert.equal(item.effort, 'high');
  }
});
