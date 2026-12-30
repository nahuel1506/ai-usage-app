import { antigravityRequestPool } from '../shared/quota-pool.mjs';
import {
  AGY_REPLICA_JITTER_PP, BEFORE_MS, createResetReader, filterCodexEchoes, lowerBound,
  periodResetJitterMs, quotaPeriods, RESET_JITTER_MS,
} from './quota-periods.mjs';
import { counterChange } from './quota-counter.mjs';
export { antigravityRequestPool };

const WINDOWS = [300, 10080];
const AFTER_MS = 90_000;
const CODEX_CLOSE_MS = 250;
// The opt-in Claude /usage poll runs every five minutes. Allow one cycle
// plus a minute of scheduling drift, never a second missed poll.
const CLAUDE_POLL_GAP_MS = 360_000;
export const MAX_AFTER_MS = Math.max(AFTER_MS, CLAUDE_POLL_GAP_MS);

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

function orderedReadings(samples, preferAgy) {
  samples.sort((left, right) => left.time - right.time ||
    Number(right.source === 'app-server' || (preferAgy && right.source === 'agy-cli'))
      - Number(left.source === 'app-server' || (preferAgy && left.source === 'agy-cli')));
  // Official readings sort first. Only timestamp ties can be duplicates.
  const seen = new Set();
  return samples.filter((sample, index) => {
    if (sample.time !== samples[index - 1]?.time) {
      if (sample.time !== samples[index + 1]?.time) return true;
      seen.clear();
    }
    const key = `${sample.resetsAt ?? ''}\0${sample.usedPercent}\0${sample.plan ?? ''}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

// Session files are concatenated in discovery order, so a new reading can
// appear in the middle. Prove that the old input is still a subsequence
// before keeping the sorted prefix. Rerun tie-breaking at the cut itself.
function reconcileReadings(input, preferAgy, cache, key) {
  if (!cache) return filterCodexEchoes(orderedReadings(input, preferAgy));
  const previous = cache.get(key);
  let ordered;
  if (previous && previous.input.length <= input.length) {
    let i = 0, first = Infinity;
    const added = [];
    for (const row of input) {
      if (row === previous.input[i]) i++;
      else {
        if (added.length === input.length - previous.input.length) break;
        added.push(row);
        first = Math.min(first, row.time);
      }
    }
    if (i === previous.input.length) {
      if (first === Infinity) return previous.filtered;
      const end = lowerBound(previous.ordered, first);
      if (end === previous.ordered.length) {
        ordered = previous.ordered.concat(orderedReadings(added, preferAgy));
      } else {
        const tail = orderedReadings(input.filter(row => row.time >= first), preferAgy);
        ordered = previous.ordered.slice(0, end).concat(tail);
      }
    }
  }
  ordered ??= orderedReadings(input.slice(), preferAgy);
  // A later official reading can disprove a previous echo, even before the cut.
  const filtered = filterCodexEchoes(ordered);
  cache.set(key, { input, ordered, filtered });
  return filtered;
}

export function quotaObservations(history, live, until, options = {}, refreshCache) {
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
    for (const [key, entry] of series)
      entry.samples = reconcileReadings(entry.samples, true, refreshCache?.orderedMeters, key);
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
  for (const [minutes, samples] of series)
    series.set(minutes, reconcileReadings(samples, false, refreshCache?.orderedMeters, minutes));
  return series;
}

function buildTurnIndex(history) {
  const { turns } = history;
  const byTurn = new Map();
  const list = [];
  for (const turn of turns.values()) {
    const item = {
      key: turn.key,
      pool: undefined,
      start: turn.started ?? turn.first,
      end: turn.ended ?? turn.last,
      lastRequest: undefined,
    };
    list.push(item);
    byTurn.set(turn.key, item);
  }
  // Logs typically contain a run of calls for the same turn and model.
  let key, entry, closed, previousModel, pool;
  for (const req of history.requests?.values() ?? []) {
    if (req.turn !== key || !entry) {
      key = req.turn;
      entry = byTurn.get(key);
      if (!entry) continue;
      closed = turns.get(key).ended != null;
    }
    if (closed) entry.lastRequest = Math.max(entry.lastRequest ?? -Infinity, req.time);
    if (entry.pool === null) continue;
    if (req.model == null || req.model !== previousModel) {
      previousModel = req.model;
      pool = antigravityRequestPool(req, req.model == null ? turns.get(key) : undefined);
    }
    entry.pool = entry.pool === undefined || entry.pool === pool ? pool : null;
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

function getTurnIndex(history, refreshCache) {
  let index = turnIndexCache.get(history);
  if (!index) {
    index = refreshCache?.turnIndex ?? buildTurnIndex(history);
    if (index.coverage !== history.coverage) index = { ...index, coverage: history.coverage };
    turnIndexCache.set(history, index);
    if (refreshCache) refreshCache.turnIndex = index;
  }
  return index;
}

// A late turn can affect earlier prompts, even when their own calls did not
// change. Only reuse spans ending strictly before the first changed competitor.
function firstChangedStart(previous, current) {
  if (previous === current) return Infinity;
  let i = 0;
  while (i < previous.length && i < current.length) {
    const a = previous[i], b = current[i];
    if (a.key !== b.key || a.start !== b.start || a.end !== b.end ||
        a.lastRequest !== b.lastRequest || a.pool !== b.pool) break;
    i++;
  }
  return Math.min(previous[i]?.start ?? Infinity, current[i]?.start ?? Infinity);
}

function reuseClosedSpans(cache, index, turns) {
  const prior = cache.closedSpans;
  const coverage = JSON.stringify(index.coverage);
  const changed = prior && prior.coverage === coverage
    ? firstChangedStart(prior.list, index.list) : -Infinity;
  const spans = new WeakMap();
  for (const turn of turns) {
    if (!turn.measurements || !turn.members) continue;
    // unchangedGroup keeps this set only for identical calls and member turns.
    if (turn.endedAt && turn.end + MAX_AFTER_MS < changed)
      turn.measurements.previous = prior.spans.get(turn.members);
    spans.set(turn.members, turn.measurements.current);
  }
  cache.closedSpans = { coverage, list: index.list, spans };
}

function firstEndingAfter(ends, from) {
  let low = 0;
  let high = ends.length;
  while (low < high) {
    const mid = (low + high) >>> 1;
    if (ends[mid] <= from) low = mid + 1;
    else high = mid;
  }
  return low;
}

// Codex can write the final token_count just before task_complete. Use it
// only if there were no further calls and the turn really finished.
function closesTurn(turn, time, source) {
  return source === 'rollout' && turn.lastRequest <= time
    && time <= turn.end && turn.end - time <= CODEX_CLOSE_MS;
}

// Only Antigravity partitions an account by model name. A native Claude
// turn must still compete with every other turn in that Claude account.
function competesForQuota(turn, pool) {
  return pool !== 'gemini' && pool !== 'claude_gpt' || !turn.pool || turn.pool === pool;
}

function overlappingTurns({ list, maxEnd }, members, from, to, pool, source, nextTurnStart = Infinity) {
  let count = 0;
  for (let i = firstEndingAfter(maxEnd, from); i < list.length; i++) {
    const item = list[i];
    if (item.start > to) break;
    if (item.end <= nextTurnStart && closesTurn(item, from, source)) continue;
    if (item.end > from && !members.has(item.key) && competesForQuota(item, pool)) count++;
  }
  return count;
}

// A competing turn still running at close is just as relevant as one
// starting afterwards. Do not extend this turn through the other's work.
function findNextStart({ list, maxEnd }, members, end, pool) {
  for (let i = firstEndingAfter(maxEnd, end - 1); i < list.length; i++) {
    const item = list[i];
    if (item.end < end) continue;
    if (!members.has(item.key) && competesForQuota(item, pool)) return item.start;
  }
  return Infinity;
}

function latestReadingInRange(samples, low, high) {
  if (high <= low) return undefined;
  // The series places official account readings first at a given timestamp.
  return samples[lowerBound(samples, samples[high - 1].time, low, high)];
}

function latestReading(samples) {
  return latestReadingInRange(samples, 0, samples.length);
}

// Antigravity replicas can alternate between two recent values. Reuse the
// latest observed peak in the boundary interval so its return is not billed
// twice. Keep the original reading and timestamp, and flag partial evidence.
function boundaryReading(samples, low, high) {
  const latest = latestReadingInRange(samples, low, high);
  if (latest?.source !== 'agy-cli') return latest;
  let peak = latest;
  for (let i = high - 2; i >= low; i--) {
    const row = samples[i];
    if (row.source !== latest.source || row.accountComparable === false || row.plan !== latest.plan
        || row.resetsAt !== latest.resetsAt || Math.abs(row.usedPercent - latest.usedPercent) > AGY_REPLICA_JITTER_PP) break;
    if (row.usedPercent > peak.usedPercent) peak = row;
  }
  return peak;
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
export function coversSharedInterval(history, members, from, to, pool, source) {
  return !hasCoverageGap(history.coverage, from)
    && !overlappingTurns(getTurnIndex(history), members, from, to, pool, source);
}

function measureWindow(minutes, samples, turn, turnIndex, pool = null) {
  const work = turn.runsByPool?.get(pool);
  if (!work?.length) return measureSpan(minutes, samples, turn, turnIndex, pool);
  // A background completion may resume the prompt much later. Once the
  // before/after buffers are disjoint, never bill the intervening balance.
  const runs = [];
  for (const run of work) {
    const last = runs.at(-1);
    if (!last || run.start - last.end > BEFORE_MS + AFTER_MS) runs.push({ ...run });
    else if (run.end > last.end) {
      last.end = run.end;
      last.endedAt = run.endedAt;
    }
  }
  const spans = runs.map(run => measureSpan(minutes, samples, { ...turn, ...run }, turnIndex, pool));
  if (spans.length === 1) return spans[0];
  const isolated = spans.filter(measuredDrop);
  if (!isolated.length) {
    const shared = spans.filter(s => s.otherTurns && Number.isFinite(s.deltaPp));
    if (shared.length === 1) return shared[0];
    return { minutes, pool, status: 'unavailable', deltaPp: null, before: null, after: null, otherTurns: 0 };
  }
  const last = isolated.at(-1);
  if (isolated.some(s => s.resetsAt !== last.resetsAt || s.plan !== last.plan)) {
    return { minutes, pool, status: 'discontinuity', deltaPp: null, before: null, after: null, otherTurns: 0 };
  }
  // Preserve disjoint evidence for overlap checks and the estimation budget.
  // A single before/after pair would imply that the pause also belonged here.
  const deltaPp = Number(isolated.reduce((sum, s) => sum + s.deltaPp, 0).toFixed(6));
  return { ...last, status: 'partial', hasStart: false, before: null, deltaPp,
    ranges: isolated.map(({ before, after }) => ({ before, after })) };
}

function measureSpan(minutes, samples, turn, turnIndex, pool) {
  const { start, end } = turn;
  const relStart = lowerBound(samples, start - BEFORE_MS);
  const relEnd = lowerBound(samples, end + AFTER_MS + 1, relStart);
  // Resumed turns have independent endpoints. Claude can also use adjacent
  // polls outside the normal slice, so include the entire possible gap.
  const memo = !turn.runsByPool ? turn.measurements : null;
  if (!memo) return readSpan(minutes, samples, turn, turnIndex, pool, relStart, relEnd);
  const first = pool === 'claude' ? lowerBound(samples, start - CLAUDE_POLL_GAP_MS, 0, relStart) : relStart;
  const last = pool === 'claude' ? lowerBound(samples, end + CLAUDE_POLL_GAP_MS + 1, relEnd) : relEnd;
  const count = last - first;
  const sameMeter = row => row.minutes === minutes && row.pool === pool;
  const current = memo.current.find(sameMeter);
  const previous = current ?? memo.previous?.find(sameMeter);
  let result;
  if (previous && previous.count === count) {
    let i = 0;
    while (i < count && previous.samples[previous.first + i] === samples[first + i]) i++;
    if (i === count) result = previous.result;
  }
  result ??= readSpan(minutes, samples, turn, turnIndex, pool, relStart, relEnd);
  if (!current) memo.current.push({ minutes, pool, samples, first, count, result });
  // The ledger attaches estimates and can revise the status. Cache only raw observations.
  return { ...result };
}

function readSpan(minutes, samples, turn, turnIndex, pool, relStart, relEnd) {
  const members = turn.members ?? new Set([turn.reference]);
  const { start, end } = turn;
  const beforeEnd = lowerBound(samples, start + 1, relStart, relEnd);
  const before = boundaryReading(samples, relStart, beforeEnd);
  const afterStart = lowerBound(samples, end, relStart, relEnd);
  const nextStart = findNextStart(turnIndex, members, end, pool);
  const beforeNextEnd = lowerBound(samples, nextStart, afterStart, relEnd);
  const insideStart = lowerBound(samples, start, relStart, relEnd);
  const insideEnd = lowerBound(samples, end + 1, insideStart, relEnd);
  const lastInside = latestReadingInRange(samples, insideStart, insideEnd);
  const closedInside = turn.endedAt && lastInside && closesTurn(turn, lastInside.time, lastInside.source);
  const after = boundaryReading(samples, afterStart, beforeNextEnd)
    ?? (afterStart < relEnd && !closedInside ? samples[afterStart] : undefined);
  let left = before ?? (insideStart < insideEnd ? samples[insideStart] : undefined);
  let right = after ?? lastInside;
  let betweenPolls = false;
  if (pool === 'claude' && (!left || !right) && !lastInside && turn.startedAt && turn.endedAt) {
    const a = samples[insideStart - 1], b = samples[insideStart];
    if (a?.source === 'claude-usage' && b?.source === 'claude-usage' && b.time > end
        && b.time - a.time <= CLAUDE_POLL_GAP_MS && a.resetsAt === b.resetsAt
        && a.plan === b.plan && b.usedPercent > a.usedPercent) {
      left = a;
      right = b;
      betweenPolls = true;
    }
  }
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

  const agyEndpoints = left.source === 'agy-cli' && right.source === 'agy-cli';
  const intervalStart = lowerBound(samples, left.time, betweenPolls ? 0 : relStart, relEnd);
  const intervalEnd = lowerBound(samples, right.time + 1, intervalStart, betweenPolls ? samples.length : relEnd);
  const intervalRows = [];
  for (let i = intervalStart; i < intervalEnd; i++) {
    const row = samples[i];
    if (agyEndpoints && row.source !== 'agy-cli') continue;
    if (left.plan && row.plan && left.plan !== row.plan) return { ...result, status: 'discontinuity' };
    intervalRows.push(row);
  }

  const change = counterChange(left, right, minutes, intervalRows, agyEndpoints);
  if (!change) return { ...result, status: 'discontinuity' };

  const resetsAt = change.crossedReset || change.activatedFromIdle ? right.resetsAt : left.resetsAt;
  const plan = right.plan ?? left.plan;
  const otherTurns = overlappingTurns(turnIndex, members, left.time, right.time, pool, before?.source, start);
  if (!otherTurns && hasCoverageGap(turnIndex.coverage, left.time))
    return { ...result, status: 'coverage-incomplete', resetsAt, plan };

  const adjusted = agyEndpoints && (before && before.time < samples[beforeEnd - 1].time
    || after && beforeNextEnd > afterStart && after.time < samples[beforeNextEnd - 1].time);
  const status = betweenPolls ? 'shared'
    : !result.hasStart || !result.hasEnd || change.partial || adjusted ? 'partial' : otherTurns ? 'shared' : 'observed';
  return {
    ...result, status, deltaPp: Number(change.delta.toFixed(6)), otherTurns,
    ...(betweenPolls && { betweenPolls: true }),
    ...(change.activatedFromIdle && { activatedFromIdle: true }),
    ...(change.crossedReset && { crossedReset: true }),
    resetsAt, plan,
    ...((change.fluctuated || adjusted) && { fluctuated: true }),
  };
}

export function interactionQuota(series, turn, history) {
  const turnIndex = getTurnIndex(history);
  const bounded = { ...turn, ...turnBounds(turn) };
  return [...series].map(([key, value]) =>
    Array.isArray(value)
      ? measureWindow(key, value, bounded, turnIndex)
      : turn.pool === value.pool ? measureWindow(value.minutes, value.samples, bounded, turnIndex, value.pool) : null).filter(Boolean);
}

function measurePeriod(period, turns, turnIndex, from = period.start, to = period.end) {
  if (!turns.length) return [];
  const first = lowerBound(period.samples, from);
  const last = lowerBound(period.samples, to, first);
  const samples = first === 0 && last === period.samples.length ? period.samples : period.samples.slice(first, last);
  const records = turns.map(turn => {
    const impact = measureWindow(period.minutes, samples, turn, turnIndex, period.pool === 'codex' ? null : period.pool);
    const compatibleTotal = !(impact.after?.usedPercent > period.usedPct)
      && !impact.ranges?.some(r => r.after.usedPercent > period.usedPct);
    const measured = Number.isFinite(impact.deltaPp) && !impact.otherTurns && !impact.betweenPolls && compatibleTotal;
    return { turn, impact, measured, compatibleTotal };
  });
  const measured = records.filter(record => record.measured)
    .flatMap(record => (record.impact.ranges ?? [record.impact]).map(range => ({ record, range })));
  const rejectOverlaps = (start, end, candidates) => {
    let furthest = null;
    for (const part of candidates.sort((a, b) => start(a) - start(b))) {
      if (furthest && start(part) < end(furthest)) {
        furthest.record.measured = false;
        part.record.measured = false;
      }
      if (!furthest || end(part) > end(furthest)) furthest = part;
    }
  };
  // Adjacent readings can coincide. A span of either time or used quota can only contribute once.
  rejectOverlaps(r => Date.parse(r.range.before.at), r => Date.parse(r.range.after.at), measured);
  rejectOverlaps(r => r.range.before.usedPercent, r => r.range.after.usedPercent,
    measured.filter(r => r.record.measured && r.range.after.usedPercent > r.range.before.usedPercent));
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
        (Boolean(period.earlyResetObservedAt || period.earlyResetRange) && turn.start < period.end && period.end <= turn.end) ||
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

// Periods are chronological and clipped at each boundary. Visit only those a turn
// can touch, preserving the input order and both sides of a turn ending at a reset.
function turnsByPeriod(periods, turns) {
  if (!periods.length) return [];
  const groups = periods.map(() => []);
  const ends = periods.map(period => period.end);
  const firstStart = periods[0].start;
  const lastEnd = ends.at(-1);
  for (const turn of turns) {
    if (!(turn.start < lastEnd && turn.end >= firstStart)) continue;
    for (let i = firstEndingAfter(ends, turn.start); i < periods.length && periods[i].start <= turn.end; i++) {
      groups[i].push(turn);
    }
  }
  return groups;
}

export function quotaWindowHistory(series, quotaTurns, history, until, refreshCache) {
  const turns = quotaTurns.map(turn => ({ ...turn, ...turnBounds(turn) }));
  const turnIndex = getTurnIndex(history, refreshCache);
  if (refreshCache) reuseClosedSpans(refreshCache, turnIndex, turns);
  const windows = [];
  const fiveHourTurns = new Map();
  for (const [key, value] of series) {
    const { pool = 'codex', minutes, samples } = Array.isArray(value) ? { minutes: key, samples: value } : value;
    const eligible = pool === 'codex' ? turns : turns.filter(turn => turn.pools.includes(pool));
    const periods = quotaPeriods(samples, minutes, refreshCache?.schedules, key);
    const groups = turnsByPeriod(periods, eligible);
    const latest = latestReading(samples);
    const reset = Date.parse(latest?.resetsAt);
    const current = periods.find(p => p.samples.includes(latest) && p.start <= until && p.end > until);
    if (!current && reset > until && latest.usedPercent === 0 && reset - minutes * 60_000 <= until) {
      const idle = {
        pool, minutes, start: reset - minutes * 60_000, end: reset, time: reset, active: true, episode: 'idle',
        usedPct: 0, samples: [latest], records: [],
      };
      windows.push(idle);
      if (minutes === 300) fiveHourTurns.set(idle, eligible);
    }
    for (const [index, period] of periods.entries()) {
      const previous = periods[index - 1];
      const active = period === current;
      const usedPct = active ? latest.usedPercent : period.samples.reduce((peak, s) => Math.max(peak, s.usedPercent), 0);
      const window = { ...period, pool, minutes, active, usedPct: Math.max(0, Math.min(100, usedPct)) };
      const jitterMs = periodResetJitterMs(minutes);
      if (previous && Math.abs(previous.end - (previous.maxReset ?? previous.time)) <= jitterMs &&
          previous.time <= period.samples[0].time) window.previousReset = previous.time;
      if (previous?.earlyResetObservedAt || previous?.earlyResetRange) window.previousReset = period.start;
      window.records = measurePeriod(window, groups[index], turnIndex);
      if (minutes === 300) fiveHourTurns.set(window, groups[index]);
      windows.push(window);
    }
  }
  const weeks = windows.filter(w => w.minutes === 10080);
  for (const [window, eligible] of fiveHourTurns) {
    window.weekly = weeks.filter(week => week.pool === window.pool && week.start < window.end && week.end > window.start)
      .map(week => {
        const from = Math.max(week.start, window.start);
        const to = Math.min(week.end, window.end);
        const turns = eligible.filter(turn => turn.end >= from && turn.start < to);
        // Short blocks need distinct weekly slices even if the refill kept the same deadline.
        const time = week.earlyResetObservedAt || week.earlyResetRange ? week.end : week.time;
        return { time, start: week.start, usedPct: week.usedPct, records: measurePeriod(week, turns, turnIndex, from, to) };
      });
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
    ...(window.earlyResetObservedAt && { earlyResetObservedAt: window.earlyResetObservedAt }),
    ...(window.earlyResetRange && { earlyResetRange: window.earlyResetRange }),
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
    const shortReset = createResetReader();
    const weeklyReset = createResetReader();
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
      const pReset = shortReset(s5.resetsAt);
      const sReset = weeklyReset(best.resetsAt);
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
