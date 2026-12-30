// Public analytics & interaction report facade for passive collectors.
// Composes interaction-quota, quota-explorer, cost-analytics, and pricing without provider I/O.

import {
  antigravityRequestPool, empiricalWeeklyCalibration, isIsolatedObservation, quotaObservations, quotaWindowHistory,
  sessionQuotaHistory, turnQuotaLedger,
} from './interaction-quota.mjs';
import { aggregateCosts, normalizeTokens, pricingCatalogStatus } from './pricing.mjs';
import { activatesFromIdle, createResetReader, RESET_JITTER_MS } from './quota-periods.mjs';
import { estimateSharedQuota } from './quota-estimates.mjs';
import { rememberMeasurements, reuseMeasurements, unchangedGroup } from './desktop-refresh.mjs';
import { promptQuotaProfile } from './quota-explorer.mjs';
import { comparedQuota } from './prompt-comparison.mjs';
import { mergeSkills } from '../shared/skill-usage.mjs';
import { messageFullText } from '../shared/prompt-text.mjs';
import { buildPeriodRollups } from './cost-analytics.mjs';
import {
  accountPrices, interactionPrices, isQuestion, matchingRun, promptUsage, resolveReqEffort, resolveReqModel, summarizeRequests,
} from './request-usage.mjs';

function bucket(row) {
  return row.pool && row.minutes ? row.pool + '/' + row.minutes : null;
}

function sameWindowEnd(left, right, observedAt) {
  return Math.min(left, right) > observedAt && Math.abs(left - right) <= RESET_JITTER_MS;
}

function latestComparable(snapshots, live, observedAt) {
  const key = bucket(live);
  const reset = Date.parse(live.resetsAt);
  if (!key || !(reset > observedAt)) return null;
  let latest = null;
  const parseReset = createResetReader();
  for (const row of snapshots) {
    if (row.scope !== 'same' || !(row.time <= observedAt) || (latest && row.time <= latest.time)) continue;
    if (bucket(row) === key && sameWindowEnd(parseReset(row.resetsAt), reset, observedAt)) latest = row;
  }
  return latest;
}

export function reconcile(sample, history) {
  const observedAt = Date.parse(sample.observedAt);
  return sample.windows.map(live => {
    const log = latestComparable(history.snapshots, live, observedAt);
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
    if (!live.resetsAt) {
      changes.push({ ...detail, status: 'window-unverified' });
    } else {
      const oldReset = old.resetsAt ? Date.parse(old.resetsAt) : NaN;
      const liveReset = Date.parse(live.resetsAt);
      const freshWindowStart = activatesFromIdle(old.usedPercent, live.usedPercent, oldReset, liveReset, to - from, to);
      if (!old.resetsAt && !freshWindowStart) {
        changes.push({ ...detail, status: 'window-unverified' });
      } else if ((!freshWindowStart && !sameWindowEnd(oldReset, liveReset, to)) || live.usedPercent < old.usedPercent) {
        changes.push({ ...detail, status: 'discontinuity' });
      } else if (old.usedPercent !== live.usedPercent) {
        changes.push({
          ...detail, status: 'observed-increase', deltaPp: Number((live.usedPercent - old.usedPercent).toFixed(6)),
          candidateTurns: candidates.map(turn => ({ reference: turn.key, account: turn.scope, pool: 'unverified' })),
          attribution: 'unassigned',
        });
      }
    }
  }
  return changes;
}

export function requestSummary(history, since, until, provider = 'codex', pricedCache, refreshCache) {
  const range = { since: new Date(since).toISOString(), until: new Date(until).toISOString() };
  const cached = refreshCache?.recent;
  if (cached && cached.since <= since && since < cached.first) return { ...range, ...cached.totals };
  const sameRequests = [], unverified = [];
  let first = Infinity;
  for (const row of history.requests.values()) {
    if (row.time > since && row.time <= until) {
      first = Math.min(first, row.time);
      (row.scope === 'same' ? sameRequests : unverified).push(row);
    }
  }
  const pricedSame = accountPrices(sameRequests, history, provider, pricedCache, refreshCache?.monthlyRuns);
  const summary = summarizeRequests(sameRequests, provider);
  const totals = {
    sameAccount: { ...summary, apiCost: aggregateCosts(pricedSame, summary.tokenComposition) },
    unverifiedAccount: summarizeRequests(unverified, provider),
  };
  if (refreshCache) refreshCache.recent = { since, first, totals };
  return { ...range, ...totals };
}

function interactionGroups(history, since, until) {
  const candidateRoots = new Map();
  for (const turn of history.turns.values()) {
    if (!isQuestion(turn) || !turn.family) continue;
    candidateRoots.set(turn.family, candidateRoots.has(turn.family) ? null : turn.key);
  }

  const groups = new Map();
  const byMember = new Map();
  function groupFor(key) {
    const cached = byMember.get(key);
    if (cached) return cached;
    const turn = history.turns.get(key);
    const root = turn?.family && !turn.familyConflict && turn.scope === 'same'
      ? candidateRoots.get(turn.family) ?? key : key;
    if (!groups.has(root)) groups.set(root, { reference: root, requests: [], members: new Set([root]) });
    const group = groups.get(root);
    group.members.add(key);
    byMember.set(key, group);
    return group;
  }

  for (const turn of history.turns.values()) {
    const firstMessage = Math.min(...[...(turn.messages?.values() ?? [])].map(message => message.time));
    const active = Math.min(turn.started ?? Infinity, turn.first, firstMessage) <= until &&
      Math.max(turn.ended ?? -Infinity, turn.last, Number.isFinite(firstMessage) ? firstMessage : -Infinity) > since;
    if (turn.scope === 'same' && active) groupFor(turn.key);
  }
  let currentTurn, currentGroup;
  for (const request of history.requests.values()) {
    if (request.scope !== 'same' || request.time <= since || request.time > until) continue;
    if (!currentGroup || request.turn !== currentTurn) {
      currentTurn = request.turn;
      currentGroup = groupFor(currentTurn);
    }
    currentGroup.requests.push(request);
  }
  return [...groups.values()];
}

function quotaGroup({ reference, members, requests }, history, provider, until, refreshCache) {
  const turn = history.turns.get(reference);
  const question = Boolean(turn && isQuestion(turn));
  if (!question && requests.length === 0) return null;
  requests.sort((left, right) => left.time - right.time);
  const previous = unchangedGroup(refreshCache, reference, members, requests);
  if (previous) return { ...previous, quotaTurn: { ...previous.quotaTurn, until } };
  const messages = [...(turn?.messages?.values() ?? [])].filter(row => row.time <= until)
    .sort((left, right) => left.time - right.time);
  const started = turn?.started ?? messages[0]?.time ?? null;
  const sent = question ? messages[0]?.time ?? started : null;
  const memberTurns = [...members].map(key => history.turns.get(key));
  const memberEnds = memberTurns.map(t => t?.ended);
  const knownEnd = memberEnds.every(time => Number.isFinite(time) && time <= until) ? Math.max(...memberEnds) : null;
  const firstActivity = requests[0]?.time ?? started ?? sent;
  const lastActivity = requests.at(-1)?.time ?? started ?? sent;
  if (firstActivity === null) return null;
  // A follow-up can be the first visible message of an already running turn.
  // Preserve its timestamp for display without losing the earlier calls.
  const quotaStart = sent !== null && firstActivity < sent ? Math.min(started ?? firstActivity, firstActivity) : sent ?? started;
  const requestsByPool = provider === 'antigravity'
    ? Map.groupBy(requests, req => antigravityRequestPool(req, history.turns.get(req.turn)))
    : null;
  const pools = requestsByPool
    ? requests.length ? [...requestsByPool.keys()] : [antigravityRequestPool({}, turn)]
    : [provider];
  const quotaTurn = {
    reference, members, question, session: turn?.session ?? null,
    pool: pools.length === 1 ? pools[0] : null,
    // A partially unidentified turn can expose the known calls but cannot own a quota change.
    pools: pools.includes(null) ? [] : pools,
    knownPools: pools.filter(Boolean),
    startedAt: quotaStart === null ? null : new Date(quotaStart).toISOString(),
    endedAt: knownEnd === null ? null : new Date(knownEnd).toISOString(),
    firstRequest: firstActivity, lastRequest: lastActivity, until,
  };
  if (requestsByPool && memberTurns.some(t => t?.continuation)) {
    quotaTurn.runsByPool = new Map();
    for (const [pool, calls] of requestsByPool) {
      const ids = new Set(calls.map(req => req.turn));
      const runs = memberTurns.filter(t => t && ids.has(t.key)).map(t => ({
        start: t.started ?? t.first, end: t.ended ?? t.last,
        startedAt: t.started != null, endedAt: t.ended != null && t.ended <= until,
      })).filter(r => Number.isFinite(r.start) && r.end >= r.start && r.end <= until);
      quotaTurn.runsByPool.set(pool, runs.sort((a, b) => a.start - b.start));
    }
  }
  // For mixed prompts, infer a missing skill pool only if that member's
  // own calls all belong to the same pool.
  let skillOwners;
  if (requestsByPool?.size > 1) {
    skillOwners = new Map();
    for (const [pool, calls] of requestsByPool) {
      for (const { turn } of calls) {
        if (!skillOwners.has(turn)) skillOwners.set(turn, pool);
        else if (skillOwners.get(turn) !== pool) skillOwners.set(turn, null);
      }
    }
  }
  return { turn, messages, started, sent, knownEnd, requests, quotaTurn, requestsByPool, skillOwners };
}

// Calls are sorted by time and belong to exactly one [start, end) interval
// per quota scale. Only send an override when the whole prompt would overcount.
function splitWindowUsage(windows, byId, history, provider, pricedCache) {
  for (const window of windows) {
    for (const row of window.records) {
      if (!row.question) continue;
      const group = byId.get(row.reference);
      const calls = group.requestsByPool?.get(window.pool) ?? group.requests;
      if (!calls.length || (calls[0].time >= window.start && calls.at(-1).time < window.end)) continue;
      const slice = calls.filter(req => req.time >= window.start && req.time < window.end);
      row.usage = promptUsage(slice, group.turn, history, provider, pricedCache);
    }
  }
}

export function prepareQuotaReport(history, until, provider, live, quotaOptions, pricedCache, refreshCache) {
  const reused = refreshCache && reuseMeasurements(refreshCache, history, live, quotaOptions);
  const groups = refreshCache?.groups
    ? refreshCache.groups.map(group => ({ ...group, quotaTurn: { ...group.quotaTurn, until } }))
    : interactionGroups(history, -Infinity, until)
      .map(group => quotaGroup(group, history, provider, until, refreshCache)).filter(Boolean);
  if (refreshCache) refreshCache.groups = groups;
  const turns = [];
  const byReference = new Map();
  const rootByMember = new Map();
  for (const group of groups) {
    const turn = group.quotaTurn;
    if (!reused) turns.push({ ...turn, measurements: { current: [] } });
    byReference.set(turn.reference, group);
    for (const member of turn.members) rootByMember.set(member, turn.reference);
  }
  if (refreshCache) {
    refreshCache.byReference = byReference;
    refreshCache.previousGroups = refreshCache.previousTurns = undefined;
  }
  if (reused) {
    const { series, windows, impacts } = reused;
    return { series, groups, byReference, windows, rootByMember, impacts };
  }
  const series = quotaObservations(history, live, until, quotaOptions, refreshCache);
  const windows = quotaWindowHistory(series, turns, history, until, refreshCache);
  const impacts = turnQuotaLedger(series, turns, history, windows);
  estimateSharedQuota(windows, { groups: byReference, history, provider, impacts, pricedCache,
    desktopIntervals: quotaOptions?.desktopIntervals, refreshCache });
  splitWindowUsage(windows, byReference, history, provider, pricedCache);
  if (refreshCache) rememberMeasurements(refreshCache, history, live, quotaOptions, series, windows, impacts);
  return { series, groups, byReference, windows, rootByMember, impacts };
}

function rollingModelQuota(prompts, impacts, until) {
  const since = until - 30 * 86_400_000;
  const account = new Map();
  const projects = new Map();

  function add(groups, pool, label, readings) {
    const model = !label.model || label.model === '—' ? 'Sin modelo' : label.model;
    const effort = !label.effort || label.effort === '—' || label.effort === 'unspecified' ? null : label.effort;
    const key = JSON.stringify([pool, model, effort]);
    const group = groups.get(key) ?? { pool, model, effort, prompts: 0, fiveHours: [], weekly: [] };
    groups.set(key, group);
    group.prompts++;
    for (const field of ['fiveHours', 'weekly']) {
      const impact = readings[field];
      if (impact && isIsolatedObservation(impact)) group[field].push(impact.deltaPp);
      if (impact?.estimate) {
        group[field + 'EstimatedPp'] = (group[field + 'EstimatedPp'] ?? 0) + impact.estimate.pp;
      }
    }
  }

  function summarize(values, estimatedPp) {
    const measured = values.length;
    values.sort((a, b) => a - b);
    const median = measured ? (values[Math.floor((measured - 1) / 2)] + values[Math.floor(measured / 2)]) / 2 : null;
    return { median, measured, ...(estimatedPp != null ? { estimatedPp } : {}) };
  }

  const finish = groups => [...groups.values()].map(({ fiveHours, weekly, fiveHoursEstimatedPp, weeklyEstimatedPp, ...group }) =>
    ({ ...group, fiveHours: summarize(fiveHours, fiveHoursEstimatedPp), weekly: summarize(weekly, weeklyEstimatedPp) }));

  for (const prompt of prompts.values()) {
    if (prompt.time <= since || prompt.time > until) continue;
    const pools = prompt.byPool ? Object.entries(prompt.byPool) : prompt.pool ? [[prompt.pool, prompt]] : [];
    if (pools.length === 0) continue;
    const project = projects.get(prompt.projectReference) ?? new Map();
    projects.set(prompt.projectReference, project);
    const observations = impacts.get(prompt.reference) ?? [];
    for (const [pool, label] of pools) {
      const forBucket = minutes => observations.find(row => (row.pool ?? 'codex') === pool
        && row.minutes === minutes);
      const readings = { fiveHours: forBucket(300), weekly: forBucket(10080) };
      add(account, pool, label, readings);
      add(project, pool, label, readings);
    }
  }
  return { account: finish(account), projects: Object.fromEntries([...projects].map(([key, groups]) => [key, finish(groups)])) };
}

function localDailyTokens(history, until, provider, refreshCache) {
  const totals = new Map();
  const calls = refreshCache?.sameRequests ?? Array.from(history?.requests?.values?.() ?? []);
  const runs = refreshCache?.monthlyRuns;
  for (let i = 0; i < calls.length; i++) {
    const req = calls[i];
    if (req.scope !== 'same' || !Number.isFinite(req.time) || req.time > until) continue;
    const day = Math.floor(req.time / 86_400_000);
    const run = runs && matchingRun(runs, calls, i, history.turns.get(req.turn));
    if (run && Math.floor(run.earliest.time / 86_400_000) === day && Math.floor(run.latest.time / 86_400_000) === day) {
      if (run.tokens.total > 0) totals.set(day, (totals.get(day) ?? 0) + run.tokens.total);
      i += run.calls.length - 1;
      continue;
    }
    const usage = req.usage;
    const total = Number.isSafeInteger(usage.total_tokens) && usage.total_tokens >= 0
      ? usage.total_tokens : normalizeTokens(usage, provider).total;
    if (!(total > 0)) continue;
    totals.set(day, (totals.get(day) ?? 0) + total);
  }
  // Server buckets are UTC dates. Only format a date once per distinct day.
  const byDate = new Map();
  for (const [day, tokens] of totals) byDate.set(new Date(day * 86_400_000).toISOString().slice(0, 10), tokens);
  return byDate;
}

export function summarizeAccountUsage(accountUsage, history, until = Date.now(), provider = 'codex', refreshCache) {
  if (!accountUsage || typeof accountUsage !== 'object') return null;
  const rawBuckets = Array.isArray(accountUsage.dailyUsageBuckets) ? accountUsage.dailyUsageBuckets : [];
  const summary = accountUsage.summary ?? null;
  if (!summary && rawBuckets.length === 0) return null;

  const localByDate = rawBuckets.length ? refreshCache?.dailyTokens ?? localDailyTokens(history, until, provider, refreshCache) : null;
  if (localByDate && refreshCache) refreshCache.dailyTokens = localByDate;

  const cutoff30 = new Date(until - 30 * 86_400_000).toISOString().slice(0, 10);
  const cutoff7 = new Date(until - 7 * 86_400_000).toISOString().slice(0, 10);
  const dailyBuckets = rawBuckets
    .filter(row => row.startDate >= cutoff30)
    .map(row => {
      const serverTokens = Math.max(0, Math.round(row.tokens));
      const localTokens = Math.max(0, Math.round(localByDate.get(row.startDate) ?? 0));
      const delta = serverTokens - localTokens;
      const remoteTokens = delta > Math.max(100_000, serverTokens * 0.02) ? delta : 0;
      return { date: row.startDate, serverTokens, localTokens, remoteTokens };
    });

  function rollup(rows) {
    let serverTokens = 0, localTokens = 0, remoteTokens = 0;
    for (const row of rows) {
      serverTokens += row.serverTokens;
      localTokens += row.localTokens;
      remoteTokens += row.remoteTokens;
    }
    const remoteSharePct = serverTokens > 0 ? Math.round((remoteTokens / serverTokens) * 1000) / 10 : 0;
    return { serverTokens, localTokens, remoteTokens, remoteSharePct };
  }

  return {
    summary,
    last7d: rollup(dailyBuckets.filter(row => row.date >= cutoff7)),
    last30d: rollup(dailyBuckets),
    dailyBuckets,
  };
}

// Use the exact same accepted readings as the prompt profile. Price a prompt
// once, including its subagents, even when both quota windows are available.
function planSummary(prompts, series, groups, impacts, until, provider) {
  const cutoff = until - 30 * 86_400_000;
  const latest = new Map();
  for (const prompt of prompts.values()) {
    if (!(prompt.time > cutoff && prompt.time <= until)) continue;
    const pools = prompt.byPool ? Object.keys(prompt.byPool) : [prompt.pool];
    for (const pool of pools) {
      if (pool && prompt.time >= (latest.get(pool)?.time ?? -Infinity)) latest.set(pool, prompt);
    }
  }
  function price(prompt) {
    const { usd, pricedRequests, totalRequests } = prompt.usage().apiCost;
    return totalRequests > 0 && pricedRequests === totalRequests ? usd : null;
  }

  const readings = new Map();
  function observe(turn, impact) {
    const prompt = prompts.get(turn.reference);
    if (!prompt || prompt.time <= cutoff) return;
    const usd = price(prompt);
    if (!(usd > 0)) return;
    const { pool } = turn;
    const { minutes, plan } = impact;
    const key = `${pool}/${minutes}`;
    const row = readings.get(key) ?? { pool, minutes, plan, samples: 0, points: 0, usd: 0 };
    row.samples++;
    row.points += impact.deltaPp;
    row.usd += usd;
    readings.set(key, row);
  }
  const promptQuota = series ? promptQuotaProfile(series, groups, impacts, until, provider, observe) : [];
  const plan = {
    through: new Date(until).toISOString(),
    latest: Object.fromEntries([...latest].map(([pool, prompt]) => [pool, {
      at: new Date(prompt.time).toISOString(), usd: price(prompt.byPool?.[pool] ?? prompt),
      complete: prompt.durationMs !== null,
    }])),
    readings: [...readings.values()],
  };
  return { plan, promptQuota };
}

function projectNamesForReport(history) {
  const projectNames = new Map();
  for (const p of history.projects ?? []) {
    if (p?.reference && p?.name) projectNames.set(p.reference, p.folderMissing ? p.name + ' · carpeta ausente' : p.name);
  }
  return projectNames;
}

export function analyticsSummary(history, until, provider = 'codex', live = [], quotaOptions = undefined, prepared = undefined, options = undefined) {
  const refreshCache = options?.refreshCache;
  const sameRequests = refreshCache?.sameRequests ??
    [...history.requests.values()].filter(row => row.scope === 'same' && row.time <= until);
  if (refreshCache) refreshCache.sameRequests = sameRequests;
  const projectNames = projectNamesForReport(history);
  const sessionProjects = new Map();
  const sessionTitles = new Map();
  for (const s of history.sessionCatalog ?? []) {
    if (s?.reference && s?.projectReference) sessionProjects.set(s.reference, s.projectReference);
    if (s?.reference && (s.nativeTitle || s.title)) sessionTitles.set(s.reference, s.nativeTitle || s.title);
  }

  const pricedCache = options?.pricedCache ?? new WeakMap();
  const { series, groups, windows: measuredWindows, impacts, rootByMember } =
    prepared ?? prepareQuotaReport(history, until, provider, live, quotaOptions, pricedCache);
  const hasAnyQuota = [...series.values()].some(v => (Array.isArray(v) ? v.length : v.samples.length) >= 2);
  const resolveTurnRoot = key => rootByMember.get(key) ?? key;
  const turnQuotaMap = new Map();
  const windowPrompts = new Map();
  for (const group of groups) {
    const { turn, requests, sent, messages, quotaTurn, requestsByPool, started, knownEnd } = group;
    const { reference, session, question, firstRequest } = quotaTurn;
    if (quotaTurn.pool) turnQuotaMap.set(reference, impacts.get(reference));
    if (!question) continue;
    function describeCalls(calls, pool) {
      const main = calls.find(req => req.turn === reference) ?? calls[0];
      const source = history.turns.get(main?.turn) ?? turn;
      // A prompt can appear in several rollups. Price only visible history once.
      let usage = refreshCache?.promptUsage.get(calls);
      return {
        model: resolveReqModel(main ?? {}, source),
        effort: resolveReqEffort(main ?? {}, source),
        skills: interactionSkills(group, history, until, pool),
        usage() {
          if (!usage) {
            usage = promptUsage(calls, turn, history, provider, pricedCache);
            refreshCache?.promptUsage.set(calls, usage);
          }
          return usage;
        },
      };
    }
    windowPrompts.set(reference, {
      reference, session, time: sent ?? firstRequest, preview: messages[0]?.preview,
      durationMs: started !== null && knownEnd !== null && knownEnd >= started ? knownEnd - started : null,
      chatTitle: sessionTitles.get(session) ?? 'Chat local',
      projectReference: projectNames.has(sessionProjects.get(session)) ? sessionProjects.get(session) : '',
      project: projectNames.get(sessionProjects.get(session)) ?? 'Sin proyecto',
      ...describeCalls(requests),
      byPool: requestsByPool?.size > 1
        ? Object.fromEntries(quotaTurn.knownPools.map(pool => [pool, describeCalls(requestsByPool.get(pool), pool)]))
        : undefined,
      pool: quotaTurn.pool,
      desktopEstimate: provider === 'claude' ? impacts.get(reference)?.find(i => i.estimate?.method === 'desktop-api')?.estimate : undefined,
    });
  }

  const officialUsage = options?.accountUsage
    ? summarizeAccountUsage(options.accountUsage, history, until, provider, refreshCache)
    : null;
  return {
    catalog: pricingCatalogStatus(),
    modelHistory30d: rollingModelQuota(windowPrompts, impacts, until),
    ...planSummary(windowPrompts, hasAnyQuota ? series : null, groups, impacts, until, provider),
    quotaCalibration: hasAnyQuota ? empiricalWeeklyCalibration(series) : [],
    ...(officialUsage ? { accountUsage: officialUsage } : {}),
    periods: buildPeriodRollups(sameRequests, {
      history, until, provider, projectNames, sessionProjects, sessionTitles,
      turnQuotaMap, resolveTurnRoot, measuredWindows, windowPrompts, pricedCache,
      desktopLean: Boolean(options?.desktopLean), refreshCache,
    }).periods,
  };
}

function actorKey(request, reference, history) {
  return request.turn === reference ? reference : history.turns.get(request.turn)?.agentReference ?? request.turn;
}

function interactionCalls(reference, requests, history, provider, quotaTurn, quota) {
  const actors = new Map();
  const poolOwners = new Map();
  const labels = new Map();
  const labelsByTurn = new Map();
  let allPoolsKnown = true;
  let subagentCount = 0;
  for (const request of requests) {
    const turn = history.turns.get(request.turn);
    const main = request.turn === reference;
    const key = actorKey(request, reference, history);
    if (!actors.has(key)) {
      const kind = main ? 'main' : turn?.agentReference ? 'subagent' : 'related';
      if (kind === 'subagent') subagentCount++;
      actors.set(key, {
        label: main ? 'Agente principal' : turn?.agentName ||
          (kind === 'subagent' ? 'Subagente ' + subagentCount : 'Ejecución vinculada'),
        kind,
        requests: [], models: new Set(),
      });
    }
    const actor = actors.get(key);
    actor.requests.push(request);
    actor.models.add(resolveReqModel(request, turn));
    labels.set(request, actor.label);
    labelsByTurn.set(request.turn, actor.label);
    const pool = provider === 'antigravity' ? antigravityRequestPool(request, turn)
      : provider === 'claude' ? 'claude' : 'codex';
    if (!pool) allPoolsKnown = false;
    if (!poolOwners.has(pool)) poolOwners.set(pool, new Set());
    poolOwners.get(pool).add(key);
  }
  const separatePools = allPoolsKnown && poolOwners.size > 1;
  const activity = [...actors].map(([key, actor]) => ({
    label: actor.label, kind: actor.kind, models: [...actor.models], calls: actor.requests.length,
    firstAt: new Date(actor.requests[0].time).toISOString(),
    lastAt: new Date(actor.requests.at(-1).time).toISOString(),
    tokens: summarizeRequests(actor.requests, provider),
    quota: separatePools && actors.size > 1 ? quota.filter(impact => {
      const owners = poolOwners.get(impact.pool);
      return owners?.size === 1 && owners.has(key) && isIsolatedObservation(impact);
    }) : [],
  }));
  const tools = [...quotaTurn.members].flatMap(key => [...(history.turns.get(key)?.tools?.values() ?? [])]
    .filter(tool => tool.time <= quotaTurn.until)
    .map(tool => ({ ...tool, actor: labelsByTurn.get(key) ?? (key === reference ? 'Agente principal' : 'Ejecución vinculada') })));
  tools.sort((a, b) => a.time - b.time);
  return {
    activity, labels, quota, observedTools: tools.length,
    tools: tools.slice(-50).map(tool => ({ name: tool.name, actor: tool.actor, at: new Date(tool.time).toISOString() })),
  };
}

// Deduplicate within a prompt after selecting the relevant pool. The chat
// and project hierarchy expose only these four fields.
function interactionSkills(group, history, until, skillPool = group.quotaTurn.pool) {
  const { quotaTurn, skillOwners } = group;
  const events = [];
  for (const key of quotaTurn.members) {
    const member = history.turns.get(key);
    if (member?.scope !== 'same' || !member.skills?.length) continue;
    const owner = skillOwners ? skillOwners.get(key) : skillPool;
    for (const { pool, ...skill } of member.skills) {
      if (skillPool && (pool ?? owner) !== skillPool) continue;
      if (skill.time <= until) events.push(skill);
    }
  }
  if (!events.length) return undefined;
  return mergeSkills(events).map(({ name, time, origin, evidence }) =>
    ({ name, at: new Date(time).toISOString(), origin, evidence }));
}

function interactionRow(group, quota, context) {
  const { history, provider, until, bySession, summariesOnly, pricedCache } = context;
  const { turn, messages, started, sent, knownEnd, requests, quotaTurn } = group;
  const { reference, members, question, firstRequest: firstActivity, lastRequest: lastActivity } = quotaTurn;
  // A mixed prompt embeds live quota in each child row. Only its individual
  // children can safely reuse the display fields independent of the meter.
  const rows = summariesOnly && bySession && !(group.requestsByPool?.size > 1) ? context.refreshCache?.chatRows : null;
  const cached = rows?.get(requests);
  if (cached) return { ...cached, quota };
  const firstMain = requests.find(request => request.turn === reference);
  // A partial Codex history can start with a response, before a turn_context is available.
  // A delegated call's effort belongs to the agent, never to the prompt's heading.
  let efforts = turn?.efforts ?? [];
  if (provider === 'antigravity' && requests.length) {
    efforts = [...new Set(requests.map(req => resolveReqEffort(req, history.turns.get(req.turn))).filter(e => e !== 'unspecified'))];
  } else if (provider === 'codex' && !efforts.length) {
    efforts = [...new Set(requests.filter(req => req.turn === reference && req.effort).map(req => req.effort))];
  }
  const confirmedMessages = messages.length || (question ? 1 : 0);
  const pricedAll = interactionPrices(requests, turn, history, provider, pricedCache);
  const summary = summarizeRequests(requests, provider);
  const apiCost = aggregateCosts(pricedAll, summary.tokenComposition);
  const recentSliceStart = Math.max(0, requests.length - 80);
  const calls = bySession && !summariesOnly ? interactionCalls(reference, requests, history, provider, quotaTurn, quota) : null;
  const firstText = question && !summariesOnly ? messageFullText(messages[0]) : undefined;
  const promptFullText = question && !summariesOnly ? firstText ?? messages[0]?.preview : undefined;
  const detail = {
    reference,
    kind: question ? 'question' : 'other',
    skills: bySession && question ? interactionSkills(group, history, until) : undefined,
    sentAt: sent === null ? null : new Date(sent).toISOString(),
    messageCount: confirmedMessages,
    messages: bySession && question ? messages.map((message, index) => {
      const row = { sentAt: new Date(message.time).toISOString(), preview: message.preview };
      if (!summariesOnly) {
        const fullText = index === 0 ? firstText : messageFullText(message);
        if (fullText) row.fullText = fullText;
        if (message.truncated) row.truncated = true;
      }
      return row;
    }) : undefined,
    promptPreview: question ? messages[0]?.preview : undefined,
    ...(promptFullText ? { promptFullText } : {}),
    firstRequestAt: requests.length ? new Date(firstActivity).toISOString() : null,
    lastRequestAt: new Date(lastActivity).toISOString(),
    startedAt: started !== null && started <= until ? new Date(started).toISOString() : null,
    endedAt: knownEnd === null ? null : new Date(knownEnd).toISOString(),
    status: knownEnd === null ? 'end-unobserved' : turn?.outcome,
    durationMs: knownEnd === null ? null : members.size > 1 && started !== null ? knownEnd - started : turn?.durationMs ?? null,
    configuredModels: provider === 'antigravity' && requests.length
      ? [...new Set(requests.map(req => resolveReqModel(req, history.turns.get(req.turn))))]
      : turn?.models ?? [],
    reasoningEfforts: efforts,
    ...(provider === 'antigravity' ? { quotaPools: quotaTurn.knownPools } : {}),
    ...summary,
    apiCost,
    additionalRequests: requests.length - Number(Boolean(firstMain)),
    childRequests: requests.filter(request => request.turn !== reference).length,
    ...(calls ? {
      activity: calls.activity,
      ...(provider === 'codex' || provider === 'claude' ? { toolCalls: calls.tools, observedTools: calls.observedTools } : {}),
    } : {}),
    requests: summariesOnly ? undefined : requests.slice(recentSliceStart).map((request, idx) => {
      const priced = pricedAll[recentSliceStart + idx];
      const { composition, observedContext } = normalizeTokens(request.usage, provider);
      return {
        at: new Date(request.time).toISOString(), usage: request.usage,
        contextTokens: observedContext,
        ...(calls ? {
          tokenComposition: composition,
          actor: calls.labels.get(request),
          model: resolveReqModel(request, history.turns.get(request.turn)),
          effort: resolveReqEffort(request, history.turns.get(request.turn)),
        } : {}),
        ...(priced?.available ? {
          costUsd: priced.usd,
          tier: priced.tier,
        } : {}),
        ...(question ? {
          kind: request.turn !== reference ? 'related'
            : request === firstMain ? 'first' : 'followup',
        } : {}),
      };
    }),
  };
  // Most turns occupy one pool. Only emit extra rows for mixed turns, including
  // their scoped calls, so a deferred detail and the lean table agree.
  if (group.requestsByPool?.size > 1 && quotaTurn.knownPools.length) {
    detail.byPool = Object.fromEntries(quotaTurn.knownPools.map(pool => {
      const subset = group.requestsByPool.get(pool);
      const part = { ...group, requests: subset, requestsByPool: null,
        quotaTurn: { ...quotaTurn, pool, pools: [pool], knownPools: [pool], firstRequest: subset[0].time, lastRequest: subset.at(-1).time } };
      return [pool, interactionRow(part, quota.filter(impact => impact.pool === pool), context)];
    }));
  }
  rows?.set(requests, detail);
  return { ...detail, quota };
}

export function interactionDetail(history, prepared, provider, reference) {
  const group = prepared.byReference.get(reference);
  if (!group) return null;
  return {
    ...interactionRow(group, comparedQuota(history, prepared, provider, group, actorKey), {
      history, provider, until: group.quotaTurn.until, bySession: true, summariesOnly: false,
    }),
    session: group.quotaTurn.session ?? undefined,
  };
}

export function interactionSummary(history, since, until, live = [], bySession = false, quotaOptions = undefined,
  prepared = undefined, { summariesOnly = false, pricedCache = new WeakMap(), refreshCache } = {}) {
  const provider = quotaOptions?.provider ?? (quotaOptions?.buckets ? 'antigravity' : 'codex');
  const roots = new Map();
  const { groups, windows, impacts } = prepared ?? prepareQuotaReport(history, until, provider, live, quotaOptions, pricedCache);
  const interactions = [];
  const context = { history, provider, until, bySession, summariesOnly, pricedCache, refreshCache };
  for (const group of groups) {
    const { knownEnd, quotaTurn } = group;
    if (bySession && quotaTurn.session !== history.selectedSession) continue;
    if (!bySession && Math.max(quotaTurn.lastRequest, knownEnd ?? -Infinity) <= since) continue;
    if (bySession && !summariesOnly) {
      for (const member of quotaTurn.members) roots.set(member, quotaTurn.reference);
    }
    interactions.push(interactionRow(group, impacts.get(quotaTurn.reference) ?? [], context));
  }
  interactions.sort((left, right) => (right.sentAt ?? right.lastRequestAt).localeCompare(left.sentAt ?? left.lastRequestAt));
  const questions = interactions.filter(row => row.kind === 'question');
  const other = interactions.filter(row => row.kind === 'other');

  let sessionModelComparison, sessionPeriods;
  if (bySession && history.selectedSession && !summariesOnly) {
    const turnQuotaMap = new Map(interactions.map(t => [t.reference, t.quota]));
    const sessionRequests = [...history.requests.values()].filter(req =>
      req.scope === 'same' && req.time <= until && roots.has(req.turn));
    const chat = history.sessionCatalog?.find(s => s.reference === history.selectedSession);
    const report = buildPeriodRollups(sessionRequests, {
      history, until, provider, turnQuotaMap, pricedCache, sessionOnly: true,
      projectNames: projectNamesForReport(history),
      sessionProjects: new Map([[history.selectedSession, chat?.projectReference]]),
      sessionTitles: new Map([[history.selectedSession, chat?.nativeTitle || chat?.title]]),
      resolveTurnRoot: key => roots.get(key) ?? key,
    });
    sessionModelComparison = report.sessionModelComparison;
    sessionPeriods = report.periods;
  }

  return {
    observedTurns: interactions.length, observedQuestions: questions.length, observedOtherTurns: other.length,
    turns: bySession ? [...questions, ...other] : [...questions.slice(0, 50), ...other.slice(0, 50)],
    sessions: bySession ? sessionOptions(history, until) : undefined,
    projects: bySession ? history.projects : undefined,
    selectedSession: bySession ? history.selectedSession : undefined,
    through: bySession && history.selectedSession ? new Date(until).toISOString() : undefined,
    sessionModelComparison,
    sessionPeriods,
    sessionQuotaHistory: bySession && history.selectedSession
      ? sessionQuotaHistory(windows, history.selectedSession)
      : undefined,
  };
}

function sessionOptions(history, until) {
  const active = new Set();
  const titles = new Map();
  for (const turn of history.turns.values()) {
    if (!turn.session || !isQuestion(turn)) continue;
    const lastActivity = turn.last ?? turn.started;
    if (turn.ended == null && Number.isFinite(lastActivity) && lastActivity <= until && until - lastActivity < 120_000)
      active.add(turn.session);
    for (const message of turn.messages?.values() ?? []) {
      if (message.preview && message.time <= until && message.time > (titles.get(turn.session)?.time ?? -Infinity))
        titles.set(turn.session, message);
    }
  }
  return history.sessionCatalog.map(session => ({
    ...session, ...(active.has(session.reference) ? { recentlyActive: true } : {}), title: session.nativeTitle ?? titles.get(session.reference)?.preview,
  }));
}
