// Reconstruct the provider's counter periods from chronological readings.
// Tolerances for grouping a schedule are deliberately wider than for measuring one turn.
export const BEFORE_MS = 180_000;
export const RESET_JITTER_MS = 2000;
export const CROSS_RESET_MAX_BLIND_MS = 120_000;
export const AGY_REPLICA_JITTER_PP = 1;
const PREMATURE_SWITCH_MS = 120_000;
const WEEKLY_RESET_JITTER_MS = 15 * 60_000;
const STALE_ROLLOUT_ECHO_SPAN_MS = 15 * 60_000;
const STALE_ROLLOUT_ECHO_MAX_BURST = 20;

// Consecutive readings usually share a reset. Keep only the previous ISO string
// in this scan, never attach state to samples or retain it between accounts.
export function createResetReader() {
  let last;
  let timestamp = NaN;
  return iso => {
    if (iso !== last) {
      last = iso;
      timestamp = Date.parse(iso);
    }
    return timestamp;
  };
}

export function activatesFromIdle(before, after, oldReset, newReset, elapsed, observedAt) {
  return before === 0 && after > 0 && Number.isFinite(newReset) && newReset > observedAt
    && (!Number.isFinite(oldReset) || oldReset <= observedAt
      || (newReset >= oldReset && newReset - oldReset <= elapsed + PREMATURE_SWITCH_MS));
}

export function lowerBound(samples, time, low = 0, high = samples.length) {
  while (low < high) {
    const middle = (low + high) >>> 1;
    if (samples[middle].time < time) low = middle + 1;
    else high = middle;
  }
  return low;
}

export function periodResetJitterMs(minutes) {
  return minutes >= 1440 ? WEEKLY_RESET_JITTER_MS : PREMATURE_SWITCH_MS;
}

function samePlan(a, b) {
  if (a === b || !a || !b) return true;
  return String(a).toLowerCase() === String(b).toLowerCase();
}

function sameReading(a, b) {
  return a?.usedPercent > 0 && a.usedPercent === b.usedPercent && a.resetsAt === b.resetsAt
    && a.plan === b.plan && a.accountComparable !== false && b.accountComparable !== false
    && b.time > a.time && b.time - a.time <= CROSS_RESET_MAX_BLIND_MS && Date.parse(a.resetsAt) > b.time;
}

// Use two matching, nearby readings as anchors. This also protects
// endpoints: a lagging rollout must not become the baseline of the next turn.
export function filterCodexEchoes(samples) {
  if (samples[0]?.pool !== 'codex') return samples;
  const skip = new Set();
  let previous = -1, before = -1;
  for (let i = 0; i < samples.length; i++) {
    const s = samples[i];
    // Concurrent sessions can flush a one-tick-old copy of the counter
    // just as a turn ends. Require an immediate return to the same value.
    if (s.source === 'rollout' && s.accountComparable !== false) {
      const a = samples[i - 1], b = samples[i + 1];
      if (a?.source === 'rollout' && b?.source === 'rollout' && a.usedPercent - s.usedPercent === 1
          && a.time < s.time && s.time < b.time && b.time - s.time <= 2_000
          && a.plan === s.plan && a.resetsAt === s.resetsAt && sameReading(a, b)) skip.add(s);
    }
    if (s.source !== 'app-server') continue;
    const last = samples[previous];
    if (sameReading(last, s)) {
      for (let j = previous + 1; j < i; j++) {
        const row = samples[j];
        if (row.source === 'rollout' && row.accountComparable !== false && row.usedPercent < s.usedPercent && row.plan === s.plan
            && row.resetsAt === s.resetsAt && row.time > last.time && row.time < s.time) skip.add(row);
      }
    } else if (s.minutes === 10080 && last?.usedPercent === 0 && last.accountComparable !== false
        && last.plan === s.plan && sameReading(samples[before], s)
        && samples[before].time < last.time && last.time < s.time
        && Date.parse(last.resetsAt) > Date.parse(s.resetsAt) + WEEKLY_RESET_JITTER_MS) {
      // A single idle week sometimes appears between reads of the old one.
      // Keep a reset corroborated by any other source.
      const confirmed = samples.slice(before + 1, i).some(row => row !== last
        && Math.abs(Date.parse(row.resetsAt) - Date.parse(last.resetsAt)) <= WEEKLY_RESET_JITTER_MS);
      if (!confirmed) skip.add(last);
    }
    before = previous;
    previous = i;
  }
  return skip.size ? samples.filter(s => !skip.has(s)) : samples;
}

function isPrematureResetJump(prevReset, prevUsed, nextReset, nextUsed, nextTime, minutes) {
  if (!Number.isFinite(prevReset) || !Number.isFinite(nextReset)) return false;
  const jitterMs = periodResetJitterMs(minutes);
  if (!(prevReset > nextTime + jitterMs)) return false;
  if (Math.abs(nextReset - prevReset) <= jitterMs) return false;
  // Idle 5h windows slide forward while usedPercent === 0; only flag when active usage existed.
  if (minutes === 300) return prevUsed > 0 && nextUsed > 0;
  return prevUsed > 0;
}

function dropStaleRolloutEchoes(rawReadings, jitterMs) {
  if (rawReadings.length < 3) return rawReadings;
  const cleaned = [];
  for (let i = 0; i < rawReadings.length; i++) {
    const item = rawReadings[i];
    const prev = cleaned.at(-1);
    if (prev && item.sample.source === 'rollout'
        && item.reset < prev.reset - jitterMs
        && samePlan(item.sample.plan, prev.sample.plan)) {
      // Look ahead past a short interleaved burst of stale rollout echoes from an older open session.
      let j = i + 1;
      while (j < rawReadings.length && j - i < STALE_ROLLOUT_ECHO_MAX_BURST
          && rawReadings[j].sample.source === 'rollout'
          && rawReadings[j].reset < prev.reset - jitterMs) {
        j++;
      }
      const after = rawReadings[j];
      if (after && Math.abs(after.reset - prev.reset) <= jitterMs
          && (after.sample.time - prev.sample.time) <= STALE_ROLLOUT_ECHO_SPAN_MS
          && samePlan(after.sample.plan, prev.sample.plan)) {
        i = j - 1;
        continue;
      }
    }
    cleaned.push(item);
  }
  return cleaned;
}

function findPeriodForReset(periods, reset, jitterMs) {
  if (!periods.length) return null;
  let idx = lowerBound(periods, reset - jitterMs);
  if (idx > 0 && reset <= periods[idx - 1].maxReset + jitterMs) idx--;
  const period = periods[idx];
  if (period && reset >= period.time - jitterMs && reset <= period.maxReset + jitterMs) return period;
  return null;
}

function readingRegimes(samples, minutes, jitterMs) {
  const duration = minutes * 60_000;
  const readings = [];
  const parseReset = createResetReader();
  for (const sample of samples) {
    const reset = parseReset(sample.resetsAt);
    if (sample.time >= reset - duration - jitterMs && sample.time < reset) readings.push({ sample, reset });
  }

  // Keep disjoint episodes separate even when a later one reuses an earlier reset.
  const regimes = [[]];
  let lastActiveReset = NaN;
  let lastActiveUsed = 0;
  let lastPlan = null;
  for (const item of dropStaleRolloutEchoes(readings, jitterMs)) {
    const { sample, reset } = item;
    if (!samePlan(sample.plan, lastPlan)
        || isPrematureResetJump(lastActiveReset, lastActiveUsed, reset, sample.usedPercent, sample.time, minutes)) {
      regimes.push([]);
    }
    if (sample.usedPercent > 0 || minutes !== 300) {
      lastActiveReset = reset;
      lastActiveUsed = sample.usedPercent;
    }
    if (sample.plan) lastPlan = sample.plan;
    regimes.at(-1).push(item);
  }
  return regimes;
}

// The last idle reading can cover the first prompt in a newly activated 5h window.
function attachIdleAnchors(periods, group) {
  const idleZeros = group.filter(r => r.sample.usedPercent === 0).map(r => r.sample);
  for (const period of periods) {
    if (!period.samples.length || period.samples[0].usedPercent <= 0) continue;
    const firstPos = period.samples[0];
    let anchor = null;
    for (let i = lowerBound(idleZeros, firstPos.time) - 1; i >= 0; i--) {
      const z = idleZeros[i];
      if (firstPos.time - z.time > BEFORE_MS + 120_000) break;
      const reset = Date.parse(z.resetsAt);
      if (reset <= period.time + RESET_JITTER_MS
          && (period.time - reset) <= (firstPos.time - z.time) + 120_000) {
        anchor = z;
        break;
      }
    }
    if (anchor && !period.samples.includes(anchor)) {
      period.samples.unshift(anchor);
      period.start = Math.min(period.start, anchor.time);
    }
  }
}

// A provider can refill the allowance without changing the scheduled deadline.
// Require two distinct official readings of the lower counter, starting at zero.
// A repeated response or a stale session log alone cannot confirm a refill.
function appendCounterSegments(confirmed, period) {
  const { samples } = period;
  let first = 0;
  let previous, zeroIndex = -1;
  const segment = () => first === 0 ? period : {
    ...period, start: samples[first].time, episode: `${period.episode}-refill-${samples[first].time}`,
  };
  for (let i = 0; i < samples.length; i++) {
    const row = samples[i];
    if (row.source !== 'agy-cli' && row.source !== 'app-server') continue;
    const noise = row.source === 'agy-cli' ? AGY_REPLICA_JITTER_PP : 0;
    if (row.accountComparable === false) {
      previous = undefined;
      zeroIndex = -1;
      continue;
    }
    if (zeroIndex !== -1) {
      const zero = samples[zeroIndex];
      if (row.time === zero.time && row.usedPercent === 0) continue;
      if (row.source === zero.source && row.time > zero.time && row.time - zero.time <= BEFORE_MS
          && row.usedPercent + noise < previous.usedPercent) {
        const gap = zero.time - previous.time > CROSS_RESET_MAX_BLIND_MS;
        const from = new Date(previous.time).toISOString();
        const to = new Date(zero.time).toISOString();
        confirmed.push({
          ...segment(), samples: samples.slice(first, zeroIndex), end: zero.time,
          ...(gap ? { earlyResetRange: { from, to } } : { earlyResetObservedAt: to }),
        });
        first = zeroIndex;
      }
      zeroIndex = -1;
    } else if (row.usedPercent === 0 && previous?.usedPercent > noise && row.source === previous.source
        && row.time > previous.time && row.time < period.time - RESET_JITTER_MS) {
      zeroIndex = i;
      continue;
    }
    previous = row;
  }
  confirmed.push(first === 0 ? period : { ...segment(), samples: samples.slice(first) });
}

function appendConfirmedPeriods(confirmed, periods, minutes) {
  for (const period of periods) {
    const segments = [];
    for (const sample of period.samples) {
      let active = segments.at(-1);
      if (!active || !samePlan(sample.plan, active.plan)) {
        if (active) active.end = sample.time;
        active = {
          ...period, episode: period.regimeId > 0 ? `${period.regimeId}-${segments.length}` : segments.length, plan: sample.plan,
          start: active ? sample.time : period.start, samples: [],
        };
        segments.push(active);
      }
      active.plan ??= sample.plan;
      active.samples.push(sample);
    }
    for (const segment of segments) {
      if (segment.samples.some(sample => sample.usedPercent > 0) ||
          (minutes !== 300 && (segment.samples.at(-1)?.time - segment.samples[0]?.time) > RESET_JITTER_MS)) {
        appendCounterSegments(confirmed, segment);
      }
    }
  }
}

// Extending an already confirmed, positive counter cannot form a new
// period if the plan and deadline stay fixed. A pending official zero
// is an exception: its next poll may confirm a refill.
function extendPeriods(previous, samples, minutes) {
  const { readings, periods } = previous;
  if (readings === samples) return periods;
  if (readings.length > samples.length) return;
  for (let i = 0; i < readings.length; i++) if (readings[i] !== samples[i]) return;
  if (samples.length === readings.length) return periods;
  const period = periods.at(-1), last = readings.at(-1);
  if (!last || period?.samples.at(-1) !== last || !(last.usedPercent > 0)) return;
  const reset = Date.parse(last.resetsAt);
  if (!(last.time >= reset - minutes * 60_000 && last.time < reset)) return;
  let time = last.time;
  for (let i = readings.length; i < samples.length; i++) {
    const row = samples[i];
    if (row.resetsAt !== last.resetsAt || row.plan !== last.plan || !(row.usedPercent > 0)
        || row.time <= time || row.time >= reset) return;
    time = row.time;
  }
  for (let i = period.samples.length - 1; i >= 0; i--) {
    const row = period.samples[i];
    if (row.source !== 'agy-cli' && row.source !== 'app-server') continue;
    if (row.usedPercent === 0) return;
    break;
  }
  const extended = { ...period, samples: period.samples.concat(samples.slice(readings.length)) };
  return periods.with(-1, extended);
}

export function quotaPeriods(samples, minutes, cache, key = minutes) {
  const previous = cache?.get(key);
  const periods = (previous && extendPeriods(previous, samples, minutes)) ?? reconstructPeriods(samples, minutes);
  cache?.set(key, { readings: samples, periods });
  return periods;
}

function reconstructPeriods(samples, minutes) {
  const duration = minutes * 60_000;
  const jitterMs = periodResetJitterMs(minutes);
  const confirmed = [];
  for (const [regimeId, group] of readingRegimes(samples, minutes, jitterMs).entries()) {
    const resets = new Set();
    for (const { sample, reset } of group) {
      if (minutes !== 300 || sample.usedPercent > 0) resets.add(reset);
    }
    const periods = [];
    for (const reset of [...resets].sort((a, b) => a - b)) {
      const last = periods.at(-1);
      if (!last || reset - last.maxReset > jitterMs) {
        periods.push({ time: reset, maxReset: reset, start: reset - duration, end: reset, samples: [], regimeId });
      } else {
        last.maxReset = Math.max(last.maxReset, reset);
      }
    }
    let previousReset, period;
    for (const { sample, reset } of group) {
      if (previousReset !== reset) {
        previousReset = reset;
        period = findPeriodForReset(periods, reset, jitterMs);
      }
      if (period && sample.time >= period.start - jitterMs) {
        period.samples.push(sample);
        period.start = Math.min(period.start, sample.time);
        period.end = Math.max(period.end, reset);
      }
    }
    if (minutes === 300) attachIdleAnchors(periods, group);
    appendConfirmedPeriods(confirmed, periods, minutes);
  }
  confirmed.sort((a, b) => a.samples[0].time - b.samples[0].time);
  for (let index = 1; index < confirmed.length; index++) {
    const previous = confirmed[index - 1];
    const next = confirmed[index];
    if (previous.end <= next.start) continue;
    // When the provider changes the schedule early, use the new nominal start
    // unless we still have readings of the older window after that time.
    const before = previous.samples.at(-1);
    const after = next.samples[0];
    // A shorter period alone can also be a plan change or a gap in monitoring.
    // Only label a reset when the new counter is actually seen at zero.
    if (before.usedPercent > 0 && after.usedPercent === 0 && samePlan(previous.plan, next.plan)
        && before.accountComparable !== false && after.accountComparable !== false
        && after.time > before.time && after.time - before.time <= CROSS_RESET_MAX_BLIND_MS
        && after.time + jitterMs < previous.time && next.time > previous.time + jitterMs) {
      previous.earlyResetObservedAt = new Date(after.time).toISOString();
    }
    next.start = Math.max(next.start, Math.min(before.time + 1, after.time));
    previous.end = Math.min(previous.end, next.start);
  }
  return confirmed;
}
