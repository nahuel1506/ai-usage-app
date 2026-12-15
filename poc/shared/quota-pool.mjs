// Requests and skill events must agree on the same Antigravity quota pool.
export function antigravityRequestPool(req, turn) {
  const model = req.model ?? (turn?.models?.length === 1 ? turn.models[0] : '');
  return /gemini/i.test(model) ? 'gemini' : /claude|gpt/i.test(model) ? 'claude_gpt' : null;
}
