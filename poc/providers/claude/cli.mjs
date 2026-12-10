// Official Claude Code CLI (`claude`) status, model catalog, and passive statusLine quota reader.
// Strictly read-only & credential-free (never reads .credentials.json or OAuth tokens).

import { execFile } from 'node:child_process';
import { access, readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { promisify } from 'node:util';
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

function invokeClaude(executable, args, timeoutMs, envOverrides = null) {
  const env = { ...process.env, NO_COLOR: '1', ...(envOverrides || {}) };
  const isBatch = process.platform === 'win32' && /\.(?:cmd|bat)$/i.test(executable);
  if (isBatch) {
    const comspec = process.env.ComSpec || 'cmd.exe';
    const cmdLine = `"${[executable, ...args].map(quoteCmdToken).join(' ')}"`;
    return execFileAsync(comspec, ['/d', '/s', '/c', cmdLine], {
      timeout: timeoutMs,
      windowsHide: true,
      windowsVerbatimArguments: true,
      maxBuffer: 1024 * 1024,
      env,
    });
  }
  return execFileAsync(executable, args, {
    timeout: timeoutMs,
    windowsHide: true,
    maxBuffer: 1024 * 1024,
    env,
  });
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
    accountId: accountHint ? `claude:${accountHint.toLowerCase()}` : null,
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
  const accountHint = parsed.accountId ?? parsed.account_id ?? parsed.userId ?? parsed.user_id ?? parsed.orgId ?? parsed.org_id ?? parsed.email ?? null;
  return {
    loggedIn,
    plan: normalizeClaudePlan(rawPlan),
    authMethod,
    configDirectory,
    accountId: typeof accountHint === 'string' && accountHint.trim() ? `claude:${accountHint.trim().toLowerCase()}` : null,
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

export async function readClaudeAuthStatus(executable, timeoutMs = loadAppConfig().tools.claudeTimeoutMs || 15000, options = {}) {
  const claudeHome = typeof options?.claudeHome === 'string' && options.claudeHome.trim() ? options.claudeHome.trim() : null;
  const baseEnv = options?.explicitHome && claudeHome ? { CLAUDE_CONFIG_DIR: claudeHome } : null;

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
        if (homeAttempt.ok) return { ...homeAttempt, configDirectory: homeAttempt.configDirectory || claudeHome };
      } catch { /* home folder missing; keep original result */ }
    }
  }

  return result;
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

function normalizeResetIso(raw) {
  if (typeof raw === 'number' && Number.isFinite(raw) && raw > 0) {
    const ms = raw > 1e12 ? raw : raw * 1000;
    return new Date(ms).toISOString();
  }
  if (typeof raw === 'string' && raw.trim()) {
    const num = Number(raw);
    if (Number.isFinite(num) && num > 0) return normalizeResetIso(num);
    const parsed = Date.parse(raw);
    if (Number.isFinite(parsed)) return new Date(parsed).toISOString();
  }
  return null;
}

export function parseClaudeRateLimits(payload, fallbackPlan = 'Claude', observedAtOverride = null) {
  if (!payload || typeof payload !== 'object') return null;
  const limits = payload.rate_limits ?? payload.rateLimits ?? payload;
  if (!limits || typeof limits !== 'object') return null;

  const nowMs = Date.now();
  const observedAt = normalizeResetIso(observedAtOverride ?? payload.observedAt ?? payload.timestamp) ?? new Date(nowMs).toISOString();
  const windows = [];

  const specs = [
    { key: 'five_hour', alt: 'fiveHour', minutes: 300, slot: 'primary' },
    { key: 'seven_day', alt: 'sevenDay', minutes: 10080, slot: 'secondary' },
  ];

  for (const spec of specs) {
    const entry = limits[spec.key] ?? limits[spec.alt];
    if (!entry || typeof entry !== 'object') continue;
    const rawPct = entry.used_percentage ?? entry.usedPercentage ?? entry.utilization;
    if (typeof rawPct !== 'number' || !Number.isFinite(rawPct)) continue;
    // Accept 0..100 (statusLine) or 0..1 fraction only if explicitly named remaining_fraction
    const usedPercent = Math.max(0, Math.min(100, Number(rawPct.toFixed(4))));
    const resetsAt = normalizeResetIso(entry.resets_at ?? entry.resetsAt ?? entry.reset_time);
    // Drop expired windows that have already reset long ago
    if (resetsAt && Date.parse(resetsAt) < nowMs - 60_000) continue;
    windows.push({
      pool: 'claude',
      slot: spec.slot,
      minutes: spec.minutes,
      usedPercent,
      resetsAt,
    });
  }

  if (!windows.length) return null;
  return {
    source: payload.source || 'claude-statusline',
    observedAt,
    readMs: Number.isFinite(payload.readMs) ? payload.readMs : 0,
    plan: normalizeClaudePlan(payload.plan || fallbackPlan),
    windows,
  };
}

export async function readClaudeStatusLineQuota(dataFolder, fallbackPlan = 'Claude') {
  const path = join(dataFolder, STATUSLINE_QUOTA_FILENAME);
  try {
    const raw = JSON.parse(await readFile(path, 'utf8'));
    const sample = parseClaudeRateLimits(raw, fallbackPlan);
    if (!sample) return null;
    // Ignore stale statusLine snapshots older than 14 days
    const ageMs = Date.now() - Date.parse(sample.observedAt);
    if (!Number.isFinite(ageMs) || ageMs > 14 * 86_400_000) return null;
    return sample;
  } catch {
    return null;
  }
}

export function readClaudeModels() {
  const configured = loadAppConfig().tools?.claudeModels;
  const fallback = [
    { id: 'claude-opus-4-6', label: 'Claude Opus 4.6', pool: 'claude', efforts: ['low', 'medium', 'high', 'max'] },
    { id: 'claude-sonnet-4-6', label: 'Claude Sonnet 4.6', pool: 'claude', efforts: ['low', 'medium', 'high', 'max'] },
    { id: 'claude-haiku-4-5', label: 'Claude Haiku 4.5', pool: 'claude', efforts: ['low', 'medium', 'high'] },
  ];
  const source = Array.isArray(configured) && configured.length > 0 ? configured : fallback;
  return source
    .filter(m => m && typeof m.id === 'string' && m.id.trim())
    .map(m => {
      const id = m.id.trim();
      const efforts = (Array.isArray(m.efforts) && m.efforts.length > 0 ? m.efforts : ['low', 'medium', 'high'])
        .map(e => (typeof e === 'string' ? { id: e, variant: id } : { id: e.id || 'default', variant: e.variant || id }));
      return {
        id,
        label: typeof m.label === 'string' && m.label.trim() ? m.label.trim() : id,
        pool: typeof m.pool === 'string' && m.pool.trim() ? m.pool.trim() : 'claude',
        efforts,
      };
    });
}
