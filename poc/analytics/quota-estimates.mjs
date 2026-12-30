// Account readings are the budget. API prices are relative weights, never quota.
// Rebuild from the account-scoped history so old sessions use the same rules.
import { getPricedRequest, resolveReqEffort, resolveReqModel } from './request-usage.mjs';
import { coversSharedInterval, isIsolatedObservation } from './interaction-quota.mjs';
import { lowerBound } from './quota-periods.mjs';

const round = n => Number(n.toFixed(6));
const MIN_TRAINING = 6;
const MIN_VALIDATION = 3;

export class Calibration {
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
export function createCallLookup(history, provider, pricedCache, byRequests = new WeakMap()) {
  let lastModel, lastEffort, key;
  return (group, pool) => {
    if (!group?.quotaTurn.pools.includes(pool)) return [];
    const requests = group.requestsByPool?.get(pool) ?? group.requests;
    let calls = byRequests.get(requests);
    if (!calls) {
      calls = requests.map(req => {
        const turn = history.turns.get(req.turn);
        const model = resolveReqModel(req, turn);
        const price = getPricedRequest(req, model, provider, pricedCache);
        const effort = resolveReqEffort(req, turn);
        if (model !== lastModel || effort !== lastEffort) {
          key = JSON.stringify([model, effort]);
          lastModel = model;
          lastEffort = effort;
        }
        return { time: req.time, usd: price.available ? price.usd : null, key };
      });
      byRequests.set(requests, calls);
    }
    return calls;
  };
}

export function calibrationSample(row, window, group, callsFor) {
  if (!row.question || !window.plan || row.spansWindowReset || !Number.isFinite(row.deltaPp)
      || !isIsolatedObservation(row.impact)) return null;
  const left = Date.parse(row.impact.before?.at), right = Date.parse(row.impact.after?.at);
  const list = callsFor(group, window.pool);
  if (!list.length || !list.every(c => c.key === list[0].key && c.usd > 0 && c.time >= left && c.time <= right))
    return null;
  return { time: right, key: list[0].key, usd: list.reduce((s, c) => s + c.usd, 0), pp: row.deltaPp };
}

function estimateWindow(window, { groups, callsFor, profiles, history }) {
  const { records, pool, minutes, plan } = window;
  const meter = JSON.stringify([pool, minutes, plan]);
  if (!profiles.has(meter)) profiles.set(meter, new Map());
  const rates = profiles.get(meter);
  const events = new Map();
  const event = time => {
    if (!events.has(time)) events.set(time, { start: [], end: [], train: [] });
    return events.get(time);
  };
  function profile(key) {
    if (!rates.has(key)) rates.set(key, new Calibration());
    return rates.get(key);
  }
  const reserved = [];
  let budget = window.usedPct;
  for (const row of records) {
    const { impact } = row;
    const group = groups.get(row.reference);
    if (Number.isFinite(row.deltaPp)) {
      budget -= row.deltaPp;
      for (const { before, after } of impact.ranges ?? [impact])
        if (after.usedPercent > before.usedPercent) reserved.push([before.usedPercent, after.usedPercent]);
      const sample = calibrationSample(row, window, group, callsFor);
      if (sample) event(sample.time).train.push(sample);
      continue;
    }
    const left = Date.parse(impact.before?.at), right = Date.parse(impact.after?.at);
    // A turn may straddle a reset, but the readings used to allocate each
    // slice must both be in this window. allocate only weighs calls in (left, right].
    if (row.status !== 'shared' || !(right > left) || left < window.start || right >= window.end || impact.crossedReset
        || (!impact.otherTurns && !impact.betweenPolls)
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
  let previousTime, previousSource, high = 0;
  for (const [time, edge] of [...events].sort(([a], [b]) => a - b)) {
    const values = [...edge.start.map(s => s.row.impact.before.usedPercent),
      ...edge.end.map(s => s.row.impact.after.usedPercent)];
    if (values.length) {
      const used = Math.min(...values);
      if (previousTime != null && active.size && used > high && used <= window.usedPct && used - high <= budget + 1e-8
          && !reserved.some(([a, b]) => a < used && b > high)) {
        const members = new Set();
        for (const span of active) for (const member of span.members) members.add(member);
        if (coversSharedInterval(history, members, previousTime, time, pool, previousSource)
            && allocate(active, previousTime, time, used - high, profile, window.samples, high)) budget -= used - high;
      }
      high = Math.max(high, ...values);
      previousTime = time;
      previousSource = edge.start[0]?.row.impact.before.source ?? edge.end[0]?.row.impact.after.source;
    }
    for (const span of edge.end) active.delete(span);
    for (const span of edge.start) active.add(span);
    for (const sample of edge.train) profile(sample.key).observe(sample.usd, sample.pp);
  }
}

// Two independent, stable readings during a pause can separate bursts of
// parallel work. A lone tick (or a reread of the same cache) cannot. If the
// meter regresses anywhere, retain the original split for the entire interval.
const STABLE_MS = 15_000;
const CHECKPOINT_SOURCES = new Set(['app-server', 'agy-cli', 'claude-statusline', 'claude-usage', 'claude-cache']);

function checkpoints(samples, calls, from, to, base, amount) {
  const cuts = [];
  let previous, latest = base, next = 0;
  for (let i = lowerBound(samples, from + 1); i < samples.length && samples[i].time < to; i++) {
    const s = samples[i];
    if (!CHECKPOINT_SOURCES.has(s.source)) continue;
    if (s.accountComparable === false || s.usedPercent < latest || s.usedPercent > base + amount) return [];
    latest = s.usedPercent;
    while (next < calls.length && calls[next].time <= s.time) next++;
    if (!next || next === calls.length || latest === base || latest === base + amount) continue;
    if (!previous || previous.usedPercent !== latest || previous.source !== s.source
        || previous.resetsAt !== s.resetsAt || previous.time <= calls[next - 1].time) {
      previous = s;
    } else if (s.time - previous.time >= STABLE_MS && s.time - previous.time <= 90_000
        && next > (cuts.at(-1)?.index ?? 0) && latest > (cuts.at(-1)?.used ?? base)) {
      cuts.push({ index: next, used: latest });
    }
  }
  return cuts;
}

function allocate(active, start, end, amount, profile, samples, base = 0) {
  const weighted = [];
  for (const span of active) {
    const { row, list } = span;
    if (!list.length) return false;
    // quotaGroup orders requests chronologically, including delegated calls.
    while (span.cursor < list.length && list[span.cursor].time <= end) {
      const call = list[span.cursor++];
      if (call.time <= start) continue;
      if (!(call.usd > 0)) return false;
      const calibration = profile(call.key);
      weighted.push({ row, usd: call.usd, calibration, time: call.time });
    }
  }
  if (!weighted.length) return false;
  if (samples && active.size > 1 && weighted.length > 1 && end - start > STABLE_MS) {
    weighted.sort((a, b) => a.time - b.time);
    const cuts = checkpoints(samples, weighted, start, end, base, amount);
    if (cuts.length) {
      let index = 0, assigned = 0;
      for (const cut of cuts) {
        const cumulative = round(cut.used - base);
        distribute(weighted.slice(index, cut.index), cumulative - assigned);
        index = cut.index;
        assigned = cumulative;
      }
      distribute(weighted.slice(index), round(amount) - assigned);
      return true;
    }
  }
  distribute(weighted, amount);
  return true;
}

function distribute(weighted, amount) {
  // Don't mix relative USD weights with calibrated pp/USD inside a single split.
  const calibrated = weighted.every(c => c.calibration.usable);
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

export function estimateSharedQuota(windows, { groups, history, provider, impacts, pricedCache, desktopIntervals, refreshCache }) {
  const callsFor = createCallLookup(history, provider, pricedCache, refreshCache?.calls);
  const context = { groups, history, callsFor, profiles: new Map() };
  if (provider === 'claude' && desktopIntervals?.length) estimateDesktopIntervals(desktopIntervals, windows, impacts, context);
  if (!windows.some(w => w.records.some(r => r.accountDeltaPp > 0))) return;
  const slices = new Map();
  for (const window of [...windows].sort((a, b) => a.start - b.start)) {
    estimateWindow(window, context);
    for (const row of window.records) {
      if (!row.parts) continue;
      row.estimate = summarize(row.parts);
      const impact = impacts.get(row.reference)?.find(i => i.minutes === window.minutes && (i.pool ?? 'codex') === window.pool);
      if (impact && !row.spansWindowReset && !impact.crossedReset && (impact.status === 'shared' || impact.otherTurns))
        impact.estimate = row.estimate;
      if (window.minutes === 10080) slices.set(JSON.stringify([window.pool, window.start, row.reference]), row.parts);
      delete row.parts;
    }
  }
  // A weekly slice reuses the original shares instead of spending the week again.
  for (const window of windows) {
    for (const week of window.weekly ?? []) {
      for (const row of week.records) {
        if (row.status !== 'shared') continue;
        const parts = slices.get(JSON.stringify([window.pool, week.start, row.reference]))
          ?.filter(p => p.time >= window.start && p.time < window.end);
        if (parts?.length) row.estimate = summarize(parts);
      }
    }
  }
}
