// Public analytics & interaction report facade for passive collectors.
// Composes interaction-quota, quota-explorer, cost-analytics, and pricing without provider I/O.

import {
  antigravityRequestPool, empiricalWeeklyCalibration, quotaObservations, quotaWindowHistory,
  sessionQuotaHistory, turnQuotaLedger,
} from './interaction-quota.mjs';
import { aggregateCosts, priceRequest, pricingCatalogStatus } from './pricing.mjs';
import { promptQuotaProfile } from './quota-explorer.mjs';
import {
  buildModelEffortComparison, buildPeriodRollups, isQuestion,
  modelEffortLabels, requestTokens, resolveReqEffort, resolveReqModel, summarizeRequests,
} from './cost-analytics.mjs';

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
    if (!live.resetsAt) {
      changes.push({ ...detail, status: 'window-unverified' });
    } else {
      const oldReset = old.resetsAt ? Date.parse(old.resetsAt) : NaN;
      const liveReset = Date.parse(live.resetsAt);
      const freshWindowStart = old.usedPercent === 0 && live.usedPercent > 0
        && Number.isFinite(liveReset) && liveReset > to
        && (!Number.isFinite(oldReset) || oldReset <= to
          || (liveReset >= oldReset && (liveReset - oldReset) <= (to - from) + 120_000));
      if (!old.resetsAt && !freshWindowStart) {
        changes.push({ ...detail, status: 'window-unverified' });
      } else if ((!freshWindowStart && !sameWindowEnd(old.resetsAt, live.resetsAt, to)) || live.usedPercent < old.usedPercent) {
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
    : provider === 'claude' ? ['claude']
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

export function prepareQuotaReport(history, until, provider, live, quotaOptions) {
  const series = quotaObservations(history, live, until, quotaOptions);
  const groups = interactionGroups(history, -Infinity, until)
    .map(group => quotaGroup(group, history, provider, until)).filter(Boolean);
  const turns = groups.map(group => group.quotaTurn);
  const windows = quotaWindowHistory(series, turns, history, until);
  const rootByMember = new Map(turns.flatMap(turn => [...turn.members].map(member => [member, turn.reference])));
  return { series, groups, windows, rootByMember, impacts: turnQuotaLedger(series, turns, history, windows) };
}

export function analyticsSummary(history, until, provider = 'codex', live = [], quotaOptions = undefined, prepared = undefined, options = undefined) {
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

  const { series, groups, windows: measuredWindows, impacts, rootByMember } =
    prepared ?? prepareQuotaReport(history, until, provider, live, quotaOptions);
  const hasAnyQuota = [...series.values()].some(v => (Array.isArray(v) ? v.length : v.samples.length) >= 2);
  const resolveTurnRoot = key => rootByMember.get(key) ?? key;
  const turnQuotaMap = new Map();
  const windowPrompts = new Map();
  for (const { turn, requests, sent, messages, quotaTurn } of groups) {
    const { reference, session, question, firstRequest } = quotaTurn;
    if (quotaTurn.pool) turnQuotaMap.set(reference, impacts.get(reference));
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

  const labels = modelEffortLabels(sameRequests, history, resolveTurnRoot);
  const pricedCache = new WeakMap();
  const periodOpts = { desktopLean: Boolean(options?.desktopLean) };
  return {
    catalog: pricingCatalogStatus(),
    promptQuota: hasAnyQuota ? promptQuotaProfile(series, groups, impacts, until, provider) : [],
    quotaCalibration: hasAnyQuota ? empiricalWeeklyCalibration(series) : [],
    periods: buildPeriodRollups(
      sameRequests, history, until, provider, projectNames, sessionProjects, sessionTitles,
      turnQuotaMap, resolveTurnRoot, measuredWindows, windowPrompts, labels, pricedCache, periodOpts,
    ),
  };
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
    const key = main ? reference : turn?.agentReference ?? request.turn;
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
      return owners?.size === 1 && owners.has(key) && impact.status === 'observed' && !impact.fluctuated;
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

function interactionRow(group, history, provider, until, bySession, quota, summariesOnly) {
  const { turn, messages, started, sent, knownEnd, requests, quotaTurn } = group;
  const { reference, members, question, firstRequest: firstActivity, lastRequest: lastActivity } = quotaTurn;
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
  const calls = bySession && !summariesOnly ? interactionCalls(reference, requests, history, provider, quotaTurn, quota) : null;
  const detail = {
    reference,
    kind: question ? 'question' : 'other',
    sentAt: sent === null ? null : new Date(sent).toISOString(),
    messageCount: confirmedMessages,
    messages: bySession && question ? messages.map(message => ({
      sentAt: new Date(message.time).toISOString(),
      preview: message.preview,
      ...(!summariesOnly && message.fullText ? { fullText: message.fullText } : {}),
    })) : undefined,
    promptPreview: question ? messages[0]?.preview : undefined,
    ...(!summariesOnly && question && (messages[0]?.fullText ?? messages[0]?.preview)
      ? { promptFullText: messages[0]?.fullText ?? messages[0]?.preview }
      : {}),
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
    ...(calls ? {
      activity: calls.activity,
      ...(provider === 'codex' || provider === 'claude' ? { toolCalls: calls.tools, observedTools: calls.observedTools } : {}),
    } : {}),
    requests: summariesOnly ? undefined : requests.slice(recentSliceStart).map((request, idx) => {
      const priced = pricedAll[recentSliceStart + idx];
      return {
        at: new Date(request.time).toISOString(), usage: request.usage,
        ...(calls ? {
          actor: calls.labels.get(request),
          model: resolveReqModel(request, history.turns.get(request.turn)),
        } : {}),
        ...(priced?.available ? {
          costUsd: priced.usd,
          tier: priced.tier,
          contextTokens: priced.contextTokens,
        } : {}),
        ...(question ? {
          kind: request.turn !== reference ? 'related'
            : request === firstMain ? 'first' : 'followup',
        } : {}),
      };
    }),
  };
  return { ...detail, quota };
}

export function interactionDetail(history, prepared, provider, reference) {
  const group = prepared.groups.find(entry => entry.quotaTurn.reference === reference);
  if (!group) return null;
  return {
    ...interactionRow(group, history, provider, group.quotaTurn.until, true, prepared.impacts.get(reference) ?? [], false),
    session: group.quotaTurn.session ?? undefined,
  };
}

export function interactionSummary(history, since, until, live = [], bySession = false, quotaOptions = undefined,
  prepared = undefined, { summariesOnly = false } = {}) {
  const provider = quotaOptions?.provider ?? (quotaOptions?.buckets ? 'antigravity' : 'codex');
  const roots = new Map();
  const { groups, windows, impacts } = prepared ?? prepareQuotaReport(history, until, provider, live, quotaOptions);
  const interactions = [];
  for (const group of groups) {
    const { knownEnd, quotaTurn } = group;
    if (bySession && quotaTurn.session !== history.selectedSession) continue;
    if (!bySession && Math.max(quotaTurn.lastRequest, knownEnd ?? -Infinity) <= since) continue;
    if (bySession) {
      for (const member of quotaTurn.members) roots.set(member, quotaTurn.reference);
    }
    interactions.push(interactionRow(group, history, provider, until, bySession,
      impacts.get(quotaTurn.reference) ?? [], summariesOnly));
  }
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
    const resolveRoot = key => roots.get(key) ?? key;
    const labels = modelEffortLabels(sessionRequests, history, resolveRoot);
    sessionModelComparison = buildModelEffortComparison(sessionRequests, history, provider, turnQuotaMap, resolveRoot, labels).byModelEffort;
  }

  return {
    observedTurns: interactions.length, observedQuestions: questions.length, observedOtherTurns: other.length,
    turns: bySession ? [...questions, ...other] : [...questions.slice(0, 50), ...other.slice(0, 50)],
    sessions: bySession ? sessionOptions(history, until) : undefined,
    projects: bySession ? history.projects : undefined,
    selectedSession: bySession ? history.selectedSession : undefined,
    sessionModelComparison,
    sessionQuotaHistory: bySession && history.selectedSession
      ? sessionQuotaHistory(windows, history.selectedSession)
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
