// Pure period cost, context-bucket, reasoning-effort, and model×effort analytics calculations.
// Isolated from providers and I/O; operates strictly on normalized history and quota maps.

import { aggregateCosts, normalizeTokens, priceRequest } from './pricing.mjs';
import {
  localDayKey,
  localDayLabel,
  localHourKey,
  localHourLabel,
  antigravityPool, pickQuotaDelta, pickQuotaObservation,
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
  return normalizeTokens(usage, provider).total;
}

function emptyComposition() {
  return { freshInput: 0, cacheRead: 0, cacheWrite: 0, output: 0, reasoning: 0, samples: 0 };
}

function addComposition(target, composition) {
  if (!composition) return;
  target.freshInput += composition.freshInput;
  target.cacheRead += composition.cacheRead;
  target.cacheWrite += composition.cacheWrite;
  target.output += composition.output;
  target.reasoning += composition.reasoning;
  target.samples++;
}

export function summarizeRequests(requests, provider = 'codex') {
  const observedCounts = {};
  const tokenComposition = emptyComposition();
  const fieldCoverage = {};
  let tokensObserved = 0;
  let tokenSamples = 0;
  let maxContextTokens = null;
  for (const { usage } of requests) {
    const { total, composition, observedContext } = normalizeTokens(usage, provider);
    addComposition(tokenComposition, composition);
    if (observedContext !== null) maxContextTokens = Math.max(maxContextTokens ?? 0, observedContext);
    if (total !== null) {
      tokensObserved += total;
      tokenSamples++;
    }
    for (const [field, value] of Object.entries(usage)) {
      if (!Number.isFinite(value)) continue;
      observedCounts[field] = (observedCounts[field] ?? 0) + value;
      fieldCoverage[field] = (fieldCoverage[field] ?? 0) + 1;
    }
  }
  return { observedRequests: requests.length, observedCounts, fieldCoverage, tokensObserved, tokenSamples,
    tokenComposition, maxContextTokens };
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

export function getPricedRequest(req, model, provider, pricedCache) {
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

function medianDrop(values) {
  if (values.length === 0) return null;
  const sorted = values.toSorted((a, b) => a - b);
  const mid = Math.floor(sorted.length / 2);
  return Number(((sorted[mid] + sorted[Math.floor((sorted.length - 1) / 2)]) / 2).toFixed(3));
}

function createComparisonState() {
  const groups = new Map();
  const byModel = new Map();
  const prompts = new Map();

  function group(map, key, model, effort) {
    let item = map.get(key);
    if (!item) {
      item = {
        model, effort, requests: 0, turns: 0, durationMs: 0, durationSamples: 0, tokens: 0, tokenSamples: 0, context: 0, cacheRead: 0,
        outTok: 0, reasonTok: 0, usd: 0, saved: 0, pricedRequests: 0,
        promptSteps: 0, promptUsd: 0, pricedPrompts: 0,
        drops5h: [], dropsWeek: [],
      };
      map.set(key, item);
    }
    return item;
  }
  const modelGroup = model => group(byModel, model, model);
  const effortGroup = (model, effort) => group(groups, `${model}||${effort}`, model, effort);

  function addItem(item, { priced, tokens }) {
    item.requests++;
    if (tokens.total !== null) {
      item.tokens += tokens.total;
      item.tokenSamples++;
    }
    if (tokens.composition) {
      item.context += tokens.context;
      item.cacheRead += tokens.cacheRead;
      item.outTok += tokens.output;
      item.reasonTok += tokens.reasoning;
    }
    if (priced.available) {
      item.usd += priced.usd;
      item.saved += priced.cacheSavingsUsd ?? 0;
      item.pricedRequests++;
    }
  }

  return {
    addEnriched(e) {
      addItem(modelGroup(e.model), e);
      addItem(effortGroup(e.model, e.effort), e);
      if (!e.isStrictRootQuestion) return;
      const key = e.pool === undefined ? e.rootTurnKey : `${e.rootTurnKey}\0${e.pool}`;
      let prompt = prompts.get(key);
      if (!prompt) {
        prompt = { root: e.rootTurnKey, pool: e.pool, first: e, steps: 0, usd: 0, priced: false, session: e.sessionRef };
        prompts.set(key, prompt);
      }
      if (e.req.time < prompt.first.req.time) prompt.first = e;
      prompt.steps++;
      if (e.priced.available) {
        prompt.usd += e.usd;
        prompt.priced = true;
      }
    },
    finalize(history, provider, turnQuotaMap, labels, fullDetails = true) {
      function addPrompt(item, prompt, quota) {
        item.turns++;
        if (prompt.durationMs != null) {
          item.durationMs += prompt.durationMs;
          item.durationSamples++;
        }
        item.promptSteps += prompt.steps;
        if (prompt.priced) {
          item.promptUsd += prompt.usd;
          item.pricedPrompts++;
        }
        const drop5h = pickQuotaDelta(quota, 300, provider, item.model);
        const dropWeek = pickQuotaDelta(quota, 10080, provider, item.model);
        if (drop5h !== null) item.drops5h.push(drop5h);
        if (dropWeek !== null) item.dropsWeek.push(dropWeek);
      }

      const sessionsByPool = new Map();
      for (const prompt of prompts.values()) {
        const { root } = prompt;
        const turn = history.turns.get(root);
        const config = labels.get(root);
        const main = provider === 'antigravity' && (!config.firstMain || antigravityPool(config.firstMain.model) !== prompt.pool)
          ? prompt.first : config.firstMain;
        const model = main?.model ?? resolveReqModel({}, turn);
        const effort = main?.effort ?? resolveReqEffort({}, turn);
        const quota = config.model === model && model !== 'Sin identificar' ? turnQuotaMap.get(root) : null;
        if (Number.isFinite(turn?.started) && Number.isFinite(turn?.ended) && turn.ended >= turn.started)
          prompt.durationMs = turn.ended - turn.started;
        if (fullDetails && provider === 'antigravity' && prompt.session) {
          const pool = antigravityPool(model);
          if (!sessionsByPool.has(pool)) sessionsByPool.set(pool, new Set());
          sessionsByPool.get(pool).add(prompt.session);
        }
        addPrompt(modelGroup(model), prompt, quota);
        addPrompt(effortGroup(model, effort), prompt, config.effort === effort ? quota : null);
      }

      const totalUsd = [...byModel.values()].reduce((sum, item) => sum + item.usd, 0);

      function finalizeRow(item, parentUsd) {
        const usdVal = item.pricedRequests > 0 ? Number(item.usd.toFixed(4)) : null;
        return {
          model: item.model,
          ...(provider === 'antigravity' ? { pool: antigravityPool(item.model) } : {}),
          ...(item.effort !== undefined ? { effort: item.effort } : {}),
          requests: item.requests,
          turns: item.turns,
          avgStepsPerTurn: item.turns > 0 ? Number((item.promptSteps / item.turns).toFixed(1)) : null,
          tokens: item.tokenSamples ? item.tokens : null,
          tokenSamples: item.tokenSamples,
          avgDurationMs: item.durationSamples ? Math.round(item.durationMs / item.durationSamples) : null,
          durationSamples: item.durationSamples,
          usd: usdVal,
          cacheSavingsUsd: item.pricedRequests > 0 ? Number(item.saved.toFixed(4)) : null,
          sharePct: parentUsd > 0 && usdVal !== null ? Number(((item.usd / parentUsd) * 100).toFixed(1)) : null,
          avgCostPerTurnUsd: item.pricedPrompts > 0 ? Number((item.promptUsd / item.pricedPrompts).toFixed(4)) : null,
          cacheHitRatePct: item.context > 0 ? Number(((item.cacheRead / item.context) * 100).toFixed(1)) : null,
          reasoningPct: item.outTok > 0 ? Number(((item.reasonTok / item.outTok) * 100).toFixed(1)) : null,
          avg5hDropPp: averageDrop(item.drops5h),
          median5hDropPp: medianDrop(item.drops5h),
          measured5hTurns: item.drops5h.length,
          avgWeekDropPp: averageDrop(item.dropsWeek),
          medianWeekDropPp: medianDrop(item.dropsWeek),
          measuredWeekTurns: item.dropsWeek.length,
        };
      }

      const sortByCost = (a, b) => b.usd - a.usd || b.requests - a.requests;
      const sortedGroups = [...groups.values()].sort(sortByCost);
      const byModelEffort = sortedGroups.map(item => finalizeRow(item, totalUsd));
      if (!fullDetails) {
        const observedQuestions = provider === 'antigravity'
          ? new Set([...prompts.values()].map(prompt => prompt.root)).size : prompts.size;
        return { byModelEffort, observedQuestions };
      }
      const models = [...byModel.values()].sort(sortByCost).slice(0, 10).map(item => ({
        ...finalizeRow(item, totalUsd),
        efforts: sortedGroups.filter(row => row.model === item.model).map(row => finalizeRow(row, item.usd)),
      }));
      const byPool = provider === 'antigravity' ? Object.fromEntries(['gemini', 'claude_gpt'].map(pool => {
        const rows = byModelEffort.filter(row => row.pool === pool);
        return [pool, { byModelEffort: rows, observedSessions: sessionsByPool.get(pool)?.size ?? 0,
          ...summarizeComparedPrompts(sortedGroups.filter(item => antigravityPool(item.model) === pool)) }];
      })) : undefined;
      const compared = summarizeComparedPrompts(sortedGroups);
      if (byPool) {
        compared.observedQuestions = new Set([...prompts.values()].map(prompt => prompt.root)).size;
        if (Object.values(byPool).filter(data => data.byModelEffort.length).length > 1)
          compared.quotaAverages = summarizeComparedPrompts([]).quotaAverages;
      }
      return { models, byModelEffort, byPool, compared };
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
    const tokens = normalizeTokens(req.usage, provider);
    const rootTurnKey = resolveRoot(req.turn);
    state.addEnriched({
      req,
      model,
      pool: provider === 'antigravity' ? antigravityPool(model) : undefined,
      effort,
      priced,
      usd: priced.available ? priced.usd : 0,
      tokens,
      rootTurnKey,
      isStrictRootQuestion: isQuestion(history.turns.get(rootTurnKey) ?? {}),
    });
  }
  return state.finalize(history, provider, turnQuotaMap, labels);
}

function averageDrop(values) {
  return values.length ? Number((values.reduce((sum, x) => sum + x, 0) / values.length).toFixed(3)) : null;
}

// Pool the underlying isolated turns. Medians of group medians would give
// equal weight to a rare configuration and the most frequently used model.
function summarizeComparedPrompts(rows) {
  const short = rows.flatMap(row => row.drops5h);
  const weekly = rows.flatMap(row => row.dropsWeek);
  return {
    observedQuestions: rows.reduce((sum, row) => sum + row.turns, 0),
    quotaAverages: {
      avg5hPerTurnPp: averageDrop(short), median5hPerTurnPp: medianDrop(short), measured5hTurns: short.length,
      avgWeekPerTurnPp: averageDrop(weekly), medianWeekPerTurnPp: medianDrop(weekly), measuredWeekTurns: weekly.length,
    },
  };
}

function contextBucketIndex(maxCtx) {
  if (maxCtx < 50_000) return 0;
  if (maxCtx < 150_000) return 1;
  if (maxCtx < 250_000) return 2;
  return 3;
}

function newTotals() {
  return { tokenComposition: emptyComposition(), tokenSamples: 0, tokensObserved: 0,
    pricedList: [], seriesMap: new Map(), activeDays: new Set(), pools: new Map() };
}

function createPeriodState(since, until, bucketMode, { desktopLean = false, sessionOnly = false } = {}) {
  const seriesMap = new Map();
  if (!desktopLean && bucketMode === 'hour') {
    const endHour = Math.floor(until / 3_600_000) * 3_600_000;
    for (let i = 23; i >= 0; i--) {
      const ts = endHour - i * 3_600_000;
      const key = localHourKey(ts);
      seriesMap.set(key, { key, label: localHourLabel(ts), usd: 0, requests: 0, tokens: 0 });
    }
  } else if (!desktopLean) {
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
    ...newTotals(),
    since,
    until,
    bucketMode,
    observedRequests: 0,
    observedCounts: {},
    turnIds: new Set(),
    sessionIds: new Set(),
    desktopLean,
    byProject: desktopLean ? null : new Map(),
    projectStates: desktopLean || sessionOnly ? null : new Map(),
    overallCompare: !desktopLean || bucketMode === '30d' ? createComparisonState() : null,
    seriesMap,
    sessionDrops5h: desktopLean ? null : new Map(),
    sessionDropsWeek: desktopLean ? null : new Map(),
    turnAggs: new Map(),
    chatAggs: desktopLean ? null : new Map(),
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
  req, history, provider, projectNames, sessionProjects,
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
  const tokens = normalizeTokens(req.usage, provider);
  const knownProject = sessionProjects.get(sessionRef);
  const projRef = projectNames.has(knownProject) ? knownProject : '';
  const projName = projectNames.get(projRef) ?? 'Sin proyecto';
  const isRootQ = isQuestion(rootTurn ?? {});
  const isStrictRootQuestion = exactRootTurn === rootTurn ? isRootQ : isQuestion(exactRootTurn ?? {});
  const firstMsgMeta = firstMsgCache && resolveFirstMessageMeta(rootTurnKey, rootTurn, firstMsgCache);

  return {
    req,
    rootTurnKey,
    rootTurn,
    sessionRef,
    model,
    pool: provider === 'antigravity' ? antigravityPool(model) : undefined,
    effort,
    priced,
    usd,
    tokens,
    ctxTokens: tokens.context,
    totalTok: tokens.total ?? 0,
    projRef,
    projName,
    isRootQ,
    isStrictRootQuestion,
    quotaForTurn: isRootQ ? turnQuotaMap.get(rootTurnKey) : null,
    firstMsgTime: firstMsgMeta?.time,
    firstMsgPreview: firstMsgMeta?.preview,
  };
}

function recordSessionDrop(sessions, session, observation) {
  if (!sessions || !observation || !session) return;
  const windowId = observation.windowId ?? observation.resetsAt;
  const previous = sessions.get(session);
  if (previous === undefined) {
    sessions.set(session, { windowId, drop: observation.deltaPp });
  } else if (previous && windowId && previous.windowId === windowId) {
    previous.drop += observation.deltaPp;
  } else {
    // A session spanning independent allowances has no single cumulative percentage.
    sessions.set(session, null);
  }
}

function addToTotals(state, e, seriesKey) {
  addComposition(state.tokenComposition, e.tokens.composition);
  if (e.tokens.total !== null) {
    state.tokensObserved += e.tokens.total;
    state.tokenSamples++;
  }
  state.pricedList.push(e.priced);
  state.activeDays.add(seriesKey.slice(0, 10));
  // A rolling period can include an extra partial hour/day at its leading
  // edge. Retain those calls in the chart as well as in the headline total.
  let bucket = state.seriesMap.get(seriesKey);
  if (!bucket) {
    const label = seriesKey.includes('T') ? localHourLabel(e.req.time) : localDayLabel(e.req.time);
    bucket = { key: seriesKey, label, usd: 0, requests: 0, tokens: 0 };
    state.seriesMap.set(seriesKey, bucket);
  }
  bucket.usd += e.usd;
  bucket.requests++;
  bucket.tokens += e.totalTok;
}

function ingestScope(scope, e, seriesKey) {
  scope.overallCompare.addEnriched(e);
  addToTotals(scope, e, seriesKey);
  if (e.pool) {
    if (!scope.pools.has(e.pool)) scope.pools.set(e.pool, newTotals());
    addToTotals(scope.pools.get(e.pool), e, seriesKey);
  }
}

function ingestIntoPeriod(state, e, seriesKey, provider, sessionTitles) {
  state.observedRequests++;
  state.turnIds.add(e.rootTurnKey);
  if (state.overallCompare && e.sessionRef) state.sessionIds.add(e.sessionRef);
  if (state.desktopLean) {
    if (state.overallCompare) {
      state.overallCompare.addEnriched(e);
      addComposition(state.tokenComposition, e.tokens.composition);
      state.pricedList.push(e.priced);
    }
  } else {
    const usage = e.req.usage;
    for (const field in usage) {
      if (!Number.isFinite(usage[field])) continue;
      state.observedCounts[field] = (state.observedCounts[field] ?? 0) + usage[field];
    }
    ingestScope(state, e, seriesKey);
  }
  if (state.projectStates) {
    let project = state.projectStates.get(e.projRef);
    if (!project) {
      project = { ...newTotals(), overallCompare: createComparisonState() };
      state.projectStates.set(e.projRef, project);
    }
    ingestScope(project, e, seriesKey);
  }

  const turnKey = e.pool === undefined ? e.rootTurnKey : `${e.rootTurnKey}\0${e.pool}`;
  let tAgg = state.turnAggs.get(turnKey);
  if (!tAgg) {
    const rootModel = provider !== 'antigravity' && e.rootTurn?.models?.length === 1 ? e.rootTurn.models[0] : e.model;
    const rootEffort = provider !== 'antigravity' && e.rootTurn?.efforts?.length === 1 ? e.rootTurn.efforts[0] : e.effort;
    tAgg = {
      reference: e.rootTurnKey, session: e.sessionRef, pool: e.pool,
      time: e.firstMsgTime ?? e.req.time,
      preview: e.firstMsgPreview, project: e.projName, projectReference: e.projRef,
      model: rootModel, effort: rootEffort,
      steps: 0, tokens: 0, usd: 0, pricedSteps: 0,
      context: 0, cacheRead: 0,
      maxContextTokens: 0,
    };
    const short = pickQuotaObservation(e.quotaForTurn, 300, provider, tAgg.model);
    const weekly = pickQuotaObservation(e.quotaForTurn, 10080, provider, tAgg.model);
    tAgg.drop5hPp = short?.deltaPp ?? null;
    tAgg.dropWeekPp = weekly?.deltaPp ?? null;
    recordSessionDrop(state.sessionDrops5h, e.sessionRef, short);
    recordSessionDrop(state.sessionDropsWeek, e.sessionRef, weekly);
    state.turnAggs.set(turnKey, tAgg);
  }
  tAgg.steps++;
  if (e.priced.available) {
    tAgg.usd += e.usd;
    tAgg.pricedSteps++;
  }
  if (state.desktopLean) return;
  tAgg.tokens += e.totalTok;
  tAgg.cacheRead += e.tokens.cacheRead;
  tAgg.context += e.tokens.context;
  if (e.ctxTokens > tAgg.maxContextTokens) tAgg.maxContextTokens = e.ctxTokens;

  if (e.sessionRef) {
    let cAgg = state.chatAggs.get(e.sessionRef);
    if (!cAgg) {
      cAgg = {
        reference: e.sessionRef, title: sessionTitles.get(e.sessionRef) || 'Chat local',
        project: e.projName, turns: new Set(), steps: 0, usd: 0, maxContextTokens: 0,
      };
      state.chatAggs.set(e.sessionRef, cAgg);
    }
    cAgg.turns.add(e.rootTurnKey);
    cAgg.steps++;
    cAgg.usd += e.usd;
    if (e.ctxTokens > cAgg.maxContextTokens) cAgg.maxContextTokens = e.ctxTokens;
  }

  let pRow = state.byProject.get(e.projName);
  if (!pRow) {
    pRow = { project: e.projName, requests: 0, tokens: 0, usd: 0 };
    state.byProject.set(e.projName, pRow);
  }
  pRow.requests++;
  pRow.tokens += e.totalTok;
  pRow.usd += e.usd;

}

function summarizePeriodTurns(turns, provider, sessionTitles) {
  const rawBuckets = CONTEXT_BUCKET_DEFS.map(def => ({
    ...def, prompts: 0, pricedPrompts: 0, usdSum: 0, stepsSum: 0, drop5hSum: 0, measured5h: 0, dropWeekSum: 0, measuredWeek: 0,
  }));
  const effortMap = new Map();
  const longCtxThreshold = provider === 'codex' ? 272_000 : 200_000;
  const cacheBustTurns = [];
  const longContextTurns = [];
  const toolLoopTurns = [];

  for (const t of turns) {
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

    // Chat waste anomaly detection: cache-bust, long-context tier (>200k / >272k), and deep tool-loops (>15 steps)
    const inputPool = t.context;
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
        const pool = t.context;
        return {
          reference: t.reference,
          at: new Date(t.time).toISOString(),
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

  return { calibration: calibratePeriodTurns(turns, provider), contextBuckets, byEffort, wasteSummary };
}

function calibratePeriodTurns(turns, provider) {
  let cal5hUsd = 0, cal5hDrop = 0, cal5hCount = 0;
  let calWUsd = 0, calWDrop = 0, calWCount = 0;
  for (const t of turns) {
    if (t.pricedSteps !== t.steps || t.usd <= 0) continue;
    if (t.drop5hPp !== null) { cal5hUsd += t.usd; cal5hDrop += t.drop5hPp; cal5hCount++; }
    if (t.dropWeekPp !== null) { calWUsd += t.usd; calWDrop += t.dropWeekPp; calWCount++; }
  }
  const minCalDrop = provider === 'codex' ? 1 : 0.05;
  return {
    usdPer1Pct5h: cal5hCount > 0 && cal5hDrop >= minCalDrop ? Number((cal5hUsd / cal5hDrop).toFixed(4)) : null,
    calibrated5hTurns: cal5hDrop >= minCalDrop ? cal5hCount : 0,
    usdPer1PctWeek: calWCount > 0 && calWDrop >= minCalDrop ? Number((calWUsd / calWDrop).toFixed(4)) : null,
    calibratedWeekTurns: calWDrop >= minCalDrop ? calWCount : 0,
  };
}

// Calls in a mixed turn belong to their own pool for quota, but the account
// still has just one prompt for API cost, context, and activity counts.
function combinePoolTurns(turns) {
  const account = new Map();
  for (const turn of turns) {
    const row = account.get(turn.reference);
    if (!row) {
      account.set(turn.reference, { ...turn, drop5hPp: null, dropWeekPp: null });
      continue;
    }
    row.model = 'Varios modelos';
    if (row.effort !== turn.effort) row.effort = 'unspecified';
    row.steps += turn.steps;
    row.tokens += turn.tokens;
    row.context += turn.context;
    row.cacheRead += turn.cacheRead;
    row.usd += turn.usd;
    row.pricedSteps += turn.pricedSteps;
    row.maxContextTokens = Math.max(row.maxContextTokens, turn.maxContextTokens);
  }
  return [...account.values()];
}

function seriesRows(state) {
  return [...state.seriesMap.values()].sort((a, b) => a.key.localeCompare(b.key))
    .map(b => ({ ...b, usd: Number(b.usd.toFixed(4)) }));
}

function finalizeScope(totals, turns, provider, sessionTitles, compared) {
  const { contextBuckets, wasteSummary, calibration } = summarizePeriodTurns(turns, provider, sessionTitles);
  const { tokenComposition, tokenSamples, tokensObserved } = totals;
  const activeDays = totals.activeDays.size;
  const apiCost = aggregateCosts(totals.pricedList, tokenComposition);
  const average = n => n && apiCost.usd !== null ? Number((apiCost.usd / n).toFixed(4)) : null;
  const observedRequests = totals.pricedList.length;
  return {
    ...compared, contextBuckets, wasteSummary, tokenComposition, tokensObserved, tokenSamples,
    observedRequests, observedTurns: turns.length, apiCost, avgCostPerTurnUsd: average(turns.length),
    observedSessions: new Set(turns.map(t => t.session).filter(Boolean)).size,
    // Sparse series keep the report small for projects with few active days.
    // The desktop fills missing slots from the period's shared time axis.
    series: seriesRows(totals),
    quotaAverages: { ...compared.quotaAverages, ...calibration, activeDays,
      avgUsdPerActiveDay: average(activeDays),
      avgStepsPerTurn: turns.length ? Number((observedRequests / turns.length).toFixed(1)) : null },
  };
}

function finalizePools(byPool, state, turns, provider, sessionTitles) {
  for (const [pool, group] of Object.entries(byPool ?? {})) {
    const scoped = turns.filter(t => t.pool === pool);
    byPool[pool] = finalizeScope(state.pools.get(pool) ?? newTotals(), scoped, provider, sessionTitles, group);
  }
  return byPool;
}

function finalizePeriodState(
  state, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, sessionOnly,
) {
  const { since, until, observedRequests, observedCounts, tokensObserved, tokenSamples } = state;
  const turns = [...state.turnAggs.values()];
  const multiplePools = provider === 'antigravity' && new Set(turns.map(t => t.pool).filter(Boolean)).size > 1;
  const mixedAccount = multiplePools || turns.length !== state.turnIds.size;
  if (state.desktopLean) {
    const quotaAverages = calibratePeriodTurns(mixedAccount ? [] : turns, provider);
    if (!state.overallCompare) return { quotaAverages };
    const { byModelEffort, observedQuestions } = state.overallCompare.finalize(history, provider, turnQuotaMap, labels, false);
    const { quotaHierarchy } = quotaExplorer(measuredWindows, windowPrompts, since, until, { includeBlocks: false });
    return {
      quotaAverages, quotaHierarchy, byModelEffort, observedQuestions, observedRequests,
      observedSessions: state.sessionIds.size, apiCost: aggregateCosts(state.pricedList, state.tokenComposition),
    };
  }
  const apiCost = aggregateCosts(state.pricedList, state.tokenComposition);
  const totalUsd = apiCost.usd ?? 0;
  const reasonTotal = state.tokenComposition.reasoning;
  const outTotal = state.tokenComposition.output + reasonTotal;
  const reasoningPct = outTotal > 0 ? Number(((reasonTotal / outTotal) * 100).toFixed(1)) : null;
  const turnCount = state.turnIds.size;
  const sessionCount = state.sessionIds.size;
  const avgCostPerTurnUsd = turnCount > 0 && apiCost.usd !== null
    ? Number((apiCost.usd / turnCount).toFixed(4)) : null;

  const { models, byModelEffort, byPool, compared } = state.overallCompare.finalize(history, provider, turnQuotaMap, labels);
  const projectTurns = state.projectStates && Map.groupBy(turns, t => t.projectReference);
  const byProjectModelEffort = !state.projectStates ? undefined : Object.fromEntries([...state.projectStates].map(([reference, project]) => {
    const { byModelEffort: projRows, byPool: projectPools, compared: projectTotals } = project.overallCompare.finalize(history, provider, turnQuotaMap, labels);
    const subset = projectTurns.get(reference) ?? [];
    const unique = projectPools && new Set(subset.map(t => t.pool)).size > 1 ? combinePoolTurns(subset) : subset;
    return [reference, {
      byModelEffort: projRows, byPool: finalizePools(projectPools, project, subset, provider, sessionTitles),
      ...finalizeScope(project, unique, provider, sessionTitles, projectTotals),
    }];
  }));
  const accountTurns = mixedAccount ? combinePoolTurns(turns) : turns;
  const topPrompts = sessionOnly ? undefined : accountTurns
    .toSorted((a, b) => b.usd - a.usd || b.steps - a.steps)
    .slice(0, 5)
    .map(t => ({
      reference: t.reference, session: t.session, at: new Date(t.time).toISOString(),
      preview: t.preview || 'Prompt sin vista previa', project: t.project,
      model: t.model, effort: t.effort, steps: t.steps, maxContextTokens: t.maxContextTokens,
      usd: t.pricedSteps > 0 ? Number(t.usd.toFixed(4)) : null,
      drop5hPp: t.drop5hPp, dropWeekPp: t.dropWeekPp,
    }));

  const { quotaBlocks, quotaHierarchy } = state.projectStates
    ? quotaExplorer(measuredWindows, windowPrompts, since, until) : {};
  const quotaRankings = sessionOnly ? undefined : rankQuotaWindows(measuredWindows, windowPrompts, since, until);

  const { contextBuckets, byEffort, wasteSummary, calibration } =
    summarizePeriodTurns(accountTurns, provider, sessionTitles);
  const activeDays = state.activeDays.size;
  finalizePools(byPool, state, turns, provider, sessionTitles);

  const sessionDrops = sessions => multiplePools ? [] : [...sessions.values()].filter(Boolean).map(row => row.drop);
  const shortSessions = sessionDrops(state.sessionDrops5h);
  const weeklySessions = sessionDrops(state.sessionDropsWeek);
  const topChats = sessionOnly ? undefined : [...state.chatAggs.values()]
    .sort((a, b) => b.usd - a.usd || b.steps - a.steps)
    .slice(0, 6)
    .map(c => ({
      reference: c.reference, title: c.title, project: c.project,
      prompts: c.turns.size, steps: c.steps, usd: Number(c.usd.toFixed(4)),
      sharePct: totalUsd > 0 ? Number(((c.usd / totalUsd) * 100).toFixed(1)) : null,
      maxContextTokens: c.maxContextTokens,
      drop5hPp: !multiplePools && state.sessionDrops5h.get(c.reference) ? Number(state.sessionDrops5h.get(c.reference).drop.toFixed(2)) : null,
    }));

  const projects = sessionOnly ? undefined : [...state.byProject.values()]
    .sort((a, b) => b.usd - a.usd || b.requests - a.requests)
    .slice(0, 6)
    .map(p => ({
      ...p, usd: Number(p.usd.toFixed(4)),
      sharePct: totalUsd > 0 ? Number(((p.usd / totalUsd) * 100).toFixed(1)) : null,
    }));

  const series = seriesRows(state);
  const avgChatBlock = minutes => {
    if (!quotaHierarchy) return { avg: null, count: 0 };
    const weekly = minutes === 10080;
    const blocks = weekly ? quotaHierarchy.filter(w => w.hasOfficialWeek) : quotaHierarchy.flatMap(w => w.blocks5h);
    if (new Set(blocks.map(b => b.pool)).size > 1) return { avg: null, count: 0 };
    const vals = blocks.flatMap(block => (weekly ? block.weeklyProjects : block.projects)
      .flatMap(project => project.chats.map(chat => weekly ? chat.dropWeek : chat.drop5h))).filter(Number.isFinite);
    return vals.length > 0
      ? { avg: Number((vals.reduce((a, b) => a + b, 0) / vals.length).toFixed(2)), count: vals.length }
      : { avg: null, count: 0 };
  };
  const chatBlk5h = avgChatBlock(300);
  const chatBlkW = avgChatBlock(10080);

  const quotaAverages = {
    ...compared.quotaAverages,
    avg5hPerSessionPp: averageDrop(shortSessions),
    measured5hSessions: shortSessions.length,
    avgWeekPerSessionPp: averageDrop(weeklySessions),
    measuredWeekSessions: weeklySessions.length,
    avg5hPerChatBlockPp: chatBlk5h.avg,
    measured5hChatBlocks: chatBlk5h.count,
    avgWeekPerChatBlockPp: chatBlkW.avg,
    measuredWeekChatBlocks: chatBlkW.count,
    avgCostPerSessionUsd: sessionCount > 0 && apiCost.usd !== null ? Number((apiCost.usd / sessionCount).toFixed(4)) : null,
    avgStepsPerTurn: turnCount > 0 ? Number((observedRequests / turnCount).toFixed(1)) : null,
    sessionCount, activeDays,
    avgUsdPerActiveDay: activeDays > 0 && apiCost.usd !== null ? Number((apiCost.usd / activeDays).toFixed(4)) : null,
    ...calibration,
  };

  return {
    since: new Date(since).toISOString(),
    until: new Date(until).toISOString(),
    observedRequests,
    observedTurns: turnCount,
    observedQuestions: compared.observedQuestions,
    observedSessions: sessionCount,
    observedCounts,
    tokenComposition: state.tokenComposition,
    tokensObserved,
    tokenSamples,
    apiCost, avgCostPerTurnUsd, reasoningPct, quotaAverages,
    ...(sessionOnly ? {} : { byModel: models, byProject: projects, topPrompts, quotaRankings, topChats }),
    byModelEffort, byPool, byProjectModelEffort, byEffort,
    quotaBlocks, quotaHierarchy, contextBuckets, series, wasteSummary,
  };
}

export function buildPeriodAnalytics(
  sameRequests, history, since, until, provider, bucketMode, projectNames,
  sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot,
  measuredWindows, windowPrompts, labels, pricedCache, { desktopLean = false } = {},
) {
  const firstMsgCache = desktopLean ? null : new Map();
  const state = createPeriodState(since, until, bucketMode, { desktopLean });
  for (const req of sameRequests) {
    if (req.time <= since || req.time > until) continue;
    const e = enrichRequestForAnalytics(
      req, history, provider, projectNames, sessionProjects,
      turnQuotaMap, resolveTurnRoot, pricedCache, firstMsgCache,
    );
    const seriesKey = desktopLean ? null : bucketMode === 'hour' ? localHourKey(req.time) : localDayKey(req.time);
    ingestIntoPeriod(state, e, seriesKey, provider, sessionTitles);
  }
  return finalizePeriodState(
    state, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, false,
  );
}

/**
 * Single-pass rollup for 24h, 7d, and 30d analytics periods.
 * Enriches each request within the 30-day window once and feeds all matching period accumulators simultaneously.
 */
export function buildPeriodRollups(
  sameRequests, history, until, provider, projectNames,
  sessionProjects, sessionTitles, turnQuotaMap, resolveTurnRoot,
  measuredWindows, windowPrompts, labels, pricedCache, { desktopLean = false, sessionOnly = false } = {},
) {
  const since24h = until - 24 * 3_600_000;
  const since7d = until - 7 * 86_400_000;
  const since30d = until - 30 * 86_400_000;
  const firstMsgCache = desktopLean ? null : new Map();
  const options = { desktopLean, sessionOnly };
  const state24h = createPeriodState(since24h, until, 'hour', options);
  const state7d = createPeriodState(since7d, until, '7d', options);
  const state30d = createPeriodState(since30d, until, '30d', options);

  for (const req of sameRequests) {
    if (req.time <= since30d || req.time > until) continue;
    const e = enrichRequestForAnalytics(
      req, history, provider, projectNames, sessionProjects,
      turnQuotaMap, resolveTurnRoot, pricedCache, firstMsgCache,
    );
    const dayKey = desktopLean ? null : localDayKey(req.time);
    ingestIntoPeriod(state30d, e, dayKey, provider, sessionTitles);
    if (req.time > since7d) ingestIntoPeriod(state7d, e, dayKey, provider, sessionTitles);
    if (req.time > since24h) ingestIntoPeriod(state24h, e, desktopLean ? null : localHourKey(req.time), provider, sessionTitles);
  }

  return {
    '24h': finalizePeriodState(state24h, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, sessionOnly),
    '7d': finalizePeriodState(state7d, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, sessionOnly),
    '30d': finalizePeriodState(state30d, history, provider, sessionTitles, turnQuotaMap, measuredWindows, windowPrompts, labels, sessionOnly),
  };
}
