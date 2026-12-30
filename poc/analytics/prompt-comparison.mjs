import { isIsolatedObservation } from './interaction-quota.mjs';
import { promptUsage, resolveReqEffort, resolveReqModel } from './request-usage.mjs';

const MIN_SAMPLES = 12;
const MAX_SAMPLES = 30;

// Only the main agent defines the prompt's configuration. Include the cost of
// delegated work, but never substitute a subagent's effort for a missing one.
function configuration(group) {
  const { turn, quotaTurn, requests, started, knownEnd } = group;
  if (!quotaTurn.question || !quotaTurn.pool || turn?.scope !== 'same' ||
      !Number.isFinite(started) || !Number.isFinite(knownEnd) || knownEnd < started) return null;
  const main = requests.find(req => req.turn === quotaTurn.reference);
  if (!main || turn.models?.length > 1 || turn.efforts?.length > 1) return null;
  const model = resolveReqModel(main, turn);
  const effort = resolveReqEffort(main, turn);
  if (!model || model === 'Sin identificar' || model === '—' || !effort || effort === 'unspecified' || effort === '—') return null;
  if (requests.some(req => req.turn === main.turn &&
      (resolveReqModel(req, turn) !== model || resolveReqEffort(req, turn) !== effort))) return null;
  return { model, effort };
}

function complete(impact, pool) {
  return (impact.pool ?? 'codex') === pool && impact.plan && !impact.estimate &&
    isIsolatedObservation(impact) && impact.deltaPp <= 100 &&
    impact.hasStart !== false && impact.hasEnd !== false;
}

function median(sorted) {
  return (sorted[Math.floor((sorted.length - 1) / 2)] + sorted[Math.floor(sorted.length / 2)]) / 2;
}

function comparison(sample, currentPp, activity) {
  const samples = sample.length;
  if (samples < MIN_SAMPLES) return { samples };
  const drops = sample.map(entry => entry.drop).sort((a, b) => a - b);
  const medianPp = median(drops);
  const p90Pp = drops[Math.ceil(samples * 0.9) - 1];
  // Integer counters can legitimately give a zero median. A multiplier is
  // undefined there, so a single tick is not evidence of an unusual prompt.
  const unusual = medianPp > 0 && currentPp >= medianPp * 2 && currentPp > p90Pp;
  const metrics = sample.map(entry => activity(entry.group));
  const typical = {};
  for (const field of Object.keys(metrics[0])) {
    const values = metrics.map(item => item[field]);
    typical[field] = values.every(Number.isFinite) ? median(values.sort((a, b) => a - b)) : null;
  }
  return { samples, medianPp, p90Pp, unusual, activity: typical };
}

// Computed on demand for one turn, never during the periodic index scan.
// The two counters may have different sets of completed, isolated prompts.
export function comparedQuota(history, prepared, provider, current, actorKey) {
  const { pool, reference } = current.quotaTurn;
  const impacts = prepared.impacts.get(reference) ?? [];
  const targets = impacts.filter(row => complete(row, pool));
  if (!targets.length) return impacts;
  const selected = configuration(current);
  if (!selected) return impacts;

  const byQuota = new Map(targets.map(row => [row, []]));
  const prior = prepared.groups.filter(group => group.started < current.started &&
    group.knownEnd != null && group.knownEnd <= current.started && group.quotaTurn.pool === pool &&
    group.quotaTurn.lastRequest <= current.started).sort((a, b) => b.started - a.started);
  for (const group of prior) {
    const profile = configuration(group);
    if (profile?.model !== selected.model || profile.effort !== selected.effort) continue;
    const records = prepared.impacts.get(group.quotaTurn.reference) ?? [];
    for (const [target, sample] of byQuota) {
      if (sample.length === MAX_SAMPLES) continue;
      const reading = records.find(row => row.minutes === target.minutes && row.plan === target.plan && complete(row, pool));
      if (reading && Date.parse(reading.after?.at) <= current.started)
        sample.push({ group, drop: reading.deltaPp });
    }
    if (targets.every(row => byQuota.get(row).length === MAX_SAMPLES)) break;
  }

  const metrics = new Map();
  function activity(group) {
    if (!metrics.has(group)) {
      const { requests, turn, quotaTurn } = group;
      const { apiCost, tokensObserved, tokenSamples } = promptUsage(requests, turn, history, provider);
      metrics.set(group, {
        agents: new Set(requests.map(req => actorKey(req, quotaTurn.reference, history))).size,
        calls: requests.length, durationMs: group.knownEnd - group.started,
        tokens: tokenSamples === requests.length ? tokensObserved : null,
        apiUsd: apiCost.pricedRequests === requests.length ? apiCost.usd : null,
      });
    }
    return metrics.get(group);
  }
  return impacts.map(row => byQuota.has(row)
    ? { ...row, comparison: comparison(byQuota.get(row), row.deltaPp, activity) } : row);
}
