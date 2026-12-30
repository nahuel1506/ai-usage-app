// Decide whether two readings can be compared. Attribution to a prompt, account
// coverage and activity overlap belong to interaction-quota, not to counter arithmetic.
import { activatesFromIdle, AGY_REPLICA_JITTER_PP, createResetReader, CROSS_RESET_MAX_BLIND_MS, RESET_JITTER_MS } from './quota-periods.mjs';

const CROSS_RESET_EXACT_GAP_MS = 95_000;
const ROLLOUT_ECHO_MS = 45_000;

function idleChange(interval) {
  // Only the initial zeroes have sliding deadlines. Once charged, require
  // the same evidence as for any other part of the active counter.
  const first = interval.intervalRows.findIndex(row => row.usedPercent > 0);
  if (first < 0) return null;
  const change = withinPeriod({
    ...interval, reset: interval.rightReset, intervalRows: interval.intervalRows.slice(first), activatedFromIdle: true,
  });
  return change && { ...change, activatedFromIdle: true };
}

function scheduledChange({ left, right, reset, rightReset, intervalRows, agyEndpoints, parseReset }) {
  let prePeak = left.usedPercent;
  let lastPreTime = left.time;
  let enteredNewWindow = false;
  let fluctuated = false;
  const oldUsedBySource = new Map();
  const newUsedBySource = new Map();
  for (const row of intervalRows) {
    const rReset = parseReset(row.resetsAt);
    const inOld = Number.isFinite(rReset) && Math.abs(rReset - reset) <= RESET_JITTER_MS && row.time <= reset + 5000;
    const inNew = Number.isFinite(rReset) && Math.abs(rReset - rightReset) <= RESET_JITTER_MS && row.time >= reset - 5000;
    const isIdleBetween = row.usedPercent === 0 && row.time >= reset - RESET_JITTER_MS;
    if (inOld && !enteredNewWindow) {
      const decreased = row.usedPercent < (oldUsedBySource.get(row.source) ?? -Infinity);
      fluctuated ||= decreased;
      if (decreased && !agyEndpoints) return null;
      oldUsedBySource.set(row.source, row.usedPercent);
      if (row.usedPercent > prePeak) prePeak = row.usedPercent;
      if (row.time > lastPreTime) lastPreTime = row.time;
    } else if (inNew) {
      enteredNewWindow = true;
      const decreased = row.usedPercent < (newUsedBySource.get(row.source) ?? -Infinity);
      fluctuated ||= decreased;
      if (decreased && !agyEndpoints) return null;
      newUsedBySource.set(row.source, row.usedPercent);
    } else if (isIdleBetween) {
      enteredNewWindow = true;
    } else {
      return null;
    }
  }
  const preGapMs = Math.max(0, reset - lastPreTime);
  if (!enteredNewWindow || preGapMs > CROSS_RESET_MAX_BLIND_MS) return null;
  return {
    delta: Math.max(0, prePeak - left.usedPercent) + Math.max(0, right.usedPercent),
    partial: preGapMs > CROSS_RESET_EXACT_GAP_MS || prePeak >= 99.9,
    crossedReset: true, fluctuated,
  };
}

function withinPeriod({ left, right, reset, rightReset, intervalRows, agyEndpoints, parseReset, activatedFromIdle }) {
  const usedBySource = new Map();
  let fluctuated = false;
  if (right.usedPercent < left.usedPercent) {
    const minorAgyJitter = agyEndpoints
      && Number.isFinite(reset) && Number.isFinite(rightReset)
      && Math.abs(rightReset - reset) <= RESET_JITTER_MS
      && rightReset > right.time
      && (left.usedPercent - right.usedPercent) <= AGY_REPLICA_JITTER_PP;
    if (!minorAgyJitter) return null;
    fluctuated = true;
  }

  for (const [index, row] of intervalRows.entries()) {
    const nextReset = parseReset(row.resetsAt);
    const previous = usedBySource.get(row.source);
    const decreased = row.usedPercent < previous?.usedPercent;
    // Time the regression from the stale reading itself. The previous good
    // sample may precede a long tool call. Never excuse a server regression.
    const echo = decreased && row.source === 'rollout' && previous.usedPercent - row.usedPercent === 1
      && intervalRows.slice(index + 1, index + 5).some(next =>
        (next.source === 'rollout' || next.source === 'app-server')
        && next.time - row.time <= ROLLOUT_ECHO_MS && next.usedPercent === previous.usedPercent);
    if (activatedFromIdle && row.usedPercent === 0 && !echo) return null;
    fluctuated ||= decreased;
    const differs = !Number.isFinite(reset) || !Number.isFinite(nextReset) ||
      Math.abs(nextReset - reset) > RESET_JITTER_MS || nextReset <= row.time ||
      (decreased && !echo && (!agyEndpoints || previous.usedPercent - row.usedPercent > AGY_REPLICA_JITTER_PP));
    if (differs) return null;
    if (!echo) usedBySource.set(row.source, row);
  }

  return { delta: Math.max(0, right.usedPercent - left.usedPercent), fluctuated };
}

export function counterChange(left, right, minutes, intervalRows, agyEndpoints) {
  const parseReset = createResetReader();
  const reset = parseReset(left.resetsAt);
  const rightReset = parseReset(right.resetsAt);
  const interval = { left, right, reset, rightReset, intervalRows, agyEndpoints, parseReset };

  // A sliding 5h deadline can become fixed as soon as the first prompt is charged.
  const isFreshStart = activatesFromIdle(left.usedPercent, right.usedPercent, reset, rightReset,
    right.time - left.time, right.time);
  if (isFreshStart && (!Number.isFinite(reset) || Math.abs(rightReset - reset) > RESET_JITTER_MS || reset <= right.time)) {
    const change = idleChange(interval);
    if (change) return change;
  }

  const minWindowSpanMs = Math.max(60_000, (minutes - 5) * 60_000);
  const isScheduledReset = Number.isFinite(reset) && Number.isFinite(rightReset)
    && left.time < reset && reset <= right.time && rightReset > right.time
    && (rightReset - reset) >= minWindowSpanMs;
  return isScheduledReset ? scheduledChange(interval) : withinPeriod(interval);
}
