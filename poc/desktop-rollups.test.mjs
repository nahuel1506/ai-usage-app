import test from 'node:test';
import assert from 'node:assert/strict';
import { buildPeriodRollups } from './analytics/cost-analytics.mjs';

const day = 86_400_000;
const until = Date.UTC(2026, 11, 20);
const model = 'gpt-6.2-sol';
const other = 'Gemini 4 Neon';

function request(turn, age, sku = model, effort = 'high', usage = {}) {
  return { turn, time: until - age * day, model: sku, effort,
    usage: { input_tokens: 15303, cached_input_tokens: 8765, output_tokens: 392, reasoning_output_tokens: 117, ...usage } };
}

function options(provider, roots) {
  const turns = new Map();
  const turnQuotaMap = new Map();
  for (const root of roots) {
    turns.set(root, { scope: 'same', composer: true, session: root, started: until - 500, ended: until });
    turnQuotaMap.set(root, ['claude_gpt', 'gemini'].flatMap(pool => [300, 10080].map(minutes => ({
      minutes, pool, status: 'observed', deltaPp: minutes === 300 ? 1.99 : 1.03,
    }))));
  }
  return {
    history: { turns }, until, provider, projectNames: new Map(), sessionProjects: new Map(), sessionTitles: new Map(),
    turnQuotaMap, resolveTurnRoot: key => key.split('/')[0], measuredWindows: [], windowPrompts: new Map(),
  };
}

function checkDesktop(requests, context) {
  const full = buildPeriodRollups(requests, context);
  const lean = buildPeriodRollups(requests, { ...context, desktopLean: true });
  for (const period of ['30d', '7d', '24h']) {
    const expected = full.periods[period];
    const { usdPer1Pct5h, calibrated5hTurns, usdPer1PctWeek, calibratedWeekTurns } = expected.quotaAverages;
    const quotaAverages = { usdPer1Pct5h, calibrated5hTurns, usdPer1PctWeek, calibratedWeekTurns };
    const { quotaHierarchy = [], byModelEffort, observedQuestions, observedRequests, observedSessions, apiCost } = expected;
    assert.deepEqual(lean.periods[period], period === '30d'
      ? { quotaAverages, quotaHierarchy, byModelEffort, observedQuestions, observedRequests, observedSessions, apiCost }
      : { quotaAverages });
  }
  assert.deepEqual(lean.sessionModelComparison, full.sessionModelComparison);
  return lean.periods;
}

test('escritorio mantiene los límites abiertos, la cobertura de precios y el modelo raíz de todo el historial', () => {
  const context = options('codex', ['a', 'b', 'c', 'd']);
  const requests = [
    request('a/child', 0.25, model, 'low'), request('b', 7, model, 'medium', { incomplete_usage: true }),
    request('a', 30, model, 'medium'), request('c', 1), request('b', 0.5), request('d', 0),
    request('a', 0.5), request('c', 7.5), request('d', -1, 'unknown'),
  ];
  const periods = checkDesktop(requests, context);
  assert.equal(periods['24h'].quotaAverages.calibrated5hTurns, 3);
  assert.equal(periods['7d'].quotaAverages.calibrated5hTurns, 4);
  assert.equal(periods['30d'].quotaAverages.calibrated5hTurns, 3);
  assert.equal(periods['30d'].byModelEffort.find(row => row.effort === 'medium').turns, 2);
  context.turnQuotaMap.clear();
  const refreshed = checkDesktop(requests, { ...context, sessionOnly: true });
  assert.equal(refreshed['24h'].quotaAverages.calibrated5hTurns, 0);
});

test('escritorio detecta grupos mezclados en cada período aunque la solicitud no tenga lectura', () => {
  const context = options('antigravity', ['a', 'b', 'c']);
  context.turnQuotaMap.delete('c');
  const requests = [request('a', 0.2), request('b', 2), request('c', 8, other)];
  const periods = checkDesktop(requests, context);
  assert.equal(periods['30d'].quotaAverages.calibrated5hTurns, 0);
  assert.equal(periods['7d'].quotaAverages.calibrated5hTurns, 2);
  requests.push(request('a/child', 3, 'unknown'));
  const mixed = checkDesktop(requests, context);
  assert.equal(mixed['7d'].quotaAverages.calibrated5hTurns, 0);
  assert.equal(mixed['24h'].quotaAverages.calibrated5hTurns, 1);
});

test('escritorio conserva una instantánea solo hasta que cambia una lectura o vence un período', () => {
  const context = options('codex', ['a', 'b', 'c']);
  const requests = [request('a', 0.75), request('b', 6.5), request('c', 29.25)];
  const refreshCache = {};
  function refresh(days) {
    const inputs = { ...context, desktopLean: true, until: until + days * day };
    const refreshed = buildPeriodRollups(requests, { ...inputs, refreshCache });
    assert.deepEqual(refreshed, buildPeriodRollups(requests, inputs));
    return refreshed.periods;
  }
  const first = refresh(0);
  first['30d'].apiCost.usd = -1;
  first['30d'].byModelEffort.length = 0;
  context.measuredWindows.push({ start: until - day, end: until + day, time: until + day, pool: 'codex',
    minutes: 10080, usedPct: 0, active: true, records: [] });
  assert.equal(refresh(0.005)['30d'].quotaHierarchy.length, 1);
  assert.equal(refresh(0.01)['30d'].byModelEffort.length, 1);
  context.turnQuotaMap.get('a')[0].deltaPp = 4.38;
  assert.equal(refresh(0.1)['24h'].quotaAverages.calibrated5hTurns, 1);
  context.turnQuotaMap.get('a')[0].fluctuated = true;
  assert.equal(refresh(0.2)['24h'].quotaAverages.calibrated5hTurns, 0);
  assert.equal(refresh(0.25)['24h'].quotaAverages.calibratedWeekTurns, 0);
  assert.equal(refresh(0.5)['7d'].quotaAverages.calibratedWeekTurns, 1);
  assert.equal(refresh(0.75)['30d'].observedRequests, 2);
  assert.equal(refresh(0)['30d'].observedRequests, 3);
});

test('al vencer 24 h o 7 días se recalibran los pasos restantes sin releer el consumo mensual', () => {
  const context = options('codex', ['a', 'b', 'c']);
  // The first call to age out is not the first call in the source.
  const requests = [request('a', 0.1), request('b', 6.9), request('c', 2),
    request('a', 0.95, model, 'high', { incomplete_usage: true }), request('b', 0.4)];
  let reads = 0;
  for (const req of requests) {
    const usage = req.usage;
    Object.defineProperty(req, 'usage', { get() { reads++; return usage; } });
  }
  const refreshCache = {};
  for (const days of [0, 0.05, 0.1, 0.6, 1, 7, 0.04]) {
    const inputs = { ...context, desktopLean: true, until: until + days * day };
    const expected = buildPeriodRollups(requests, inputs);
    reads = 0;
    const actual = buildPeriodRollups(requests, { ...inputs, refreshCache });
    assert.deepEqual(actual, expected);
    if (days >= 0.05) assert.equal(reads, 0);
  }
});
