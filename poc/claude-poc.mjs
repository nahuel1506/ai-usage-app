import { randomBytes } from 'node:crypto';
import { resolve } from 'node:path';
import {
  discoverClaudeModels, findClaudeExecutable, hasLocalClaudeCredentials, readClaudeAuthStatus, readLatestClaudeQuota,
} from './providers/claude/cli.mjs';
import { recentClaudeHistory } from './providers/claude/sessions.mjs';
import { runCollector, reportCollectorError } from './shared/collector.mjs';
import { collectorOptions } from './shared/collector-options.mjs';
import { resolveClaudeHome } from './shared/config.mjs';
import { quotaBuckets } from './shared/quota-pool.mjs';
import { claudeQuotaPoints, quotaReadingFrame, readClaudeRecordings, recordingScope } from './shared/quota-recordings.mjs';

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

  const salt = randomBytes(32);
  const workspace = { selected: null, fileCache: new Map() };
  let accountScope;
  let recorded = [];
  let lastOtherAccount = -Infinity;

  async function useAccount(scope) {
    if (accountScope === scope) return;
    // Claude shares one statusLine file across logins. A previous account's
    // capture is not evidence of the new account's balance.
    const records = await readClaudeRecordings(recordingsFolder);
    const now = Date.now();
    lastOtherAccount = records.findLast(r => r.accountScope && r.accountScope !== scope && r.time <= now)?.time ?? -Infinity;
    if (!options.quotaOnly)
      recorded = claudeQuotaPoints(records.filter(r => r.accountScope === scope));
    accountScope = scope;
    workspace.fileCache.clear();
    workspace.mergedCache = null;
  }

  async function readQuota(history, authInfo) {
    const { auth, accountScope } = authInfo;
    const plan = auth.plan || 'Claude';
    await useAccount(accountScope);
    const quota = await readLatestClaudeQuota(dataFolder, plan, history?.snapshots);
    if (quota && Date.parse(quota.observedAt) > lastOtherAccount) {
      const frame = quotaReadingFrame('claude', quota, accountScope);
      frame.accountComparable = Boolean(accountScope && auth.ok && auth.accountId);
      return frame;
    }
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

  await useAccount((await resolveAuthAndScope()).accountScope);
  await runCollector(options, {
    workspace,
    quotaOptions: quotaBuckets('claude'),
    recordedPoints: () => recorded,
    readHistory: () => recentClaudeHistory(claudeHome, salt, options.previews, workspace),
    async collect({ begin, readHistory }) {
      const [sample, authInfo] = await Promise.all([readHistory(), resolveAuthAndScope()]);
      const frame = await readQuota(sample.history, authInfo);
      begin(frame, claudeQuotaPoints([{ quota: frame.quota, recorded: options.watch }]), accountScope);
      return sample;
    },
    failureFrame: () => quotaReadingFrame('claude', null, accountScope),
  });
}

main().catch(reportCollectorError);
