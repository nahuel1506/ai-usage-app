
const WINDOWS = [300, 10080];
const BEFORE_MS = 180_000;
const AFTER_MS = 90_000;

function point(sample) {
  return {
    at: new Date(sample.time).toISOString(),
    usedPercent: sample.usedPercent,
    source: sample.source,
    ...(sample.recorded ? { recorded: true } : {}),
  };
}

export function liveQuotaPoints(captures, accountId) {
  if (!accountId) return [];
  return captures
    .filter(capture => capture.accountId === accountId)
    .flatMap(({ sample }) => sample.windows.map(window => ({
      ...window, time: Date.parse(sample.observedAt), scope: 'same',
      plan: sample.plan, source: 'app-server',
    })));
}

function dedupeSortedSamples(samples, preferAgy) {
  samples.sort((left, right) => left.time - right.time ||
    Number(right.source === 'app-server' || (preferAgy && right.source === 'agy-cli'))
      - Number(left.source === 'app-server' || (preferAgy && left.source === 'agy-cli')));
  // Equal timestamps and equal readings are duplicates; differing readings remain visible to the checks.
  const seen = new Set();
  return samples.filter(sample => {
    const key = `${sample.time}\0${sample.resetsAt ?? ''}\0${sample.usedPercent}\0${sample.plan ?? ''}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

export function quotaObservations(history, live, until, options = {}) {
  const snapshots = history.snapshots ?? [];
  if (Array.isArray(options.buckets)) {
    const series = new Map(options.buckets.map(b => [`${b.pool}/${b.minutes}`, { pool: b.pool, minutes: b.minutes, samples: [] }]));
    const pushBucket = sample => {
      if (sample.scope !== 'same' || !Number.isFinite(sample.time) || sample.time > until) return;
      const entry = series.get(`${sample.pool}/${sample.minutes}`);
      if (entry) entry.samples.push(sample);
    };
    for (const sample of snapshots) pushBucket(sample);
    for (const sample of live) pushBucket(sample);
    for (const entry of series.values()) entry.samples = dedupeSortedSamples(entry.samples, true);
    return series;
  }

  const targetPool = options.pool === undefined ? 'codex' : options.pool;
  const targetWindows = options.windows ?? WINDOWS;
  const series = new Map(targetWindows.map(minutes => [minutes, []]));
  const pushWindow = sample => {
    if (sample.scope !== 'same' || (targetPool !== null && sample.pool !== targetPool) || !series.has(sample.minutes)
        || !Number.isFinite(sample.time) || sample.time > until) return;
    series.get(sample.minutes).push(sample);
  };
  for (const sample of snapshots) pushWindow(sample);
  for (const sample of live) pushWindow(sample);
  for (const [minutes, samples] of series) series.set(minutes, dedupeSortedSamples(samples, false));
  return series;
}

export function antigravityRequestPool(req, turn) {
  const model = req.model ?? (turn?.models?.length === 1 ? turn.models[0] : '');
  return /gemini/i.test(model) ? 'gemini' : /claude|gpt/i.test(model) ? 'claude_gpt' : null;
}

function buildTurnIndex(history) {
  const { turns } = history;
  const pools = new Map();
  for (const req of history.requests?.values() ?? []) {
    const pool = antigravityRequestPool(req, turns.get(req.turn));
    pools.set(req.turn, pools.has(req.turn) && pools.get(req.turn) !== pool ? null : pool);
  }
  const list = [];
  for (const turn of turns.values()) {
    list.push({
      key: turn.key,
      pool: pools.get(turn.key),
      start: turn.started ?? turn.first,
      end: turn.ended ?? turn.last,
    });
  }
  list.sort((a, b) => a.start - b.start);
  const maxEnd = [];
  let previous = -Infinity;
  for (const turn of list) {
    previous = Math.max(previous, turn.end ?? -Infinity);
    maxEnd.push(previous);
  }
  return { list, maxEnd, coverage: history.coverage };
}

const turnIndexCache = new WeakMap();

function getTurnIndex(history) {
  let index = turnIndexCache.get(history);
  if (!index) {
    index = buildTurnIndex(history);
    turnIndexCache.set(history, index);
  }
  return index;
}

function overlappingTurns({ list, maxEnd }, members, from, to, pool) {
  let low = 0;
  let high = maxEnd.length;
  while (low < high) {
    const mid = (low + high) >>> 1;
    if (maxEnd[mid] <= from) low = mid + 1;
    else high = mid;
  }
  let count = 0;
  for (let i = low; i < list.length; i++) {
    const item = list[i];
    if (item.start > to) break;
    if (item.end > from && !members.has(item.key) && (!pool || !item.pool || item.pool === pool)) count++;
  }
  return count;
}

function findNextStart({ list }, members, end, pool) {
  let low = 0;
  let high = list.length;
  while (low < high) {
    const mid = (low + high) >>> 1;
    if (list[mid].start < end) low = mid + 1;
    else high = mid;
  }
  for (let i = low; i < list.length; i++) {
    const item = list[i];
    if (!members.has(item.key) && (!pool || !item.pool || item.pool === pool)) return item.start;
  }
  return Infinity;
}

function lowerBound(samples, time, low = 0, high = samples.length) {
  while (low < high) {
    const middle = (low + high) >>> 1;
    if (samples[middle].time < time) low = middle + 1;
    else high = middle;
  }
  return low;
}

function latestReadingInRange(samples, low, high) {
  if (high <= low) return undefined;
  // The series places official account readings first at a given timestamp.
  return samples[lowerBound(samples, samples[high - 1].time, low, high)];
}

function latestReading(samples) {
  return latestReadingInRange(samples, 0, samples.length);
}

function turnBounds(turn) {
  const start = turn.startedAt ? Date.parse(turn.startedAt) : turn.firstRequest;
  const end = turn.endedAt ? Math.max(Date.parse(turn.endedAt), turn.lastRequest) : turn.lastRequest;
  return { start, end };
}

function hasCoverageGap(coverage, from) {
  if (!coverage) return false;
  if (coverage.quotaGapUnknown) return true;
  if (Object.hasOwn(coverage, 'quotaGapThrough'))
    return Number.isFinite(coverage.quotaGapThrough) && from <= coverage.quotaGapThrough;
  return (coverage.discoveredFiles ?? 0) > (coverage.scannedFiles ?? 0)
    || coverage.truncatedFiles > 0 || coverage.skippedFiles > 0 || coverage.malformedLines > 0;
}

// A gap or an overlapping turn without a matching span leaves part of the
// account drop unexplained. Do not give it to the remaining visible chats.
export function coversSharedInterval(history, members, from, to, pool) {
  return !hasCoverageGap(history.coverage, from)
    && !overlappingTurns(getTurnIndex(history), members, from, to, pool === 'codex' ? null : pool);
}

const RESET_JITTER_MS = 2000;
const AGY_REPLICA_JITTER_PP = 1.0;
const PREMATURE_SWITCH_MS = 120_000;
const WEEKLY_RESET_JITTER_MS = 15 * 60_000;
const STALE_ROLLOUT_ECHO_SPAN_MS = 15 * 60_000;
const STALE_ROLLOUT_ECHO_MAX_BURST = 20;
const CROSS_RESET_MAX_BLIND_MS = 120_000;
const CROSS_RESET_EXACT_GAP_MS = 95_000;

function periodResetJitterMs(minutes) {
  return minutes >= 1440 ? WEEKLY_RESET_JITTER_MS : PREMATURE_SWITCH_MS;
}

function samePlan(a, b) {
  if (!a || !b) return true;
  return String(a).toLowerCase() === String(b).toLowerCase();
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

function measureWindow(minutes, samples, turn, turnIndex, pool = null) {
  const members = turn.members ?? new Set([turn.reference]);
  const { start, end } = turnBounds(turn);
  const relStart = lowerBound(samples, start - BEFORE_MS);
  const relEnd = lowerBound(samples, end + AFTER_MS + 1, relStart);
  const beforeEnd = lowerBound(samples, start + 1, relStart, relEnd);
  const before = latestReadingInRange(samples, relStart, beforeEnd);
  const afterStart = lowerBound(samples, end, relStart, relEnd);
  const nextStart = findNextStart(turnIndex, members, end, pool);
  const beforeNextEnd = lowerBound(samples, nextStart, afterStart, relEnd);
  const after = latestReadingInRange(samples, afterStart, beforeNextEnd)
    ?? (afterStart < relEnd ? samples[afterStart] : undefined);
  const insideStart = lowerBound(samples, start, relStart, relEnd);
  const insideEnd = lowerBound(samples, end + 1, insideStart, relEnd);
  const left = before ?? (insideStart < insideEnd ? samples[insideStart] : undefined);
  const right = after ?? latestReadingInRange(samples, insideStart, insideEnd);
  const result = {
    ...(pool ? { pool } : {}),
    minutes, status: 'unavailable', deltaPp: null, before: left ? point(left) : null,
    after: right && right.time !== left?.time ? point(right) : null,
    hasStart: Boolean(turn.startedAt && before), hasEnd: Boolean(turn.endedAt && after),
    otherTurns: 0,
  };
  if (!left || !right || left.time >= right.time) return result;
  if (left.accountComparable === false || right.accountComparable === false) return result;
  if (left.plan && right.plan && left.plan !== right.plan) return { ...result, status: 'discontinuity' };

  const reset = Date.parse(left.resetsAt);
  const rightReset = Date.parse(right.resetsAt);
  const agyEndpoints = left.source === 'agy-cli' && right.source === 'agy-cli';
  const intervalStart = lowerBound(samples, left.time, relStart, relEnd);
  const intervalEnd = lowerBound(samples, right.time + 1, intervalStart, relEnd);
  const intervalRows = [];
  for (let i = intervalStart; i < intervalEnd; i++) {
    const row = samples[i];
    if (agyEndpoints && row.source !== 'agy-cli') continue;
    if (left.plan && row.plan && left.plan !== row.plan) return { ...result, status: 'discontinuity' };
    intervalRows.push(row);
  }

  // Case 1: Fresh window activation from idle 0% (first prompt after a reset where resetsAt slid or locked).
  const isFreshStart = left.usedPercent === 0 && right.usedPercent > 0
    && Number.isFinite(rightReset) && rightReset > right.time
    && (!Number.isFinite(reset)
      || reset <= right.time
      || (rightReset >= reset && (rightReset - reset) <= (right.time - left.time) + 120_000));
  if (isFreshStart && (!Number.isFinite(reset) || Math.abs(rightReset - reset) > RESET_JITTER_MS || reset <= right.time)) {
    let sawPositive = false;
    let fluctuated = false;
    const usedBySource = new Map();
    let validFresh = true;
    for (const row of intervalRows) {
      const rReset = Date.parse(row.resetsAt);
      if (row.usedPercent === 0) {
        if (sawPositive) { validFresh = false; break; }
        continue;
      }
      sawPositive = true;
      const decreased = row.usedPercent < (usedBySource.get(row.source) ?? -Infinity);
      fluctuated ||= decreased;
      if (!Number.isFinite(rReset) || Math.abs(rReset - rightReset) > RESET_JITTER_MS || rReset <= row.time
          || (decreased && !agyEndpoints)) {
        validFresh = false;
        break;
      }
      usedBySource.set(row.source, row.usedPercent);
    }
    if (validFresh && sawPositive) {
      const deltaPp = Number(right.usedPercent.toFixed(6));
      const otherTurns = overlappingTurns(turnIndex, members, left.time, right.time, pool);
      const status = !result.hasStart || !result.hasEnd ? 'partial' : otherTurns ? 'shared' : 'observed';
      if (!otherTurns && hasCoverageGap(turnIndex.coverage, left.time))
        return { ...result, status: 'coverage-incomplete', resetsAt: right.resetsAt, plan: right.plan ?? left.plan };
      return {
        ...result, status, deltaPp, otherTurns, activatedFromIdle: true, resetsAt: right.resetsAt, plan: right.plan ?? left.plan,
        ...(fluctuated ? { fluctuated: true } : {}),
      };
    }
  }

  // Case 2: Genuine scheduled reset occurred strictly between left.time and right.time.
  const minWindowSpanMs = Math.max(60_000, (minutes - 5) * 60_000);
  const isScheduledReset = Number.isFinite(reset) && Number.isFinite(rightReset)
    && left.time < reset && reset <= right.time && rightReset > right.time
    && (rightReset - reset) >= minWindowSpanMs;
  if (isScheduledReset) {
    let prePeak = left.usedPercent;
    let lastPreTime = left.time;
    let enteredNewWindow = false;
    let fluctuated = false;
    const oldUsedBySource = new Map();
    const newUsedBySource = new Map();
    let validCross = true;
    for (const row of intervalRows) {
      const rReset = Date.parse(row.resetsAt);
      const inOld = Number.isFinite(rReset) && Math.abs(rReset - reset) <= RESET_JITTER_MS && row.time <= reset + 5000;
      const inNew = Number.isFinite(rReset) && Math.abs(rReset - rightReset) <= RESET_JITTER_MS && row.time >= reset - 5000;
      const isIdleBetween = row.usedPercent === 0 && row.time >= reset - RESET_JITTER_MS;
      if (inOld && !enteredNewWindow) {
        const decreased = row.usedPercent < (oldUsedBySource.get(row.source) ?? -Infinity);
        fluctuated ||= decreased;
        if (decreased && !agyEndpoints) { validCross = false; break; }
        oldUsedBySource.set(row.source, row.usedPercent);
        if (row.usedPercent > prePeak) prePeak = row.usedPercent;
        if (row.time > lastPreTime) lastPreTime = row.time;
      } else if (inNew) {
        enteredNewWindow = true;
        const decreased = row.usedPercent < (newUsedBySource.get(row.source) ?? -Infinity);
        fluctuated ||= decreased;
        if (decreased && !agyEndpoints) { validCross = false; break; }
        newUsedBySource.set(row.source, row.usedPercent);
      } else if (isIdleBetween) {
        enteredNewWindow = true;
      } else {
        validCross = false;
        break;
      }
    }
    const preGapMs = Math.max(0, reset - lastPreTime);
    if (validCross && enteredNewWindow && preGapMs <= CROSS_RESET_MAX_BLIND_MS) {
      const preDrop = Math.max(0, prePeak - left.usedPercent);
      const postDrop = Math.max(0, right.usedPercent);
      const deltaPp = Number((preDrop + postDrop).toFixed(6));
      const otherTurns = overlappingTurns(turnIndex, members, left.time, right.time, pool);
      const tightPre = preGapMs <= CROSS_RESET_EXACT_GAP_MS && prePeak < 99.9;
      const status = !result.hasStart || !result.hasEnd || !tightPre ? 'partial' : otherTurns ? 'shared' : 'observed';
      if (!otherTurns && hasCoverageGap(turnIndex.coverage, left.time))
        return { ...result, status: 'coverage-incomplete', resetsAt: right.resetsAt, plan: right.plan ?? left.plan };
      return {
        ...result, status, deltaPp, otherTurns, crossedReset: true, resetsAt: right.resetsAt, plan: right.plan ?? left.plan,
        ...(fluctuated ? { fluctuated: true } : {}),
      };
    }
    return { ...result, status: 'discontinuity' };
  }

  // Case 3: Standard single-window measurement.
  const usedBySource = new Map();
  let fluctuated = false;
  if (right.usedPercent < left.usedPercent) {
    const minorAgyJitter = agyEndpoints
      && Number.isFinite(reset) && Number.isFinite(rightReset)
      && Math.abs(rightReset - reset) <= RESET_JITTER_MS
      && rightReset > right.time
      && (left.usedPercent - right.usedPercent) <= AGY_REPLICA_JITTER_PP;
    if (!minorAgyJitter) return { ...result, status: 'discontinuity' };
    fluctuated = true;
  }

  for (const [index, row] of intervalRows.entries()) {
    const nextReset = Date.parse(row.resetsAt);
    const previous = usedBySource.get(row.source);
    const decreased = row.usedPercent < previous?.usedPercent;
    // Concurrent Codex streams sometimes repeat an older integer value. Only
    // accept a short, bounded echo confirmed within this very measurement.
    const echo = decreased && row.source === 'rollout' && previous.usedPercent - row.usedPercent === 1
      && intervalRows.slice(index + 1, index + 5).some(next => next.source === 'rollout'
        && next.time - previous.time <= 45_000 && next.usedPercent === previous.usedPercent);
    fluctuated ||= decreased;
    const differs = !Number.isFinite(reset) || !Number.isFinite(nextReset) ||
      Math.abs(nextReset - reset) > RESET_JITTER_MS || nextReset <= row.time ||
      (decreased && !agyEndpoints && !echo);
    if (differs) return { ...result, status: 'discontinuity' };
    if (!echo) usedBySource.set(row.source, row);
  }

  const deltaPp = Number(Math.max(0, right.usedPercent - left.usedPercent).toFixed(6));
  const otherTurns = overlappingTurns(turnIndex, members, left.time, right.time, pool);
  const status = !result.hasStart || !result.hasEnd ? 'partial' : otherTurns ? 'shared' : 'observed';
  if (!otherTurns && hasCoverageGap(turnIndex.coverage, left.time))
    return { ...result, status: 'coverage-incomplete', resetsAt: left.resetsAt, plan: right.plan ?? left.plan };
  return { ...result, status, deltaPp, otherTurns, resetsAt: left.resetsAt, plan: right.plan ?? left.plan, ...(fluctuated ? { fluctuated: true } : {}) };
}

export function interactionQuota(series, turn, history) {
  const turnIndex = getTurnIndex(history);
  return [...series].map(([key, value]) =>
    Array.isArray(value)
      ? measureWindow(key, value, turn, turnIndex)
      : turn.pool === value.pool ? measureWindow(value.minutes, value.samples, turn, turnIndex, value.pool) : null).filter(Boolean);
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

function quotaPeriods(samples, minutes) {
  const duration = minutes * 60_000;
  const jitterMs = periodResetJitterMs(minutes);
  const rawReadings = dropStaleRolloutEchoes(samples.flatMap(sample => {
    const reset = Date.parse(sample.resetsAt);
    return sample.time >= reset - duration - jitterMs && sample.time < reset ? [{ sample, reset }] : [];
  }), jitterMs);

  // Tag chronological regimes so premature reset jumps (e.g., switching accounts back and forth)
  // never merge disjoint episodes that happen to share a future resetsAt timestamp.
  let regime = 0;
  let lastActiveReset = NaN;
  let lastActiveUsed = 0;
  let lastPlan = null;
  const readings = [];
  for (const item of rawReadings) {
    const { sample, reset } = item;
    if (!samePlan(sample.plan, lastPlan)
        || isPrematureResetJump(lastActiveReset, lastActiveUsed, reset, sample.usedPercent, sample.time, minutes)) {
      regime++;
    }
    if (sample.usedPercent > 0 || minutes !== 300) {
      lastActiveReset = reset;
      lastActiveUsed = sample.usedPercent;
    }
    if (sample.plan) lastPlan = sample.plan;
    readings.push({ sample, reset, regime });
  }

  const regimeGroups = new Map();
  for (const r of readings) {
    let bucket = regimeGroups.get(r.regime);
    if (!bucket) { bucket = []; regimeGroups.set(r.regime, bucket); }
    bucket.push(r);
  }

  const confirmed = [];
  for (const [regimeId, group] of regimeGroups) {
    const resets = [...new Set(group
      .filter(({ sample }) => minutes !== 300 || sample.usedPercent > 0)
      .map(({ reset }) => reset))].sort((a, b) => a - b);
    const periods = [];
    for (const reset of resets) {
      const last = periods.at(-1);
      if (!last || reset - last.maxReset > jitterMs) {
        periods.push({ time: reset, maxReset: reset, start: reset - duration, end: reset, samples: [], regimeId });
      } else {
        last.maxReset = Math.max(last.maxReset, reset);
      }
    }
    for (const { sample, reset } of group) {
      const period = findPeriodForReset(periods, reset, jitterMs);
      if (period && sample.time >= period.start - jitterMs) {
        period.samples.push(sample);
        period.start = Math.min(period.start, sample.time);
        period.end = Math.max(period.end, reset);
      }
    }
    // Attach the most recent idle 0% anchor right before a fresh 5h window activation so the first
    // prompt after a reset is also measured cleanly inside its confirmed period.
    if (minutes === 300) {
      const idleZeros = group.filter(r => r.sample.usedPercent === 0);
      for (const period of periods) {
        if (!period.samples.length || period.samples[0].usedPercent <= 0) continue;
        const firstPos = period.samples[0];
        let anchor = null;
        for (let i = idleZeros.length - 1; i >= 0; i--) {
          const z = idleZeros[i];
          if (z.sample.time >= firstPos.time) continue;
          if (firstPos.time - z.sample.time > BEFORE_MS + 120_000) break;
          if (z.reset <= period.time + RESET_JITTER_MS
              && (period.time - z.reset) <= (firstPos.time - z.sample.time) + 120_000) {
            anchor = z.sample;
            break;
          }
        }
        if (anchor && !period.samples.includes(anchor)) {
          period.samples.unshift(anchor);
          period.start = Math.min(period.start, anchor.time);
        }
      }
    }
    for (const period of periods) {
      const segments = [];
      for (const sample of period.samples) {
        let active = segments.at(-1);
        if (!active || !samePlan(sample.plan, active.plan)) {
          if (active) active.end = sample.time;
          active = {
            ...period, episode: regimeId > 0 ? `${regimeId}-${segments.length}` : segments.length, plan: sample.plan,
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
          confirmed.push(segment);
        }
      }
    }
  }
  confirmed.sort((a, b) => a.samples[0].time - b.samples[0].time);
  for (let index = 1; index < confirmed.length; index++) {
    const previous = confirmed[index - 1];
    const next = confirmed[index];
    if (previous.end <= next.start) continue;
    // When the provider changes the schedule early, use the new nominal start
    // unless we still have readings of the older window after that time.
    const lastPrevious = previous.samples.at(-1).time;
    const firstNext = next.samples[0].time;
    next.start = Math.max(next.start, Math.min(lastPrevious + 1, firstNext));
    previous.end = Math.min(previous.end, next.start);
  }
  return confirmed;
}

function measurePeriod(period, turns, turnIndex, from = period.start, to = period.end) {
  const samples = period.samples.slice(lowerBound(period.samples, from), lowerBound(period.samples, to));
  const records = turns.filter(turn => turn.end >= from && turn.start < to).map(turn => {
    const impact = measureWindow(period.minutes, samples, turn, turnIndex, period.pool === 'codex' ? null : period.pool);
    const compatibleTotal = !(impact.after?.usedPercent > period.usedPct);
    const measured = Number.isFinite(impact.deltaPp) && !impact.otherTurns && compatibleTotal;
    return { turn, impact, measured, compatibleTotal };
  });
  const measured = records.filter(record => record.measured);
  const rejectOverlaps = (start, end, candidates) => {
    let furthest = null;
    for (const record of candidates.sort((a, b) => start(a) - start(b))) {
      if (furthest && start(record) < end(furthest)) {
        furthest.measured = false;
        record.measured = false;
      }
      if (!furthest || end(record) > end(furthest)) furthest = record;
    }
  };
  // Adjacent readings can coincide. A span of either time or used quota can only contribute once.
  rejectOverlaps(r => Date.parse(r.impact.before.at), r => Date.parse(r.impact.after.at), measured);
  rejectOverlaps(r => r.impact.before.usedPercent, r => r.impact.after.usedPercent,
    measured.filter(r => r.measured && r.impact.deltaPp > 0));
  return records.map(({ turn, impact, measured, compatibleTotal }) => {
    const status = !compatibleTotal ? 'discontinuity'
      : impact.otherTurns || (!measured && Number.isFinite(impact.deltaPp)) ? 'shared'
      : impact.fluctuated ? 'partial' : impact.status;
    const deltaPp = measured ? impact.deltaPp : null;
    return {
      reference: turn.reference, session: turn.session, question: turn.question,
      status, deltaPp, impact: { ...impact, status, deltaPp },
      ...(status === 'shared' && compatibleTotal && !impact.crossedReset && Number.isFinite(impact.deltaPp)
        ? { accountDeltaPp: impact.deltaPp } : {}),
      // A wide pair of readings may also span consecutive turns without overlap.
      simultaneous: status === 'shared' && turn.end > turn.start &&
        overlappingTurns(turnIndex, turn.members ?? new Set([turn.reference]), turn.start, turn.end - 1,
          period.pool === 'codex' ? null : period.pool) > 0,
      // This flag is evidence of a boundary, never a delta across two counters.
      spansWindowReset: (turn.start < period.previousReset && period.previousReset <= turn.end) ||
        (turn.start < period.time && period.time <= turn.end && Math.abs(period.end - (period.maxReset ?? period.time)) <= periodResetJitterMs(period.minutes)),
    };
  });
}

function measuredDrop(row) {
  return Number.isFinite(row.deltaPp) && row.deltaPp >= 0 && !row.crossedReset && !row.otherTurns;
}

export function isIsolatedObservation(row) {
  return row.status === 'observed' && !row.fluctuated && measuredDrop(row);
}

export function summarizeQuotaWindow(usedPct, records) {
  const estimates = records.filter(r => r.estimate);
  const measured = records.filter(r => isIsolatedObservation(r) || (r.status === 'partial' && measuredDrop(r)));
  const partial = measured.filter(r => r.status === 'partial');
  const rounded = value => Number(value.toFixed(2));
  const used = rounded(usedPct);
  const exactPp = Math.min(used, rounded(measured.filter(r => r.status === 'observed').reduce((sum, r) => sum + r.deltaPp, 0)));
  const partialPp = Math.min(rounded(used - exactPp), rounded(partial.reduce((sum, r) => sum + r.deltaPp, 0)));
  return {
    ...(estimates.length ? { estimatedPp: Number(estimates.reduce((s, r) => s + r.estimate.pp, 0).toFixed(6)), estimated: estimates.length } : {}),
    usedPct: used, exactPp, partialPp, unassignedPp: rounded(used - exactPp - partialPp),
    activities: records.length, measured: measured.length, partial: partial.length,
    deltaPp: measured.length ? rounded(exactPp + partialPp) : null,
  };
}

export function quotaWindowHistory(series, quotaTurns, history, until) {
  const turns = quotaTurns.map(turn => ({ ...turn, ...turnBounds(turn) }));
  const turnIndex = getTurnIndex(history);
  const windows = [];
  for (const [key, value] of series) {
    const { pool = 'codex', minutes, samples } = Array.isArray(value) ? { minutes: key, samples: value } : value;
    const eligible = pool === 'codex' ? turns : turns.filter(turn => turn.pools.includes(pool));
    const periods = quotaPeriods(samples, minutes);
    const latest = latestReading(samples);
    const reset = Date.parse(latest?.resetsAt);
    const current = periods.find(p => p.samples.includes(latest) && p.start <= until && p.end > until);
    if (!current && reset > until && latest.usedPercent === 0 && reset - minutes * 60_000 <= until) {
      windows.push({
        pool, minutes, start: reset - minutes * 60_000, end: reset, time: reset, active: true, episode: 'idle',
        usedPct: 0, samples: [latest], records: [],
      });
    }
    for (const [index, period] of periods.entries()) {
      const previous = periods[index - 1];
      const active = period === current;
      const usedPct = active ? latest.usedPercent : period.samples.reduce((peak, s) => Math.max(peak, s.usedPercent), 0);
      const window = { ...period, pool, minutes, active, usedPct: Math.max(0, Math.min(100, usedPct)) };
      const jitterMs = periodResetJitterMs(minutes);
      if (previous && Math.abs(previous.end - (previous.maxReset ?? previous.time)) <= jitterMs &&
          previous.time <= period.samples[0].time) window.previousReset = previous.time;
      window.records = measurePeriod(window, eligible, turnIndex);
      windows.push(window);
    }
  }
  const weeks = windows.filter(w => w.minutes === 10080);
  for (const window of windows) {
    if (window.minutes !== 300) continue;
    const eligible = turns.filter(turn => (window.pool === 'codex' || turn.pools.includes(window.pool))
      && turn.end >= window.start && turn.start < window.end);
    window.weekly = weeks.filter(week => week.pool === window.pool && week.start < window.end && week.end > window.start)
      .map(week => ({
        time: week.time, usedPct: week.usedPct,
        records: measurePeriod(week, eligible, turnIndex, Math.max(week.start, window.start), Math.min(week.end, window.end)),
      }));
  }
  return windows.sort((a, b) => Number(b.active) - Number(a.active) || b.start - a.start || a.pool.localeCompare(b.pool));
}

function quotaWindowId(window) {
  return `${window.pool}/${window.minutes}/${window.time}/${window.episode ?? 'calendar'}`;
}

export function quotaWindowDates(window) {
  return {
    pool: window.pool, minutes: window.minutes, active: window.active,
    windowId: quotaWindowId(window),
    startsAt: new Date(window.start).toISOString(), endsAt: new Date(window.end).toISOString(),
    resetsAt: new Date(window.time).toISOString(),
  };
}

export function turnQuotaLedger(series, turns, history, windows) {
  const byTurn = new Map();
  for (const window of windows) {
    for (const record of window.records) {
      const entries = byTurn.get(record.reference) ?? [];
      entries.push({ window, record });
      byTurn.set(record.reference, entries);
    }
  }
  return new Map(turns.map(turn => {
    const impacts = turn.pools.flatMap(pool => interactionQuota(series, { ...turn, pool }, history));
    const entries = byTurn.get(turn.reference) ?? [];
    return [turn.reference, impacts.map(impact => {
      if (impact.status === 'shared' || impact.otherTurns || !Number.isFinite(impact.deltaPp)) return impact;
      if (impact.crossedReset) {
        const sameBucket = entries.filter(({ window }) => window.minutes === impact.minutes && window.pool === (impact.pool ?? 'codex'));
        if (sameBucket.some(({ record }) => record.status === 'shared'))
          return { ...impact, status: 'shared', deltaPp: null };
        return impact;
      }
      const after = Date.parse(impact.after?.at);
      const reset = Date.parse(impact.resetsAt);
      const jitterMs = periodResetJitterMs(impact.minutes);
      const match = entries.find(({ window }) => window.minutes === impact.minutes && window.pool === (impact.pool ?? 'codex')
        && reset >= window.time - jitterMs && reset <= (window.maxReset ?? window.time) + jitterMs
        && window.start <= after && after < window.end);
      if (match) return { ...match.record.impact, windowId: quotaWindowId(match.window) };
      // Idle readings can support an observed zero without a confirmed period.
      return impact.deltaPp === 0 ? impact : { ...impact, status: 'discontinuity', deltaPp: null };
    })];
  }));
}

export function sessionQuotaHistory(windows, selectedSession) {
  const forChat = window => {
    const turns = window.records.filter(turn => turn.session === selectedSession);
    return {
      ...summarizeQuotaWindow(window.usedPct, turns),
      questions: summarizeQuotaWindow(window.usedPct, turns.filter(turn => turn.question)),
      automatic: summarizeQuotaWindow(window.usedPct, turns.filter(turn => !turn.question)),
      turns: turns.map(({ reference, status, deltaPp, accountDeltaPp, estimate, usage }) => ({
        ...(usage ? { usage } : {}),
        ...(estimate ? { estimate } : {}),
        reference, status, deltaPp, ...(accountDeltaPp != null ? { accountDeltaPp } : {}),
      })),
    };
  };
  const weeks = [];
  const blocks = [];
  const current = [];
  for (const window of windows) {
    const total = forChat(window);
    const dates = quotaWindowDates(window);
    if (window.minutes === 10080) {
      if (total.activities || window.active) weeks.push({ ...dates, ...total });
    } else if (total.activities) {
      blocks.push({ ...dates, short: total, weekly: window.weekly.map(week => ({
        resetsAt: new Date(week.time).toISOString(), ...forChat(week),
      })) });
    } else if (window.active) {
      current.push({ ...dates, short: total, weekly: [] });
    }
  }
  return { weeks, blocks, current };
}

/**
 * Derives an empirically grounded weekly-per-5h quota ratio per (pool, plan) strictly from
 * contiguous, monotonic, same-window segments in the account's recorded quota telemetry.
 * Refuses to emit weak calibrations (requires sumWeek >= 5, sum5h >= 25, error bound <= 20 %).
 */
export function empiricalWeeklyCalibration(series) {
  const buckets = new Map();
  for (const [key, value] of series) {
    const { pool = 'codex', minutes, samples } = Array.isArray(value)
      ? { minutes: key, samples: value }
      : value;
    if (minutes !== 300 && minutes !== 10080) continue;
    let entry = buckets.get(pool);
    if (!entry) {
      entry = { short: [], week: [] };
      buckets.set(pool, entry);
    }
    if (minutes === 300) entry.short = samples;
    else entry.week = samples;
  }

  const results = [];
  for (const [pool, { short, week }] of buckets) {
    if (!short.length || !week.length) continue;
    // Align 5h and weekly samples captured within 2 seconds of each other.
    const pairedByPlan = new Map();
    let wi = 0;
    for (const s5 of short) {
      if (!Number.isFinite(s5.usedPercent) || !Number.isFinite(s5.time)) continue;
      while (wi + 1 < week.length && week[wi + 1].time <= s5.time + RESET_JITTER_MS && week[wi].time < s5.time - RESET_JITTER_MS) {
        wi++;
      }
      let best = null;
      let bestDiff = RESET_JITTER_MS + 1;
      for (let j = Math.max(0, wi - 1); j < Math.min(week.length, wi + 3); j++) {
        const sw = week[j];
        if (!Number.isFinite(sw.usedPercent) || !Number.isFinite(sw.time)) continue;
        const diff = Math.abs(sw.time - s5.time);
        if (diff < bestDiff) {
          bestDiff = diff;
          best = sw;
        }
      }
      if (!best) continue;
      const plan = (s5.plan ?? best.plan ?? '').trim().toLowerCase();
      if (s5.plan && best.plan && s5.plan.trim().toLowerCase() !== best.plan.trim().toLowerCase()) continue;
      const pReset = Date.parse(s5.resetsAt);
      const sReset = Date.parse(best.resetsAt);
      if (!Number.isFinite(pReset) || !Number.isFinite(sReset)) continue;
      let list = pairedByPlan.get(plan);
      if (!list) { list = []; pairedByPlan.set(plan, list); }
      list.push({ time: s5.time, pUsed: s5.usedPercent, sUsed: best.usedPercent, pReset, sReset });
    }

    for (const [plan, pts] of pairedByPlan) {
      if (pts.length < 2) continue;
      const isIntegerMeter = pts.every(pt =>
        Math.abs(pt.pUsed - Math.round(pt.pUsed)) < 1e-4 && Math.abs(pt.sUsed - Math.round(pt.sUsed)) < 1e-4);

      const segments = [];
      let cur = [pts[0]];
      for (let i = 1; i < pts.length; i++) {
        const prev = cur.at(-1);
        const next = pts[i];
        const pResetChanged = Math.abs(next.pReset - prev.pReset) > 120_000;
        const sResetChanged = Math.abs(next.sReset - prev.sReset) > 120_000;
        const dropped = next.pUsed < prev.pUsed || next.sUsed < prev.sUsed;
        if (pResetChanged || sResetChanged || dropped) {
          segments.push(cur);
          cur = [next];
        } else {
          cur.push(next);
        }
      }
      segments.push(cur);

      let sum5h = 0;
      let sumWeek = 0;
      let usedSegments = 0;
      for (const seg of segments) {
        if (seg.length < 2) continue;
        let dp = seg.at(-1).pUsed - seg[0].pUsed;
        let ds = seg.at(-1).sUsed - seg[0].sUsed;
        // On integer meters, when a segment crosses >= 2 weekly boundaries, measure tick-to-tick
        // between the first weekly flip and the last weekly flip to cancel initial fractional carry-over.
        if (isIntegerMeter && ds >= 2) {
          const firstFlip = seg.find(pt => pt.sUsed > seg[0].sUsed);
          const lastVal = seg.at(-1).sUsed;
          const lastFlip = firstFlip ? seg.find(pt => pt.sUsed === lastVal) : null;
          if (firstFlip && lastFlip && lastFlip.sUsed > firstFlip.sUsed && lastFlip.pUsed > firstFlip.pUsed) {
            dp = lastFlip.pUsed - firstFlip.pUsed;
            ds = lastFlip.sUsed - firstFlip.sUsed;
          }
        }
        if (dp >= 4 && ds >= 0) {
          sum5h += dp;
          sumWeek += ds;
          usedSegments++;
        }
      }

      if (sumWeek < 5 || sum5h < 25 || usedSegments === 0) continue;
      const weeklyPer5h = sumWeek / sum5h;
      if (weeklyPer5h < 0.01 || weeklyPer5h > 1.0) continue;
      const maxRelativeErrorPct = isIntegerMeter
        ? Math.min(100, Math.max(1, Math.round((Math.sqrt(usedSegments) / sumWeek) * 100)))
        : 2;
      if (maxRelativeErrorPct > 20) continue;
      results.push({
        pool,
        plan,
        isIntegerMeter,
        sum5h: Number(sum5h.toFixed(2)),
        sumWeek: Number(sumWeek.toFixed(2)),
        segments: usedSegments,
        weeklyPer5h: Number(weeklyPer5h.toFixed(5)),
        ratio5hPer1PctWeek: Number((sum5h / sumWeek).toFixed(2)),
        maxRelativeErrorPct,
      });
    }
  }
  return results;
}
