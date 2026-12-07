// Passive local usage + official `agy /usage` live quota collector for Google Antigravity.
// Mirrors the codex-poc.mjs JSONL streaming protocol so the desktop app can
// monitor both providers with the same UI and attribution semantics.

import { randomBytes } from 'node:crypto';
import { appendFile, mkdir, readFile } from 'node:fs/promises';
import { isAbsolute, join, resolve } from 'node:path';
import { parseArgs } from 'node:util';
import { findAgyExecutable, readAgyModels, readAgyUsage } from './providers/antigravity/cli.mjs';
import { recentAntigravityHistory } from './providers/antigravity/db.mjs';
import { resolveAntigravityHome } from './shared/config.mjs';
import {
  buildCachedSessionDetails,
  createMonitorLifecycle,
  createPricingSyncController,
  defaultDataFolder,
  numberInRange,
  prepareMonitorReports,
} from './shared/collector-runtime.mjs';
import { analyticsSummary, requestSummary } from './analytics/report.mjs';
import {
  antigravityQuotaPoints,
  monthlyRecordingPath,
  quotaReadingFrame,
  readAntigravityRecordings,
  recordingScope,
} from './shared/quota-recordings.mjs';
import { MonitorStream } from './shared/monitor-stream.mjs';

const HELP = `node poc/antigravity-poc.mjs
node poc/antigravity-poc.mjs --watch --interval 30 [--samples 10]
Opciones adicionales: --hours 24, --home RUTA_ABSOLUTA, --agy RUTA_ABSOLUTA, --help`;

const AG_BUCKETS = [
  { pool: 'gemini', minutes: 300 },
  { pool: 'gemini', minutes: 10080 },
  { pool: 'claude_gpt', minutes: 300 },
  { pool: 'claude_gpt', minutes: 10080 },
];

async function readAntigravityProfileScope(agHome, dataFolder) {
  let profileId = null;
  try {
    const raw = (await readFile(join(agHome, 'installation_id'), 'utf8')).trim();
    if (raw) profileId = `antigravity-installation:${raw}`;
  } catch { /* Fallback to resolved profile folder */ }
  if (!profileId) profileId = `antigravity-home:${resolve(agHome).toLowerCase()}`;
  return recordingScope(dataFolder, profileId);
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

  const agHome = resolveAntigravityHome(values.home);
  const dataFolder = defaultDataFolder();
  const accountScope = await readAntigravityProfileScope(agHome, dataFolder);
  if (values['benchmark-models']) {
    console.log(JSON.stringify({ models: await readAgyModels(await findAgyExecutable(values.agy)) }));
    return;
  }
  async function readQuota() {
    try {
      const quota = await readAgyUsage(await findAgyExecutable(values.agy));
      return { quota, frame: quotaReadingFrame('antigravity', quota, accountScope) };
    } catch (error) {
      const frame = quotaReadingFrame('antigravity', null, accountScope);
      return { quota: null, frame: { ...frame, reason: error.reason ?? frame.reason } };
    }
  }
  if (values['quota-only']) {
    console.log(JSON.stringify((await readQuota()).frame));
    return;
  }

  const recordingsFolder = join(dataFolder, 'poc');
  const pricingSync = await createPricingSyncController(dataFolder);
  const salt = randomBytes(32);
  const stream = values['desktop-stream'] ? new MonitorStream() : null;

  const workspace = { selected: null, dbCache: new Map(), catalogCache: null };
  const recordedQuotaPoints = antigravityQuotaPoints(await readAntigravityRecordings(recordingsFolder, accountScope));
  const liveQuotaPoints = [];
  const quotaOptions = { buckets: AG_BUCKETS };
  let lastSnapshot = null;

  function currentSelection() {
    return values['session-view'] ? {
      requestedSession: workspace.selected ?? null,
      selectionId: workspace.selectionId,
    } : undefined;
  }

  async function readHistory() {
    const selection = currentSelection();
    const history = await recentAntigravityHistory(agHome, salt, Boolean(values.details && values['question-previews']), workspace);
    return { history, selection };
  }

  function prepareReport(history, selection) {
    const quotaPoints = liveQuotaPoints.length
      ? recordedQuotaPoints.concat(liveQuotaPoints)
      : recordedQuotaPoints;
    const report = prepareMonitorReports(history, {
      hours, provider: 'antigravity', quotaPoints, quotaOptions, selection,
      includeDetails: values.details, summariesOnly: Boolean(stream),
    });
    return { quotaPoints, ...report };
  }

  let watchOutput = null;
  if (values.watch) {
    await mkdir(recordingsFolder, { recursive: true, mode: 0o700 });
    watchOutput = monthlyRecordingPath(recordingsFolder, 'antigravity');
  }

  const { nextCycle, finishFullCycle, cleanup } = createMonitorLifecycle({
    watch: Boolean(values.watch),
    intervalMs: interval * 1000,
    stopOnStdinClose: Boolean(values['stop-on-stdin-close']),
    stream,
    onSession(session, selectionId) {
      workspace.selected = session;
      workspace.selectionId = selectionId;
      return true;
    },
  });

  try {
    for (let fullSamples = 0; fullSamples < (values.watch ? samples : 1);) {
      const cycle = await nextCycle();
      if (!cycle) break;
      if (cycle === 'session' && stream && values['session-view'] && values.details && lastSnapshot) {
        try {
          const cached = buildCachedSessionDetails(lastSnapshot, workspace.selected, currentSelection(), {
            quotaOptions, summariesOnly: true,
          });
          if (cached?.details) {
            stream.publishChats(cached.details, { history: cached.history, prepared: cached.prepared, provider: 'antigravity' });
            continue;
          }
          const { history, selection } = await readHistory();
          const { prepared, details } = prepareReport(history, selection);
          stream.publishChats(details, { history, prepared, provider: 'antigravity' });
          continue;
        } catch { /* Retry through the full collection path. */ }
      }
      let quotaPublished = false;
      try {
        pricingSync.maybeRefresh();

        // Read official `agy /usage` quota and local SQLite conversations in parallel
        const [agyResult, historyResult] = await Promise.allSettled([
          readQuota().then(result => {
            stream?.begin(result.frame);
            quotaPublished = Boolean(stream);
            return result;
          }),
          readHistory(),
        ]);
        if (agyResult.status === 'rejected') throw agyResult.reason;
        if (historyResult.status === 'rejected') throw historyResult.reason;
        const { history, selection } = historyResult.value;
        const { quota, frame: quotaFrame } = agyResult.value;
        if (quota) {
          const observedMs = Date.parse(quota.observedAt);
          if (Number.isFinite(observedMs)) {
            const added = antigravityQuotaPoints([{
              time: observedMs,
              quota,
              accountScope,
              recorded: Boolean(watchOutput),
            }]);
            if (added.length) {
              liveQuotaPoints.push(...added);
              if (liveQuotaPoints.length > 80_000) liveQuotaPoints.splice(0, liveQuotaPoints.length - 80_000);
            }
          }
        }
        const { quotaPoints, until, since, prepared, details } = prepareReport(history, selection);
        lastSnapshot = { history, prepared, quotaPoints, until, since };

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
        const analytics = analyticsSummary(history, until, 'antigravity', quotaPoints, quotaOptions, prepared, { desktopLean: Boolean(stream) });
        if (stream) stream.report('analytics', { analytics, ...evidence });
        else {
          const rendered = { ...quotaFrame, ...evidence, ...(details ? { interactionDetails: details } : {}), analytics };
          console.log(values.watch || values.json ? JSON.stringify(rendered) : JSON.stringify(rendered, null, 2));
        }
      } catch (error) {
        lastSnapshot = null;
        if (!values.watch && !stream) throw error;
        const failure = quotaReadingFrame('antigravity', null, accountScope);
        if (stream) {
          if (quotaPublished) stream.report('analysis-error', { reason: 'analysis-unavailable' });
          else stream.begin(failure);
        } else console.log(JSON.stringify(failure));
        console.error(error.message);
      } finally {
        fullSamples++;
        finishFullCycle();
      }
    }
  } finally {
    cleanup();
  }
}

main().catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});
