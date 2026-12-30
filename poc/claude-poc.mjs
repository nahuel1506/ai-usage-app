import { randomBytes } from 'node:crypto';
import { resolve } from 'node:path';
import {
  activeClaudeQuota, discoverClaudeModels, findClaudeExecutable, hasLocalClaudeCredentials, latestClaudeSnapshot,
  readClaudeAuthStatus, readClaudeStatusLineQuota,
} from './providers/claude/cli.mjs';
import { recentClaudeHistory } from './providers/claude/sessions.mjs';
import { readClaudeLocalUsage } from './providers/claude/local-usage.mjs';
import { createUsagePoller } from './providers/claude/usage-command.mjs';
import { runCollector, reportCollectorError } from './shared/collector.mjs';
import { collectorOptions } from './shared/collector-options.mjs';
import { resolveClaudeHome } from './shared/config.mjs';
import { quotaBuckets } from './shared/quota-pool.mjs';
import { claudeQuotaPoints, createClaudeRecordingReader, QUOTA_HISTORY_MS, quotaReadingFrame, readClaudeRecordings, recordingScope } from './shared/quota-recordings.mjs';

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
  const pollUsage = options.desktopStream && options.watch && !options.quotaOnly
    ? createUsagePoller(executable, dataFolder) : null;
  let cachedAuth = null;
  let lastAuthCheckMs = 0;

  const homeIdentity = () => `claude-home:${resolve(claudeHome).toLowerCase()}`;

  async function resolveAuthAndScope() {
    // Only automatic polling may reuse a successful auth check.
    if (!cachedAuth || !cachedAuth.ok || Date.now() - lastAuthCheckMs > 60_000) {
      lastAuthCheckMs = Date.now();
      cachedAuth = await readClaudeAuthStatus(executable, undefined, {
        claudeHome,
        explicitHome: Boolean(options.home),
      });
      if (!options.home && cachedAuth.configDirectory) {
        claudeHome = cachedAuth.configDirectory;
      }
    }
    const rawIdentity = cachedAuth.accountId || homeIdentity();
    const accountScope = await recordingScope(dataFolder, rawIdentity);
    await useAccount(accountScope);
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
  const workspace = { selected: null, fileCache: new Map(), allRecent: options.auditQuota };
  const quotaOptions = quotaBuckets('claude');
  let accountScope;
  let recorded = () => [];
  let lastOtherAccount = -Infinity;
  let lastOtherDesktopAccount = -Infinity;

  async function useAccount(scope) {
    if (accountScope === scope) return;
    // Claude shares one statusLine file across logins. A previous account's
    // capture is not evidence of the new account's balance.
    const records = await readClaudeRecordings(recordingsFolder);
    const now = Date.now();
    const other = r => r.accountScope && r.accountScope !== scope && r.time <= now;
    lastOtherAccount = records.findLast(other)?.time ?? -Infinity;
    // The CLI may have been unavailable at the time of a Desktop reading.
    // Only that profile's provisional identity can be rechecked. Keep the
    // strict cutoff for attribution and every report without an organization.
    const homeScope = await recordingScope(dataFolder, homeIdentity());
    lastOtherDesktopAccount = records.findLast(r => other(r) && !(r.accountScope === homeScope
      && r.accountComparable === false && r.quota.source === 'claude-desktop'))?.time ?? -Infinity;
    if (!options.quotaOnly)
      recorded = createClaudeRecordingReader(records.filter(r => r.accountScope === scope), lastOtherAccount);
    accountScope = scope;
    workspace.fileCache.clear();
    workspace.mergedCache = null;
  }

  function readMeters({ auth }) {
    return Promise.all([
      readClaudeStatusLineQuota(dataFolder, auth.plan || 'Claude', { includeExpired: true }),
      readClaudeLocalUsage(claudeHome, auth, options.quotaOnly ? Infinity : lastOtherAccount, executable),
    ]);
  }

  async function readQuota(history, { auth, accountScope }, [bridge, local]) {
    const plan = auth.plan || 'Claude';
    quotaOptions.desktopIntervals = accountScope ? local.intervals : [];
    const usage = await pollUsage?.(auth, accountScope, local.reason === 'claude-account-mismatch');
    if (usage?.status === 'changed') {
      // Discard the whole in-flight sample, including files read before the switch.
      cachedAuth = null;
      quotaOptions.desktopIntervals = [];
      const frame = quotaReadingFrame('claude', null, accountScope);
      return { frame: { ...frame, reason: 'claude-account-changed', usageStatus: 'changed' }, points: [] };
    }
    // Choose one report for display. Independent dated readings still belong to
    // their original intervals even when Desktop has posted a newer balance.
    const desktopCutoff = local.sameOrganization && (auth.accountUuid || auth.email)
      ? lastOtherDesktopAccount : lastOtherAccount;
    const now = Date.now();
    const readings = [usage?.quota, bridge, latestClaudeSnapshot(plan, history?.snapshots), ...local.readings]
      .filter(q => q && Date.parse(q.observedAt) > Math.max(now - QUOTA_HISTORY_MS,
        q.source === 'claude-desktop' ? desktopCutoff : lastOtherAccount))
      .sort((a, b) => Date.parse(b.observedAt) - Date.parse(a.observedAt));
    const quota = readings.map(q => activeClaudeQuota(q, now)).find(Boolean);
    const identified = Boolean(accountScope && auth.ok && (auth.accountUuid || auth.email));
    // One capture can straddle a reset. Preserve closed windows even when the
    // live frame has only its weekly meter, or no active balance at all.
    const points = identified && !options.quotaOnly ? claudeQuotaPoints(readings.flatMap(q =>
      q.windows.map(w => ({ quota: { ...q, windows: [w] }, recorded: options.watch && quota?.windows.includes(w) })))) : [];
    if (quota) {
      const frame = quotaReadingFrame('claude', quota, accountScope);
      if (usage?.status) frame.usageStatus = usage.status;
      frame.accountComparable = quota.source !== 'claude-desktop' && identified;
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
    if (local.readings.some(q => q.source === 'claude-desktop')) reason = 'claude-account-changed';
    else if (local.reason) reason = local.reason;
    else if (reason === 'claude-statusline-required' && local.desktopCli)
      reason = 'claude-desktop-waiting';
    const frame = { ...quotaReadingFrame('claude', null, accountScope), reason, plan };
    if (usage?.status) frame.usageStatus = usage.status;
    if (reason === 'claude-desktop-stale' && Date.parse(local.lastReportAt) > lastOtherAccount)
      frame.lastReportAt = local.lastReportAt;
    return { frame, points };
  }

  if (options.quotaOnly) {
    const authInfo = await resolveAuthAndScope();
    const { frame } = await readQuota(null, authInfo, await readMeters(authInfo));
    console.log(JSON.stringify(frame));
    return;
  }

  await runCollector(options, {
    workspace,
    quotaOptions,
    onSample() { lastAuthCheckMs = 0; },
    recordedPoints: history => recorded(history.snapshots, accountScope ? cachedAuth : null),
    readHistory: () => recentClaudeHistory(claudeHome, salt, options.previews, workspace),
    async collect({ begin, readHistory }) {
      // auth status can redirect the CLI to another profile. Resolve it before
      // selecting a transcript directory or reusing the previous file cache.
      const authInfo = await resolveAuthAndScope();
      // The local meters are independent of the JSONL scan. Wait for both
      // so a transcript failure still publishes the official reading.
      const [sample, meters] = await Promise.allSettled([readHistory(), readMeters(authInfo)]);
      if (meters.status === 'rejected') throw meters.reason;
      const { frame, points } = await readQuota(sample.value?.history, authInfo, meters.value);
      begin(frame, points, accountScope);
      if (sample.status === 'rejected') throw sample.reason;
      return sample.value;
    },
    failureFrame: () => quotaReadingFrame('claude', null, accountScope),
  });
}

main().catch(reportCollectorError);
