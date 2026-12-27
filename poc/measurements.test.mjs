import assert from 'node:assert/strict';
import test from 'node:test';
import { analyticsSummary, interactionDetail, interactionSummary, prepareQuotaReport, requestSummary } from './analytics/report.mjs';
import { pickQuotaDelta, quotaExplorer } from './analytics/quota-explorer.mjs';
import { antigravityRequestPool, summarizeQuotaWindow } from './analytics/interaction-quota.mjs';

const start = Date.UTC(2026, 11, 1, 10);
const until = start + 120_000;
const time = seconds => start + seconds * 1000;
const usage = { input_tokens: 100, cached_input_tokens: 30, cache_write_input_tokens: 10,
  output_tokens: 20, reasoning_output_tokens: 8 };

function chat(requests) {
  return {
    selectedSession: 'chat',
    sessionCatalog: [{ reference: 'chat', projectReference: 'p' }],
    projects: [{ reference: 'p', name: 'Proyecto' }],
    snapshots: [],
    turns: new Map(requests.map(({ turn, model, configured = model, at }) => [turn, {
      key: turn, session: 'chat', scope: 'same', composer: true, models: [configured],
      started: time(at - 1), first: time(at), last: time(at), ended: time(at + 1),
    }])),
    requests: new Map(requests.map(({ turn, model, at, counts = usage }, i) =>
      [i, { turn, model, scope: 'same', time: time(at), usage: counts }])),
  };
}

test('el período, el turno y la llamada usan partes disjuntas, incluso sin tarifa', () => {
  for (const [provider, freshInput, total, hitRate] of [
    ['codex', 60, 120, 30], ['claude', 100, 160, 21.4], ['antigravity', 100, 160, 21.4],
  ]) {
    const history = chat([{ turn: 'q', model: 'Gemini de prueba', at: 5 }]);
    const prepared = prepareQuotaReport(history, until, provider, [], { provider });
    const turn = interactionDetail(history, prepared, provider, 'q');
    const period = analyticsSummary(history, until, provider, [], { provider }, prepared).periods['24h'];
    const summary = requestSummary(history, start, until, provider).sameAccount;
    for (const result of [period, turn, summary]) {
      assert.equal(result.tokensObserved, total);
      assert.deepEqual(result.apiCost.missingReasons, ['unpriced-model']);
      assert.deepEqual(result.tokenComposition,
        { freshInput, cacheRead: 30, cacheWrite: 10, output: 12, reasoning: 8, samples: 1 });
    }
    assert.deepEqual(turn.requests[0].tokenComposition, turn.tokenComposition);
    assert.equal(turn.maxContextTokens, freshInput + 40);
    assert.equal(turn.requests[0].contextTokens, freshInput + 40);
    assert.equal(period.byModelEffort[0].cacheHitRatePct, hitRate);
    assert.equal(period.apiCost.cacheHitRatePct, hitRate);
    assert.equal(turn.apiCost.cacheHitRatePct, hitRate);
  }
});

test('un modelo nuevo sin familia clara queda sin grupo aunque el orquestador mencione Gemini', () => {
  assert.equal(antigravityRequestPool({ model: 'Orchestrator Gemini' }), null);
  assert.equal(antigravityRequestPool({ model: 'Flux V2' }), null);
  assert.equal(antigravityRequestPool({ model: 'Gemini 5 Iris' }), 'gemini');
  assert.equal(antigravityRequestPool({ model: 'Claude Demo' }), 'claude_gpt');
  assert.equal(antigravityRequestPool({ model: 'GPT Next' }), 'claude_gpt');
});

test('la vista de agentes distingue las llamadas tarifadas de las que todavía no tienen precio', () => {
  const history = chat([
    { turn: 'a', model: 'gpt-6.2-sol', at: 5 },
    { turn: 'b', model: 'modelo nuevo', at: 10 },
    { turn: 'c', model: 'gpt-6.2-sol', at: 15, counts: {} },
  ]);
  const profile = analyticsSummary(history, until, 'codex', [], undefined, undefined, { desktopLean: true });
  const rows = profile.periods['30d'].byModelEffort;
  const known = rows.find(r => r.model === 'gpt-6.2-sol');
  const recent = rows.find(r => r.model === 'modelo nuevo');
  assert.deepEqual([known.requests, known.tokenSamples, known.pricedRequests], [2, 1, 1]);
  assert.deepEqual([recent.requests, recent.tokenSamples, recent.pricedRequests], [1, 1, 0]);
});

test('el contexto máximo usa todas las llamadas del prompt y no depende de la cobertura de precios', () => {
  const history = chat([{ turn: 'q', model: 'gpt-6.2-sol', at: 90 }]);
  const turn = history.turns.get('q');
  turn.started = time(1);
  turn.first = time(2);
  const record = history.requests.get(0);
  history.requests = new Map(Array.from({ length: 82 }, (_, i) => [i, {
    ...record, time: time(i + 2), model: i === 0 || i === 3 ? 'modelo sin tarifa' : record.model,
    usage: i === 0 ? { input_tokens: 500_000 } : i === 1 ? {} : i === 2
      ? { input_tokens: 0, output_tokens: 0 } : usage,
  }]));
  const prepared = prepareQuotaReport(history, until, 'codex', [], { provider: 'codex' });
  const detail = interactionDetail(history, prepared, 'codex', 'q');
  assert.equal(detail.observedRequests, 82);
  assert.equal(detail.requests.length, 80);
  assert.equal(detail.maxContextTokens, 500_000);
  assert.equal(detail.requests[0].contextTokens, 0);
  assert.equal(detail.requests[1].contextTokens, 100);
  assert.equal(detail.apiCost.pricedRequests, 79);
  assert.deepEqual(detail.apiCost.missingReasons, ['unpriced-model', 'missing-usage']);
  const period = analyticsSummary(history, until, 'codex', [], { provider: 'codex' }, prepared).periods['30d'];
  assert.equal(period.apiCost.pricedRequests, 79);
  assert.equal(period.apiCost.totalRequests, 82);
});

test('una lectura vacía deja el importe ausente y el cero explícito se puede tarifar', () => {
  const history = chat([
    { turn: 'missing', model: 'gpt-6.2-sol', at: 5, counts: { total_tokens: 100 } },
    { turn: 'zero', model: 'gpt-6.2-sol', at: 7, counts: { input_tokens: 0, output_tokens: 0 } },
  ]);
  const prepared = prepareQuotaReport(history, until, 'codex', [], { provider: 'codex' });
  const missing = interactionDetail(history, prepared, 'codex', 'missing');
  const zero = interactionDetail(history, prepared, 'codex', 'zero');
  assert.deepEqual(missing.apiCost.missingReasons, ['missing-usage']);
  assert.equal(zero.apiCost.missingReasons, undefined);
  assert.equal(missing.maxContextTokens, null);
  assert.equal(missing.apiCost.usd, null);
  assert.equal(zero.maxContextTokens, 0);
  assert.equal(zero.apiCost.usd, 0);
  assert.equal(zero.apiCost.pricedRequests, 1);
  const period = analyticsSummary(history, until, 'codex', [], undefined, prepared, { desktopLean: true }).periods['30d'];
  const items = period.quotaHierarchy[0].directProjects[0].chats[0].items;
  assert.deepEqual(items.map(i => [i.reference, i.tokens, i.apiCost.usd, i.apiCost.pricedRequests]),
    [['zero', 0, 0, 1], ['missing', 100, null, 0]]);
});

test('los totales declarados se conservan sin inventar un desglose de lecturas incompletas o contradictorias', () => {
  const counts = [usage, { input_tokens: 99 }, { total_tokens: 40 },
    { ...usage, total_tokens: 25 }, { ...usage, reasoning_output_tokens: 21 }];
  const history = chat(counts.map((value, i) => ({ turn: String(i), model: 'gpt-6.2-sol', at: i + 5, counts: value })));
  const period = analyticsSummary(history, until).periods['24h'];
  assert.equal(period.tokenSamples, 4);
  assert.equal(period.tokensObserved, 305);
  assert.deepEqual(period.tokenComposition,
    { freshInput: 60, cacheRead: 30, cacheWrite: 10, output: 12, reasoning: 8, samples: 1 });
  assert.deepEqual(requestSummary(history, start, until).sameAccount.tokenComposition, period.tokenComposition);
});

test('los promedios aceptan ceros observados y excluyen reinicios, fluctuaciones y actividad compartida', () => {
  const observed = { minutes: 300, status: 'observed', deltaPp: 0 };
  assert.equal(pickQuotaDelta([observed], 300, 'codex'), 0);
  for (const change of [{ crossedReset: true }, { fluctuated: true }, { otherTurns: 1 }, { status: 'partial' },
    { status: 'shared' }, { deltaPp: null }, { deltaPp: -1 }]) {
    assert.equal(pickQuotaDelta([{ ...observed, ...change }], 300, 'codex'), null);
  }
  const unmeasured = [{ status: 'shared', deltaPp: 8 }, { status: 'unavailable' }, { status: 'observed', crossedReset: true, deltaPp: 5 }];
  assert.equal(summarizeQuotaWindow(21, unmeasured).deltaPp, null);
  assert.equal(summarizeQuotaWindow(21, [...unmeasured, observed]).measured, 1);
  assert.equal(summarizeQuotaWindow(21, [...unmeasured, observed]).deltaPp, 0);
});

const agOptions = { provider: 'antigravity', buckets: ['gemini', 'claude_gpt'].map(pool => ({ pool, minutes: 300 })) };

function agReadings() {
  return ['gemini', 'claude_gpt'].flatMap(pool =>
    [[1, 10], [15, pool === 'gemini' ? 12 : 10], [35, pool === 'gemini' ? 12 : 17]].map(([seconds, usedPercent]) => ({
      pool, minutes: 300, time: time(seconds), resetsAt: new Date(time(600)).toISOString(),
      scope: 'same', source: 'agy-cli', usedPercent,
    })));
}

test('Antigravity separa el modelo servido, las preguntas sin cuota, el contexto y las alertas por grupo', () => {
  const history = chat([
    { turn: 'g', model: 'Gemini 4 Neon', configured: 'Claude de prueba', at: 5 },
    { turn: 'c', model: 'Claude de prueba', configured: 'Gemini 4 Neon', at: 25,
      counts: { ...usage, input_tokens: 300_000 } },
    { turn: 'unknown', model: 'Sin identificar', at: 45 },
  ]);
  const live = agReadings();
  for (const readings of [live, []]) {
    const session = interactionSummary(history, start, until, readings, true, agOptions, undefined, { summariesOnly: true });
    const turnPools = Object.fromEntries(session.turns.map(t => [t.reference, t.quotaPools]));
    assert.deepEqual(turnPools, { g: ['gemini'], c: ['claude_gpt'], unknown: [] });
    const fullChat = interactionSummary(history, start, until, readings, true, agOptions);
    const sessionPools = Object.fromEntries(fullChat.sessionModelComparison.map(r => [r.model, r.pool]));
    assert.deepEqual(sessionPools, { 'Gemini 4 Neon': 'gemini', 'Claude de prueba': 'claude_gpt', 'Sin identificar': null });
    const { periods } = analyticsSummary(history, until, 'antigravity', readings, agOptions);
    const lean = analyticsSummary(history, until, 'antigravity', readings, agOptions, undefined, { desktopLean: true }).periods['30d'];
    assert.equal(lean.observedQuestions, periods['30d'].observedQuestions);
    assert.equal(lean.quotaAverages.usdPer1Pct5h, null);
    assert.deepEqual(lean.byModelEffort, periods['30d'].byModelEffort);
    assert.deepEqual(lean.quotaHierarchy, periods['30d'].quotaHierarchy);
    for (const period of Object.values(periods)) {
      assert.equal(period.quotaAverages.avg5hPerTurnPp, null);
      assert.equal(period.quotaAverages.avg5hPerSessionPp, null);
      assert.equal(period.quotaAverages.usdPer1Pct5h, null);
      for (const [pool, model, drop, bucket] of [['gemini', 'Gemini 4 Neon', 2, 0], ['claude_gpt', 'Claude de prueba', 7, 3]]) {
        for (const scope of [period, period.byProjectModelEffort.p]) {
          const data = scope.byPool[pool];
          assert.deepEqual(data.byModelEffort.map(row => row.model), [model]);
          assert.equal(data.observedQuestions, 1);
          assert.equal(data.quotaAverages.avg5hPerTurnPp, readings.length ? drop : null);
        }
        const group = period.byPool[pool];
        assert.equal(group.contextBuckets[bucket].avg5hDropPp, readings.length ? drop : null);
        assert.equal(group.contextBuckets.reduce((total, row) => total + row.prompts, 0), 1);
        assert.equal(group.wasteSummary.longContext.count, bucket === 3 ? 1 : 0);
        const weeks = period.quotaHierarchy.filter(w => w.pool === pool);
        const projects = weeks.flatMap(w => [...w.directProjects, ...w.blocks5h.flatMap(b => b.projects)]);
        assert.deepEqual(projects.flatMap(p => p.chats.flatMap(c => c.items.map(item => item.model))), [model]);
      }
    }
  }
});

test('un mismo prompt con llamadas de dos grupos conserva solo los pasos y tokens de cada grupo en sus vistas', () => {
  const history = chat([
    { turn: 'mixed', model: 'Gemini 4 Neon', at: 5 },
    { turn: 'mixed', model: 'gpt-6.2-sol', at: 5, counts: { input_tokens: 400, output_tokens: 10 } },
  ]);
  history.turns.get('mixed').skills = [
    { name: 'implementar', pool: 'gemini', time: time(5), origin: 'manual', evidence: 'read' },
  ];
  const readings = agReadings();
  const prepared = prepareQuotaReport(history, until, 'antigravity', readings, agOptions);
  const detail = interactionDetail(history, prepared, 'antigravity', 'mixed');
  const session = interactionSummary(history, start, until, readings, true, agOptions, prepared, { summariesOnly: true });
  const fullChat = interactionSummary(history, start, until, readings, true, agOptions, prepared);
  const period = analyticsSummary(history, until, 'antigravity', readings, agOptions, prepared).periods['24h'];
  assert.equal(detail.tokensObserved, 570);
  assert.equal(period.observedQuestions, 1);
  assert.equal(period.observedTurns, 1);
  assert.equal(period.topPrompts.length, 1);
  const [top] = period.topPrompts;
  assert.deepEqual([top.reference, top.steps, top.maxContextTokens], ['mixed', 2, 400]);
  assert.ok(period.apiCost.usd > 0);
  assert.equal(top.usd, Number(period.apiCost.usd.toFixed(4)));
  assert.equal(period.contextBuckets.reduce((sum, bucket) => sum + bucket.prompts, 0), 1);
  assert.equal(period.contextBuckets[0].avgSteps, 2);
  assert.equal(period.contextBuckets[0].avgCostUsd, top.usd);
  assert.deepEqual(period.byEffort.map(e => [e.prompts, e.steps, e.usd]), [[1, 2, top.usd]]);
  for (const [pool, model, tokens] of [['gemini', 'Gemini 4 Neon', 160], ['claude_gpt', 'gpt-6.2-sol', 410]]) {
    assert.equal(period.byPool[pool].contextBuckets[0].avgSteps, 1);
    for (const turn of [detail, session.turns[0]]) {
      const part = turn.byPool[pool];
      assert.deepEqual(part.configuredModels, [model]);
      assert.equal(part.observedRequests, 1);
      assert.equal(part.tokensObserved, tokens);
      assert.deepEqual(part.quota.map(q => q.pool), [pool]);
    }
    assert.deepEqual(detail.byPool[pool].requests.map(r => r.model), [model]);
    const week = period.quotaHierarchy.find(w => w.pool === pool);
    const item = week.blocks5h[0].projects[0].chats[0].items[0];
    assert.deepEqual([item.steps, item.tokens, item.model], [1, tokens, model]);
    assert.deepEqual(item.skills?.map(s => s.name), pool === 'gemini' ? ['implementar'] : undefined);
    assert.deepEqual(item.apiCost, { usd: detail.byPool[pool].apiCost.usd, pricedRequests: 1, totalRequests: 1,
      breakdown: detail.byPool[pool].apiCost.breakdown });
    assert.equal(item.tokenSamples, 1);
    const row = period.byPool[pool].byModelEffort[0];
    assert.deepEqual([row.requests, row.tokens, row.avgStepsPerTurn], [1, tokens, 1]);
    assert.equal(row.measured5hTurns, 0);
    assert.equal(fullChat.sessionModelComparison.find(row => row.pool === pool).avgStepsPerTurn, 1);
  }
});

test('un tramo con dos semanas no convierte la lectura ausente o compartida en una baja cero', () => {
  const reference = 'q';
  const prompts = new Map([[reference, { reference, session: 'chat', time: time(5), pool: 'codex' }]]);
  const missing = { reference, status: 'shared', deltaPp: null };
  const observed = { reference, status: 'observed', deltaPp: 0 };
  const window = { minutes: 300, start, end: until, time: until, pool: 'codex', usedPct: 12,
    records: [missing], weekly: [
      { time: time(6), usedPct: 42, records: [missing] },
      { time: time(600), usedPct: 1, records: [observed] },
    ] };
  const { quotaHierarchy } = quotaExplorer([window], prompts, start, until);
  const block = quotaHierarchy[0].blocks5h[0];
  assert.equal(block.attributedDropPp, null);
  const row = block.projects[0].chats[0].items[0];
  assert.equal(row.dropWeek, null);
  assert.deepEqual(row.weekDrops.map(w => [w.status, w.deltaPp]), [['shared', null], ['observed', 0]]);
});

test('si una llamada no tiene grupo, el turno conserva la parte conocida sin adjudicarle cuota', () => {
  const history = chat([
    { turn: 'partial', model: 'Gemini 4 Neon', at: 5 },
    { turn: 'partial', model: 'Sin identificar', at: 5 },
  ]);
  const session = interactionSummary(history, start, until, agReadings(), true, agOptions);
  const turn = session.turns[0];
  assert.deepEqual(turn.quotaPools, ['gemini']);
  assert.equal(turn.byPool.gemini.observedRequests, 1);
  assert.equal(turn.byPool.gemini.tokensObserved, 160);
  assert.deepEqual(turn.byPool.gemini.quota, []);
  assert.equal(session.sessionModelComparison.find(row => row.pool === 'gemini').measured5hTurns, 0);
});
