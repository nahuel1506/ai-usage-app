// Pure quota window exploration, rankings, and typical prompt quota profile calculations.
// Isolated from providers and I/O; operates strictly on normalized quota windows and prompt maps.

import { quotaWindowDates, summarizeQuotaWindow } from './interaction-quota.mjs';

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

export function pickQuotaDelta(quotaList, minutes, provider, modelName) {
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
          reference: row.reference,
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

export function quotaExplorer(windows, prompts, since, until) {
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

export function rankQuotaWindows(windows, labels, since, until) {
  return [300, 10080].map(minutes => {
    const prompts = new Map();
    const chats = new Map();
    const timeline = new Map();
    for (const window of windows) {
      if (window.minutes !== minutes || window.end <= since || window.start > until) continue;
      const byChat = new Map();
      for (const row of window.records) {
        const prompt = labels.get(row.reference);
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

export function promptQuotaProfile(series, groups, impacts, until, provider) {
  const cutoff = until - 30 * 86_400_000;
  const pools = new Map();
  const codexPlan = series.get(300)?.findLast(sample => sample.source === 'app-server')?.plan
    ?? series.get(10080)?.findLast(sample => sample.source === 'app-server')?.plan;
  const eligible = groups.filter(({ messages, sent, knownEnd, requests, quotaTurn }) =>
    quotaTurn.question && quotaTurn.pool && requests.length && messages.length <= 1 &&
    Number.isFinite(sent) && sent >= cutoff && knownEnd !== null)
    .sort((a, b) => b.knownEnd - a.knownEnd);
  for (const { quotaTurn: turn, knownEnd } of eligible) {
    const end = Math.max(knownEnd, turn.lastRequest);
    for (const impact of impacts.get(turn.reference) ?? []) {
      if ((impact.pool ?? 'codex') !== turn.pool || impact.status !== 'observed' || !Number.isFinite(impact.deltaPp)) continue;
      if (codexPlan && impact.plan !== codexPlan) continue;
      if (impact.fluctuated || Date.parse(turn.startedAt) - Date.parse(impact.before.at) > 60_000 ||
          Date.parse(impact.after.at) - end > 60_000) continue;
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
    return {
      pool, minutes, count: drops.length, typical: quantile(earlier, 0.5),
      low: quantile(earlier, 0.25), high: quantile(earlier, 0.75),
      ...(checked ? { validation: { inside, checked } } : {}),
    };
  });
}
