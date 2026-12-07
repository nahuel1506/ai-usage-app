// Pure period cost, context-bucket, reasoning-effort, and model×effort analytics calculations.
// Isolated from providers and I/O; operates strictly on normalized history and quota maps.

import { aggregateCosts, isExclusiveInputProvider, priceRequest } from './pricing.mjs';
import {
  localDayKey,
  localDayLabel,
  localHourKey,
  localHourLabel,
  pickQuotaDelta,
  quotaExplorer,
  rankQuotaWindows,
} from './quota-explorer.mjs';

const CONTEXT_BUCKET_DEFS = [
  { key: 'lt50k', label: '< 50 k', subtitle: 'Chat nuevo' },
  { key: '50k_150k', label: '50k – 150k', subtitle: 'Chat medio' },
  { key: '150k_250k', label: '150k – 250k', subtitle: 'Chat largo' },
  { key: 'gt250k', label: '> 250 k', subtitle: 'Muy largo' },
];

const EFFORT_SORT_ORDER = {
  none: 0, minimal: 1, low: 2, medium: 3, high: 4, xhigh: 5, max: 6, ultra: 7, unspecified: 99,
};

export function requestTokens(usage, provider) {
  if (Number.isFinite(usage.total_tokens)) return usage.total_tokens;
  if (!Number.isFinite(usage.input_tokens) || !Number.isFinite(usage.output_tokens)) return null;
  return usage.input_tokens + usage.output_tokens +
    (isExclusiveInputProvider(provider) ? (usage.cached_input_tokens ?? 0) + (usage.cache_write_input_tokens ?? 0) : 0);
}

export function summarizeRequests(requests, provider = 'codex') {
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

export function resolveReqEffort(req, turn) {
  return req.effort ?? (turn?.efforts?.length === 1 ? turn.efforts[0] : null) ?? 'unspecified';
}

export function resolveReqModel(req, turn) {
  return req.model ?? (turn?.models?.length === 1 ? turn.models[0] : null) ?? 'Sin identificar';
}

export function isQuestion(turn) {
  return turn.scope === 'same' && !turn.child && !turn.familyConflict && (turn.composer || turn.messages?.size);
}

function getPricedRequest(req, model, provider, pricedCache) {
  let priced = pricedCache?.get(req);
  if (priced === undefined) {
    priced = priceRequest(req.usage, model === 'Sin identificar' ? null : model, { provider, at: req.time });
    pricedCache?.set(req, priced);
  }
  return priced;
}

export function modelEffortLabels(requests, history, resolveRoot) {
  const labels = new Map();
  for (const req of requests) {
    const turn = history.turns.get(req.turn);
    const model = resolveReqModel(req, turn);
    const effort = resolveReqEffort(req, turn);
    const root = resolveRoot(req.turn);
    const entry = labels.get(root) ?? { model, effort, firstMain: null };
    if (entry.model !== model) entry.model = null;
    if (entry.effort !== effort) entry.effort = null;
    if (req.turn === root && (entry.firstMain === null || req.time < entry.firstMain.time)) {
      entry.firstMain = { model, effort, time: req.time };
    }
    labels.set(root, entry);
  }
  return labels;
}

function createComparisonState() {
  const groups = new Map();
  const byModel = new Map();
  const prompts = new Map();

  function group(map, key, model, effort) {
    let item = map.get(key);
    if (!item) {
      item = {
        model, effort, requests: 0, turns: 0, tokens: 0, freshIn: 0, cacheRead: 0,
        outTok: 0, reasonTok: 0, usd: 0, saved: 0, pricedRequests: 0,
        promptSteps: 0, promptUsd: 0, pricedPrompts: 0,
        drop5hSum: 0, measured5h: 0, dropWeekSum: 0, measuredWeek: 0,
      };
      map.set(key, item);
    }
    return item;
  }
  const modelGroup = model => group(byModel, model, model);
  const effortGroup = (model, effort) => group(groups, `${model}||${effort}`, model, effort);

  function addItem(item, req, priced, tokens, freshIn, cacheRead, outTok, reasonTok) {
    item.requests++;
    item.tokens += tokens;
    item.freshIn += freshIn;
    item.cacheRead += cacheRead;
    item.outTok += outTok;
    item.reasonTok += reasonTok;
    if (priced.available) {
      item.usd += priced.usd;
      item.saved += priced.cacheSavingsUsd ?? 0;
      item.pricedRequests++;
    }
  }

  return {
    addEnriched(e) {
      addItem(modelGroup(e.model), e.req, e.priced, e.totalTok, e.compareFreshIn, e.reqCacheRead, e.outTok, e.reasonTok);
      addItem(effortGroup(e.model, e.effort), e.req, e.priced, e.totalTok, e.compareFreshIn, e.reqCacheRead, e.outTok, e.reasonTok);
      if (!e.isStrictRootQuestion) return;
      let prompt = prompts.get(e.rootTurnKey);
      if (!prompt) {
        prompt = { steps: 0, usd: 0, priced: false };
        prompts.set(e.rootTurnKey, prompt);
      }
      prompt.steps++;
      if (e.priced.available) {
        prompt.usd += e.usd;
        prompt.priced = true;
      }
    },
    finalize(history, provider, turnQuotaMap, labels) {
      function addPrompt(item, prompt, quota) {
        item.turns++;
        item.promptSteps += prompt.steps;
        if (prompt.priced) {
          item.promptUsd += prompt.usd;
          item.pricedPrompts++;
        }
        const drop5h = pickQuotaDelta(quota, 300, provider, item.model);
        const dropWeek = pickQuotaDelta(quota, 10080, provider, item.model);
        if (drop5h !== null) {
          item.drop5hSum += drop5h;
          item.measured5h++;
        }
        if (dropWeek !== null) {
          item.dropWeekSum += dropWeek;
          item.measuredWeek++;
        }
      }

      for (const [root, prompt] of prompts) {
        const turn = history.turns.get(root);
        const config = labels.get(root);
        const model = config.firstMain?.model ?? resolveReqModel({}, turn);
        const effort = config.firstMain?.effort ?? resolveReqEffort({}, turn);
        const quota = config.model === model && model !== 'Sin identificar' ? turnQuotaMap.get(root) : null;
        addPrompt(modelGroup(model), prompt, quota);
        addPrompt(effortGroup(model, effort), prompt, config.effort === effort ? quota : null);
      }

      const totalUsd = [...byModel.values()].reduce((sum, item) => sum + item.usd, 0);

      function finalizeRow(item, parentUsd) {
        const inputPool = item.freshIn + item.cacheRead;
        const usdVal = item.pricedRequests > 0 ? Number(item.usd.toFixed(4)) : null;
        return {
          model: item.model,
          ...(item.effort !== undefined ? { effort: item.effort } : {}),
          requests: item.requests,
          turns: item.turns,
          avgStepsPerTurn: item.turns > 0 ? Number((item.promptSteps / item.turns).toFixed(1)) : null,
          tokens: item.tokens,
          usd: usdVal,
          cacheSavingsUsd: item.pricedRequests > 0 ? Number(item.saved.toFixed(4)) : null,
          sharePct: parentUsd > 0 && usdVal !== null ? Number(((item.usd / parentUsd) * 100).toFixed(1)) : null,
          avgCostPerTurnUsd: item.pricedPrompts > 0 ? Number((item.promptUsd / item.turns).toFixed(4)) : null,
          cacheHitRatePct: inputPool > 0 ? Number(((item.cacheRead / inputPool) * 100).toFixed(1)) : null,
          reasoningPct: item.outTok > 0 ? Number(((item.reasonTok / item.outTok) * 100).toFixed(1)) : null,
          avg5hDropPp: item.measured5h > 0 ? Number((item.drop5hSum / item.measured5h).toFixed(3)) : null,
          measured5hTurns: item.measured5h,
          avgWeekDropPp: item.measuredWeek > 0 ? Number((item.dropWeekSum / item.measuredWeek).toFixed(3)) : null,
          measuredWeekTurns: item.measuredWeek,
        };
      }

      const sortByCost = (a, b) => b.usd - a.usd || b.requests - a.requests;
      const sortedGroups = [...groups.values()].sort(sortByCost);
      const byModelEffort = sortedGroups.map(item => finalizeRow(item, totalUsd));
      const models = [...byModel.values()].sort(sortByCost).slice(0, 10).map(item => ({
        ...finalizeRow(item, totalUsd),
        efforts: sortedGroups.filter(row => row.model === item.model).map(row => finalizeRow(row, item.usd)),
      }));
      return { models, byModelEffort };
    },
  };
}

export function buildModelEffortComparison(requests, history, provider, turnQuotaMap, resolveRoot, labels, pricedCache) {
  const state = createComparisonState();
  for (const req of requests) {
    const turn = history.turns.get(req.turn);
    const model = resolveReqModel(req, turn);
    const effort = resolveReqEffort(req, turn);
    const priced = getPricedRequest(req, model, provider, pricedCache);
    const totalTok = requestTokens(req.usage, provider) ?? 0;
    const rootTurnKey = resolveRoot(req.turn);
    state.addEnriched({
      req,
      model,
      effort,
      priced,
      usd: priced.available ? priced.usd : 0,
      totalTok,
      compareFreshIn: priced.available ? priced.freshInputTokens : (req.usage.input_tokens ?? 0),
      reqCacheRead: req.usage.cached_input_tokens ?? 0,
      outTok: req.usage.output_tokens ?? 0,
      reasonTok: req.usage.reasoning_output_tokens ?? 0,
      rootTurnKey,
      isStrictRootQuestion: isQuestion(history.turns.get(rootTurnKey) ?? {}),
    });
  }
  return state.finalize(history, provider, turnQuotaMap, labels);
}

function summarizeComparedPrompts(rows) {
  function average(dropField, countField) {
    let sum = 0, count = 0;
    for (const row of rows) {
      sum += (row[dropField] ?? 0) * row[countField];
      count += row[countField];
    }
    return [count > 0 ? Number((sum / count).toFixed(3)) : null, count];
  }
  const [avg5hPerTurnPp, measured5hTurns] = average('avg5hDropPp', 'measured5hTurns');
  const [avgWeekPerTurnPp, measuredWeekTurns] = average('avgWeekDropPp', 'measuredWeekTurns');
  return {
    observedQuestions: rows.reduce((sum, row) => sum + row.turns, 0),
    quotaAverages: { avg5hPerTurnPp, measured5hTurns, avgWeekPerTurnPp, measuredWeekTurns },
  };
}

function contextBucketIndex(maxCtx) {
  if (maxCtx < 50_000) return 0;
  if (maxCtx < 150_000) return 1;
  if (maxCtx < 250_000) return 2;
  return 3;
}

function createPeriodState(since, until, bucketMode) {
  const seriesMap = new Map();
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

  return {
    since,
    until,
    bucketMode,
    observedRequests: 0,
    observedCounts: {},
    tokensObserved: 0,
    tokenSamples: 0,
    turnIds: new Set(),
    sessionIds: new Set(),
    pricedList: [],
    byProject: new Map(),
    projectStates: new Map(),
    overallCompare: createComparisonState(),
    seriesMap,
    sessionDrops5h: new Map(),
    sessionDropsWeek: new Map(),
    turnDrops5h: new Map(),
    turnDropsWeek: new Map(),
    turnAggs: new Map(),
    chatAggs: new Map(),
  };
}

function resolveFirstMessageMeta(rootTurnKey, rootTurn, firstMsgCache) {
  let meta = firstMsgCache.get(rootTurnKey);
  if (meta !== undefined) return meta;
  let earliest = null;
  if (rootTurn?.messages) {
    for (const msg of rootTurn.messages.values()) {
      if (!earliest || msg.time < earliest.time) earliest = msg;
    }
  }
  meta = {
    time: earliest?.time ?? rootTurn?.started ?? null,
    preview: earliest?.preview || null,
  };
  firstMsgCache.set(rootTurnKey, meta);
  return meta;
}

function enrichRequestForAnalytics(
  req, history, provider, exclusiveInput, projectNames, sessionProjects,
  turnQuotaMap, resolveTurnRoot, pricedCache, firstMsgCache,
) {
  const rootTurnKey = resolveTurnRoot(req.turn);
  const turn = history.turns.get(req.turn);
  const exactRootTurn = history.turns.get(rootTurnKey);
  const rootTurn = exactRootTurn ?? turn;
  const sessionRef = rootTurn?.session || turn?.session || null;
  const model = resolveReqModel(req, turn);
  const effort = resolveReqEffort(req, turn);
  const priced = getPricedRequest(req, model, provider, pricedCache);
  const usd = priced.available ? priced.usd : 0;
  const reqRawIn = req.usage.input_tokens ?? 0;
  const reqCacheRead = req.usage.cached_input_tokens ?? 0;
  const ctxTokens = priced.available
    ? priced.contextTokens
    : reqRawIn + (exclusiveInput ? reqCacheRead + (req.usage.cache_write_input_tokens ?? 0) : 0);
  const rawTotal = requestTokens(req.usage, provider);
  const totalTok = rawTotal ?? 0;
  const knownProject = sessionProjects.get(sessionRef);
  const projRef = projectNames.has(knownProject) ? knownProject : '';
  const projName = projectNames.get(projRef) ?? 'Sin proyecto';
  const isRootQ = isQuestion(rootTurn ?? {});
  const isStrictRootQuestion = exactRootTurn === rootTurn ? isRootQ : isQuestion(exactRootTurn ?? {});
  const firstMsgMeta = resolveFirstMessageMeta(rootTurnKey, rootTurn, firstMsgCache);

  return {
    req,
    rootTurnKey,
    rootTurn,
    sessionRef,
    model,
    effort,
    priced,
    usd,
    ctxTokens,
    rawTotal,
    totalTok,
    projRef,
    projName,
    reqCacheRead,
    reqRawIn,
    turnFreshIn: exclusiveInput ? reqRawIn : Math.max(0, reqRawIn - reqCacheRead),
    compareFreshIn: priced.available ? priced.freshInputTokens : reqRawIn,
    outTok: req.usage.output_tokens ?? 0,
    reasonTok: req.usage.reasoning_output_tokens ?? 0,
    isRootQ,
    isStrictRootQuestion,
    quotaForTurn: isRootQ ? turnQuotaMap.get(rootTurnKey) : null,
    firstMsgTime: firstMsgMeta.time,
    firstMsgPreview: firstMsgMeta.preview,
  };
}

function ingestIntoPeriod(state, e, seriesKey, provider, sessionTitles) {
  state.observedRequests++;
  if (e.rawTotal !== null) {
    state.tokensObserved += e.rawTotal;
    state.tokenSamples++;
  }
  const usage = e.req.usage;
  for (const field in usage) {
    state.observedCounts[field] = (state.observedCounts[field] ?? 0) + usage[field];
  }

  state.turnIds.add(e.rootTurnKey);
  if (e.sessionRef) state.sessionIds.add(e.sessionRef);
  state.pricedList.push(e.priced);

  state.overallCompare.addEnriched(e);
  let projState = state.projectStates.get(e.projRef);
  if (!projState) {
    projState = { compare: createComparisonState(), sessions: new Set() };
    state.projectStates.set(e.projRef, projState);
  }
  projState.compare.addEnriched(e);
  if (e.sessionRef) projState.sessions.add(e.sessionRef);

  let tAgg = state.turnAggs.get(e.rootTurnKey);
  if (!tAgg) {
    const rootModel = e.rootTurn?.models?.length === 1 ? e.rootTurn.models[0] : e.model;
    const rootEffort = e.rootTurn?.efforts?.length === 1 ? e.rootTurn.efforts[0] : e.effort;
    tAgg = {
      reference: e.rootTurnKey, session: e.sessionRef,
      time: e.firstMsgTime ?? e.req.time,
      preview: e.firstMsgPreview, project: e.projName,
      model: rootModel, effort: rootEffort,
      steps: 0, tokens: 0, usd: 0, pricedSteps: 0,
      freshIn: 0, cacheRead: 0,
      maxContextTokens: 0, drop5hPp: null, dropWeekPp: null,
    };
    state.turnAggs.set(e.rootTurnKey, tAgg);
  }
  tAgg.steps++;
  tAgg.tokens += e.totalTok;
  tAgg.cacheRead += e.reqCacheRead;
  tAgg.freshIn += e.turnFreshIn;
  if (e.priced.available) {
    tAgg.usd += e.usd;
    tAgg.pricedSteps++;
  }
  if (e.ctxTokens > tAgg.maxContextTokens) tAgg.maxContextTokens = e.ctxTokens;

  if (e.sessionRef) {
    let cAgg = state.chatAggs.get(e.sessionRef);
    if (!cAgg) {
      cAgg = {
        reference: e.sessionRef, title: sessionTitles.get(e.sessionRef) || 'Chat local',
        project: e.projName, turns: new Set(), steps: 0, usd: 0, maxContextTokens: 0, drop5hSum: 0,
      };
      state.chatAggs.set(e.sessionRef, cAgg);
    }
    cAgg.turns.add(e.rootTurnKey);
    cAgg.steps++;
    cAgg.usd += e.usd;
    if (e.ctxTokens > cAgg.maxContextTokens) cAgg.maxContextTokens = e.ctxTokens;
  }

  if (e.quotaForTurn) {
    if (!state.turnDrops5h.has(e.rootTurnKey)) {
      const d5 = pickQuotaDelta(e.quotaForTurn, 300, provider, tAgg.model);
      if (d5 !== null) {
        state.turnDrops5h.set(e.rootTurnKey, d5);
        tAgg.drop5hPp = d5;
        if (e.sessionRef) {
          state.sessionDrops5h.set(e.sessionRef, (state.sessionDrops5h.get(e.sessionRef) ?? 0) + d5);
          const cAgg = state.chatAggs.get(e.sessionRef);
          if (cAgg) cAgg.drop5hSum += d5;
        }
      }
    }
    if (!state.turnDropsWeek.has(e.rootTurnKey)) {
      const dw = pickQuotaDelta(e.quotaForTurn, 10080, provider, tAgg.model);
      if (dw !== null) {
        state.turnDropsWeek.set(e.rootTurnKey, dw);
        tAgg.dropWeekPp = dw;
        if (e.sessionRef) state.sessionDropsWeek.set(e.sessionRef, (state.sessionDropsWeek.get(e.sessionRef) ?? 0) + dw);
      }
    }
  }

  let pRow = state.byProject.get(e.projName);
  if (!pRow) {
    pRow = { project: e.projName, requests: 0, tokens: 0, usd: 0 };
    state.byProject.set(e.projName, pRow);
  }
  pRow.requests++;
  pRow.tokens += e.totalTok;
  pRow.usd += e.usd;

  const bucket = state.seriesMap.get(seriesKey);
  if (bucket) {
    bucket.usd += e.usd;
    bucket.requests++;
    bucket.tokens += e.totalTok;
  }
}

function finalizePeriodState(
  state, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, desktopLean,
) {
  const { since, until, observedRequests, observedCounts, tokensObserved, tokenSamples } = state;
  const apiCost = aggregateCosts(state.pricedList);
  const totalUsd = apiCost.usd ?? 0;
  const outTotal = observedCounts.output_tokens ?? 0;
  const reasonTotal = observedCounts.reasoning_output_tokens ?? 0;
  const reasoningPct = outTotal > 0 ? Number(((reasonTotal / outTotal) * 100).toFixed(1)) : null;
  const turnCount = state.turnIds.size;
  const sessionCount = state.sessionIds.size;
  const avgCostPerTurnUsd = turnCount > 0 && apiCost.usd !== null
    ? Number((apiCost.usd / turnCount).toFixed(4)) : null;

  const { models, byModelEffort } = state.overallCompare.finalize(history, provider, turnQuotaMap, labels);
  const compared = summarizeComparedPrompts(byModelEffort);
  const byProjectModelEffort = Object.fromEntries([...state.projectStates].map(([reference, project]) => {
    const { byModelEffort: projRows } = project.compare.finalize(history, provider, turnQuotaMap, labels);
    return [reference, {
      byModelEffort: projRows,
      observedSessions: project.sessions.size,
      ...summarizeComparedPrompts(projRows),
    }];
  }));

  const topPrompts = desktopLean ? undefined : [...state.turnAggs.values()]
    .sort((a, b) => b.usd - a.usd || b.steps - a.steps)
    .slice(0, 5)
    .map(t => ({
      reference: t.reference, session: t.session, at: new Date(t.time).toISOString(),
      preview: t.preview || 'Prompt sin vista previa', project: t.project,
      model: t.model, effort: t.effort, steps: t.steps, maxContextTokens: t.maxContextTokens,
      usd: t.pricedSteps > 0 ? Number(t.usd.toFixed(4)) : null,
      drop5hPp: t.drop5hPp, dropWeekPp: t.dropWeekPp,
    }));

  const { quotaBlocks, quotaHierarchy } = quotaExplorer(measuredWindows, windowPrompts, since, until);
  const quotaRankings = desktopLean ? undefined : rankQuotaWindows(measuredWindows, windowPrompts, since, until);

  const rawBuckets = CONTEXT_BUCKET_DEFS.map(def => ({
    ...def, prompts: 0, pricedPrompts: 0, usdSum: 0, stepsSum: 0, drop5hSum: 0, measured5h: 0, dropWeekSum: 0, measuredWeek: 0,
  }));
  const effortMap = new Map();
  let cal5hUsd = 0, cal5hDrop = 0, cal5hCount = 0;
  let calWUsd = 0, calWDrop = 0, calWCount = 0;
  const activeDayKeys = new Set();
  const longCtxThreshold = provider === 'codex' ? 272_000 : 200_000;
  const cacheBustTurns = [];
  const longContextTurns = [];
  const toolLoopTurns = [];

  for (const t of state.turnAggs.values()) {
    // Context bucket
    const b = rawBuckets[contextBucketIndex(t.maxContextTokens)];
    b.prompts++;
    b.stepsSum += t.steps;
    if (t.pricedSteps > 0) { b.pricedPrompts++; b.usdSum += t.usd; }
    if (t.drop5hPp !== null) { b.measured5h++; b.drop5hSum += t.drop5hPp; }
    if (t.dropWeekPp !== null) { b.measuredWeek++; b.dropWeekSum += t.dropWeekPp; }

    // Effort bucket
    const e = t.effort || 'unspecified';
    let row = effortMap.get(e);
    if (!row) {
      row = { effort: e, prompts: 0, pricedPrompts: 0, steps: 0, usdSum: 0, drop5hSum: 0, measured5h: 0, dropWeekSum: 0, measuredWeek: 0 };
      effortMap.set(e, row);
    }
    row.prompts++;
    row.steps += t.steps;
    if (t.pricedSteps > 0) { row.pricedPrompts++; row.usdSum += t.usd; }
    if (t.drop5hPp !== null) { row.measured5h++; row.drop5hSum += t.drop5hPp; }
    if (t.dropWeekPp !== null) { row.measuredWeek++; row.dropWeekSum += t.dropWeekPp; }

    // Calibration & active days
    activeDayKeys.add(localDayKey(t.time));
    if (t.pricedSteps === t.steps && t.usd > 0) {
      const q = turnQuotaMap?.get(t.reference);
      if (q) {
        const obs5 = pickQuotaDelta(q, 300, provider, t.model);
        if (obs5 !== null && obs5 >= 0) { cal5hUsd += t.usd; cal5hDrop += obs5; cal5hCount++; }
        const obsW = pickQuotaDelta(q, 10080, provider, t.model);
        if (obsW !== null && obsW >= 0) { calWUsd += t.usd; calWDrop += obsW; calWCount++; }
      }
    }

    // Chat waste anomaly detection: cache-bust, long-context tier (>200k / >272k), and deep tool-loops (>15 steps)
    const inputPool = t.freshIn + t.cacheRead;
    if (t.steps >= 3 && inputPool >= 40_000 && (t.cacheRead / inputPool) < 0.5) cacheBustTurns.push(t);
    if (t.maxContextTokens > longCtxThreshold) longContextTurns.push(t);
    if (t.steps > 15) toolLoopTurns.push(t);
  }

  const baseBucket = rawBuckets.find(b => b.pricedPrompts > 0 && b.usdSum > 0);
  const baseAvgUsd = baseBucket ? baseBucket.usdSum / baseBucket.pricedPrompts : null;
  const contextBuckets = rawBuckets.map(b => {
    const avgUsd = b.pricedPrompts > 0 ? b.usdSum / b.pricedPrompts : null;
    return {
      key: b.key, label: b.label, subtitle: b.subtitle, prompts: b.prompts,
      avgCostUsd: avgUsd !== null ? Number(avgUsd.toFixed(4)) : null,
      avgSteps: b.prompts > 0 ? Number((b.stepsSum / b.prompts).toFixed(1)) : null,
      avg5hDropPp: b.measured5h > 0 ? Number((b.drop5hSum / b.measured5h).toFixed(3)) : null,
      measured5h: b.measured5h,
      avgWeekDropPp: b.measuredWeek > 0 ? Number((b.dropWeekSum / b.measuredWeek).toFixed(3)) : null,
      measuredWeek: b.measuredWeek,
      multiplier: avgUsd !== null && baseAvgUsd && baseAvgUsd > 0 ? Number((avgUsd / baseAvgUsd).toFixed(1)) : null,
    };
  });

  const effortRows = [...effortMap.values()].sort((a, b) =>
    (EFFORT_SORT_ORDER[a.effort] ?? 50) - (EFFORT_SORT_ORDER[b.effort] ?? 50));
  const lowestEffortBase = effortRows.find(r => r.effort !== 'unspecified' && r.pricedPrompts > 0 && r.usdSum > 0)
    ?? effortRows.find(r => r.pricedPrompts > 0 && r.usdSum > 0);
  const effortBaseAvg = lowestEffortBase ? lowestEffortBase.usdSum / lowestEffortBase.pricedPrompts : null;
  const byEffort = effortRows.map(r => {
    const avgUsd = r.pricedPrompts > 0 ? r.usdSum / r.pricedPrompts : null;
    return {
      effort: r.effort, prompts: r.prompts, steps: r.steps,
      avgStepsPerPrompt: r.prompts > 0 ? Number((r.steps / r.prompts).toFixed(1)) : null,
      usd: r.pricedPrompts > 0 ? Number(r.usdSum.toFixed(4)) : null,
      avgCostPerPromptUsd: avgUsd !== null ? Number(avgUsd.toFixed(4)) : null,
      avg5hDropPp: r.measured5h > 0 ? Number((r.drop5hSum / r.measured5h).toFixed(3)) : null,
      measured5h: r.measured5h,
      avgWeekDropPp: r.measuredWeek > 0 ? Number((r.dropWeekSum / r.measuredWeek).toFixed(3)) : null,
      measuredWeek: r.measuredWeek,
      multiplier: avgUsd !== null && effortBaseAvg && effortBaseAvg > 0 ? Number((avgUsd / effortBaseAvg).toFixed(1)) : null,
    };
  });

  const topChats = desktopLean ? undefined : [...state.chatAggs.values()]
    .sort((a, b) => b.usd - a.usd || b.steps - a.steps)
    .slice(0, 6)
    .map(c => ({
      reference: c.reference, title: c.title, project: c.project,
      prompts: c.turns.size, steps: c.steps, usd: Number(c.usd.toFixed(4)),
      sharePct: totalUsd > 0 ? Number(((c.usd / totalUsd) * 100).toFixed(1)) : null,
      maxContextTokens: c.maxContextTokens,
      drop5hPp: c.drop5hSum > 0 ? Number(c.drop5hSum.toFixed(2)) : null,
    }));

  const projects = desktopLean ? undefined : [...state.byProject.values()]
    .sort((a, b) => b.usd - a.usd || b.requests - a.requests)
    .slice(0, 6)
    .map(p => ({
      ...p, usd: Number(p.usd.toFixed(4)),
      sharePct: totalUsd > 0 ? Number(((p.usd / totalUsd) * 100).toFixed(1)) : null,
    }));

  const series = [...state.seriesMap.values()].map(b => ({ ...b, usd: Number(b.usd.toFixed(4)) }));
  const avg = map => map.size > 0 ? Number(([...map.values()].reduce((a, b) => a + b, 0) / map.size).toFixed(3)) : null;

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

  const minCalDrop = provider === 'codex' ? 1 : 0.05;
  const activeDays = activeDayKeys.size;
  const quotaAverages = {
    ...compared.quotaAverages,
    avg5hPerSessionPp: avg(state.sessionDrops5h),
    measured5hSessions: state.sessionDrops5h.size,
    avgWeekPerSessionPp: avg(state.sessionDropsWeek),
    measuredWeekSessions: state.sessionDropsWeek.size,
    avg5hPerChatBlockPp: chatBlk5h.avg,
    measured5hChatBlocks: chatBlk5h.count,
    avgWeekPerChatBlockPp: chatBlkW.avg,
    measuredWeekChatBlocks: chatBlkW.count,
    avgCostPerSessionUsd: sessionCount > 0 && apiCost.usd !== null ? Number((apiCost.usd / sessionCount).toFixed(4)) : null,
    avgStepsPerTurn: turnCount > 0 ? Number((observedRequests / turnCount).toFixed(1)) : null,
    sessionCount, activeDays,
    avgUsdPerActiveDay: activeDays > 0 && apiCost.usd !== null ? Number((apiCost.usd / activeDays).toFixed(4)) : null,
    usdPer1Pct5h: cal5hCount > 0 && cal5hDrop >= minCalDrop ? Number((cal5hUsd / cal5hDrop).toFixed(4)) : null,
    calibrated5hTurns: cal5hDrop >= minCalDrop ? cal5hCount : 0,
    usdPer1PctWeek: calWCount > 0 && calWDrop >= minCalDrop ? Number((calWUsd / calWDrop).toFixed(4)) : null,
    calibratedWeekTurns: calWDrop >= minCalDrop ? calWCount : 0,
  };

  function summarizeWaste(matches) {
    let usdSum = 0;
    let drop5hSum = 0;
    let measured5h = 0;
    for (const t of matches) {
      usdSum += t.usd;
      if (t.drop5hPp !== null) { drop5hSum += t.drop5hPp; measured5h++; }
    }
    const topExamples = [...matches]
      .sort((a, b) => b.usd - a.usd || b.steps - a.steps || b.maxContextTokens - a.maxContextTokens)
      .slice(0, 4)
      .map(t => {
        const pool = t.freshIn + t.cacheRead;
        return {
          session: t.session,
          title: (t.session && sessionTitles.get(t.session)) || t.preview || 'Chat local',
          project: t.project,
          model: t.model,
          steps: t.steps,
          maxContextTokens: t.maxContextTokens,
          cacheHitPct: pool > 0 ? Number(((t.cacheRead / pool) * 100).toFixed(1)) : null,
          usd: t.pricedSteps > 0 ? Number(t.usd.toFixed(4)) : null,
          drop5hPp: t.drop5hPp,
          dropWeekPp: t.dropWeekPp,
        };
      });
    return {
      count: matches.length,
      totalUsd: matches.length > 0 ? Number(usdSum.toFixed(4)) : 0,
      avg5hDropPp: measured5h > 0 ? Number((drop5hSum / measured5h).toFixed(3)) : null,
      measured5h,
      topExamples,
    };
  }
  const wasteSummary = {
    longContextThreshold: longCtxThreshold,
    cacheBust: summarizeWaste(cacheBustTurns),
    longContext: summarizeWaste(longContextTurns),
    toolLoop: summarizeWaste(toolLoopTurns),
  };

  return {
    since: new Date(since).toISOString(),
    until: new Date(until).toISOString(),
    observedRequests,
    observedTurns: turnCount,
    observedQuestions: compared.observedQuestions,
    observedSessions: sessionCount,
    observedCounts,
    tokensObserved,
    tokenSamples,
    apiCost, avgCostPerTurnUsd, reasoningPct, quotaAverages,
    ...(desktopLean ? {} : { byModel: models, byProject: projects, topPrompts, quotaRankings, topChats }),
    byModelEffort, byProjectModelEffort, byEffort,
    quotaBlocks, quotaHierarchy, contextBuckets, series, wasteSummary,
  };
}

export function buildPeriodAnalytics(
  sameRequests, history, since, until, provider, bucketMode, projectNames,
  sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot,
  measuredWindows, windowPrompts, labels, pricedCache, { desktopLean = false } = {},
) {
  const exclusiveInput = isExclusiveInputProvider(provider);
  const firstMsgCache = new Map();
  const state = createPeriodState(since, until, bucketMode);
  for (const req of sameRequests) {
    if (req.time <= since || req.time > until) continue;
    const e = enrichRequestForAnalytics(
      req, history, provider, exclusiveInput, projectNames, sessionProjects,
      turnQuotaMap, resolveTurnRoot, pricedCache, firstMsgCache,
    );
    const seriesKey = bucketMode === 'hour' ? localHourKey(req.time) : localDayKey(req.time);
    ingestIntoPeriod(state, e, seriesKey, provider, sessionTitles);
  }
  return finalizePeriodState(
    state, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, desktopLean,
  );
}

/**
 * Single-pass rollup for 24h, 7d, and 30d analytics periods.
 * Enriches each request within the 30-day window once and feeds all matching period accumulators simultaneously.
 */
export function buildPeriodRollups(
  sameRequests, history, until, provider, projectNames,
  sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot,
  measuredWindows, windowPrompts, labels, pricedCache, { desktopLean = false } = {},
) {
  const since24h = until - 24 * 3_600_000;
  const since7d = until - 7 * 86_400_000;
  const since30d = until - 30 * 86_400_000;
  const exclusiveInput = isExclusiveInputProvider(provider);
  const firstMsgCache = new Map();

  const state24h = createPeriodState(since24h, until, 'hour');
  const state7d = createPeriodState(since7d, until, '7d');
  const state30d = createPeriodState(since30d, until, '30d');

  for (const req of sameRequests) {
    if (req.time <= since30d || req.time > until) continue;
    const e = enrichRequestForAnalytics(
      req, history, provider, exclusiveInput, projectNames, sessionProjects,
      turnQuotaMap, resolveTurnRoot, pricedCache, firstMsgCache,
    );
    const dayKey = localDayKey(req.time);
    ingestIntoPeriod(state30d, e, dayKey, provider, sessionTitles);
    if (req.time > since7d) ingestIntoPeriod(state7d, e, dayKey, provider, sessionTitles);
    if (req.time > since24h) ingestIntoPeriod(state24h, e, localHourKey(req.time), provider, sessionTitles);
  }

  return {
    '24h': finalizePeriodState(state24h, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, desktopLean),
    '7d': finalizePeriodState(state7d, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, desktopLean),
    '30d': finalizePeriodState(state30d, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, desktopLean),
  };
}
