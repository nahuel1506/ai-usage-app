// Model and effort statistics count requests individually, but attribute quota once per prompt.
import { antigravityPool, pickQuotaDelta } from './quota-explorer.mjs';
import { resolveReqEffort, resolveReqModel } from './request-usage.mjs';

export function modelEffortLabels(requests, history, resolveRoot) {
  const labels = new Map();
  for (const req of requests) {
    const turn = history.turns.get(req.turn);
    const model = resolveReqModel(req, turn);
    const effort = resolveReqEffort(req, turn);
    recordModelEffort(labels, req, resolveRoot(req.turn), model, effort);
  }
  return labels;
}

export function recordModelEffort(labels, req, root, model, effort) {
  let entry = labels.get(root);
  if (!entry) {
    entry = { model, effort, firstMain: null };
    labels.set(root, entry);
  }
  if (entry.model !== model) entry.model = null;
  if (entry.effort !== effort) entry.effort = null;
  if (req.turn === root && (entry.firstMain === null || req.time < entry.firstMain.time)) {
    entry.firstMain = { model, effort, time: req.time };
  }
}

function medianDrop(values) {
  if (values.length === 0) return null;
  const sorted = values.toSorted((a, b) => a - b);
  const mid = Math.floor(sorted.length / 2);
  return Number(((sorted[mid] + sorted[Math.floor((sorted.length - 1) / 2)]) / 2).toFixed(3));
}

export function createComparisonState() {
  return comparisonState(true);
}

export function createEffortComparison() {
  return comparisonState(false);
}

function comparisonState(includeModels) {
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
  let lastEffort;
  function effortGroup(model, effort) {
    if (lastEffort && lastEffort.model === model && lastEffort.effort === effort) return lastEffort;
    lastEffort = group(groups, `${model}||${effort}`, model, effort);
    return lastEffort;
  }

  function promptFor(e) {
    const key = e.turnKey;
    let prompt = prompts.get(key);
    if (!prompt) {
      prompt = { root: e.rootTurnKey, pool: e.pool, firstTime: e.req.time, model: e.model, effort: e.effort,
        steps: 0, usd: 0, priced: false, durationMs: null, session: e.sessionRef };
      prompts.set(key, prompt);
    } else if (e.req.time < prompt.firstTime) {
      prompt.firstTime = e.req.time;
      prompt.model = e.model;
      prompt.effort = e.effort;
    }
    return prompt;
  }

  function addTokens(item, tokens, count) {
    item.requests += count;
    if (tokens.total !== null) {
      item.tokens += tokens.total;
      item.tokenSamples += tokens.tokenSamples ?? 1;
    }
    if (tokens.composition) {
      item.context += tokens.context;
      item.cacheRead += tokens.cacheRead;
      item.outTok += tokens.output;
      item.reasonTok += tokens.reasoning;
    }
  }

  function addPrice(item, price) {
    item.usd += price.usd;
    item.saved += price.cacheSavingsUsd ?? 0;
    item.pricedRequests++;
  }

  function charge(model, effort, prompt, price) {
    if (!price.available) return;
    // Preserve insertion order even when the view only displays effort rows.
    if (includeModels) addPrice(model, price);
    else model.usd += price.usd;
    addPrice(effort, price);
    if (prompt) {
      prompt.usd += price.usd;
      prompt.priced = true;
    }
  }

  return {
    addEnriched(e) {
      const model = modelGroup(e.model);
      const effort = effortGroup(e.model, e.effort);
      const count = e.prices?.length ?? 1;
      if (includeModels) addTokens(model, e.tokens, count);
      addTokens(effort, e.tokens, count);
      const prompt = e.isStrictRootQuestion ? promptFor(e) : null;
      if (prompt) prompt.steps += count;
      if (e.prices) {
        for (const price of e.prices) charge(model, effort, prompt, price);
      } else charge(model, effort, prompt, e.priced);
    },
    finalize({ history, provider, turnQuotaMap, labels }, fullDetails = includeModels) {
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
          ? prompt : config.firstMain;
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
        if (includeModels) addPrompt(modelGroup(model), prompt, quota);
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
          pricedRequests: item.pricedRequests,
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

export function averageDrop(values) {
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
