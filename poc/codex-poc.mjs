import { randomBytes } from 'node:crypto';
import { join } from 'node:path';
import { changesBetween, reconcile } from './analytics/report.mjs';
import { liveQuotaPoints } from './analytics/interaction-quota.mjs';
import { openCodex } from './providers/codex/app-server.mjs';
import { withDesktopMembership } from './providers/codex/project-membership.mjs';
import { recentHistory } from './providers/codex/rollouts.mjs';
import { runCollector, reportCollectorError } from './shared/collector.mjs';
import { collectorOptions } from './shared/collector-options.mjs';
import { resolveCodexHome } from './shared/config.mjs';
import { prepareProjectIndex, readProjectFolders } from './shared/projects.mjs';
import { loadCodexRecordings, quotaReadingFrame, recordingScope } from './shared/quota-recordings.mjs';

async function refreshProjects(workspace, accountId, client, home, salt, options) {
  if (!workspace || !accountId) return;
  if (workspace.accountId !== accountId) {
    workspace.accountId = accountId;
    workspace.selected = null;
    workspace.projectIndex = undefined;
    workspace.projectCatalogAt = undefined;
    workspace.projectCatalogStale = true;
    workspace.projectRefreshAt = 0;
    workspace.cache.clear();
    workspace.recentCache.clear();
    workspace.headerCache.clear();
  }
  if (Date.now() < workspace.projectRefreshAt) return;
  try {
    const [catalog, folders] = await Promise.all([
      client.projectIndex(),
      readProjectFolders(join(options.dataFolder, 'project-folders.json')),
    ]);
    if (!catalog.projectsPartial || !workspace.projectCatalogAt) {
      const resolved = await withDesktopMembership(home, catalog);
      workspace.projectIndex = prepareProjectIndex(resolved, salt, folders, workspace.projectIndex);
    }
    if (!catalog.projectsPartial) workspace.projectCatalogAt = new Date().toISOString();
    workspace.projectCatalogStale = catalog.partial;
    workspace.projectRefreshAt = Date.now() + options.intervalMs;
  } catch {
    workspace.projectCatalogStale = true;
    workspace.projectRefreshAt = Date.now() + 30_000;
  }
}

async function main() {
  const options = collectorOptions('codex', { defaultInterval: 90, minInterval: 30, samplesRequireWatch: true });
  if (!options) return;
  const home = resolveCodexHome(options.home);
  const executable = options.executable || (process.platform === 'win32' ? 'codex.exe' : 'codex');
  if (options.benchmarkModels || options.quotaOnly) {
    const client = await openCodex(executable, home, false);
    try {
      if (options.benchmarkModels) console.log(JSON.stringify({ models: await client.models() }));
      else {
        const { accountId, sample } = await client.snapshot();
        const scope = await recordingScope(options.dataFolder, accountId);
        console.log(JSON.stringify(quotaReadingFrame('codex', sample, scope)));
      }
    } finally {
      await client.close();
    }
    return;
  }

  const salt = randomBytes(32);
  const workspace = options.sessionView || options.auditQuota
    ? { selected: null, cache: new Map(), recentCache: new Map(), headerCache: new Map(), allRecent: options.auditQuota }
    : undefined;
  let client;
  let previous;
  let account;
  let accountScope = null;
  let accountUsage = null;
  let usageRefreshAt = 0;
  let recorded;

  async function close() {
    await client?.close();
    client = undefined;
    previous = undefined;
  }

  await runCollector(options, {
    workspace,
    announceRecording: true,
    recordFailures: true,
    onSample() {
      if (workspace) workspace.projectRefreshAt = 0;
      usageRefreshAt = 0;
    },
    selectionInfo: () => ({
      projectCatalogAt: workspace.projectCatalogAt,
      projectCatalogStale: workspace.projectCatalogStale,
    }),
    readHistory: () => recentHistory(home, account, salt, options.previews,
      workspace ? { ...workspace, projectIndex: account ? workspace.projectIndex : undefined } : undefined),
    recordedPoints: history => recorded?.(history) ?? [],
    async collect({ begin, readHistory }) {
      client ??= await openCodex(executable, home, Boolean(workspace));
      const current = await client.snapshot();
      const changed = account !== current.accountId;
      if (changed) {
        recorded = undefined;
        account = current.accountId;
        accountScope = options.watch || options.details ? await recordingScope(options.dataFolder, account) : null;
        accountUsage = null;
        usageRefreshAt = 0;
      }
      begin(quotaReadingFrame('codex', current.sample, accountScope), liveQuotaPoints([current], account), account);
      // Only the catalog is needed to establish session ownership. The
      // account totals and recordings can load while the catalog is read.
      const refreshUsage = Date.now() >= usageRefreshAt;
      const [usage, captures, sessions] = await Promise.allSettled([
        refreshUsage ? client.accountUsage() : null,
        recorded ?? loadCodexRecordings(options.recordingsFolder, options.details ? accountScope : null),
        refreshProjects(workspace, account, client, home, salt, options).then(readHistory),
      ]);
      if (captures.status === 'rejected') throw captures.reason;
      recorded = captures.value;
      if (usage.status === 'rejected') throw usage.reason;
      if (refreshUsage) {
        accountUsage = usage.value || accountUsage;
        usageRefreshAt = Date.now() + 300_000;
      }
      if (sessions.status === 'rejected') throw sessions.reason;
      const sample = sessions.value;
      const evidence = {
        reconciliation: reconcile(current.sample, sample.history),
        intervalStartedAt: previous?.sample.observedAt ?? null,
        changes: changesBetween(previous, current, sample.history),
      };
      previous = current;
      return { ...sample, accountUsage, evidence };
    },
    failureFrame(error) {
      const frame = quotaReadingFrame('codex', null, null);
      return error?.reason ? { ...frame, reason: error.reason } : frame;
    },
    async onFailure() {
      await close();
      if (!options.watch) process.exitCode = 1;
    },
    close,
  });
}

main().catch(reportCollectorError);
