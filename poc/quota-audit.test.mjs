import assert from 'node:assert/strict';
import test from 'node:test';
import { auditQuota } from './analytics/quota-audit.mjs';

function fixture(provider, pool, model) {
  const history = { turns: new Map() };
  const prepared = { windows: [], byReference: new Map(), impacts: new Map() };
  let t = Date.UTC(2026, 11, 25);
  function add(deltas, minutes = 10080, plan = 'pro') {
    const window = { pool, minutes, plan, start: t, records: [], usedPct: 0 };
    prepared.windows.unshift(window);
    for (const pp of deltas) {
      const reference = String(t);
      const impact = { status: 'observed', deltaPp: pp,
        before: { at: new Date(t).toISOString() }, after: { at: new Date(t + 2000).toISOString() } };
      const req = { model, time: t + 1000, effort: 'high', usage: { input_tokens: 0, output_tokens: 100 } };
      prepared.byReference.set(reference, { quotaTurn: { pools: [pool] }, requests: [req] });
      window.records.unshift({ reference, impact, question: true, status: impact.status, deltaPp: pp });
      window.usedPct += pp;
      t += 10_000;
    }
    return window;
  }
  return { add, report: () => auditQuota({ provider, history, prepared }).meters };
}

test('ensayo por plan y escala, sin entrenar con observaciones futuras ni emparejar entre reinicios', () => {
  for (const args of [['codex', 'codex', 'gpt-6.2-sol'], ['antigravity', 'gemini', 'gemini-2.5-pro'],
    ['claude', 'claude', 'claude-opus-4-6']]) {
    const { add, report } = fixture(...args);
    add([1, 1, 1, 1, 1, 1, 1, 1, 1]);
    add([0, 2, 0, 0, 0]);
    add([1], 300);
    add([1], 10080, 'otro');
    const meters = report();
    assert.equal(meters.length, 3);
    const m = meters.find(m => m.windows === 2);
    assert.equal(m.pairs, 5);
    assert.equal(m.calibratedPairs, 1);
    assert.deepEqual(m.split.api, { maePp: 0.2, relativePct: 20 });
    assert.equal(m.profiles[0].samples, 14);
    assert.equal(m.profiles[0].zeroes, 4);
    assert.equal(m.profiles[0].validation, 8);
    assert.equal(m.profiles[0].effort, 'high');
    assert.ok(meters.filter(m => m.windows === 1).every(m => !m.pairs && m.split.api.maePp === null));
  }
});

test('no entrena con estimaciones, turnos parciales o reinicios y detecta exceso sin compensar con otra ventana', () => {
  const { add, report } = fixture('codex', 'codex', 'gpt-6.2-sol');
  const w = add([1, 1, 1]);
  w.records[0].impact.fluctuated = true;
  w.records[1].spansWindowReset = true;
  Object.assign(w.records[2], { status: 'shared', deltaPp: null, estimate: { pp: 2 } });
  const gap = add([]);
  gap.usedPct = 7;
  gap.earlyResetObservedAt = '2026-12-26T08:00:00Z';
  const [meter] = report();
  assert.equal(meter.estimatedPp, 2);
  assert.equal(meter.unassignedPp, 7);
  assert.equal(meter.earlyResets, 1);
  assert.equal(meter.overBudgetWindows, 1);
  assert.equal(meter.profiles.length, 0);
});
