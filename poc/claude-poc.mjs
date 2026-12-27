import { randomBytes } from 'node:crypto';
import { resolve } from 'node:path';
import {
  discoverClaudeModels, findClaudeExecutable, hasLocalClaudeCredentials, latestClaudeSnapshot,
  readClaudeAuthStatus, readClaudeStatusLineQuota,
} from './providers/claude/cli.mjs';
import { recentClaudeHistory } from './providers/claude/sessions.mjs';
import { readClaudeLocalUsage } from './providers/claude/local-usage.mjs';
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
  const quotaOptions = quotaBuckets('claude');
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
    const [bridge, local] = await Promise.all([
      readClaudeStatusLineQuota(dataFolder, plan),
      readClaudeLocalUsage(claudeHome, auth, options.quotaOnly ? Infinity : lastOtherAccount),
    ]);
    quotaOptions.desktopIntervals = accountScope ? local.intervals : [];
    // Choose one report for display. Independent dated readings still belong to
    // their original intervals even when Desktop has posted a newer balance.
    const readings = [bridge, latestClaudeSnapshot(plan, history?.snapshots), ...local.readings]
      .filter(q => q && Date.parse(q.observedAt) > lastOtherAccount)
      .sort((a, b) => Date.parse(b.observedAt) - Date.parse(a.observedAt));
    const quota = readings[0];
    if (quota) {
      const frame = quotaReadingFrame('claude', quota, accountScope);
      const identified = Boolean(accountScope && auth.ok && (auth.accountUuid || auth.email));
      frame.accountComparable = quota.source !== 'claude-desktop' && identified;
      const points = identified ? claudeQuotaPoints(readings.map(q => ({ quota: q, recorded: options.watch && q === quota }))) : [];
      return { frame, points };
    }
    let reason = !auth.ok && auth.reason
      ? auth.reason
      : 'claude-statusline-required';
    if (reason === 'claude-auth-unsupported') {
      reason = 'claude-statusline-required';
    } else if ((reason === 'claude-sign-in-required' || reason === 'claude-unavailable') && await hasLocalActiveSession(history)) {
      reason = 'claude-statusline-required';
    }
    if (local.reason) reason = local.reason;
    else if (reason === 'claude-statusline-required' && /[\\/]Claude-Data[\\/]/i.test(executable))
      reason = 'claude-desktop-waiting';
    return { frame: { ...quotaReadingFrame('claude', null, accountScope), reason, plan }, points: [] };
  }

  if (options.quotaOnly) {
    const { frame } = await readQuota(null, await resolveAuthAndScope());
    console.log(JSON.stringify(frame));
    return;
  }

  await useAccount((await resolveAuthAndScope()).accountScope);
  await runCollector(options, {
    workspace,
    quotaOptions,
    recordedPoints(history) {
      if (!cachedAuth?.ok || !(cachedAuth.accountUuid || cachedAuth.email) || !accountScope) return recorded;
      const events = history.snapshots.filter(s => s.time > lastOtherAccount)
        .map(s => ({ ...s, scope: 'same', plan: cachedAuth.plan || s.plan }));
      return events.length ? recorded.concat(events) : recorded;
    },
    readHistory: () => recentClaudeHistory(claudeHome, salt, options.previews, workspace),
    async collect({ begin, readHistory }) {
      const [sample, authInfo] = await Promise.all([readHistory(), resolveAuthAndScope()]);
      const { frame, points } = await readQuota(sample.history, authInfo);
      begin(frame, points, accountScope);
      return sample;
    },
    failureFrame: () => quotaReadingFrame('claude', null, accountScope),
  });
}

main().catch(reportCollectorError);
