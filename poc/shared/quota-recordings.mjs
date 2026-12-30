import { createHmac, randomBytes } from 'node:crypto';
import { once } from 'node:events';
import { createReadStream } from 'node:fs';
import { appendFile, mkdir, open, readFile, readdir, stat } from 'node:fs/promises';
import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { setTimeout as wait } from 'node:timers/promises';
import { mapConcurrent } from './async.mjs';

const MAX_FILES = 256;
const OLD_FILE_TAIL_BYTES = 4 * 1024 * 1024;
// A week that intersects the 30-day report can start up to seven days earlier.
export const QUOTA_HISTORY_MS = 37 * 86_400_000;
export const MAX_CAPTURE_COUNT = QUOTA_HISTORY_MS / 30_000;
const BACKFILL_BYTES = 64 * 1024 * 1024;
const LEGACY_MAX_ANCHOR_AGE_MS = 300_000;
const MAIN_WINDOWS = [300, 10080];
const STAT_CONCURRENCY = 16;

// Newest files come first. Each desktop refresh reuses cached sessions and
// admits one more bounded batch. A single large file must still make progress.
export function recentFileCount(files, initial, cutoff, pendingBytes, allRecent = false) {
  let count = Math.min(files.length, initial);
  if (allRecent) {
    while (count < files.length && files[count].mtime >= cutoff) count++;
    return count;
  }
  if (!pendingBytes) return count;
  let bytes = 0, added = 0;
  while (count < files.length && files[count].mtime >= cutoff) {
    const size = pendingBytes(files[count]);
    if (size != null) {
      if (added && (bytes + size > BACKFILL_BYTES || added >= initial)) break;
      bytes += size;
      added++;
    }
    count++;
  }
  return count;
}

export function quotaReadingFrame(provider, sample, accountScope, attemptedAt = new Date().toISOString()) {
  if (!sample?.windows?.length)
    return { type: 'collection-error', provider, reason: 'quota-unavailable', attemptedAt,
      ...(accountScope ? { accountScope } : {}) };
  return { type: 'sample', provider, quota: sample, accountScope, accountComparable: Boolean(accountScope) };
}

async function localSecret(folder) {
  const path = join(folder, 'quota-scope.key');
  try { return await readFile(path); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }

  await mkdir(folder, { recursive: true, mode: 0o700 });
  try {
    const file = await open(path, 'wx', 0o600);
    const secret = randomBytes(32);
    try { await file.writeFile(secret); }
    finally { await file.close(); }
    return secret;
  } catch (error) {
    if (error.code !== 'EEXIST') throw error;
    for (let attempt = 0; attempt < 3; attempt++) {
      const secret = await readFile(path);
      if (secret.length === 32) return secret;
      await wait(20);
    }
    return null;
  }
}

export async function recordingScope(folder, accountId) {
  if (typeof accountId !== 'string' || !accountId) return null;
  try {
    const secret = await localSecret(folder);
    if (secret?.length !== 32) return null;
    return createHmac('sha256', secret).update(accountId).digest('hex');
  } catch {
    return null;
  }
}

function keepLatest(rows) {
  rows.sort((left, right) => left.time - right.time);
  if (rows.length > MAX_CAPTURE_COUNT) rows.splice(0, rows.length - MAX_CAPTURE_COUNT);
}

async function readJsonlFile({ path, size, mtimeMs }, rows, acceptRecord) {
  if (!size) return;
  // Stream recent months in full: the monitor can write several MiB per day.
  const start = mtimeMs >= Date.now() - QUOTA_HISTORY_MS ? 0 : Math.max(0, size - OLD_FILE_TAIL_BYTES);
  // The preceding byte tells us whether the tail starts at a complete line.
  const input = createReadStream(path, {
    start: Math.max(0, start - 1), end: size - 1, encoding: 'utf8', highWaterMark: 256 * 1024,
  });
  const reader = createInterface({ input, crlfDelay: Infinity });
  let skipPartial = start > 0;
  // Decode by chunk and handle lines synchronously. An async iterator over the
  // lines allocates one promise per capture even when the entire chunk is ready.
  reader.on('line', line => {
    if (skipPartial) {
      skipPartial = false;
      return;
    }
    try {
      const accepted = acceptRecord(JSON.parse(line));
      if (accepted) rows.push(accepted);
      if (rows.length >= 2 * MAX_CAPTURE_COUNT) keepLatest(rows);
    } catch { /* A recorder may still be writing the last line. */ }
  });
  try {
    await once(reader, 'close');
  } finally {
    reader.close();
    input.destroy();
  }
}

export function monthlyRecordingPath(folder, provider, now = new Date()) {
  const ym = `${now.getUTCFullYear()}-${String(now.getUTCMonth() + 1).padStart(2, '0')}`;
  return join(folder, `${provider}-${ym}.jsonl`);
}

// Desktop may be newer than a dated statusLine or CLI reading. Preserve the
// latter at its own timestamp, without borrowing Desktop's account evidence.
function secondaryReadings(frame, points) {
  if (frame.provider !== 'claude' || !frame.accountScope) return [];
  const groups = new Map();
  for (const point of points) {
    if (point.recorded !== false || point.scope !== 'same' || point.accountComparable === false
        || point.source === 'claude-desktop' || !Number.isFinite(point.time)) continue;
    const { source, plan, time, pool, slot, minutes, usedPercent, resetsAt } = point;
    const key = JSON.stringify([source, plan, time]);
    if (!groups.has(key)) groups.set(key, { source, plan, observedAt: new Date(time).toISOString(), windows: [] });
    groups.get(key).windows.push({ pool, slot, minutes, usedPercent, resetsAt });
  }
  return [...groups.values()].map(quota => quotaReadingFrame('claude', quota, frame.accountScope));
}

// If the process stopped halfway through the last JSON line, leave it intact
// and start a fresh line. Otherwise the next valid reading is lost as well.
async function lineSeparator(path) {
  let file;
  try {
    file = await open(path, 'r');
    const { size } = await file.stat();
    if (!size) return '';
    const tail = Buffer.alloc(1);
    await file.read(tail, 0, 1, size - 1);
    return tail[0] === 10 ? '' : '\n';
  } catch (error) {
    if (error.code !== 'ENOENT') throw error;
    return '';
  } finally {
    await file?.close();
  }
}

export function createQuotaRecorder(folder, provider, recordFailures) {
  let previous = new Set();
  return async (frame, points = []) => {
    const readings = secondaryReadings(frame, points);
    if (recordFailures || frame.type === 'sample') readings.push(frame);
    const seen = new Set();
    let lines = '';
    for (const reading of readings) {
      const { accountScope, accountComparable, quota } = reading;
      if (!recordFailures && quota?.observedAt) {
        const key = JSON.stringify([accountScope, accountComparable, quota.source, quota.observedAt, quota.windows]);
        if (seen.has(key)) continue;
        seen.add(key);
        if (previous.has(key)) continue;
      }
      lines += JSON.stringify(reading) + '\n';
    }
    if (!lines) return;
    const path = monthlyRecordingPath(folder, provider);
    const prefix = await lineSeparator(path);
    await appendFile(path, prefix + lines, { mode: 0o600, flush: true });
    previous = seen;
  };
}

async function readRecordings(folder, provider, acceptRecord) {
  const filePattern = new RegExp('^' + provider + '-[a-f0-9-]+\\.jsonl$', 'i');
  // Early recordings do not have a provider field. An explicit conflicting
  // provider, however, must never contribute to this account's observations.
  const accept = record => {
    if (!record || (record.provider !== undefined && record.provider !== provider)) return null;
    return acceptRecord(record);
  };
  let entries;
  try { entries = await readdir(folder, { withFileTypes: true }); }
  catch { return []; }
  const matched = entries.filter(entry => entry.isFile() && filePattern.test(entry.name));
  const statResults = await mapConcurrent(matched, STAT_CONCURRENCY, async entry => {
    const path = join(folder, entry.name);
    try {
      const info = await stat(path);
      return { path, mtimeMs: info.mtimeMs, size: info.size };
    } catch {
      /* The user may have removed a recording. */
      return null;
    }
  });
  const files = statResults.filter(Boolean).sort((left, right) => right.mtimeMs - left.mtimeMs);
  const rows = [];
  for (const file of files.slice(0, MAX_FILES)) {
    try { await readJsonlFile(file, rows, accept); }
    catch { /* The other recordings remain usable. */ }
  }
  keepLatest(rows);
  return rows;
}

export function readQuotaRecordings(folder, accountScope = null) {
  return readRecordings(folder, 'codex', record => {
    if (accountScope && record.accountScope !== undefined && record.accountScope !== accountScope) return null;
    const time = Date.parse(record.quota?.observedAt);
    if (record.type === 'sample' && record.quota?.source === 'codex-app-server' &&
        Array.isArray(record.quota.windows) && Number.isFinite(time)) {
      return {
        time, quota: record.quota, accountScope: record.accountScope,
        accountComparable: record.accountComparable,
        reconciliation: !accountScope || record.accountScope === undefined ? record.reconciliation : undefined,
      };
    }
    return null;
  });
}

function evidenceKey(pool, minutes, time, usedPercent) {
  return `${pool}\0${minutes}\0${time}\0${usedPercent}`;
}

function legacyAgrees(record, evidence) {
  if (record.accountComparable !== true || !Array.isArray(record.reconciliation)) return false;
  const presentWindows = MAIN_WINDOWS.filter(minutes =>
    record.quota.windows.some(row => row?.pool === 'codex' && row.minutes === minutes));
  if (presentWindows.length === 0) return false;
  return presentWindows.every(minutes => {
    const current = record.quota.windows.filter(row => row?.pool === 'codex' && row.minutes === minutes);
    const report = record.reconciliation.find(row => row?.pool === 'codex' && row.minutes === minutes)?.historical;
    const time = Date.parse(report?.observedAt);
    const reset = Date.parse(report?.resetsAt);
    if (!report || report.source !== 'codex-rollout' || current.length !== 1 ||
        !Number.isFinite(time) || !Number.isFinite(reset) ||
        time > record.time || record.time - time > LEGACY_MAX_ANCHOR_AGE_MS ||
        reset <= record.time || !(Math.abs(Date.parse(current[0].resetsAt) - reset) <= 2000))
      return false;

    const key = evidenceKey('codex', minutes, time, report.usedPercent);
    return evidence.get(key)?.some(providerReset => Math.abs(providerReset - reset) <= 2000) ?? false;
  });
}

export function recordedQuotaPoints(recordings, accountScope, history) {
  if (!accountScope || !recordings.length) return [];
  const evidence = new Map();
  if (recordings.some(record => record.accountScope === undefined)) {
    for (const sample of history.snapshots) {
      if (sample.scope !== 'same' || sample.pool !== 'codex' || !MAIN_WINDOWS.includes(sample.minutes)) continue;
      const key = evidenceKey(sample.pool, sample.minutes, sample.time, sample.usedPercent);
      let resets = evidence.get(key);
      if (!resets) {
        resets = [];
        evidence.set(key, resets);
      }
      resets.push(Date.parse(sample.resetsAt));
    }
  }
  const points = [];
  for (const record of recordings) {
    if (record.accountScope === undefined ? !legacyAgrees(record, evidence) : record.accountScope !== accountScope)
      continue;
    for (const row of record.quota.windows) {
      if (row?.pool !== 'codex' || !MAIN_WINDOWS.includes(row.minutes) ||
          !Number.isFinite(row.usedPercent) || row.usedPercent < 0 || !Number.isFinite(Date.parse(row.resetsAt))) continue;
      points.push({ ...row, plan: record.quota.plan, time: record.time, scope: 'same', source: 'app-server', recorded: true });
    }
  }
  return points;
}

// The monitor owns the live suffix. Keep only the projected points from disk
// and recheck unscoped legacy captures against each new set of session anchors.
export async function loadCodexRecordings(folder, accountScope) {
  if (!accountScope) return () => [];
  const rows = await readQuotaRecordings(folder, accountScope);
  const legacy = rows.filter(r => r.accountScope === undefined);
  const known = legacy.length ? rows.filter(r => r.accountScope === accountScope) : rows;
  const points = Object.freeze(recordedQuotaPoints(known, accountScope));
  for (const point of points) Object.freeze(point);
  if (!legacy.length) return () => points;
  return history => {
    const confirmed = recordedQuotaPoints(legacy, accountScope, history);
    return confirmed.length ? points.concat(confirmed).sort((a, b) => a.time - b.time) : points;
  };
}

function readProviderRecordings(folder, provider, accountScope = null) {
  return readRecordings(folder, provider, record => {
    const time = Date.parse(record.quota?.observedAt);
    const recordScope = typeof record.accountScope === 'string' && record.accountScope ? record.accountScope : null;
    if (record.type === 'sample' && Array.isArray(record.quota?.windows) && record.quota.windows.length &&
        Number.isFinite(time) && (!accountScope || recordScope === null || recordScope === accountScope)) {
      return { time, quota: record.quota, accountScope: recordScope, recorded: true,
        accountComparable: record.accountComparable };
    }
    return null;
  });
}

function providerQuotaPoints(records, { defaultPool, defaultSource, defaultPlan }) {
  if (!Array.isArray(records) || !records.length) return [];
  const out = [];
  for (const record of records) {
    const time = record.time ?? Date.parse(record.quota?.observedAt);
    if (!Number.isFinite(time)) continue;
    const source = record.quota?.source || defaultSource;
    const plan = record.quota?.plan || defaultPlan;
    const recorded = Boolean(record.recorded);
    for (const row of record.quota?.windows ?? []) {
      if (!row) continue;
      const resetMs = Date.parse(row.resetsAt);
      if (!MAIN_WINDOWS.includes(row.minutes) || !Number.isFinite(row.usedPercent) || row.usedPercent < 0 ||
          !Number.isFinite(resetMs) || resetMs <= 86_400_000) continue;
      out.push({
        ...row,
        pool: row.pool || defaultPool,
        plan,
        time,
        scope: 'same',
        source,
        recorded,
      });
    }
  }
  return out;
}

export function readAntigravityRecordings(folder, accountScope = null) {
  return readProviderRecordings(folder, 'antigravity', accountScope);
}

export function antigravityQuotaPoints(records) {
  return providerQuotaPoints(records, {
    defaultPool: 'gemini',
    defaultSource: 'agy-cli',
    defaultPlan: 'Antigravity',
  });
}

export function readClaudeRecordings(folder, accountScope = null) {
  return readProviderRecordings(folder, 'claude', accountScope);
}

// Owned by one account. The session reader replaces snapshots on every
// transcript change. Reusing the projection preserves the meter prefix.
export function createClaudeRecordingReader(records, lastOtherAccount) {
  const recorded = claudeQuotaPoints(records);
  let prior;
  return (snapshots, auth) => {
    if (!auth?.ok || !(auth.accountUuid || auth.email) || !snapshots.length) return recorded;
    if (prior?.snapshots === snapshots && prior.plan === auth.plan) return prior.points;
    const byReading = prior && prior.plan === auth.plan ? prior.byReading : new WeakMap();
    const points = recorded.slice();
    for (const sample of snapshots) {
      if (!(sample.time > lastOtherAccount)) continue;
      let point = byReading.get(sample);
      if (!point) {
        point = { ...sample, scope: 'same', plan: auth.plan || sample.plan };
        byReading.set(sample, point);
      }
      points.push(point);
    }
    prior = { snapshots, plan: auth.plan, points, byReading };
    return points;
  };
}

export function claudeQuotaPoints(records) {
  return providerQuotaPoints(records?.filter(r => r.accountComparable !== false), {
    defaultPool: 'claude',
    defaultSource: 'claude-statusline',
    defaultPlan: 'Claude',
  });
}
