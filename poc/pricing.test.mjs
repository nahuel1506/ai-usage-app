import test from 'node:test';
import assert from 'node:assert/strict';
import { aggregateCosts, applyExternalPricing, priceRequest, resolveTariff } from './analytics/pricing.mjs';
import { mkdtemp, mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { loadAppConfig } from './shared/config.mjs';
import { parseExternalPricingJson, syncPricingCache } from './analytics/pricing-sync.mjs';
import { analyticsSummary, interactionSummary } from './analytics/report.mjs';
import { runBenchmarkValueCli } from './analytics/benchmark-value.mjs';
import { createMonitorLifecycle, createPricingSyncController } from './shared/collector-runtime.mjs';
import { pricingCatalogStatus } from './analytics/pricing.mjs';
import { PassThrough, Readable } from 'node:stream';

test('preserva el redondeo decimal exacto de cada llamada, incluso a medio microdólar', () => {
  const fixed = value => Number(value.toFixed(6));
  for (const [provider, model] of [['antigravity', 'Gemini 4 Neon'], ['codex', 'gpt-6.3-astra'],
    ['claude', 'claude-opus-4-6']]) {
    for (let i = 1; i < 2000; i++) {
      const price = priceRequest({ input_tokens: i * 3, cached_input_tokens: i, output_tokens: i * 7 },
        model, { provider, at: Date.UTC(2026, 11, 28) });
      const rates = price.ratesPerMillion;
      const input = price.freshInputTokens * rates.input / 1e6;
      const cache = i * rates.cacheRead / 1e6;
      const output = i * 7 * rates.output / 1e6;
      assert.equal(price.usd, fixed(input + cache + output));
      assert.equal(price.breakdown.inputUsd, fixed(input));
      assert.equal(price.breakdown.cacheReadUsd, fixed(cache));
      assert.equal(price.breakdown.outputUsd, fixed(output));
      assert.equal(price.cacheSavingsUsd, fixed(i * rates.input / 1e6 - cache));
    }
  }
});

test('calcula costo de Gemini 4 Neon con entrada exclusiva de caché y salida inclusiva de razonamiento', () => {
  const result = priceRequest({
    input_tokens: 100_000,
    cached_input_tokens: 1_000_000,
    output_tokens: 10_000,
    reasoning_output_tokens: 4_000,
  }, 'Gemini 4 Neon', { provider: 'antigravity', at: Date.UTC(2026, 10, 24) });

  assert.equal(result.available, true);
  assert.equal(result.sku, 'gemini-4-neon');
  assert.equal(result.tier, 'standard');
  assert.equal(result.contextTokens, 1_100_000);
  // 0.1M * $3.00 ($0.30) + 1.0M * $0.15 ($0.15) + 0.01M * $15.00 ($0.15) = $0.60
  assert.equal(result.breakdown.inputUsd, 0.3);
  assert.equal(result.breakdown.cacheReadUsd, 0.15);
  assert.equal(result.breakdown.outputUsd, 0.15);
  assert.equal(result.usd, 0.6);
});

test('aplica tarifa por fecha vigente en Gemini 4 Argon (intro nov 2026 vs estándar dic 2026)', () => {
  const nov = resolveTariff('Gemini 4 Argon', Date.UTC(2026, 10, 24));
  const dec = resolveTariff('Gemini 4 Argon', Date.UTC(2026, 11, 2));
  assert.equal(nov.standard.input, 2.0);
  assert.equal(nov.standard.output, 10.0);
  assert.equal(dec.standard.input, 4.0);
  assert.equal(dec.standard.output, 20.0);
});

test('aplica multiplicador de contexto largo (>272k) en OpenAI GPT-6.2 Sol con entrada inclusiva de caché', () => {
  const shortCtx = priceRequest({
    input_tokens: 200_000,
    cached_input_tokens: 150_000,
    output_tokens: 10_000,
  }, 'gpt-6.2-sol', { provider: 'codex' });

  // Fresh input = 50k * $2/M = $0.10; Cache = 150k * $0.10/M = $0.015; Output = 10k * $10/M = $0.10 => $0.215
  assert.equal(shortCtx.tier, 'standard');
  assert.equal(shortCtx.breakdown.inputUsd, 0.1);
  assert.equal(shortCtx.breakdown.cacheReadUsd, 0.015);
  assert.equal(shortCtx.breakdown.outputUsd, 0.1);
  assert.equal(shortCtx.usd, 0.215);

  const longCtx = priceRequest({
    input_tokens: 300_000,
    cached_input_tokens: 200_000,
    output_tokens: 10_000,
  }, 'gpt-6.2-sol', { provider: 'codex' });

  // >272k: Fresh = 100k * $4/M = $0.40; Cache = 200k * $0.20/M = $0.04; Output = 10k * $15/M = $0.15 => $0.59
  assert.equal(longCtx.tier, 'long-context');
  assert.equal(longCtx.tierThreshold, 272_000);
  assert.equal(longCtx.breakdown.inputUsd, 0.4);
  assert.equal(longCtx.breakdown.cacheReadUsd, 0.04);
  assert.equal(longCtx.breakdown.outputUsd, 0.15);
  assert.equal(longCtx.usd, 0.59);

  const agg = aggregateCosts([shortCtx, longCtx]);
  assert.equal(agg.pricedRequests, 2);
  assert.equal(agg.longContextRequests, 1);
  assert.equal(agg.maxContextTokens, 300_000);
  assert.equal(agg.usd, 0.805);
});

test('modelo sin tarifa publicada queda indisponible sin inventar costo', () => {
  const unknown = priceRequest({ input_tokens: 1000, output_tokens: 500 }, 'MODEL_M999', { provider: 'antigravity' });
  assert.equal(unknown.available, false);
  assert.equal(unknown.reason, 'unpriced-model');
});

test('parsea y aplica catálogo externo sincronizado (incluye tramo >200k y descarta valores inválidos)', () => {
  const parsed = parseExternalPricingJson({
    'openai/gpt-9-future': {
      litellm_provider: 'openai',
      input_cost_per_token: 0.000003,
      output_cost_per_token: 0.000015,
      cache_read_input_token_cost: 0.0000003,
      input_cost_per_token_above_200k_tokens: 0.000006,
      output_cost_per_token_above_200k_tokens: 0.0000225,
    },
    'invalid-model': {
      litellm_provider: 'openai',
      input_cost_per_token: -5,
      output_cost_per_token: 0.00001,
    },
  });
  assert.ok(parsed['gpt-9-future']);
  assert.equal(parsed['invalid-model'], undefined);
  assert.equal(parsed['gpt-9-future'].standard.input, 3);
  assert.equal(parsed['gpt-9-future'].longContext.threshold, 200_000);
  assert.equal(parsed['gpt-9-future'].longContext.input, 6);

  applyExternalPricing({ updatedAt: '2026-11-24T05:00:00Z', models: parsed });
  const r = priceRequest({ input_tokens: 250_000, output_tokens: 10_000 }, 'gpt-9-future', { provider: 'codex' });
  assert.equal(r.available, true);
  assert.equal(r.tier, 'long-context');
  assert.equal(r.usd, 1.725);
});

test('el modelo nuevo conserva su versión al enlazar la tarifa del catálogo externo', () => {
  const entry = { sku: 'claude-sample-9-2', standard: { input: 5, output: 15 } };
  assert.equal(resolveTariff('Claude Sample 9.2'), null);
  try {
    applyExternalPricing({ models: { [entry.sku]: entry, 'claude-sample-9-3': {
      standard: { input: -1, output: 12 } } } });
    for (const name of ['Claude Sample 9.2', 'claude-sample-9.2-high', 'claude-sample-9-2-20261201']) {
      assert.equal(resolveTariff(name)?.sku, entry.sku);
    }
    for (const name of ['Claude Sample 9', 'Claude Sample 9.3', 'Claude Sample 9.20', 'Claude Sample 9.2 Preview']) {
      assert.equal(resolveTariff(name), null);
    }
    const missing = priceRequest({input_tokens: 2, cached_input_tokens: 1, output_tokens: 1}, 'Claude Sample 9.2');
    assert.equal(missing.reason, 'incomplete-pricing');
    assert.deepEqual(aggregateCosts([missing]).missingReasons, ['incomplete-pricing']);
  } finally { applyExternalPricing({ models: {} }); }
});

test('analyticsSummary agrupa 24h, 7d y 30d con ahorro de caché, modelos, proyectos y series', () => {
  const now = Date.UTC(2026, 10, 24, 15, 0, 0);
  const history = {
    projects: [{ reference: 'p1', name: 'Proyecto Alpha' }],
    sessionCatalog: [{ reference: 's1', projectReference: 'p1' }],
    turns: new Map([
      ['t1', { key: 't1', session: 's1', models: ['Gemini 4 Neon'] }],
      ['t2', { key: 't2', session: 's1', models: ['Gemini 4 Argon'] }],
      ['t3', { key: 't3', session: 's1', models: ['Gemini 4 Hydrogen'] }],
    ]),
    requests: new Map([
      ['r1', { turn: 't1', time: now - 3600_000, scope: 'same', model: 'Gemini 4 Neon', usage: { input_tokens: 100_000, cached_input_tokens: 900_000, output_tokens: 10_000, reasoning_output_tokens: 4_000 } }],
      ['r2', { turn: 't2', time: now - 3 * 86_400_000, scope: 'same', model: 'Gemini 4 Argon', usage: { input_tokens: 200_000, cached_input_tokens: 0, output_tokens: 20_000 } }],
      ['r3', { turn: 't3', time: now - 15 * 86_400_000, scope: 'same', model: 'Gemini 4 Hydrogen', usage: { input_tokens: 500_000, cached_input_tokens: 0, output_tokens: 50_000 } }],
    ]),
  };

  const result = analyticsSummary(history, now, 'antigravity');
  assert.equal(result.periods['24h'].observedRequests, 1);
  assert.equal(result.periods['7d'].observedRequests, 2);
  assert.equal(result.periods['30d'].observedRequests, 3);
  assert.equal(result.periods['24h'].series.length, 24);
  assert.equal(result.periods['7d'].series.length, 7);
  assert.equal(result.periods['30d'].series.length, 30);
  assert.equal(result.periods['24h'].apiCost.cacheHitRatePct, 90);
  assert.ok(result.periods['24h'].apiCost.cacheSavingsUsd > 2.5);
  assert.equal(result.periods['24h'].reasoningPct, 40);
  assert.equal(result.periods['30d'].byModel.length, 3);
  assert.equal(result.periods['30d'].byProject[0].project, 'Proyecto Alpha');
});

test('desglosa gasto por modelo×esfuerzo, promedios de cuota por turno/sesión y comparativa en la misma sesión', () => {
  const t0 = Date.UTC(2026, 10, 24, 14, 0, 0);
  const reset5h = new Date(t0 + 5 * 3600_000).toISOString();
  const resetW = new Date(t0 + 7 * 86_400_000).toISOString();
  const history = {
    projects: [{ reference: 'p1', name: 'Proyecto Alpha' }],
    sessionCatalog: [{ reference: 's1', projectReference: 'p1' }],
    selectedSession: 's1',
    snapshots: [],
    turns: new Map([
      ['t1', { key: 't1', session: 's1', scope: 'same', composer: true, started: t0 + 10_000, ended: t0 + 20_000, first: t0 + 10_000, last: t0 + 20_000, models: ['Gemini 4 Neon'], efforts: ['medium'] }],
      ['t2', { key: 't2', session: 's1', scope: 'same', composer: true, started: t0 + 60_000, ended: t0 + 70_000, first: t0 + 60_000, last: t0 + 70_000, models: ['Gemini 4 Neon'], efforts: ['high'] }],
    ]),
    requests: new Map([
      ['r1', { turn: 't1', time: t0 + 15_000, scope: 'same', model: 'Gemini 4 Neon', effort: 'medium', usage: { input_tokens: 100_000, cached_input_tokens: 0, output_tokens: 10_000, reasoning_output_tokens: 2_000 } }],
      ['r2', { turn: 't2', time: t0 + 65_000, scope: 'same', model: 'Gemini 4 Neon', effort: 'high', usage: { input_tokens: 100_000, cached_input_tokens: 0, output_tokens: 40_000, reasoning_output_tokens: 30_000 } }],
    ]),
  };
  const live = [
    { pool: 'gemini', minutes: 300, usedPercent: 10, resetsAt: reset5h, time: t0, scope: 'same', plan: 'Antigravity', source: 'agy-cli' },
    { pool: 'gemini', minutes: 300, usedPercent: 11, resetsAt: reset5h, time: t0 + 30_000, scope: 'same', plan: 'Antigravity', source: 'agy-cli' },
    { pool: 'gemini', minutes: 300, usedPercent: 14, resetsAt: reset5h, time: t0 + 80_000, scope: 'same', plan: 'Antigravity', source: 'agy-cli' },
    { pool: 'gemini', minutes: 10080, usedPercent: 5, resetsAt: resetW, time: t0, scope: 'same', plan: 'Antigravity', source: 'agy-cli' },
    { pool: 'gemini', minutes: 10080, usedPercent: 5.5, resetsAt: resetW, time: t0 + 30_000, scope: 'same', plan: 'Antigravity', source: 'agy-cli' },
    { pool: 'gemini', minutes: 10080, usedPercent: 7, resetsAt: resetW, time: t0 + 80_000, scope: 'same', plan: 'Antigravity', source: 'agy-cli' },
  ];
  const buckets = [{ pool: 'gemini', minutes: 300 }, { pool: 'gemini', minutes: 10080 }];
  const analytics = analyticsSummary(history, t0 + 90_000, 'antigravity', live, { buckets });
  const p24 = analytics.periods['24h'];

  assert.equal(p24.byModel.length, 1);
  assert.equal(p24.byModel[0].efforts.length, 2);
  const high = p24.byModel[0].efforts.find(e => e.effort === 'high');
  const med = p24.byModel[0].efforts.find(e => e.effort === 'medium');
  assert.equal(high.avg5hDropPp, 3);
  assert.equal(med.avg5hDropPp, 1);
  assert.equal(p24.quotaAverages.avg5hPerTurnPp, 2);
  assert.equal(p24.quotaAverages.avg5hPerSessionPp, 4);
  assert.equal(p24.quotaAverages.avgWeekPerSessionPp, 2);

  const inter = interactionSummary(history, t0, t0 + 90_000, live, true, { buckets });
  assert.equal(inter.sessionModelComparison.length, 2);
  assert.equal(inter.sessionModelComparison[0].effort, 'high');

  // Verify new actionable metrics: topPrompts, contextBuckets, byEffort, topChats
  assert.equal(p24.topPrompts.length, 2);
  assert.equal(p24.topPrompts[0].effort, 'high');
  assert.equal(p24.contextBuckets.length, 4);
  assert.equal(p24.contextBuckets[1].prompts, 2); // 100k tokens -> 50k-150k bucket
  assert.equal(p24.byEffort.length, 2);
  assert.ok(p24.byEffort.find(e => e.effort === 'high').multiplier > 1);
  assert.equal(p24.topChats.length, 1);
  assert.equal(p24.topChats[0].prompts, 2);
  // Empirical calibration: total USD of t1+t2 divided by 4% total observed 5h drop
  assert.equal(p24.quotaAverages.calibrated5hTurns, 2);
  assert.ok(p24.quotaAverages.usdPer1Pct5h > 0);
  assert.equal(p24.quotaAverages.activeDays, 1);
});


test('la equivalencia de un benchmark usa un rango si el contexto por llamada no se conoce', async () => {
  const { priceBenchmarkTokens } = await import('./benchmark-value.mjs');
  const tokens = { Input: 400_000, CacheRead: 300_000, Output: 10_000 };
  const model = 'GPT-6.2-Sol';
  const at = Date.UTC(2026, 11, 5);
  assert.deepEqual(priceBenchmarkTokens(tokens, model, 'Codex', 4, at), { low: 0.33, high: 0.61 });
  assert.deepEqual(priceBenchmarkTokens(tokens, model, 'Codex', 1, at), { low: 0.61, high: 0.61 });
  assert.equal(priceBenchmarkTokens({ Input: 400_000, Output: 10_000 }, model, 'Codex', 4, at), null);
  assert.equal(priceBenchmarkTokens({ ...tokens, CacheRead: 500_000 }, model, 'Codex', 4, at), null);
  assert.equal(priceBenchmarkTokens(tokens, 'gpt-6.9-unknown', 'Codex', 4, at), null);
});

test('la equivalencia por cuota requiere tres pares aislados de la misma ventana e incluye ceros observados sin sesgo', async () => {
  const { estimateBenchmarkValue } = await import('./benchmark-value.mjs');
  const sample = (rate, drop, status, elapsedMs = 60000) => ({
    usd: { low: rate, high: rate * 2 }, durationMs: elapsedMs,
    hours: { Status: status, Drop: drop }, week: { Status: 'observed', Drop: drop === null ? null : drop / 10 },
  });
  const attempts = [
    sample(1, 5, 'observed'), sample(2, 7, 'observed'), sample(3, 8, 'observed'),
    sample(4, 30, 'shared'), sample(5, 40, 'discontinuity'), sample(6, 0, 'observed'),
    sample(7, null, 'observed'), sample(8, -1, 'observed'),
  ];
  const value = estimateBenchmarkValue(attempts);
  // Los 4 pares observados (5+7+8+0 = 20 %) suman $1+$2+$3+$6 = $12 -> $60-$120 por 100 % (sin sesgo por omitir el 0 % observado)
  assert.deepEqual(value.block, { low: 60, high: 120, samples: 4, attempts: 20 });
  assert.equal(value.week.samples, 6);
  assert.equal(estimateBenchmarkValue(attempts.slice(0, 2)).block.low, null);
  assert.equal(estimateBenchmarkValue([sample(1, 0, 'observed'), sample(2, 0, 'observed'), sample(3, 0, 'observed')]).block.low, null);
  assert.equal(estimateBenchmarkValue([sample(1, 5, 'observed', 5 * 3600000 + 1)]).block.samples, 0);
});

test('Astra 6.3 y 6.2 usan el precio de cada solicitud y el mismo umbral en Chats y Benchmarks', async () => {
  const { priceBenchmarkTokens } = await import('./analytics/benchmark-value.mjs');
  const at = Date.UTC(2026, 11, 15);
  const usage = { input_tokens: 100_000, cached_input_tokens: 90_000, output_tokens: 1_000 };
  assert.equal(priceRequest(usage, 'gpt-6-astra').usd, 0.24);
  for (const model of ['gpt-6.3-astra', 'GPT-6.3 Astra', 'gpt-6.2-astra']) {
    assert.equal(priceRequest(usage, model).usd, 0.156);
    assert.deepEqual(priceBenchmarkTokens({ Input: 100000, CacheRead: 90000, Output: 1000 }, model, 'Codex', 1, at),
      { low: 0.156, high: 0.156 });
    assert.equal(priceRequest({ ...usage, input_tokens: 272000 }, model).tier, 'standard');
    const long = priceRequest({ ...usage, input_tokens: 272001 }, model);
    assert.equal(long.tier, 'long-context');
    assert.equal(long.usd, 3.044016);
    assert.equal(aggregateCosts(Array(4).fill(priceRequest(usage, model))).usd, 0.624);
  }
  assert.equal(resolveTariff('gpt-6.3-astra').sku, 'gpt-6.3-astra');
  assert.equal(resolveTariff('gpt-6-sol').standard.cacheRead, 0.2);
  assert.equal(resolveTariff('gpt-6.1-sol').standard.cacheRead, 0.1);
  assert.equal(resolveTariff('gpt-5.6-sol').standard.output, 30);
  const history = {
    selectedSession: 'c', sessionCatalog: [{ reference: 'c' }],
    turns: new Map([['p', { key: 'p', session: 'c', scope: 'same', composer: true, started: at, first: at, last: at }]]),
    requests: new Map([['r', { model: 'gpt-6.3-astra', turn: 'p', scope: 'same', time: at, usage }]]),
  };
  const chat = interactionSummary(history, at - 1, at + 1, [], true);
  const month = analyticsSummary(history, at + 1, 'codex', [], undefined, undefined, { desktopLean: true }).periods['30d'];
  assert.equal(chat.turns[0].apiCost.usd, 0.156);
  assert.equal(month.apiCost.usd, 0.156);
  assert.equal(month.quotaHierarchy[0].directProjects[0].chats[0].items[0].apiCost.usd, 0.156);
});

test('variantes sin precio no heredan el precio base y el catálogo externo no inventa descuentos', t => {
  for (const name of ['gpt-6.99-astra', 'gpt-6.7-sol', 'gpt-5.4-unknown', 'gpt-5.9', 'Claude Opus 4.9', 'Gemini 4 NeonPlus'])
    assert.equal(resolveTariff(name), null, name);
  const models = parseExternalPricingJson(Object.fromEntries(['gpt-6.99-astra','gpt-6.3-astra'].map(key =>
    [key, { input_cost_per_token: 0.000003, output_cost_per_token: 0.000015 }])));
  t.after(() => applyExternalPricing({ models: {} }));
  applyExternalPricing({ models });
  assert.equal(resolveTariff('gpt-6.3-astra').longContext.threshold, 272000);
  assert.equal(resolveTariff('gpt-6.99-astra').standard.input, 3);
  const usage = { input_tokens: 1000, output_tokens: 0 };
  assert.equal(priceRequest(usage, 'gpt-6.99-astra').usd, 0.003);
  assert.equal(priceRequest({ ...usage, cached_input_tokens: 500 }, 'gpt-6.99-astra').available, false);
});

test('Claude y Antigravity respetan el precio de cada versión y los umbrales incluyen la caché', () => {
  for (const provider of ['claude', 'antigravity']) {
    const call = (name, fresh) => priceRequest({ input_tokens: fresh, cached_input_tokens: 100000, output_tokens: 0 }, name, { provider });
    assert.equal(call('Claude Haiku 5.5', 0).usd, 0.001);
    assert.equal(call('Claude Haiku 5.5', 2).usd, 0.005001);
    assert.equal(call('Claude Fable 5.2', 0).usd, 0.02);
    assert.equal(call('Claude Mythos 5.1', 0).usd, 0.025);
    assert.equal(call('claude-opus-4-6', 200000).usd, 1.05);
    assert.equal(call('claude-sonnet-4-6', 200000).usd, 0.63);
  }
  assert.equal(resolveTariff('Gemini 4 Neon (High)').standard.cacheRead, 0.15);
  assert.equal(resolveTariff('Gemini 4 Hydrogen').standard.input, 1.5);
  assert.equal(resolveTariff('gemini-3.1-pro-preview').longContext.output, 18);
  assert.equal(resolveTariff('gemini-2.5-pro').standard.input, 1.25);
});

test('Opus 5.6 usa su propia tarifa desde el lanzamiento, con ambas duraciones de caché', () => {
  const at = Date.UTC(2026, 11, 21);
  const id = 'claude-opus-5-6';
  assert.equal(resolveTariff(id, at - 1), null);
  assert.equal(resolveTariff('Claude Opus 5.5', at)?.sku, 'claude-opus-5-5');
  assert.equal(resolveTariff('Claude Opus 5.7', at), null);
  for (const name of [id, 'Claude Opus 5.6 (High)', 'claude-opus-5-6[1m]']) {
    const price = priceRequest({
      input_tokens: 100_000, cached_input_tokens: 700_000, output_tokens: 10_000,
      cache_write_input_tokens: 100_000, cache_write_1h_input_tokens: 20_000,
    }, name, { provider: 'claude', at });
    assert.equal(price.available, true, name);
    assert.equal(price.sku, id);
    assert.equal(price.tier, 'standard');
    assert.deepEqual(price.ratesPerMillion, { input: 4, cacheRead: 0.2, cacheWrite: 5, cacheWrite1h: 8, output: 20 });
    assert.deepEqual(price.breakdown, { inputUsd: 0.4, cacheReadUsd: 0.14, cacheWriteUsd: 0.56, outputUsd: 0.2 });
    assert.equal(price.usd, 1.3);
  }
});

test('Configuración y Chats incluyen Opus 5.6 en la cobertura de Claude Code sin lecturas de cuota', () => {
  const at = Date.UTC(2026, 11, 26);
  const models = ['claude-opus-5-5', 'claude-fable-5-2', 'claude-opus-5-6'];
  const usage = { input_tokens: 1_000, output_tokens: 100 };
  const history = {
    selectedSession: 's', sessionCatalog: [{ reference: 's' }],
    turns: new Map([['p', { key: 'p', session: 's', scope: 'same', composer: true, started: at, first: at, last: at + 2 }]]),
    requests: new Map(models.map((model, i) => [i, { turn: 'p', time: at + i, scope: 'same', model, usage }])),
  };
  const options = { provider: 'claude' };
  const summary = analyticsSummary(history, at + 3, 'claude', [], options, undefined, { desktopLean: true });
  const month = summary.periods['30d'];
  const chat = interactionSummary(history, at - 1, at + 3, [], true, options);
  assert.deepEqual(summary.quotaCalibration, []);
  for (const cost of [month.apiCost, chat.turns[0].apiCost]) {
    assert.equal(cost.totalRequests, 3);
    assert.equal(cost.pricedRequests, 3);
    assert.equal(cost.usd, 0.024);
  }
  const opus = month.byModelEffort.find(row => row.model === 'claude-opus-5-6');
  assert.equal(opus.tokenSamples, 1);
  assert.equal(opus.pricedRequests, 1);
  assert.equal(opus.usd, 0.006);
});

test('aplica la tarifa oficial de GPT-6.2 Astra con su propio tramo de contexto', () => {
  const tariff = resolveTariff('GPT-6.2-Astra', Date.UTC(2026, 11, 5));
  assert.equal(tariff.sku, 'gpt-6.2-astra');
  assert.deepEqual(tariff.standard, { input: 8, cacheRead: 0.4, cacheWrite: 10, output: 40 });
  assert.deepEqual(tariff.longContext, { threshold: 272_000, input: 16, cacheRead: 0.8, cacheWrite: 20, output: 60 });
});

test('resuelve tarifas para nombres visibles con espacios, guiones y variantes orchestrator de todos los modelos', () => {
  const cases = [
    ['GPT-6.1 Terra', 'gpt-6.1-terra'],
    ['gpt-6.1-terra', 'gpt-6.1-terra'],
    ['GPT-6.2 Sol', 'gpt-6.2-sol'],
    ['GPT-6.2-Sol', 'gpt-6.2-sol'],
    ['GPT-6.2 Astra', 'gpt-6.2-astra'],
    ['GPT-6-Astra', 'gpt-6-astra'],
    ['GPT-6 Luna', 'gpt-6-luna'],
    ['GPT-5.6 Luna', 'gpt-5.6-luna'],
    ['GPT-5.3 Codex', 'gpt-5.3-codex'],
    ['gemini-pro-orchestrator-neon', 'gemini-4-neon'],
    ['Orchestrator (Neon)', 'gemini-4-neon'],
    ['gemini-pro-orchestrator', 'gemini-4-carbon'],
    ['Orchestrator (Carbon)', 'gemini-4-carbon'],
    ['gemini-pro-orchestrator-argon', 'gemini-4-argon'],
    ['Orchestrator (Argon)', 'gemini-4-argon'],
    ['Claude Opus 5.5', 'claude-opus-5-5'],
    ['claude-opus-5-5', 'claude-opus-5-5'],
    ['Claude Sonnet 5.5', 'claude-sonnet-5-5'],
  ];
  for (const [name, expectedSku] of cases) {
    const tariff = resolveTariff(name, Date.UTC(2026, 11, 5));
    assert.ok(tariff, `Falta tarifa para ${name}`);
    assert.equal(tariff.sku, expectedSku, `SKU inesperado para ${name}`);
  }
});

test('estimateBenchmarkValue expone estimación preliminar con 1-2 lecturas y mantiene el umbral estricto de 3', async () => {
  const { estimateBenchmarkValue } = await import('./benchmark-value.mjs');
  const single = estimateBenchmarkValue([{
    usd: { low: 0.5, high: 0.8 },
    durationMs: 120_000,
    hours: { Status: 'observed', Drop: 10 },
    week: { Status: 'observed', Drop: 1 },
  }]);
  assert.equal(single.block.low, null);
  assert.equal(single.block.samples, 1);
  assert.equal(single.blockEstimate.low, 5);
  assert.equal(single.blockEstimate.high, 8);
  assert.equal(single.blockEstimate.perPctLow, 0.05);
  assert.equal(single.blockEstimate.attempts, 10);
  assert.equal(single.weekEstimate.low, 50);
  assert.equal(single.weekEstimate.high, 80);
});

test('analyticsSummary detecta alertas de desperdicio (cache-bust, long-context y tool-loop)', () => {
  const now = Date.UTC(2026, 11, 6, 15, 0, 0);
  const requests = new Map();
  // Turn 1: 16 steps + >280k context + low cache (<50%) -> triggers all 3 waste flags
  for (let i = 0; i < 16; i++) {
    requests.set(`r-w-${i}`, {
      turn: 't-waste',
      time: now - (20 - i) * 1000,
      model: 'gpt-6.2-sol',
      effort: 'high',
      scope: 'same',
      usage: { input_tokens: 280_000, cached_input_tokens: 40_000, output_tokens: 500 },
    });
  }
  // Turn 2: healthy 2-step turn with 95% cache hit
  for (let i = 0; i < 2; i++) {
    requests.set(`r-ok-${i}`, {
      turn: 't-ok',
      time: now - 3000 + i * 500,
      model: 'gpt-6.2-sol',
      effort: 'medium',
      scope: 'same',
      usage: { input_tokens: 100_000, cached_input_tokens: 95_000, output_tokens: 400 },
    });
  }
  const history = {
    requests,
    turns: new Map([
      ['t-waste', {
        key: 't-waste', session: 's-1', scope: 'same', composer: true,
        started: now - 25_000, ended: now - 4_000, first: now - 25_000, last: now - 4_000,
        models: ['gpt-6.2-sol'], efforts: ['high'],
        messages: new Map([['m1', { time: now - 25_000, preview: 'Refactor gigante' }]]),
      }],
      ['t-ok', {
        key: 't-ok', session: 's-2', scope: 'same', composer: true,
        started: now - 3_000, ended: now - 2_000, first: now - 3_000, last: now - 2_000,
        models: ['gpt-6.2-sol'], efforts: ['medium'],
        messages: new Map([['m2', { time: now - 3_000, preview: 'Fix puntual' }]]),
      }],
    ]),
    sessionCatalog: [
      { reference: 's-1', title: 'Chat pesado', projectReference: 'p1' },
      { reference: 's-2', title: 'Chat limpio', projectReference: 'p1' },
    ],
    projects: [{ reference: 'p1', name: 'QuotaLab' }],
  };
  const summary = analyticsSummary(history, now, 'codex', [], { provider: 'codex' });
  const waste = summary.periods['24h'].wasteSummary;
  assert.equal(waste.longContextThreshold, 272_000);
  assert.equal(waste.cacheBust.count, 1);
  assert.equal(waste.longContext.count, 1);
  assert.equal(waste.toolLoop.count, 1);
  assert.equal(waste.cacheBust.topExamples[0].title, 'Chat pesado');
});

test('el chat conserva su historial completo y un modelo heredado solo se usa al estimar el prompt', () => {
  const now = Date.UTC(2026, 11, 6);
  const old = now - 40 * 86_400_000;
  const turn = (key, time, extra) => ({ key, session: 's', scope: 'same', composer: true,
    started: time - 1, first: time, last: time, ended: time, models: ['gpt-6.2-sol'], ...extra });
  const call = (turn, time) => ({ turn, time, scope: 'same', usage: { input_tokens: 1000, output_tokens: 40 } });
  const history = {
    selectedSession: 's', sessionCatalog: [{ reference: 's' }], snapshots: [],
    turns: new Map([
      ['old', turn('old', old, { efforts: ['low'] })],
      ['root', turn('root', now, { family: 'f', efforts: ['high'] })],
      ['child', turn('child', now, { family: 'f', models: [], child: true, composer: false })],
    ]),
    requests: new Map([['old', call('old', old)], ['root', call('root', now)], ['child', call('child', now)]]),
  };
  const chat = interactionSummary(history, old - 1, now, [], true);
  const prompt = chat.turns.find(row => row.reference === 'root');
  assert.equal(prompt.childRequests, 1);
  assert.equal(prompt.apiCost.pricedRequests, 2);
  assert.equal(chat.sessionModelComparison.find(row => row.effort === 'low').requests, 1);
  assert.equal(chat.sessionModelComparison.find(row => row.model === 'Sin identificar').pricedRequests, 0);
  for (const month of [chat.sessionPeriods['30d'], analyticsSummary(history, now).periods['30d']]) {
    assert.equal(month.observedRequests, 2);
    assert.equal(month.apiCost.pricedRequests, 1);
  }
});

test('las ventanas en una pasada coinciden con cortes independientes de 24 horas, 7 y 30 días', async () => {
  const { buildPeriodRollups } = await import('./analytics/cost-analytics.mjs');
  const now = Date.UTC(2026, 11, 6, 18, 0, 0);
  const requests = [
    { turn: 't1', time: now - 2 * 3_600_000, model: 'gpt-6.2-sol', effort: 'high', scope: 'same', usage: { input_tokens: 80_000, cached_input_tokens: 60_000, output_tokens: 1_200, reasoning_output_tokens: 400 } },
    { turn: 't2', time: now - 3 * 86_400_000, model: 'gpt-6.1-terra', effort: 'medium', scope: 'same', usage: { input_tokens: 120_000, cached_input_tokens: 100_000, output_tokens: 900 } },
    { turn: 't3', time: now - 15 * 86_400_000, model: 'gpt-6.2-sol', effort: 'low', scope: 'same', usage: { input_tokens: 45_000, cached_input_tokens: 20_000, output_tokens: 500 } },
    { turn: 't4', time: now - 40 * 86_400_000, model: 'gpt-6.2-sol', effort: 'low', scope: 'same', usage: { input_tokens: 30_000, cached_input_tokens: 0, output_tokens: 300 } },
  ];
  const history = {
    turns: new Map([
      ['t1', { key: 't1', session: 's1', scope: 'same', composer: true, started: now - 2 * 3_600_000, models: ['gpt-6.2-sol'], efforts: ['high'], messages: new Map([['m1', { time: now - 2 * 3_600_000, preview: 'Hoy' }]]) }],
      ['t2', { key: 't2', session: 's2', scope: 'same', composer: true, started: now - 3 * 86_400_000, models: ['gpt-6.1-terra'], efforts: ['medium'], messages: new Map([['m2', { time: now - 3 * 86_400_000, preview: 'Semana' }]]) }],
      ['t3', { key: 't3', session: 's3', scope: 'same', composer: true, started: now - 15 * 86_400_000, models: ['gpt-6.2-sol'], efforts: ['low'], messages: new Map([['m3', { time: now - 15 * 86_400_000, preview: 'Mes' }]]) }],
      ['t4', { key: 't4', session: 's4', scope: 'same', composer: true, started: now - 40 * 86_400_000, models: ['gpt-6.2-sol'], efforts: ['low'], messages: new Map([['m4', { time: now - 40 * 86_400_000, preview: 'Viejo' }]]) }],
    ]),
  };
  const projectNames = new Map([['p1', 'Proyecto A'], ['p2', 'Proyecto B']]);
  const sessionProjects = new Map([['s1', 'p1'], ['s2', 'p2'], ['s3', 'p1'], ['s4', 'p1']]);
  const sessionTitles = new Map([['s1', 'Chat 1'], ['s2', 'Chat 2'], ['s3', 'Chat 3']]);
  const context = {
    history, until: now, provider: 'codex', projectNames, sessionProjects, sessionTitles,
    turnQuotaMap: new Map(), resolveTurnRoot: key => key, measuredWindows: [], windowPrompts: new Map(),
  };

  const { periods } = buildPeriodRollups(requests, context);
  const expected = { '24h': [requests[0]], '7d': requests.slice(0, 2), '30d': requests.slice(0, 3) };
  assert.deepEqual(Object.keys(periods), Object.keys(expected));
  for (const [name, subset] of Object.entries(expected)) {
    const independent = buildPeriodRollups(subset, context).periods[name];
    assert.equal(periods[name].observedRequests, subset.length);
    assert.deepEqual(periods[name], independent);
  }
});

async function pricingTempDir(t) {
  const dir = await mkdtemp(join(tmpdir(), 'quotalab-pricing-'));
  t.after(() => rm(dir, { recursive: true, force: true }));
  return dir;
}

test('Actualizar tarifas conserva la caché sin red y comunica el catálogo nuevo al monitor en pausa', async t => {
  const folder = await pricingTempDir(t);
  const old = process.env.QUOTALAB_DATA_DIR;
  process.env.QUOTALAB_DATA_DIR = folder;
  t.after(() => {
    if (old === undefined) delete process.env.QUOTALAB_DATA_DIR;
    else process.env.QUOTALAB_DATA_DIR = old;
    applyExternalPricing({ models: {} });
  });
  const path = join(folder, 'pricing-cache.json');
  const cached = { updatedAt: new Date(Date.now() - 5000).toISOString(), models: {} };
  await writeFile(path, JSON.stringify(cached));
  const commands = new PassThrough();
  let samples = 0;
  const sync = await createPricingSyncController(folder);
  const watch = createMonitorLifecycle({ watch: true, stream: { handle: () => false }, commands,
    pricingSync: sync, onSample: () => samples++, intervalMs: 30000 });
  t.after(() => { watch.cleanup(); commands.destroy(); });
  commands.write('pause\n');
  const force = async () => {
    let result = '';
    await runBenchmarkValueCli(['--refresh-pricing'], Readable.from(['[]']), { write: value => { result += value; } });
    return JSON.parse(result);
  };
  let online = false;
  const rates = Object.fromEntries(Array.from({ length: 12 }, (_, i) => ['gpt-ejemplo-' + i,
    { input_cost_per_token: 0.000001, output_cost_per_token: 0.000002 }]));
  t.mock.method(globalThis, 'fetch', async () => {
    if (!online) throw new Error('Sin red');
    return Response.json(rates);
  });
  assert.deepEqual(await force(), { updated: false });
  assert.deepEqual(JSON.parse(await readFile(path, 'utf8')), cached);
  online = true;
  const fresh = await force();
  assert.equal(fresh.updated, true);
  assert.equal(fresh.externalModels, 12);
  assert.equal(fresh.builtInVersion, pricingCatalogStatus().builtInVersion);
  assert.equal(pricingCatalogStatus().externalModels, 0);
  commands.write('reload-pricing\n');
  await sync.maybeRefresh();
  assert.equal(samples, 0, 'actualizar tarifas no debe hacer una consulta de cuota');
  assert.equal(pricingCatalogStatus().externalModels, 12);
  assert.equal(pricingCatalogStatus().syncedAt, fresh.syncedAt);
});

test('la sincronización cancela descargas excesivas y conserva la caché', async t => {
  const path = join(await pricingTempDir(t), 'pricing-cache.json');
  const previous = { updatedAt: '2026-01-01T00:00:00Z', models: {} };
  const original = JSON.stringify(previous, null, 2);
  await writeFile(path, original);
  const limit = loadAppConfig().pricing.maxResponseBytes;
  const chunk = new Uint8Array(Math.ceil(limit / 2));
  let response;
  t.mock.method(globalThis, 'fetch', async () => response);
  for (const headers of [{}, { 'content-length': '10' }, { 'content-length': String(limit + 1) }]) {
    let reads = 0;
    let canceled = false;
    response = new Response(new ReadableStream({
      pull(controller) {
        if (++reads <= 3) controller.enqueue(chunk);
        else controller.close();
      },
      cancel() { canceled = true; },
    }, { highWaterMark: 0 }), { headers });
    assert.deepEqual(await syncPricingCache(path, { force: true, url: 'https://example.invalid/' }), previous);
    assert.equal(await readFile(path, 'utf8'), original);
    assert.equal(canceled, true);
    assert.equal(reads, Number(headers['content-length']) > limit ? 0 : Math.floor(limit / chunk.length) + 1);
  }
});

test('la sincronización guarda un catálogo válido recibido en varios fragmentos', async t => {
  const path = join(await pricingTempDir(t), 'pricing-cache.json');
  // Entries saved before schema 2 contained guessed cache rates, even when still fresh.
  await writeFile(path, JSON.stringify({ updatedAt: new Date().toISOString(), source: 'https://example.invalid/', models: {} }));
  const json = JSON.stringify(Object.fromEntries(Array.from({ length: 10 }, (_, i) => [
    'gpt-test-' + i, { input_cost_per_token: 0.000001, output_cost_per_token: 0.000002 },
  ])));
  t.mock.method(globalThis, 'fetch', async () => new Response(new ReadableStream({
    start(controller) {
      controller.enqueue(Buffer.from(json.slice(0, 15)));
      controller.enqueue(Buffer.from(json.slice(15)));
      controller.close();
    },
  })));
  const result = await syncPricingCache(path, { url: 'https://example.invalid/' });
  assert.equal(result.modelCount, 10);
  assert.equal(JSON.parse(await readFile(path, 'utf8')).models['gpt-test-0'].standard.output, 2);
});

test('los límites inválidos de precios conservan el último valor válido por campo', async t => {
  const dir = await pricingTempDir(t);
  const config = join(dir, 'config');
  await mkdir(config);
  const valid = { syncIntervalHours: 1, fetchTimeoutMs: 60000, maxResponseBytes: 65536 };
  await writeFile(join(config, 'app-config.json'), JSON.stringify({ pricing: valid }));
  const env = { ...process.env, QUOTALAB_DATA_DIR: dir, QUOTALAB_CONFIG_DIR: dir };
  delete env.QUOTALAB_PRICING_SYNC_HOURS;
  delete env.AIUSAGE_PRICING_SYNC_HOURS;
  const original = process.env;
  process.env = env;
  t.after(() => { process.env = original; });
  for (const [index, pricing] of [
    { syncIntervalHours: 0, fetchTimeoutMs: 999, maxResponseBytes: 65535 },
    { syncIntervalHours: 169, fetchTimeoutMs: 60001, maxResponseBytes: 67108865 },
    { syncIntervalHours: 1.5, fetchTimeoutMs: null, maxResponseBytes: 'invalid' },
  ].entries()) {
    await writeFile(join(dir, 'app-config.json'), JSON.stringify({ pricing }));
    const configModule = await import('./shared/config.mjs?pricing-test=' + index);
    const resolved = configModule.loadAppConfig().pricing;
    for (const key of Object.keys(valid)) assert.equal(resolved[key], valid[key]);
  }
});

test('resuelve tarifas oficiales para Claude Fable 5.2 y Claude Haiku 5.5', () => {
  const fable = resolveTariff('claude-fable-5-2');
  assert.ok(fable);
  assert.equal(fable.sku, 'claude-fable-5-2');
  assert.equal(fable.standard.input, 8);
  assert.equal(fable.standard.output, 40);

  const haiku = resolveTariff('claude-haiku-5-5');
  assert.ok(haiku);
  assert.equal(haiku.sku, 'claude-haiku-5-5');
  assert.equal(haiku.standard.input, 0.1);
  assert.equal(haiku.standard.output, 0.5);
});
