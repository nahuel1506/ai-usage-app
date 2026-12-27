import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { resolveDataFolder } from '../shared/config.mjs';
import { applyExternalPricing, priceRequest, pricingCatalogStatus, resolveTariff } from './pricing.mjs';
import { readPricingCache, syncPricingCache } from './pricing-sync.mjs';

export function priceBenchmarkTokens(tokens, model, provider, calls, at) {
  if (!tokens || /^orchestrator\b/i.test(model) || !Number.isFinite(at) || !Number.isSafeInteger(calls) || calls < 1) return null;
  if (provider !== 'Codex' && provider !== 'Antigravity' && provider !== 'ClaudeCode' && provider !== 'Claude') return null;

  const { Input, CacheRead, CacheWrite = 0, Output } = tokens;
  if (![Input, CacheRead, CacheWrite, Output].every(n => Number.isSafeInteger(n) && n >= 0)) return null;
  if (provider === 'Codex' && CacheRead + CacheWrite > Input) return null;
  if (Input + CacheRead + CacheWrite + Output === 0 || !resolveTariff(model, at)) return null;

  const usage = {
    input_tokens: Input, cached_input_tokens: CacheRead, cache_write_input_tokens: CacheWrite, output_tokens: Output,
  };
  const options = { provider: provider.toLowerCase(), at };
  const priced = priceRequest(usage, model, options);
  if (!priced.available) return null;
  const aggregated = calls > 1 || provider === 'Antigravity' || provider === 'ClaudeCode' || provider === 'Claude';
  const low = aggregated && priced.tier === 'long-context'
    ? priceRequest(usage, model, { ...options, forceStandardRates: true }).usd
    : priced.usd;
  return Number.isFinite(low) ? { low: Math.min(low, priced.usd), high: Math.max(low, priced.usd) } : null;
}

function median(values) {
  const ordered = values.toSorted((a, b) => a - b);
  const middle = Math.floor(ordered.length / 2);
  return ordered.length % 2 ? ordered[middle] : (ordered[middle - 1] + ordered[middle]) / 2;
}

function windowStats(attempts, window, limitMs) {
  const pairs = attempts.filter(row => {
    const reading = row[window];
    return reading?.Status === 'observed' && Number.isFinite(reading.Drop) && reading.Drop >= 0 && reading.Drop <= 100
      && row.durationMs > 0 && row.durationMs <= limitMs;
  });
  const percent = pairs.reduce((sum, row) => sum + row[window].Drop, 0);
  if (pairs.length === 0 || percent <= 0) return { low: null, high: null, samples: 0, attempts: null, perPctLow: null, perPctHigh: null };
  const sumLow = pairs.reduce((sum, row) => sum + row.usd.low, 0);
  const sumHigh = pairs.reduce((sum, row) => sum + row.usd.high, 0);
  return {
    low: 100 * sumLow / percent,
    high: 100 * sumHigh / percent,
    samples: pairs.length,
    attempts: Math.floor(pairs.length * 100 / percent),
    perPctLow: sumLow / percent,
    perPctHigh: sumHigh / percent,
  };
}

export function estimateBenchmarkValue(attempts) {
  const priced = attempts.filter(row => row.usd);
  const blockStats = windowStats(priced, 'hours', 5 * 3600000);
  const weekStats = windowStats(priced, 'week', 7 * 24 * 3600000);
  return {
    perRun: priced.length ? { low: median(priced.map(r => r.usd.low)), high: median(priced.map(r => r.usd.high)) } : null,
    samples: priced.length,
    block: blockStats.samples < 3
      ? { low: null, high: null, samples: blockStats.samples, attempts: null }
      : { low: blockStats.low, high: blockStats.high, samples: blockStats.samples, attempts: blockStats.attempts },
    week: weekStats.samples < 3
      ? { low: null, high: null, samples: weekStats.samples, attempts: null }
      : { low: weekStats.low, high: weekStats.high, samples: weekStats.samples, attempts: weekStats.attempts },
    blockEstimate: blockStats,
    weekEstimate: weekStats,
  };
}

export async function runBenchmarkValueCli(argv = process.argv, stdin = process.stdin, stdout = process.stdout) {
  const path = join(resolveDataFolder(), 'pricing-cache.json');
  const cachedPricing = await readPricingCache(path);
  if (argv.includes('--refresh-pricing')) {
    // The sync service falls back to the last usable cache on network or validation errors.
    const latest = await syncPricingCache(path, { force: true });
    const updated = Boolean(latest && latest.updatedAt !== cachedPricing?.updatedAt);
    stdout.write(JSON.stringify(updated
      ? { updated, builtInVersion: pricingCatalogStatus().builtInVersion, syncedAt: latest.updatedAt, externalModels: Object.keys(latest.models).length }
      : { updated }));
    return;
  }
  if (cachedPricing) applyExternalPricing(cachedPricing);
  stdin.setEncoding('utf8');
  let input = '';
  for await (const chunk of stdin) input += chunk;
  const parsed = JSON.parse(input.replace(/^\uFEFF/, ''));
  if (argv.includes('--runs')) {
    const priced = parsed.map(row => priceBenchmarkTokens(row.Tokens, row.Model, row.Provider, row.Calls, row.At));
    stdout.write(JSON.stringify(priced));
  } else {
    const summaries = parsed.map(rows => estimateBenchmarkValue(rows.map(row => ({
      usd: priceBenchmarkTokens(row.Tokens, row.Model, row.Provider, row.Calls, row.At),
      hours: row.Short,
      week: row.Week,
      durationMs: row.DurationMs,
    }))));
    stdout.write(JSON.stringify(summaries));
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  await runBenchmarkValueCli();
}
