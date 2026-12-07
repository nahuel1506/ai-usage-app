// Shared CLI validation, pricing sync lifecycle, and watch/stdin runtime
// used by both Codex and Antigravity passive collectors.

import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { loadAppConfig, resolveDataFolder } from './config.mjs';
import { applyExternalPricing } from '../analytics/pricing.mjs';
import { readPricingCache, syncPricingCache } from '../analytics/pricing-sync.mjs';
import { MonitorCadence } from './monitor-stream.mjs';
import { interactionSummary, prepareQuotaReport } from '../analytics/report.mjs';

const PRICING_REFRESH_MS = loadAppConfig().pricing.syncIntervalHours * 60 * 60 * 1000;
const SESSION_CMD_RE = /^session ([a-f0-9]{16})(?: ([0-9]+))?$/;

export function numberInRange(value, name, min, max) {
  if (!/^\d+$/.test(value ?? '')) throw new Error(name + ' requiere un número entero.');
  const number = Number(value);
  if (number < min || number > max) throw new Error(name + ' admite de ' + min + ' a ' + max + '.');
  return number;
}

export function defaultDataFolder() {
  return resolveDataFolder();
}

export async function createPricingSyncController(dataFolder) {
  const pricingCachePath = join(dataFolder, 'pricing-cache.json');
  const cachedPricing = await readPricingCache(pricingCachePath);
  if (cachedPricing) applyExternalPricing(cachedPricing);

  const triggerSync = () => {
    void syncPricingCache(pricingCachePath).then(updated => {
      if (updated) applyExternalPricing(updated);
    });
  };
  triggerSync();
  let nextSyncAt = Date.now() + PRICING_REFRESH_MS;

  return {
    maybeRefresh() {
      const now = Date.now();
      if (now >= nextSyncAt) {
        nextSyncAt = now + PRICING_REFRESH_MS;
        triggerSync();
      }
    },
  };
}

export function createMonitorLifecycle({
  watch, stopOnStdinClose, stream, onSession, onSample, intervalMs,
  commands = stopOnStdinClose ? process.stdin : null,
}) {
  const shutdown = new AbortController();
  const cadence = new MonitorCadence();
  let nextFullAt = 0;
  let sessionRequested = false;
  let forceFull = false;
  const abort = () => {
    shutdown.abort();
    cadence.wake();
  };
  process.once('SIGINT', abort);
  process.once('SIGTERM', abort);

  const input = commands ? createInterface({ input: commands }) : null;
  input?.on('line', line => {
    if (!watch) return;
    if (stream?.handle(line)) return;
    if (stream && (line === 'pause' || line === 'resume')) {
      if (line === 'resume') forceFull = true;
      cadence.pause(line === 'pause');
      return;
    }
    const selection = SESSION_CMD_RE.exec(line);
    if (selection) {
      if (onSession?.(selection[1], selection[2]) !== false) {
        sessionRequested = true;
        cadence.refresh();
      }
      return;
    }
    if (line === 'sample') {
      forceFull = true;
      onSample?.();
      cadence.refresh();
    }
  });
  input?.once('close', abort);

  return {
    async nextCycle() {
      if (!await cadence.next(Math.max(0, nextFullAt - performance.now()), shutdown.signal)) return null;
      const sessionOnly = stream && sessionRequested && !forceFull && performance.now() < nextFullAt;
      sessionRequested = false;
      forceFull = false;
      return sessionOnly ? 'session' : 'full';
    },
    finishFullCycle() {
      nextFullAt = performance.now() + intervalMs;
    },
    cleanup() {
      process.removeListener('SIGINT', abort);
      process.removeListener('SIGTERM', abort);
      input?.removeListener('close', abort);
      input?.close();
    },
  };
}

export function prepareMonitorReports(history, { hours, provider, quotaPoints, quotaOptions, selection, includeDetails, summariesOnly }) {
  const until = Date.now();
  const since = until - hours * 3_600_000;
  const prepared = prepareQuotaReport(history, until, provider, quotaPoints, quotaOptions);
  const details = includeDetails
    ? interactionSummary(history, since, until, quotaPoints, Boolean(selection), quotaOptions, prepared, { summariesOnly })
    : undefined;
  if (details && selection) Object.assign(details, selection);
  return { until, since, prepared, details };
}

export function buildCachedSessionDetails(snapshot, requestedSession, selection, { quotaOptions, summariesOnly }) {
  if (!snapshot?.history || !snapshot.prepared || !requestedSession) return null;
  const entry = snapshot.history.sessionCatalog?.find(s => s.reference === requestedSession);
  if (!entry || entry.partial) return null;
  const selectedHistory = { ...snapshot.history, selectedSession: requestedSession };
  const details = interactionSummary(
    selectedHistory,
    snapshot.since,
    snapshot.until,
    snapshot.quotaPoints,
    true,
    quotaOptions,
    snapshot.prepared,
    { summariesOnly },
  );
  if (details && selection) Object.assign(details, selection);
  return { history: selectedHistory, prepared: snapshot.prepared, details };
}
