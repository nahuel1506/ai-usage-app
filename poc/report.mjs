import {
  antigravityRequestPool, interactionQuota, quotaObservations, quotaWindowDates, quotaWindowHistory,
  sessionQuotaHistory, summarizeQuotaWindow,
} from './interaction-quota.mjs';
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

function buildPeriodAnalytics(sameRequests, history, since, until, provider, bucketMode, projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot, measuredWindows, windowPrompts) {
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

  const { quotaBlocks, quotaHierarchy } = quotaExplorer(measuredWindows, windowPrompts, since, until);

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

function quotaProjects(window, records, prompts) {
  const short = window.minutes === 300;
  const weekly = short ? window.weekly ?? [] : [{ ...window, records }];
  const weekRecords = weekly.map(part => new Map(part.records.map(row => [row.reference, row])));
  const projects = new Map();
  for (const record of records) {
    const prompt = prompts.get(record.reference);
    const project = projects.get(prompt.project) ?? new Map();
    projects.set(prompt.project, project);
    const chat = project.get(prompt.session) ?? { session: prompt.session, title: prompt.chatTitle, records: [] };
    project.set(prompt.session, chat);
    chat.records.push(record);
  }

  const totals = rows => {
    const shortTotal = short ? summarizeQuotaWindow(window.usedPct, rows) : null;
    const weekParts = weekly.map((part, i) => ({
      resetsAt: new Date(part.time).toISOString(),
      ...summarizeQuotaWindow(part.usedPct, rows.map(r => weekRecords[i].get(r.reference)).filter(Boolean)),
    })).filter(p => p.measured);
    const week = weekParts.length === 1 ? weekParts[0] : null;
    return {
      prompts: rows.length,
      drop5h: shortTotal?.deltaPp ?? null,
      exact5hPp: shortTotal?.exactPp ?? 0, partial5hPp: shortTotal?.partialPp ?? 0,
      dropWeek: week?.deltaPp ?? null,
      exactWeekPp: week?.exactPp ?? 0, partialWeekPp: week?.partialPp ?? 0,
      weekDrops: weekParts.map(p => ({ resetsAt: p.resetsAt, deltaPp: p.deltaPp })),
    };
  };
  const byDrop = (a, b) => (b.drop5h ?? -1) - (a.drop5h ?? -1) || (b.dropWeek ?? -1) - (a.dropWeek ?? -1);
  return [...projects].map(([project, chats]) => ({
    project, ...totals([...chats.values()].flatMap(c => c.records)),
    chats: [...chats.values()].map(({ session, title, records: rows }) => ({
      session, title, ...totals(rows),
      items: rows.map(row => {
        const prompt = prompts.get(row.reference);
        const weeks = weekRecords.map((m, i) => ({ impact: m.get(row.reference), period: weekly[i] }))
          .filter(({ impact }) => impact);
        const measuredWeeks = weeks.filter(({ impact }) => impact.deltaPp !== null);
        const week = measuredWeeks.length === 1 ? measuredWeeks[0].impact : weeks[0]?.impact;
        return {
          at: new Date(prompt.time).toISOString(),
          preview: prompt.preview || 'Prompt sin vista previa',
          model: prompt.model, effort: prompt.effort, steps: prompt.steps, tokens: prompt.tokens,
          drop5h: short ? row.deltaPp : null,
          dropWeek: measuredWeeks.length === 1 ? week.deltaPp : null,
          status5h: short ? row.status : 'unavailable', statusWeek: week?.status ?? 'unavailable',
          weekDrops: measuredWeeks.length > 1 ? measuredWeeks.map(({ impact, period }) => ({
            resetsAt: new Date(period.time).toISOString(), deltaPp: impact.deltaPp,
          })) : undefined,
        };
      }).sort((a, b) => byDrop(a, b) || b.at.localeCompare(a.at)),
    })).sort((a, b) => byDrop(a, b) || b.prompts - a.prompts),
  })).sort((a, b) => byDrop(a, b) || b.prompts - a.prompts);
}

function quotaExplorer(windows, prompts, since, until) {
  const relevant = windows.filter(w => w.end > since && w.start <= until && (w.usedPct > 0 || w.active));
  const questions = w => w.records.filter(r => prompts.has(r.reference));
  const report = (w, records) => {
    const total = summarizeQuotaWindow(w.usedPct, records);
    return { ...quotaWindowDates(w), ...total, attributedDropPp: total.deltaPp ?? 0, prompts: records.length };
  };
  const weeks = relevant.filter(w => w.minutes === 10080).map(w => {
    const records = questions(w);
    const weeklyProjects = quotaProjects(w, records, prompts);
    return {
      window: w, records, covered: new Set(),
      data: { ...report(w, records), hasOfficialWeek: true, weeklyProjects, blocks5h: [] },
    };
  });
  const usedRefs = new Set(weeks.flatMap(w => w.records.map(r => r.reference)));
  const fallbackFor = (pool, time) => {
    const date = new Date(time);
    date.setDate(date.getDate() - (date.getDay() + 6) % 7);
    date.setHours(0, 0, 0, 0);
    const start = date.getTime();
    const existing = weeks.find(w => w.window.pool === pool && !w.data.hasOfficialWeek && w.window.start === start);
    if (existing) return existing;
    date.setDate(date.getDate() + 7);
    const window = { pool, minutes: 10080, start, end: date.getTime(), time: date.getTime(), active: false, usedPct: 0 };
    const fallback = {
      window, records: [], covered: new Set(),
      data: { ...quotaWindowDates(window), hasOfficialWeek: false, usedPct: null, blocks5h: [] },
    };
    weeks.push(fallback);
    return fallback;
  };

  for (const w of relevant.filter(w => w.minutes === 300).slice(0, 32)) {
    const records = questions(w);
    const parent = weeks.find(week => week.data.hasOfficialWeek && week.window.pool === w.pool
      && week.window.start < w.end && week.window.end > w.start) ?? fallbackFor(w.pool, w.start);
    const projects = quotaProjects(w, records, prompts);
    parent.data.blocks5h.push({ ...report(w, records), projects });
    for (const record of records) {
      parent.covered.add(record.reference);
      usedRefs.add(record.reference);
    }
  }
  for (const prompt of prompts.values()) {
    if (usedRefs.has(prompt.reference) || prompt.time <= since || prompt.time > until) continue;
    const week = fallbackFor(prompt.pool ?? 'sin_grupo', prompt.time);
    week.records.push({ reference: prompt.reference, deltaPp: null, status: 'unavailable' });
  }

  const quotaHierarchy = weeks
    .sort((a, b) => Number(b.window.active) - Number(a.window.active) || b.window.start - a.window.start)
    .map(({ window, data, records, covered }) => ({
      ...data,
      prompts: data.hasOfficialWeek ? data.prompts : data.blocks5h.reduce((sum, b) => sum + b.prompts, records.length),
      directProjects: quotaProjects(window, records.filter(r => !covered.has(r.reference)), prompts),
    }));
  const quotaBlocks = [300, 10080].map(minutes => {
    const rows = minutes === 300
      ? quotaHierarchy.flatMap(w => w.blocks5h)
      : quotaHierarchy.filter(w => w.hasOfficialWeek);
    const blocks = rows.map(({ projects, weeklyProjects, directProjects, blocks5h, ...data }) => {
      const chats = (projects ?? weeklyProjects).flatMap(p => p.chats)
        .map(c => ({ title: c.title, drop: minutes === 300 ? c.drop5h : c.dropWeek, prompts: c.prompts }))
        .filter(c => c.drop > 0).sort((a, b) => b.drop - a.drop).slice(0, 6);
      return { ...data, topChat: chats[0]?.title ?? null, chats };
    }).sort((a, b) => a.startsAt.localeCompare(b.startsAt) || a.pool.localeCompare(b.pool));
    return { minutes, blocks };
  });
  return { quotaBlocks, quotaHierarchy };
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

  const series = quotaObservations(history, live, until, quotaOptions);
  const hasAnyQuota = [...series.values()].some(v => (Array.isArray(v) ? v.length : v.samples.length) >= 2);
  const groups = interactionGroups(history, -Infinity, until)
    .map(group => quotaGroup(group, history, provider, until)).filter(Boolean);
  const turnQuotaMap = new Map();
  const windowPrompts = new Map();
  const cutoff30d = until - 30 * 86_400_000;
  for (const { turn, requests, sent, messages, quotaTurn } of groups) {
    const { reference, session, question, firstRequest, lastRequest } = quotaTurn;
    if (hasAnyQuota && lastRequest > cutoff30d)
      turnQuotaMap.set(reference, interactionQuota(series, quotaTurn, history));
    if (!question) continue;
    const model = turn.models?.length === 1 ? turn.models[0] : resolveReqModel(requests[0] ?? {}, turn);
    const effort = turn.efforts?.length === 1 ? turn.efforts[0] : resolveReqEffort(requests[0] ?? {}, turn);
    windowPrompts.set(reference, {
      reference, session, time: sent ?? firstRequest, preview: messages[0]?.preview,
      chatTitle: sessionTitles.get(session) ?? 'Chat local',
      project: projectNames.get(sessionProjects.get(session)) ?? 'Sin proyecto',
      model, effort, steps: requests.length,
      tokens: requests.reduce((sum, req) => sum + (requestTokens(req.usage, provider) ?? 0), 0),
      pool: quotaTurn.pool,
    });
  }
  const measuredWindows = quotaWindowHistory(series, groups.map(group => group.quotaTurn), history, until);

  return {
    catalog: pricingCatalogStatus(),
    promptQuota: hasAnyQuota ? promptQuotaProfile(series, history, until, provider) : [],
    periods: {
      '24h': buildPeriodAnalytics(sameRequests, history, until - 24 * 3_600_000, until, provider, 'hour', projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot, measuredWindows, windowPrompts),
      '7d': buildPeriodAnalytics(sameRequests, history, until - 7 * 86_400_000, until, provider, '7d', projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot, measuredWindows, windowPrompts),
      '30d': buildPeriodAnalytics(sameRequests, history, until - 30 * 86_400_000, until, provider, '30d', projectNames, sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot, measuredWindows, windowPrompts),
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

function quotaGroup({ reference, members, requests }, history, provider, until) {
  const turn = history.turns.get(reference);
  const question = Boolean(turn && isQuestion(turn));
  if (!question && requests.length === 0) return null;
  requests.sort((left, right) => left.time - right.time);
  const messages = [...(turn?.messages?.values() ?? [])].filter(row => row.time <= until)
    .sort((left, right) => left.time - right.time);
  const started = turn?.started ?? messages[0]?.time ?? null;
  const sent = question ? messages[0]?.time ?? started : null;
  const memberEnds = [...members].map(key => history.turns.get(key)?.ended);
  const knownEnd = memberEnds.every(time => Number.isFinite(time) && time <= until) ? Math.max(...memberEnds) : null;
  const firstActivity = requests[0]?.time ?? started ?? sent;
  const lastActivity = requests.at(-1)?.time ?? started ?? sent;
  if (firstActivity === null) return null;
  const pools = provider === 'codex' ? ['codex']
    : requests.length > 0 ? [...new Set(requests.map(req => antigravityRequestPool(req, history.turns.get(req.turn))))]
    : [antigravityRequestPool({}, turn)];
  const quotaTurn = {
    reference, members, question, session: turn?.session ?? null,
    pool: pools.length === 1 ? pools[0] : null,
    pools: pools.includes(null) ? [] : pools,
    startedAt: (sent ?? started) === null ? null : new Date(sent ?? started).toISOString(),
    endedAt: knownEnd === null ? null : new Date(knownEnd).toISOString(),
    firstRequest: firstActivity, lastRequest: lastActivity, until,
  };
  return { turn, messages, started, sent, knownEnd, requests, quotaTurn };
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
  const roots = new Map();
  const groups = interactionGroups(history, bySession ? -Infinity : since, until)
    .map(group => quotaGroup(group, history, provider, until)).filter(Boolean);
  const interactions = groups.flatMap(({ turn, messages, started, sent, knownEnd, requests, quotaTurn }) => {
    const { reference, members, question, firstRequest: firstActivity, lastRequest: lastActivity } = quotaTurn;
    if (bySession && quotaTurn.session !== history.selectedSession) return [];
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
    sessionQuotaHistory: bySession && history.selectedSession
      ? sessionQuotaHistory(quotaWindowHistory(series, groups.map(group => group.quotaTurn), history, until), history.selectedSession)
      : undefined,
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
