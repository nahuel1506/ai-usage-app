import assert from 'node:assert/strict';
import test from 'node:test';
import { analyticsSummary, interactionSummary, prepareQuotaReport } from './analytics/report.mjs';

test('la referencia móvil cuenta preguntas por cuenta, proyecto, modelo, esfuerzo y grupo de cuota', () => {
  const until = Date.UTC(2026, 11, 9);
  const since = until - 30 * 86_400_000;
  const provider = 'antigravity';
  const cases = [
    ['left-boundary', 'one', since],
    ['old', 'one', since - 1],
    ['zero', 'one', since + 1000],
    ['complete', 'two', since + 2000],
    ['partial', 'one', since + 3000],
    ['no-reading', 'one', since + 4000],
    ['other-effort', 'one', since + 5000, ['Gemini Test'], 'low'],
    ['mixed', 'one', since + 6000, ['Gemini Test', 'Claude Test']],
    ['unknown', 'one', since + 7000, ['Unknown']],
    ['foreign', 'one', since + 8000, ['Gemini Test'], 'high', 'different'],
    ['empty-effort', 'one', since + 9000, ['Gemini Test'], ''],
    ['missing-effort', 'one', since + 10000, ['Gemini Test'], 'unspecified'],
    ['right-boundary', 'two', until],
  ];
  const history = {
    snapshots: [],
    projects: [{ reference: 'first', name: 'Mismo nombre' }, { reference: 'second', name: 'Mismo nombre' }],
    sessionCatalog: [{ reference: 'one', projectReference: 'first' }, { reference: 'two', projectReference: 'second' }],
    selectedSession: 'one',
    turns: new Map(cases.map(([key, session, at, models = ['Gemini Test'], effort = 'high', scope = 'same']) =>
      [key, { key, session, scope, started: at, first: at, last: at, ended: at, composer: true, models, efforts: [effort] }])),
    requests: new Map(cases.flatMap(([turn, , time, models = ['Gemini Test'], effort = 'high', scope = 'same']) =>
      models.map((model, i) => [turn + i, { turn, time, scope, model, effort, usage: { input_tokens: 1 } }]))),
  };
  const options = { provider };
  const prepared = prepareQuotaReport(history, until, provider, [], options);
  const reading = (minutes, deltaPp, extra = {}) =>
    ({ pool: 'gemini', minutes, deltaPp, status: 'observed', ...extra });
  prepared.impacts.set('left-boundary', [reading(300, 100)]);
  prepared.impacts.set('old', [reading(300, 100)]);
  prepared.impacts.set('zero', [reading(300, 0), reading(10080, 2)]);
  prepared.impacts.set('complete', [reading(300, 8), reading(10080, 50, { crossedReset: true })]);
  prepared.impacts.set('partial', [reading(300, 40, { status: 'partial' }), reading(10080, 50, { otherTurns: 1 })]);
  prepared.impacts.set('mixed', [reading(300, 9, { fluctuated: true }), reading(300, 16, { pool: 'claude_gpt' })]);
  prepared.impacts.set('foreign', [reading(300, 99)]);
  const result = analyticsSummary(history, until, provider, [], options, prepared).modelHistory30d;
  const find = (rows, pool = 'gemini', model = 'Gemini Test', effort = 'high') =>
    rows.find(row => row.pool === pool && row.model === model && row.effort === effort);
  assert.deepEqual(find(result.account), {
    pool: 'gemini', model: 'Gemini Test', effort: 'high', prompts: 6,
    fiveHours: { median: 4, measured: 2 }, weekly: { median: 2, measured: 1 },
  });
  assert.deepEqual(find(result.projects.first).fiveHours, { median: 0, measured: 1 });
  assert.equal(find(result.projects.first).prompts, 4);
  assert.deepEqual(find(result.projects.second).fiveHours, { median: 8, measured: 1 });
  assert.equal(find(result.projects.second).prompts, 2);
  assert.deepEqual(find(result.account, 'claude_gpt', 'Claude Test').fiveHours, { median: 16, measured: 1 });
  assert.deepEqual(find(result.account, 'gemini', 'Gemini Test', 'low').weekly, { median: null, measured: 0 });
  const unspecified = result.account.filter(row => row.pool === 'gemini' && row.effort === null);
  assert.deepEqual(unspecified.map(row => row.prompts), [2]);
  assert.ok(result.account.every(row => row.model !== 'Unknown'));
  assert.equal(interactionSummary(history, since, until, [], true, options, prepared).through,
    new Date(until).toISOString());
});
