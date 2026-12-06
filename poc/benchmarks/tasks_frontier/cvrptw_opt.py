"""Frontier benchmark 7: Capacitated Vehicle Routing Problem with Hard Time Windows & Asymmetry (Node.js 24 ESM)."""

from __future__ import annotations

from ..task_spec import NativeTask

_WORKSPACE: dict[str, str] = {
    "package.json": r"""{
  "name": "cvrptw-exact-opt",
  "version": "1.0.0",
  "type": "module",
  "scripts": {
    "test": "node --test tests/*.test.mjs"
  }
}
""",
    "README.md": r"""# CVRPTW Exact & Combinatorial Optimization Engine

Zero-dependency Node.js 24 (ESM) solver for the Capacitated Vehicle Routing Problem
with Hard Time Windows, Service Durations, Asymmetric Travel Times and Costs, and
Hierarchical Lexicographic Fleet/Distance Optimization.

Run public smoke tests:
```
node --test tests/smoke.test.mjs
```

Read `SPEC.md` carefully before designing and implementing the solver.
""",
    "SPEC.md": r"""# Engineering Specification: Capacitated Vehicle Routing with Hard Time Windows (CVRPTW)

Implement a deterministic, zero-dependency Node.js 24 (ESM) CVRPTW solver in `src/solver.mjs`
(re-exported by `src/index.mjs`).

---

## 1. Public API (`src/solver.mjs`, `src/index.mjs`)

Export:
```js
export function solveCVRPTW(instance, options = {})
```

### Input Schema (`instance`)
```js
{
  depot: { readyTime: number, dueTime: number }, // node 0
  capacity: number,                              // max load per vehicle (positive integer)
  maxVehicles: number,                           // max allowed routes (positive integer)
  customers: Array<{
    id: number,          // distinct integer in 1..N (array may be in ANY order!)
    demand: number,      // positive integer
    readyTime: number,   // earliest service start time (integer >= 0)
    dueTime: number,     // latest allowed arrival time (integer >= readyTime)
    serviceTime: number, // service duration (integer >= 0)
  }>,
  travelTime: number[][], // (N+1) x (N+1) integer matrix; index 0 is depot, 1..N are customer IDs
  distance: number[][],   // (N+1) x (N+1) integer matrix; index 0 is depot, 1..N are customer IDs
}
```

### Important Matrix & Input Properties
- **Exact Integer Arithmetic:** All inputs (`readyTime`, `dueTime`, `serviceTime`, `demand`,
  `capacity`, `maxVehicles`, `travelTime[i][j]`, `distance[i][j]`) are integers. All time
  propagations, capacity checks, and total distance accumulations MUST use exact integer
  arithmetic with zero floating-point rounding drift.
- **Asymmetry & Separate Cost vs. Time Matrices:**
  - `travelTime` may be **strongly asymmetric** (`travelTime[i][j] !== travelTime[j][i]`).
    Both `travelTime` and `distance` satisfy the directed triangle inequality
    (`M[i][k] <= M[i][j] + M[j][k]`) with zero diagonal (`M[i][i] === 0`).
  - `distance` may ALSO be **strongly asymmetric** AND **distinct from `travelTime`**
    (e.g., a fast corridor may have shorter `travelTime` but longer `distance`, whereas a
    congested shortcut may have shorter `distance` but longer `travelTime`).
- **Arbitrary Customer Array Ordering:** `instance.customers` contains `N` customers with
  distinct IDs `1..N`, which may appear in any order in the array. Always index into
  `travelTime` and `distance` by `customer.id`, not by array index.
- **Empty Instance Edge Case:** If `customers.length === 0`, return
  `{ feasible: true, routes: [], totalDistance: 0, vehicleCount: 0 }`.

---

## 2. Output Schema & Hard Feasibility Invariants

Return an object:
```js
{
  feasible: boolean,
  routes: number[][],
  totalDistance: number,
  vehicleCount: number,
}
```

### When a Feasible Solution Exists (`feasible: true`)
Every single invariant below is strictly verified by an independent validator:
1. `routes` is an array of **non-empty** arrays of integer customer IDs (`1..N`).
   Every route implicitly starts at depot `0` at `t = depot.readyTime` and returns to depot `0`.
2. **Exact Coverage:** Every customer ID `1..N` appears **exact count = 1** across all routes.
3. **Fleet Limit:** `vehicleCount === routes.length` and `routes.length <= instance.maxVehicles`.
4. **Vehicle Capacity:** For every route `r`:
   $$\sum_{c \in r} \text{demand}[c] \le \text{capacity}$$
5. **Hard Time Windows & Depot Horizon:** For every route `r = [c_1, c_2, ..., c_m]`,
   starting with `prev = 0` and `t = depot.readyTime`:
   - For each customer `c` in `r` in order:
     - `arrival = t + travelTime[prev][c]`
     - **Hard due-time bound:** `arrival <= c.dueTime` (strictly enforced; arriving at `c.dueTime + 1` is infeasible).
     - **Early arrival waiting:** `serviceStart = Math.max(arrival, c.readyTime)`
     - `t = serviceStart + c.serviceTime`
     - `prev = c`
   - **Depot return bound:** `t + travelTime[prev][0] <= depot.dueTime` (strictly enforced).
6. **Exact Total Distance:**
   `totalDistance` MUST equal the exact integer sum over all routes `r = [c_1, ..., c_m]` of:
   $$\text{distance}[0][c_1] + \sum_{k=1}^{m-1} \text{distance}[c_k][c_{k+1}] + \text{distance}[c_m][0]$$

### When No Feasible Solution Exists (`feasible: false`)
If NO route set satisfies all hard constraints simultaneously (for example: an unreachable
customer or depot return, mutually incompatible time windows forcing more than `maxVehicles`,
total demand exceeding `maxVehicles * capacity`, or capacity packing constraints requiring
more than `maxVehicles`), the solver MUST return:
```js
{ feasible: false, routes: [], totalDistance: 0, vehicleCount: 0 }
```

---

## 3. Hierarchical Lexicographic Objective

Among all feasible solutions, minimize `(vehicleCount, totalDistance)` **lexicographically**:
1. **Primary objective:** Minimize `vehicleCount` (number of routes used).
   Any feasible solution with strictly fewer vehicles is strictly better than any feasible
   solution with more vehicles, regardless of `totalDistance`.
2. **Secondary objective:** Given the minimum `vehicleCount`, minimize exact integer `totalDistance`.

---

## 4. Immutability, Determinism & Performance Expectations

- **Input Immutability:** `solveCVRPTW` MUST NOT mutate `instance`, `instance.depot`,
  `instance.customers`, any customer object, or any row/entry of `travelTime` or `distance`.
  The solver must succeed even if `instance` is deeply frozen with `Object.freeze`.
- **Determinism & Statelessness:** Calling `solveCVRPTW` multiple times on identical inputs
  (including interleaved with other instances) MUST be completely deterministic and produce
  identical outputs with no leaked module-level state.
- **Hidden Evaluation Scope & Speed Budget:**
  Hidden evaluation validates:
  - Exact global optimality (`0%` gap) on small hard instances (`N = 10..14`),
  - Feasibility recovery on tightly constrained interleaving puzzles where naive greedy methods fail,
  - Correctness and optimization quality under strongly asymmetric `travelTime` and distinct `distance` matrices,
  - Proven infeasibility detection across distinct structural infeasibility causes and exact boundary conditions,
  - Both fleet count and distance optimality quality across 12 diverse hard instances up to `N = 120`
    customers (clustered, uniform random, mixed clustered + random, asymmetric rush-hour traffic,
    tight bin-packing capacity with large demands, and narrow time-window bottlenecks),
  - Total wall-clock execution budget of only a few seconds across the entire benchmark suite.
""",
    "src/index.mjs": r"""export { solveCVRPTW } from './solver.mjs';
""",
    "src/solver.mjs": r"""/**
 * Starter CVRPTW solver — naive sequential nearest-neighbor builder.
 * Passes basic smoke tests; does not optimize fleet size or total distance
 * and does not perform backtracking or global infeasibility proofs.
 */
export function solveCVRPTW(instance, _options = {}) {
  const N = instance.customers.length;
  if (N === 0) {
    return { feasible: true, routes: [], totalDistance: 0, vehicleCount: 0 };
  }

  const custById = new Map();
  for (const c of instance.customers) {
    custById.set(c.id, c);
  }

  const visited = new Uint8Array(N + 1);
  let remaining = N;
  const routes = [];
  let totalDistance = 0;

  while (remaining > 0) {
    if (routes.length >= instance.maxVehicles) {
      return { feasible: false, routes: [], totalDistance: 0, vehicleCount: 0 };
    }

    const route = [];
    let load = 0;
    let prev = 0;
    let t = instance.depot.readyTime;
    let routeDist = 0;

    while (true) {
      let bestId = -1;
      let bestScore = Infinity;

      for (let id = 1; id <= N; id++) {
        if (visited[id]) continue;
        const c = custById.get(id);
        if (load + c.demand > instance.capacity) continue;
        const arr = t + instance.travelTime[prev][id];
        if (arr > c.dueTime) continue;
        const dep = Math.max(arr, c.readyTime) + c.serviceTime;
        if (dep + instance.travelTime[id][0] > instance.depot.dueTime) continue;

        const score = instance.distance[prev][id];
        if (score < bestScore) {
          bestScore = score;
          bestId = id;
        }
      }

      if (bestId === -1) break;
      const c = custById.get(bestId);
      const arr = t + instance.travelTime[prev][bestId];
      t = Math.max(arr, c.readyTime) + c.serviceTime;
      load += c.demand;
      routeDist += instance.distance[prev][bestId];
      prev = bestId;
      visited[bestId] = 1;
      remaining--;
      route.push(bestId);
    }

    if (route.length === 0) {
      return { feasible: false, routes: [], totalDistance: 0, vehicleCount: 0 };
    }
    routeDist += instance.distance[prev][0];
    totalDistance += routeDist;
    routes.push(route);
  }

  return {
    feasible: true,
    routes,
    totalDistance,
    vehicleCount: routes.length,
  };
}
""",
    "tests/smoke.test.mjs": r"""import test from 'node:test';
import assert from 'node:assert/strict';
import { solveCVRPTW } from '../src/index.mjs';

function assertFeasibleSolution(instance, result) {
  assert.equal(result.feasible, true, 'Expected feasible solution');
  assert.equal(result.vehicleCount, result.routes.length);
  assert.ok(result.routes.length <= instance.maxVehicles, 'Exceeded maxVehicles');

  const custById = new Map(instance.customers.map((c) => [c.id, c]));
  const seen = new Set();
  let computedDist = 0;

  for (const route of result.routes) {
    assert.ok(Array.isArray(route) && route.length > 0, 'Routes must be non-empty');
    let load = 0;
    let prev = 0;
    let t = instance.depot.readyTime;
    for (const cid of route) {
      assert.ok(!seen.has(cid), `Duplicate customer ${cid}`);
      seen.add(cid);
      const c = custById.get(cid);
      assert.ok(c, `Unknown customer ${cid}`);
      load += c.demand;
      assert.ok(load <= instance.capacity, `Capacity exceeded: ${load} > ${instance.capacity}`);
      const arr = t + instance.travelTime[prev][cid];
      assert.ok(arr <= c.dueTime, `Late arrival at ${cid}: ${arr} > ${c.dueTime}`);
      t = Math.max(arr, c.readyTime) + c.serviceTime;
      computedDist += instance.distance[prev][cid];
      prev = cid;
    }
    assert.ok(t + instance.travelTime[prev][0] <= instance.depot.dueTime, 'Late return to depot');
    computedDist += instance.distance[prev][0];
  }

  assert.equal(seen.size, instance.customers.length, 'Not all customers visited');
  assert.equal(result.totalDistance, computedDist, 'totalDistance mismatch');
}

test('smoke 1: basic 6-customer symmetric instance', () => {
  const coords = [
    [50, 50],
    [60, 50], [72, 52], [80, 60],
    [40, 50], [28, 48], [20, 40],
  ];
  const mat = coords.map((a, i) =>
    coords.map((b, j) => (i === j ? 0 : Math.round(Math.hypot(a[0] - b[0], a[1] - b[1]))))
  );
  const instance = {
    depot: { readyTime: 0, dueTime: 250 },
    capacity: 30,
    maxVehicles: 3,
    customers: [
      { id: 1, demand: 10, readyTime: 5, dueTime: 80, serviceTime: 5 },
      { id: 2, demand: 10, readyTime: 20, dueTime: 110, serviceTime: 5 },
      { id: 3, demand: 10, readyTime: 35, dueTime: 150, serviceTime: 5 },
      { id: 4, demand: 10, readyTime: 5, dueTime: 80, serviceTime: 5 },
      { id: 5, demand: 10, readyTime: 20, dueTime: 110, serviceTime: 5 },
      { id: 6, demand: 10, readyTime: 35, dueTime: 150, serviceTime: 5 },
    ],
    travelTime: mat,
    distance: mat.map((r) => r.slice()),
  };
  const res = solveCVRPTW(instance);
  assertFeasibleSolution(instance, res);
});

test('smoke 2: basic 6-customer asymmetric distinct distance/time instance', () => {
  const travelTime = [
    [0, 10, 18, 25, 12, 20, 28],
    [14, 0, 10, 18, 16, 22, 28],
    [22, 16, 0, 10, 24, 20, 24],
    [28, 22, 16, 0, 28, 24, 18],
    [15, 18, 24, 28, 0, 10, 18],
    [22, 24, 22, 26, 15, 0, 10],
    [30, 28, 24, 20, 22, 16, 0],
  ];
  const distance = [
    [0, 12, 20, 30, 11, 22, 32],
    [18, 0, 11, 22, 19, 25, 34],
    [26, 19, 0, 12, 28, 23, 27],
    [34, 26, 18, 0, 32, 28, 21],
    [17, 20, 27, 32, 0, 11, 22],
    [25, 27, 26, 30, 18, 0, 12],
    [34, 32, 28, 23, 26, 19, 0],
  ];
  const instance = {
    depot: { readyTime: 0, dueTime: 300 },
    capacity: 30,
    maxVehicles: 3,
    customers: [
      { id: 3, demand: 10, readyTime: 25, dueTime: 150, serviceTime: 5 },
      { id: 1, demand: 10, readyTime: 5, dueTime: 80, serviceTime: 5 },
      { id: 6, demand: 10, readyTime: 25, dueTime: 160, serviceTime: 5 },
      { id: 4, demand: 10, readyTime: 5, dueTime: 85, serviceTime: 5 },
      { id: 2, demand: 10, readyTime: 15, dueTime: 115, serviceTime: 5 },
      { id: 5, demand: 10, readyTime: 15, dueTime: 120, serviceTime: 5 },
    ],
    travelTime,
    distance,
  };
  const res = solveCVRPTW(instance);
  assertFeasibleSolution(instance, res);
});
""",
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/cvrptw.eval.test.mjs": r"""import test from 'node:test';
import assert from 'node:assert/strict';
import { performance } from 'node:perf_hooks';
import { solveCVRPTW } from '../src/index.mjs';

// =========================================================================
// Deterministic PRNG & Matrix Utilities
// =========================================================================
function createRng(seed) {
  let a = seed >>> 0;
  return function next() {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function randInt(rng, lo, hi) {
  return lo + Math.floor(rng() * (hi - lo + 1));
}

function shuffle(rng, arr) {
  const out = arr.slice();
  for (let i = out.length - 1; i > 0; i--) {
    const j = Math.floor(rng() * (i + 1));
    const tmp = out[i];
    out[i] = out[j];
    out[j] = tmp;
  }
  return out;
}

function enforceTriangleInequality(mat) {
  const n = mat.length;
  for (let i = 0; i < n; i++) mat[i][i] = 0;
  for (let k = 0; k < n; k++) {
    const mk = mat[k];
    for (let i = 0; i < n; i++) {
      const mi = mat[i];
      const mik = mi[k];
      for (let j = 0; j < n; j++) {
        const alt = mik + mk[j];
        if (alt < mi[j]) mi[j] = alt;
      }
    }
  }
  return mat;
}

function buildEuclideanMatrix(coords) {
  const n = coords.length;
  const mat = Array.from({ length: n }, () => new Array(n).fill(0));
  for (let i = 0; i < n; i++) {
    for (let j = 0; j < n; j++) {
      if (i === j) continue;
      const dx = coords[i][0] - coords[j][0];
      const dy = coords[i][1] - coords[j][1];
      mat[i][j] = Math.max(1, Math.round(Math.hypot(dx, dy)));
    }
  }
  return enforceTriangleInequality(mat);
}

function buildAsymmetricMatrices(coords, rng, {
  timeBias = 0.55,
  distBias = 0.45,
  divergeFactor = 0.45,
  ringBias = 0.40,
} = {}) {
  const n = coords.length;
  const tt = Array.from({ length: n }, () => new Array(n).fill(0));
  const dd = Array.from({ length: n }, () => new Array(n).fill(0));
  const cx = coords[0][0];
  const cy = coords[0][1];

  for (let i = 0; i < n; i++) {
    for (let j = 0; j < n; j++) {
      if (i === j) continue;
      const dx = coords[j][0] - coords[i][0];
      const dy = coords[j][1] - coords[i][1];
      const base = Math.max(2, Math.hypot(dx, dy));

      const vx1 = coords[i][0] - cx;
      const vy1 = coords[i][1] - cy;
      const vx2 = coords[j][0] - cx;
      const vy2 = coords[j][1] - cy;
      const cross = vx1 * vy2 - vy1 * vx2;
      const ccw = cross > 0 ? 1 : (cross < 0 ? -1 : 0);

      const eastFactor = dx >= 0 ? (1 - timeBias * 0.35) : (1 + timeBias * 0.75);
      const cwFactor = ccw < 0 ? (1 - ringBias * 0.30) : (1 + ringBias * 0.65);

      const corridor = rng();
      let tMult = eastFactor * cwFactor * (0.85 + rng() * 0.30);
      let dMult = (dx >= 0 ? (1 + distBias * 0.30) : (1 - distBias * 0.15)) *
                  (ccw < 0 ? (1 - distBias * 0.25) : (1 + distBias * 0.55)) *
                  (0.85 + rng() * 0.30);

      if (corridor < 0.30) {
        tMult *= (1 - divergeFactor * 0.45);
        dMult *= (1 + divergeFactor * 0.75);
      } else if (corridor > 0.70) {
        tMult *= (1 + divergeFactor * 0.70);
        dMult *= (1 - divergeFactor * 0.35);
      }

      tt[i][j] = Math.max(2, Math.round(base * tMult));
      dd[i][j] = Math.max(2, Math.round(base * dMult));
    }
  }
  enforceTriangleInequality(tt);
  enforceTriangleInequality(dd);
  return { travelTime: tt, distance: dd };
}

function permuteInstanceIds(instance, rng) {
  const N = instance.customers.length;
  const perm = shuffle(rng, Array.from({ length: N }, (_, i) => i + 1));
  const inv = new Array(N + 1);
  inv[0] = 0;
  for (let oldId = 1; oldId <= N; oldId++) {
    inv[perm[oldId - 1]] = oldId;
  }
  const newCustomers = instance.customers.map((c) => ({
    id: perm[c.id - 1],
    demand: c.demand,
    readyTime: c.readyTime,
    dueTime: c.dueTime,
    serviceTime: c.serviceTime,
  }));
  const shuffledCustomers = shuffle(rng, newCustomers);

  const M = N + 1;
  const newTT = Array.from({ length: M }, () => new Array(M).fill(0));
  const newDD = Array.from({ length: M }, () => new Array(M).fill(0));
  for (let i = 0; i < M; i++) {
    for (let j = 0; j < M; j++) {
      newTT[i][j] = instance.travelTime[inv[i]][inv[j]];
      newDD[i][j] = instance.distance[inv[i]][inv[j]];
    }
  }
  return {
    depot: { ...instance.depot },
    capacity: instance.capacity,
    maxVehicles: instance.maxVehicles,
    customers: shuffledCustomers,
    travelTime: newTT,
    distance: newDD,
  };
}

// =========================================================================
// Independent Strict Verifier
// =========================================================================
function verifySolution(instance, result) {
  assert.ok(result && typeof result === 'object', 'Result must be an object');
  assert.equal(typeof result.feasible, 'boolean', 'result.feasible must be boolean');
  assert.ok(Array.isArray(result.routes), 'result.routes must be an array');
  assert.ok(
    Number.isInteger(result.totalDistance) && result.totalDistance >= 0,
    `result.totalDistance must be a non-negative integer, got ${result.totalDistance}`
  );
  assert.ok(
    Number.isInteger(result.vehicleCount) && result.vehicleCount >= 0,
    `result.vehicleCount must be a non-negative integer, got ${result.vehicleCount}`
  );

  if (!result.feasible) {
    assert.deepEqual(result.routes, [], 'Infeasible result must return routes=[]');
    assert.equal(result.totalDistance, 0, 'Infeasible result must return totalDistance=0');
    assert.equal(result.vehicleCount, 0, 'Infeasible result must return vehicleCount=0');
    return { feasible: false, totalDistance: 0, vehicleCount: 0 };
  }

  const N = instance.customers.length;
  const custById = new Map();
  for (const c of instance.customers) custById.set(c.id, c);

  assert.equal(
    result.vehicleCount,
    result.routes.length,
    `vehicleCount (${result.vehicleCount}) !== routes.length (${result.routes.length})`
  );
  assert.ok(
    result.routes.length <= instance.maxVehicles,
    `Exceeded maxVehicles: ${result.routes.length} > ${instance.maxVehicles}`
  );

  const seen = new Uint8Array(N + 1);
  let totalDist = 0;

  for (let rIdx = 0; rIdx < result.routes.length; rIdx++) {
    const route = result.routes[rIdx];
    assert.ok(Array.isArray(route) && route.length > 0, `Route ${rIdx} must be non-empty array`);

    let load = 0;
    let prev = 0;
    let t = instance.depot.readyTime;

    for (let p = 0; p < route.length; p++) {
      const cid = route[p];
      assert.ok(
        Number.isInteger(cid) && cid >= 1 && cid <= N,
        `Route ${rIdx}[${p}] invalid customer id: ${cid}`
      );
      assert.equal(seen[cid], 0, `Customer ${cid} visited more than once`);
      seen[cid] = 1;

      const cust = custById.get(cid);
      assert.ok(cust, `Missing customer ${cid}`);
      load += cust.demand;
      assert.ok(
        load <= instance.capacity,
        `Route ${rIdx} exceeds capacity: ${load} > ${instance.capacity}`
      );

      const arrival = t + instance.travelTime[prev][cid];
      assert.ok(
        arrival <= cust.dueTime,
        `Route ${rIdx} misses dueTime at customer ${cid}: arrival ${arrival} > due ${cust.dueTime}`
      );
      const serviceStart = Math.max(arrival, cust.readyTime);
      t = serviceStart + cust.serviceTime;
      totalDist += instance.distance[prev][cid];
      prev = cid;
    }

    const returnTime = t + instance.travelTime[prev][0];
    assert.ok(
      returnTime <= instance.depot.dueTime,
      `Route ${rIdx} misses depot dueTime: return ${returnTime} > depotDue ${instance.depot.dueTime}`
    );
    totalDist += instance.distance[prev][0];
  }

  for (let id = 1; id <= N; id++) {
    assert.equal(seen[id], 1, `Customer ${id} was not visited`);
  }

  assert.equal(
    result.totalDistance,
    totalDist,
    `Reported totalDistance (${result.totalDistance}) !== exact recomputed (${totalDist})`
  );

  return { feasible: true, totalDistance: totalDist, vehicleCount: result.routes.length };
}

function assertLexicographicBudget(label, verified, targetV, targetD) {
  assert.equal(verified.feasible, true, `[${label}] Expected feasible solution`);
  const ok =
    verified.vehicleCount < targetV ||
    (verified.vehicleCount === targetV && verified.totalDistance <= targetD);
  assert.ok(
    ok,
    `[${label}] Missed optimality budget: got (V=${verified.vehicleCount}, D=${verified.totalDistance}), ` +
    `required <= (V=${targetV}, D=${targetD}) lexicographically`
  );
}

// =========================================================================
// Exact Small-N Global Optimum Oracle (Pareto Held-Karp + Exact Set Partitioning)
// =========================================================================
function solveExactSmall(instance) {
  const N = instance.customers.length;
  const M = N + 1;
  const depotReady = instance.depot.readyTime;
  const depotDue = instance.depot.dueTime;
  const cap = instance.capacity;
  const maxV = instance.maxVehicles;

  const dem = new Int32Array(M);
  const rdy = new Int32Array(M);
  const due = new Int32Array(M);
  const srv = new Int32Array(M);
  for (const c of instance.customers) {
    dem[c.id] = c.demand;
    rdy[c.id] = c.readyTime;
    due[c.id] = c.dueTime;
    srv[c.id] = c.serviceTime;
  }
  const tt = instance.travelTime;
  const dd = instance.distance;

  const numMasks = 1 << N;
  const maskDemand = new Int32Array(numMasks);
  for (let mask = 1; mask < numMasks; mask++) {
    const lsb = mask & -mask;
    const bit = 31 - Math.clz32(lsb);
    maskDemand[mask] = maskDemand[mask ^ lsb] + dem[bit + 1];
  }

  const states = new Map();
  const bestRouteCost = new Int32Array(numMasks).fill(0x7fffffff);

  function addPareto(key, t, d) {
    let list = states.get(key);
    if (!list) {
      states.set(key, [t, d]);
      return;
    }
    for (let i = 0; i < list.length; i += 2) {
      if (list[i] <= t && list[i + 1] <= d) return;
    }
    const next = [];
    let inserted = false;
    for (let i = 0; i < list.length; i += 2) {
      const et = list[i];
      const ed = list[i + 1];
      if (t <= et && d <= ed) continue;
      if (!inserted && t < et) {
        next.push(t, d);
        inserted = true;
      }
      next.push(et, ed);
    }
    if (!inserted) next.push(t, d);
    states.set(key, next);
  }

  for (let b = 0; b < N; b++) {
    const cid = b + 1;
    if (dem[cid] > cap) continue;
    const arr = depotReady + tt[0][cid];
    if (arr > due[cid]) continue;
    const dep = Math.max(arr, rdy[cid]) + srv[cid];
    if (dep + tt[cid][0] > depotDue) continue;
    addPareto((1 << b) * N + b, dep, dd[0][cid]);
  }

  for (let mask = 1; mask < numMasks; mask++) {
    if (maskDemand[mask] > cap) continue;
    const remCap = cap - maskDemand[mask];
    for (let lastB = 0; lastB < N; lastB++) {
      if (!(mask & (1 << lastB))) continue;
      const list = states.get(mask * N + lastB);
      if (!list) continue;
      const u = lastB + 1;

      const retT = tt[u][0];
      const retD = dd[u][0];
      let bestC = bestRouteCost[mask];
      for (let i = 0; i < list.length; i += 2) {
        if (list[i] + retT <= depotDue) {
          const total = list[i + 1] + retD;
          if (total < bestC) bestC = total;
        }
      }
      bestRouteCost[mask] = bestC;

      for (let nxtB = 0; nxtB < N; nxtB++) {
        if (mask & (1 << nxtB)) continue;
        const v = nxtB + 1;
        if (dem[v] > remCap) continue;
        const tUV = tt[u][v];
        const dUV = dd[u][v];
        const dueV = due[v];
        const rdyV = rdy[v];
        const srvV = srv[v];
        const retV = tt[v][0];
        const nKey = (mask | (1 << nxtB)) * N + nxtB;
        for (let i = 0; i < list.length; i += 2) {
          const arr = list[i] + tUV;
          if (arr > dueV) break;
          const dep = (arr > rdyV ? arr : rdyV) + srvV;
          if (dep + retV > depotDue) continue;
          addPareto(nKey, dep, list[i + 1] + dUV);
        }
      }
    }
  }

  const routesByBit = Array.from({ length: N }, () => []);
  for (let mask = 1; mask < numMasks; mask++) {
    if (bestRouteCost[mask] < 0x7fffffff) {
      const bit = 31 - Math.clz32(mask & -mask);
      routesByBit[bit].push(mask);
    }
  }

  const INF_V = 1000;
  const dpV = new Int16Array(numMasks).fill(INF_V);
  const dpD = new Int32Array(numMasks).fill(0x7fffffff);
  dpV[0] = 0;
  dpD[0] = 0;

  for (let rem = 1; rem < numMasks; rem++) {
    const bit = 31 - Math.clz32(rem & -rem);
    const cand = routesByBit[bit];
    let bestV = INF_V;
    let bestD = 0x7fffffff;
    for (let i = 0; i < cand.length; i++) {
      const r = cand[i];
      if ((r & rem) !== r) continue;
      const rest = rem ^ r;
      const rv = dpV[rest] + 1;
      if (rv > maxV || rv > bestV) continue;
      const rd = dpD[rest] + bestRouteCost[r];
      if (rv < bestV || rd < bestD) {
        bestV = rv;
        bestD = rd;
      }
    }
    dpV[rem] = bestV;
    dpD[rem] = bestD;
  }

  const full = numMasks - 1;
  if (dpV[full] > maxV) {
    return { feasible: false, vehicleCount: 0, totalDistance: 0 };
  }
  return { feasible: true, vehicleCount: dpV[full], totalDistance: dpD[full] };
}

// =========================================================================
// Deterministic Benchmark Instance Builders
// =========================================================================
function buildExactSmallInstances() {
  const instances = [];

  // 1A: N = 10 tight windows + capacity + asymmetric
  {
    const rng = createRng(10101);
    const N = 10;
    const coords = [[50, 50]];
    for (let i = 0; i < N; i++) coords.push([randInt(rng, 5, 95), randInt(rng, 5, 95)]);
    const { travelTime, distance } = buildAsymmetricMatrices(coords, rng, { timeBias: 0.45, distBias: 0.40, divergeFactor: 0.40 });
    const depot = { readyTime: 0, dueTime: 320 };
    const customers = [];
    for (let i = 1; i <= N; i++) {
      const minA = travelTime[0][i];
      const srv = randInt(rng, 8, 15);
      const maxD = depot.dueTime - srv - travelTime[i][0];
      const ready = randInt(rng, minA, Math.max(minA, maxD - 65));
      const due = Math.min(maxD, ready + randInt(rng, 45, 85));
      customers.push({ id: i, demand: randInt(rng, 10, 22), readyTime: ready, dueTime: due, serviceTime: srv });
    }
    instances.push({
      name: 'exact-small-10',
      expectedV: 4,
      expectedD: 534,
      instance: permuteInstanceIds({ depot, capacity: 45, maxVehicles: 5, customers, travelTime, distance }, rng),
    });
  }

  // 1B: N = 12 asymmetric distinct travelTime vs distance (Pareto trade-off)
  {
    const rng = createRng(12012);
    const N = 12;
    const coords = [[50, 50]];
    for (let i = 0; i < N; i++) coords.push([randInt(rng, 5, 95), randInt(rng, 5, 95)]);
    const { travelTime, distance } = buildAsymmetricMatrices(coords, rng, { timeBias: 0.60, distBias: 0.50, divergeFactor: 0.60 });
    const depot = { readyTime: 0, dueTime: 380 };
    const customers = [];
    for (let i = 1; i <= N; i++) {
      const minA = travelTime[0][i];
      const srv = randInt(rng, 10, 15);
      const maxD = depot.dueTime - srv - travelTime[i][0];
      const ready = randInt(rng, minA, Math.max(minA, maxD - 70));
      const due = Math.min(maxD, ready + randInt(rng, 55, 95));
      customers.push({ id: i, demand: randInt(rng, 12, 26), readyTime: ready, dueTime: due, serviceTime: srv });
    }
    instances.push({
      name: 'exact-small-12-asym',
      expectedV: 4,
      expectedD: 466,
      instance: permuteInstanceIds({ depot, capacity: 60, maxVehicles: 6, customers, travelTime, distance }, rng),
    });
  }

  // 1C: N = 13 tight fleet + capacity + time windows
  {
    const rng = createRng(13013);
    const N = 13;
    const coords = [[50, 50]];
    for (let i = 0; i < N; i++) coords.push([randInt(rng, 5, 95), randInt(rng, 5, 95)]);
    const tt = buildEuclideanMatrix(coords);
    const dd = tt.map((r) => r.slice());
    const depot = { readyTime: 0, dueTime: 360 };
    const customers = [];
    for (let i = 1; i <= N; i++) {
      const minA = tt[0][i];
      const srv = 10;
      const maxD = depot.dueTime - srv - tt[i][0];
      const ready = randInt(rng, minA, Math.max(minA, maxD - 60));
      const due = Math.min(maxD, ready + randInt(rng, 45, 90));
      customers.push({ id: i, demand: randInt(rng, 15, 34), readyTime: ready, dueTime: due, serviceTime: srv });
    }
    instances.push({
      name: 'exact-small-13-fleet',
      expectedV: 5,
      expectedD: 487,
      instance: permuteInstanceIds({ depot, capacity: 75, maxVehicles: 6, customers, travelTime: tt, distance: dd }, rng),
    });
  }

  return instances;
}

function buildFeasibilityPuzzle18() {
  const rng = createRng(20218);
  const K = 3;
  const perRoute = 6;
  const N = K * perRoute;
  const depot = { readyTime: 0, dueTime: 520 };
  const capacity = 30;
  const demandTemplates = [
    [7, 4, 6, 3, 6, 4],
    [6, 5, 7, 3, 5, 4],
    [8, 3, 5, 5, 6, 3],
  ];
  const waveCenters = [
    [25, 25], [75, 25], [75, 75], [25, 75], [50, 15], [50, 85],
  ];
  const coords = [[50, 50]];
  const plantedRoutes = [[], [], []];
  const custDemands = new Array(N + 1).fill(0);
  const waveOrder = [
    [0, 2, 4, 1, 3, 5],
    [1, 3, 5, 2, 4, 0],
    [2, 4, 0, 3, 5, 1],
  ];
  let cid = 1;
  for (let r = 0; r < K; r++) {
    for (let step = 0; step < perRoute; step++) {
      const wc = waveCenters[waveOrder[r][step]];
      coords.push([wc[0] + randInt(rng, -6, 6), wc[1] + randInt(rng, -6, 6)]);
      plantedRoutes[r].push(cid);
      custDemands[cid] = demandTemplates[r][step];
      cid++;
    }
  }
  const tt = buildEuclideanMatrix(coords);
  const dd = tt.map((r) => r.slice());
  const customers = [];
  for (let r = 0; r < K; r++) {
    let prev = 0;
    let t = depot.readyTime + r * 3;
    for (let step = 0; step < perRoute; step++) {
      const c = plantedRoutes[r][step];
      const arr = t + tt[prev][c];
      const srv = 8;
      const earlySlack = randInt(rng, 2, 5);
      const lateSlack = randInt(rng, 3, 6);
      const readyTime = Math.max(0, arr - earlySlack);
      const dueTime = arr + lateSlack;
      t = Math.max(arr, readyTime) + srv;
      prev = c;
      customers.push({ id: c, demand: custDemands[c], readyTime, dueTime, serviceTime: srv });
    }
  }
  return permuteInstanceIds({ depot, capacity, maxVehicles: K, customers, travelTime: tt, distance: dd }, rng);
}

function buildAsymmetric20() {
  const rng = createRng(30320);
  const N = 20;
  const coords = [[50, 50]];
  for (let i = 0; i < N; i++) {
    const angle = (2 * Math.PI * i) / N + (rng() - 0.5) * 0.25;
    const rad = randInt(rng, 18, 46);
    coords.push([
      Math.round(50 + Math.cos(angle) * rad),
      Math.round(50 + Math.sin(angle) * rad),
    ]);
  }
  const { travelTime, distance } = buildAsymmetricMatrices(coords, rng, {
    timeBias: 0.75,
    distBias: 0.65,
    divergeFactor: 0.70,
    ringBias: 0.70,
  });
  const depot = { readyTime: 0, dueTime: 520 };
  const customers = [];
  for (let i = 1; i <= N; i++) {
    const minA = travelTime[0][i];
    const srv = randInt(rng, 8, 14);
    const maxD = depot.dueTime - srv - travelTime[i][0];
    const ready = randInt(rng, minA, Math.max(minA, maxD - 90));
    const due = Math.min(maxD, ready + randInt(rng, 55, 110));
    customers.push({ id: i, demand: randInt(rng, 10, 25), readyTime: ready, dueTime: due, serviceTime: srv });
  }
  return permuteInstanceIds({ depot, capacity: 85, maxVehicles: 6, customers, travelTime, distance }, rng);
}

function buildClusteredInstance(seed, N, numClusters, capacity, horizon, twMin, twMax, maxVehicles) {
  const rng = createRng(seed);
  const coords = [[50, 50]];
  const centers = [];
  for (let k = 0; k < numClusters; k++) {
    const ang = (2 * Math.PI * k) / numClusters + (rng() - 0.5) * 0.25;
    const rad = randInt(rng, 22, 42);
    centers.push([
      Math.max(8, Math.min(92, Math.round(50 + Math.cos(ang) * rad))),
      Math.max(8, Math.min(92, Math.round(50 + Math.sin(ang) * rad))),
    ]);
  }
  for (let i = 1; i <= N; i++) {
    const cIdx = (i - 1) % numClusters;
    const cx = centers[cIdx][0];
    const cy = centers[cIdx][1];
    coords.push([
      Math.max(0, Math.min(100, cx + randInt(rng, -9, 9))),
      Math.max(0, Math.min(100, cy + randInt(rng, -9, 9))),
    ]);
  }
  const tt = buildEuclideanMatrix(coords);
  const dd = tt.map((r) => r.slice());
  const depot = { readyTime: 0, dueTime: horizon };
  const customers = [];
  for (let i = 1; i <= N; i++) {
    const minA = tt[0][i];
    const srv = randInt(rng, 10, 16);
    const maxD = horizon - srv - tt[i][0];
    const usable = Math.max(10, maxD - minA - twMax);
    const wave = i % 3;
    const waveBase = minA + Math.floor((usable * wave) / 3);
    const waveSpan = Math.max(10, Math.floor(usable / 2));
    const ready = Math.min(maxD - twMin, waveBase + randInt(rng, 0, waveSpan));
    const due = Math.min(maxD, ready + randInt(rng, twMin, twMax));
    customers.push({
      id: i,
      demand: randInt(rng, 10, 26),
      readyTime: Math.max(minA, ready),
      dueTime: Math.max(Math.max(minA, ready), due),
      serviceTime: srv,
    });
  }
  return permuteInstanceIds({ depot, capacity, maxVehicles, customers, travelTime: tt, distance: dd }, rng);
}

function buildRandomInstance(seed, N, capacity, horizon, twMin, twMax, maxVehicles) {
  const rng = createRng(seed);
  const coords = [[50, 50]];
  for (let i = 0; i < N; i++) coords.push([randInt(rng, 0, 100), randInt(rng, 0, 100)]);
  const tt = buildEuclideanMatrix(coords);
  const dd = tt.map((r) => r.slice());
  const depot = { readyTime: 0, dueTime: horizon };
  const customers = [];
  for (let i = 1; i <= N; i++) {
    const minA = tt[0][i];
    const srv = randInt(rng, 10, 15);
    const maxD = horizon - srv - tt[i][0];
    const ready = randInt(rng, minA, Math.max(minA, maxD - twMin));
    const due = Math.min(maxD, ready + randInt(rng, twMin, twMax));
    customers.push({ id: i, demand: randInt(rng, 9, 27), readyTime: ready, dueTime: due, serviceTime: srv });
  }
  return permuteInstanceIds({ depot, capacity, maxVehicles, customers, travelTime: tt, distance: dd }, rng);
}

function buildMixedRCInstance(seed, N, numClusters, capacity, horizon, twMin, twMax, maxVehicles) {
  const rng = createRng(seed);
  const coords = [[50, 50]];
  const centers = [];
  for (let k = 0; k < numClusters; k++) {
    const ang = (2 * Math.PI * k) / numClusters + 0.35;
    const rad = randInt(rng, 25, 42);
    centers.push([
      Math.max(8, Math.min(92, Math.round(50 + Math.cos(ang) * rad))),
      Math.max(8, Math.min(92, Math.round(50 + Math.sin(ang) * rad))),
    ]);
  }
  const half = Math.floor(N / 2);
  for (let i = 1; i <= N; i++) {
    if (i <= half) {
      const c = centers[(i - 1) % numClusters];
      coords.push([
        Math.max(0, Math.min(100, c[0] + randInt(rng, -8, 8))),
        Math.max(0, Math.min(100, c[1] + randInt(rng, -8, 8))),
      ]);
    } else {
      coords.push([randInt(rng, 0, 100), randInt(rng, 0, 100)]);
    }
  }
  const tt = buildEuclideanMatrix(coords);
  const dd = tt.map((r) => r.slice());
  const depot = { readyTime: 0, dueTime: horizon };
  const customers = [];
  for (let i = 1; i <= N; i++) {
    const minA = tt[0][i];
    const srv = randInt(rng, 10, 15);
    const maxD = horizon - srv - tt[i][0];
    const ready = randInt(rng, minA, Math.max(minA, maxD - twMin));
    const due = Math.min(maxD, ready + randInt(rng, twMin, twMax));
    customers.push({ id: i, demand: randInt(rng, 10, 28), readyTime: ready, dueTime: due, serviceTime: srv });
  }
  return permuteInstanceIds({ depot, capacity, maxVehicles, customers, travelTime: tt, distance: dd }, rng);
}

function buildAsymmetricRushHourInstance(seed, N, capacity, horizon, twMin, twMax, maxVehicles) {
  const rng = createRng(seed);
  const coords = [[50, 50]];
  for (let i = 0; i < N; i++) {
    if (i < N * 0.4) {
      const c = [[22, 24], [78, 26], [76, 76], [24, 74]][i % 4];
      coords.push([
        Math.max(0, Math.min(100, c[0] + randInt(rng, -10, 10))),
        Math.max(0, Math.min(100, c[1] + randInt(rng, -10, 10))),
      ]);
    } else {
      coords.push([randInt(rng, 2, 98), randInt(rng, 2, 98)]);
    }
  }
  const { travelTime, distance } = buildAsymmetricMatrices(coords, rng, {
    timeBias: 0.65,
    distBias: 0.55,
    divergeFactor: 0.55,
    ringBias: 0.55,
  });
  const depot = { readyTime: 0, dueTime: horizon };
  const customers = [];
  for (let i = 1; i <= N; i++) {
    const minA = travelTime[0][i];
    const srv = randInt(rng, 10, 15);
    const maxD = horizon - srv - travelTime[i][0];
    const ready = randInt(rng, minA, Math.max(minA, maxD - twMin));
    const due = Math.min(maxD, ready + randInt(rng, twMin, twMax));
    customers.push({ id: i, demand: randInt(rng, 10, 28), readyTime: ready, dueTime: due, serviceTime: srv });
  }
  return permuteInstanceIds({ depot, capacity, maxVehicles, customers, travelTime, distance }, rng);
}

function buildBinPackingInstance(seed, N, horizon, maxVehicles) {
  const rng = createRng(seed);
  const coords = [[50, 50]];
  for (let i = 0; i < N; i++) coords.push([randInt(rng, 2, 98), randInt(rng, 2, 98)]);
  const tt = buildEuclideanMatrix(coords);
  const dd = tt.map((r) => r.slice());
  const depot = { readyTime: 0, dueTime: horizon };
  const capacity = 100;
  const customers = [];
  const numHeavy = Math.floor(N * 0.42);
  for (let i = 1; i <= N; i++) {
    const minA = tt[0][i];
    const srv = randInt(rng, 10, 15);
    const maxD = horizon - srv - tt[i][0];
    const demand = i <= numHeavy ? randInt(rng, 51, 65) : randInt(rng, 30, 49);
    const ready = randInt(rng, minA, Math.max(minA, maxD - 95));
    const due = Math.min(maxD, ready + randInt(rng, 85, 155));
    customers.push({ id: i, demand, readyTime: ready, dueTime: due, serviceTime: srv });
  }
  return permuteInstanceIds({ depot, capacity, maxVehicles, customers, travelTime: tt, distance: dd }, rng);
}

function buildTightTWBottleneck80(seed) {
  const rng = createRng(seed);
  const K = 11;
  const N = 80;
  const capacity = 140;
  const horizon = 720;
  const coords = [[50, 50]];
  for (let i = 0; i < N; i++) coords.push([randInt(rng, 2, 98), randInt(rng, 2, 98)]);
  const tt = buildEuclideanMatrix(coords);
  const dd = tt.map((r) => r.slice());

  const indexed = Array.from({ length: N }, (_, idx) => {
    const id = idx + 1;
    return { id, ang: Math.atan2(coords[id][1] - 50, coords[id][0] - 50) };
  }).sort((a, b) => a.ang - b.ang);

  const routes = Array.from({ length: K }, () => []);
  for (let i = 0; i < N; i++) routes[Math.floor((i * K) / N)].push(indexed[i].id);
  for (let r = 0; r < K; r++) {
    const nextR = (r + 1) % K;
    const len = Math.min(routes[r].length, routes[nextR].length);
    for (let pos = 1; pos < len; pos += 2) {
      const tmp = routes[r][pos];
      routes[r][pos] = routes[nextR][pos];
      routes[nextR][pos] = tmp;
    }
    const mid = Math.floor(routes[r].length / 2);
    routes[r] = shuffle(rng, routes[r].slice(0, mid)).concat(shuffle(rng, routes[r].slice(mid)));
  }

  const customers = [];
  for (let r = 0; r < K; r++) {
    let prev = 0;
    let t = randInt(rng, 0, 20);
    const len = routes[r].length;
    let remCap = capacity;
    for (let p = 0; p < len; p++) {
      const cid = routes[r][p];
      const maxHere = Math.min(24, remCap - (len - 1 - p) * 10);
      const dem = randInt(rng, 10, Math.max(10, maxHere));
      remCap -= dem;
      const arr = t + tt[prev][cid];
      const srv = randInt(rng, 10, 14);
      const width = randInt(rng, 15, 30);
      const early = randInt(rng, 4, Math.max(4, width - 5));
      const late = width - early;
      const readyTime = Math.max(tt[0][cid], arr - early);
      const dueTime = arr + late;
      t = Math.max(arr, readyTime) + srv + randInt(rng, 0, 8);
      prev = cid;
      customers.push({ id: cid, demand: dem, readyTime, dueTime, serviceTime: srv });
    }
  }
  return permuteInstanceIds({ depot: { readyTime: 0, dueTime: horizon }, capacity, maxVehicles: K, customers, travelTime: tt, distance: dd }, rng);
}

const HARD_SPECS = [
  { id: 'C-60',     title: '5. Hard C-60: Clustered tight-window (N=60)',               targetV: 10, targetD: 1065, build: () => buildClusteredInstance(50060, 60, 6, 120, 720, 35, 65, 10) },
  { id: 'C-100',    title: '6. Hard C-100: Clustered tight-window (N=100)',             targetV: 13, targetD: 1625, build: () => buildClusteredInstance(50100, 100, 8, 140, 860, 35, 70, 15) },
  { id: 'R-50',     title: '7. Hard R-50: Uniform random tight-window (N=50)',          targetV: 8,  targetD: 1285, build: () => buildRandomInstance(60050, 50, 120, 540, 45, 90, 10) },
  { id: 'R-90',     title: '8. Hard R-90: Uniform random tight-window (N=90)',          targetV: 12, targetD: 1845, build: () => buildRandomInstance(60090, 90, 140, 620, 45, 95, 12) },
  { id: 'R-110',    title: '9. Hard R-110: Uniform random tight-window (N=110)',        targetV: 13, targetD: 2015, build: () => buildRandomInstance(60110, 110, 150, 680, 45, 95, 15) },
  { id: 'RC-70',    title: '10. Hard RC-70: Mixed clustered + random (N=70)',           targetV: 11, targetD: 1295, build: () => buildMixedRCInstance(70070, 70, 5, 130, 600, 45, 90, 13) },
  { id: 'RC-120',   title: '11. Hard RC-120: Mixed clustered + random (N=120)',         targetV: 16, targetD: 2255, build: () => buildMixedRCInstance(70120, 120, 6, 150, 720, 45, 95, 18) },
  { id: 'ASYM-80',  title: '12. Hard ASYM-80: Asymmetric rush-hour traffic (N=80)',     targetV: 12, targetD: 1585, build: () => buildAsymmetricRushHourInstance(80080, 80, 130, 720, 60, 120, 14) },
  { id: 'ASYM-100', title: '13. Hard ASYM-100: Asymmetric rush-hour traffic (N=100)',   targetV: 14, targetD: 1820, build: () => buildAsymmetricRushHourInstance(80100, 100, 145, 780, 60, 120, 16) },
  { id: 'BIN-75',   title: '14. Hard BIN-75: Tight bin-packing capacity (N=75)',        targetV: 36, targetD: 3435, build: () => buildBinPackingInstance(90075, 75, 580, 36) },
  { id: 'BIN-95',   title: '15. Hard BIN-95: Tight bin-packing capacity (N=95)',        targetV: 46, targetD: 4025, build: () => buildBinPackingInstance(90095, 95, 620, 48) },
  { id: 'TWB-80',   title: '16. Hard TWB-80: Narrow time-window bottleneck (N=80)',     targetV: 11, targetD: 1695, build: () => buildTightTWBottleneck80(95080) },
];

const SUITE_TIME_BUDGET_MS = 5000;
const hardTimings = new Map();
const hardPassed = new Map();

function deepFreeze(obj) {
  if (obj && typeof obj === 'object') {
    Object.freeze(obj);
    for (const val of Object.values(obj)) {
      if (val && typeof val === 'object' && !Object.isFrozen(val)) {
        deepFreeze(val);
      }
    }
  }
  return obj;
}

// =========================================================================
// TESTS 1..4: Exact Optima, Feasibility Puzzle, Asymmetry & Infeasibility
// =========================================================================
test('1. Exact global optima on small hard instances (N=10, 12, 13; 0% gap)', () => {
  const cases = buildExactSmallInstances();
  for (const { name, expectedV, expectedD, instance } of cases) {
    const exactOpt = solveExactSmall(instance);
    assert.equal(exactOpt.feasible, true);
    assert.equal(exactOpt.vehicleCount, expectedV);
    assert.equal(exactOpt.totalDistance, expectedD);

    const res = solveCVRPTW(instance);
    const ver = verifySolution(instance, res);
    assert.equal(ver.feasible, true, `[${name}] Must find feasible solution`);
    assert.equal(
      ver.vehicleCount,
      exactOpt.vehicleCount,
      `[${name}] Must match exact optimal vehicleCount=${exactOpt.vehicleCount}, got ${ver.vehicleCount}`
    );
    assert.equal(
      ver.totalDistance,
      exactOpt.totalDistance,
      `[${name}] Must match exact global optimal totalDistance=${exactOpt.totalDistance}, got ${ver.totalDistance}`
    );
  }
});

test('2. Tight time-window feasibility puzzle (N=18, maxVehicles=3)', () => {
  const instance = buildFeasibilityPuzzle18();
  const res = solveCVRPTW(instance);
  const ver = verifySolution(instance, res);
  assertLexicographicBudget('PUZZLE-18', ver, 3, 840);
});

test('3. Strongly asymmetric travelTime & distinct distance optimization (N=20)', () => {
  const instance = buildAsymmetric20();
  const res = solveCVRPTW(instance);
  const ver = verifySolution(instance, res);
  assertLexicographicBudget('ASYM-20', ver, 5, 712);
});

test('4. Proven infeasible instances (4 distinct causes) & exact boundary twins', () => {
  // 4A: Asymmetric return to depot misses depot.dueTime by 1 (101 > 100)
  const retInf = {
    depot: { readyTime: 0, dueTime: 100 },
    capacity: 50,
    maxVehicles: 3,
    customers: [
      { id: 1, demand: 10, readyTime: 10, dueTime: 40, serviceTime: 10 },
      { id: 2, demand: 10, readyTime: 35, dueTime: 45, serviceTime: 16 },
      { id: 3, demand: 10, readyTime: 20, dueTime: 60, serviceTime: 10 },
    ],
    travelTime: [
      [0, 15, 20, 15],
      [15, 0, 20, 15],
      [50, 35, 0, 35],
      [15, 15, 20, 0],
    ],
    distance: [
      [0, 15, 20, 15],
      [15, 0, 20, 15],
      [50, 35, 0, 35],
      [15, 15, 20, 0],
    ],
  };
  const rA = verifySolution(retInf, solveCVRPTW(retInf));
  assert.equal(rA.feasible, false, '4A: return-to-depot violation must be infeasible');

  // Exact boundary twin of 4A: depot.dueTime = 101 MUST be feasible!
  const retFeas = { ...retInf, depot: { readyTime: 0, dueTime: 101 } };
  const rAOk = verifySolution(retFeas, solveCVRPTW(retFeas));
  assert.equal(rAOk.feasible, true, '4A boundary twin (depotDue=101) must be feasible');

  // 4B: Clique of 4 mutually incompatible time-window customers with maxVehicles=3
  const cliqueInf = {
    depot: { readyTime: 0, dueTime: 300 },
    capacity: 100,
    maxVehicles: 3,
    customers: [
      { id: 1, demand: 5, readyTime: 100, dueTime: 110, serviceTime: 10 },
      { id: 2, demand: 5, readyTime: 100, dueTime: 110, serviceTime: 10 },
      { id: 3, demand: 5, readyTime: 100, dueTime: 110, serviceTime: 10 },
      { id: 4, demand: 5, readyTime: 100, dueTime: 110, serviceTime: 10 },
      { id: 5, demand: 5, readyTime: 30, dueTime: 60, serviceTime: 10 },
      { id: 6, demand: 5, readyTime: 170, dueTime: 220, serviceTime: 10 },
    ],
    travelTime: Array.from({ length: 7 }, (_, i) => Array.from({ length: 7 }, (_, j) => (i === j ? 0 : 25))),
    distance: Array.from({ length: 7 }, (_, i) => Array.from({ length: 7 }, (_, j) => (i === j ? 0 : 25))),
  };
  const rB = verifySolution(cliqueInf, solveCVRPTW(cliqueInf));
  assert.equal(rB.feasible, false, '4B: incompatible TW clique exceeding maxVehicles must be infeasible');

  // Boundary twin of 4B with maxVehicles=4 MUST be feasible!
  const cliqueFeas = { ...cliqueInf, maxVehicles: 4 };
  const rBOk = verifySolution(cliqueFeas, solveCVRPTW(cliqueFeas));
  assert.equal(rBOk.feasible, true, '4B boundary twin (maxVehicles=4) must be feasible');

  // 4C: Total demand exceeds maxVehicles * capacity (301 > 300)
  const totalDemInf = {
    depot: { readyTime: 0, dueTime: 500 },
    capacity: 100,
    maxVehicles: 3,
    customers: Array.from({ length: 10 }, (_, idx) => ({
      id: idx + 1,
      demand: idx === 0 ? 31 : 30,
      readyTime: 0,
      dueTime: 400,
      serviceTime: 5,
    })),
    travelTime: Array.from({ length: 11 }, (_, i) => Array.from({ length: 11 }, (_, j) => (i === j ? 0 : 10))),
    distance: Array.from({ length: 11 }, (_, i) => Array.from({ length: 11 }, (_, j) => (i === j ? 0 : 10))),
  };
  const rC = verifySolution(totalDemInf, solveCVRPTW(totalDemInf));
  assert.equal(rC.feasible, false, '4C: total demand > maxVehicles*capacity must be infeasible');

  // 4D: Bin-packing demand infeasibility (3x6 with cap=10, maxV=2 AND 5x6+2x2 with cap=10, maxV=4)
  const bin3Inf = {
    depot: { readyTime: 0, dueTime: 200 },
    capacity: 10,
    maxVehicles: 2,
    customers: [
      { id: 1, demand: 6, readyTime: 0, dueTime: 150, serviceTime: 5 },
      { id: 2, demand: 6, readyTime: 0, dueTime: 150, serviceTime: 5 },
      { id: 3, demand: 6, readyTime: 0, dueTime: 150, serviceTime: 5 },
    ],
    travelTime: Array.from({ length: 4 }, (_, i) => Array.from({ length: 4 }, (_, j) => (i === j ? 0 : 10))),
    distance: Array.from({ length: 4 }, (_, i) => Array.from({ length: 4 }, (_, j) => (i === j ? 0 : 10))),
  };
  const rD1 = verifySolution(bin3Inf, solveCVRPTW(bin3Inf));
  assert.equal(rD1.feasible, false, '4D-1: bin-packing 3x6 in cap=10, maxV=2 must be infeasible');

  const bin7Inf = {
    depot: { readyTime: 0, dueTime: 300 },
    capacity: 10,
    maxVehicles: 4,
    customers: [
      { id: 1, demand: 6, readyTime: 0, dueTime: 200, serviceTime: 5 },
      { id: 2, demand: 6, readyTime: 0, dueTime: 200, serviceTime: 5 },
      { id: 3, demand: 6, readyTime: 0, dueTime: 200, serviceTime: 5 },
      { id: 4, demand: 6, readyTime: 0, dueTime: 200, serviceTime: 5 },
      { id: 5, demand: 6, readyTime: 0, dueTime: 200, serviceTime: 5 },
      { id: 6, demand: 2, readyTime: 0, dueTime: 200, serviceTime: 5 },
      { id: 7, demand: 2, readyTime: 0, dueTime: 200, serviceTime: 5 },
    ],
    travelTime: Array.from({ length: 8 }, (_, i) => Array.from({ length: 8 }, (_, j) => (i === j ? 0 : 10))),
    distance: Array.from({ length: 8 }, (_, i) => Array.from({ length: 8 }, (_, j) => (i === j ? 0 : 10))),
  };
  const rD2 = verifySolution(bin7Inf, solveCVRPTW(bin7Inf));
  assert.equal(rD2.feasible, false, '4D-2: bin-packing 5x6+2x2 in cap=10, maxV=4 must be infeasible');
});

// =========================================================================
// TESTS 5..16: 12 Diverse Hard Benchmark Instances (N=50..120)
// =========================================================================
function runHardSpec(spec) {
  const instance = spec.build();
  const t0 = performance.now();
  const res = solveCVRPTW(instance);
  const elapsedMs = performance.now() - t0;
  hardTimings.set(spec.id, elapsedMs);

  let ok = false;
  try {
    const ver = verifySolution(instance, res);
    assertLexicographicBudget(spec.id, ver, spec.targetV, spec.targetD);
    ok = true;
  } finally {
    hardPassed.set(spec.id, ok);
  }
}

for (const spec of HARD_SPECS) {
  test(spec.title, () => {
    runHardSpec(spec);
  });
}

// =========================================================================
// TESTS 17..18: Immutability/Determinism & Wall-Clock Speed Budget
// =========================================================================
test('17. Input immutability, shuffled customer order & deterministic repeated calls', () => {
  const instA = buildAsymmetric20();
  const snapshotBefore = JSON.stringify(instA);

  // Call 1 on unfrozen instance
  const res1 = solveCVRPTW(instA);
  assert.equal(JSON.stringify(instA), snapshotBefore, 'Solver mutated input instance!');
  const ver1 = verifySolution(instA, res1);
  assert.equal(ver1.feasible, true);

  // Interleave an unrelated solve to detect stale module-level state
  const other = buildRandomInstance(77724, 24, 120, 480, 60, 120, 10);
  verifySolution(other, solveCVRPTW(other));

  // Call 2 on deeply frozen copy — must not throw TypeError and must match Call 1 identically
  const frozenCopy = deepFreeze(JSON.parse(snapshotBefore));
  const res2 = solveCVRPTW(frozenCopy);
  const ver2 = verifySolution(frozenCopy, res2);
  assert.equal(ver2.feasible, true);
  assert.deepEqual(res2, res1, 'Repeated calls on identical input must be strictly deterministic');

  // Empty instance edge case
  const emptyInst = {
    depot: { readyTime: 0, dueTime: 100 },
    capacity: 10,
    maxVehicles: 1,
    customers: [],
    travelTime: [[0]],
    distance: [[0]],
  };
  const emptyRes = solveCVRPTW(emptyInst);
  assert.deepEqual(emptyRes, { feasible: true, routes: [], totalDistance: 0, vehicleCount: 0 });
});

test('18. Full-suite wall-clock speed budget (< 5.0s across all 12 hard instances)', () => {
  // If invoked standalone without Tests 5..16, execute them now
  for (const spec of HARD_SPECS) {
    if (!hardTimings.has(spec.id)) {
      runHardSpec(spec);
    }
  }

  let passedCount = 0;
  let totalHardMs = 0;
  for (const spec of HARD_SPECS) {
    if (hardPassed.get(spec.id)) passedCount++;
    totalHardMs += hardTimings.get(spec.id) || 0;
  }

  assert.equal(
    passedCount,
    HARD_SPECS.length,
    `Must pass all ${HARD_SPECS.length} hard optimization instances to satisfy the speed benchmark (passed ${passedCount}/${HARD_SPECS.length})`
  );
  assert.ok(
    totalHardMs <= SUITE_TIME_BUDGET_MS,
    `Total hard-suite runtime ${totalHardMs.toFixed(1)}ms exceeded budget ${SUITE_TIME_BUDGET_MS}ms`
  );
});
""",
}

CVRPTW_OPT_TASK = NativeTask(
    id="native/cvrptw-exact-opt",
    label="Optimización combinatoria CVRPTW · Ventanas estrictas, asimetría y flota mínima (Node.js)",
    category="Optimización Combinatoria & Algoritmos",
    runtime="node",
    summary=(
        "18 tests ocultos de optimización combinatoria estricta (CVRPTW en Node.js 24 ESM, cero "
        "dependencias) con verificador independiente de factibilidad y distancia entera exacta: "
        "óptimos globales exactos (0% gap) en N=10..13, puzzle de factibilidad con ventanas "
        "estrechas (N=18), asimetría fuerte con matrices separadas de tiempo y distancia (N=20), "
        "4 causas distintas de infactibilidad demostrada + casos frontera exactos, 12 instancias "
        "difíciles N=50..120 (clustered, random, mixed RC, tráfico asimétrico rush-hour, "
        "bin-packing de capacidad ajustada y cuellos de botella de ventanas de ancho 15–30) con "
        "presupuestos lexicográficos estrictos de (flota, distancia), inmutabilidad/determinismo "
        "y presupuesto de tiempo total < 5.0s."
    ),
    prompt=(
        "You are working on `cvrptw-exact-opt`, a zero-dependency Node.js 24 (ESM) combinatorial "
        "optimization engine for the Capacitated Vehicle Routing Problem with Hard Time Windows "
        "(CVRPTW), service durations, asymmetric travel times, distinct asymmetric distances, and "
        "lexicographic `(vehicleCount, totalDistance)` minimization.\n\n"
        "Read `SPEC.md` completely and implement `solveCVRPTW(instance, options)` in `src/solver.mjs` "
        "(re-exported by `src/index.mjs`, plus any supporting modules you add under `src/`):\n"
        "1. Strict hard feasibility & exact integer arithmetic: every customer `1..N` visited "
        "exactly once across `<= maxVehicles` non-empty routes, load `<= capacity`, arrival "
        "`<= dueTime` (wait if arriving before `readyTime`), departure `= max(arrival, readyTime) + "
        "serviceTime`, return to depot `<= depot.dueTime`, and exact integer `totalDistance` over "
        "asymmetric `distance` matrices (which may differ from asymmetric `travelTime`).\n"
        "2. Proven infeasibility handling: return `{ feasible: false, routes: [], totalDistance: 0, "
        "vehicleCount: 0 }` whenever no feasible solution exists (unreachable return, mutually "
        "incompatible time windows exceeding `maxVehicles`, excess total demand, or tight capacity "
        "packing infeasibility), while finding feasible solutions on exact boundary cases and hard "
        "tight-window interleaving puzzles.\n"
        "3. Exact global optimality (`0%` gap) on small hard instances (`N <= 14`) and high-quality "
        "lexicographic `(vehicleCount, totalDistance)` minimization across hard instances up to "
        "`N = 120` (clustered, uniform random, mixed, strongly asymmetric rush-hour, tight "
        "bin-packing capacity, and narrow time-window bottlenecks).\n"
        "4. Strict input immutability (works on deeply frozen inputs), full determinism across "
        "repeated calls, and fast wall-clock execution across the entire benchmark suite.\n\n"
        "Verify thoroughly with `node --test` and benchmark both fleet count and distance quality."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/cvrptw.eval.test.mjs"),
)
