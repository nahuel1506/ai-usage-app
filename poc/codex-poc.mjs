import { randomBytes } from 'node:crypto';
import { appendFile, mkdir } from 'node:fs/promises';
import { isAbsolute, join } from 'node:path';
import { parseArgs } from 'node:util';
import { liveQuotaPoints } from './analytics/interaction-quota.mjs';
import { resolveCodexHome } from './shared/config.mjs';
import { monthlyRecordingPath, quotaReadingFrame, recordedQuotaPoints, readQuotaRecordings, recordingScope } from './shared/quota-recordings.mjs';
import { prepareProjectIndex, readProjectFolders } from './shared/projects.mjs';
import { openCodex } from './providers/codex/app-server.mjs';
import { withDesktopMembership } from './providers/codex/project-membership.mjs';
import {
  buildCachedSessionDetails,
  createMonitorLifecycle,
  createPricingSyncController,
  defaultDataFolder,
  numberInRange,
  prepareMonitorReports,
} from './shared/collector-runtime.mjs';
import { recentHistory } from './providers/codex/rollouts.mjs';
import { analyticsSummary, changesBetween, reconcile, requestSummary } from './analytics/report.mjs';
import { MonitorStream } from './shared/monitor-stream.mjs';

const HELP = `node poc/codex-poc.mjs
node poc/codex-poc.mjs --watch --interval 90 [--samples 10]
Opciones adicionales: --hours 24, --home RUTA_ABSOLUTA, --codex RUTA_ABSOLUTA, --help`;

async function main() {
  const { values } = parseArgs({ options: {
    help: { type: 'boolean' },
    watch: { type: 'boolean' },
    json: { type: 'boolean' },
    'quota-only': { type: 'boolean' },
    'benchmark-models': { type: 'boolean' },
    details: { type: 'boolean' },
    'question-previews': { type: 'boolean' },
    'session-view': { type: 'boolean' },
    'desktop-stream': { type: 'boolean' },
    'stop-on-stdin-close': { type: 'boolean' },
    interval: { type: 'string', default: '90' },
    samples: { type: 'string' },
    hours: { type: 'string', default: '24' },
    home: { type: 'string' },
    codex: { type: 'string' },
  } });
  if (values.help) {
    console.log(HELP);
    return;
  }
  if (values.samples && !values.watch) throw new Error('--samples requiere --watch.');
  const interval = numberInRange(values.interval, '--interval', 30, 3600);
  const samples = values.samples ? numberInRange(values.samples, '--samples', 1, 10000) : Infinity;
  const hours = numberInRange(values.hours, '--hours', 1, 168);
  if (values.home && !isAbsolute(values.home)) throw new Error('--home requiere una ruta absoluta.');
  if (values.codex && !isAbsolute(values.codex)) throw new Error('--codex requiere una ruta absoluta.');

  const home = resolveCodexHome(values.home);
  const executable = values.codex || (process.platform === 'win32' ? 'codex.exe' : 'codex');
  const dataFolder = defaultDataFolder();
  if (values['benchmark-models']) {
    const client = await openCodex(executable, home, false);
    try { console.log(JSON.stringify({ models: await client.models() })); }
    finally { await client.close(); }
    return;
  }
  if (values['quota-only']) {
    const client = await openCodex(executable, home, false);
    try {
      const { accountId, sample } = await client.snapshot();
      const accountScope = await recordingScope(dataFolder, accountId);
      console.log(JSON.stringify(quotaReadingFrame('codex', sample, accountScope)));
    } finally {
      await client.close();
    }
    return;
  }

  const recordingsFolder = join(dataFolder, 'poc');
  const pricingSync = await createPricingSyncController(dataFolder);
  const salt = randomBytes(32);
  const stream = values['desktop-stream'] ? new MonitorStream() : null;
  const workspace = values['session-view']
    ? { selected: null, cache: new Map(), recentCache: new Map(), headerCache: new Map() }
    : undefined;

  const { nextCycle, finishFullCycle, cleanup } = createMonitorLifecycle({
    watch: Boolean(values.watch),
    intervalMs: interval * 1000,
    stopOnStdinClose: Boolean(values['stop-on-stdin-close']),
    stream,
    onSession(session, selectionId) {
      if (!workspace) return false;
      workspace.selected = session;
      workspace.selectionId = selectionId;
      return true;
    },
    onSample() {
      if (workspace) workspace.projectRefreshAt = 0;
      accountUsageRefreshAt = 0;
    },
  });

  let client;
  let output;
  let previous;
  let currentAccount;
  let accountScope = null;
  let cachedAccountUsage = null;
  let accountUsageRefreshAt = 0;
  let recordings = [];
  let cachedRecordedPoints = null;
  const livePoints = [];
  let lastSnapshot = null;

  function currentSelection() {
    return workspace ? {
      requestedSession: workspace.selected ?? null,
      selectionId: workspace.selectionId,
      projectCatalogAt: workspace.projectCatalogAt,
      projectCatalogStale: workspace.projectCatalogStale,
    } : undefined;
  }

  async function readReport(accountId) {
    const selection = currentSelection();
    const history = await recentHistory(home, accountId, salt, Boolean(values.details && values['question-previews']),
      workspace ? { ...workspace, projectIndex: accountId ? workspace.projectIndex : undefined, selected: selection.requestedSession } : undefined);
    const recordedPts = cachedRecordedPoints ?? recordedQuotaPoints(recordings, accountScope, history);
    const quotaPoints = livePoints.length ? recordedPts.concat(livePoints) : recordedPts;
    const report = prepareMonitorReports(history, {
      hours, provider: 'codex', quotaPoints, selection,
      includeDetails: values.details, summariesOnly: Boolean(stream),
    });
    return { history, quotaPoints, ...report };
  }

  async function record(frame, interactionDetails, analytics) {
    if (output) {
      await appendFile(output, JSON.stringify(frame) + '\n', { mode: 0o600 });
    }
    if (stream) return;
    const rendered = {
      ...frame,
      ...(interactionDetails ? { interactionDetails } : {}),
      ...(analytics ? { analytics } : {}),
    };
    console.log(values.watch || values.json ? JSON.stringify(rendered) : JSON.stringify(rendered, null, 2));
  }

  try {
    if (values.watch) {
      await mkdir(recordingsFolder, { recursive: true, mode: 0o700 });
      output = monthlyRecordingPath(recordingsFolder, 'codex');
      console.error('Grabación local: ' + output);
    }
    for (let fullSamples = 0; fullSamples < (values.watch ? samples : 1);) {
      const cycle = await nextCycle();
      if (!cycle) break;
      if (cycle === 'session' && stream && workspace && values.details && previous && client) {
        try {
          const cached = buildCachedSessionDetails(lastSnapshot, workspace.selected, currentSelection(), {
            summariesOnly: true,
          });
          if (cached?.details) {
            stream.publishChats(cached.details, { history: cached.history, prepared: cached.prepared, provider: 'codex' });
            continue;
          }
          const { history, prepared, details } = await readReport(previous.accountId);
          stream.publishChats(details, { history, prepared, provider: 'codex' });
          continue;
        } catch { /* Retry through the full collection path. */ }
      }
      let quotaPublished = false;
      try {
        pricingSync.maybeRefresh();
        client ??= await openCodex(executable, home, Boolean(workspace));
        const current = await client.snapshot();
        const accountChanged = currentAccount !== current.accountId;
        if (accountChanged) {
          currentAccount = current.accountId;
          accountScope = values.watch || values.details ? await recordingScope(dataFolder, currentAccount) : null;
          cachedAccountUsage = null;
          accountUsageRefreshAt = 0;
          livePoints.length = 0;
          lastSnapshot = null;
        }
        if (Date.now() >= accountUsageRefreshAt) {
          const freshUsage = await client.accountUsage();
          if (freshUsage) cachedAccountUsage = freshUsage;
          accountUsageRefreshAt = Date.now() + 300_000;
        }
        const quotaFrame = quotaReadingFrame('codex', current.sample, accountScope);
        stream?.begin(quotaFrame);
        quotaPublished = Boolean(stream);
        if (accountChanged) {
          recordings = accountScope && values.details ? await readQuotaRecordings(recordingsFolder) : [];
          const hasLegacy = recordings.some(r => r.accountScope === undefined);
          cachedRecordedPoints = hasLegacy ? null : recordedQuotaPoints(recordings, accountScope, null);
        }
        const addedLive = liveQuotaPoints([current], current.accountId);
        if (addedLive.length) {
          livePoints.push(...addedLive);
          if (livePoints.length > 80_000) livePoints.splice(0, livePoints.length - 80_000);
        }
        if (workspace && current.accountId) {
          if (workspace.accountId !== current.accountId) {
            workspace.accountId = current.accountId;
            workspace.selected = null;
            workspace.projectIndex = undefined;
            workspace.projectCatalogAt = undefined;
            workspace.projectCatalogStale = true;
            workspace.projectRefreshAt = 0;
            workspace.cache.clear();
            workspace.recentCache?.clear();
            workspace.headerCache?.clear();
          }
          if (Date.now() >= workspace.projectRefreshAt) {
            try {
              const [catalog, folders] = await Promise.all([
                client.projectIndex(),
                readProjectFolders(join(dataFolder, 'project-folders.json')),
              ]);
              if (!catalog.partial || !workspace.projectCatalogAt)
                workspace.projectIndex = prepareProjectIndex(await withDesktopMembership(home, catalog), salt, folders);
              if (!catalog.partial) workspace.projectCatalogAt = new Date().toISOString();
              workspace.projectCatalogStale = catalog.partial;
              workspace.projectRefreshAt = Date.now() + interval * 1000;
            } catch {
              workspace.projectCatalogStale = true;
              workspace.projectRefreshAt = Date.now() + 30000;
            }
          }
        }
        const { history, quotaPoints, until, since, prepared, details } = await readReport(current.accountId);
        lastSnapshot = { history, prepared, quotaPoints, until, since };
        const evidence = {
          historyCoverage: history.coverage,
          tokenRecords: requestSummary(history, since, until),
          reconciliation: reconcile(current.sample, history),
          intervalStartedAt: previous?.sample.observedAt ?? null,
          changes: changesBetween(previous, current, history),
        };
        if (details) stream?.publishChats(details, { history, prepared, provider: 'codex' });
        const analytics = analyticsSummary(history, until, 'codex', quotaPoints, undefined, prepared, {
          desktopLean: Boolean(stream),
          accountUsage: cachedAccountUsage,
        });
        stream?.report('analytics', { analytics, ...evidence });
        await record({ ...quotaFrame, ...evidence }, details, analytics);
        previous = current;
        if (process.exitCode === 1) process.exitCode = 0;
      } catch (error) {
        if (!values.watch && !stream) throw error;
        const baseFailure = quotaReadingFrame('codex', null, null);
        const failure = error?.reason ? { ...baseFailure, reason: error.reason } : baseFailure;
        if (stream) {
          if (quotaPublished) stream.report('analysis-error', { reason: 'analysis-unavailable' });
          else stream.begin(failure);
        }
        await record(failure);
        console.error(error.message);
        await client?.close();
        client = undefined;
        previous = undefined;
        lastSnapshot = null;
        if (!values.watch) process.exitCode = 1;
      } finally {
        fullSamples++;
        finishFullCycle();
      }
    }
  } finally {
    await client?.close();
    cleanup();
  }
}

main().catch(error => {
  // Errors raised by the transport are sanitized at the boundary.
  console.error(error.message);
  process.exitCode = 1;
});
