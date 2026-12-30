// Resolve the model and usage of a call independently of which report consumes it.
import { aggregateCosts, normalizeTokens, priceRequest } from './pricing.mjs';

export function emptyComposition() {
  return { freshInput: 0, cacheRead: 0, cacheWrite: 0, output: 0, reasoning: 0, samples: 0 };
}

export function addComposition(target, composition) {
  if (!composition) return;
  target.freshInput += composition.freshInput;
  target.cacheRead += composition.cacheRead;
  target.cacheWrite += composition.cacheWrite;
  target.output += composition.output;
  target.reasoning += composition.reasoning;
  target.samples += composition.samples;
}

export function summarizeRequests(requests, provider = 'codex') {
  const observedCounts = {};
  const tokenComposition = emptyComposition();
  const fieldCoverage = {};
  let tokensObserved = 0;
  let tokenSamples = 0;
  let maxContextTokens = null;
  for (const { usage } of requests) {
    const { total, composition, observedContext } = normalizeTokens(usage, provider);
    addComposition(tokenComposition, composition);
    if (observedContext !== null) maxContextTokens = Math.max(maxContextTokens ?? 0, observedContext);
    if (total !== null) {
      tokensObserved += total;
      tokenSamples++;
    }
    for (const field in usage) {
      const value = usage[field];
      if (!Number.isFinite(value) || !Object.hasOwn(usage, field)) continue;
      observedCounts[field] = (observedCounts[field] ?? 0) + value;
      fieldCoverage[field] = (fieldCoverage[field] ?? 0) + 1;
    }
  }
  return { observedRequests: requests.length, observedCounts, fieldCoverage, tokensObserved, tokenSamples,
    tokenComposition, maxContextTokens };
}

export function resolveReqEffort(req, turn) {
  return req.effort ?? (turn?.efforts?.length === 1 ? turn.efforts[0] : null) ?? 'unspecified';
}

export function resolveReqModel(req, turn) {
  return req.model ?? (turn?.models?.length === 1 ? turn.models[0] : null) ?? 'Sin identificar';
}

export function isQuestion(turn) {
  return turn.scope === 'same' && !turn.child && !turn.familyConflict && (turn.composer || turn.messages?.size);
}

export function getPricedRequest(req, model, provider, pricedCache) {
  let priced = pricedCache?.get(req);
  if (priced === undefined) {
    priced = priceRequest(req.usage, model === 'Sin identificar' ? null : model, { provider, at: req.time });
    pricedCache?.set(req, priced);
  }
  return priced;
}

// The recent and monthly reports can see different slices of one turn.
// Reuse only a whole run, with the original order and inferred labels.
export function matchingRun(runs, requests, offset, turn) {
  const prior = runs?.get(requests[offset]);
  if (!prior || prior.turn !== turn) return;
  for (let i = 0; i < prior.calls.length; i++) if (requests[offset + i] !== prior.calls[i]) return;
  return prior;
}

export function accountPrices(requests, history, provider, pricedCache, runs) {
  const prices = [];
  for (let i = 0; i < requests.length;) {
    const req = requests[i];
    const turn = history.turns.get(req.turn);
    const prior = matchingRun(runs, requests, i, turn);
    if (prior) {
      for (const price of prior.prices) prices.push(price);
      i += prior.calls.length;
    } else {
      prices.push(getPricedRequest(req, resolveReqModel(req, turn), provider, pricedCache));
      i++;
    }
  }
  return prices;
}

// Use the same pricing rule as the selected chat, including subagents that
// inherit their parent's model. Don't cache an inferred model as an observed one.
export function interactionPrices(requests, turn, history, provider, cache) {
  return requests.map(req => {
    const model = resolveReqModel(req, history.turns.get(req.turn));
    if (model === 'Sin identificar' && turn?.models?.length === 1)
      return getPricedRequest(req, turn.models[0], provider);
    return getPricedRequest(req, model, provider, cache);
  });
}

export function promptUsage(calls, turn, history, provider, cache) {
  let tokensObserved = 0;
  let tokenSamples = 0;
  for (const call of calls) {
    const { total } = normalizeTokens(call.usage, provider);
    if (total !== null) {
      tokensObserved += total;
      tokenSamples++;
    }
  }
  const { usd, pricedRequests, totalRequests, breakdown, missingReasons } =
    aggregateCosts(interactionPrices(calls, turn, history, provider, cache));
  return { observedRequests: calls.length, tokensObserved, tokenSamples,
    apiCost: { usd, pricedRequests, totalRequests, breakdown, missingReasons } };
}
