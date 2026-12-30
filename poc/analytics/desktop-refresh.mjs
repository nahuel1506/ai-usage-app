import { MAX_AFTER_MS } from './interaction-quota.mjs';
import { pricingRevision } from './pricing.mjs';

// A reader reuses both maps only while the parsed history is unchanged. Keep
// one generation per collector. Catalog, folder status and live quota are
// independent inputs and must still be read on every refresh.
export function nextRefresh(previous, history, until, provider) {
  const { turns, requests } = history;
  const prices = pricingRevision();
  const compatible = previous && previous.provider === provider && previous.prices === prices
    && previous.until <= until && until < previous.nextEvent;
  if (compatible && previous.requests === requests && previous.turns === turns) {
    previous.until = until;
    return previous;
  }

  // Clock skew can leave part of an otherwise immutable session in the future.
  let nextEvent = Infinity, lastActivity = -Infinity;
  function consider(time) {
    if (time > until && time < nextEvent) nextEvent = time;
    if (time <= until && time > lastActivity) lastActivity = time;
  }
  const sameRequests = [];
  for (const req of requests.values()) {
    consider(req.time);
    if (req.scope === 'same' && req.time <= until) sameRequests.push(req);
  }
  for (const turn of turns.values()) {
    consider(turn.first);
    consider(turn.started);
    consider(turn.ended);
    consider(turn.last);
    for (const message of turn.messages?.values() ?? []) consider(message.time);
    for (const skill of turn.skills ?? []) consider(skill.time);
  }
  // Weak keys are the arrays of calls for one prompt. Reuse those arrays
  // only after checking every member and every call in the new history.
  const prior = compatible ? previous : null;
  return {
    provider, prices, requests, sameRequests, turns, until, nextEvent, lastActivity,
    previousGroups: prior?.byReference, previousTurns: prior?.turns,
    closedSpans: prior?.closedSpans,
    orderedMeters: prior?.orderedMeters ?? new Map(),
    schedules: prior?.schedules ?? new Map(),
    monthlyRuns: prior?.monthlyRuns ?? new WeakMap(),
    calls: prior?.calls ?? new WeakMap(), promptUsage: prior?.promptUsage ?? new WeakMap(),
    chatRows: prior?.chatRows ?? new WeakMap(),
  };
}

export function unchangedGroup(cache, reference, members, requests) {
  const group = cache?.previousGroups?.get(reference);
  if (!group || group.requests.length !== requests.length || group.quotaTurn.members.size !== members.size) return;
  const priorMembers = group.quotaTurn.members.values();
  for (const key of members) {
    if (priorMembers.next().value !== key || cache.previousTurns.get(key) !== cache.turns.get(key)) return;
  }
  for (let i = 0; i < requests.length; i++) if (group.requests[i] !== requests[i]) return;
  return group;
}
// Measurements also depend on the meter, clock and coverage. A new poll can
// close a recent turn even if the percentage is identical. Never discard it.
export function rememberMeasurements(cache, history, live, options, series, windows, impacts) {
  let expires = Infinity;
  const consider = time => {
    if (time > cache.until && time < expires) expires = time;
  };
  for (const sample of history.snapshots ?? []) consider(sample.time);
  for (const sample of live) consider(sample.time);
  for (const window of windows) {
    consider(window.start);
    consider(window.end);
  }
  for (const [key, value] of series) {
    const samples = Array.isArray(value) ? value : value.samples;
    const last = samples.at(-1);
    if (!last) continue;
    // Several meters can disagree at the same timestamp. Include every
    // candidate deadline, including a zero that has not activated yet.
    for (let i = samples.length - 1; i >= 0 && samples[i].time === last.time; i--) {
      const reset = Date.parse(samples[i].resetsAt);
      consider(reset);
      consider(reset - (value.minutes ?? key) * 60_000);
    }
  }
  cache.meter = {
    snapshots: history.snapshots, live: live.slice(), expires,
    context: JSON.stringify([history.coverage, options]), series, windows, impacts,
  };
}

export function reuseMeasurements(cache, history, live, options) {
  const prior = cache.meter;
  if (!prior || prior.snapshots !== history.snapshots || cache.until >= prior.expires
      || prior.context !== JSON.stringify([history.coverage, options])
      || live.length < prior.live.length) return null;
  for (let i = 0; i < prior.live.length; i++) if (prior.live[i] !== live[i]) return null;
  if (prior.live.length === live.length) return prior;

  // Extend only the unchanged, positive tail of an open period. A zero can
  // confirm a refill. A changed reset, a late reading or a moving buffer
  // requires the normal reconciliation against all other sources.
  const series = new Map(prior.series);
  const windows = prior.windows.slice();
  for (let i = prior.live.length; i < live.length; i++) {
    const sample = live[i];
    if (!(sample.time > cache.lastActivity + MAX_AFTER_MS && sample.time <= cache.until
        && sample.time < Date.parse(sample.resetsAt)) || !(sample.usedPercent > 0)
        || sample.scope !== 'same' || sample.accountComparable === false
        || !['app-server', 'agy-cli', 'claude-usage', 'claude-statusline'].includes(sample.source)) return null;
    const key = options?.buckets ? `${sample.pool}/${sample.minutes}` : sample.minutes;
    const bucket = series.get(key);
    const samples = bucket?.samples ?? bucket;
    const last = samples?.at(-1);
    if (!last || last.time >= sample.time || last.source !== sample.source || last.pool !== sample.pool
        || last.resetsAt !== sample.resetsAt || last.plan !== sample.plan
        || last.usedPercent !== sample.usedPercent || last.accountComparable === false) return null;
    const index = windows.findIndex(w => w.active && w.samples.at(-1) === last && sample.time < w.end);
    if (index < 0) return null;
    const window = windows[index];
    windows[index] = { ...window, samples: window.samples.concat(sample) };
    const extended = samples.concat(sample);
    series.set(key, Array.isArray(bucket) ? extended : { ...bucket, samples: extended });
  }
  cache.meter = { ...prior, live: live.slice(), series, windows };
  return cache.meter;
}
