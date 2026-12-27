// Requests and skill events must agree on the same Antigravity quota pool.
export function antigravityRequestPool(req, turn) {
  const model = req.model ?? (turn?.models?.length === 1 ? turn.models[0] : '');
  if (/orchestrator/i.test(model)) return null;
  return /gemini/i.test(model) ? 'gemini' : /claude|gpt/i.test(model) ? 'claude_gpt' : null;
}

// Providers with separate quota series expose the same two time scales per pool.
export function quotaBuckets(provider, pools = [provider]) {
  return { provider, buckets: pools.flatMap(pool => [300, 10080].map(minutes => ({ pool, minutes }))) };
}
