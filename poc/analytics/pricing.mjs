// Official API pricing catalog & per-request / per-turn cost calculator.
// Pure, decoupled module following MEASUREMENT_METHODOLOGY.md:
// - Dated tariffs loaded from external config/pricing.json (with user override support)
// - Provider-accurate token semantics (OpenAI inclusive input vs Antigravity/Claude exclusive input)
// - Per-request context-size tiering (e.g., >272K for GPT-5.4/GPT-6.x, >200K for Gemini Pro)
// - Full component breakdown (fresh input, cache read, cache write, output incl. reasoning)

import { loadPricingConfig } from '../shared/config.mjs';

function compileTariffs(rawConfig) {
  const version = typeof rawConfig?.version === 'string' && rawConfig.version.trim()
    ? rawConfig.version.trim()
    : '2026-11-24';
  const entries = [];
  const boundaries = new Set();
  for (const item of rawConfig?.tariffs ?? []) {
    if (!item || typeof item.sku !== 'string' || typeof item.match !== 'string' || !item.standard) continue;
    let regex;
    try { regex = new RegExp(item.match, 'i'); } catch { continue; }
    const effectiveFrom = typeof item.effectiveFrom === 'string' ? Date.parse(item.effectiveFrom) : Number(item.effectiveFrom);
    const effectiveUntil = typeof item.effectiveUntil === 'string' ? Date.parse(item.effectiveUntil) : Number(item.effectiveUntil);
    const fromMs = Number.isFinite(effectiveFrom) ? effectiveFrom : null;
    const untilMs = Number.isFinite(effectiveUntil) ? effectiveUntil : null;
    if (fromMs !== null) boundaries.add(fromMs);
    if (untilMs !== null) boundaries.add(untilMs);
    entries.push({
      sku: item.sku,
      match: regex,
      source: item.source ?? 'config/pricing.json',
      effectiveFrom: fromMs,
      effectiveUntil: untilMs,
      standard: item.standard,
      longContext: item.longContext ?? null,
    });
  }
  return {
    version,
    entries,
    boundaries: [...boundaries].sort((a, b) => a - b),
  };
}

const COMPILED_CATALOG = compileTariffs(loadPricingConfig());
const CATALOG_VERSION = COMPILED_CATALOG.version;
const TARIFFS = COMPILED_CATALOG.entries;
const TARIFF_BOUNDARIES = COMPILED_CATALOG.boundaries;

export function isExclusiveInputProvider(provider) {
  const norm = (provider ?? '').toLowerCase();
  return norm === 'antigravity' || norm === 'claude' || norm === 'claudecode';
}

// Normalize before adding requests. Codex includes cache reads and writes in input.
// Output already includes reasoning, even when the provider reports a separate counter.
export function normalizeTokens(usage, provider) {
  const count = value => Number.isSafeInteger(value) && value >= 0 ? value : null;
  const input = count(usage.input_tokens);
  const cacheRead = count(usage.cached_input_tokens) ?? 0;
  const cacheWrite = count(usage.cache_write_input_tokens) ?? 0;
  const output = count(usage.output_tokens);
  const reasoning = count(usage.reasoning_output_tokens) ?? 0;
  const exclusive = isExclusiveInputProvider(provider);
  const context = (input ?? 0) + (exclusive ? cacheRead + cacheWrite : 0);
  const freshInput = context - cacheRead - cacheWrite;
  const computed = input !== null && output !== null ? context + output : null;
  const total = count(usage.total_tokens) ?? computed;
  // An explicit total is evidence even if its parts are missing or contradictory.
  const billable = computed !== null && total === computed && freshInput >= 0;
  const composition = billable && reasoning <= output
    ? { freshInput, cacheRead, cacheWrite, output: output - reasoning, reasoning, samples: 1 }
    : null;
  return { context, observedContext: input === null ? null : context, billable, cacheRead, cacheWrite,
    freshInput: Math.max(0, freshInput), output, reasoning, total, composition };
}

let externalCatalog = new Map();
let externalUpdatedAt = null;
const tariffCache = new Map();
const MAX_TARIFF_CACHE = 512;

export function applyExternalPricing(cachePayload) {
  if (!cachePayload?.models || typeof cachePayload.models !== 'object') return 0;
  const next = new Map();
  for (const [key, entry] of Object.entries(cachePayload.models)) {
    if (entry?.standard && typeof entry.standard.input === 'number' && typeof entry.standard.output === 'number') {
      next.set(key.toLowerCase(), entry);
    }
  }
  externalCatalog = next;
  externalUpdatedAt = typeof cachePayload.updatedAt === 'string' ? cachePayload.updatedAt : null;
  tariffCache.clear();
  return externalCatalog.size;
}

export function pricingCatalogStatus() {
  return {
    builtInVersion: CATALOG_VERSION,
    syncedAt: externalUpdatedAt,
    externalModels: externalCatalog.size,
  };
}

function tariffEpoch(time) {
  let idx = 0;
  for (const boundary of TARIFF_BOUNDARIES) {
    if (time >= boundary) idx++;
    else break;
  }
  return idx;
}

export function resolveTariff(modelName, timestampMs = Date.now()) {
  if (typeof modelName !== 'string' || !modelName.trim()) return null;
  const normalized = modelName.trim();
  const time = Number.isFinite(timestampMs) ? timestampMs : Date.now();
  const cacheKey = `${normalized}\0${tariffEpoch(time)}`;
  if (tariffCache.has(cacheKey)) return tariffCache.get(cacheKey);

  // Prefer built-in dated official tariffs first (exact context thresholds & effective dates)
  let resolved = null;
  for (const entry of TARIFFS) {
    if (!entry.match.test(normalized)) continue;
    if (entry.effectiveFrom && time < entry.effectiveFrom) continue;
    if (entry.effectiveUntil && time >= entry.effectiveUntil) continue;
    resolved = entry;
    break;
  }
  if (!resolved) {
    // Fallback to auto-synced public catalog for newly released models
    const lower = normalized.toLowerCase();
    const slug = lower.replace(/[\s_]+/g, '-');
    const stripped = slug.replace(/-(?:minimal|low|medium|high|xhigh|max)$/, '');
    resolved = externalCatalog.get(slug) ?? externalCatalog.get(stripped) ?? externalCatalog.get(lower) ?? null;
  }
  if (tariffCache.size >= MAX_TARIFF_CACHE) tariffCache.clear();
  tariffCache.set(cacheKey, resolved);
  return resolved;
}

/**
 * Price a single LLM request.
 * @param {object} usage - { input_tokens, cached_input_tokens, cache_write_input_tokens, output_tokens, reasoning_output_tokens }
 * @param {string} modelName
 * @param {{ provider?: 'codex' | 'antigravity', at?: number, forceStandardRates?: boolean }} options
 */
export function priceRequest(usage, modelName, options = {}) {
  const tariff = resolveTariff(modelName, options.at);
  if (!tariff || !usage) {
    return {
      available: false,
      sku: modelName || null,
      reason: !modelName ? 'missing-model' : !tariff ? 'unpriced-model' : 'missing-usage',
    };
  }

  const { context: contextTokens, freshInput, cacheRead, cacheWrite, output, billable } =
    normalizeTokens(usage, options.provider);
  if (!billable) return { available: false, sku: tariff.sku, reason: 'missing-usage' };

  const isLongContext = Boolean(!options.forceStandardRates && tariff.longContext && contextTokens > tariff.longContext.threshold);
  const rates = isLongContext ? tariff.longContext : tariff.standard;

  const inputUsd = (freshInput * rates.input) / 1_000_000;
  const cacheReadUsd = (cacheRead * rates.cacheRead) / 1_000_000;
  const cacheWriteUsd = (cacheWrite * (rates.cacheWrite ?? rates.input)) / 1_000_000;
  const outputUsd = (output * rates.output) / 1_000_000;
  const usd = inputUsd + cacheReadUsd + cacheWriteUsd + outputUsd;
  const cacheSavingsUsd = Math.max(0, (cacheRead * (rates.input - rates.cacheRead)) / 1_000_000);

  return {
    available: true,
    sku: tariff.sku,
    source: tariff.source,
    tier: isLongContext ? 'long-context' : 'standard',
    tierThreshold: tariff.longContext?.threshold ?? null,
    contextTokens,
    freshInputTokens: freshInput,
    cacheReadTokens: cacheRead,
    cacheWriteTokens: cacheWrite,
    outputTokens: output,
    usd: Number(usd.toFixed(6)),
    cacheSavingsUsd: Number(cacheSavingsUsd.toFixed(6)),
    breakdown: {
      inputUsd: Number(inputUsd.toFixed(6)),
      cacheReadUsd: Number(cacheReadUsd.toFixed(6)),
      cacheWriteUsd: Number(cacheWriteUsd.toFixed(6)),
      outputUsd: Number(outputUsd.toFixed(6)),
    },
    ratesPerMillion: {
      input: rates.input,
      cacheRead: rates.cacheRead,
      cacheWrite: rates.cacheWrite ?? rates.input,
      output: rates.output,
    },
    catalogVersion: CATALOG_VERSION,
  };
}

/**
 * Aggregate API cost across all requests in a turn or period.
 */
export function aggregateCosts(pricedRequests, composition = null) {
  let usd = 0;
  let cacheSavingsUsd = 0;
  let inputUsd = 0;
  let cacheReadUsd = 0;
  let cacheWriteUsd = 0;
  let outputUsd = 0;
  let pricedCount = 0;
  let longContextCount = 0;
  let maxContextTokens = 0;
  let totalInputPool = 0;
  let totalCacheRead = 0;
  const sources = new Set();

  for (const item of pricedRequests) {
    if (!item?.available) continue;
    pricedCount++;
    usd += item.usd;
    cacheSavingsUsd += item.cacheSavingsUsd ?? 0;
    inputUsd += item.breakdown.inputUsd;
    cacheReadUsd += item.breakdown.cacheReadUsd;
    cacheWriteUsd += item.breakdown.cacheWriteUsd;
    outputUsd += item.breakdown.outputUsd;
    totalInputPool += item.contextTokens ?? 0;
    totalCacheRead += item.cacheReadTokens ?? 0;
    if (item.tier === 'long-context') longContextCount++;
    if (item.contextTokens > maxContextTokens) maxContextTokens = item.contextTokens;
    if (item.source) sources.add(item.source);
  }

  // A missing tariff does not erase an observed cache read.
  if (composition) {
    totalInputPool = composition.freshInput + composition.cacheRead + composition.cacheWrite;
    totalCacheRead = composition.cacheRead;
  }
  const cacheHitRatePct = totalInputPool > 0
    ? Number(((totalCacheRead / totalInputPool) * 100).toFixed(1))
    : null;

  return {
    usd: pricedCount > 0 ? Number(usd.toFixed(6)) : null,
    cacheSavingsUsd: pricedCount > 0 ? Number(cacheSavingsUsd.toFixed(6)) : null,
    cacheHitRatePct,
    pricedRequests: pricedCount,
    totalRequests: pricedRequests.length,
    longContextRequests: longContextCount,
    maxContextTokens,
    breakdown: {
      inputUsd: Number(inputUsd.toFixed(6)),
      cacheReadUsd: Number(cacheReadUsd.toFixed(6)),
      cacheWriteUsd: Number(cacheWriteUsd.toFixed(6)),
      outputUsd: Number(outputUsd.toFixed(6)),
    },
    sources: [...sources],
    catalogVersion: CATALOG_VERSION,
  };
}
