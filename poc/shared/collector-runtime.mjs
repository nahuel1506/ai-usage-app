import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { loadAppConfig } from './config.mjs';
import { applyExternalPricing } from '../analytics/pricing.mjs';
import { readPricingCache, syncPricingCache } from '../analytics/pricing-sync.mjs';
import { MonitorCadence } from './monitor-stream.mjs';

const PRICING_REFRESH_MS = loadAppConfig().pricing.syncIntervalHours * 60 * 60 * 1000;
const SESSION_CMD_RE = /^session ([a-f0-9]{16})(?: ([0-9]+))?$/;

export async function createPricingSyncController(dataFolder, { localOnly = false } = {}) {
  const pricingCachePath = join(dataFolder, 'pricing-cache.json');
  const cachedPricing = await readPricingCache(pricingCachePath);
  if (cachedPricing) applyExternalPricing(cachedPricing);
  if (localOnly) return { maybeRefresh() {} };

  const triggerSync = () => {
    void syncPricingCache(pricingCachePath).then(updated => {
      if (updated) applyExternalPricing(updated);
    });
  };
  triggerSync();
  let nextSyncAt = Date.now() + PRICING_REFRESH_MS;
  let reloadRequested = false;
  return {
    requestReload() { reloadRequested = true; },
    async maybeRefresh() {
      // A manual update is shared by all agents. Reload at a cycle boundary,
      // never halfway through pricing a report or by waking a paused collector.
      if (reloadRequested) {
        reloadRequested = false;
        const latest = await readPricingCache(pricingCachePath);
        if (latest) {
          applyExternalPricing(latest);
          nextSyncAt = Date.now() + PRICING_REFRESH_MS;
        }
      }
      const now = Date.now();
      if (now >= nextSyncAt) {
        nextSyncAt = now + PRICING_REFRESH_MS;
        triggerSync();
      }
    },
  };
}

export function createMonitorLifecycle({
  watch, stopOnStdinClose, stream, pricingSync, onSession, onSample, intervalMs,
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
    if (line === 'reload-pricing') {
      pricingSync?.requestReload();
      return;
    }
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
