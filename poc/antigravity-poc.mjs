// Passive local usage + official `agy /usage` live quota collector for Google Antigravity.
// Mirrors the codex-poc.mjs JSONL streaming protocol so the desktop app can
// monitor both providers with the same UI and attribution semantics.

import { randomBytes, randomUUID } from 'node:crypto';
import { appendFile, mkdir } from 'node:fs/promises';
import { homedir } from 'node:os';
import { isAbsolute, join } from 'node:path';
import { createInterface } from 'node:readline';
import { parseArgs } from 'node:util';
import { findAgyExecutable, readAgyModels, readAgyUsage } from './antigravity-cli.mjs';
import { recentAntigravityHistory } from './antigravity-db.mjs';
import { applyExternalPricing } from './pricing.mjs';
import { readPricingCache, syncPricingCache } from './pricing-sync.mjs';
import { analyticsSummary, interactionSummary, prepareQuotaReport, requestSummary } from './report.mjs';
import { quotaReadingFrame, unverifiedQuotaPoints } from './quota-recordings.mjs';
import { MonitorCadence, MonitorStream } from './monitor-stream.mjs';

const HELP = `node poc/antigravity-poc.mjs
node poc/antigravity-poc.mjs --watch --interval 30 [--samples 10]
Opciones adicionales: --hours 24, --home RUTA_ABSOLUTA, --agy RUTA_ABSOLUTA, --help`;

const AG_BUCKETS = [
  { pool: 'gemini', minutes: 300 },
  { pool: 'gemini', minutes: 10080 },
  { pool: 'claude_gpt', minutes: 300 },
  { pool: 'claude_gpt', minutes: 10080 },
];

function numberInRange(value, name, min, max) {
  if (!/^\d+$/.test(value ?? '')) throw new Error(name + ' requiere un número entero.');
  const number = Number(value);
  if (number < min || number > max) throw new Error(name + ' admite de ' + min + ' a ' + max + '.');
  return number;
}

async function main() {
  const { values } = parseArgs({
    options: {
      help: { type: 'boolean' },
      watch: { type: 'boolean' },
      json: { type: 'boolean' },
      details: { type: 'boolean' },
      'question-previews': { type: 'boolean' },
      'session-view': { type: 'boolean' },
      'desktop-stream': { type: 'boolean' },
      'stop-on-stdin-close': { type: 'boolean' },
      interval: { type: 'string', default: '30' },
      samples: { type: 'string' },
      hours: { type: 'string', default: '24' },
      home: { type: 'string' },
      agy: { type: 'string' },
      'benchmark-models': { type: 'boolean' },
      'quota-only': { type: 'boolean' },
    },
  });

  if (values.help) {
    console.log(HELP);
    return;
  }

  const interval = numberInRange(values.interval, '--interval', 5, 3600);
  const samples = values.samples ? numberInRange(values.samples, '--samples', 1, 10000) : Infinity;
  const hours = numberInRange(values.hours, '--hours', 1, 168);
  if (values.home && !isAbsolute(values.home)) throw new Error('--home requiere una ruta absoluta.');
  if (values.agy && !isAbsolute(values.agy)) throw new Error('--agy requiere una ruta absoluta.');

  const agHome = values.home || process.env.ANTIGRAVITY_HOME || join(homedir(), '.gemini', 'antigravity');
  const agyExecutable = await findAgyExecutable(values.agy);
  if (values['benchmark-models']) {
    console.log(JSON.stringify({ models: await readAgyModels(agyExecutable) }));
    return;
  }
  if (values['quota-only']) {
    console.log(JSON.stringify(quotaReadingFrame('antigravity', await readAgyUsage(agyExecutable), null)));
    return;
  }
  const dataFolder = join(process.env.LOCALAPPDATA || join(homedir(), '.local', 'state'), 'AIUsageIntelligence');
  const recordingsFolder = join(dataFolder, 'poc');
  const pricingCachePath = join(dataFolder, 'pricing-cache.json');
  const cachedPricing = await readPricingCache(pricingCachePath);
  if (cachedPricing) applyExternalPricing(cachedPricing);
  void syncPricingCache(pricingCachePath).then(updated => { if (updated) applyExternalPricing(updated); });
  let nextPricingSyncAt = Date.now() + 24 * 60 * 60 * 1000;
  const salt = randomBytes(32);
  const stream = values['desktop-stream'] ? new MonitorStream() : null;

  const workspace = { selected: null, dbCache: new Map() };

  let watchOutput = null;
  if (values.watch) {
    await mkdir(recordingsFolder, { recursive: true, mode: 0o700 });
    watchOutput = join(recordingsFolder, 'antigravity-' + randomUUID() + '.jsonl');
  }

  const shutdown = new AbortController();
  const cadence = new MonitorCadence();
  const abort = () => {
    shutdown.abort();
    cadence.wake();
  };
  process.once('SIGINT', abort);
  process.once('SIGTERM', abort);

  const input = values['stop-on-stdin-close'] ? createInterface({ input: process.stdin }) : null;
  input?.on('line', line => {
    if (!values.watch) return;
    if (stream?.handle(line)) return;
    if (stream && (line === 'pause' || line === 'resume')) {
      cadence.pause(line === 'pause');
      return;
    }
    const selection = /^session ([a-f0-9]{16})(?: ([0-9]+))?$/.exec(line);
    const session = selection?.[1];
    if (session) {
      workspace.selected = session;
      workspace.selectionId = selection[2];
      cadence.refresh();
      return;
    }
    if (line === 'sample') {
      cadence.refresh();
    }
  });
  input?.once('close', abort);

  try {
    for (let index = 0; index < (values.watch ? samples : 1) && !shutdown.signal.aborted; index++) {
      if (!await cadence.next(index === 0 ? 0 : interval * 1000, shutdown.signal)) break;
      let quotaPublished = false;
      try {
        if (Date.now() >= nextPricingSyncAt) {
          nextPricingSyncAt = Date.now() + 24 * 60 * 60 * 1000;
          void syncPricingCache(pricingCachePath).then(updated => { if (updated) applyExternalPricing(updated); });
        }
        const requested = workspace.selected ?? null;
        const selectionId = workspace.selectionId;

        // Read official `agy /usage` quota and local SQLite conversations in parallel
        const [agyResult, historyResult] = await Promise.allSettled([
          readAgyUsage(agyExecutable).catch(() => null).then(result => {
            stream?.begin(quotaReadingFrame('antigravity', result, null));
            quotaPublished = Boolean(stream);
            return result;
          }),
          recentAntigravityHistory(
            agHome,
            salt,
            Boolean(values.details && values['question-previews']),
            workspace,
          ),
        ]);
        if (agyResult.status === 'rejected') throw agyResult.reason;
        if (historyResult.status === 'rejected') throw historyResult.reason;
        const history = historyResult.value;
        const quotaFrame = quotaReadingFrame('antigravity', agyResult.value, null);
        const until = Date.now();
        const since = until - hours * 3_600_000;
        // The usage command confirms the balance, but carries no account identity.
        const quotaPoints = unverifiedQuotaPoints(agyResult.value);
        const quotaOptions = { buckets: AG_BUCKETS };
        const prepared = prepareQuotaReport(history, until, 'antigravity', quotaPoints, quotaOptions);

        const details = values.details
          ? interactionSummary(history, since, until, quotaPoints, Boolean(values['session-view']),
              quotaOptions, prepared, { summariesOnly: Boolean(stream) })
          : undefined;
        if (details && values['session-view']) {
          details.requestedSession = requested;
          details.selectionId = selectionId;
        }

        const evidence = {
          historyCoverage: history.coverage,
          tokenRecords: requestSummary(history, since, until, 'antigravity'),
          reconciliation: [],
          intervalStartedAt: null,
          changes: [],
        };

        if (watchOutput && quotaFrame.type === 'sample') {
          await appendFile(watchOutput, JSON.stringify({ ...quotaFrame, ...evidence }) + '\n', { mode: 0o600 });
        }

        if (details) stream?.publishChats(details, { history, prepared, provider: 'antigravity' });
        const analytics = analyticsSummary(history, until, 'antigravity', quotaPoints, quotaOptions, prepared);
        if (stream) stream.report('analytics', { analytics, ...evidence });
        else {
          const rendered = { ...quotaFrame, ...evidence, ...(details ? { interactionDetails: details } : {}), analytics };
          console.log(values.watch || values.json ? JSON.stringify(rendered) : JSON.stringify(rendered, null, 2));
        }
      } catch (error) {
        if (!values.watch && !stream) throw error;
        const failure = quotaReadingFrame('antigravity', null, null);
        if (stream) {
          if (quotaPublished) stream.report('analysis-error', { reason: 'analysis-unavailable' });
          else stream.begin(failure);
        } else console.log(JSON.stringify(failure));
        console.error(error.message);
      }

    }
  } finally {
    process.removeListener('SIGINT', abort);
    process.removeListener('SIGTERM', abort);
    input?.removeListener('close', abort);
    input?.close();
  }
}

main().catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});
