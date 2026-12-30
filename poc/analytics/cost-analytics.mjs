// A single pass supplies all three time ranges, for either the account or a selected session.
import { aggregateCosts, normalizeTokens } from './pricing.mjs';
import { isIsolatedObservation } from './interaction-quota.mjs';
import {
  localDayKey, localDayLabel, localHourKey, localHourLabel, antigravityPool,
  pickQuotaObservation, quotaExplorer, rankQuotaWindows,
} from './quota-explorer.mjs';
import {
  addComposition, emptyComposition, getPricedRequest, isQuestion, matchingRun, resolveReqEffort, resolveReqModel,
} from './request-usage.mjs';
import {
  averageDrop, createComparisonState, createEffortComparison, modelEffortLabels, recordModelEffort,
} from './model-comparison.mjs';

const CONTEXT_BUCKET_DEFS = [
  { key: 'lt50k', label: '< 50 k', subtitle: 'Chat nuevo' },
  { key: '50k_150k', label: '50k – 150k', subtitle: 'Chat medio' },
  { key: '150k_250k', label: '150k – 250k', subtitle: 'Chat largo' },
  { key: 'gt250k', label: '> 250 k', subtitle: 'Muy largo' },
];

const EFFORT_SORT_ORDER = {
  none: 0, minimal: 1, low: 2, medium: 3, high: 4, xhigh: 5, max: 6, ultra: 7, persistent: 8, unspecified: 99,
};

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

function createPeriodState(since, until, bucketMode, { sessionOnly = false } = {}) {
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
    ...newTotals(),
    since,
    until,
    bucketMode,
    observedRequests: 0,
    observedCounts: {},
    turnIds: new Set(),
    sessionIds: new Set(),
    byProject: new Map(),
    projectStates: sessionOnly ? null : new Map(),
    overallCompare: createComparisonState(),
    seriesMap,
    sessionDrops5h: new Map(),
    sessionDropsWeek: new Map(),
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

function enrichRequestForAnalytics(req, context) {
  const { history, provider, projectNames, sessionProjects, turnQuotaMap, resolveTurnRoot, pricedCache, firstMsgCache } = context;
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
  const pool = provider === 'antigravity' ? antigravityPool(model) : undefined;
  const firstMsgMeta = firstMsgCache && resolveFirstMessageMeta(rootTurnKey, rootTurn, firstMsgCache);

  return {
    req,
    rootTurnKey,
    rootTurn,
    sessionRef,
    model,
    pool,
    turnKey: pool === undefined ? rootTurnKey : `${rootTurnKey}\0${pool}`,
    effort,
    priced,
    usd,
    tokens,
    ctxTokens: tokens.context,
    totalTok: tokens.total ?? 0,
    projRef,
    projName,
    isStrictRootQuestion: isQuestion(exactRootTurn ?? {}),
    quotaForTurn: isQuestion(rootTurn ?? {}) ? turnQuotaMap.get(rootTurnKey) : null,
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
  if (e.sessionRef) state.sessionIds.add(e.sessionRef);
  const usage = e.req.usage;
  for (const field in usage) {
    if (!Number.isFinite(usage[field])) continue;
    state.observedCounts[field] = (state.observedCounts[field] ?? 0) + usage[field];
  }
  ingestScope(state, e, seriesKey);
  if (state.projectStates) {
    let project = state.projectStates.get(e.projRef);
    if (!project) {
      project = { ...newTotals(), overallCompare: createComparisonState() };
      state.projectStates.set(e.projRef, project);
    }
    ingestScope(project, e, seriesKey);
  }

  const { turnKey } = e;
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

function finalizePeriodState(state, context) {
  const { provider, sessionTitles, measuredWindows, windowPrompts, sessionOnly } = context;
  const { since, until, observedRequests, observedCounts, tokensObserved, tokenSamples } = state;
  const turns = [...state.turnAggs.values()];
  const multiplePools = provider === 'antigravity' && new Set(turns.map(t => t.pool).filter(Boolean)).size > 1;
  const mixedAccount = multiplePools || turns.length !== state.turnIds.size;
  const apiCost = aggregateCosts(state.pricedList, state.tokenComposition);
  const totalUsd = apiCost.usd ?? 0;
  const reasonTotal = state.tokenComposition.reasoning;
  const outTotal = state.tokenComposition.output + reasonTotal;
  const reasoningPct = outTotal > 0 ? Number(((reasonTotal / outTotal) * 100).toFixed(1)) : null;
  const turnCount = state.turnIds.size;
  const sessionCount = state.sessionIds.size;
  const avgCostPerTurnUsd = turnCount > 0 && apiCost.usd !== null
    ? Number((apiCost.usd / turnCount).toFixed(4)) : null;

  const { models, byModelEffort, byPool, compared } = state.overallCompare.finalize(context);
  const projectTurns = state.projectStates && Map.groupBy(turns, t => t.projectReference);
  const byProjectModelEffort = !state.projectStates ? undefined : Object.fromEntries([...state.projectStates].map(([reference, project]) => {
    const { byModelEffort: projRows, byPool: projectPools, compared: projectTotals } = project.overallCompare.finalize(context);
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

// The desktop only needs calibration for the shorter ranges. Keep separate maps
// in request order: a prompt can cross a cutoff or be incomplete in just one range.
function desktopCalibration(provider) {
  const turns = new Map();
  let knownPool;
  let mixed = false;
  return {
    add(reading, usd) {
      if (mixed) return;
      const { root, pool, drop5hPp, dropWeekPp } = reading;
      let row = turns.get(root);
      // Even an unmeasured call can mix two allowances or split one prompt across pools.
      if ((pool && knownPool && pool !== knownPool) || (row && row.pool !== pool)) {
        mixed = true;
        turns.clear();
        return;
      }
      if (!row) {
        if (pool) knownPool = pool;
        row = { pool, drop5hPp, dropWeekPp, usd: 0, steps: 0, pricedSteps: 0 };
        turns.set(root, row);
      }
      row.steps++;
      if (usd !== null) {
        row.usd += usd;
        row.pricedSteps++;
      }
    },
    finish: () => ({ quotaAverages: calibratePeriodTurns(turns.values(), provider) }),
  };
}

// Replay only calls that can affect calibration. Removing a prefix from a
// rounded total would change the last decimal and miss partially priced turns.
function recentPeriods(recent, provider, until) {
  const week = desktopCalibration(provider);
  const day = desktopCalibration(provider);
  const weekStart = until - 7 * 86_400_000;
  const dayStart = until - 86_400_000;
  const { times, prices, readings } = recent;
  let expires = Infinity;
  for (let i = 0; i < times.length; i++) {
    const time = times[i];
    if (time <= weekStart) continue;
    week.add(readings[i], prices[i]);
    if (time > dayStart) day.add(readings[i], prices[i]);
    expires = Math.min(expires, time + (time > dayStart ? 1 : 7) * 86_400_000);
  }
  recent.expires = expires;
  return { '24h': day.finish(), '7d': week.finish() };
}

// Keep only the inputs to pickQuotaObservation. Order matters when an earlier
// rejected reading masks a later one for the same allowance. Snapshot primitives
// because collectors can update an existing reading in place.
function quotaInputs(turnQuotaMap, previous) {
  const values = previous ?? [];
  let i = 0;
  for (const [root, impacts] of turnQuotaMap) {
    if (!Array.isArray(impacts)) continue;
    for (const impact of impacts) {
      if (impact.minutes !== 300 && impact.minutes !== 10080) continue;
      const delta = isIsolatedObservation(impact) ? impact.deltaPp : null;
      if (!previous) values.push(root, impact.pool, impact.minutes, delta);
      else if (values[i] !== root || values[i + 1] !== impact.pool ||
               values[i + 2] !== impact.minutes || values[i + 3] !== delta) return null;
      i += 4;
    }
  }
  return i === values.length ? values : null;
}

function desktopRollups(requests, options) {
  const { until, provider, sessionOnly, turnQuotaMap, measuredWindows, windowPrompts, refreshCache } = options;
  // The caller owns one cache per history, account and pricing revision.
  const previous = refreshCache?.rollups;
  const reusable = previous && previous.provider === provider && previous.sessionOnly === sessionOnly &&
    previous.count === requests.length && previous.from <= until && until < previous.expires &&
    quotaInputs(turnQuotaMap, previous.quota) !== null;
  if (reusable && until >= previous.recent.expires) {
    Object.assign(previous.summary.periods, recentPeriods(previous.recent, provider, until));
    previous.from = until;
  }
  const summary = reusable ? structuredClone(previous.summary) : desktopSummary(requests, options);
  // A live reset, project title or window boundary can change independently of cost.
  summary.periods['30d'].quotaHierarchy = quotaExplorer(measuredWindows, windowPrompts,
    until - 30 * 86_400_000, until, { includeBlocks: false }).quotaHierarchy;
  return summary;
}

// Adjacent calls normally share a turn and configuration. Reuse their
// integer counters, retaining individual prices in order for exact rounding.
// Keep the root, session and quota out of the cache: a child can be reassigned.
function monthlyRun(requests, offset, turn, monthStart, { provider, pricedCache, refreshCache, until }) {
  const first = requests[offset];
  const prior = matchingRun(refreshCache?.monthlyRuns, requests, offset, turn);
  if (prior && prior.earliest.time > monthStart) return prior;

  const model = resolveReqModel(first, turn);
  const effort = resolveReqEffort(first, turn);
  const prices = [], calls = [];
  const composition = emptyComposition();
  let earliest = first, latest = first, total = 0, tokenSamples = 0;
  for (let i = offset; i < requests.length; i++) {
    const req = requests[i];
    if (i !== offset && (first.time <= monthStart || req.turn !== first.turn || req.time <= monthStart || req.time > until ||
        resolveReqModel(req, turn) !== model || resolveReqEffort(req, turn) !== effort)) break;
    calls.push(req);
    if (req.time < earliest.time) earliest = req;
    if (req.time > latest.time) latest = req;
    const tokens = normalizeTokens(req.usage, provider);
    addComposition(composition, tokens.composition);
    if (tokens.total !== null) {
      total += tokens.total;
      tokenSamples++;
    }
    // Keep neither catalog objects nor the full tariff per call.
    const price = pricedCache?.get(req) ?? getPricedRequest(req, model, provider);
    const { available, reason, tier, source, usd, cacheSavingsUsd, breakdown, contextTokens, cacheReadTokens } = price;
    prices.push({ available, reason, tier, source, usd, cacheSavingsUsd, breakdown, contextTokens, cacheReadTokens });
  }
  const tokens = {
    total, tokenSamples, composition, context: composition.freshInput + composition.cacheRead + composition.cacheWrite,
    cacheRead: composition.cacheRead, output: composition.output + composition.reasoning, reasoning: composition.reasoning,
  };
  return { calls, turn, earliest, latest, model, effort, tokens, prices };
}

function desktopSummary(requests, options) {
  const { history, until, provider, resolveTurnRoot, turnQuotaMap, refreshCache } = options;
  const monthStart = until - 30 * 86_400_000;
  const weekStart = until - 7 * 86_400_000;
  const month = desktopCalibration(provider);
  const recent = { times: [], prices: [], readings: [] };
  const readings = new Map();
  const comparison = createEffortComparison();
  const session = options.sessionOnly ? createEffortComparison() : null;
  const labels = new Map();
  const sessionIds = new Set();
  const pricedList = [];
  const composition = emptyComposition();
  const splitPools = provider === 'antigravity';
  const runs = refreshCache && new WeakMap();
  let expires = Infinity;
  for (let i = 0; i < requests.length;) {
    const first = requests[i];
    const turn = history.turns.get(first.turn);
    const rootTurnKey = resolveTurnRoot(first.turn);
    if (first.time > until || (!session && first.time <= monthStart)) {
      // An older main call still determines the label of an in-range subagent.
      recordModelEffort(labels, first, rootTurnKey, resolveReqModel(first, turn), resolveReqEffort(first, turn));
      if (first.time > until) expires = Math.min(expires, first.time);
      i++;
      continue;
    }
    const run = monthlyRun(requests, i, turn, monthStart, options);
    runs?.set(first, run);
    const { earliest: req, model, effort, calls, prices, tokens } = run;
    i += calls.length;
    recordModelEffort(labels, req, rootTurnKey, model, effort);
    if (req.time > monthStart) expires = Math.min(expires, req.time + 30 * 86_400_000);
    const root = rootTurnKey === req.turn ? turn : history.turns.get(rootTurnKey);
    const pool = splitPools ? antigravityPool(model) : undefined;
    const e = {
      req, rootTurnKey, model, effort, prices, tokens, pool,
      turnKey: splitPools ? `${rootTurnKey}\0${pool}` : rootTurnKey,
      isStrictRootQuestion: root && isQuestion(root),
    };
    session?.addEnriched(e);
    if (req.time <= monthStart) continue;
    comparison.addEnriched(e);
    addComposition(composition, tokens.composition);
    for (const price of prices) pricedList.push(price);
    const sessionRef = root?.session || turn?.session;
    if (sessionRef) sessionIds.add(sessionRef);
    const observations = turnQuotaMap.get(rootTurnKey);
    if (!splitPools && !observations?.length) continue;
    const question = Boolean(root ? e.isStrictRootQuestion : turn && isQuestion(turn));
    let reading = readings.get(e.turnKey);
    if (!reading || reading.question !== question) {
      const quota = question ? observations : null;
      reading = {
        root: rootTurnKey, pool, question,
        drop5hPp: pickQuotaObservation(quota, 300, provider, model)?.deltaPp ?? null,
        dropWeekPp: pickQuotaObservation(quota, 10080, provider, model)?.deltaPp ?? null,
      };
      readings.set(e.turnKey, reading);
    }
    if (!splitPools && root && reading.drop5hPp === null && reading.dropWeekPp === null) continue;
    for (let j = 0; j < calls.length; j++) {
      const usd = prices[j].available ? prices[j].usd : null;
      month.add(reading, usd);
      if (calls[j].time > weekStart) {
        recent.times.push(calls[j].time);
        recent.prices.push(usd);
        recent.readings.push(reading);
      }
    }
  }
  const context = { ...options, labels };
  const { byModelEffort, observedQuestions } = comparison.finalize(context);
  const summary = {
    periods: {
      ...recentPeriods(recent, provider, until),
      '30d': {
        ...month.finish(), quotaHierarchy: undefined, byModelEffort, observedQuestions, observedRequests: pricedList.length,
        observedSessions: sessionIds.size, apiCost: aggregateCosts(pricedList, composition),
      },
    },
    sessionModelComparison: session?.finalize(context).byModelEffort,
  };
  if (refreshCache) {
    refreshCache.monthlyRuns = runs;
    refreshCache.rollups = {
      provider, sessionOnly: options.sessionOnly, count: requests.length, from: until, expires,
      quota: quotaInputs(turnQuotaMap), recent, summary: structuredClone(summary),
    };
  }
  return summary;
}

export function buildPeriodRollups(requests, options) {
  if (options.desktopLean) return desktopRollups(requests, options);
  const { history, until, provider, sessionTitles, resolveTurnRoot, sessionOnly } = options;
  const context = {
    ...options,
    labels: modelEffortLabels(requests, history, resolveTurnRoot),
    pricedCache: options.pricedCache ?? new WeakMap(),
    firstMsgCache: new Map(),
  };
  const day = createPeriodState(until - 86_400_000, until, 'hour', options);
  const week = createPeriodState(until - 7 * 86_400_000, until, '7d', options);
  const month = createPeriodState(until - 30 * 86_400_000, until, '30d', options);
  // A chat's comparison includes its entire history, even beyond the rolling month.
  const session = sessionOnly ? createEffortComparison() : null;
  for (const req of requests) {
    if (req.time > until || (!session && req.time <= month.since)) continue;
    const entry = enrichRequestForAnalytics(req, context);
    session?.addEnriched(entry);
    if (req.time <= month.since) continue;
    const dayKey = localDayKey(req.time);
    ingestIntoPeriod(month, entry, dayKey, provider, sessionTitles);
    if (req.time > week.since) ingestIntoPeriod(week, entry, dayKey, provider, sessionTitles);
    if (req.time > day.since) ingestIntoPeriod(day, entry, localHourKey(req.time), provider, sessionTitles);
  }

  return {
    periods: {
      '24h': finalizePeriodState(day, context),
      '7d': finalizePeriodState(week, context),
      '30d': finalizePeriodState(month, context),
    },
    sessionModelComparison: session?.finalize(context).byModelEffort,
  };
}
