
import { spawn } from 'node:child_process';
import { existsSync } from 'node:fs';
import { createInterface } from 'node:readline';
import { loadAppConfig } from '../../shared/config.mjs';

const allowed = new Set(['initialize', 'initialized', 'account/read', 'account/rateLimits/read', 'account/usage/read', 'project/list', 'thread/list', 'model/list']);

export function parseCodexModels(rows) {
  const models = new Map();
  const identifier = raw => typeof raw === 'string' && /^[a-z0-9][a-z0-9._-]{0,79}$/i.test(raw.trim()) ? raw.trim() : null;
  for (const row of rows) {
    if (!row || row.hidden) continue;
    const id = identifier(row.model ?? row.id);
    if (!id) continue;
    const key = id.toLowerCase();
    const label = typeof row.displayName === 'string' && row.displayName.trim() ? row.displayName.trim() : id;
    const model = models.get(key) ?? { id, label, efforts: [], defaultEffort: identifier(row.defaultReasoningEffort) };
    for (const entry of Array.isArray(row.supportedReasoningEfforts) ? row.supportedReasoningEfforts : []) {
      const effort = identifier(typeof entry === 'string' ? entry : entry?.reasoningEffort)?.toLowerCase();
      if (effort && !model.efforts.some(item => item.id === effort))
        model.efforts.push({ id: effort, variant: model.id });
    }
    models.set(key, model);
  }
  if (!models.size && rows.some(row => !row?.hidden))
    throw new Error('El catálogo de Codex no contiene identificadores válidos.');
  for (const model of models.values()) {
    if (!model.efforts.length) model.efforts.push({ id: model.defaultEffort ?? 'default', variant: model.id });
  }
  return [...models.values()];
}

function isoFromUnixSec(value) {
  return Number.isSafeInteger(value) && value > 0 && value < 253402300800
    ? new Date(value * 1000).toISOString() : null;
}

function nonNegInt(value) {
  return Number.isSafeInteger(value) && value >= 0 ? value : null;
}

export function parseRateLimitMeta(result) {
  if (!result || typeof result !== 'object') {
    return { accountId: null, ordinaryUsageAllowed: null, rateLimitReachedType: null, resetCredits: null };
  }
  const accountId = typeof result.accountId === 'string' && result.accountId.trim()
    ? result.accountId.trim() : null;
  const ordinaryUsageAllowed = typeof result.ordinaryUsageAllowed === 'boolean'
    ? result.ordinaryUsageAllowed : null;
  const rawReached = result.rateLimits?.rateLimitReachedType
    ?? Object.values(result.rateLimitsByLimitId ?? {}).find(row => typeof row?.rateLimitReachedType === 'string')?.rateLimitReachedType
    ?? null;
  const rateLimitReachedType = typeof rawReached === 'string' && rawReached.trim() ? rawReached.trim() : null;

  let resetCredits = null;
  const rawCredits = result.rateLimitResetCredits;
  if (rawCredits && typeof rawCredits === 'object' && nonNegInt(rawCredits.availableCount) !== null) {
    const items = Array.isArray(rawCredits.credits)
      ? rawCredits.credits.slice(0, 20).map(item => ({
          id: typeof item?.id === 'string' ? item.id : null,
          title: typeof item?.title === 'string' && item.title.trim() ? item.title.trim() : null,
          description: typeof item?.description === 'string' && item.description.trim() ? item.description.trim() : null,
          status: typeof item?.status === 'string' ? item.status : null,
          grantedAt: isoFromUnixSec(item?.grantedAt),
          expiresAt: isoFromUnixSec(item?.expiresAt),
        })).filter(item => item.id || item.title || item.status)
      : [];
    resetCredits = { availableCount: rawCredits.availableCount, credits: items };
  }
  return { accountId, ordinaryUsageAllowed, rateLimitReachedType, resetCredits };
}

export function parseAccountUsage(result) {
  if (!result || typeof result !== 'object') return null;
  const rawSummary = result.summary && typeof result.summary === 'object' ? result.summary : {};
  const summary = {
    lifetimeTokens: nonNegInt(rawSummary.lifetimeTokens),
    peakDailyTokens: nonNegInt(rawSummary.peakDailyTokens),
    longestRunningTurnSec: nonNegInt(rawSummary.longestRunningTurnSec),
    currentStreakDays: nonNegInt(rawSummary.currentStreakDays),
    longestStreakDays: nonNegInt(rawSummary.longestStreakDays),
  };
  const dailyUsageBuckets = Array.isArray(result.dailyUsageBuckets)
    ? result.dailyUsageBuckets
        .filter(row => typeof row?.startDate === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(row.startDate) && nonNegInt(row.tokens) !== null)
        .map(row => ({ startDate: row.startDate, tokens: row.tokens }))
        .sort((a, b) => a.startDate.localeCompare(b.startDate))
        .slice(-400)
    : [];
  const hasSummary = Object.values(summary).some(value => value !== null);
  if (!hasSummary && dailyUsageBuckets.length === 0) return null;
  return { summary, dailyUsageBuckets };
}

function windowAt(pool, slot, row) {
  const used = row?.usedPercent ?? row?.used_percent;
  if (typeof used !== 'number' || !Number.isFinite(used) || used < 0) return null;
  const duration = row.windowDurationMins ?? row.window_minutes;
  const reset = row.resetsAt ?? row.resets_at;
  return {
    pool,
    slot,
    minutes: Number.isSafeInteger(duration) && duration > 0 ? duration : null,
    usedPercent: used,
    resetsAt: Number.isSafeInteger(reset) && reset > 0 && reset < 253402300800
      ? new Date(reset * 1000).toISOString() : null,
  };
}

function poolId(row, fallback) {
  const id = row.limitId ?? row.limit_id;
  return typeof id === 'string' && id.trim() ? id.trim() : fallback;
}

// Older Codex headers have a single default family. A named alias or
// multi-bucket response without IDs does not establish that identity.
function legacyPool(row) {
  return row.limitName || row.limit_name ? null : 'codex';
}

export function windowsFrom(result) {
  const pools = new Map();
  const byLimit = Object.entries(result?.rateLimitsByLimitId ?? {});
  if (result?.rateLimits) {
    const id = poolId(result.rateLimits, byLimit.length ? null : legacyPool(result.rateLimits));
    pools.set(id, result.rateLimits);
  }
  for (const [key, row] of byLimit) {
    if (!row) continue;
    const id = poolId(row, key);
    // The two views can include different slots. An explicit null still clears a slot.
    pools.set(id, { ...pools.get(id), ...row });
  }
  if (pools.size > 1 && pools.has(null)) pools.delete(null);
  return [...pools].flatMap(([pool, row]) => [
    windowAt(pool, 'primary', row.primary),
    windowAt(pool, 'secondary', row.secondary),
  ].filter(Boolean));
}

export function windowsFromLog(row) {
  const pool = poolId(row, legacyPool(row));
  return [windowAt(pool, 'primary', row.primary), windowAt(pool, 'secondary', row.secondary)].filter(Boolean);
}

export async function openCodex(executable, cwd, projects = false) {
  const safeCwd = cwd && existsSync(cwd) ? cwd : undefined;
  const child = spawn(executable, [
    '--disable', 'plugins', '--disable', 'remote_control',
    '-c', 'analytics.enabled=false', 'app-server', '--listen', 'stdio://',
  ], { cwd: safeCwd, stdio: ['pipe', 'pipe', 'ignore'], windowsHide: true });
  const reader = createInterface({ input: child.stdout, crlfDelay: Infinity });
  let nextId = 0;
  const pending = new Map();
  let failure;
  let closed = false;
  const exited = new Promise(resolve => child.once('close', resolve));

  function fail(error) {
    failure = error;
    for (const entry of pending.values()) entry.reject(error);
  }
  child.on('error', error => {
    const err = new Error('No se pudo iniciar Codex (' + error.code + ').');
    err.reason = error.code === 'ENOENT' ? 'codex-missing' : 'codex-unavailable';
    fail(err);
  });
  child.stdin.on('error', () => fail(new Error('Se cerró la entrada del App Server.')));
  child.on('close', code => {
    closed = true;
    fail(new Error('El App Server terminó (' + code + ').'));
  });
  reader.on('line', line => {
    let message;
    try { message = JSON.parse(line); } catch { return; }
    const entry = pending.get(message?.id);
    if (!entry || message.method) return;
    if (message.error) {
      const code = Number.isSafeInteger(message.error.code) ? ' (' + message.error.code + ')' : '';
      entry.reject(new Error(entry.method + ' devolvió un error RPC' + code + '.'));
    } else {
      entry.resolve(message.result);
    }
  });

  function send(method, params, id) {
    if (!allowed.has(method)) throw new Error('Método fuera de la prueba.');
    child.stdin.write(JSON.stringify({ method, ...(id === undefined ? {} : { id }), ...(params ? { params } : {}) }) + '\n');
  }

  const toolsCfg = loadAppConfig().tools;
  const rpcTimeoutMs = toolsCfg.codexRpcTimeoutMs || 15000;
  const closeTimeoutMs = toolsCfg.codexCloseTimeoutMs || 1500;

  function request(method, params) {
    if (failure) return Promise.reject(failure);
    const id = nextId++;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        const err = new Error('Tiempo de espera agotado en ' + method + '.');
        err.reason = 'codex-timeout';
        pending.get(id)?.reject(err);
      }, rpcTimeoutMs);
      const finish = callback => value => {
        clearTimeout(timer);
        pending.delete(id);
        callback(value);
      };
      pending.set(id, { method, resolve: finish(resolve), reject: finish(reject) });
      try { send(method, params, id); } catch (error) { pending.get(id)?.reject(error); }
    });
  }

  async function list(method, params) {
    const rows = [];
    const seenCursors = new Set();
    let cursor = null;
    do {
      const page = await request(method, { ...params, limit: 100, cursor });
      if (!Array.isArray(page?.data)) throw new Error('Respuesta de catálogo de Codex inválida.');
      rows.push(...page.data);
      cursor = typeof page.nextCursor === 'string' ? page.nextCursor : null;
      if (cursor && (seenCursors.has(cursor) || seenCursors.size >= 15)) break;
      if (cursor) seenCursors.add(cursor);
    } while (cursor);
    return { rows, partial: Boolean(cursor) };
  }

  async function close() {
    if (closed) return;
    child.stdin.end();
    const timeout = setTimeout(() => child.kill(), closeTimeoutMs);
    try { await exited; } finally { clearTimeout(timeout); reader.close(); }
  }

  try {
    await request('initialize', {
      clientInfo: { name: 'quotalab_collector', version: '1.0.0' },
      ...(projects ? { capabilities: { experimentalApi: true } } : {}),
    });
    send('initialized', {});
    const details = await request('account/read', { refreshToken: false });
    const account = details?.account;
    if (!account || !['chatgpt', 'chatgptAuthTokens'].includes(account.type)) {
      const err = new Error('La sesión local de Codex no reportó una cuenta ChatGPT compatible.');
      err.reason = 'codex-sign-in-required';
      throw err;
    }
    return {
      close,
      async models() {
        const { rows, partial } = await list('model/list', { includeHidden: false });
        if (partial) throw new Error('Codex devolvió un catálogo incompleto.');
        return parseCodexModels(rows);
      },
      async projectIndex() {
        const listThreads = archived => list('thread/list', { currentAccountOnly: true, useStateDbOnly: true, archived })
          .catch(() => ({ rows: [], partial: true }));
        const [projects, current, archived] = await Promise.all([
          list('project/list'),
          listThreads(false),
          listThreads(true),
        ]);
        return { projects: projects.rows, threads: [...current.rows, ...archived.rows],
        projectsPartial: projects.partial, partial: projects.partial || current.partial || archived.partial };
      },
      async snapshot() {
        const started = Date.now();
        const result = await request('account/rateLimits/read');
        const rateRow = Object.values(result?.rateLimitsByLimitId ?? {}).find(row => row?.planType || row?.plan_type);
        const ratePlan = result?.rateLimits?.planType ?? result?.rateLimits?.plan_type
          ?? rateRow?.planType ?? rateRow?.plan_type
          ?? null;
        const meta = parseRateLimitMeta(result);
        return {
          accountId: meta.accountId ?? (typeof account?.accountId === 'string' && account.accountId ? account.accountId : null),
          sample: {
            source: 'codex-app-server',
            observedAt: new Date().toISOString(),
            readMs: Date.now() - started,
            plan: ratePlan ?? account.planType ?? null,
            windows: windowsFrom(result),
            ...(meta.ordinaryUsageAllowed !== null ? { ordinaryUsageAllowed: meta.ordinaryUsageAllowed } : {}),
            ...(meta.rateLimitReachedType ? { rateLimitReachedType: meta.rateLimitReachedType } : {}),
            ...(meta.resetCredits ? { resetCredits: meta.resetCredits } : {}),
          },
        };
      },
      async accountUsage() {
        try {
          const result = await request('account/usage/read', {});
          return parseAccountUsage(result);
        } catch {
          return null;
        }
      },
    };
  } catch (error) {
    await close();
    throw error;
  }
}
