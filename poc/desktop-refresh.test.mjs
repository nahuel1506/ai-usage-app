import test from 'node:test';
import { nextRefresh } from './analytics/desktop-refresh.mjs';
import { brotliDecompressSync } from 'node:zlib';
import { MonitorStream } from './shared/monitor-stream.mjs';
import assert from 'node:assert/strict';
import { applyExternalPricing } from './analytics/pricing.mjs';
import { analyticsSummary, interactionSummary, prepareQuotaReport, requestSummary, summarizeAccountUsage } from './analytics/report.mjs';

test('daily account usage formats UTC days once, preserving midnight and excluding future or unrelated calls', t => {
  const until = Date.parse('2026-03-01T00:00:00Z');
  const requests = Array.from({ length: 200 }, (_, i) => ({
    time: until - (i % 2), scope: 'same', usage: { input_tokens: 5, output_tokens: 2 },
  }));
  requests.push({ time: until + 1, scope: 'same', usage: { total_tokens: 10 } },
    { time: until, scope: 'other', usage: { total_tokens: 20 } },
    { time: until, scope: 'same', usage: { total_tokens: 3 } });
  const iso = t.mock.method(Date.prototype, 'toISOString');
  const usage = summarizeAccountUsage({ dailyUsageBuckets: [
    { startDate: '2026-02-28', tokens: 700 }, { startDate: '2026-03-01', tokens: 700 },
  ] }, { requests }, until);
  assert.deepEqual(usage.dailyBuckets.map(row => row.localTokens), [700, 703]);
  assert.ok(iso.mock.callCount() <= 4, 'one date per day, plus the two cutoffs');
});

test('a summary with no daily account buckets needs no per-request data', () => {
  const history = { requests: { values() { assert.fail('unnecessary history scan'); } } };
  const result = summarizeAccountUsage({ summary: { total: 50 } }, history);
  assert.equal(result.summary.total, 50);
  assert.equal(result.last30d.localTokens, 0);
});
function sampleHistory(start) {
  const turn = { key: 'a', session: 's', scope: 'same', started: start, first: start + 10, last: start + 220,
    ended: start + 230, models: ['test-rate'], efforts: ['high'],
    messages: new Map([['m', { time: start, preview: 'one' }]]) };
  const requests = new Map(Array.from({ length: 20 }, (_, i) => [i, {
    turn: 'a', time: start + 10 * (i + 1), scope: 'same', model: 'test-rate',
    usage: { input_tokens: 2000, output_tokens: 100 },
  }]));
  return { requests, turns: new Map([['a', turn]]), snapshots: [], selectedSession: 's',
    coverage: {}, projects: [], sessionCatalog: [{ reference: 's', title: 'test' }] };
}

function reports(history, time, points, refreshCache, provider = 'codex', options = { provider }) {
  const pricedCache = new WeakMap(), since = time - 86400000;
  const prepared = prepareQuotaReport(history, time, provider, points, options, pricedCache, refreshCache);
  const index = interactionSummary(history, since, time, points, true, options, prepared,
    { pricedCache, summariesOnly: true, refreshCache });
  const requests = requestSummary(history, since, time, provider, pricedCache, refreshCache);
  const analytics = analyticsSummary(history, time, provider, points, options, prepared, {
    desktopLean: true, pricedCache, refreshCache, accountUsage: {
      dailyUsageBuckets: [{ startDate: new Date(time).toISOString().slice(0, 10), tokens: 2000 }],
    },
  });
  return { index, requests, analytics };
}

const start = Date.parse('2026-02-26T12:00:00Z');

test('monthly costs keep individual prices and UTC days across live edits and catalog changes', () => {
  const midnight = Date.parse('2026-02-27T00:00:00Z');
  const h = sampleHistory(midnight - 105);
  for (const req of h.requests.values()) delete req.model;
  const catalog = input => applyExternalPricing({ models: {
    'test-rate': { standard: { input, output: 9 } }, 'other-rate': { standard: { input: 10, output: 5 } },
  } });
  let cache;
  const until = midnight + 1000;
  function check() {
    cache = nextRefresh(cache, h, until, 'codex');
    const report = reports({ ...h }, until, [], cache);
    assert.deepEqual(report, reports({ ...h }, until, []));
    const daily = summarizeAccountUsage({ dailyUsageBuckets: [
      { startDate: '2026-02-26' }, { startDate: '2026-02-27' },
    ] }, h, until, 'codex', { ...cache, dailyTokens: undefined });
    assert.deepEqual(daily.dailyBuckets.map(d => d.localTokens), [21000, 21000]);
    return report.requests.sameAccount.apiCost.usd;
  }
  catalog(1);
  const before = check();
  h.requests = new Map(h.requests);
  assert.equal(check(), before);
  h.turns = new Map(h.turns).set('a', { ...h.turns.get('a'), models: ['other-rate'] });
  const other = check();
  assert.notEqual(other, before);
  h.requests = new Map(h.requests).set(10, { ...h.requests.get(10), model: 'test-rate' });
  const corrected = check();
  assert.notEqual(corrected, other);
  catalog(3);
  assert.notEqual(check(), corrected);
  const since = midnight - 30;
  assert.deepEqual(requestSummary(h, since, until, 'codex', new WeakMap(), cache), requestSummary(h, since, until));
});

test('Claude checks neighboring polls even when the normal interval has no measurements', () => {
  const history = sampleHistory(start);
  const options = { provider: 'claude', buckets: [{ pool: 'claude', minutes: 300 }] };
  const poll = ms => ({ time: start + ms, scope: 'same', pool: 'claude', minutes: 300, plan: 'Max',
    usedPercent: ms < 0 ? 2 : 3, source: 'claude-usage', resetsAt: new Date(start + 3600000).toISOString() });
  const points = [poll(-200000)];
  let cache;
  function check() {
    const now = start + 500000;
    cache = nextRefresh(cache, history, now, 'claude');
    const prepare = c => prepareQuotaReport({ ...history }, now, 'claude', points, options, new WeakMap(), c);
    const result = prepare(cache);
    assert.deepEqual(result, prepare());
    return result.impacts.get('a')[0];
  }
  assert.equal(check().status, 'unavailable');
  points.push(poll(150000));
  assert.equal(check().betweenPolls, true);
  points[1] = poll(165000);
  assert.equal(check().status, 'unavailable');
});

test('an active weekly schedule handles late duplicates, echoes and a refill at the same reset', () => {
  const history = sampleHistory(start);
  const reset = new Date(start + 86400000).toISOString();
  const meter = (time, usedPercent, source = 'app-server') => ({
    source, scope: 'same', plan: 'Pro', pool: 'codex', minutes: 10080, time: start + time, usedPercent, resetsAt: reset,
  });
  const points = [meter(-10, 3), meter(600, 4)];
  let cache;
  const check = () => {
    const now = start + 10000;
    history.turns = new Map(history.turns);
    cache = nextRefresh(cache, history, now, 'codex');
    const prepare = c => prepareQuotaReport({ ...history }, now, 'codex', points, {}, new WeakMap(), c);
    const result = prepare(cache);
    assert.deepEqual(result, prepare());
    return result;
  };
  check();
  points.push(meter(1200, 4));
  assert.equal(check().windows.length, 1);
  history.snapshots = [meter(900, 3, 'rollout'), meter(600, 4, 'rollout')];
  assert.equal(check().series.get(10080).length, 3);
  points.push(meter(1800, 0));
  history.snapshots = [...history.snapshots, meter(1900, 1, 'rollout')];
  check();
  points.push(meter(2300, 1));
  assert.equal(check().windows.length, 2);
  points.splice(1, 1);
  check();
});

test('an active chat preserves closed spans but reopens them for late calls, corrected readings and gaps', () => {
  const h = sampleHistory(start);
  const meter = (ms, usedPercent) => ({ pool: 'codex', minutes: 10080, scope: 'same', plan: 'pro',
    time: start + ms, usedPercent, resetsAt: new Date(start + 3 * 86400000).toISOString(), source: 'app-server' });
  const points = [meter(-100, 1), meter(300, 2)];
  let cache;
  function refresh() {
    const now = start + 600000;
    cache = nextRefresh(cache, h, now, 'codex');
    const prepare = c => prepareQuotaReport({ ...h }, now, 'codex', points, {}, new WeakMap(), c);
    const result = prepare(cache);
    assert.deepEqual(result, prepare());
    assert.deepEqual(reports({ ...h }, now, points, cache), reports({ ...h }, now, points));
    return result.impacts.get('a').find(i => i.minutes === 10080);
  }
  function updateTurn(offset) {
    const b = { ...h.turns.get('a'), key: 'b', first: start + offset, started: start + offset,
      ended: start + 500000, last: start + 450000, messages: new Map() };
    h.turns = new Map(h.turns).set('b', b);
    h.requests = new Map(h.requests).set('b', { ...h.requests.get(1), turn: 'b', time: b.last });
  }
  const first = refresh();
  updateTurn(400000);
  points.push(meter(500100, 4));
  assert.equal(refresh().before, first.before, 'unaffected closing measurement is reused');
  updateTurn(120);
  assert.ok(refresh().otherTurns > 0);
  updateTurn(400000);
  points[1] = meter(300, 3);
  assert.equal(refresh().deltaPp, 2);
  h.coverage = { quotaGapUnknown: true };
  assert.equal(refresh().status, 'coverage-incomplete');
});

test('desktop refresh avoids repricing idle sessions while refreshing quota, titles and sliding totals', () => {
  const history = sampleHistory(start);
  let reads = 0;
  for (const row of history.requests.values()) {
    const usage = row.usage;
    Object.defineProperty(row, 'usage', { get() { reads++; return usage; } });
  }
  const meter = (at, usedPercent) => ({ pool: 'codex', minutes: 10080, scope: 'same', plan: 'pro', time: at,
    usedPercent, resetsAt: new Date(start + 3 * 86400000).toISOString(), source: 'app-server' });
  const points = [meter(start - 100, 1)];
  let cache;
  function check(time) {
    cache = nextRefresh(cache, history, time, 'codex');
    reads = 0;
    const result = reports({ ...history }, time, points, cache);
    const cachedReads = reads;
    assert.deepEqual(result, reports({ ...history }, time, points));
    return cachedReads;
  }
  assert.ok(check(start + 500) > 0);
  points.push(meter(start + 600, 4));
  check(start + 1000);
  history.sessionCatalog = [{ reference: 's', title: 'renamed' }];
  points.push(meter(start + 1200, 4));
  assert.equal(check(start + 2000), 0);
  check(start + 86400000 + 100);
  check(start + 7 * 86400000 + 180);
  check(start + 31 * 86400000);
});

test('invalidate cached history at the first future call, message or turn end, on rewind, replacement and pricing change', () => {
  const history = sampleHistory(start);
  history.turns.get('a').messages.set('follow', { time: start + 210, preview: 'two' });
  let cache;
  for (const offset of [0, 11, 200, 210, 230, 400, 20]) {
    cache = nextRefresh(cache, history, start + offset, 'codex');
    assert.deepEqual(reports({ ...history }, start + offset, [], cache), reports({ ...history }, start + offset, []));
  }
  const current = nextRefresh(cache, history, start + 500, 'codex');
  assert.equal(nextRefresh(current, { ...history }, start + 501, 'codex'), current);
  assert.notEqual(nextRefresh(current, { ...history, turns: new Map(history.turns) }, start + 502, 'codex'), current);
  assert.notEqual(nextRefresh(current, { ...history, requests: new Map(history.requests) }, start + 502, 'codex'), current);
  assert.notEqual(nextRefresh(current, history, start + 502, 'claude'), current);
  applyExternalPricing({ models: { 'test-rate': { standard: { input: 5, output: 10 } } } });
  assert.notEqual(nextRefresh(current, history, start + 502, 'codex'), current);
});
test('reuse unchanged measurements only until a new reading, interruption, late sample, reset or coverage change', () => {
  for (const provider of ['codex', 'antigravity', 'claude']) {
    const pool = provider === 'antigravity' ? 'gemini' : provider;
    const source = { codex: 'app-server', antigravity: 'agy-cli', claude: 'claude-usage' }[provider];
    const options = provider === 'codex' ? {} : { provider, buckets: [{ pool, minutes: 10080 }] };
    const history = sampleHistory(start);
    if (provider === 'antigravity') for (const req of history.requests.values()) req.model = 'gemini-flash';
    const reset = new Date(start + 2 * 86400000).toISOString();
    const points = [];
    const add = (time, usedPercent, changes = {}) => points.push({ scope: 'same', time: start + time,
      source, pool, minutes: 10080, plan: 'plan', resetsAt: reset, usedPercent, ...changes });
    let cache;
    function refresh(offset) {
      const now = start + offset;
      cache = nextRefresh(cache, history, now, provider);
      const prepare = c => prepareQuotaReport({ ...history }, now, provider, [...points], options, new WeakMap(), c);
      const actual = prepare(cache);
      assert.deepEqual(actual, prepare());
      assert.deepEqual(reports({ ...history }, now, [...points], cache, provider, options),
        reports({ ...history }, now, points, undefined, provider, options));
      return actual;
    }
    add(-100, 1);
    add(300, 2);
    const first = refresh(400);
    assert.equal(refresh(500).impacts, first.impacts);
    add(600, 2);
    const close = refresh(700);
    assert.notEqual(close.impacts, first.impacts);
    add(600000, 2);
    const idle = refresh(600100);
    assert.equal(idle.impacts, close.impacts);
    assert.equal(close.windows[0].samples.length, 3);
    assert.equal(idle.windows[0].samples.length, 4);
    add(601000, 0);
    refresh(601001);
    add(602000, 0);
    refresh(602001);
    history.coverage = { quotaGapUnknown: true };
    refresh(603000);
    add(604000, 5);
    refresh(603100);
    refresh(604100);
    points[0] = { ...points[0], usedPercent: 0 };
    refresh(605000);
    refresh(2 * 86400000);
  }
});
test('repeating a desktop report keeps live metadata and sends a full report after change or account switch', () => {
  const frames = [];
  const stream = new MonitorStream(line => frames.push(JSON.parse(line)), { reuseReports: true });
  const content = 'á'.repeat(60_000);
  function cycle(accountScope, change = '') {
    frames.length = 0;
    stream.begin({ type: 'sample', accountScope });
    const revision = frames[0].revision;
    stream.report('interaction-index', { turns: [content + change], through: 't' + revision, selectionId: 's' });
    stream.report('analytics', { analytics: { content: content + change }, tokenRecords: { until: revision } });
  }
  cycle('a');
  assert.equal(frames.filter(f => f.type === 'report-part').length, 2);
  for (const part of frames.slice(1)) {
    const compressed = Buffer.from(part.data, 'base64');
    assert.ok(part.bytes < 1000 && compressed.length === part.bytes);
    const body = brotliDecompressSync(compressed);
    assert.equal(body.length, part.brotliBytes);
    const parsed = JSON.parse(body.toString());
    assert.equal(parsed.analytics?.content ?? parsed.turns[0], content);
  }
  cycle('a');
  assert.deepEqual(frames.slice(1), [
    { type: 'report-unchanged', kind: 'interaction-index', revision: 2, base: 1, payload: { through: 't2' } },
    { type: 'report-unchanged', kind: 'analytics', revision: 2, base: 1, payload: { tokenRecords: { until: 2 } } },
  ]);
  cycle('a', 'b');
  assert.equal(frames.filter(f => f.type === 'report-part').length, 2);
  cycle('b', 'b');
  assert.equal(frames.filter(f => f.type === 'report-part').length, 2);
  cycle('b', 'b');
  assert.equal(frames[1].base, 4);
  stream.report('interaction-index', { turns: [content + 'b'], through: 't5', selectionId: 'x' });
  assert.equal(frames.at(-1).type, 'report-part');
});
test('changed reports serialize the large payload once, including escaped cutoffs and live evidence', () => {
  const frames = [];
  const stream = new MonitorStream(line => frames.push(JSON.parse(line)), { reuseReports: true });
  let reads = 0;
  const text = '☀"\\'.repeat(50000);
  const through = 'time"\\';
  const block = { get text() { reads++; return text; } };
  for (const [kind, payload] of [
    ['interaction-index', { through, block }],
    ['analytics', { analytics: block, historyCoverage: { through } }],
  ]) {
    stream.begin({ accountScope: 'a' });
    stream.report(kind, payload);
    assert.equal(reads, 1);
    const compressed = Buffer.from(frames.at(-1).data, 'base64');
    const output = JSON.parse(brotliDecompressSync(compressed));
    assert.deepEqual(output, payload);
    reads = 0;
  }
});

test('a rolling analytics report is serialized once and retires the previous reference', () => {
  const frames = [];
  const stream = new MonitorStream(line => frames.push(JSON.parse(line)), { reuseReports: true });
  const content = 'a'.repeat(150000);
  const send = analytics => {
    stream.begin({ accountScope: 'a' });
    stream.report('analytics', { analytics });
    assert.equal(frames.at(-1).type, 'report-part');
  };
  send({ content });
  let reads = 0;
  send({ plan: { through: '2026-02-26T12:00:00Z' }, get content() { reads++; return content; } });
  assert.equal(reads, 1);
  send({ content });
});
test('a new chat only invalidates changed prompt aggregates, including when a child joins the family', () => {
  const history = sampleHistory(start);
  const a = history.turns.get('a');
  a.family = 'group';
  let cache;
  function check(time) {
    cache = nextRefresh(cache, history, time, 'codex');
    const args = [{ ...history }, time, 'codex', [], {}, new WeakMap()];
    const prepared = prepareQuotaReport(...args, cache);
    assert.deepEqual(prepared, prepareQuotaReport(...args));
    assert.deepEqual(reports({ ...history }, time, [], cache), reports({ ...history }, time, []));
    return prepared.byReference.get('a').requests;
  }
  const old = check(start + 500);
  const b = { ...a, key: 'b', family: 'different', session: 'other' };
  history.turns = new Map(history.turns).set('b', b);
  history.requests = new Map(history.requests).set('extra', { ...old[0], turn: 'b' });
  assert.equal(check(start + 550), old);
  history.turns = new Map(history.turns).set('b', { ...b, family: 'group', child: true });
  const withChild = check(start + 600);
  assert.notEqual(withChild, old);
  assert.equal(withChild.length, old.length + 1);
  history.requests = new Map(history.requests).set(0, { ...old[0], usage: { total_tokens: 700 } });
  assert.notEqual(check(start + 650), withChild);
});
test('single-turn window and ledger share the same counter scan without reusing a clipped range', t => {
  const history = sampleHistory(start);
  const reset = new Date(start + 86400000).toISOString();
  const samples = Array.from({ length: 2000 }, (_, i) => ({
    time: start + i - 1800, pool: 'codex', minutes: 10080, plan: 'pro', source: 'app-server', scope: 'same',
    resetsAt: reset, usedPercent: i <= 1800 ? 1 : 2,
  }));
  samples.push({ ...samples.at(-1), time: start + 260, usedPercent: 3 });
  const iso = t.mock.method(Date.prototype, 'toISOString');
  const result = prepareQuotaReport(history, start + 1000, 'codex', samples);
  assert.equal(result.impacts.get('a').at(-1).deltaPp, 2);
  assert.equal(result.windows[0].records[0].deltaPp, 2);
  // Start, end and the two meter endpoints are each formatted once.
  assert.equal(iso.mock.callCount(), 4);
});
