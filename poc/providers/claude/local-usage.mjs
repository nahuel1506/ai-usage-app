import { lstat, readFile } from 'node:fs/promises';
import { homedir } from 'node:os';
import { dirname, isAbsolute, join, relative } from 'node:path';
import { QUOTA_HISTORY_MS } from '../../shared/quota-recordings.mjs';
import { isDefaultClaudeHome, parseClaudeRateLimits } from './cli.mjs';

// Desktop records utilization but not reset times. This is a freshness limit
// for a passive report, never the boundary of a billing window.
const DESKTOP_LIFETIME = 2 * 3600_000;
const HISTORY_FILE = 'plan-usage-history.json';

async function readLocalJson(path) {
  try {
    const info = await lstat(path);
    if (!info.isFile() || info.size > 8 * 1024 * 1024) return null;
    return JSON.parse((await readFile(path, 'utf8')).replace(/^\uFEFF/, ''));
  } catch (error) {
    return error.code === 'ENOENT' ? undefined : null;
  }
}

export async function automaticUsageEnabled(dataFolder) {
  return (await readLocalJson(join(dataFolder, 'settings.json')))?.ClaudeAutoUsage === true;
}

function desktopRoots() {
  const { APPDATA, LOCALAPPDATA } = process.env;
  const paths = [];
  if (LOCALAPPDATA && isAbsolute(LOCALAPPDATA)) {
    // The Store migration can leave the old LocalCache in place.
    paths.push(join(LOCALAPPDATA, 'Claude-Data', 'claude_pzs8sxrjxfjjc'),
      join(LOCALAPPDATA, 'Packages', 'Claude_pzs8sxrjxfjjc', 'LocalCache', 'Roaming', 'Claude'));
  }
  if (APPDATA && isAbsolute(APPDATA)) paths.push(join(APPDATA, 'Claude'));
  return paths;
}

function conflicts(expected, reported) {
  return expected && typeof reported === 'string' && reported.trim() && reported.trim().toLowerCase() !== expected;
}

function cacheReading(config, auth, now) {
  const cache = config?.cachedUsageUtilization;
  if (!Number.isFinite(cache?.fetchedAtMs) || cache.fetchedAtMs > now || now - cache.fetchedAtMs > QUOTA_HISTORY_MS) return null;
  const owner = config.oauthAccount;
  if (conflicts(auth.accountUuid, owner?.accountUuid) || conflicts(auth.email, owner?.emailAddress)
      || conflicts(auth.organizationId, owner?.organizationUuid))
    return { reason: 'claude-account-mismatch' };
  const quota = parseClaudeRateLimits(cache.utilization, auth.plan, cache.fetchedAtMs);
  if (!quota) return null;
  quota.source = 'claude-cache';
  return { quota };
}

function validPercent(value) {
  return Number.isFinite(value) && value >= 0 && value <= 100;
}

// Only consecutive observations of the same weekly counter provide a budget.
// Keep both sides of a reset. Never bridge it or cross an account switch.
function desktopIntervals(files, until, auth, after) {
  if (!auth.ok || !auth.organizationId || !(auth.accountUuid || auth.email) || until <= after) return [];
  // Store migrations may leave a disjoint or overlapping copy in another
  // directory. A pair must have been observed together in at least one file.
  const observations = new Map();
  for (const [index, file] of files.entries()) {
    if (!Array.isArray(file?.samples)) continue;
    for (const sample of file.samples) {
      const { t, org, u } = sample ?? {};
      if (!Number.isSafeInteger(t) || t <= after || t > until) continue;
      const matches = typeof org === 'string' && org.trim().toLowerCase() === auth.organizationId;
      const previous = observations.get(t);
      if (previous) {
        previous.matches &&= matches;
        if (previous.sd !== u?.sd) previous.sd = null;
        previous.sources |= 1 << index;
      } else observations.set(t, { t, matches, sd: u?.sd, sources: 1 << index });
    }
  }
  const rows = [...observations.values()].sort((a, b) => a.t - b.t);
  const intervals = [];
  for (let i = rows.length - 1; i > 0; i--) {
    const left = rows[i - 1], right = rows[i];
    if (!left.matches || !right.matches) break;
    if (!(left.sources & right.sources) || !validPercent(left.sd) || !validPercent(right.sd) || right.sd <= left.sd
        || right.t - left.t > 16 * 60_000) continue;
    intervals.push({ start: left.t, time: right.t, pp: right.sd - left.sd });
  }
  return intervals.reverse();
}

function desktopReading(files, auth, now, after) {
  let latest;
  let lastMismatch = -Infinity;
  for (const file of files) {
    if (!Array.isArray(file?.samples)) continue;
    for (const sample of file.samples) {
      const { t, u, org } = sample ?? {};
      if (!Number.isSafeInteger(t) || t <= 0 || t > now || (latest && t <= latest.t)) continue;
      const windows = [];
      for (const [key, minutes, slot] of [['fh', 300, 'primary'], ['sd', 10080, 'secondary']]) {
        const usedPercent = u?.[key];
        if (validPercent(usedPercent))
          windows.push({ pool: 'claude', slot, minutes, usedPercent });
      }
      if (!windows.length) continue;
      if (conflicts(auth.organizationId, org)) {
        lastMismatch = Math.max(lastMismatch, t);
        continue;
      }
      latest = { t, windows, org };
    }
  }
  if (lastMismatch > -Infinity && (!latest ||
      (latest.t + DESKTOP_LIFETIME <= now && lastMismatch + DESKTOP_LIFETIME > now)))
    return { reason: 'claude-account-mismatch' };
  if (!latest) {
    const present = files.filter(f => f !== undefined);
    if (!present.length) return null;
    const empty = present.every(f => Array.isArray(f?.samples) && f.samples.length === 0);
    return { reason: empty ? 'claude-desktop-waiting' : 'claude-desktop-unreadable' };
  }
  const intervals = desktopIntervals(files, latest.t, auth, Math.max(after, now - 30 * 86400_000));
  if (latest.t + DESKTOP_LIFETIME <= now)
    return { reason: 'claude-desktop-stale', lastReportAt: new Date(latest.t).toISOString(), intervals };
  const sameOrganization = Boolean(auth.ok && auth.organizationId && typeof latest.org === 'string'
    && latest.org.trim().toLowerCase() === auth.organizationId);
  return { intervals, sameOrganization, quota: {
    source: 'claude-desktop', observedAt: new Date(latest.t).toISOString(), readMs: 0,
    validUntil: new Date(latest.t + DESKTOP_LIFETIME).toISOString(),
    plan: auth.plan || 'Claude', windows: latest.windows,
  } };
}

export async function readClaudeLocalUsage(home, auth, after, executable) {
  const profile = process.env.USERPROFILE || homedir();
  const standard = isDefaultClaudeHome(home);
  // A custom CLAUDE_CONFIG_DIR can be a completely different login.
  const configs = [join(home, '.claude.json')];
  if (standard) configs.push(join(profile, '.claude.json'));
  // If Desktop itself holds the chats, accept only its own report. A custom
  // CLI profile must never inherit the usage from the default installation.
  const roots = desktopRoots().filter(root => standard || relative(home, root) === '');
  const desktopCli = executable && isAbsolute(executable) &&
    roots.some(root => relative(join(root, 'claude-code'), dirname(dirname(executable))) === '');
  const [settings, histories] = await Promise.all([
    Promise.all(configs.map(readLocalJson)),
    Promise.all(roots.map(root => readLocalJson(join(root, HISTORY_FILE)))),
  ]);
  const now = Date.now();
  const cache = settings.map(config => cacheReading(config, auth, now));
  const desktop = desktopReading(histories, auth, now, after);
  const sources = [...cache, desktop].filter(Boolean);
  return { readings: sources.map(s => s.quota).filter(Boolean), reason: sources.find(s => s.reason)?.reason, desktopCli,
    lastReportAt: desktop?.lastReportAt, sameOrganization: desktop?.sameOrganization === true,
    intervals: desktop?.intervals ?? [] };
}
