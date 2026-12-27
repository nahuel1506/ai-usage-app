import { randomBytes } from 'node:crypto';
import { resolve } from 'node:path';
import {
  discoverClaudeModels, findClaudeExecutable, hasLocalClaudeCredentials, readClaudeAuthStatus, readClaudeStatusLineQuota,
} from './providers/claude/cli.mjs';
import { recentClaudeHistory } from './providers/claude/sessions.mjs';
import { runCollector, reportCollectorError } from './shared/collector.mjs';
import { collectorOptions } from './shared/collector-options.mjs';
import { resolveClaudeHome } from './shared/config.mjs';
import { quotaBuckets } from './shared/quota-pool.mjs';
import { claudeQuotaPoints, quotaReadingFrame, readClaudeRecordings, recordingScope } from './shared/quota-recordings.mjs';

function latestTranscriptQuota(history, fallbackPlan) {
  if (!history?.snapshots?.length) return null;
  const now = Date.now();
  const byMinutes = new Map();
  for (const snap of history.snapshots) {
    if (!Number.isFinite(snap.usedPercent) || !snap.minutes) continue;
    if (snap.resetsAt && Date.parse(snap.resetsAt) < now - 60_000) continue;
    const prev = byMinutes.get(snap.minutes);
    if (!prev || snap.time > prev.time) byMinutes.set(snap.minutes, snap);
  }
  const windows = [...byMinutes.values()].map(s => ({
    pool: 'claude',
    slot: s.minutes === 10080 ? 'secondary' : 'primary',
    minutes: s.minutes,
    usedPercent: s.usedPercent,
    resetsAt: s.resetsAt ?? null,
  }));
  if (!windows.length) return null;
  const newestTime = Math.max(...[...byMinutes.values()].map(s => s.time));
  return {
    source: 'claude-jsonl',
    observedAt: new Date(newestTime).toISOString(),
    readMs: 0,
    plan: fallbackPlan || 'Claude',
    windows,
  };
}

async function main() {
  const options = collectorOptions('claude');
  if (!options) return;
  const { dataFolder, recordingsFolder } = options;
  let claudeHome = resolveClaudeHome(options.home);
  if (options.benchmarkModels) {
    const models = await discoverClaudeModels({ dataFolder, claudeHome });
    console.log(JSON.stringify({ models }));
    return;
  }

  const executable = await findClaudeExecutable(options.executable);
  let cachedAuth = null;
  let lastAuthCheckMs = 0;

  async function resolveAuthAndScope() {
    // Only cache positive auth for 60s; always re-check after a failure so manual Refresh picks up a fresh login immediately.
    if (!cachedAuth || !cachedAuth.ok || Date.now() - lastAuthCheckMs > 60_000) {
      cachedAuth = await readClaudeAuthStatus(executable, undefined, {
        claudeHome,
        explicitHome: Boolean(options.home),
      });
      lastAuthCheckMs = Date.now();
      if (!options.home && cachedAuth.configDirectory) {
        claudeHome = cachedAuth.configDirectory;
      }
    }
    const rawIdentity = cachedAuth.accountId || `claude-home:${resolve(claudeHome).toLowerCase()}`;
    const accountScope = await recordingScope(dataFolder, rawIdentity);
    return { auth: cachedAuth, accountScope };
  }

  async function hasLocalActiveSession(history) {
    if (await hasLocalClaudeCredentials(claudeHome)) return true;
    const cutoff = Date.now() - 24 * 3600 * 1000;
    return Boolean(history?.sessionCatalog?.some(s => {
      const ts = s?.updatedAt ? Date.parse(s.updatedAt) : NaN;
      return Number.isFinite(ts) && ts >= cutoff;
    }));
  }

  async function readQuota(history, authInfo) {
    const { auth, accountScope } = authInfo;
    const plan = auth.plan || 'Claude';
    const quota = await readClaudeStatusLineQuota(dataFolder, plan) ?? latestTranscriptQuota(history, plan);
    if (quota) return quotaReadingFrame('claude', quota, accountScope);
    let reason = !auth.ok && auth.reason
      ? auth.reason
      : 'claude-statusline-required';
    if (reason === 'claude-auth-unsupported') {
      reason = 'claude-statusline-required';
    } else if ((reason === 'claude-sign-in-required' || reason === 'claude-unavailable') && await hasLocalActiveSession(history)) {
      reason = 'claude-statusline-required';
    }
    return { ...quotaReadingFrame('claude', null, accountScope), reason, plan };
  }

  if (options.quotaOnly) {
    console.log(JSON.stringify(await readQuota(null, await resolveAuthAndScope())));
    return;
  }

  const salt = randomBytes(32);
  const workspace = { selected: null, fileCache: new Map() };
  let { accountScope } = await resolveAuthAndScope();
  let recorded = claudeQuotaPoints(await readClaudeRecordings(recordingsFolder, accountScope));

  await runCollector(options, {
    workspace,
    quotaOptions: quotaBuckets('claude'),
    recordedPoints: () => recorded,
    readHistory: () => recentClaudeHistory(claudeHome, salt, options.previews, workspace),
    async collect({ begin, readHistory }) {
      const [sample, authInfo] = await Promise.all([readHistory(), resolveAuthAndScope()]);
      const frame = await readQuota(sample.history, authInfo);
      if (authInfo.accountScope && authInfo.accountScope !== accountScope) {
        accountScope = authInfo.accountScope;
        recorded = claudeQuotaPoints(await readClaudeRecordings(recordingsFolder, accountScope));
        workspace.fileCache.clear();
        workspace.mergedCache = null;
      }
      begin(frame, claudeQuotaPoints([{ quota: frame.quota, recorded: options.watch }]), accountScope);
      return sample;
    },
    failureFrame: () => quotaReadingFrame('claude', null, accountScope),
  });
}

main().catch(reportCollectorError);
