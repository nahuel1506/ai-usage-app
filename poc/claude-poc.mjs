// Passive local usage + official Claude Code auth & statusLine quota collector.
// Mirrors codex-poc.mjs and antigravity-poc.mjs NDJSON streaming protocol so the
// desktop app monitors Codex, Antigravity, and Claude Code with identical UX.

import { randomBytes } from 'node:crypto';
import { appendFile, mkdir } from 'node:fs/promises';
import { isAbsolute, join, resolve } from 'node:path';
import { parseArgs } from 'node:util';
import {
  findClaudeExecutable,
  readClaudeAuthStatus,
  readClaudeModels,
  readClaudeStatusLineQuota,
} from './providers/claude/cli.mjs';
import { recentClaudeHistory } from './providers/claude/sessions.mjs';
import { resolveClaudeHome } from './shared/config.mjs';
import {
  createMonitorLifecycle,
  createPricingSyncController,
  defaultDataFolder,
  numberInRange,
  prepareMonitorReports,
} from './shared/collector-runtime.mjs';
import { analyticsSummary, requestSummary } from './analytics/report.mjs';
import {
  claudeQuotaPoints,
  monthlyRecordingPath,
  quotaReadingFrame,
  readClaudeRecordings,
  recordingScope,
} from './shared/quota-recordings.mjs';
import { MonitorStream } from './shared/monitor-stream.mjs';

const HELP = `node poc/claude-poc.mjs
node poc/claude-poc.mjs --watch --interval 30 [--samples 10]
Opciones adicionales: --hours 24, --home RUTA_ABSOLUTA, --claude RUTA_ABSOLUTA, --help`;

const CLAUDE_BUCKETS = [
  { pool: 'claude', minutes: 300 },
  { pool: 'claude', minutes: 10080 },
];

function latestTranscriptQuota(history, fallbackPlan) {
  if (!history?.snapshots?.length) return null;
  const now = Date.now();
  const byMinutes = new Map();
  for (const snap of history.snapshots) {
    if (!Number.isFinite(snap.usedPercent) || !snap.minutes) continue;
    if (snap.resetsAt && Date.parse(snap.resetsAt) < now - 60_000) continue;
    const prev = byMinutes.get(snap.minutes);
    if (!prev || snap.time > prev.time) byMinutes.set(snap.minutes, snap);
  }
  const windows = [...byMinutes.values()].map(s => ({
    pool: 'claude',
    slot: s.minutes === 10080 ? 'secondary' : 'primary',
    minutes: s.minutes,
    usedPercent: s.usedPercent,
    resetsAt: s.resetsAt ?? null,
  }));
  if (!windows.length) return null;
  const newestTime = Math.max(...[...byMinutes.values()].map(s => s.time));
  return {
    source: 'claude-jsonl',
    observedAt: new Date(newestTime).toISOString(),
    readMs: 0,
    plan: fallbackPlan || 'Claude',
    windows,
  };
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
      claude: { type: 'string' },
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
  if (values.claude && !isAbsolute(values.claude)) throw new Error('--claude requiere una ruta absoluta.');

  const dataFolder = defaultDataFolder();
  const executable = await findClaudeExecutable(values.claude);

  if (values['benchmark-models']) {
    console.log(JSON.stringify({ models: readClaudeModels() }));
    return;
  }

  let claudeHome = resolveClaudeHome(values.home);
  let cachedAuth = null;
  let lastAuthCheckMs = 0;

  async function resolveAuthAndScope() {
    if (!cachedAuth || Date.now() - lastAuthCheckMs > 60_000) {
      cachedAuth = await readClaudeAuthStatus(executable);
      lastAuthCheckMs = Date.now();
      if (!values.home && cachedAuth.configDirectory) {
        claudeHome = cachedAuth.configDirectory;
      }
    }
    const rawIdentity = cachedAuth.accountId || `claude-home:${resolve(claudeHome).toLowerCase()}`;
    const accountScope = await recordingScope(dataFolder, rawIdentity);
    return { auth: cachedAuth, accountScope };
  }

  async function readQuota(history = null, preloaded = null) {
    const { auth, accountScope } = preloaded?.authInfo ?? await resolveAuthAndScope();
    const plan = auth.plan || 'Claude';
    const statusLineQuota = preloaded !== null
      ? preloaded.statusLineQuota
      : await readClaudeStatusLineQuota(dataFolder, plan);
    const quota = statusLineQuota ?? latestTranscriptQuota(history, plan);
    if (quota) {
      return { quota, auth, accountScope, frame: quotaReadingFrame('claude', quota, accountScope) };
    }
    const reason = !auth.ok && auth.reason
      ? auth.reason
      : 'claude-statusline-required';
    const frame = { ...quotaReadingFrame('claude', null, accountScope), reason, plan };
    return { quota: null, auth, accountScope, frame };
  }

  if (values['quota-only']) {
    const { frame } = await readQuota(null);
    console.log(JSON.stringify(frame));
    return;
  }

  const recordingsFolder = join(dataFolder, 'poc');
  const pricingSync = await createPricingSyncController(dataFolder);
  const salt = randomBytes(32);
  const stream = values['desktop-stream'] ? new MonitorStream() : null;
  const workspace = { selected: null, fileCache: new Map() };

  const { accountScope: initialScope } = await resolveAuthAndScope();
  const recordedHistory = await readClaudeRecordings(recordingsFolder, initialScope);
  const liveRecords = [];
  const quotaOptions = { provider: 'claude', buckets: CLAUDE_BUCKETS };
  let hasFullReport = false;

  async function readHistory() {
    const selection = values['session-view'] ? {
      requestedSession: workspace.selected ?? null,
      selectionId: workspace.selectionId,
    } : undefined;
    const history = await recentClaudeHistory(
      claudeHome,
      salt,
      Boolean(values.details && values['question-previews']),
      workspace,
    );
    return { history, selection };
  }

  function prepareReport(history, selection) {
    const quotaPoints = claudeQuotaPoints([...recordedHistory, ...liveRecords]);
    const report = prepareMonitorReports(history, {
      hours,
      provider: 'claude',
      quotaPoints,
      quotaOptions,
      selection,
      includeDetails: values.details,
      summariesOnly: Boolean(stream),
    });
    return { quotaPoints, ...report };
  }

  let watchOutput = null;
  if (values.watch) {
    await mkdir(recordingsFolder, { recursive: true, mode: 0o700 });
    watchOutput = monthlyRecordingPath(recordingsFolder, 'claude');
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
      if (cycle === 'session' && stream && values['session-view'] && values.details && hasFullReport) {
        try {
          const { history, selection } = await readHistory();
          const { prepared, details } = prepareReport(history, selection);
          stream.publishChats(details, { history, prepared, provider: 'claude' });
          continue;
        } catch { /* Retry through full collection path */ }
      }

      let quotaPublished = false;
      try {
        pricingSync.maybeRefresh();
        const [historyResult, authInfo] = await Promise.all([
          readHistory(),
          resolveAuthAndScope(),
        ]);
        const { history, selection } = historyResult;
        const statusLineQuota = await readClaudeStatusLineQuota(dataFolder, authInfo.auth.plan || 'Claude');
        const { quota, accountScope, frame: quotaFrame } = await readQuota(history, { authInfo, statusLineQuota });
        stream?.begin(quotaFrame);
        quotaPublished = Boolean(stream);

        if (quota) {
          const observedMs = Date.parse(quota.observedAt);
          if (Number.isFinite(observedMs)) {
            liveRecords.push({
              time: observedMs,
              quota,
              accountScope,
              recorded: Boolean(watchOutput),
            });
            if (liveRecords.length > 20_000) liveRecords.shift();
          }
        }

        const { quotaPoints, until, since, prepared, details } = prepareReport(history, selection);
        const evidence = {
          historyCoverage: history.coverage,
          tokenRecords: requestSummary(history, since, until, 'claude'),
          reconciliation: [],
          intervalStartedAt: null,
          changes: [],
        };

        if (watchOutput && quotaFrame.type === 'sample') {
          await appendFile(watchOutput, JSON.stringify({ ...quotaFrame, ...evidence }) + '\n', { mode: 0o600 });
        }

        if (details) stream?.publishChats(details, { history, prepared, provider: 'claude' });
        const analytics = analyticsSummary(history, until, 'claude', quotaPoints, quotaOptions, prepared, { desktopLean: Boolean(stream) });
        if (stream) stream.report('analytics', { analytics, ...evidence });
        else {
          const rendered = { ...quotaFrame, ...evidence, ...(details ? { interactionDetails: details } : {}), analytics };
          console.log(values.watch || values.json ? JSON.stringify(rendered) : JSON.stringify(rendered, null, 2));
        }
        hasFullReport = true;
      } catch (error) {
        hasFullReport = false;
        if (!values.watch && !stream) throw error;
        const failure = quotaReadingFrame('claude', null, initialScope);
        if (stream) {
          if (quotaPublished) stream.report('analysis-error', { reason: 'analysis-unavailable' });
          else stream.begin(failure);
        } else {
          console.log(JSON.stringify(failure));
        }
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
