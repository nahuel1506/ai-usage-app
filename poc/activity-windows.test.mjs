import assert from 'node:assert/strict';
import test from 'node:test';
import { quotaExplorer } from './analytics/quota-explorer.mjs';
import { analyticsSummary, prepareQuotaReport } from './analytics/report.mjs';
import { sessionQuotaHistory } from './analytics/interaction-quota.mjs';

const row = (reference, deltaPp, status = 'observed') => ({ reference, deltaPp, status });
const block = (start, end, records, pool = 'codex') => ({
  minutes: 300, start, end, time: end, pool, usedPct: 45, records,
});

function weekAndChat(records, blocks) {
  const prompts = new Map(records.map((r, i) => [r.reference, {
    reference: r.reference, session: 'one', time: i + 2, pool: 'codex', durationMs: 500 + i,
  }]));
  const weekly = { ...block(0, 300, records), minutes: 10080 };
  const { quotaHierarchy } = quotaExplorer([weekly, ...blocks], prompts, 0, 299);
  const week = quotaHierarchy.find(w => w.hasOfficialWeek);
  return { week, chat: week.weeklyProjects[0].chats[0] };
}

test('Actividad conserva duración y baja de 5 h por prompt sin sumar ventanas en la semana', () => {
  const { week, chat } = weekAndChat([row('a', 1), row('b', 2)], [
    block(0, 100, [row('a', 9, 'partial')]),
    block(100, 200, [row('b', 0)]),
    block(0, 100, [row('a', 25)], 'gemini'),
  ]);
  assert.equal(week.weeklyProjects[0].drop5h, null);
  assert.equal(chat.drop5h, null);
  assert.equal(chat.dropWeek, 3);
  assert.equal(week.blocks5h[0].projects[0].chats[0].items[0].durationMs, 500);
  const items = Object.fromEntries(chat.items.map(item => [item.reference, item]));
  assert.deepEqual([items.a.drop5h, items.a.status5h, items.a.durationMs], [9, 'partial', 500]);
  assert.deepEqual([items.b.drop5h, items.b.status5h], [0, 'observed']);
});

test('Actividad excluye el total de 5 h ante reinicios o cruce de semanas y conserva el estado compartido', () => {
  const { chat } = weekAndChat([row('a', 1), row('b', 1), row('c', 1), row('d', 1)], [
    block(0, 100, [row('a', 1), row('b', null, 'shared')]),
    block(100, 200, [row('a', 8)]),
    block(200, 350, [{ ...row('c', 4), spansWindowReset: true }]),
  ]);
  const items = Object.fromEntries(chat.items.map(item => [item.reference, item]));
  assert.equal(items.a.drop5h, null);
  assert.equal(items.b.status5h, 'shared');
  assert.equal(items.c.drop5h, null);
  assert.equal(items.d.drop5h, null);
});

test('una ventana corta anterior al rango se vincula solo a su semana, plan y grupo de cuota', () => {
  const weeks = [
    { ...block(0, 300, [row('a', 1), row('b', 2), row('c', 3)]), minutes: 10080, plan: 'plus' },
    { ...block(300, 600, [row('c', 1)]), minutes: 10080, plan: 'plus' },
  ];
  const blocks = [
    { ...block(0, 100, [row('a', 4)]), plan: 'plus' },
    { ...block(100, 200, [row('b', 7)]), plan: 'pro' },
    { ...block(200, 350, [row('c', 10)]), plan: 'plus' },
  ];
  const prompts = new Map(['a', 'b', 'c'].map((reference, i) => [reference, {
    reference, session: 'one', time: 10 + i * 140, pool: 'codex',
  }]));
  const { quotaHierarchy } = quotaExplorer([...weeks, ...blocks], prompts, 250, 400);
  const items = quotaHierarchy.filter(w => w.hasOfficialWeek).flatMap(w => w.weeklyProjects[0].chats[0].items);
  assert.equal(items.find(i => i.reference === 'a').drop5h, 4);
  assert.equal(items.find(i => i.reference === 'b').drop5h, null);
  assert.deepEqual(items.filter(i => i.reference === 'c').map(i => i.drop5h), [null, null]);
});

test('las dos vistas conservan identidad de ventana, cuota y duración real del turno', () => {
  const start = Date.UTC(2026, 0, 7);
  const at = s => start + s * 1000;
  const snapshots = [300, 10080].flatMap(minutes => [119, 161].map((s, i) => ({
    pool: 'codex', minutes, time: at(s), resetsAt: new Date(at(minutes * 60)).toISOString(),
    usedPercent: i * (minutes === 300 ? 8 : 2), source: 'app-server', scope: 'same', plan: 'plus',
  })));
  const history = {
    snapshots,
    turns: new Map([['p', { key: 'p', scope: 'same', session: 'a', composer: true, models: ['gpt-6.2-sol'],
      started: at(120), first: at(121), last: at(159), ended: at(160) }]]),
    requests: new Map([['r', { turn: 'p', model: 'gpt-6.2-sol', scope: 'same', time: at(121),
      usage: { input_tokens: 12 } }]]),
  };
  const prepared = prepareQuotaReport(history, at(200), 'codex', []);
  const period = analyticsSummary(history, at(200), 'codex', [], undefined, prepared, { desktopLean: true }).periods['30d'];
  const session = sessionQuotaHistory(prepared.windows, 'a');
  const week = period.quotaHierarchy.find(w => w.hasOfficialWeek);
  assert.equal(week.windowId, session.weeks[0].windowId);
  assert.equal(week.blocks5h[0].windowId, session.blocks[0].windowId);
  const item = week.weeklyProjects[0].chats[0].items[0];
  assert.deepEqual([item.drop5h, item.dropWeek, item.durationMs, item.steps], [8, 2, 40000, 1]);
});
