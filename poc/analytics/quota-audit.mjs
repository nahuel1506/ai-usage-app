// Opt-in diagnostics. Keep prompt content, paths, account and session IDs out of the result.
import { Calibration, calibrationSample, createCallLookup } from './quota-estimates.mjs';
import { normalizeTokens } from './pricing.mjs';

const round = n => Number(n.toFixed(6));
const errors = (sum, count, pp) => ({
  maePp: count ? round(sum / count) : null,
  relativePct: pp ? round(100 * sum / pp) : null,
});

function auditMeter(windows, { provider, prepared, callsFor }) {
  const { pool, minutes, plan } = windows[0];
  const rates = new Map();
  const loss = { equal: 0, tokens: 0, api: 0, calibratedOrApi: 0 };
  let pairs = 0, calibratedPairs = 0, testedPp = 0;
  let used = 0, complete = 0, partial = 0, estimated = 0, unassigned = 0, excess = 0;
  let earlyResets = 0, discontinuities = 0, missing = 0, shared = 0, beforeFirstReading = 0;

  function compare(a, b) {
    const total = a.pp + b.pp;
    if (!total) return;
    const ca = rates.get(a.key), cb = rates.get(b.key);
    const calibrated = ca.usable && cb.usable;
    pairs++;
    testedPp += total;
    if (calibrated) calibratedPairs++;
    // The residual on the second prompt is equal and opposite.
    const error = (x, y) => 2 * Math.abs(a.pp - total * x / (x + y));
    loss.equal += error(1, 1);
    loss.tokens += error(a.tokens, b.tokens);
    loss.api += error(a.usd, b.usd);
    loss.calibratedOrApi += calibrated ? error(a.usd * ca.rate, b.usd * cb.rate) : error(a.usd, b.usd);
  }

  for (const window of windows) {
    if (window.earlyResetObservedAt || window.earlyResetRange) earlyResets++;
    let remaining = window.usedPct;
    used += remaining;
    const samples = [];
    for (const row of window.records) {
      const observed = row.deltaPp ?? 0, estimate = row.estimate?.pp ?? 0;
      remaining -= observed + estimate;
      estimated += estimate;
      if (row.status === 'observed') complete += observed;
      else partial += observed;
      if (!row.question) continue;
      if (row.status === 'discontinuity') discontinuities++;
      if (row.status === 'unavailable' || row.status === 'coverage-incomplete') missing++;
      if (row.status === 'shared' && !row.estimate) shared++;
      const group = prepared.byReference.get(row.reference);
      if (Number.isFinite(group?.knownEnd) && Math.max(group.knownEnd, group.quotaTurn.lastRequest)
          < window.samples[0]?.time) beforeFirstReading++;
      const sample = calibrationSample(row, window, group, callsFor);
      if (!sample) continue;
      const calls = group.requestsByPool?.get(pool) ?? group.requests;
      sample.tokens = calls.reduce((s, c) => s + normalizeTokens(c.usage, provider).total, 0);
      if (!rates.has(sample.key)) rates.set(sample.key, new Calibration());
      samples.push(sample);
    }
    if (remaining < -0.000001) excess++;
    unassigned += Math.max(0, remaining);

    // Simulate a shared meter by masking pairs of isolated readings. Neither
    // observation enters training until the pair has been evaluated. Never
    // carry a leftover prompt over a reset, but keep it for future training.
    samples.sort((a, b) => a.time - b.time);
    for (let i = 0; i < samples.length; i += 2) {
      const a = samples[i], b = samples[i + 1];
      if (b) compare(a, b);
      rates.get(a.key).observe(a.usd, a.pp);
      if (b) rates.get(b.key).observe(b.usd, b.pp);
    }
  }

  return {
    pool, minutes, plan: plan ?? null, windows: windows.length,
    usedPp: round(used), completePp: round(complete), partialPp: round(partial),
    estimatedPp: round(estimated), unassignedPp: round(unassigned), overBudgetWindows: excess,
    earlyResets, discontinuities, missing, shared, beforeFirstReading,
    pairs, calibratedPairs, testedPp: round(testedPp),
    split: Object.fromEntries(Object.entries(loss).map(([name, sum]) => [name, errors(sum, pairs * 2, testedPp)])),
    profiles: Array.from(rates, ([key, rate]) => {
      const [model, effort] = JSON.parse(key);
      return { model, effort, samples: rate.count, zeroes: rate.count - rate.positive,
        validation: rate.validation, usable: rate.usable, ...errors(rate.error, rate.validation, rate.testedPp) };
    }),
  };
}

export function auditQuota({ provider, history, prepared, pricedCache = new WeakMap() }) {
  const meters = new Map();
  const callsFor = createCallLookup(history, provider, pricedCache);
  for (const window of [...prepared.windows].sort((a, b) => a.start - b.start)) {
    const key = JSON.stringify([window.pool, window.minutes, window.plan]);
    if (!meters.has(key)) meters.set(key, []);
    meters.get(key).push(window);
  }
  const report = { provider, meters: Array.from(meters.values(), windows => auditMeter(windows, { provider, prepared, callsFor })) };
  if (provider === 'claude') {
    // Desktop can report a weekly increase without a reset. These estimates
    // already exclude dated turns. Never invent a calendar window for them.
    let prompts = 0, estimated = 0;
    for (const impacts of prepared.impacts.values()) {
      const weekly = impacts.find(i => i.estimate?.method === 'desktop-api');
      if (!weekly) continue;
      prompts++;
      estimated += weekly.estimate.pp;
    }
    if (prompts) report.undatedWeekly = { prompts, estimatedPp: round(estimated) };
  }
  return report;
}
