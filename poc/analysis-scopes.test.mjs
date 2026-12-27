import assert from 'node:assert/strict';
import test from 'node:test';
import { analyticsSummary, interactionSummary } from './analytics/report.mjs';

const until = Date.UTC(2026, 10, 3, 16, 30);
const hour = 3_600_000;
function history(rows) {
  const h = {
    snapshots: [], turns: new Map(), requests: new Map(), selectedSession: 'a',
    projects: [{ reference: 'p', name: 'Proyecto' }, { reference: 'q', name: 'Proyecto' }],
    sessionCatalog: ['a', 'b', 'c'].map(reference => ({
      reference, projectReference: reference === 'c' ? 'q' : 'p',
    })),
  };
  rows.forEach(([session, age, model, tokens, scope = 'same'], i) => {
    const time = until - age * hour;
    const turn = 't' + i;
    h.turns.set(turn, { key: turn, session, scope, composer: true, started: time - 800,
      first: time, last: time, ended: time + 100, models: [model] });
    h.requests.set(i, { turn, model, scope, time, usage: { input_tokens: tokens, output_tokens: 15 } });
  });
  return h;
}

test('el análisis por proyecto y chat separa cuenta, período, costo, llamadas, tokens y señales', () => {
  const model = 'gpt-6.2-sol';
  const h = history([
    ['a', 1, model, 120], ['a', 25, model, 325_000], ['b', 2, model, 420_000],
    ['c', 2, model, 301_000], ['a', 2, model, 611_000, 'other'],
  ]);
  const account = analyticsSummary(h, until).periods;
  const session = interactionSummary(h, 0, until, [], true);
  const project = account['24h'].byProjectModelEffort.p;
  assert.equal(project.observedRequests, 2);
  assert.equal(project.tokensObserved, 420_150);
  assert.equal(project.tokenComposition.samples, 2);
  assert.equal(project.wasteSummary.longContext.count, 1);
  assert.equal(project.wasteSummary.longContext.topExamples[0].session, 'b');
  assert.equal(project.contextBuckets.at(-1).prompts, 1);
  assert.ok(project.apiCost.usd > 0 && project.apiCost.usd < account['24h'].apiCost.usd);
  assert.equal(project.series.reduce((sum,b) => sum + b.requests, 0), 2);
  const { '24h': short, '7d': week } = session.sessionPeriods;
  assert.equal(short.tokenComposition.samples, 1);
  assert.equal(short.tokensObserved, 135);
  assert.equal(short.wasteSummary.longContext.count, 0);
  assert.equal(week.wasteSummary.longContext.count, 1);
  assert.equal(week.observedTurns, 2);
  assert.equal(week.byModelEffort[0].turns, 2);
  assert.ok(week.apiCost.usd > short.apiCost.usd);
  assert.equal(short.quotaAverages.activeDays, 1);
  assert.equal(short.series.reduce((sum,b) => sum + b.requests, 0), 1);
  assert.equal(short.byProjectModelEffort, undefined);
  assert.equal(short.quotaHierarchy, undefined);
});

test('los grupos de Antigravity conservan sus propios desgloses también en proyecto y chat', () => {
  const opts = { provider:'antigravity' };
  const h = history([['a', 1, 'Gemini 4 Neon', 130], ['a', 1, 'gpt-6.2-sol', 220_000], ['c', 2, 'Gemini 4 Neon', 302_000]]);
  const p = analyticsSummary(h, until, 'antigravity', [], opts).periods['7d'];
  const a = interactionSummary(h, 0, until, [], true, opts).sessionPeriods['7d'];
  for (const scope of [p.byProjectModelEffort.p, a]) {
    assert.equal(scope.byPool.gemini.observedRequests, 1);
    assert.equal(scope.byPool.gemini.tokensObserved, 145);
    assert.equal(scope.byPool.gemini.wasteSummary.longContext.count, 0);
    assert.equal(scope.byPool.claude_gpt.contextBuckets[2].prompts, 1);
    assert.equal(scope.byPool.claude_gpt.wasteSummary.longContext.count, 1);
    assert.equal(scope.byPool.claude_gpt.apiCost.totalRequests, 1);
    assert.equal(scope.byPool.claude_gpt.tokenComposition.freshInput, 220_000);
  }
  assert.equal(p.byPool.gemini.tokenComposition.samples, 2);
});

test('la tendencia de 24 h conserva las llamadas de la primera hora parcial', () => {
  const h = history([['a', 23.95, 'gpt-6.2-sol', 1345], ['b', 24, 'gpt-6.2-sol', 333]]);
  const period = analyticsSummary(h, until).periods['24h'];
  assert.equal(period.observedRequests, 1);
  assert.equal(period.series.reduce((sum,b) => sum + b.requests, 0), 1);
  assert.equal(period.series[0].requests, 1);
});

test('Mi plan usa el último envío del grupo sin exponer texto ni suplantar una llamada sin tarifa', () => {
  const h = history([
    ['b', 3, 'Gemini 4 Neon', 140], ['a', 2, 'gpt-6.2-sol', 7200],
    ['c', 1, 'Gemini 4 Neon', 215], ['c', 0.1, 'Gemini 4 Neon', 220000, 'other'],
  ]);
  const fetch = () => analyticsSummary(h, until, 'antigravity', [], { provider:'antigravity' },
    undefined, { desktopLean: true }).plan;
  h.turns.get('t2').messages = new Map([[1, { time: until - hour - 800, preview: 'texto privado' }]]);
  const report = fetch();
  assert.equal(report.through, new Date(until).toISOString());
  assert.equal(report.latest.gemini.at, new Date(until - hour - 800).toISOString());
  assert.equal(report.latest.claude_gpt.at, new Date(until - 2 * hour - 800).toISOString());
  assert.ok(report.latest.gemini.usd > 0 && report.latest.claude_gpt.usd > 0);
  assert.equal(JSON.stringify(report).includes('texto privado'), false);
  h.requests.set('incomplete', { ...h.requests.get(2), usage: {} });
  assert.equal(fetch().latest.gemini.usd, null);
  assert.equal(fetch().latest.claude_gpt.usd, report.latest.claude_gpt.usd);
  const empty = history([['c', 24 * 31, 'gpt-6.2-sol', 120]]);
  assert.deepEqual(analyticsSummary(empty, until).plan.latest, {});
});

test('Mi plan vincula el precio del prompt completo a las lecturas aisladas del plan vigente', () => {
  const h = history([['b', 28, 'gpt-6.2-sol', 150000], ['a', 1, 'gpt-6.2-sol', 450]]);
  h.snapshots = [28, 1].flatMap(age => [300, 10080].flatMap(minutes => [-1000, 1000].map((offset, i) => ({
    pool: 'codex', minutes, time: until - age * hour + offset, resetsAt: new Date(until - (age - 3) * hour).toISOString(),
    source: 'app-server', scope: 'same', plan: age === 1 ? 'plus' : 'free', usedPercent: 2 + i * (minutes === 300 ? 3 : 1),
  }))));
  const plan = analyticsSummary(h, until, 'codex', [], undefined, undefined, { desktopLean: true }).plan;
  assert.equal(plan.readings.length, 2);
  for (const row of plan.readings) {
    assert.equal(row.pool, 'codex');
    assert.equal(row.samples, 1);
    assert.equal(row.plan, 'plus');
    assert.equal(row.points, row.minutes === 300 ? 3 : 1);
    assert.equal(row.usd, plan.latest.codex.usd);
  }
  h.requests.set('incomplete', { ...h.requests.get(1), usage: {} });
  const incomplete = analyticsSummary(h, until).plan;
  assert.equal(incomplete.latest.codex.usd, null);
  assert.deepEqual(incomplete.readings, []);
});

test('el informe de escritorio conserva los agregados activos y omite el análisis retirado', () => {
  const h = history([['a', 1, 'gpt-6.2-sol', 450], ['b', 28, 'gpt-6.2-sol', 360]]);
  h.snapshots = [300, 10080].flatMap(minutes => [-1000, 1000].map((offset, i) => ({
    pool: 'codex', minutes, time: until - hour + offset, resetsAt: new Date(until + hour).toISOString(),
    source: 'app-server', scope: 'same', plan: 'plus', usedPercent: 2 + i * 2,
  })));
  const full = analyticsSummary(h, until);
  const lean = analyticsSummary(h, until, 'codex', [], undefined, undefined, { desktopLean: true });
  const activePeriod = lean.periods['30d'];
  assert.equal(lean.periods['24h'].quotaAverages.calibrated5hTurns, 1);
  assert.equal(lean.periods['24h'].quotaAverages.calibratedWeekTurns, 1);
  for (const key of ['apiCost', 'observedSessions', 'observedQuestions', 'byModelEffort', 'quotaHierarchy'])
    assert.deepEqual(activePeriod[key], full.periods['30d'][key], key);
  for (const key of ['modelHistory30d', 'promptQuota', 'quotaCalibration', 'catalog'])
    assert.deepEqual(lean[key], full[key], key);
  for (const [range, period] of Object.entries(lean.periods)) {
    for (const key of ['usdPer1Pct5h', 'calibrated5hTurns', 'usdPer1PctWeek', 'calibratedWeekTurns'])
      assert.equal(period.quotaAverages[key], full.periods[range].quotaAverages[key], key);
    for (const key of ['byProjectModelEffort', 'quotaBlocks', 'contextBuckets', 'wasteSummary', 'byPool', 'series', 'byEffort'])
      assert.equal(Object.hasOwn(period, key), false, key);
    if (range !== '30d') {
      assert.equal(Object.hasOwn(period, 'quotaHierarchy'), false);
      assert.equal(Object.hasOwn(period, 'byModelEffort'), false);
    }
  }

  const details = interactionSummary(h, 0, until, [], true);
  const chatIndex = interactionSummary(h, 0, until, [], true, undefined, undefined, { summariesOnly: true });
  assert.ok(details.sessionModelComparison.length > 0);
  assert.ok(details.sessionPeriods['30d'].observedTurns > 0);
  assert.equal(chatIndex.sessionModelComparison, undefined);
  assert.equal(chatIndex.sessionPeriods, undefined);
  assert.deepEqual(chatIndex.sessionQuotaHistory, details.sessionQuotaHistory);
  assert.deepEqual(chatIndex.turns.map(row => row.reference), details.turns.map(row => row.reference));
  assert.equal(chatIndex.through, details.through);
});
