import { mkdir } from 'node:fs/promises';
import { analyticsSummary, interactionSummary, prepareQuotaReport, requestSummary } from '../analytics/report.mjs';
import { nextRefresh } from '../analytics/desktop-refresh.mjs';
import { createMonitorLifecycle, createPricingSyncController } from './collector-runtime.mjs';
import { MonitorStream } from './monitor-stream.mjs';
import { createQuotaRecorder, MAX_CAPTURE_COUNT, monthlyRecordingPath, quotaReadingFrame } from './quota-recordings.mjs';

function chatIndex(snapshot, selection, summariesOnly, pricedCache) {
  const { history, since, until, quotaPoints, quotaOptions, prepared } = snapshot;
  const index = interactionSummary(history, since, until, quotaPoints, Boolean(selection),
    quotaOptions, prepared, { summariesOnly, pricedCache, refreshCache: snapshot.refreshCache });
  if (selection) Object.assign(index, selection);
  return index;
}

// A session request may reuse a complete catalog entry without polling quota.
// Partial entries require a fresh read, retaining the original selection ID.
function selectCachedSession(snapshot, session) {
  if (!session) return null;
  const entry = snapshot.history.sessionCatalog?.find(row => row.reference === session);
  if (!entry || entry.partial) return null;
  return { ...snapshot, history: { ...snapshot.history, selectedSession: session } };
}

// Providers decide when a quota reading is ready and how to load their history.
// This boundary owns revisions, polling, the per-account buffer and both output formats.
export async function runCollector(options, source, services = {}) {
  const { provider, watch, intervalMs, stopOnStdinClose, sessionView, details, hours } = options;
  const { workspace, quotaOptions } = source;
  // Disk stores whole captures. In memory each pool and time scale is a separate point.
  const maxLivePoints = MAX_CAPTURE_COUNT * (quotaOptions?.buckets?.length ?? 2);
  const stream = services.stream ?? (options.desktopStream ? new MonitorStream(undefined, options) : null);
  const pricingSync = services.pricingSync ?? await createPricingSyncController(options.dataFolder, { localOnly: options.auditQuota });
  const record = watch ? createQuotaRecorder(options.recordingsFolder, provider, source.recordFailures) : null;
  if (watch) {
    await mkdir(options.recordingsFolder, { recursive: true, mode: 0o700 });
    if (source.announceRecording) console.error('Grabación local: ' + monthlyRecordingPath(options.recordingsFolder, provider));
  }

  const lifecycle = createMonitorLifecycle({
    watch, intervalMs, stopOnStdinClose, stream, pricingSync, commands: services.commands,
    onSample: source.onSample,
    onSession(session, selectionId) {
      if (!workspace) return false;
      workspace.selected = session;
      workspace.selectionId = selectionId;
    },
  });

  let lastSnapshot;
  let refreshCache;
  let account;
  const live = [];
  const latestByMeter = new Map();
  function selection() {
    return sessionView ? {
      requestedSession: workspace.selected ?? null, selectionId: workspace.selectionId,
      ...source.selectionInfo?.(),
    } : undefined;
  }

  async function readHistory() {
    const requested = selection();
    return { selection: requested, history: await source.readHistory() };
  }

  function prepare(history, pricedCache) {
    const recorded = source.recordedPoints(history);
    const quotaPoints = live.length ? recorded.concat(live) : recorded;
    const until = Date.now();
    const since = until - hours * 3_600_000;
    if (stream) refreshCache = nextRefresh(refreshCache, history, until, provider);
    const prepared = prepareQuotaReport(history, until, provider, quotaPoints, quotaOptions, pricedCache, refreshCache);
    return { history, quotaOptions, quotaPoints, until, since, prepared, refreshCache };
  }

  async function publishSession() {
    const cached = selectCachedSession(lastSnapshot, workspace.selected);
    const { selection: requested, history } = cached
      ? { selection: selection(), history: cached.history }
      : await readHistory();
    const snapshot = cached ?? prepare(history);
    stream.publishChats(chatIndex(snapshot, requested, true), { history, prepared: snapshot.prepared, provider });
  }

  function render(frame) {
    if (!stream) console.log(JSON.stringify(frame, null, watch || options.json ? undefined : 2));
  }

  async function fullCycle() {
    let frame, observationPoints, pending, saved = false;
    function begin(reading, points, identity = reading.accountScope) {
      if (identity !== account) {
        account = identity;
        live.length = 0;
        latestByMeter.clear();
        lastSnapshot = null;
        refreshCache = undefined;
      }
      // A cache may return the same event for hours. Preserve independent
      // samples at equal percentages, but don't evict history on a reread.
      for (const point of points) {
        const key = `${point.source}/${point.pool}/${point.minutes}`;
        const last = latestByMeter.get(key);
        if (last && last.time === point.time && last.usedPercent === point.usedPercent
            && last.resetsAt === point.resetsAt && last.plan === point.plan
            && last.accountComparable === point.accountComparable && last.scope === point.scope) continue;
        latestByMeter.set(key, point);
        live.push(point);
      }
      if (live.length > maxLivePoints) live.splice(0, live.length - maxLivePoints);
      frame = reading;
      observationPoints = points;
      // Write the desktop meter immediately. A slow history scan, cancellation
      // or a failed report must not erase it. CLI recordings retain their summary.
      if (record && options.desktopStream) {
        pending = record(frame, points).then(() => { saved = true; }, error => { console.error(error.message); });
      }
      stream?.begin(reading);
    }
    try {
      await pricingSync.maybeRefresh();
      const sample = await source.collect({ begin, readHistory });
      await pending;
      const { history, selection: requested } = sample;
      // Keep detailed rates local to the poll. Only the compact monthly
      // amounts can survive a refresh with the same account and tariff.
      const pricedCache = new WeakMap();
      const snapshot = prepare(history, pricedCache);
      if (options.auditQuota) {
        const { auditQuota } = await import('../analytics/quota-audit.mjs');
        return render(auditQuota({ provider, history, prepared: snapshot.prepared, pricedCache }));
      }
      lastSnapshot = snapshot;
      const { quotaPoints, until, since, prepared } = snapshot;
      const index = details ? chatIndex(snapshot, requested, Boolean(stream), pricedCache) : undefined;
      const evidence = {
        historyCoverage: history.coverage,
        tokenRecords: requestSummary(history, since, until, provider, pricedCache, refreshCache),
        reconciliation: [], intervalStartedAt: null, changes: [],
        ...sample.evidence,
      };
      const reading = { ...frame, ...evidence };
      if (!saved && record) {
        await record(reading, observationPoints);
        saved = true;
      }
      if (index) stream?.publishChats(index, { history, prepared, provider });
      const analytics = analyticsSummary(history, until, provider, quotaPoints, quotaOptions, prepared, {
        desktopLean: Boolean(stream), accountUsage: sample.accountUsage, pricedCache, refreshCache,
      });
      stream?.report('analytics', { analytics, ...evidence });
      render({ ...reading, ...(index ? { interactionDetails: index } : {}), analytics });
    } catch (error) {
      lastSnapshot = null;
      refreshCache = undefined;
      if (!watch && !stream) throw error;
      const failure = source.failureFrame?.(error) ?? quotaReadingFrame(provider, null, account);
      if (stream && frame) stream.report('analysis-error', { reason: 'analysis-unavailable' });
      else if (stream) stream.begin(failure);
      else render(failure);
      await pending;
      if (!saved && record) await record(frame ?? failure, observationPoints);
      console.error(error.message);
      await source.onFailure?.();
    }
  }

  try {
    for (let count = 0; count < options.samples;) {
      const cycle = await lifecycle.nextCycle();
      if (!cycle) break;
      if (cycle === 'session' && stream && sessionView && details && lastSnapshot) {
        try {
          await publishSession();
          continue;
        } catch { /* A full sample can recover from a stale session. */ }
      }
      await fullCycle();
      count++;
      lifecycle.finishFullCycle();
    }
  } finally {
    lifecycle.cleanup();
    await source.close?.();
  }
}

export function reportCollectorError(error) {
  console.error(error.message);
  process.exitCode = 1;
}
