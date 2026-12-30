import assert from 'node:assert/strict';
import test from 'node:test';
import { interactionDetail, prepareQuotaReport } from './analytics/report.mjs';
import { quotaBuckets } from './shared/quota-pool.mjs';

function scenario(drops, current, provider = 'codex') {
  const pool = provider === 'antigravity' ? 'gemini' : provider;
  const model = provider === 'antigravity' ? 'Gemini Test' : provider === 'claude' ? 'claude-opus-4-6' : 'gpt-5';
  const history = { snapshots: [], requests: new Map(), turns: new Map() };
  const readings = new Map();
  function add(key, index, drop, options = {}) {
    const started = 1_000_000 + 10_000 * index;
    const scope = options.scope ?? 'same';
    const ended = started + 3000;
    history.turns.set(key, {
      key, session: 's' + index % 3, scope, started, ended, first: started, last: ended,
      composer: true, models: [options.model ?? model], efforts: [options.effort ?? 'high'],
    });
    history.requests.set(key, { turn: key, time: started + 1000, scope,
      usage: options.usage ?? { input_tokens: 100, output_tokens: 20, total_tokens: 120 } });
    readings.set(key, {
      pool, minutes: 10080, plan: 'plus', status: 'observed', deltaPp: drop,
      before: { at: new Date(started - 1).toISOString() }, after: { at: new Date(ended + 1).toISOString() },
      ...options.impact,
    });
  }
  drops.forEach((drop, index) => add('old' + index, index, drop));
  add('now', drops.length + 1, current);
  const prepare = () => {
    const prepared = prepareQuotaReport(history, 10_000_000, provider, [], { provider });
    for (const [key, impact] of readings) prepared.impacts.set(key, [impact]);
    return prepared;
  };
  const details = (prepared = prepare()) => interactionDetail(history, prepared, provider, 'now');
  return { history, readings, add, prepare, details, comparison: () => details().quota[0].comparison };
}

test('la ficha usa las 30 lecturas completas más recientes antes del prompt, incluso en otros chats', () => {
  const s = scenario([...Array(15).fill(88), ...Array(15).fill(0.5), ...Array(15).fill(1.5)], 2);
  s.add('later', 50, 70);
  s.add('overlap', 45.9, 70);
  const prepared = s.prepare();
  prepared.groups.reverse();
  const detail = s.details(prepared);
  const baseline = detail.quota[0].comparison;
  assert.equal(baseline.samples, 30);
  assert.equal(baseline.medianPp, 1);
  assert.equal(baseline.p90Pp, 1.5);
  assert.equal(baseline.unusual, true, 'exactamente el doble también cuenta');
  assert.equal(baseline.activity.calls, 1);
  assert.equal(baseline.activity.agents, 1);
  assert.equal(baseline.activity.tokens, 120);
  assert.equal(baseline.activity.durationMs, 3000);
  assert.ok(baseline.activity.apiUsd > 0);
  assert.equal(prepared.impacts.get('now')[0].comparison, undefined, 'el detalle no altera el registro de cuota');
});

test('no mezcla cuenta, plan, grupo, modelo, esfuerzo, reinicios ni lecturas incompletas o posteriores', () => {
  const s = scenario(Array(11).fill(1), 6);
  const excluded = [
    { scope: 'other' }, { model: 'otro' }, { effort: 'low' }, { effort: 'unspecified' },
    { impact: { pool: 'claude_gpt' } }, { impact: { plan: 'max' } }, { impact: { minutes: 300 } },
    { impact: { status: 'shared', estimate: { pp: 5 } } }, { impact: { status: 'partial' } },
    { impact: { crossedReset: true } }, { impact: { fluctuated: true } }, { impact: { otherTurns: 1 } },
    { impact: { after: { at: new Date(10_000_000).toISOString() } } },
  ];
  excluded.forEach((opts, i) => s.add('excluded' + i, -1 - i, 9, opts));
  assert.deepEqual(s.comparison(), { samples: 11 });
  s.add('twelfth', -20, 0);
  assert.equal(s.comparison().unusual, true);
  s.history.turns.get('now').efforts = ['low', 'high'];
  assert.equal(s.comparison(), undefined);
});

test('una estimación o una lectura parcial del prompt actual jamás se clasifica', () => {
  const s = scenario(Array(15).fill(1), 5);
  const initial = s.readings.get('now');
  for (const change of [{ status: 'shared', estimate: { pp: 5 } }, { status: 'partial' },
    { crossedReset: true }, { plan: null }, { otherTurns: 1 }, { deltaPp: null }]) {
    s.readings.set('now', { ...initial, ...change });
    assert.equal(s.comparison(), undefined);
  }
});

test('separa las dos cuotas en los tres proveedores y exige superar el percentil 90', () => {
  for (const provider of ['claude', 'antigravity', 'codex']) {
    const s = scenario([...Array(10).fill(1), 2, 3], 2, provider);
    const prepared = s.prepare();
    for (const [key, impacts] of prepared.impacts)
      impacts.push({ ...impacts[0], minutes: 300, deltaPp: key === 'now' ? 5 : 1 });
    const [week, short] = s.details(prepared).quota;
    assert.equal(week.comparison.p90Pp, 2);
    assert.equal(week.comparison.unusual, false);
    assert.equal(short.comparison.unusual, true);
  }
});

test('una mediana nula por redondeo no genera avisos ni se rellenan métricas faltantes con ceros', () => {
  const s = scenario(Array(12).fill(0), 1);
  assert.equal(s.comparison().unusual, false);
  const c = scenario(Array(12).fill(1), 1.99);
  c.history.requests.get('old7').usage = {};
  const baseline = c.comparison();
  assert.equal(baseline.unusual, false);
  assert.equal(baseline.activity.tokens, null);
  assert.equal(baseline.activity.apiUsd, null);
});

test('las lecturas reales del colector llegan al detalle sin requerir otra consulta', () => {
  for (const [provider, pool, source] of [
    ['codex', 'codex', 'app-server'],
    ['claude', 'claude', 'claude-statusline'],
    ['antigravity', 'gemini', 'agy-cli'],
  ]) {
    const { history } = scenario(Array(12).fill(1), 4, provider);
    const resetsAt = new Date(600_000_000).toISOString();
    let usedPercent = 1;
    for (const turn of history.turns.values()) {
      const sample = { pool, source, minutes: 10080, resetsAt, scope: 'same', plan: 'pro' };
      history.snapshots.push({ ...sample, time: turn.started - 100, usedPercent });
      usedPercent += turn.key === 'now' ? 4 : 1;
      history.snapshots.push({ ...sample, time: turn.ended + 100, usedPercent });
    }
    const options = provider === 'codex' ? undefined : quotaBuckets(provider, [pool]);
    const prepared = prepareQuotaReport(history, 1_200_000, provider, [], options);
    const detail = interactionDetail(history, prepared, provider, 'now');
    const reading = detail.quota.find(q => q.minutes === 10080);
    assert.equal(reading.comparison?.samples, 12, provider);
    assert.equal(reading.comparison.unusual, true);
    assert.equal(reading.deltaPp, 4);
  }
});
