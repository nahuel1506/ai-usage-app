// Use the official CLI for authentication. QuotaLab never reads .credentials.json or OAuth tokens.

import { execFile } from 'node:child_process';
import { access, open, readdir, readFile, stat } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join, relative } from 'node:path';
import { promisify } from 'node:util';
import { mapConcurrent } from '../../shared/async.mjs';
import { expandEnvPath, loadAppConfig } from '../../shared/config.mjs';

const execFileAsync = promisify(execFile);

export const STATUSLINE_QUOTA_FILENAME = 'claude-statusline-quota.json';

export async function findClaudeExecutable(explicitPath) {
  const toolCfg = loadAppConfig().tools;
  const envVarName = toolCfg.claudeEnvVar || 'QUOTALAB_CLAUDE_BIN';
  const configured = (toolCfg.claudeCandidates ?? []).map(expandEnvPath).filter(Boolean);
  const candidates = [
    explicitPath,
    process.env[envVarName],
    process.env.AIUSAGE_CLAUDE_BIN,
    process.env.CLAUDE_BIN,
    ...configured,
  ].filter(Boolean);

  for (const candidate of candidates) {
    try {
      await access(candidate);
      return candidate;
    } catch { /* try next */ }
  }
  return toolCfg.claudeFallback || (process.platform === 'win32' ? 'claude.exe' : 'claude');
}

function quoteCmdToken(token) {
  return `"${String(token).replace(/"/g, '""')}"`;
}

export function invokeClaude(executable, args, timeoutMs, envOverrides = null, cwd) {
  const env = { ...process.env, NO_COLOR: '1', ...(envOverrides || {}) };
  const isBatch = process.platform === 'win32' && /\.(?:cmd|bat)$/i.test(executable);
  const options = { timeout: timeoutMs, windowsHide: true, maxBuffer: 1024 * 1024, env, cwd };
  if (isBatch) {
    const cmdLine = `"${[executable, ...args].map(quoteCmdToken).join(' ')}"`;
    executable = process.env.ComSpec || 'cmd.exe';
    args = ['/d', '/s', '/c', cmdLine];
    options.windowsVerbatimArguments = true;
  }
  const result = execFileAsync(executable, args, options);
  result.child.stdin?.end();
  return result;
}

function stripAnsi(text) {
  return String(text || '').replace(/\x1b\[[0-9;?]*[ -/]*[@-~]/g, '');
}

function extractLastJsonObject(text) {
  const cleaned = stripAnsi(text).trim();
  if (!cleaned) return null;
  try {
    const direct = JSON.parse(cleaned);
    if (direct && typeof direct === 'object' && !Array.isArray(direct)) return direct;
  } catch { /* fall through to balanced scan */ }

  for (let end = cleaned.lastIndexOf('}'); end >= 0; end = cleaned.lastIndexOf('}', end - 1)) {
    let depth = 0;
    let inString = false;
    let escaped = false;
    for (let i = 0; i <= end; i++) {
      const ch = cleaned[i];
      if (inString) {
        if (escaped) escaped = false;
        else if (ch === '\\') escaped = true;
        else if (ch === '"') inString = false;
        continue;
      }
      if (ch === '"') inString = true;
      else if (ch === '{') depth++;
      else if (ch === '}') depth--;
    }
    if (depth !== 0) continue;

    // Walk forward to collect candidate start braces that close at `end`.
    const starts = [];
    inString = false;
    escaped = false;
    for (let i = 0; i <= end; i++) {
      const ch = cleaned[i];
      if (inString) {
        if (escaped) escaped = false;
        else if (ch === '\\') escaped = true;
        else if (ch === '"') inString = false;
        continue;
      }
      if (ch === '"') inString = true;
      else if (ch === '{') starts.push(i);
      else if (ch === '}') {
        const start = starts.pop();
        if (i === end && start !== undefined) {
          try {
            const candidate = JSON.parse(cleaned.slice(start, end + 1));
            if (candidate && typeof candidate === 'object' && !Array.isArray(candidate)) return candidate;
          } catch { /* keep scanning */ }
        }
      }
    }
  }
  return null;
}

function parseClaudeAuthText(text) {
  const cleaned = stripAnsi(text).trim();
  if (!cleaned || /\bUsage:\s*claude\b/i.test(cleaned)) return null;
  const loggedInMatch = cleaned.match(/^\s*(?:logged\s*in|authenticated)\s*:\s*(true|false|yes|no)\b/im);
  const authMethodMatch = cleaned.match(/^\s*auth\s*method\s*:\s*([^\r\n]+)/im);
  const planMatch = cleaned.match(/^\s*(?:subscription(?:\s*type)?|plan|billing(?:\s*type)?)\s*:\s*([^\r\n]+)/im);
  const configDirMatch = cleaned.match(/^\s*config\s*dir(?:ectory)?\s*:\s*([^\r\n]+)/im);
  const emailMatch = cleaned.match(/^\s*(?:email|account(?:\s*id)?)\s*:\s*([^\r\n]+)/im);

  const authMethod = authMethodMatch ? authMethodMatch[1].trim() : null;
  const hasActiveMethod = Boolean(authMethod && authMethod.toLowerCase() !== 'none');

  let loggedIn = null;
  if (loggedInMatch) {
    loggedIn = /^(?:true|yes)$/i.test(loggedInMatch[1]);
  } else if (hasActiveMethod) {
    loggedIn = true;
  } else if (/\b(?:not logged in|not authenticated|logged out)\b/i.test(cleaned)) {
    loggedIn = false;
  }

  if (loggedIn === null) return null;
  const rawPlan = planMatch ? planMatch[1].trim() : authMethod;
  const accountHint = emailMatch ? emailMatch[1].trim() : null;
  return {
    loggedIn,
    plan: normalizeClaudePlan(rawPlan),
    authMethod,
    configDirectory: configDirMatch ? configDirMatch[1].trim() : null,
    ...claudeIdentity({ email: accountHint }),
  };
}

function normalizeClaudePlan(raw) {
  if (!raw || typeof raw !== 'string') return 'Claude';
  const norm = raw.trim().toLowerCase().replace(/[\s_-]+/g, '');
  if (norm.includes('max20')) return 'max20x';
  if (norm.includes('max5')) return 'max5x';
  if (norm.includes('max')) return 'max';
  if (norm.includes('pro')) return 'pro';
  if (norm.includes('team')) return 'team';
  if (norm.includes('enterprise')) return 'enterprise';
  if (norm.includes('api')) return 'api';
  if (norm.includes('free')) return 'free';
  return raw.trim();
}

function claudeIdentity(auth) {
  const id = raw => typeof raw === 'string' ? raw.trim().toLowerCase() : '';
  const accountUuid = id(auth.accountId ?? auth.account_id ?? auth.userId ?? auth.user_id);
  const organizationId = id(auth.orgId ?? auth.org_id ?? auth.organizationId ?? auth.organization_id);
  const email = id(auth.email);
  const principal = accountUuid || email;
  const scope = principal && organizationId ? `${principal}:org:${organizationId}` : principal || organizationId;
  return { accountId: scope ? `claude:${scope}` : null, accountUuid, organizationId, email };
}

export function parseClaudeAuthStatus(stdout) {
  if (typeof stdout !== 'string' || !stdout.trim()) return null;
  const parsed = extractLastJsonObject(stdout);
  if (!parsed) return parseClaudeAuthText(stdout);

  const authMethod = typeof (parsed.authMethod ?? parsed.auth_method) === 'string'
    ? (parsed.authMethod ?? parsed.auth_method).trim()
    : null;
  const explicitLoggedOut = parsed.loggedIn === false || parsed.logged_in === false || parsed.authenticated === false;
  const loggedIn = parsed.loggedIn === true
    || parsed.logged_in === true
    || parsed.authenticated === true
    || parsed.status === 'logged_in'
    || (!explicitLoggedOut && Boolean(authMethod && authMethod.toLowerCase() !== 'none'));
  const rawPlan = parsed.subscriptionType ?? parsed.subscription_type ?? parsed.billingType ?? parsed.billing_type ?? parsed.plan ?? authMethod ?? null;
  const configDirectory = typeof (parsed.configDirectory ?? parsed.config_directory) === 'string'
    ? (parsed.configDirectory ?? parsed.config_directory).trim()
    : null;
  return {
    loggedIn,
    plan: normalizeClaudePlan(rawPlan),
    authMethod,
    configDirectory,
    ...claudeIdentity(parsed),
  };
}

function isUnsupportedAuthCommand(detail) {
  return /\b(?:unknown|unrecognized|invalid)\s+(?:command|subcommand|option)\b|\btoo many arguments\b|\bUsage:\s*claude\b/i.test(detail);
}

function isExplicitSignInRequired(detail) {
  if (isUnsupportedAuthCommand(detail)) return false;
  return /\b(?:not logged in|not authenticated|logged out|login required|please run \/login|run [`'"]?claude auth login[`'"]?|please sign in)\b/i.test(detail);
}

async function probeClaudeAuthOnce(executable, args, timeoutMs, envOverrides = null) {
  try {
    const { stdout, stderr } = await invokeClaude(executable, args, timeoutMs, envOverrides);
    const parsed = parseClaudeAuthStatus(stdout) ?? parseClaudeAuthStatus(stderr);
    if (parsed) {
      return {
        ok: parsed.loggedIn,
        reason: parsed.loggedIn ? null : 'claude-sign-in-required',
        ...parsed,
      };
    }
    return { ok: true, reason: null, loggedIn: true, plan: 'Claude', authMethod: null, configDirectory: null, accountId: null, unparsed: true };
  } catch (error) {
    if (error.code === 'ENOENT') return { ok: false, reason: 'claude-missing', loggedIn: false, plan: 'Claude', accountId: null };
    if (error.killed) return { ok: false, reason: 'claude-timeout', loggedIn: false, plan: 'Claude', accountId: null };
    const parsed = parseClaudeAuthStatus(error.stdout ?? '') ?? parseClaudeAuthStatus(error.stderr ?? '');
    if (parsed) {
      return {
        ok: parsed.loggedIn,
        reason: parsed.loggedIn ? null : 'claude-sign-in-required',
        ...parsed,
      };
    }
    const detail = stripAnsi(`${error.stderr ?? ''}\n${error.stdout ?? ''}`);
    if (isUnsupportedAuthCommand(detail)) {
      return { ok: false, reason: 'claude-auth-unsupported', loggedIn: false, plan: 'Claude', accountId: null };
    }
    if (isExplicitSignInRequired(detail)) {
      return { ok: false, reason: 'claude-sign-in-required', loggedIn: false, plan: 'Claude', accountId: null };
    }
    return { ok: false, reason: 'claude-unavailable', loggedIn: false, plan: 'Claude', accountId: null };
  }
}

export function isDefaultClaudeHome(home) {
  return relative(join(process.env.USERPROFILE || homedir(), '.claude'), home) === '';
}

export async function readClaudeAuthStatus(executable, timeoutMs = loadAppConfig().tools.claudeTimeoutMs || 15000, options = {}) {
  const claudeHome = typeof options?.claudeHome === 'string' && options.claudeHome.trim() ? options.claudeHome.trim() : null;
  // The desktop monitor supplies --home even for ~/.claude. Setting the
  // override unnecessarily can move the CLI's lookup of ~/.claude.json.
  const override = options?.explicitHome && claudeHome && (process.env.CLAUDE_CONFIG_DIR || !isDefaultClaudeHome(claudeHome));
  const baseEnv = override ? { CLAUDE_CONFIG_DIR: claudeHome } : null;

  let result = await probeClaudeAuthOnce(executable, ['auth', 'status'], timeoutMs, baseEnv);
  if (result.reason === 'claude-missing' || result.reason === 'claude-timeout') return result;

  // If `claude auth status` returned non-JSON or unavailable, try explicit `--json` flag once.
  if (result.unparsed || result.reason === 'claude-unavailable') {
    const jsonAttempt = await probeClaudeAuthOnce(executable, ['auth', 'status', '--json'], timeoutMs, baseEnv);
    if (jsonAttempt.ok || (jsonAttempt.reason && jsonAttempt.reason !== 'claude-unavailable' && jsonAttempt.reason !== 'claude-auth-unsupported')) {
      result = jsonAttempt;
    }
  }

  // If CLI reported logged-out using a different config directory than the discovered Claude home, retry against `claudeHome`.
  if (!result.ok && result.reason === 'claude-sign-in-required' && !baseEnv && claudeHome) {
    const reportedDir = result.configDirectory?.replace(/[\\/]+$/, '').toLowerCase() ?? '';
    const candidateDir = claudeHome.replace(/[\\/]+$/, '').toLowerCase();
    if (candidateDir && candidateDir !== reportedDir) {
      try {
        await access(claudeHome);
        const homeAttempt = await probeClaudeAuthOnce(executable, ['auth', 'status'], timeoutMs, { CLAUDE_CONFIG_DIR: claudeHome });
        if (homeAttempt.ok) return { ...homeAttempt, configDirectory: homeAttempt.configDirectory || claudeHome,
          homeOverride: claudeHome };
      } catch { /* home folder missing; keep original result */ }
    }
  }

  return baseEnv ? { ...result, homeOverride: claudeHome } : result;
}

export async function hasLocalClaudeCredentials(claudeHome) {
  if (!claudeHome || typeof claudeHome !== 'string') return false;
  try {
    await access(join(claudeHome, '.credentials.json'));
    return true;
  } catch {
    return false;
  }
}

export function claudeTimestamp(raw) {
  if (typeof raw !== 'string' && typeof raw !== 'number') return NaN;
  const n = Number(raw);
  const ms = Number.isFinite(n) ? (n > 1e12 ? n : n * 1000) : Date.parse(raw);
  return ms > 0 && ms <= 8.64e15 ? ms : NaN;
}

const CLAUDE_WINDOWS = [
  { key: 'five_hour', alt: 'fiveHour', kind: 'session', minutes: 300, slot: 'primary' },
  { key: 'seven_day', alt: 'sevenDay', kind: 'weekly_all', minutes: 10080, slot: 'secondary' },
];

function limitWindows(payload) {
  const limits = payload?.rate_limits ?? payload?.rateLimits;
  // /usage and newer CLI caches can include separate model and surface caps.
  // Account totals must be unambiguous and never come from a localized label.
  const rows = (limits ?? payload)?.limits;
  if (Array.isArray(rows)) {
    const windows = {};
    for (const { key, kind } of CLAUDE_WINDOWS) {
      const matches = rows.filter(row => row?.kind === kind && (row.scope == null ||
        (typeof row.scope === 'object' && !Array.isArray(row.scope) && Object.values(row.scope).every(v => v == null))));
      if (matches.length === 1)
        windows[key] = { used_percentage: matches[0].percent, resets_at: matches[0].resets_at };
    }
    return windows;
  }
  if (limits || payload?.type !== 'rate_limit_event') return limits ?? payload;
  // The SDK emits one fraction for one named window. The cache and
  // statusLine instead store percentages. Scoped model limits are separate.
  const info = payload.rate_limit_info ?? payload.rateLimitInfo;
  const type = info?.rateLimitType ?? info?.rate_limit_type;
  const fraction = info?.utilization;
  if (!CLAUDE_WINDOWS.some(w => w.key === type) || !Number.isFinite(fraction) || fraction < 0 || fraction > 1) return null;
  return { [type]: { used_percentage: fraction * 100, resets_at: info.resetsAt ?? info.resets_at } };
}

// A captured payload is historical evidence even after its window has reset.
// Only a caller processing a live payload may omit the capture time.
export function parseClaudeRateLimits(payload, fallbackPlan = 'Claude',
    capturedAt = payload?.observedAt ?? payload?.timestamp ?? Date.now(), { allowNullReset = false } = {}) {
  const limits = limitWindows(payload);
  const time = claudeTimestamp(capturedAt);
  if (!limits || !Number.isFinite(time) || time > Date.now()) return null;

  const windows = [];
  for (const { key, alt, minutes, slot } of CLAUDE_WINDOWS) {
    const entry = limits[key] ?? limits[alt];
    const pct = entry?.used_percentage ?? entry?.usedPercentage ?? entry?.utilization;
    if (!Number.isFinite(pct) || pct < 0 || pct > 100) continue;
    const reset = entry.resets_at ?? entry.resetsAt ?? entry.reset_time;
    const end = claudeTimestamp(reset);
    // A live /usage row may explicitly report a balance without a reset.
    // Never infer the start of a billing window from that observation.
    const unknownReset = allowNullReset && entry.resets_at === null;
    if (!unknownReset && (!Number.isFinite(end) || end <= time)) continue;
    windows.push({
      pool: 'claude', slot, minutes, usedPercent: Number(pct.toFixed(4)),
      ...(!unknownReset && { resetsAt: new Date(end).toISOString() }),
    });
  }

  if (!windows.length) return null;
  return {
    source: 'claude-statusline',
    observedAt: new Date(time).toISOString(),
    readMs: Number.isFinite(payload.readMs) ? payload.readMs : 0,
    plan: normalizeClaudePlan(payload.plan || fallbackPlan),
    windows,
  };
}

function activeWindow(window, time, now) {
  return time <= now && Date.parse(window.resetsAt) > now && now - time <= 14 * 86_400_000;
}

export function activeClaudeQuota(sample, now = Date.now()) {
  if (!sample) return null;
  const time = Date.parse(sample.observedAt);
  const windows = sample.windows.filter(w => w.resetsAt
    ? activeWindow(w, time, now) : Date.parse(sample.validUntil) > now);
  return windows.length ? { ...sample, windows } : null;
}

export async function readClaudeStatusLineQuota(dataFolder, fallbackPlan = 'Claude', { includeExpired = false } = {}) {
  try {
    const raw = JSON.parse((await readFile(join(dataFolder, STATUSLINE_QUOTA_FILENAME), 'utf8')).replace(/^\uFEFF/, ''));
    const sample = parseClaudeRateLimits(raw, fallbackPlan, raw?.observedAt ?? raw?.timestamp ?? null);
    return includeExpired ? sample : activeClaudeQuota(sample);
  } catch {
    return null;
  }
}

export function latestClaudeSnapshot(plan, snapshots = []) {
  const now = Date.now();
  let latest = -Infinity;
  const windows = new Map();
  // One frame has one timestamp. Never give an older window the time of a newer event.
  for (const snap of snapshots) {
    if (snap.time < latest || !activeWindow(snap, snap.time, now)) continue;
    if (snap.time > latest) {
      latest = snap.time;
      windows.clear();
    }
    const { pool, slot, minutes, usedPercent, resetsAt } = snap;
    windows.set(minutes, { pool, slot, minutes, usedPercent, resetsAt });
  }
  if (!windows.size) return null;
  return {
    source: 'claude-jsonl', observedAt: new Date(latest).toISOString(), readMs: 0, plan,
    windows: [...windows.values()],
  };
}

const CLAUDE_TIER_ORDER = { opus: 0, sonnet: 1, fable: 2, haiku: 3 };
const KNOWN_CLAUDE_MODEL_RE = /^claude-(opus|sonnet|fable|haiku)-(\d+)(?:[.-](\d+))?$/i;
const LOCAL_CLAUDE_MODEL_RE = /^claude-([a-z][a-z0-9]*)-(\d+)(?:[.-](\d+))?$/i;
const SESSION_MODEL_TAIL_BYTES = 64 * 1024;
const SESSION_MODEL_MAX_FILES = 8;

function parseClaudeModelId(rawId, { allowCustomTier = false } = {}) {
  if (typeof rawId !== 'string') return null;
  let cleaned = rawId.trim().toLowerCase();
  if (!cleaned || cleaned.includes('<') || cleaned.includes('preview')) return null;
  cleaned = cleaned
    .replace(/^(?:anthropic|claude-code|vertex_ai|bedrock)\//, '')
    .replace(/@.+$/, '')
    .replace(/-v\d+:\d+$/, '')
    .replace(/-20\d{6}$/, '');

  const match = (allowCustomTier ? LOCAL_CLAUDE_MODEL_RE : KNOWN_CLAUDE_MODEL_RE).exec(cleaned);
  if (!match) return null;

  const tier = match[1].toLowerCase();
  if (tier === 'mythos') return null;
  const major = Number(match[2]);
  const hasMinor = match[3] !== undefined;
  const minor = hasMinor ? Number(match[3]) : 0;
  if (!Number.isInteger(major) || !Number.isInteger(minor)) return null;
  // Filter out obsolete pre-4.5 Claude generations (e.g. 3.x, 4.0, 4.1)
  if (major < 4 || (major === 4 && minor < 5)) return null;

  const id = hasMinor ? `claude-${tier}-${major}-${minor}` : `claude-${tier}-${major}`;
  const tierLabel = tier.charAt(0).toUpperCase() + tier.slice(1);
  const label = hasMinor ? `Claude ${tierLabel} ${major}.${minor}` : `Claude ${tierLabel} ${major}`;
  return { id, label, tier, major, minor, pool: 'claude' };
}

function compareClaudeVersion(a, b) {
  if (a.major !== b.major) return a.major - b.major;
  return a.minor - b.minor;
}

// Claude Code silently lowers unsupported effort levels, which would skew comparisons.
// https://code.claude.com/docs/en/model-config#adjust-effort-level
function defaultClaudeEfforts(model) {
  if (!model) return ['low', 'medium', 'high'];
  const { tier, major, minor } = model;
  const supportsXhigh = tier === 'fable'
    || (tier === 'opus' && compareClaudeVersion(model, { major: 4, minor: 7 }) >= 0)
    || (tier === 'sonnet' && major >= 5)
    || (tier === 'haiku' && major === 5 && minor === 5);
  if (supportsXhigh) return ['low', 'medium', 'high', 'xhigh', 'max'];
  return tier === 'haiku' ? ['low', 'medium', 'high'] : ['low', 'medium', 'high', 'max'];
}

function normalizeModelEntry(entry) {
  if (!entry || typeof entry.id !== 'string' || !entry.id.trim()) return null;
  const id = entry.id.trim();
  const parsed = parseClaudeModelId(id, { allowCustomTier: true });
  const rawEfforts = Array.isArray(entry.efforts) && entry.efforts.length > 0
    ? entry.efforts
    : defaultClaudeEfforts(parsed);
  const efforts = rawEfforts.map(e => (
    typeof e === 'string'
      ? { id: e, variant: id }
      : { id: e.id || 'default', variant: e.variant || id }
  ));
  return {
    id,
    label: typeof entry.label === 'string' && entry.label.trim() ? entry.label.trim() : (parsed?.label ?? id),
    pool: typeof entry.pool === 'string' && entry.pool.trim() ? entry.pool.trim() : 'claude',
    efforts,
  };
}

function sortClaudeModels(models) {
  return [...models].sort((a, b) => {
    const pa = parseClaudeModelId(a.id, { allowCustomTier: true });
    const pb = parseClaudeModelId(b.id, { allowCustomTier: true });
    if (pa && pb) {
      if (pa.major !== pb.major) return pb.major - pa.major;
      const ta = CLAUDE_TIER_ORDER[pa.tier] ?? 50;
      const tb = CLAUDE_TIER_ORDER[pb.tier] ?? 50;
      if (ta !== tb) return ta - tb;
      if (pa.minor !== pb.minor) return pb.minor - pa.minor;
    } else if (pa || pb) {
      return pa ? -1 : 1;
    }
    return a.label.localeCompare(b.label, 'en');
  });
}

async function readTailUtf8(filePath, maxBytes = SESSION_MODEL_TAIL_BYTES) {
  let handle = null;
  try {
    handle = await open(filePath, 'r');
    const info = await handle.stat();
    if (!info.isFile() || info.size <= 0) return '';
    const length = Math.min(info.size, maxBytes);
    const offset = Math.max(0, info.size - length);
    const buffer = Buffer.allocUnsafe(length);
    const { bytesRead } = await handle.read(buffer, 0, length, offset);
    return buffer.subarray(0, bytesRead).toString('utf8');
  } catch {
    return '';
  } finally {
    await handle?.close().catch(() => {});
  }
}

async function discoverPricingCacheClaudeModels(dataFolder, baselineByTier) {
  if (!dataFolder || typeof dataFolder !== 'string') return [];
  let raw;
  try {
    raw = JSON.parse(await readFile(join(dataFolder, 'pricing-cache.json'), 'utf8'));
  } catch {
    return [];
  }
  const models = raw?.models;
  if (!models || typeof models !== 'object') return [];

  const parsedByTier = new Map();
  for (const key of Object.keys(models)) {
    const parsed = parseClaudeModelId(key, { allowCustomTier: false });
    if (!parsed) continue;
    const list = parsedByTier.get(parsed.tier) ?? [];
    if (!list.some(item => item.id === parsed.id)) list.push(parsed);
    parsedByTier.set(parsed.tier, list);
  }

  const discovered = [];
  for (const [tier, list] of parsedByTier) {
    list.sort((a, b) => compareClaudeVersion(b, a));
    const newest = list[0];
    if (!newest) continue;
    discovered.push(newest);
    const baselineMax = baselineByTier.get(tier) ?? null;
    for (const candidate of list.slice(1)) {
      if (baselineMax && compareClaudeVersion(candidate, baselineMax) > 0) {
        discovered.push(candidate);
      }
    }
  }
  return discovered;
}

async function discoverLocalClaudeModels(claudeHome, env = process.env) {
  const unique = new Map();
  function add(raw, source) {
    const model = parseClaudeModelId(raw, { allowCustomTier: true });
    if (model) unique.set(model.id, { ...model, source });
  }
  add(env?.ANTHROPIC_MODEL, 'configured');

  if (claudeHome && typeof claudeHome === 'string') {
    try {
      const settings = JSON.parse(await readFile(join(claudeHome, 'settings.json'), 'utf8'));
      add(settings?.model, 'configured');
    } catch { /* missing or unreadable settings.json */ }

    try {
      const projectsRoot = join(claudeHome, 'projects');
      const projectEntries = await readdir(projectsRoot, { withFileTypes: true });
      const folders = projectEntries.filter(entry => entry.isDirectory());
      const candidates = await mapConcurrent(folders, 6, async entry => {
        const folder = join(projectsRoot, entry.name);
        try {
          const children = await readdir(folder, { withFileTypes: true });
          return children.filter(child => child.isFile() && child.name.endsWith('.jsonl')).map(child => join(folder, child.name));
        } catch { return []; }
      });
      const files = await mapConcurrent(candidates.flat(), 12, async full => {
        try { return { full, mtimeMs: (await stat(full)).mtimeMs }; } catch { return null; }
      });
      const recent = files.filter(Boolean).sort((a, b) => b.mtimeMs - a.mtimeMs).slice(0, SESSION_MODEL_MAX_FILES);
      const tails = await Promise.all(recent.map(file => readTailUtf8(file.full)));
      for (const tail of tails) {
        for (const line of tail.split('\n')) {
          if (!line.includes('"model"')) continue;
          let row;
          try { row = JSON.parse(line); } catch { continue; } // The tail can start or end mid-record.
          if (row?.type === 'assistant' && typeof row.message?.model === 'string')
            add(row.message.model, 'local');
        }
      }
    } catch { /* no local Claude projects folder yet */ }
  }

  return [...unique.values()];
}

export function readClaudeModels() {
  const configured = loadAppConfig().tools?.claudeModels;
  const fallback = [
    { id: 'claude-opus-5-5' },
    { id: 'claude-sonnet-5-5' },
    { id: 'claude-fable-5-2' },
    { id: 'claude-haiku-5-5' },
    { id: 'claude-opus-4-6' },
    { id: 'claude-sonnet-4-6' },
    { id: 'claude-haiku-4-5' },
  ];
  const source = Array.isArray(configured) && configured.length > 0 ? configured : fallback;
  return sortClaudeModels(source.map(normalizeModelEntry).filter(Boolean));
}

export async function discoverClaudeModels({ dataFolder = null, claudeHome = null, env = process.env } = {}) {
  const byId = new Map();
  const baselineByTier = new Map();

  for (const entry of readClaudeModels()) {
    const key = entry.id.toLowerCase();
    byId.set(key, { ...entry, source: 'configured' });
    const parsed = parseClaudeModelId(entry.id, { allowCustomTier: true });
    if (parsed) {
      const prev = baselineByTier.get(parsed.tier);
      if (!prev || compareClaudeVersion(parsed, prev) > 0) baselineByTier.set(parsed.tier, parsed);
    }
  }

  const [fromPricing, fromLocal] = await Promise.all([
    discoverPricingCacheClaudeModels(dataFolder, baselineByTier),
    discoverLocalClaudeModels(claudeHome, env),
  ]);

  for (const candidate of [...fromLocal, ...fromPricing]) {
    const key = candidate.id.toLowerCase();
    const existing = byId.get(key);
    if (existing) {
      if (candidate.source === 'local') existing.source = 'local';
      continue;
    }
    const normalized = normalizeModelEntry(candidate);
    if (normalized) byId.set(key, { ...normalized, source: candidate.source ?? 'pricing' });
  }

  return sortClaudeModels([...byId.values()]);
}
