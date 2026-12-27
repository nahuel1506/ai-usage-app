// Account readings are the budget. API prices are relative weights, never quota.
// Rebuild from the account-scoped history so old sessions use the same rules.
import { getPricedRequest, resolveReqEffort, resolveReqModel } from './request-usage.mjs';
import { coversSharedInterval, isIsolatedObservation } from './interaction-quota.mjs';
import { lowerBound } from './quota-periods.mjs';

const round = n => Number(n.toFixed(6));
const MIN_TRAINING = 6;
const MIN_VALIDATION = 3;

class Calibration {
  count = 0;
  positive = 0;
  usd = 0;
  pp = 0;
  validation = 0;
  error = 0;
  testedPp = 0;

  get rate() {
    return this.count >= MIN_TRAINING && this.positive >= 3 && this.pp >= 3 ? this.pp / this.usd : null;
  }

  get usable() {
    return this.validation >= MIN_VALIDATION && this.testedPp > 0 && this.error <= this.testedPp * 0.5;
  }

  observe(usd, pp) {
    // Walk forward. Test only against later complete observations, including zeroes.
    if (this.rate !== null) {
      this.validation++;
      this.error += Math.abs(this.rate * usd - pp);
      this.testedPp += pp;
    }
    this.count++;
    this.positive += Number(pp > 0);
    this.usd += usd;
    this.pp += pp;
  }
}

// Only prompts that can calibrate or share a measured interval need weights.
// The two window sizes reuse the same calls, but different pools never mix.
function createCallLookup(history, provider, pricedCache) {
  const byRequests = new WeakMap();
  return (group, pool) => {
    if (!group?.quotaTurn.pools.includes(pool)) return [];
    const requests = group.requestsByPool?.get(pool) ?? group.requests;
    let calls = byRequests.get(requests);
    if (!calls) {
      calls = requests.map(req => {
        const turn = history.turns.get(req.turn);
        const model = resolveReqModel(req, turn);
        const price = getPricedRequest(req, model, provider, pricedCache);
        const key = JSON.stringify([model, resolveReqEffort(req, turn)]);
        return { time: req.time, usd: price.available ? price.usd : null, key };
      });
      byRequests.set(requests, calls);
    }
    return calls;
  };
}

function estimateWindow(window, { groups, callsFor, profiles, history }) {
  const { records, pool, minutes, plan } = window;
  const events = new Map();
  const event = time => {
    if (!events.has(time)) events.set(time, { start: [], end: [], train: [] });
    return events.get(time);
  };
  function profile(key) {
    const id = JSON.stringify([pool, minutes, plan, key]);
    if (!profiles.has(id)) profiles.set(id, new Calibration());
    return profiles.get(id);
  }
  const reserved = [];
  let budget = window.usedPct;
  for (const row of records) {
    const { impact } = row;
    const left = Date.parse(impact.before?.at), right = Date.parse(impact.after?.at);
    if (!(right > left)) continue;
    const group = groups.get(row.reference);
    if (Number.isFinite(row.deltaPp)) {
      budget -= row.deltaPp;
      if (row.deltaPp > 0) reserved.push([impact.before.usedPercent, impact.after.usedPercent]);
      if (!row.question || !plan || row.spansWindowReset || !isIsolatedObservation(impact)) continue;
      const list = callsFor(group, pool);
      if (list.length
          && list.every(c => c.key === list[0].key && c.usd > 0 && c.time >= left && c.time <= right)) {
        event(right).train.push({ key: list[0].key, usd: list.reduce((s, c) => s + c.usd, 0), pp: row.deltaPp });
      }
      continue;
    }
    if (row.status !== 'shared' || row.spansWindowReset || impact.crossedReset || !impact.otherTurns
        || !Number.isFinite(row.accountDeltaPp)) continue;
    const span = {
      row, list: callsFor(group, pool), members: group?.quotaTurn.members ?? [row.reference], cursor: 0,
    };
    event(left).start.push(span);
    event(right).end.push(span);
  }

  // Split at every endpoint. A movement can belong to many prompts but only
  // one time interval. Never reclaim a measured range after a counter wobble.
  const active = new Set();
  let previousTime, high = 0;
  for (const [time, edge] of [...events].sort(([a], [b]) => a - b)) {
    const values = [...edge.start.map(s => s.row.impact.before.usedPercent),
      ...edge.end.map(s => s.row.impact.after.usedPercent)];
    if (values.length) {
      const used = Math.min(...values);
      if (previousTime != null && active.size && used > high && used <= window.usedPct && used - high <= budget + 1e-8
          && !reserved.some(([a, b]) => a < used && b > high)) {
        const members = new Set();
        for (const span of active) for (const member of span.members) members.add(member);
        if (coversSharedInterval(history, members, previousTime, time, pool)
            && allocate(active, previousTime, time, used - high, profile)) budget -= used - high;
      }
      high = Math.max(high, ...values);
      previousTime = time;
    }
    for (const span of edge.end) active.delete(span);
    for (const span of edge.start) active.add(span);
    for (const sample of edge.train) profile(sample.key).observe(sample.usd, sample.pp);
  }
}

function allocate(active, start, end, amount, profile) {
  const weighted = [];
  const models = new Set();
  for (const span of active) {
    const { row, list } = span;
    if (!list.length) return false;
    // quotaGroup orders requests chronologically, including delegated calls.
    while (span.cursor < list.length && list[span.cursor].time <= end) {
      const call = list[span.cursor++];
      if (call.time <= start) continue;
      if (!(call.usd > 0)) return false;
      const calibration = profile(call.key);
      models.add(calibration);
      weighted.push({ row, usd: call.usd, calibration, time: call.time });
    }
  }
  if (!weighted.length) return false;
  // Don't mix relative USD weights with calibrated pp/USD inside a single split.
  const calibrated = [...models].every(m => m.usable);
  const weight = c => c.usd * (calibrated ? c.calibration.rate : 1);
  const total = weighted.reduce((s, c) => s + weight(c), 0);
  // Round cumulative shares so the final sum matches the meter at 6 decimals.
  let cumulative = 0, allocated = 0;
  for (const call of weighted) {
    const { row, calibration, time } = call;
    cumulative += weight(call);
    const next = round(amount * cumulative / total);
    const pp = next - allocated;
    allocated = next;
    if (pp <= 0) continue;
    (row.parts ??= []).push({ time, pp, calibrated,
      training: calibration.count, validation: calibration.validation,
      mae: calibration.validation ? calibration.error / calibration.validation : null });
  }
  return true;
}

function summarize(parts) {
  const pp = round(parts.reduce((s, part) => s + part.pp, 0));
  const calibrated = parts.every(p => p.calibrated);
  const validation = Math.min(...parts.map(p => p.validation));
  return { pp, method: calibrated ? 'calibrated' : 'api', validation,
    training: Math.min(...parts.map(p => p.training)),
    maePp: validation ? round(Math.max(...parts.map(p => p.mae))) : null };
}

// Desktop's weekly counter has no reset time. Use only the increase between
// adjacent reports, never the starting balance or an assumed calendar reset.
function estimateDesktopIntervals(intervals, windows, impacts, { groups, callsFor, history }) {
  const dated = new Set(windows.flatMap(w => w.records.map(row => row.reference)));
  const slots = new Map();
  const rows = new Map();
  for (const [reference, group] of groups) {
    if (group.quotaTurn.lastRequest <= intervals[0].start || group.quotaTurn.firstRequest > intervals.at(-1).time) continue;
    const impact = impacts.get(reference)?.find(i => i.minutes === 10080);
    const eligible = group.quotaTurn.question && !dated.has(reference) && impact?.status === 'unavailable';
    for (const call of callsFor(group, 'claude')) {
      const interval = intervals[lowerBound(intervals, call.time)];
      if (!interval || call.time <= interval.start) continue;
      if (!slots.has(interval)) slots.set(interval, new Map());
      const active = slots.get(interval);
      if (!eligible || !(call.usd > 0)) {
        slots.set(interval, null);
        continue;
      }
      if (!active) continue;
      if (!rows.has(reference)) rows.set(reference, { impact, account: 0 });
      if (!active.has(reference)) active.set(reference, { row: rows.get(reference), list: [], cursor: 0 });
      active.get(reference).list.push(call);
    }
  }
  const uncalibrated = new Calibration();
  for (const [{ start, time, pp }, active] of slots) {
    if (!active) continue;
    const members = new Set();
    for (const key of active.keys()) for (const member of groups.get(key).quotaTurn.members) members.add(member);
    if (!coversSharedInterval(history, members, start, time, null)) continue;
    if (allocate(active.values(), start, time, pp, () => uncalibrated))
      for (const { row } of active.values()) row.account += pp;
  }
  for (const { impact, account, parts } of rows.values()) {
    if (!parts?.length) continue;
    impact.status = 'shared';
    impact.accountDeltaPp = round(account);
    impact.estimate = { pp: round(parts.reduce((sum, part) => sum + part.pp, 0)), method: 'desktop-api' };
  }
}

export function estimateSharedQuota(windows, { groups, history, provider, impacts, pricedCache, desktopIntervals }) {
  const context = { groups, history, callsFor: createCallLookup(history, provider, pricedCache), profiles: new Map() };
  if (provider === 'claude' && desktopIntervals?.length) estimateDesktopIntervals(desktopIntervals, windows, impacts, context);
  if (!windows.some(w => w.records.some(r => r.accountDeltaPp > 0))) return;
  const slices = new Map();
  for (const window of [...windows].sort((a, b) => a.start - b.start)) {
    estimateWindow(window, context);
    for (const row of window.records) {
      if (!row.parts) continue;
      row.estimate = summarize(row.parts);
      const impact = impacts.get(row.reference)?.find(i => i.minutes === window.minutes && (i.pool ?? 'codex') === window.pool);
      if (impact && !impact.crossedReset && (impact.status === 'shared' || impact.otherTurns)) impact.estimate = row.estimate;
      if (window.minutes === 10080) slices.set(JSON.stringify([window.pool, window.time, row.reference]), row.parts);
      delete row.parts;
    }
  }
  // A weekly slice reuses the original shares instead of spending the week again.
  for (const window of windows) {
    for (const week of window.weekly ?? []) {
      for (const row of week.records) {
        if (row.status !== 'shared') continue;
        const parts = slices.get(JSON.stringify([window.pool, week.time, row.reference]))
          ?.filter(p => p.time >= window.start && p.time < window.end);
        if (parts?.length) row.estimate = summarize(parts);
      }
    }
  }
}
