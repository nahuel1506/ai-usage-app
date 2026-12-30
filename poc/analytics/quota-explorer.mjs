// Pure quota window exploration, rankings, and typical prompt quota profile calculations.
// Isolated from providers and I/O; operates strictly on normalized quota windows and prompt maps.

import { antigravityRequestPool, isIsolatedObservation, quotaWindowDates, summarizeQuotaWindow } from './interaction-quota.mjs';
import { AGY_REPLICA_JITTER_PP } from './quota-periods.mjs';

export function localDayKey(ms) {
  const d = new Date(ms);
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

export function localDayLabel(ms) {
  const d = new Date(ms);
  return `${String(d.getDate()).padStart(2, '0')}/${String(d.getMonth() + 1).padStart(2, '0')}`;
}

export function localHourKey(ms) {
  const d = new Date(ms);
  return `${localDayKey(ms)}T${String(d.getHours()).padStart(2, '0')}`;
}

export function localHourLabel(ms) {
  const d = new Date(ms);
  return `${String(d.getHours()).padStart(2, '0')}h`;
}

export function antigravityPool(modelName) {
  return antigravityRequestPool({ model: modelName });
}

export function pickQuotaObservation(quotaList, minutes, provider, modelName) {
  if (!Array.isArray(quotaList)) return null;
  const preferredPool = provider === 'antigravity'
    ? antigravityPool(modelName)
    : null;
  if (provider === 'antigravity' && !preferredPool) return null;
  const match = quotaList.find(q =>
    q.minutes === minutes && (preferredPool === null || q.pool === preferredPool));
  return match && isIsolatedObservation(match) ? match : null;
}

export function pickQuotaDelta(quotaList, minutes, provider, modelName) {
  return pickQuotaObservation(quotaList, minutes, provider, modelName)?.deltaPp ?? null;
}

function promptForWindow(prompt, pool) {
  return prompt?.byPool?.[pool] ? { ...prompt, ...prompt.byPool[pool], pool } : prompt;
}

// A week can begin before the chosen range. Index its prompts only, then look up
// their short readings in full history. Never repeat one reading across resets.
function shortReadingsForWeeks(weeks, windows, prompts) {
  const byPool = new Map();
  if (!weeks.length) return byPool;
  for (const week of weeks) {
    if (!byPool.has(week.pool)) byPool.set(week.pool, new Map());
    const index = byPool.get(week.pool);
    for (const { reference, spansWindowReset } of week.records) {
      if (!prompts.has(reference)) continue;
      index.set(reference, spansWindowReset || index.has(reference) ? null : { week });
    }
  }
  for (const window of windows) {
    const index = byPool.get(window.pool);
    if (!index || window.minutes !== 300) continue;
    for (const record of window.records) {
      const entry = index.get(record.reference);
      if (!entry) continue;
      const { week } = entry;
      if (entry.block || record.spansWindowReset || window.start >= week.end || window.end <= week.start ||
          (week.plan && window.plan && week.plan !== window.plan)) {
        index.set(record.reference, null);
      } else entry.block = record;
    }
  }
  return byPool;
}

function quotaProjects(window, records, prompts, shortByTurn) {
  const short = window.minutes === 300;
  const weekly = short ? window.weekly ?? [] : [{ ...window, records }];
  const weekRecords = weekly.map(part => new Map(part.records.map(row => [row.reference, row])));
  const projects = new Map();
  for (const record of records) {
    const prompt = prompts.get(record.reference);
    const key = prompt.projectReference ?? prompt.project;
    if (!projects.has(key)) {
      projects.set(key, { project: prompt.project, projectReference: prompt.projectReference, chats: new Map() });
    }
    const { chats } = projects.get(key);
    const chat = chats.get(prompt.session) ?? { session: prompt.session, title: prompt.chatTitle, records: [] };
    chats.set(prompt.session, chat);
    chat.records.push(record);
  }

  const totals = rows => {
    const shortTotal = short ? summarizeQuotaWindow(window.usedPct, rows) : null;
    const weekParts = weekly.map((part, i) => ({
      resetsAt: new Date(part.time).toISOString(),
      ...summarizeQuotaWindow(part.usedPct, rows.map(r => weekRecords[i].get(r.reference)).filter(Boolean)),
    })).filter(p => p.activities);
    const week = weekParts.length === 1 ? weekParts[0] : null;
    return {
      prompts: rows.length,
      estimated5hPp: shortTotal?.estimatedPp,
      estimatedWeekPp: week?.estimatedPp,
      drop5h: shortTotal?.deltaPp ?? null,
      exact5hPp: shortTotal?.exactPp ?? 0, partial5hPp: shortTotal?.partialPp ?? 0,
      dropWeek: week?.deltaPp ?? null,
      exactWeekPp: week?.exactPp ?? 0, partialWeekPp: week?.partialPp ?? 0,
      weekDrops: weekParts.map(p => ({ resetsAt: p.resetsAt, deltaPp: p.deltaPp })),
    };
  };
  const byDrop = (a, b) => (b.drop5h ?? -1) - (a.drop5h ?? -1) || (b.dropWeek ?? -1) - (a.dropWeek ?? -1);
  return [...projects.values()].map(({ project, projectReference, chats }) => ({
    project, projectReference, ...totals([...chats.values()].flatMap(c => c.records)),
    chats: [...chats.values()].map(({ session, title, records: rows }) => ({
      session, title, ...totals(rows),
      items: rows.map(row => {
        const prompt = promptForWindow(prompts.get(row.reference), window.pool);
        const skills = prompt.skills?.filter(skill => {
          const time = Date.parse(skill.at);
          return time >= window.start && time < window.end;
        });
        const usage = row.usage ?? prompt.usage?.();
        const price = usage?.apiCost;
        const weeks = weekRecords.map((m, i) => ({ impact: m.get(row.reference), period: weekly[i] }))
          .filter(({ impact }) => impact);
        const week = weeks.length === 1 ? weeks[0].impact : null;
        // Keep the short reading on the prompt only. A weekly total cannot combine independent resets.
        const block = short ? row : shortByTurn?.get(row.reference)?.block;
        return {
          reference: row.reference,
          at: new Date(prompt.time).toISOString(),
          preview: prompt.preview || 'Prompt sin vista previa',
          skills: skills?.length ? skills : undefined,
          model: prompt.model, effort: prompt.effort, steps: usage?.observedRequests ?? prompt.steps,
          tokens: usage ? usage.tokenSamples ? usage.tokensObserved : null : prompt.tokens,
          tokenSamples: usage?.tokenSamples,
          apiCost: price && { usd: price.usd, pricedRequests: price.pricedRequests, totalRequests: price.totalRequests,
            ...(price.breakdown && { breakdown: price.breakdown }),
            ...(price.missingReasons && { missingReasons: price.missingReasons }) },
          durationMs: prompt.durationMs ?? null,
          estimated5hPp: block?.estimate?.pp, estimatedWeekPp: week?.estimate?.pp,
          estimate5h: block?.estimate, estimateWeek: week?.estimate,
          drop5h: block?.deltaPp ?? null,
          dropWeek: week?.deltaPp ?? null,
          status5h: block?.status ?? 'unavailable', statusWeek: week?.status ?? 'unavailable',
          weekDrops: weeks.length > 1 ? weeks.map(({ impact, period }) => ({
            resetsAt: new Date(period.time).toISOString(), status: impact.status, deltaPp: impact.deltaPp,
          })) : undefined,
        };
      }).sort((a, b) => byDrop(a, b) || b.at.localeCompare(a.at)),
    })).sort((a, b) => byDrop(a, b) || b.prompts - a.prompts),
  })).sort((a, b) => byDrop(a, b) || b.prompts - a.prompts);
}

// A reading span seen by several prompts still represents one increase. Subtract
// already measured intervals before describing the remainder. Never split it by tokens.
function coveredQuota(spans) {
  let end = 0, total = 0;
  for (const [left, right] of spans.sort((a, b) => a[0] - b[0])) {
    total += Math.max(0, right - Math.max(left, end));
    end = Math.max(end, right);
  }
  return total;
}

function unassignedReasons(window, records, rest) {
  const measured = [], shared = [];
  let sharedTurns = 0, simultaneousTurns = 0, missingReadings = 0, crossedResets = 0;
  for (const record of records) {
    const { impact, deltaPp, status } = record;
    if (record.spansWindowReset || impact?.crossedReset) crossedResets++;
    else if (!Number.isFinite(deltaPp)) {
      if (status === 'shared') {
        sharedTurns++;
        if (record.simultaneous) simultaneousTurns++;
      } else if (status === 'unavailable' || status === 'coverage-incomplete') missingReadings++;
    }
    if (impact?.ranges && Number.isFinite(deltaPp)) {
      for (const { before, after } of impact.ranges) measured.push([before.usedPercent, after.usedPercent]);
      continue;
    }
    const left = impact?.before?.usedPercent;
    const right = impact?.after?.usedPercent;
    if (!(Number.isFinite(left) && Number.isFinite(right) && left >= 0 && right > left && right <= window.usedPct)) continue;
    if (Number.isFinite(deltaPp)) measured.push([left, right]);
    else if (status === 'shared' && impact.otherTurns > 0 && !impact.fluctuated && !record.spansWindowReset && !impact.crossedReset)
      shared.push([left, right]);
  }
  const round = n => Number(Math.max(0, n).toFixed(2));
  // With a non-monotonic meter, quota ranges are not a reliable partition.
  const samples = window.samples ?? [];
  const monotonic = samples.every((s, i) => Number.isFinite(s.usedPercent) && s.accountComparable !== false &&
    (!i || s.usedPercent >= samples[i - 1].usedPercent));
  // Replica jitter does not erase the balance already observed at the start.
  // Compare to the running peak, so several small drops cannot hide a reset.
  let peak = 0;
  const knownStart = monotonic || samples.every(s => {
    if (s.source !== 'agy-cli' || s.accountComparable === false || !Number.isFinite(s.usedPercent)) return false;
    peak = Math.max(peak, s.usedPercent);
    return peak - s.usedPercent <= AGY_REPLICA_JITTER_PP;
  });
  const initialPp = knownStart ? round(Math.min(rest, samples[0]?.usedPercent ?? 0)) : 0;
  const sharedPp = monotonic && shared.length
    ? round(Math.min(rest - initialPp, coveredQuota([...measured, ...shared]) - coveredQuota(measured))) : 0;
  return { sharedTurns, simultaneousTurns, missingReadings, crossedResets, initialPp, sharedPp, unknownPp: round(rest - initialPp - sharedPp) };
}

export function quotaExplorer(windows, prompts, since, until, { includeBlocks = true } = {}) {
  const relevant = windows.filter(w => w.end > since && w.start <= until && (w.usedPct > 0 || w.active));
  const questions = w => w.records.filter(r => prompts.has(r.reference));
  const report = (w, records) => {
    const total = summarizeQuotaWindow(w.usedPct, records);
    return { ...quotaWindowDates(w), ...total, attributedDropPp: total.deltaPp, prompts: records.length,
      ...(until < w.end && { through: new Date(until).toISOString() }),
      ...(w.plan ? { plan: w.plan } : {}),
      ...(total.unassignedPp > 0 ? { unassignedReasons: unassignedReasons(w, records, total.unassignedPp) } : {}) };
  };
  const weekWindows = relevant.filter(w => w.minutes === 10080);
  const shortByPool = shortReadingsForWeeks(weekWindows, windows, prompts);
  const weeks = weekWindows.map(w => {
    const records = questions(w);
    const weeklyProjects = quotaProjects(w, records, prompts, shortByPool.get(w.pool));
    return {
      window: w, records, covered: new Set(),
      data: { ...report(w, records), hasOfficialWeek: true, weeklyProjects, blocks5h: [] },
    };
  });
  const usedRefs = new Set(weeks.flatMap(w => w.records.map(r => `${w.window.pool}\0${r.reference}`)));
  const fallbackByKey = new Map();
  const fallbackFor = (pool, time) => {
    const date = new Date(time);
    date.setDate(date.getDate() - (date.getDay() + 6) % 7);
    date.setHours(0, 0, 0, 0);
    const start = date.getTime();
    const key = `${pool}\0${start}`;
    const existing = fallbackByKey.get(key);
    if (existing) return existing;
    date.setDate(date.getDate() + 7);
    const window = { pool, minutes: 10080, start, end: date.getTime(), time: date.getTime(), active: false, usedPct: 0 };
    const fallback = {
      window, records: [], covered: new Set(),
      data: { ...quotaWindowDates(window), hasOfficialWeek: false, usedPct: null, blocks5h: [] },
    };
    fallbackByKey.set(key, fallback);
    weeks.push(fallback);
    return fallback;
  };

  for (const w of relevant.filter(w => w.minutes === 300)) {
    const records = questions(w);
    const parent = weeks.find(week => week.data.hasOfficialWeek && week.window.pool === w.pool
      && week.window.start < w.end && week.window.end > w.start) ?? fallbackFor(w.pool, w.start);
    const projects = quotaProjects(w, records, prompts);
    parent.data.blocks5h.push({ ...report(w, records), projects });
    for (const record of records) {
      parent.covered.add(record.reference);
      usedRefs.add(`${w.pool}\0${record.reference}`);
    }
  }
  for (const prompt of prompts.values()) {
    if (prompt.time <= since || prompt.time > until) continue;
    const pools = prompt.byPool ? Object.keys(prompt.byPool) : [prompt.pool ?? 'sin_grupo'];
    for (const pool of pools) {
      if (usedRefs.has(`${pool}\0${prompt.reference}`)) continue;
      const week = fallbackFor(pool, prompt.time);
      week.records.push({ reference: prompt.reference, deltaPp: null,
        status: prompt.desktopEstimate ? 'shared' : 'unavailable', estimate: prompt.desktopEstimate });
    }
  }

  const quotaHierarchy = weeks
    .sort((a, b) => Number(b.window.active) - Number(a.window.active) || b.window.start - a.window.start)
    .map(({ window, data, records, covered }) => ({
      ...data,
      prompts: data.hasOfficialWeek ? data.prompts : data.blocks5h.reduce((sum, b) => sum + b.prompts, records.length),
      directProjects: quotaProjects(window, records.filter(r => !covered.has(r.reference)), prompts, shortByPool.get(window.pool)),
    }));
  if (!includeBlocks) return { quotaHierarchy };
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

export function rankQuotaWindows(windows, labels, since, until) {
  return [300, 10080].map(minutes => {
    const prompts = new Map();
    const chats = new Map();
    const timeline = new Map();
    for (const window of windows) {
      if (window.minutes !== minutes || window.end <= since || window.start > until) continue;
      const byChat = new Map();
      for (const row of window.records) {
        const prompt = promptForWindow(labels.get(row.reference), window.pool);
        if (!prompt || !(row.deltaPp > 0) || prompt.time <= since || prompt.time > until) continue;
        const { reference, session, time, preview, project, model, chatTitle } = prompt;
        const { pool } = window;
        const at = new Date(time).toISOString();
        const drop = row.deltaPp;
        const promptKey = `${reference}\0${pool}`;
        if (drop > (prompts.get(promptKey)?.drop ?? 0))
          prompts.set(promptKey, { title: preview || 'Prompt sin vista previa', at, drop, pool, model, project, session });
        const day = localDayKey(time);
        const dayKey = `${pool}\0${day}`;
        const point = timeline.get(dayKey) ?? { title: day, pool, drop: 0, at };
        point.drop += drop;
        timeline.set(dayKey, point);
        if (!session) continue;
        const key = `${pool}\0${session}`;
        const chat = chats.get(key) ?? { session, project, title: chatTitle, pool, at, prompts: new Set(), drops: [] };
        if (at > chat.at) chat.at = at;
        chat.prompts.add(reference);
        chats.set(key, chat);
        const rows = byChat.get(key) ?? [];
        rows.push(row);
        byChat.set(key, rows);
      }
      for (const [key, rows] of byChat)
        chats.get(key).drops.push(summarizeQuotaWindow(window.usedPct, rows).deltaPp);
    }
    const rank = items => [...items].sort((a, b) => b.drop - a.drop || b.at.localeCompare(a.at)).slice(0, 200);
    return {
      minutes, prompts: rank(prompts.values()),
      chats: rank([...chats.values()].map(({ prompts, drops, ...chat }) => ({
        ...chat, prompts: prompts.size, blocks: drops.length,
        drop: Math.max(...drops), maxBlockDrop: Math.max(...drops),
        avgBlockDrop: Number((drops.reduce((sum, drop) => sum + drop, 0) / drops.length).toFixed(2)),
      }))),
      timeline: [...timeline.values()].sort((a, b) => b.title.localeCompare(a.title) || a.pool.localeCompare(b.pool)),
    };
  });
}

export function promptQuotaProfile(series, groups, impacts, until, provider, onIsolated) {
  const cutoff = until - 30 * 86_400_000;
  const pools = new Map();
  const latestPlan = new Map();
  for (const value of series.values()) {
    const { pool, samples } = Array.isArray(value) ? { pool: 'codex', samples: value } : value;
    const current = samples.findLast(s => s.time <= until && s.plan && (pool !== 'codex' || s.source === 'app-server'));
    if (current && current.time > (latestPlan.get(pool)?.time ?? -Infinity)) latestPlan.set(pool, current);
  }
  const eligible = groups.filter(({ messages, sent, knownEnd, requests, quotaTurn }) =>
    quotaTurn.question && quotaTurn.pool && requests.length && messages.length <= 1 &&
    Number.isFinite(sent) && sent >= cutoff && knownEnd !== null && knownEnd <= until)
    .sort((a, b) => a.knownEnd - b.knownEnd || a.sent - b.sent);
  for (const { quotaTurn: turn, knownEnd } of eligible) {
    const end = Math.max(knownEnd, turn.lastRequest);
    for (const impact of impacts.get(turn.reference) ?? []) {
      if ((impact.pool ?? 'codex') !== turn.pool || !isIsolatedObservation(impact)) continue;
      const plan = latestPlan.get(turn.pool)?.plan;
      if (plan && impact.plan !== plan) continue;
      if (Date.parse(turn.startedAt) - Date.parse(impact.before.at) > 60_000 ||
          Date.parse(impact.after.at) - end > 60_000) continue;
      if (provider === 'antigravity' && (impact.before.source !== 'agy-cli' || impact.after.source !== 'agy-cli')) continue;
      const key = `${turn.pool}/${impact.minutes}`;
      const samples = pools.get(key) ?? { pool: turn.pool, minutes: impact.minutes, drops: [], lastEnd: -Infinity };
      const before = Date.parse(impact.before.at);
      const after = Date.parse(impact.after.at);
      if (!(before >= samples.lastEnd && after > before && after <= until)) continue;
      onIsolated?.(turn, impact);
      samples.drops.push(impact.deltaPp);
      samples.lastEnd = after;
      // Retain at most 60 targets and their 60 predecessors. A later turn can never
      // retroactively displace an earlier reading from a prediction's training set.
      if (samples.drops.length > 120) samples.drops.shift();
      pools.set(key, samples);
    }
  }
  return [...pools.values()].map(({ pool, minutes, drops }) => {
    const quantile = (sorted, q) => {
      const index = (sorted.length - 1) * q;
      const low = Math.floor(index);
      return sorted[low] + (sorted[Math.ceil(index)] - sorted[low]) * (index - low);
    };
    const round = n => Number(n.toFixed(4));
    const sortedHistory = i => drops.slice(Math.max(0, i - 60), i).sort((a, b) => a - b);
    let checked = 0, inside = 0, errors = 0, bias = 0, latest;
    for (let i = Math.max(8, drops.length - 60); i < drops.length; i++) {
      const prior = sortedHistory(i);
      const low = quantile(prior, 0.25);
      if (low <= 0) continue; // No range of remaining prompts was possible at this point.
      const predicted = quantile(prior, 0.5);
      const actual = drops[i];
      checked++;
      if (actual >= low && actual <= quantile(prior, 0.75)) inside++;
      errors += Math.abs(actual - predicted);
      bias += actual - predicted;
      latest = { predictedPp: round(predicted), actualPp: actual };
    }
    const recent = sortedHistory(drops.length);
    return {
      pool, minutes, count: recent.length, typical: quantile(recent, 0.5),
      low: quantile(recent, 0.25), high: quantile(recent, 0.75),
      ...(checked ? { validation: { inside, checked, meanAbsoluteErrorPp: round(errors / checked),
        meanActualMinusEstimatePp: round(bias / checked), latest } } : {}),
    };
  });
}
