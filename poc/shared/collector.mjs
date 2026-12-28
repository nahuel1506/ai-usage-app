import { appendFile, mkdir } from 'node:fs/promises';
import { analyticsSummary, interactionSummary, prepareQuotaReport, requestSummary } from '../analytics/report.mjs';
import { createMonitorLifecycle, createPricingSyncController } from './collector-runtime.mjs';
import { MonitorStream } from './monitor-stream.mjs';
import { monthlyRecordingPath, quotaReadingFrame } from './quota-recordings.mjs';

const MAX_LIVE_POINTS = 80_000;

function chatIndex(snapshot, selection, summariesOnly, pricedCache) {
  const { history, since, until, quotaPoints, quotaOptions, prepared } = snapshot;
  const index = interactionSummary(history, since, until, quotaPoints, Boolean(selection),
    quotaOptions, prepared, { summariesOnly, pricedCache });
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
  const stream = services.stream ?? (options.desktopStream ? new MonitorStream() : null);
  const pricingSync = services.pricingSync ?? await createPricingSyncController(options.dataFolder);
  const output = watch ? monthlyRecordingPath(options.recordingsFolder, provider) : null;
  if (output) {
    await mkdir(options.recordingsFolder, { recursive: true, mode: 0o700 });
    if (source.announceRecording) console.error('Grabación local: ' + output);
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
  let account;
  const live = [];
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
    const prepared = prepareQuotaReport(history, until, provider, quotaPoints, quotaOptions, pricedCache);
    return { history, quotaOptions, quotaPoints, until, since, prepared };
  }

  async function publishSession() {
    const cached = selectCachedSession(lastSnapshot, workspace.selected);
    const { selection: requested, history } = cached
      ? { selection: selection(), history: cached.history }
      : await readHistory();
    const snapshot = cached ?? prepare(history);
    stream.publishChats(chatIndex(snapshot, requested, true), { history, prepared: snapshot.prepared, provider });
  }

  // A monitor can refresh chats more frequently than the provider publishes a
  // balance. Record each observation once, keeping per-attempt reconciliation intact.
  let lastObservation;
  async function record(frame) {
    if (!output) return;
    const quota = frame.quota;
    const key = !source.recordFailures && quota?.observedAt
      ? JSON.stringify([frame.accountScope, frame.accountComparable, quota.source, quota.observedAt]) : null;
    if (key && key === lastObservation) return;
    await appendFile(output, JSON.stringify(frame) + '\n', { mode: 0o600 });
    lastObservation = key;
  }

  function render(frame) {
    if (!stream) console.log(JSON.stringify(frame, null, watch || options.json ? undefined : 2));
  }

  async function fullCycle() {
    let frame;
    function begin(reading, points, identity = reading.accountScope) {
      if (identity !== account) {
        account = identity;
        live.length = 0;
        lastSnapshot = null;
      }
      // A valid quota reading is useful even if local chat analysis fails.
      live.push(...points);
      if (live.length > MAX_LIVE_POINTS) live.splice(0, live.length - MAX_LIVE_POINTS);
      stream?.begin(reading);
      frame = reading;
    }
    try {
      await pricingSync.maybeRefresh();
      const sample = await source.collect({ begin, readHistory });
      const { history, selection: requested } = sample;
      // Share prices for this account and revision only. The UI may keep the snapshot
      // for a session change, so the price cache must never be part of the snapshot.
      const pricedCache = new WeakMap();
      const snapshot = prepare(history, pricedCache);
      lastSnapshot = snapshot;
      const { quotaPoints, until, since, prepared } = snapshot;
      const index = details ? chatIndex(snapshot, requested, Boolean(stream), pricedCache) : undefined;
      const evidence = {
        historyCoverage: history.coverage,
        tokenRecords: requestSummary(history, since, until, provider, pricedCache),
        reconciliation: [], intervalStartedAt: null, changes: [],
        ...sample.evidence,
      };
      const reading = { ...frame, ...evidence };
      if (!source.recordFailures && frame.type === 'sample') await record(reading);
      if (index) stream?.publishChats(index, { history, prepared, provider });
      const analytics = analyticsSummary(history, until, provider, quotaPoints, quotaOptions, prepared, {
        desktopLean: Boolean(stream), accountUsage: sample.accountUsage, pricedCache,
      });
      stream?.report('analytics', { analytics, ...evidence });
      if (source.recordFailures) await record(reading);
      render({ ...reading, ...(index ? { interactionDetails: index } : {}), analytics });
    } catch (error) {
      lastSnapshot = null;
      if (!watch && !stream) throw error;
      const failure = source.failureFrame?.(error) ?? quotaReadingFrame(provider, null, account);
      if (stream && frame) stream.report('analysis-error', { reason: 'analysis-unavailable' });
      else if (stream) stream.begin(failure);
      else render(failure);
      if (source.recordFailures) await record(failure);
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
