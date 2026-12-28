import { mkdtemp, rmdir } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { isAbsolute, join } from 'node:path';
import { invokeClaude, parseClaudeAuthStatus, parseClaudeRateLimits } from './cli.mjs';
import { automaticUsageEnabled } from './local-usage.mjs';

const REFRESH_MS = 5 * 60_000;
const USAGE_ARGS = ['-p', '/usage', '--max-turns', '0', '--safe-mode', '--no-session-persistence',
  '--strict-mcp-config', '--tools', '', '--setting-sources', 'local', '--output-format', 'stream-json', '--verbose'];

function supportsUsage(version) {
  // Only use the local command on the CLI generation tested with SDKUsageReport.
  const match = /^2\.(\d+)\.(\d+) \(Claude Code\)$/i.exec(version.trim());
  return match && (+match[1] > 1 || (+match[1] === 1 && +match[2] >= 300));
}

function subscription(auth) {
  return auth?.loggedIn && auth.authMethod === 'claude.ai' && (auth.accountUuid || auth.email)
    && auth.plan !== 'api';
}

function usageReport(stdout, plan) {
  let report;
  let result;
  for (const line of stdout.split(/\r?\n/)) {
    if (!line.trim()) continue;
    const event = JSON.parse(line);
    if (event.type === 'assistant') {
      if (report || event.local_command_run?.command !== 'usage' || event.message?.model !== '<synthetic>') return null;
      report = event.usage_report;
    }
    if (event.type === 'result') result = event;
  }
  // Free-form text can include older cached bars, prices or unrelated percentages.
  // The SDK only supplies these rows when the server actually returned meters.
  if (result?.local_command !== 'usage' || result.subtype !== 'success' || result.is_error !== false ||
      result.num_turns !== 0 || result.total_cost_usd !== 0 || result.duration_api_ms !== 0 ||
      report?.session?.total_cost_usd !== 0 || report.session.total_api_duration_ms !== 0 ||
      !Array.isArray(report.rate_limits?.limits)) return null;
  return parseClaudeRateLimits(report.rate_limits, plan, Date.now(), { allowNullReset: true });
}

async function queryUsage(executable, auth) {
  const cwd = await mkdtemp(join(tmpdir(), 'quotalab-usage-'));
  const env = { DISABLE_AUTOUPDATER: '1' };
  if (auth.homeOverride) env.CLAUDE_CONFIG_DIR = auth.homeOverride;
  const run = (args, timeout = 5_000) => invokeClaude(executable, args, timeout, env, cwd);
  try {
    if (!supportsUsage((await run(['--version'])).stdout)) return { status: 'unsupported' };
    const start = Date.now();
    const quota = usageReport((await run(USAGE_ARGS, 15_000)).stdout, auth.plan);
    if (!quota) return { status: 'unavailable' };
    // The response has no account identifier. Check the CLI again before attribution.
    const after = parseClaudeAuthStatus((await run(['auth', 'status'])).stdout);
    if (!subscription(after) || after.accountId !== auth.accountId) return { status: 'changed' };
    quota.source = 'claude-usage';
    quota.readMs = Date.parse(quota.observedAt) - start;
    quota.validUntil = new Date(Date.parse(quota.observedAt) + 3 * REFRESH_MS).toISOString();
    return { status: 'ok', quota };
  } finally {
    await rmdir(cwd).catch(() => {});
  }
}

// The desktop collector serializes full samples. Reading the local preference here
// makes turning polling on or off independent of restarting the monitor.
export function createUsagePoller(executable, dataFolder) {
  let last;
  return async function poll(auth, scope, conflict) {
    if (!await automaticUsageEnabled(dataFolder) || conflict) {
      last = undefined;
      return {};
    }
    if (!executable || !isAbsolute(executable) || auth.reason === 'claude-missing') {
      last = undefined;
      return { status: 'missing' };
    }
    if (!scope || !auth.ok || !subscription(auth)) {
      last = undefined;
      return { status: auth.reason === 'claude-timeout' || auth.reason === 'claude-unavailable' ? 'unavailable' : 'login' };
    }
    if (last?.scope !== scope) last = undefined;
    if (!last || Date.now() >= last.next) {
      const reply = await queryUsage(executable, auth).catch(() => ({ status: 'unavailable' }));
      const quota = reply.status === 'unavailable' ? last?.quota : reply.quota;
      last = { scope, status: reply.status, quota, next: Date.now() + REFRESH_MS };
    }
    const now = Date.now();
    if (Date.parse(last.quota?.validUntil) <= now) last.quota = undefined;
    const windows = last.quota?.windows.filter(w => !w.resetsAt || Date.parse(w.resetsAt) > now);
    return { status: last.status, quota: windows?.length ? { ...last.quota, windows } : undefined };
  };
}
