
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

  const reset = Date.parse(left.resetsAt);
  const usedBySource = new Map();
  const agyEndpoints = left.source === 'agy-cli' && right.source === 'agy-cli';
  let fluctuated = false;
  if (right.usedPercent < left.usedPercent) return { ...result, status: 'discontinuity' };

  const intervalStart = lowerBound(samples, left.time, relStart, relEnd);
  const intervalEnd = lowerBound(samples, right.time + 1, intervalStart, relEnd);
  for (let i = intervalStart; i < intervalEnd; i++) {
    const row = samples[i];
    if (agyEndpoints && row.source !== 'agy-cli') continue;
    const nextReset = Date.parse(row.resetsAt);
    const decreased = row.usedPercent < (usedBySource.get(row.source) ?? -Infinity);
    fluctuated ||= decreased;
    const differs = !Number.isFinite(reset) || !Number.isFinite(nextReset) ||
      Math.abs(nextReset - reset) > 2000 || nextReset <= row.time ||
      (left.plan && row.plan && left.plan !== row.plan) || (decreased && !agyEndpoints);
    if (differs) return { ...result, status: 'discontinuity' };
    usedBySource.set(row.source, row.usedPercent);
  }

  const deltaPp = Number((right.usedPercent - left.usedPercent).toFixed(6));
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

function quotaPeriods(samples, minutes) {
  const duration = minutes * 60_000;
  const readings = samples.flatMap(sample => {
    const reset = Date.parse(sample.resetsAt);
    return sample.time >= reset - duration - 2000 && sample.time < reset ? [{ sample, reset }] : [];
  });
  const resets = [...new Set(readings
    .filter(({ sample }) => minutes !== 300 || sample.usedPercent > 0)
    .map(({ reset }) => reset))].sort((a, b) => a - b);
  const periods = [];
  for (const reset of resets) {
    // The provider can report the same reset a second or two apart.
    if (reset - (periods.at(-1)?.time ?? -Infinity) > 2000)
      periods.push({ time: reset, start: reset - duration, end: reset, samples: [] });
  }
  for (const { sample, reset } of readings) {
    const period = periods[lowerBound(periods, reset - 2000)];
    if (period && period.time <= reset + 2000 && sample.time >= period.start) {
      period.samples.push(sample);
      period.end = Math.max(period.end, reset);
    }
  }
  const confirmed = periods.flatMap(period => {
    const segments = [];
    for (const sample of period.samples) {
      let active = segments.at(-1);
      if (!active || (sample.plan && active.plan && sample.plan !== active.plan)) {
        if (active) active.end = sample.time;
        active = {
          ...period, episode: segments.length, plan: sample.plan,
          start: active ? sample.time : period.start, samples: [],
        };
        segments.push(active);
      }
      active.plan ??= sample.plan;
      active.samples.push(sample);
    }
    return segments.filter(segment => segment.samples.some(sample => sample.usedPercent > 0) ||
      (minutes !== 300 && (segment.samples.at(-1)?.time - segment.samples[0]?.time) > 2000));
  }).sort((a, b) => a.samples[0].time - b.samples[0].time);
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
    };
  });
}

export function summarizeQuotaWindow(usedPct, records) {
  const measured = records.filter(r => r.deltaPp !== null);
  const partial = measured.filter(r => r.status === 'partial');
  const rounded = value => Number(value.toFixed(2));
  const used = rounded(usedPct);
  const exactPp = Math.min(used, rounded(measured.filter(r => r.status === 'observed').reduce((sum, r) => sum + r.deltaPp, 0)));
  const partialPp = Math.min(rounded(used - exactPp), rounded(partial.reduce((sum, r) => sum + r.deltaPp, 0)));
  return {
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
    for (const period of periods) {
      const active = period === current;
      const usedPct = active ? latest.usedPercent : period.samples.reduce((peak, s) => Math.max(peak, s.usedPercent), 0);
      const window = { ...period, pool, minutes, active, usedPct: Math.max(0, Math.min(100, usedPct)) };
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

export function quotaWindowDates(window) {
  return {
    pool: window.pool, minutes: window.minutes, active: window.active,
    windowId: `${window.pool}/${window.minutes}/${window.time}/${window.episode ?? 'calendar'}`,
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
      const after = Date.parse(impact.after?.at);
      const reset = Date.parse(impact.resetsAt);
      const match = entries.find(({ window }) => window.minutes === impact.minutes && window.pool === (impact.pool ?? 'codex')
        && Math.abs(window.time - reset) <= 2000 && window.start <= after && after < window.end);
      if (match) return match.record.impact;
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
      turns: turns.map(({ reference, status, deltaPp }) => ({ reference, status, deltaPp })),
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
