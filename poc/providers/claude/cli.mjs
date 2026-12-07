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

function invokeClaude(executable, args, timeoutMs) {
  const isBatch = process.platform === 'win32' && /\.(?:cmd|bat)$/i.test(executable);
  if (isBatch) {
    const comspec = process.env.ComSpec || 'cmd.exe';
    return execFileAsync(comspec, ['/d', '/s', '/c', executable, ...args], {
      timeout: timeoutMs,
      windowsHide: true,
      maxBuffer: 1024 * 1024,
    });
  }
  return execFileAsync(executable, args, {
    timeout: timeoutMs,
    windowsHide: true,
    maxBuffer: 1024 * 1024,
  });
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
  let parsed = null;
  try {
    parsed = JSON.parse(stdout.trim());
  } catch {
    const line = stdout.trim().split(/\r?\n/).findLast(v => v.trim().startsWith('{'));
    if (!line) return null;
    try { parsed = JSON.parse(line); } catch { return null; }
  }
  if (!parsed || typeof parsed !== 'object') return null;

  const loggedIn = parsed.loggedIn === true || parsed.authenticated === true || parsed.status === 'logged_in';
  const rawPlan = parsed.subscriptionType ?? parsed.subscription_type ?? parsed.billingType ?? parsed.plan ?? parsed.authMethod ?? null;
  const configDirectory = typeof (parsed.configDirectory ?? parsed.config_directory) === 'string'
    ? (parsed.configDirectory ?? parsed.config_directory).trim()
    : null;
  const accountHint = parsed.accountId ?? parsed.account_id ?? parsed.userId ?? parsed.orgId ?? parsed.email ?? null;
  return {
    loggedIn,
    plan: normalizeClaudePlan(rawPlan),
    authMethod: typeof parsed.authMethod === 'string' ? parsed.authMethod : null,
    configDirectory,
    accountId: typeof accountHint === 'string' && accountHint.trim() ? `claude:${accountHint.trim().toLowerCase()}` : null,
  };
}

export async function readClaudeAuthStatus(executable, timeoutMs = loadAppConfig().tools.claudeTimeoutMs || 15000) {
  try {
    const { stdout } = await invokeClaude(executable, ['auth', 'status'], timeoutMs);
    const parsed = parseClaudeAuthStatus(stdout);
    if (parsed) return { ok: true, ...parsed };
    return { ok: true, loggedIn: true, plan: 'Claude', authMethod: null, configDirectory: null, accountId: null };
  } catch (error) {
    if (error.code === 'ENOENT') return { ok: false, reason: 'claude-missing', loggedIn: false, plan: 'Claude', accountId: null };
    if (error.killed) return { ok: false, reason: 'claude-timeout', loggedIn: false, plan: 'Claude', accountId: null };
    const parsed = parseClaudeAuthStatus(error.stdout ?? '');
    if (parsed) {
      return {
        ok: parsed.loggedIn,
        reason: parsed.loggedIn ? null : 'claude-sign-in-required',
        ...parsed,
      };
    }
    const detail = `${error.stderr ?? ''}\n${error.stdout ?? ''}`;
    if (/not logged in|not authenticated|login required|sign in/i.test(detail)) {
      return { ok: false, reason: 'claude-sign-in-required', loggedIn: false, plan: 'Claude', accountId: null };
    }
    return { ok: false, reason: 'claude-unavailable', loggedIn: false, plan: 'Claude', accountId: null };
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
