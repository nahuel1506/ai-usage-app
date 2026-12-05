import { antigravityRequestPool, interactionQuota, quotaObservations, sessionQuotaHistory } from './interaction-quota.mjs';
import { aggregateCosts, priceRequest, pricingCatalogStatus } from './pricing.mjs';

function bucket(row) {
  return row.pool && row.minutes ? row.pool + '/' + row.minutes : null;
}

function sameWindowEnd(first, second, observedAt) {
  const left = Date.parse(first);
  const right = Date.parse(second);
  return Math.min(left, right) > observedAt && Math.abs(left - right) <= 2000;
}

export function reconcile(sample, history) {
  return sample.windows.map(live => {
    const comparable = history.snapshots
      .filter(row => bucket(live) && bucket(row) === bucket(live) && row.scope === 'same'
        && sameWindowEnd(row.resetsAt, live.resetsAt, Date.parse(sample.observedAt)) && row.time <= Date.parse(sample.observedAt))
      .sort((a, b) => b.time - a.time);
    const log = comparable[0];
    return {
      pool: live.pool, minutes: live.minutes,
      historical: log ? {
        source: 'codex-rollout', observedAt: new Date(log.time).toISOString(),
        usedPercent: log.usedPercent, resetsAt: log.resetsAt,
        differencePp: live.usedPercent - log.usedPercent,
      } : null,
    };
  });
}

export function changesBetween(previous, current, history) {
  const changes = [];
  if (!current.accountId || current.accountId !== previous?.accountId
      || previous.sample.plan !== current.sample.plan) return changes;
  const from = Date.parse(previous.sample.observedAt);
  const to = Date.parse(current.sample.observedAt);
  if (to <= from) return changes;
  const candidates = [...history.turns.values()].filter(turn => {
    const observedWithin = [turn.first, turn.last, turn.started, turn.ended].some(time => time > from && time <= to);
    const activeAcross = turn.started !== null && turn.started <= to && (turn.ended ?? Infinity) > from;
    return observedWithin || activeAcross;
  });
  for (const live of current.sample.windows) {
    const key = bucket(live);
    if (!key) continue;
    const rows = previous.sample.windows.filter(row => bucket(row) === key);
    if (rows.length !== 1 || current.sample.windows.filter(row => bucket(row) === key).length !== 1) continue;
    const old = rows[0];
    const detail = { pool: live.pool, minutes: live.minutes };
    if (!old.resetsAt || !live.resetsAt) {
      changes.push({ ...detail, status: 'window-unverified' });
    } else if (!sameWindowEnd(old.resetsAt, live.resetsAt, to) || live.usedPercent < old.usedPercent) {
      changes.push({ ...detail, status: 'discontinuity' });
    } else if (old.usedPercent !== live.usedPercent) {
      changes.push({
        ...detail, status: 'observed-increase', deltaPp: live.usedPercent - old.usedPercent,
        candidateTurns: candidates.map(turn => ({ reference: turn.key, account: turn.scope, pool: 'unverified' })),
        attribution: 'unassigned',
      });
    }
  }
  return changes;
}

function requestTokens(usage, provider) {
  if (Number.isFinite(usage.total_tokens)) return usage.total_tokens;
  if (!Number.isFinite(usage.input_tokens) || !Number.isFinite(usage.output_tokens)) return null;
  return usage.input_tokens + usage.output_tokens +
    (provider === 'antigravity' ? (usage.cached_input_tokens ?? 0) : 0);
}

function summarizeRequests(requests, provider = 'codex') {
  const observedCounts = {};
  const fieldCoverage = {};
  let tokensObserved = 0;
  let tokenSamples = 0;
  for (const { usage } of requests) {
    const total = requestTokens(usage, provider);
    if (total !== null) {
      tokensObserved += total;
      tokenSamples++;
    }
    for (const [field, value] of Object.entries(usage)) {
      observedCounts[field] = (observedCounts[field] ?? 0) + value;
      fieldCoverage[field] = (fieldCoverage[field] ?? 0) + 1;
    }
  }
  return { observedRequests: requests.length, observedCounts, fieldCoverage, tokensObserved, tokenSamples };
}

export function requestSummary(history, since, until, provider = 'codex') {
  const requests = [...history.requests.values()].filter(row => row.time > since && row.time <= until);
  const sameRequests = requests.filter(row => row.scope === 'same');
  const pricedSame = sameRequests.map(req => {
    const turn = history.turns.get(req.turn);
    const model = req.model ?? (turn?.models?.length === 1 ? turn.models[0] : null);
    return priceRequest(req.usage, model, { provider, at: req.time });
  });
  return {
    since: new Date(since).toISOString(), until: new Date(until).toISOString(),
    sameAccount: { ...summarizeRequests(sameRequests, provider), apiCost: aggregateCosts(pricedSame) },
    unverifiedAccount: summarizeRequests(requests.filter(row => row.scope !== 'same'), provider),
  };
}

function localDayKey(ms) {
  const d = new Date(ms);
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

function localDayLabel(ms) {
  const d = new Date(ms);
  return `${String(d.getDate()).padStart(2, '0')}/${String(d.getMonth() + 1).padStart(2, '0')}`;
}

function localHourKey(ms) {
  const d = new Date(ms);
  return `${localDayKey(ms)}T${String(d.getHours()).padStart(2, '0')}`;
}

function localHourLabel(ms) {
  const d = new Date(ms);
  return `${String(d.getHours()).padStart(2, '0')}h`;
}

function resolveReqEffort(req, turn) {
  return req.effort ?? (turn?.efforts?.length === 1 ? turn.efforts[0] : null) ?? 'unspecified';
}

function resolveReqModel(req, turn) {
  return req.model ?? (turn?.models?.length === 1 ? turn.models[0] : null) ?? 'Sin identificar';
}

function quotaPool(provider, requests, history) {
  if (provider === 'codex') return 'codex';
  const pools = new Set(requests.map(req => antigravityRequestPool(req, history.turns.get(req.turn))));
  return pools.size === 1 ? [...pools][0] : null;
}

function pickQuotaDelta(quotaList, minutes, provider, modelName) {
  if (!Array.isArray(quotaList)) return null;
  const preferredPool = provider === 'antigravity'
    ? (/gemini/i.test(modelName || '') ? 'gemini' : /claude|gpt/i.test(modelName || '') ? 'claude_gpt' : null)
    : null;
  if (provider === 'antigravity' && !preferredPool) return null;
  const match = quotaList.find(q =>
    q.minutes === minutes && (preferredPool === null || q.pool === preferredPool));
  if (!match || typeof match.deltaPp !== 'number' || !Number.isFinite(match.deltaPp)) return null;
  if (match.status !== 'observed') return null;
  return match.deltaPp;
}

function buildModelEffortComparison(requests, history, provider, turnQuotaMap, resolveRoot = key => key, quotaRequests = requests) {
  const groups = new Map();
  const byModel = new Map();
  const turnLabels = new Map();
  for (const req of quotaRequests) {
    const turn = history.turns.get(req.turn);
    const model = resolveReqModel(req, turn);
    const effort = resolveReqEffort(req, turn);
    const labels = turnLabels.get(resolveRoot(req.turn)) ?? { model, effort };
    if (labels.model !== model) labels.model = null;
    if (labels.effort !== effort) labels.effort = null;
    turnLabels.set(resolveRoot(req.turn), labels);
  }

  for (const req of requests) {
    const turn = history.turns.get(req.turn);
    const model = resolveReqModel(req, turn);
    const effort = resolveReqEffort(req, turn);
    const priced = priceRequest(req.usage, model === 'Sin identificar' ? null : model, { provider, at: req.time });
    const usd = priced.available ? priced.usd : 0;
    const saved = priced.available ? (priced.cacheSavingsUsd ?? 0) : 0;
    const freshIn = priced.available ? priced.freshInputTokens : (req.usage.input_tokens ?? 0);
    const cacheRead = req.usage.cached_input_tokens ?? 0;
    const outTok = req.usage.output_tokens ?? 0;
    const reasonTok = req.usage.reasoning_output_tokens ?? 0;
    const totalTok = requestTokens(req.usage, provider) ?? 0;

    const key = `${model}||${effort}`;
    let row = groups.get(key);
    if (!row) {
      row = {
        model, effort, requests: 0, turns: new Set(), tokens: 0, freshIn: 0, cacheRead: 0,
        outTok: 0, reasonTok: 0, usd: 0, saved: 0, pricedRequests: 0,
        drop5hSum: 0, drop5hTurns: new Set(), dropWeekSum: 0, dropWeekTurns: new Set(),
      };
      groups.set(key, row);
    }
    row.requests++;
    row.turns.add(req.turn);
    row.tokens += totalTok;
    row.freshIn += freshIn;
    row.cacheRead += cacheRead;
    row.outTok += outTok;
    row.reasonTok += reasonTok;
    if (priced.available) {
      row.usd += usd;
      row.saved += saved;
      row.pricedRequests++;
    }
    const labels = turnLabels.get(resolveRoot(req.turn));
    const q = labels.model && model !== 'Sin identificar' ? turnQuotaMap?.get(resolveRoot(req.turn)) : null;
    if (q && labels.effort) {
      if (!row.drop5hTurns.has(resolveRoot(req.turn))) {
        const d5 = pickQuotaDelta(q, 300, provider, model);
        if (d5 !== null) { row.drop5hSum += d5; row.drop5hTurns.add(resolveRoot(req.turn)); }
      }
      if (!row.dropWeekTurns.has(resolveRoot(req.turn))) {
        const dw = pickQuotaDelta(q, 10080, provider, model);
        if (dw !== null) { row.dropWeekSum += dw; row.dropWeekTurns.add(resolveRoot(req.turn)); }
      }
    }

    let mAgg = byModel.get(model);
    if (!mAgg) {
      mAgg = {
        model, requests: 0, turns: new Set(), tokens: 0, freshIn: 0, cacheRead: 0,
        outTok: 0, reasonTok: 0, usd: 0, saved: 0, pricedRequests: 0,
        drop5hSum: 0, drop5hTurns: new Set(), dropWeekSum: 0, dropWeekTurns: new Set(),
      };
      byModel.set(model, mAgg);
    }
    mAgg.requests++;
    mAgg.turns.add(req.turn);
    mAgg.tokens += totalTok;
    mAgg.freshIn += freshIn;
    mAgg.cacheRead += cacheRead;
    mAgg.outTok += outTok;
    mAgg.reasonTok += reasonTok;
    if (priced.available) {
      mAgg.usd += usd;
      mAgg.saved += saved;
      mAgg.pricedRequests++;
    }
    if (q) {
      if (!mAgg.drop5hTurns.has(resolveRoot(req.turn))) {
        const d5 = pickQuotaDelta(q, 300, provider, model);
        if (d5 !== null) { mAgg.drop5hSum += d5; mAgg.drop5hTurns.add(resolveRoot(req.turn)); }
      }
      if (!mAgg.dropWeekTurns.has(resolveRoot(req.turn))) {
        const dw = pickQuotaDelta(q, 10080, provider, model);
        if (dw !== null) { mAgg.dropWeekSum += dw; mAgg.dropWeekTurns.add(resolveRoot(req.turn)); }
      }
    }
  }

  const totalUsd = [...byModel.values()].reduce((sum, m) => sum + (m.pricedRequests > 0 ? m.usd : 0), 0);

  function finalize(item, parentUsd) {
    const turnCount = item.turns.size;
    const inputPool = item.freshIn + item.cacheRead;
    const usdVal = item.pricedRequests > 0 ? Number(item.usd.toFixed(4)) : null;
    return {
      model: item.model,
      ...(item.effort !== undefined ? { effort: item.effort } : {}),
      requests: item.requests,
      turns: turnCount,
      avgStepsPerTurn: turnCount > 0 ? Number((item.requests / turnCount).toFixed(1)) : null,
      tokens: item.tokens,
      usd: usdVal,
      cacheSavingsUsd: item.pricedRequests > 0 ? Number(item.saved.toFixed(4)) : null,
      sharePct: parentUsd > 0 && usdVal !== null ? Number(((item.usd / parentUsd) * 100).toFixed(1)) : null,
      avgCostPerTurnUsd: turnCount > 0 && usdVal !== null ? Number((item.usd / turnCount).toFixed(4)) : null,
      cacheHitRatePct: inputPool > 0 ? Number(((item.cacheRead / inputPool) * 100).toFixed(1)) : null,
      reasoningPct: item.outTok > 0 ? Number(((item.reasonTok / item.outTok) * 100).toFixed(1)) : null,
      avg5hDropPp: item.drop5hTurns.size > 0 ? Number((item.drop5hSum / item.drop5hTurns.size).toFixed(3)) : null,
      measured5hTurns: item.drop5hTurns.size,
      avgWeekDropPp: item.dropWeekTurns.size > 0 ? Number((item.dropWeekSum / item.dropWeekTurns.size).toFixed(3)) : null,
      measuredWeekTurns: item.dropWeekTurns.size,
    };
  }

  const byModelEffort = [...groups.values()]
    .sort((a, b) => b.usd - a.usd || b.requests - a.requests)
    .map(g => finalize(g, totalUsd));

  const models = [...byModel.values()]
    .sort((a, b) => b.usd - a.usd || b.requests - a.requests)
    .slice(0, 10)
    .map(m => {
      const mTotalUsd = m.pricedRequests > 0 ? m.usd : 0;
      const efforts = [...groups.values()]
        .filter(g => g.model === m.model)
        .sort((a, b) => b.usd - a.usd || b.requests - a.requests)
        .map(g => finalize(g, mTotalUsd));
      return { ...finalize(m, totalUsd), efforts };
    });

  return { models, byModelEffort };
}

function contextBucketIndex(maxCtx) {
  if (maxCtx < 50_000) return 0;
  if (maxCtx < 150_000) return 1;
  if (maxCtx < 250_000) return 2;
  return 3;
}

const CONTEXT_BUCKET_DEFS = [
  { key: 'lt50k', label: '< 50 k', subtitle: 'Chat nuevo' },
  { key: '50k_150k', label: '50k – 150k', subtitle: 'Chat medio' },
  { key: '150k_250k', label: '150k – 250k', subtitle: 'Chat largo' },
  { key: 'gt250k', label: '> 250 k', subtitle: 'Muy largo' },
];

const EFFORT_SORT_ORDER = { none: 0, minimal: 1, low: 2, medium: 3, high: 4, xhigh: 5, max: 6, ultra: 7, unspecified: 99 };

function buildPeriodAnalytics(sameRequests, history, since, until, provider, bucketMode, projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot = k => k, quotaSeries = null) {
  const filtered = sameRequests.filter(req => req.time > since && req.time <= until);
  const turnIds = new Set();
  const sessionIds = new Set();
  const pricedList = [];
  const byProject = new Map();
  const seriesMap = new Map();
  const sessionDrops5h = new Map();
  const sessionDropsWeek = new Map();
  const turnDrops5h = new Map();
  const turnDropsWeek = new Map();
  const turnAggs = new Map();
  const chatAggs = new Map();

  // Pre-seed timeline buckets so daily charts have contiguous slots
  if (bucketMode === 'hour') {
    const endHour = Math.floor(until / 3_600_000) * 3_600_000;
    for (let i = 23; i >= 0; i--) {
      const ts = endHour - i * 3_600_000;
      const key = localHourKey(ts);
      seriesMap.set(key, { key, label: localHourLabel(ts), usd: 0, requests: 0, tokens: 0 });
    }
  } else {
    const days = bucketMode === '7d' ? 7 : 30;
    const today = new Date(until);
    today.setHours(12, 0, 0, 0);
    for (let i = days - 1; i >= 0; i--) {
      const ts = today.getTime() - i * 86_400_000;
      const key = localDayKey(ts);
      seriesMap.set(key, { key, label: localDayLabel(ts), usd: 0, requests: 0, tokens: 0 });
    }
  }

  for (const req of filtered) {
    const rootTurnKey = resolveTurnRoot(req.turn);
    turnIds.add(rootTurnKey);
    const turn = history.turns.get(req.turn);
    const rootTurn = history.turns.get(rootTurnKey) ?? turn;
    const sessionRef = rootTurn?.session || turn?.session || null;
    if (sessionRef) sessionIds.add(sessionRef);
    const model = resolveReqModel(req, turn);
    const effort = resolveReqEffort(req, turn);
    const priced = priceRequest(req.usage, model === 'Sin identificar' ? null : model, { provider, at: req.time });
    pricedList.push(priced);

    const usd = priced.available ? priced.usd : 0;
    const ctxTokens = priced.available
      ? priced.contextTokens
      : (req.usage.input_tokens ?? 0) + (provider === 'antigravity' ? (req.usage.cached_input_tokens ?? 0) : 0);
    const totalTok = requestTokens(req.usage, provider) ?? 0;

    const projRef = sessionRef ? sessionProjects.get(sessionRef) : null;
    const projName = (projRef && projectNames.get(projRef)) || 'Sin proyecto';

    // Per-turn aggregation (grouped by root prompt so subagent work rolls up into its parent prompt)
    let tAgg = turnAggs.get(rootTurnKey);
    if (!tAgg) {
      const firstMsg = [...(rootTurn?.messages?.values() ?? [])].sort((a, b) => a.time - b.time)[0];
      const rootModel = rootTurn?.models?.length === 1 ? rootTurn.models[0] : model;
      const rootEffort = rootTurn?.efforts?.length === 1 ? rootTurn.efforts[0] : effort;
      tAgg = {
        reference: rootTurnKey,
        session: sessionRef,
        time: firstMsg?.time ?? rootTurn?.started ?? req.time,
        preview: firstMsg?.preview || null,
        project: projName,
        model: rootModel,
        effort: rootEffort,
        steps: 0,
        tokens: 0,
        usd: 0,
        pricedSteps: 0,
        maxContextTokens: 0,
        drop5hPp: null,
        dropWeekPp: null,
      };
      turnAggs.set(rootTurnKey, tAgg);
    }
    tAgg.steps++;
    tAgg.tokens += totalTok;
    if (priced.available) {
      tAgg.usd += usd;
      tAgg.pricedSteps++;
    }
    if (ctxTokens > tAgg.maxContextTokens) tAgg.maxContextTokens = ctxTokens;

    // Per-chat aggregation (for Heavy Chats)
    if (sessionRef) {
      let cAgg = chatAggs.get(sessionRef);
      if (!cAgg) {
        cAgg = {
          reference: sessionRef,
          title: sessionTitles.get(sessionRef) || 'Chat local',
          project: projName,
          turns: new Set(),
          steps: 0,
          usd: 0,
          maxContextTokens: 0,
          drop5hSum: 0,
        };
        chatAggs.set(sessionRef, cAgg);
      }
      cAgg.turns.add(rootTurnKey);
      cAgg.steps++;
      cAgg.usd += usd;
      if (ctxTokens > cAgg.maxContextTokens) cAgg.maxContextTokens = ctxTokens;
    }

    // Track observed quota drops per root turn & per session
    const q = turnQuotaMap?.get(rootTurnKey);
    if (q) {
      if (!turnDrops5h.has(rootTurnKey)) {
        const d5 = pickQuotaDelta(q, 300, provider, tAgg.model);
        if (d5 !== null) {
          turnDrops5h.set(rootTurnKey, d5);
          tAgg.drop5hPp = d5;
          if (sessionRef) {
            sessionDrops5h.set(sessionRef, (sessionDrops5h.get(sessionRef) ?? 0) + d5);
            if (chatAggs.has(sessionRef)) chatAggs.get(sessionRef).drop5hSum += d5;
          }
        }
      }
      if (!turnDropsWeek.has(rootTurnKey)) {
        const dw = pickQuotaDelta(q, 10080, provider, tAgg.model);
        if (dw !== null) {
          turnDropsWeek.set(rootTurnKey, dw);
          tAgg.dropWeekPp = dw;
          if (sessionRef) sessionDropsWeek.set(sessionRef, (sessionDropsWeek.get(sessionRef) ?? 0) + dw);
        }
      }
    }

    // Project breakdown
    const pRow = byProject.get(projName) ?? { project: projName, requests: 0, tokens: 0, usd: 0 };
    pRow.requests++;
    pRow.tokens += totalTok;
    pRow.usd += usd;
    byProject.set(projName, pRow);

    // Timeline bucket
    const bKey = bucketMode === 'hour' ? localHourKey(req.time) : localDayKey(req.time);
    const bucket = seriesMap.get(bKey);
    if (bucket) {
      bucket.usd += usd;
      bucket.requests++;
      bucket.tokens += totalTok;
    }
  }

  const summary = summarizeRequests(filtered, provider);
  const apiCost = aggregateCosts(pricedList);
  const totalUsd = apiCost.usd ?? 0;
  const outTotal = summary.observedCounts.output_tokens ?? 0;
  const reasonTotal = summary.observedCounts.reasoning_output_tokens ?? 0;
  const reasoningPct = outTotal > 0 ? Number(((reasonTotal / outTotal) * 100).toFixed(1)) : null;
  const turnCount = turnIds.size;
  const sessionCount = sessionIds.size;
  const avgCostPerTurnUsd = turnCount > 0 && apiCost.usd !== null
    ? Number((apiCost.usd / turnCount).toFixed(4)) : null;

  const { models, byModelEffort } = buildModelEffortComparison(filtered, history, provider, turnQuotaMap, resolveTurnRoot, sameRequests);

  // 1. Top 5 costliest prompts in this period
  const topPrompts = [...turnAggs.values()]
    .sort((a, b) => b.usd - a.usd || b.steps - a.steps)
    .slice(0, 5)
    .map(t => ({
      reference: t.reference,
      session: t.session,
      at: new Date(t.time).toISOString(),
      preview: t.preview || 'Prompt sin vista previa',
      project: t.project,
      model: t.model,
      effort: t.effort,
      steps: t.steps,
      maxContextTokens: t.maxContextTokens,
      usd: t.pricedSteps > 0 ? Number(t.usd.toFixed(4)) : null,
      drop5hPp: t.drop5hPp,
      dropWeekPp: t.dropWeekPp,
    }));

  const blockBucketMs = 120_000;
  const resetBucketKey = (pool, resetsAt) => {
    const ms = Date.parse(resetsAt);
    return Number.isFinite(ms) ? `${pool}|${Math.round(ms / blockBucketMs)}` : null;
  };

  // Extract raw quota samples per (minutes) for real block peak tracking
  const samplesForWindow = minutes => {
    const list = [];
    if (!quotaSeries) return list;
    for (const [k, v] of quotaSeries.entries()) {
      if (Array.isArray(v)) {
        if (k === minutes) list.push(...v);
      } else if (v?.minutes === minutes && Array.isArray(v.samples)) {
        list.push(...v.samples);
      }
    }
    return list;
  };

  const rawBlocksByWindow = new Map();
  const quotaBlocks = [300, 10080].map(minutes => {
    const windowMs = minutes * 60_000;
    const blocks = new Map();
    const ensureBlock = (pool, resetsAtIso) => {
      const resetMs = Date.parse(resetsAtIso);
      if (!Number.isFinite(resetMs) || resetMs <= 86_400_000) return null;
      const startMs = resetMs - windowMs;
      if (resetMs <= since || startMs > until) return null;
      const key = `${pool}|${Math.round(resetMs / blockBucketMs)}`;
      let entry = blocks.get(key);
      if (!entry) {
        entry = {
          key,
          pool,
          minutes,
          startsAtMs: startMs,
          endsAtMs: resetMs,
          active: resetMs > until,
          peakUsedPct: null,
          attributedDropPp: 0,
          prompts: 0,
          chats: new Map(),
        };
        blocks.set(key, entry);
      } else if (resetMs > entry.endsAtMs) {
        entry.endsAtMs = resetMs;
        entry.startsAtMs = resetMs - windowMs;
        entry.active = resetMs > until;
      }
      return entry;
    };

    // 1. Seed real blocks ONLY from snapshots with usedPercent > 0.
    //    (When idle at 0%, Codex rolls resetsAt = now + 5h on every poll — creating phantom 0% blocks if included.)
    const latestByPool = new Map();
    for (const s of samplesForWindow(minutes)) {
      if (s.time <= since || s.time > until || !s.resetsAt || !Number.isFinite(s.usedPercent)) continue;
      const pool = s.pool ?? 'codex';
      const prevLatest = latestByPool.get(pool);
      if (!prevLatest || s.time >= prevLatest.time) latestByPool.set(pool, s);
      if (s.usedPercent <= 0) continue;
      const entry = ensureBlock(pool, s.resetsAt);
      if (!entry) continue;
      const used = Math.max(0, Math.min(100, s.usedPercent));
      if (entry.peakUsedPct === null || used > entry.peakUsedPct) entry.peakUsedPct = used;
    }

    // 2. Attribute isolated prompt drops to their exact real reset block and chat
    const metric = minutes === 300 ? 'drop5hPp' : 'dropWeekPp';
    for (const turn of turnAggs.values()) {
      if (turn.time <= since || turn.time > until || !(turn[metric] > 0) || !isQuestion(history.turns.get(turn.reference) ?? {})) continue;
      const impact = turnQuotaMap?.get(turn.reference)?.find(q => q.minutes === minutes && q.status === 'observed');
      if (!impact?.resetsAt) continue;
      const pool = impact.pool ?? 'codex';
      const entry = ensureBlock(pool, impact.resetsAt);
      if (!entry) continue;
      const drop = turn[metric];
      entry.attributedDropPp += drop;
      entry.prompts++;
      if (turn.session) {
        const title = sessionTitles.get(turn.session) || 'Chat local';
        const cRow = entry.chats.get(turn.session) ?? { title, drop: 0, prompts: 0 };
        cRow.drop += drop;
        cRow.prompts++;
        entry.chats.set(turn.session, cRow);
      }
    }

    // 3. Ensure AT MOST ONE current active block per pool (the one matching the latest live snapshot)
    for (const b of blocks.values()) b.active = false;
    for (const [pool, latest] of latestByPool.entries()) {
      const resetMs = Date.parse(latest.resetsAt);
      if (!Number.isFinite(resetMs) || resetMs <= until) continue;
      const latestKey = `${pool}|${Math.round(resetMs / blockBucketMs)}`;
      let entry = blocks.get(latestKey);
      if (!entry) {
        entry = ensureBlock(pool, latest.resetsAt);
        if (entry && entry.peakUsedPct === null) {
          entry.peakUsedPct = Math.max(0, Math.min(100, latest.usedPercent));
        }
      }
      if (entry) entry.active = true;
    }

    const activeOrUsed = [...blocks.values()]
      .filter(b => (b.peakUsedPct !== null && b.peakUsedPct > 0) || b.attributedDropPp > 0 || b.active)
      .sort((a, b) => a.startsAtMs - b.startsAtMs || a.pool.localeCompare(b.pool));
    rawBlocksByWindow.set(minutes, activeOrUsed);

    const ordered = activeOrUsed
      .slice(-24)
      .map(b => {
        const chatList = [...b.chats.values()]
          .sort((a, c) => c.drop - a.drop)
          .slice(0, 6)
          .map(c => ({ title: c.title, drop: Number(Math.min(100, c.drop).toFixed(2)), prompts: c.prompts }));
        const attributed = Number(Math.min(100, b.attributedDropPp).toFixed(2));
        const usedPct = b.peakUsedPct !== null ? Number(b.peakUsedPct.toFixed(2)) : attributed;
        return {
          pool: b.pool,
          minutes: b.minutes,
          startsAt: new Date(b.startsAtMs).toISOString(),
          endsAt: new Date(b.endsAtMs).toISOString(),
          active: b.active,
          usedPct,
          attributedDropPp: attributed,
          prompts: b.prompts,
          topChat: chatList[0]?.title ?? null,
          chats: chatList,
        };
      });

    return { minutes, blocks: ordered };
  });

  // Build progressive drill-down hierarchy: Weekly Block -> 5h Blocks -> Projects -> Chats -> Prompts
  const buildProjectTree = turnsInBlock => {
    const projMap = new Map();
    for (const item of turnsInBlock) {
      const pName = item.project || 'Sin proyecto';
      let pNode = projMap.get(pName);
      if (!pNode) {
        pNode = { project: pName, drop5h: 0, dropWeek: 0, prompts: 0, measured5h: 0, measuredWeek: 0, chats: new Map() };
        projMap.set(pName, pNode);
      }
      pNode.prompts++;
      if (item.drop5h !== null) { pNode.drop5h += item.drop5h; pNode.measured5h++; }
      if (item.dropWeek !== null) { pNode.dropWeek += item.dropWeek; pNode.measuredWeek++; }

      const chatKey = item.session || '__no_session__';
      let cNode = pNode.chats.get(chatKey);
      if (!cNode) {
        cNode = {
          session: item.session || null,
          title: item.chatTitle || 'Chat local',
          drop5h: 0,
          dropWeek: 0,
          prompts: 0,
          measured5h: 0,
          measuredWeek: 0,
          items: [],
        };
        pNode.chats.set(chatKey, cNode);
      }
      cNode.prompts++;
      if (item.drop5h !== null) { cNode.drop5h += item.drop5h; cNode.measured5h++; }
      if (item.dropWeek !== null) { cNode.dropWeek += item.dropWeek; cNode.measuredWeek++; }
      cNode.items.push({
        at: new Date(item.time).toISOString(),
        preview: item.preview ? item.preview.slice(0, 120) : 'Prompt sin vista previa',
        model: item.model,
        effort: item.effort,
        steps: item.steps,
        tokens: item.tokens,
        drop5h: item.drop5h !== null ? Number(item.drop5h.toFixed(2)) : null,
        dropWeek: item.dropWeek !== null ? Number(item.dropWeek.toFixed(2)) : null,
        status5h: item.status5h,
        statusWeek: item.statusWeek,
      });
    }

    return [...projMap.values()]
      .map(p => ({
        project: p.project,
        drop5h: p.measured5h > 0 ? Number(Math.min(100, p.drop5h).toFixed(2)) : null,
        dropWeek: p.measuredWeek > 0 ? Number(Math.min(100, p.dropWeek).toFixed(2)) : null,
        prompts: p.prompts,
        chats: [...p.chats.values()]
          .map(c => ({
            session: c.session,
            title: c.title,
            drop5h: c.measured5h > 0 ? Number(Math.min(100, c.drop5h).toFixed(2)) : null,
            dropWeek: c.measuredWeek > 0 ? Number(Math.min(100, c.dropWeek).toFixed(2)) : null,
            prompts: c.prompts,
            items: c.items
              .sort((a, b) => (b.drop5h ?? -1) - (a.drop5h ?? -1) || (b.dropWeek ?? -1) - (a.dropWeek ?? -1) || b.at.localeCompare(a.at))
              .slice(0, 35),
          }))
          .sort((a, b) => (b.drop5h ?? -1) - (a.drop5h ?? -1) || (b.dropWeek ?? -1) - (a.dropWeek ?? -1) || b.prompts - a.prompts),
      }))
      .sort((a, b) => (b.drop5h ?? -1) - (a.drop5h ?? -1) || (b.dropWeek ?? -1) - (a.dropWeek ?? -1) || b.prompts - a.prompts);
  };

  const hierarchyTurns = [];
  for (const turn of turnAggs.values()) {
    if (turn.time <= since || turn.time > until || !isQuestion(history.turns.get(turn.reference) ?? {})) continue;
    const impacts = turnQuotaMap?.get(turn.reference) ?? [];
    const imp5 = impacts.find(q => q.minutes === 300);
    const impW = impacts.find(q => q.minutes === 10080);
    const pool = imp5?.pool ?? impW?.pool ?? (provider === 'antigravity'
      ? (/claude|gpt/i.test(turn.model || '') ? 'claude_gpt' : 'gemini')
      : 'codex');
    hierarchyTurns.push({
      reference: turn.reference,
      session: turn.session,
      chatTitle: turn.session ? (sessionTitles.get(turn.session) || 'Chat local') : 'Chat local',
      project: turn.project || 'Sin proyecto',
      time: turn.time,
      preview: turn.preview,
      model: turn.model,
      effort: turn.effort,
      steps: turn.steps,
      tokens: turn.tokens,
      pool,
      drop5h: imp5?.status === 'observed' && Number.isFinite(imp5.deltaPp) ? imp5.deltaPp : null,
      dropWeek: impW?.status === 'observed' && Number.isFinite(impW.deltaPp) ? impW.deltaPp : null,
      status5h: imp5?.status ?? 'unavailable',
      statusWeek: impW?.status ?? 'unavailable',
      key5h: imp5?.resetsAt ? resetBucketKey(pool, imp5.resetsAt) : null,
      keyWeek: impW?.resetsAt ? resetBucketKey(pool, impW.resetsAt) : null,
    });
  }

  const weekNodes = (rawBlocksByWindow.get(10080) ?? []).map(w => ({
    key: w.key,
    pool: w.pool,
    startsAtMs: w.startsAtMs,
    endsAtMs: w.endsAtMs,
    active: w.active,
    hasOfficialWeek: true,
    usedPct: w.peakUsedPct !== null ? Number(w.peakUsedPct.toFixed(2)) : Number(Math.min(100, w.attributedDropPp).toFixed(2)),
    attributedWeekPp: Number(Math.min(100, w.attributedDropPp).toFixed(2)),
    blocks5h: [],
    directTurns: [],
  }));

  const findOrCreateWeek = (pool, tsMs, keyWeek) => {
    let match = keyWeek ? weekNodes.find(w => w.key === keyWeek) : null;
    if (!match) {
      // If overlapping weekly windows exist (e.g. mid-week reset/plan change), pick the latest started window covering tsMs
      const candidates = weekNodes
        .filter(w => w.pool === pool && tsMs >= w.startsAtMs - 60_000 && tsMs <= w.endsAtMs)
        .sort((a, b) => b.startsAtMs - a.startsAtMs);
      match = candidates[0] ?? null;
    }
    if (!match) {
      // Calendar-aligned fallback week (Monday 00:00 -> +7d) when weekly snapshot was unavailable
      const d = new Date(tsMs);
      const day = (d.getDay() + 6) % 7;
      d.setHours(0, 0, 0, 0);
      const startMs = d.getTime() - day * 86_400_000;
      const endMs = startMs + 7 * 86_400_000;
      const fallbackKey = `${pool}|cal|${startMs}`;
      match = weekNodes.find(w => w.key === fallbackKey);
      if (!match) {
        match = {
          key: fallbackKey,
          pool,
          startsAtMs: startMs,
          endsAtMs: endMs,
          active: endMs > until,
          hasOfficialWeek: false,
          usedPct: null,
          attributedWeekPp: 0,
          blocks5h: [],
          directTurns: [],
        };
        weekNodes.push(match);
      }
    }
    return match;
  };

  const assignedTurnRefs = new Set();
  const blocks5hRaw = (rawBlocksByWindow.get(300) ?? []).slice(-32);
  for (const b5 of blocks5hRaw) {
    const turnsHere = hierarchyTurns.filter(t =>
      t.pool === b5.pool && (t.key5h === b5.key || (!t.key5h && t.time > b5.startsAtMs && t.time <= b5.endsAtMs)));
    for (const t of turnsHere) assignedTurnRefs.add(t.reference);

    const projects = buildProjectTree(turnsHere);
    const weekDropInBlock = turnsHere.reduce((sum, t) => sum + (t.dropWeek ?? 0), 0);
    const hasWeekDrop = turnsHere.some(t => t.dropWeek !== null);
    const attributed5h = Number(Math.min(100, turnsHere.reduce((sum, t) => sum + (t.drop5h ?? 0), 0)).toFixed(2));
    const usedPct5h = b5.peakUsedPct !== null ? Number(b5.peakUsedPct.toFixed(2)) : attributed5h;

    const firstKeyWeek = turnsHere.find(t => t.keyWeek)?.keyWeek ?? null;
    const midMs = Math.min(until, (b5.startsAtMs + b5.endsAtMs) / 2);
    const parentWeek = findOrCreateWeek(b5.pool, midMs, firstKeyWeek);
    parentWeek.blocks5h.push({
      pool: b5.pool,
      startsAt: new Date(b5.startsAtMs).toISOString(),
      endsAt: new Date(b5.endsAtMs).toISOString(),
      active: b5.active,
      usedPct: usedPct5h,
      attributedDropPp: attributed5h,
      weekDropPp: hasWeekDrop ? Number(Math.min(100, weekDropInBlock).toFixed(2)) : null,
      prompts: turnsHere.length,
      projects,
    });
  }

  // Remaining turns without a 5h block (e.g. Codex weekly-only plan or weekly-only measured turns)
  const weeklyOnlyMode = blocks5hRaw.length === 0;
  for (const t of hierarchyTurns) {
    if (assignedTurnRefs.has(t.reference)) continue;
    if (!weeklyOnlyMode && t.dropWeek === null && t.drop5h === null) continue;
    const parentWeek = findOrCreateWeek(t.pool, t.time, t.keyWeek);
    parentWeek.directTurns.push(t);
  }

  const quotaHierarchy = weekNodes
    .filter(w => w.blocks5h.length > 0 || w.directTurns.length > 0 || (w.usedPct !== null && w.usedPct > 0) || w.active)
    .sort((a, b) => b.endsAtMs - a.endsAtMs || a.pool.localeCompare(b.pool))
    .slice(0, 8)
    .map(w => {
      const sortedBlocks = w.blocks5h.sort((a, b) => b.endsAt.localeCompare(a.endsAt));
      const directProjects = w.directTurns.length > 0 ? buildProjectTree(w.directTurns) : [];
      const totalPrompts = sortedBlocks.reduce((s, b) => s + b.prompts, 0) + w.directTurns.length;
      return {
        pool: w.pool,
        startsAt: new Date(w.startsAtMs).toISOString(),
        endsAt: new Date(w.endsAtMs).toISOString(),
        active: w.active,
        hasOfficialWeek: w.hasOfficialWeek,
        usedPct: w.usedPct,
        attributedWeekPp: w.attributedWeekPp,
        prompts: totalPrompts,
        blocks5h: sortedBlocks,
        directProjects,
      };
    });

  const quotaRankings = [300, 10080].map(minutes => {
    const metric = minutes === 300 ? 'drop5hPp' : 'dropWeekPp';
    const prompts = [];
    const chats = new Map();
    const timeline = new Map();
    for (const turn of turnAggs.values()) {
      if (turn.time <= since || turn.time > until || !(turn[metric] > 0) || !isQuestion(history.turns.get(turn.reference) ?? {})) continue;
      const impact = turnQuotaMap.get(turn.reference)?.find(q => q.minutes === minutes && q.status === 'observed');
      const pool = impact?.pool ?? 'codex';
      const at = new Date(turn.time).toISOString();
      const drop = turn[metric];
      prompts.push({
        title: turn.preview || 'Prompt sin vista previa',
        at,
        drop: Number(drop.toFixed(2)),
        pool,
        model: turn.model,
        project: turn.project || 'Sin proyecto',
        session: turn.session || null,
      });
      if (turn.session) {
        const key = JSON.stringify([pool, turn.session]);
        const row = chats.get(key) ?? {
          session: turn.session,
          project: turn.project || 'Sin proyecto',
          title: sessionTitles.get(turn.session) || 'Chat local',
          pool,
          at,
          prompts: 0,
          byBlock: new Map(),
        };
        const blkKey = impact?.resetsAt ? resetBucketKey(pool, impact.resetsAt) : localDayKey(turn.time);
        row.byBlock.set(blkKey, (row.byBlock.get(blkKey) ?? 0) + drop);
        row.prompts++;
        if (at > row.at) row.at = at;
        chats.set(key, row);
      }
      const day = localDayKey(turn.time);
      const key = JSON.stringify([pool, day]);
      const point = timeline.get(key) ?? { title: day, pool, drop: 0, at };
      point.drop += drop;
      timeline.set(key, point);
    }
    const chatRows = [...chats.values()].map(c => {
      const blockDrops = [...c.byBlock.values()].map(v => Math.min(100, v));
      const maxBlock = blockDrops.length > 0 ? Math.max(...blockDrops) : 0;
      const avgBlock = blockDrops.length > 0 ? blockDrops.reduce((a, b) => a + b, 0) / blockDrops.length : 0;
      return {
        session: c.session,
        project: c.project,
        title: c.title,
        pool: c.pool,
        at: c.at,
        drop: Number(maxBlock.toFixed(2)),
        maxBlockDrop: Number(maxBlock.toFixed(2)),
        avgBlockDrop: Number(avgBlock.toFixed(2)),
        blocks: blockDrops.length,
        prompts: c.prompts,
      };
    });
    const rank = rows => [...rows].sort((a, b) => b.drop - a.drop || b.at.localeCompare(a.at)).slice(0, 200);
    return { minutes, prompts: rank(prompts), chats: rank(chatRows),
      timeline: [...timeline.values()].sort((a, b) => b.title.localeCompare(a.title) || a.pool.localeCompare(b.pool)) };
  });

  // 2. Context-size impact buckets (<50k, 50-150k, 150-250k, >250k)
  const rawBuckets = CONTEXT_BUCKET_DEFS.map(def => ({
    ...def, prompts: 0, pricedPrompts: 0, usdSum: 0, stepsSum: 0, drop5hSum: 0, measured5h: 0,
  }));
  for (const t of turnAggs.values()) {
    const b = rawBuckets[contextBucketIndex(t.maxContextTokens)];
    b.prompts++;
    b.stepsSum += t.steps;
    if (t.pricedSteps > 0) {
      b.pricedPrompts++;
      b.usdSum += t.usd;
    }
    if (t.drop5hPp !== null) {
      b.measured5h++;
      b.drop5hSum += t.drop5hPp;
    }
  }
  const baseBucket = rawBuckets.find(b => b.pricedPrompts > 0 && b.usdSum > 0);
  const baseAvgUsd = baseBucket ? baseBucket.usdSum / baseBucket.pricedPrompts : null;
  const contextBuckets = rawBuckets.map(b => {
    const avgUsd = b.pricedPrompts > 0 ? b.usdSum / b.pricedPrompts : null;
    return {
      key: b.key,
      label: b.label,
      subtitle: b.subtitle,
      prompts: b.prompts,
      avgCostUsd: avgUsd !== null ? Number(avgUsd.toFixed(4)) : null,
      avgSteps: b.prompts > 0 ? Number((b.stepsSum / b.prompts).toFixed(1)) : null,
      avg5hDropPp: b.measured5h > 0 ? Number((b.drop5hSum / b.measured5h).toFixed(3)) : null,
      measured5h: b.measured5h,
      multiplier: avgUsd !== null && baseAvgUsd && baseAvgUsd > 0 ? Number((avgUsd / baseAvgUsd).toFixed(1)) : null,
    };
  });

  // 3. Direct Effort Comparison (Low vs Medium vs High vs XHigh)
  const effortMap = new Map();
  for (const t of turnAggs.values()) {
    const e = t.effort || 'unspecified';
    let row = effortMap.get(e);
    if (!row) {
      row = { effort: e, prompts: 0, pricedPrompts: 0, steps: 0, usdSum: 0, drop5hSum: 0, measured5h: 0 };
      effortMap.set(e, row);
    }
    row.prompts++;
    row.steps += t.steps;
    if (t.pricedSteps > 0) { row.pricedPrompts++; row.usdSum += t.usd; }
    if (t.drop5hPp !== null) { row.measured5h++; row.drop5hSum += t.drop5hPp; }
  }
  const effortRows = [...effortMap.values()].sort((a, b) =>
    (EFFORT_SORT_ORDER[a.effort] ?? 50) - (EFFORT_SORT_ORDER[b.effort] ?? 50));
  const lowestEffortBase = effortRows.find(r => r.effort !== 'unspecified' && r.pricedPrompts > 0 && r.usdSum > 0)
    ?? effortRows.find(r => r.pricedPrompts > 0 && r.usdSum > 0);
  const effortBaseAvg = lowestEffortBase ? lowestEffortBase.usdSum / lowestEffortBase.pricedPrompts : null;
  const byEffort = effortRows.map(r => {
    const avgUsd = r.pricedPrompts > 0 ? r.usdSum / r.pricedPrompts : null;
    return {
      effort: r.effort,
      prompts: r.prompts,
      steps: r.steps,
      avgStepsPerPrompt: r.prompts > 0 ? Number((r.steps / r.prompts).toFixed(1)) : null,
      usd: r.pricedPrompts > 0 ? Number(r.usdSum.toFixed(4)) : null,
      avgCostPerPromptUsd: avgUsd !== null ? Number(avgUsd.toFixed(4)) : null,
      avg5hDropPp: r.measured5h > 0 ? Number((r.drop5hSum / r.measured5h).toFixed(3)) : null,
      measured5h: r.measured5h,
      multiplier: avgUsd !== null && effortBaseAvg && effortBaseAvg > 0 ? Number((avgUsd / effortBaseAvg).toFixed(1)) : null,
    };
  });

  // 4. Heaviest Chats ranking
  const topChats = [...chatAggs.values()]
    .sort((a, b) => b.usd - a.usd || b.steps - a.steps)
    .slice(0, 6)
    .map(c => ({
      reference: c.reference,
      title: c.title,
      project: c.project,
      prompts: c.turns.size,
      steps: c.steps,
      usd: Number(c.usd.toFixed(4)),
      sharePct: totalUsd > 0 ? Number(((c.usd / totalUsd) * 100).toFixed(1)) : null,
      maxContextTokens: c.maxContextTokens,
      drop5hPp: c.drop5hSum > 0 ? Number(c.drop5hSum.toFixed(2)) : null,
    }));

  const projects = [...byProject.values()]
    .sort((a, b) => b.usd - a.usd || b.requests - a.requests)
    .slice(0, 6)
    .map(p => ({
      ...p,
      usd: Number(p.usd.toFixed(4)),
      sharePct: totalUsd > 0 ? Number(((p.usd / totalUsd) * 100).toFixed(1)) : null,
    }));

  const series = [...seriesMap.values()].map(b => ({
    ...b,
    usd: Number(b.usd.toFixed(4)),
  }));

  const avg = map => map.size > 0 ? Number(([...map.values()].reduce((a, b) => a + b, 0) / map.size).toFixed(3)) : null;

  // Empirical calibration: USD API equivalent per 1% of quota on the user's ACTUAL plan
  // Uses strictly isolated (`observed`) turns with positive drop and complete pricing.
  let cal5hUsd = 0, cal5hDrop = 0, cal5hCount = 0;
  let calWUsd = 0, calWDrop = 0, calWCount = 0;
  const activeDayKeys = new Set();
  for (const t of turnAggs.values()) {
    activeDayKeys.add(localDayKey(t.time));
    if (t.pricedSteps !== t.steps || t.usd <= 0) continue;
    const q = turnQuotaMap?.get(t.reference);
    if (!q) continue;
    const obs5 = pickQuotaDelta(q, 300, provider, t.model);
    if (obs5 !== null && obs5 > 0) { cal5hUsd += t.usd; cal5hDrop += obs5; cal5hCount++; }
    const obsW = pickQuotaDelta(q, 10080, provider, t.model);
    if (obsW !== null && obsW > 0) { calWUsd += t.usd; calWDrop += obsW; calWCount++; }
  }

  const avgChatBlock = minutes => {
    const entry = quotaBlocks.find(b => b.minutes === minutes);
    if (!entry) return { avg: null, count: 0 };
    const vals = [];
    for (const b of entry.blocks) {
      for (const c of b.chats) vals.push(c.drop);
    }
    return vals.length > 0
      ? { avg: Number((vals.reduce((a, b) => a + b, 0) / vals.length).toFixed(2)), count: vals.length }
      : { avg: null, count: 0 };
  };
  const chatBlk5h = avgChatBlock(300);
  const chatBlkW = avgChatBlock(10080);

  const activeDays = activeDayKeys.size;
  const quotaAverages = {
    avg5hPerTurnPp: avg(turnDrops5h),
    measured5hTurns: turnDrops5h.size,
    avgWeekPerTurnPp: avg(turnDropsWeek),
    measuredWeekTurns: turnDropsWeek.size,
    avg5hPerSessionPp: avg(sessionDrops5h),
    measured5hSessions: sessionDrops5h.size,
    avgWeekPerSessionPp: avg(sessionDropsWeek),
    measuredWeekSessions: sessionDropsWeek.size,
    avg5hPerChatBlockPp: chatBlk5h.avg,
    measured5hChatBlocks: chatBlk5h.count,
    avgWeekPerChatBlockPp: chatBlkW.avg,
    measuredWeekChatBlocks: chatBlkW.count,
    avgCostPerSessionUsd: sessionCount > 0 && apiCost.usd !== null ? Number((apiCost.usd / sessionCount).toFixed(4)) : null,
    avgStepsPerTurn: turnCount > 0 ? Number((summary.observedRequests / turnCount).toFixed(1)) : null,
    sessionCount,
    activeDays,
    avgUsdPerActiveDay: activeDays > 0 && apiCost.usd !== null ? Number((apiCost.usd / activeDays).toFixed(4)) : null,
    usdPer1Pct5h: cal5hCount > 0 && cal5hDrop >= 0.05 ? Number((cal5hUsd / cal5hDrop).toFixed(4)) : null,
    calibrated5hTurns: cal5hCount,
    usdPer1PctWeek: calWCount > 0 && calWDrop >= 0.05 ? Number((calWUsd / calWDrop).toFixed(4)) : null,
    calibratedWeekTurns: calWCount,
  };

  return {
    since: new Date(since).toISOString(),
    until: new Date(until).toISOString(),
    observedRequests: summary.observedRequests,
    observedTurns: turnCount,
    observedSessions: sessionCount,
    observedCounts: summary.observedCounts,
    tokensObserved: summary.tokensObserved,
    tokenSamples: summary.tokenSamples,
    apiCost,
    avgCostPerTurnUsd,
    reasoningPct,
    quotaAverages,
    byModel: models,
    byModelEffort,
    byEffort,
    byProject: projects,
    topPrompts,
    quotaRankings,
    quotaBlocks,
    quotaHierarchy,
    contextBuckets,
    topChats,
    series,
  };
}

export function analyticsSummary(history, until, provider = 'codex', live = [], quotaOptions = undefined) {
  const sameRequests = [...history.requests.values()].filter(row => row.scope === 'same' && row.time <= until);
  const projectNames = new Map();
  for (const p of history.projects ?? []) {
    if (p?.reference && p?.name) projectNames.set(p.reference, p.name);
  }
  const sessionProjects = new Map();
  const sessionTitles = new Map();
  for (const s of history.sessionCatalog ?? []) {
    if (s?.reference && s?.projectReference) sessionProjects.set(s.reference, s.projectReference);
    if (s?.reference && (s.nativeTitle || s.title)) sessionTitles.set(s.reference, s.nativeTitle || s.title);
  }

  // Group child/subagent turns with their parent prompt root so quota attribution & averages stay intact
  const familyRoots = new Map();
  for (const turn of history.turns.values()) {
    if (!isQuestion(turn) || !turn.family) continue;
    familyRoots.set(turn.family, familyRoots.has(turn.family) ? null : turn.key);
  }
  const resolveTurnRoot = turnKey => {
    const t = history.turns.get(turnKey);
    return (t?.family && !t.familyConflict && t.scope === 'same' && familyRoots.get(t.family)) || turnKey;
  };

  // Compute quota impact per active prompt group in the 30-day window so averages & model comparisons include real 5h/weekly drops
  const turnQuotaMap = new Map();
  const series = quotaObservations(history, live, until, quotaOptions);
  const hasAnyQuota = [...series.values()].some(v => (Array.isArray(v) ? v.length : v.samples.length) >= 2);
  if (hasAnyQuota) {
    const cutoff30d = until - 30 * 86_400_000;
    const groupedMembers = new Map();
    for (const turn of history.turns.values()) {
      if (turn.scope !== 'same') continue;
      const rootKey = resolveTurnRoot(turn.key);
      let set = groupedMembers.get(rootKey);
      if (!set) { set = new Set([rootKey]); groupedMembers.set(rootKey, set); }
      set.add(turn.key);
    }
    const requestsByRoot = new Map();
    for (const req of sameRequests) {
      const root = resolveTurnRoot(req.turn);
      if (!requestsByRoot.has(root)) requestsByRoot.set(root, []);
      requestsByRoot.get(root).push(req);
    }
    const seenRoots = new Set();
    for (const req of sameRequests) {
      if (req.time > cutoff30d) seenRoots.add(resolveTurnRoot(req.turn));
    }
    for (const rootKey of seenRoots) {
      const turn = history.turns.get(rootKey);
      if (!turn) continue;
      const members = groupedMembers.get(rootKey) ?? new Set([rootKey]);
      let firstReq = turn.first;
      let lastReq = turn.last;
      const ends = [];
      for (const mk of members) {
        const mt = history.turns.get(mk);
        if (!mt) continue;
        if (Number.isFinite(mt.first) && mt.first < firstReq) firstReq = mt.first;
        if (Number.isFinite(mt.last) && mt.last > lastReq) lastReq = mt.last;
        ends.push(mt.ended);
      }
      const sent = [...(turn.messages?.values() ?? [])].reduce((first, row) => Math.min(first, row.time), Infinity);
      const start = Number.isFinite(sent) ? sent : turn.started ?? firstReq;
      const knownEnd = ends.length > 0 && ends.every(e => Number.isFinite(e) && e <= until) ? Math.max(...ends) : null;
      const end = knownEnd ?? lastReq;
      if (!Number.isFinite(start) || !Number.isFinite(end)) continue;
      const q = interactionQuota(series, {
        reference: rootKey,
        pool: quotaPool(provider, requestsByRoot.get(rootKey) ?? [], history),
        members,
        startedAt: Number.isFinite(sent) ? new Date(sent).toISOString() : Number.isFinite(turn.started) ? new Date(turn.started).toISOString() : null,
        endedAt: knownEnd !== null ? new Date(knownEnd).toISOString() : null,
        firstRequest: firstReq,
        lastRequest: lastReq,
      }, history);
      turnQuotaMap.set(rootKey, q);
    }
  }

  return {
    catalog: pricingCatalogStatus(),
    promptQuota: hasAnyQuota ? promptQuotaProfile(series, history, until, provider) : [],
    periods: {
      '24h': buildPeriodAnalytics(sameRequests, history, until - 24 * 3_600_000, until, provider, 'hour', projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot, series),
      '7d': buildPeriodAnalytics(sameRequests, history, until - 7 * 86_400_000, until, provider, '7d', projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot, series),
      '30d': buildPeriodAnalytics(sameRequests, history, until - 30 * 86_400_000, until, provider, '30d', projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot, series),
    },
  };
}


function isQuestion(turn) {
  return turn.scope === 'same' && !turn.child && !turn.familyConflict && (turn.composer || turn.messages?.size);
}

function interactionGroups(history, since, until) {
  const candidateRoots = new Map();
  for (const turn of history.turns.values()) {
    if (!isQuestion(turn) || !turn.family) continue;
    candidateRoots.set(turn.family, candidateRoots.has(turn.family) ? null : turn.key);
  }

  const groups = new Map();
  function groupFor(key) {
    const turn = history.turns.get(key);
    const root = turn?.family && !turn.familyConflict && turn.scope === 'same'
      ? candidateRoots.get(turn.family) ?? key : key;
    if (!groups.has(root)) groups.set(root, { reference: root, requests: [], members: new Set([root]) });
    const group = groups.get(root);
    group.members.add(key);
    return group;
  }

  for (const turn of history.turns.values()) {
    const firstMessage = Math.min(...[...(turn.messages?.values() ?? [])].map(message => message.time));
    const active = Math.min(turn.started ?? Infinity, turn.first, firstMessage) <= until &&
      Math.max(turn.ended ?? -Infinity, turn.last, Number.isFinite(firstMessage) ? firstMessage : -Infinity) > since;
    if (turn.scope === 'same' && active) groupFor(turn.key);
  }
  for (const request of history.requests.values()) {
    if (request.scope !== 'same' || request.time <= since || request.time > until) continue;
    groupFor(request.turn).requests.push(request);
  }
  return [...groups.values()];
}

function promptQuotaProfile(series, history, until, provider) {
  const cutoff = until - 30 * 86_400_000;
  const pools = new Map();
  const codexPlan = series.get(300)?.findLast(sample => sample.source === 'app-server')?.plan
    ?? series.get(10080)?.findLast(sample => sample.source === 'app-server')?.plan;
  const groups = interactionGroups(history, cutoff, until).flatMap(({ reference, members, requests }) => {
    const turn = history.turns.get(reference);
    if (!turn || !isQuestion(turn) || !requests.length || (turn.messages?.size ?? 0) > 1) return [];
    const sent = [...(turn.messages?.values() ?? [])][0]?.time ?? turn.started;
    const ends = [...members].map(key => history.turns.get(key)?.ended);
    if (!Number.isFinite(sent) || sent < cutoff || !ends.every(end => Number.isFinite(end) && end <= until)) return [];
    const pool = quotaPool(provider, requests, history);
    if (!pool) return [];
    const end = Math.max(...ends);
    return [{ pool, reference, members, startedAt: new Date(sent).toISOString(), endedAt: new Date(end).toISOString(),
      lastRequest: Math.max(...requests.map(req => req.time)), end }];
  }).sort((a, b) => b.end - a.end);
  for (const turn of groups) {
    for (const impact of interactionQuota(series, turn, history)) {
      if ((impact.pool ?? 'codex') !== turn.pool || impact.status !== 'observed' || !Number.isFinite(impact.deltaPp)) continue;
      if (codexPlan && impact.plan !== codexPlan) continue;
      if (impact.fluctuated || Date.parse(turn.startedAt) - Date.parse(impact.before.at) > 60_000 ||
          Date.parse(impact.after.at) - turn.end > 60_000) continue;
      if (provider === 'antigravity' && (impact.before.source !== 'agy-cli' || impact.after.source !== 'agy-cli')) continue;
      const key = `${turn.pool}/${impact.minutes}`;
      const samples = pools.get(key) ?? { pool: turn.pool, minutes: impact.minutes, drops: [], nextStart: Infinity };
      const before = Date.parse(impact.before.at);
      if (samples.drops.length >= 60 || Date.parse(impact.after.at) > samples.nextStart) continue;
      samples.drops.push(impact.deltaPp);
      samples.nextStart = before;
      pools.set(key, samples);
    }
  }
  return [...pools.values()].map(({ pool, minutes, drops }) => {
    const quantile = (sorted, q) => {
      const index = (sorted.length - 1) * q;
      const low = Math.floor(index);
      return sorted[low] + (sorted[Math.ceil(index)] - sorted[low]) * (index - low);
    };
    const earlier = [];
    let checked = 0;
    let inside = 0;
    for (const drop of [...drops].reverse()) {
      if (earlier.length >= 8) {
        checked++;
        if (drop >= quantile(earlier, 0.25) && drop <= quantile(earlier, 0.75)) inside++;
      }
      earlier.push(drop);
      earlier.sort((a, b) => a - b);
    }
    return { pool, minutes, count: drops.length, typical: quantile(earlier, 0.5),
      low: quantile(earlier, 0.25), high: quantile(earlier, 0.75),
      ...(checked ? { validation: { inside, checked } } : {}) };

  });
}

function interactionCalls(reference, requests, history, provider, quotaTurn, series) {
  const actors = new Map();
  const poolOwners = new Map();
  const labels = new Map();
  const labelsByTurn = new Map();
  let allPoolsKnown = true;
  for (const request of requests) {
    const turn = history.turns.get(request.turn);
    const main = request.turn === reference;
    const key = main ? reference : turn?.agentReference ?? request.turn;
    if (!actors.has(key)) actors.set(key, {
      label: main ? 'Agente principal' : turn?.agentName ||
        (turn?.agentReference ? 'Subagente ' + (1 + [...actors.values()].filter(row => row.kind === 'subagent').length) : 'Ejecución vinculada'),
      kind: main ? 'main' : turn?.agentReference ? 'subagent' : 'related',
      requests: [], models: new Set(),
    });
    const actor = actors.get(key);
    actor.requests.push(request);
    actor.models.add(resolveReqModel(request, turn));
    labels.set(request, actor.label);
    labelsByTurn.set(request.turn, actor.label);
    const pool = provider === 'antigravity' ? antigravityRequestPool(request, turn) : 'codex';
    if (!pool) allPoolsKnown = false;
    if (!poolOwners.has(pool)) poolOwners.set(pool, new Set());
    poolOwners.get(pool).add(key);
  }
  const separatePools = allPoolsKnown && poolOwners.size > 1;
  const quota = separatePools
    ? [...poolOwners.keys()].flatMap(pool => interactionQuota(series, { ...quotaTurn, pool }, history))
    : interactionQuota(series, quotaTurn, history);
  const activity = [...actors].map(([key, actor]) => ({
    label: actor.label, kind: actor.kind, models: [...actor.models], calls: actor.requests.length,
    firstAt: new Date(actor.requests[0].time).toISOString(),
    lastAt: new Date(actor.requests.at(-1).time).toISOString(),
    tokens: summarizeRequests(actor.requests, provider),
    quota: separatePools && actors.size > 1 ? quota.filter(impact => {
      const owners = poolOwners.get(impact.pool);
      return owners?.size === 1 && owners.has(key) && impact.status === 'observed' && !impact.fluctuated;
    }) : [],
  }));
  const tools = [...quotaTurn.members].flatMap(key => [...(history.turns.get(key)?.tools?.values() ?? [])]
    .filter(tool => tool.time <= quotaTurn.until)
    .map(tool => ({ ...tool, actor: labelsByTurn.get(key) ?? (key === reference ? 'Agente principal' : 'Ejecución vinculada') })));
  tools.sort((a, b) => a.time - b.time);
  return { activity, labels, quota, observedTools: tools.length,
    tools: tools.slice(-50).map(tool => ({ name: tool.name, actor: tool.actor, at: new Date(tool.time).toISOString() })) };
}

export function interactionSummary(history, since, until, live = [], bySession = false, quotaOptions = undefined) {
  const provider = quotaOptions?.provider ?? (quotaOptions?.buckets ? 'antigravity' : 'codex');
  const series = quotaObservations(history, live, until, quotaOptions);
  const quotaTurns = [];
  const roots = new Map();
  const interactions = interactionGroups(history, bySession ? -Infinity : since, until).flatMap(({ reference, members, requests }) => {
    requests.sort((left, right) => left.time - right.time);
    const turn = history.turns.get(reference);
    const question = turn && isQuestion(turn);
    if (bySession && turn?.session !== history.selectedSession) return [];
    if (!question && requests.length === 0) return [];

    const messages = [...(turn?.messages?.values() ?? [])].filter(row => row.time <= until)
      .sort((left, right) => left.time - right.time);
    const started = turn?.started ?? messages[0]?.time ?? null;
    const sent = question ? messages[0]?.time ?? started : null;
    const memberEnds = [...members].map(key => history.turns.get(key)?.ended);
    const knownEnd = memberEnds.every(time => Number.isFinite(time) && time <= until)
      ? Math.max(...memberEnds) : null;
    const lastActivity = requests.at(-1)?.time ?? started ?? sent;
    const firstActivity = requests[0]?.time ?? started ?? sent;
    if (firstActivity === null) return [];
    const firstMain = requests.find(request => request.turn === reference);
    const confirmedMessages = messages.length || (question ? 1 : 0);
    const pricedAll = requests.map(request => {
      const reqTurn = history.turns.get(request.turn);
      const model = request.model
        ?? (reqTurn?.models?.length === 1 ? reqTurn.models[0] : null)
        ?? (turn?.models?.length === 1 ? turn.models[0] : null);
      return priceRequest(request.usage, model, { provider, at: request.time });
    });
    const apiCost = aggregateCosts(pricedAll);
    const recentSliceStart = Math.max(0, requests.length - 80);
    const quotaTurn = {
      reference, members, pool: quotaPool(provider, requests, history),
      startedAt: (sent ?? started) === null ? null : new Date(sent ?? started).toISOString(),
      endedAt: knownEnd === null ? null : new Date(knownEnd).toISOString(),
      firstRequest: firstActivity, lastRequest: lastActivity, until,
    };
    const calls = bySession ? interactionCalls(reference, requests, history, provider, quotaTurn, series) : null;
    const detail = {
      reference,
      kind: question ? 'question' : 'other',
      sentAt: sent === null ? null : new Date(sent).toISOString(),
      messageCount: confirmedMessages,
      messages: bySession && question ? messages.map(message => ({
        sentAt: new Date(message.time).toISOString(), preview: message.preview,
      })) : undefined,
      promptPreview: question ? messages[0]?.preview : undefined,
      firstRequestAt: requests.length ? new Date(firstActivity).toISOString() : null,
      lastRequestAt: new Date(lastActivity).toISOString(),
      startedAt: started !== null && started <= until ? new Date(started).toISOString() : null,
      endedAt: knownEnd === null ? null : new Date(knownEnd).toISOString(),
      status: knownEnd === null ? 'end-unobserved' : turn?.outcome,
      durationMs: knownEnd === null ? null : members.size > 1 && started !== null ? knownEnd - started : turn?.durationMs ?? null,
      configuredModels: turn?.models ?? [],
      reasoningEfforts: turn?.efforts ?? [],
      ...summarizeRequests(requests, provider),
      apiCost,
      additionalRequests: requests.length - Number(Boolean(firstMain)),
      childRequests: requests.filter(request => request.turn !== reference).length,
      ...(calls ? { activity: calls.activity,
        ...(provider === 'codex' ? { toolCalls: calls.tools, observedTools: calls.observedTools } : {}) } : {}),
      requests: requests.slice(recentSliceStart).map((request, idx) => {
        const priced = pricedAll[recentSliceStart + idx];
        return {
          at: new Date(request.time).toISOString(), usage: request.usage,
          ...(calls ? { actor: calls.labels.get(request),
            model: resolveReqModel(request, history.turns.get(request.turn)) } : {}),
          ...(priced?.available ? {
            costUsd: priced.usd,
            tier: priced.tier,
            contextTokens: priced.contextTokens,
          } : {}),
          ...(question ? { kind: request.turn !== reference ? 'related'
            : request === firstMain ? 'first' : 'followup' } : {}),
        };
      }),
    };
    if (bySession) {
      quotaTurns.push(quotaTurn);
      for (const member of members) roots.set(member, reference);
    }
    return [{ ...detail, quota: calls?.quota ?? interactionQuota(series, quotaTurn, history) }];
  });
  interactions.sort((left, right) => (right.sentAt ?? right.lastRequestAt).localeCompare(left.sentAt ?? left.lastRequestAt));
  const questions = interactions.filter(row => row.kind === 'question');
  const other = interactions.filter(row => row.kind === 'other');

  let sessionModelComparison;
  if (bySession && history.selectedSession) {
    const turnQuotaMap = new Map(interactions.map(t => [t.reference, t.quota]));
    const sessionRequests = [...history.requests.values()].filter(req => {
      if (req.scope !== 'same' || req.time > until) return false;
      const turn = history.turns.get(req.turn);
      return roots.has(req.turn) || turn?.session === history.selectedSession;
    });
    sessionModelComparison = buildModelEffortComparison(sessionRequests, history, provider, turnQuotaMap, key => roots.get(key) ?? key).byModelEffort;
  }

  return {
    observedTurns: interactions.length, observedQuestions: questions.length, observedOtherTurns: other.length,
    turns: bySession ? [...questions, ...other] : [...questions.slice(0, 50), ...other.slice(0, 50)],
    sessions: bySession ? sessionOptions(history, until) : undefined,
    projects: bySession ? history.projects : undefined,
    selectedSession: bySession ? history.selectedSession : undefined,
    sessionModelComparison,
    sessionQuotaHistory: bySession && history.selectedSession ? sessionQuotaHistory(series, quotaTurns, history, until) : undefined,
  };
}

function sessionOptions(history, until) {
  const titles = new Map();
  for (const turn of history.turns.values()) {
    if (!turn.session || !isQuestion(turn)) continue;
    for (const message of turn.messages?.values() ?? []) {
      if (message.preview && message.time <= until && message.time > (titles.get(turn.session)?.time ?? -Infinity))
        titles.set(turn.session, message);
    }
  }
  return history.sessionCatalog.map(session => ({
    ...session, title: session.nativeTitle ?? titles.get(session.reference)?.preview,
  }));
}
