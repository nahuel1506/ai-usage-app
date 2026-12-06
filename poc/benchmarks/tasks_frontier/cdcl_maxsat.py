"""Frontier native benchmark 4: Incremental SAT Solver with Verified RUP/DRAT Proofs, UNSAT Cores & Exact Weighted Partial MaxSAT (Node.js 24 ESM)."""

from __future__ import annotations

import json

from ..task_spec import NativeTask

_WORKSPACE: dict[str, str] = {
    "package.json": json.dumps(
        {
            "name": "cdcl-drat-maxsat",
            "version": "1.0.0",
            "type": "module",
            "scripts": {
                "test": "node --test tests/*.test.mjs",
            },
        },
        indent=2,
    ) + "\n",
    "README.md": r"""# Incremental SAT Solver, Verified RUP/DRAT Proofs & Exact Weighted Partial MaxSAT

Zero-dependency Node.js 24 (ESM) library providing:
- `SatSolver` (`src/solver.mjs`): high-performance incremental propositional SAT solver with temporary assumptions, conflict-derived UNSAT cores, and independently verifiable RUP/DRAT unsatisfiability proofs.
- `solveWeightedMaxSat` (`src/maxsat.mjs`): exact Weighted Partial MaxSAT optimizer over hard clauses and integer-weighted soft clauses.

Run public smoke tests:
```
node --test tests/smoke.test.mjs
```

Read `SPEC.md` carefully before designing and implementing your solution.
""",
    "SPEC.md": r"""# Engineering Specification: High-Performance Incremental SAT, Verified RUP/DRAT Proofs & Exact Weighted Partial MaxSAT

Implement the SAT solver and Weighted Partial MaxSAT optimizer in `src/solver.mjs` and `src/maxsat.mjs` (re-exported by `src/index.mjs`) using pure Node.js 24 ESM with **ZERO external dependencies**.

---

## 1. Public Exports & Module Structure

- `src/index.mjs` MUST export:
  - `SatSolver` (from `./solver.mjs`)
  - `solveWeightedMaxSat` (from `./maxsat.mjs`)

---

## 2. DIMACS Literal & Clause Conventions

- Boolean variables are **1-indexed** positive integers (`1, 2, ..., numVars`).
- A **literal** is a non-zero signed integer:
  - `+v` denotes variable `v` assigned `TRUE` (`+1`).
  - `-v` denotes variable `v` assigned `FALSE` (`-1`).
- A **clause** is an array of literals representing their disjunction (`l_1 ∨ l_2 ∨ ... ∨ l_k`):
  - Duplicate literals inside a clause are equivalent to a single occurrence (e.g., `[1, 1, -2]` is equivalent to `[1, -2]`).
  - Tautological clauses containing both `v` and `-v` are always satisfied and impose no constraint.
  - A unit clause `[l]` forces literal `l` to be `TRUE`.
  - The empty clause `[]` is unconditionally falsified and renders the formula unsatisfiable.
- Methods MUST NOT mutate caller-supplied clause or assumption arrays.

---

## 3. Incremental SAT Solver (`SatSolver` in `src/solver.mjs`)

### `new SatSolver(numVars = 0)`
- Creates a solver initialized with `numVars` variables (default `0`).
- Adding clauses or passing assumptions referencing variable indices strictly greater than the current variable count MUST dynamically expand the solver's variable space.

### `solver.addClause(lits: number[]): void`
- Permanently adds the disjunction `lits` to the solver's formula.
- May be invoked before `solve(...)` and incrementally **between** multiple `solve(...)` calls on the same `SatSolver` instance.

### `solver.solve(assumptions?: number[], options?: { proof?: boolean })`
- `assumptions` (default `[]`): array of DIMACS literals temporarily assumed `TRUE` for **this `solve(...)` call only**. Assumptions MUST NOT persist or leak into subsequent `solve(...)` calls. Duplicate literals in `assumptions` must be handled gracefully; contradictory assumptions (e.g., both `x` and `-x`) render the call unsatisfiable.
- `options` (default `{}`): optional settings object with boolean `proof` flag.

#### Return Value — Satisfiable
```js
{ status: 'SAT', model }
```
- `model` is a 1-indexed `Int8Array` or `number[]` with `model.length > maxVar` (where `maxVar` covers all declared variables and all variables referenced in added clauses or `assumptions`).
- For every variable `v ∈ {1, ..., maxVar}`, `model[v]` MUST be `1` (`TRUE`) or `-1` (`FALSE`).
- `model` MUST satisfy EVERY clause ever added via `addClause(...)` AND EVERY literal in `assumptions`.

#### Return Value — Unsatisfiable
```js
{ status: 'UNSAT', core, proof? }
```
- `core: number[]`:
  - A deduplicated array of literals, every one of which appears in `assumptions` (`[]` when `assumptions` is empty or omitted).
  - The conjunction of all permanently added clauses and unit clauses `[a]` for every `a ∈ core` MUST be unsatisfiable.
  - **Conflict-derived core requirement:** When `assumptions` contains unrelated/irrelevant literals alongside a smaller conflicting subset, `core` MUST identify a conflict-relevant subset (pruning irrelevant assumptions) rather than trivially echoing the entire `assumptions` list.
- `proof` (required whenever `options?.proof === true` and the result is `'UNSAT'`):
  - An array of proof steps: `Array<{ op: 'a' | 'd', clause: number[] }>`.

---

## 4. RUP / DRAT Proof Contract

Every proof returned when `options.proof === true` is checked by an independent RUP/DRAT verifier as follows:

1. The verifier initializes its active clause database `F` with:
   - Every non-tautological clause permanently added to the solver via `addClause(...)` so far, **PLUS**
   - One unit clause `[a]` for each literal `a` in the returned `core`.
2. The verifier processes every step `{ op, clause }` in `proof` sequentially:
   - **`{ op: 'a', clause }` (RUP Addition):**
     - `clause` MUST satisfy the **Reverse Unit Propagation (RUP)** property with respect to the verifier's current active database `F`: temporarily asserting unit clauses `[¬l]` for every literal `l ∈ clause` MUST derive a conflict (an active clause with all literals falsified) using **unit propagation alone**.
     - Once verified, `clause` is added to `F`.
   - **`{ op: 'd', clause }` (Deletion):**
     - Removes one active clause matching `clause` (same deduplicated set of literals, independent of literal order) from `F`.
3. **Final Empty Clause:** The final step of `proof` MUST be `{ op: 'a', clause: [] }`, proving unsatisfiability of `originalClauses ∧ core`.
4. **Incremental Self-Containment:** If `solve(..., { proof: true })` is called after earlier `solve(...)` invocations on the same solver instance (including earlier calls where `proof` was `false`), the returned `proof` MUST still verify independently starting from `originalClauses ∪ {[a] | a ∈ core}` alone.

---

## 5. Exact Weighted Partial MaxSAT (`solveWeightedMaxSat` in `src/maxsat.mjs`)

```js
solveWeightedMaxSat({ numVars = 0, hardClauses = [], softClauses = [] })
```

- `hardClauses`: `number[][]` — DIMACS clauses that MUST all be satisfied.
- `softClauses`: `Array<{ clause: number[], weight: number }>` — each `clause` is a DIMACS literal array and `weight` is a positive integer (e.g., `1..10000`; `0` weight incurs no penalty).
  - Duplicate soft clauses are treated as distinct entries (if falsified, every copy's weight is added to the cost).
  - Tautological soft clauses are always satisfied (`0` cost).
  - Empty soft clauses (`clause: []`) are always falsified and unconditionally contribute `weight` to the cost.
  - Multi-literal soft clauses (`clause.length >= 2`) are satisfied if at least one literal is `TRUE`, and incur `weight` only if all literals in `clause` are `FALSE`.

### Return Value
- If `hardClauses` alone is unsatisfiable:
  ```js
  { status: 'UNSAT' }
  ```
- Otherwise:
  ```js
  { status: 'OPTIMAL', cost, model }
  ```
  - `model` is a 1-indexed `Int8Array` or `number[]` (`model[v] ∈ {1, -1}` for `1 <= v <= maxVar`) satisfying **every** clause in `hardClauses`.
  - `cost` is the exact sum of `weight` over all `softClauses` falsified by `model`, and **no** assignment satisfying `hardClauses` has a strictly smaller total cost.

---

## 6. Performance & Scalability Expectations

The evaluation suite runs in pure Node.js 24 with strict wall-clock budgets across realistic and adversarial combinatorial benchmarks:
- Phase-transition random 3-SAT (`n = 60, 110, 150, 165, 170`, both SAT and UNSAT with full proof verification) in `< 1.5s–2.5s` each.
- Pigeonhole Principle `PHP(7, 6)` and `PHP(8, 7)` UNSAT with full verified RUP/DRAT proofs in `< 1.5s`.
- Hard Sudoku (`9×9` and `16×16` instances with `4,096` variables and `120,000+` clauses) in `< 1.0s`.
- Graph coloring near the chromatic threshold (including Mycielski graphs `M4`, `M5`), Tseitin parity formulas on expander/grid graphs, and 10-bit hardware equivalence miters with verified proofs in `< 1.5s`.
- 50-round incremental assumption solving with dynamic clause addition, conflict-pruned UNSAT cores, and self-contained proofs.
- Exact Weighted Partial MaxSAT on non-uniform weights (`1..10000`), 40-vertex Weighted Max-Cut, 50-vertex Weighted Minimum Vertex Cover with hard clique exclusions, and 240-variable Job/Resource Scheduling with hard exclusivity and soft deadlines/priorities in `< 1.5s–2.5s` each.
""",
    "src/index.mjs": r"""export { SatSolver } from './solver.mjs';
export { solveWeightedMaxSat } from './maxsat.mjs';
""",
    "src/solver.mjs": r"""/**
 * Starter naive backtracking SAT solver stub (passes tiny smoke tests only).
 * Replace with a full high-performance incremental SAT solver with RUP/DRAT proofs
 * and conflict-derived UNSAT cores according to SPEC.md.
 */

const STARTER_STEP_LIMIT = 2000;

export class SatSolver {
  constructor(numVars = 0) {
    this.numVars = numVars;
    this.clauses = [];
  }

  addClause(lits) {
    const copy = lits.slice();
    for (const l of copy) {
      const v = Math.abs(l);
      if (v > this.numVars) this.numVars = v;
    }
    this.clauses.push(copy);
  }

  solve(assumptions = [], _options = {}) {
    let maxVar = this.numVars;
    for (const a of assumptions) {
      const v = Math.abs(a);
      if (v > maxVar) maxVar = v;
    }

    const assign = new Int8Array(maxVar + 1);
    for (const a of assumptions) {
      const v = Math.abs(a);
      const want = a > 0 ? 1 : -1;
      if (assign[v] !== 0 && assign[v] !== want) {
        return { status: 'UNSAT', core: assumptions.slice() };
      }
      assign[v] = want;
    }

    let steps = 0;
    const clauses = this.clauses;

    const evalFormula = () => {
      let allSat = true;
      for (let i = 0; i < clauses.length; i++) {
        const c = clauses[i];
        let sat = false;
        let hasUnassigned = false;
        for (let j = 0; j < c.length; j++) {
          const l = c[j];
          const val = assign[Math.abs(l)];
          if (val === 0) {
            hasUnassigned = true;
          } else if ((l > 0 && val === 1) || (l < 0 && val === -1)) {
            sat = true;
            break;
          }
        }
        if (!sat) {
          if (!hasUnassigned) return -1; // falsified
          allSat = false;
        }
      }
      return allSat ? 1 : 0;
    };

    const dfs = (v) => {
      if (++steps > STARTER_STEP_LIMIT) {
        throw new Error('Starter naive backtracking step limit exceeded');
      }
      const st = evalFormula();
      if (st === -1) return false;
      if (st === 1) {
        for (let i = 1; i <= maxVar; i++) {
          if (assign[i] === 0) assign[i] = 1;
        }
        return true;
      }
      while (v <= maxVar && assign[v] !== 0) v++;
      if (v > maxVar) return false;

      assign[v] = 1;
      if (dfs(v + 1)) return true;
      assign[v] = -1;
      if (dfs(v + 1)) return true;
      assign[v] = 0;
      return false;
    };

    if (dfs(1)) {
      return { status: 'SAT', model: assign };
    }
    return { status: 'UNSAT', core: assumptions.slice() };
  }
}
""",
    "src/maxsat.mjs": r"""/**
 * Starter naive brute-force Weighted Partial MaxSAT stub (passes tiny smoke tests only).
 * Replace with an exact scalable Weighted Partial MaxSAT solver according to SPEC.md.
 */

const STARTER_MAX_VARS = 10;

export function solveWeightedMaxSat({ numVars = 0, hardClauses = [], softClauses = [] }) {
  let maxVar = numVars;
  for (const c of hardClauses) {
    for (const l of c) maxVar = Math.max(maxVar, Math.abs(l));
  }
  for (const sc of softClauses) {
    for (const l of sc.clause) maxVar = Math.max(maxVar, Math.abs(l));
  }
  if (maxVar > STARTER_MAX_VARS) {
    throw new Error(`Starter brute-force MaxSAT only supports <= ${STARTER_MAX_VARS} variables (got ${maxVar})`);
  }

  let bestCost = Infinity;
  let bestModel = null;
  const total = 1 << maxVar;

  for (let mask = 0; mask < total; mask++) {
    let hardOk = true;
    for (const c of hardClauses) {
      let sat = false;
      for (const l of c) {
        const bit = (mask >> (Math.abs(l) - 1)) & 1;
        if ((l > 0 && bit === 1) || (l < 0 && bit === 0)) {
          sat = true;
          break;
        }
      }
      if (!sat) {
        hardOk = false;
        break;
      }
    }
    if (!hardOk) continue;

    let cost = 0;
    for (const sc of softClauses) {
      let sat = false;
      for (const l of sc.clause) {
        const bit = (mask >> (Math.abs(l) - 1)) & 1;
        if ((l > 0 && bit === 1) || (l < 0 && bit === 0)) {
          sat = true;
          break;
        }
      }
      if (!sat) cost += sc.weight;
    }
    if (cost < bestCost) {
      bestCost = cost;
      const model = new Int8Array(maxVar + 1);
      for (let v = 1; v <= maxVar; v++) {
        model[v] = ((mask >> (v - 1)) & 1) ? 1 : -1;
      }
      bestModel = model;
    }
  }

  if (bestModel === null) {
    return { status: 'UNSAT' };
  }
  return { status: 'OPTIMAL', cost: bestCost, model: bestModel };
}
""",
    "tests/smoke.test.mjs": r"""import test from 'node:test';
import assert from 'node:assert/strict';
import { SatSolver, solveWeightedMaxSat } from '../src/index.mjs';

test('smoke: SatSolver solves tiny 3-variable SAT and UNSAT formulas', () => {
  const s1 = new SatSolver(3);
  s1.addClause([1, 2]);
  s1.addClause([-1, 3]);
  s1.addClause([-2, -3]);
  const r1 = s1.solve([]);
  assert.equal(r1.status, 'SAT');
  assert.ok(r1.model[1] === 1 || r1.model[2] === 1);
  assert.ok(r1.model[1] === -1 || r1.model[3] === 1);
  assert.ok(r1.model[2] === -1 || r1.model[3] === -1);

  const s2 = new SatSolver(2);
  s2.addClause([1, 2]);
  s2.addClause([-1, 2]);
  s2.addClause([1, -2]);
  s2.addClause([-1, -2]);
  const r2 = s2.solve([]);
  assert.equal(r2.status, 'UNSAT');
  assert.deepEqual(r2.core, []);
});

test('smoke: solveWeightedMaxSat solves tiny 3-variable weighted instance', () => {
  const res = solveWeightedMaxSat({
    numVars: 3,
    hardClauses: [[1, 2], [-1, -2]],
    softClauses: [
      { clause: [1], weight: 10 },
      { clause: [2], weight: 3 },
      { clause: [3], weight: 5 },
    ],
  });
  assert.equal(res.status, 'OPTIMAL');
  assert.equal(res.cost, 3);
  assert.equal(res.model[1], 1);
  assert.equal(res.model[2], -1);
  assert.equal(res.model[3], 1);
});
""",
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/sat.eval.test.mjs": r"""import test from 'node:test';
import assert from 'node:assert/strict';
import { performance } from 'node:perf_hooks';
import { SatSolver, solveWeightedMaxSat } from '../src/index.mjs';

// ============================================================================
// Independent Exact Model Verifier & Strict 2WL RUP/DRAT Proof Verifier
// ============================================================================

function toIntLit(ext) {
  const v = ext > 0 ? ext - 1 : -ext - 1;
  return (v << 1) | (ext < 0 ? 1 : 0);
}

function normClause(raw) {
  if (!Array.isArray(raw)) throw new Error('Clause must be an array');
  const seen = new Set();
  const out = [];
  for (let i = 0; i < raw.length; i++) {
    const l = raw[i];
    if (!Number.isInteger(l) || l === 0) throw new Error(`Invalid DIMACS literal: ${l}`);
    if (seen.has(-l)) return null; // tautology
    if (!seen.has(l)) {
      seen.add(l);
      out.push(l);
    }
  }
  return out;
}

function clauseKey(norm) {
  if (norm.length === 0) return '';
  if (norm.length === 1) return String(norm[0]);
  return norm.slice().sort((a, b) => a - b).join(',');
}

function assertSatModel(clauses, model, assumptions = [], minVars = 0) {
  assert.ok(model && typeof model.length === 'number', 'SAT result must include 1-indexed model array/TypedArray');
  let maxVar = minVars;
  for (const c of clauses) {
    for (const l of c) {
      const v = Math.abs(l);
      if (v > maxVar) maxVar = v;
    }
  }
  for (const a of assumptions) {
    const v = Math.abs(a);
    if (v > maxVar) maxVar = v;
  }
  assert.ok(model.length > maxVar, `model.length (${model.length}) must be > maxVar (${maxVar})`);
  for (let v = 1; v <= maxVar; v++) {
    assert.ok(model[v] === 1 || model[v] === -1, `model[${v}] must be 1 or -1, got ${model[v]}`);
  }
  for (let idx = 0; idx < clauses.length; idx++) {
    const c = clauses[idx];
    let ok = false;
    for (let j = 0; j < c.length; j++) {
      const l = c[j];
      const v = Math.abs(l);
      if ((l > 0 && model[v] === 1) || (l < 0 && model[v] === -1)) {
        ok = true;
        break;
      }
    }
    assert.ok(ok, `Model falsified clause #${idx}: [${c.join(', ')}]`);
  }
  for (let idx = 0; idx < assumptions.length; idx++) {
    const a = assumptions[idx];
    const v = Math.abs(a);
    const ok = (a > 0 && model[v] === 1) || (a < 0 && model[v] === -1);
    assert.ok(ok, `Model falsified assumption ${a}`);
  }
}

function assertValidCore(assumptions, core) {
  assert.ok(Array.isArray(core), 'UNSAT result must include core array');
  const allowed = new Set(assumptions);
  const seen = new Set();
  for (const l of core) {
    assert.ok(Number.isInteger(l) && l !== 0, `Core literal must be non-zero integer, got ${l}`);
    assert.ok(allowed.has(l), `Core literal ${l} is not in assumptions`);
    assert.ok(!seen.has(l), `Core contains duplicate literal ${l}`);
    seen.add(l);
  }
}

function verifyDratProof(originalClauses, coreAssumptions, proof) {
  assert.ok(Array.isArray(proof) && proof.length > 0, 'UNSAT proof must be a non-empty array');
  const last = proof[proof.length - 1];
  assert.ok(
    last && last.op === 'a' && Array.isArray(last.clause) && last.clause.length === 0,
    `Proof must end with { op: 'a', clause: [] }, got ${JSON.stringify(last)}`,
  );

  let cap = 16;
  let numVars = 0;
  let assigns = new Int8Array(cap);
  const watches = [];
  const clauses = []; // { lits: Int32Array, alive: boolean }
  const units = [];   // { lit: number, alive: boolean }
  let emptyCount = 0;
  const keyMap = new Map();
  const trail = [];
  let qhead = 0;
  let rootValid = false;
  let rootConflict = false;
  let rootTrailEnd = 0;

  const ensureVars = (n) => {
    if (n <= numVars) return;
    if (n > cap) {
      while (cap < n) cap *= 2;
      const next = new Int8Array(cap);
      next.set(assigns);
      assigns = next;
    }
    for (let v = numVars; v < n; v++) watches.push([], []);
    numVars = n;
  };

  const litVal = (p) => {
    const a = assigns[p >>> 1];
    return (p & 1) ? -a : a;
  };

  const enqueue = (p) => {
    assigns[p >>> 1] = (p & 1) ? -1 : 1;
    trail.push(p);
  };

  const undoTo = (target) => {
    for (let i = trail.length - 1; i >= target; i--) {
      assigns[trail[i] >>> 1] = 0;
    }
    trail.length = target;
    qhead = target;
  };

  const propagate = () => {
    while (qhead < trail.length) {
      const p = trail[qhead++];
      const falseLit = p ^ 1;
      const ws = watches[falseLit];
      let i = 0;
      let j = 0;
      const len = ws.length;
      while (i < len) {
        const cid = ws[i++];
        const c = clauses[cid];
        if (!c.alive) continue;
        const lits = c.lits;
        if (lits[0] === falseLit) {
          lits[0] = lits[1];
          lits[1] = falseLit;
        }
        const first = lits[0];
        const fVal = litVal(first);
        if (fVal === 1) {
          ws[j++] = cid;
          continue;
        }
        let moved = false;
        for (let k = 2; k < lits.length; k++) {
          const lk = lits[k];
          if (litVal(lk) !== -1) {
            lits[1] = lk;
            lits[k] = falseLit;
            watches[lk].push(cid);
            moved = true;
            break;
          }
        }
        if (moved) continue;
        ws[j++] = cid;
        if (fVal === -1) {
          while (i < len) ws[j++] = ws[i++];
          ws.length = j;
          qhead = trail.length;
          return false; // conflict!
        } else {
          enqueue(first);
        }
      }
      ws.length = j;
    }
    return true;
  };

  const ensureRoot = () => {
    if (rootValid) return;
    undoTo(0);
    rootConflict = emptyCount > 0;
    if (!rootConflict) {
      for (let i = 0; i < units.length; i++) {
        const u = units[i];
        if (!u.alive) continue;
        const v = litVal(u.lit);
        if (v === -1) {
          rootConflict = true;
          break;
        }
        if (v === 0) enqueue(u.lit);
      }
      if (!rootConflict && !propagate()) {
        rootConflict = true;
      }
    }
    rootTrailEnd = trail.length;
    rootValid = true;
  };

  const pushSlot = (key, slot) => {
    let arr = keyMap.get(key);
    if (!arr) {
      arr = [];
      keyMap.set(key, arr);
    }
    arr.push(slot);
  };

  const addClause = (raw) => {
    const norm = normClause(raw);
    if (norm === null) return;
    let maxV = numVars;
    for (let i = 0; i < norm.length; i++) {
      const v = Math.abs(norm[i]);
      if (v > maxV) maxV = v;
    }
    if (maxV > numVars) ensureVars(maxV);
    const key = clauseKey(norm);

    if (norm.length === 0) {
      emptyCount++;
      pushSlot(key, { kind: 'empty', id: 0 });
      rootConflict = true;
      return;
    }
    if (norm.length === 1) {
      const p = toIntLit(norm[0]);
      const id = units.length;
      units.push({ lit: p, alive: true });
      pushSlot(key, { kind: 'unit', id });
      if (rootValid && !rootConflict) {
        const v = litVal(p);
        if (v === -1) {
          rootConflict = true;
        } else if (v === 0) {
          enqueue(p);
          if (!propagate()) rootConflict = true;
          rootTrailEnd = trail.length;
        }
      }
      return;
    }

    const intLits = new Int32Array(norm.length);
    for (let i = 0; i < norm.length; i++) intLits[i] = toIntLit(norm[i]);

    if (rootValid && !rootConflict) {
      let nonFalse = 0;
      for (let i = 0; i < intLits.length && nonFalse < 2; i++) {
        if (litVal(intLits[i]) !== -1) {
          const tmp = intLits[nonFalse];
          intLits[nonFalse] = intLits[i];
          intLits[i] = tmp;
          nonFalse++;
        }
      }
      const cid = clauses.length;
      clauses.push({ lits: intLits, alive: true });
      watches[intLits[0]].push(cid);
      watches[intLits[1]].push(cid);
      pushSlot(key, { kind: 'clause', id: cid });
      if (nonFalse === 0) {
        rootConflict = true;
      } else if (nonFalse === 1 && litVal(intLits[0]) === 0) {
        enqueue(intLits[0]);
        if (!propagate()) rootConflict = true;
        rootTrailEnd = trail.length;
      }
      return;
    }

    const cid = clauses.length;
    clauses.push({ lits: intLits, alive: true });
    watches[intLits[0]].push(cid);
    watches[intLits[1]].push(cid);
    pushSlot(key, { kind: 'clause', id: cid });
  };

  const deleteClause = (raw) => {
    const norm = normClause(raw);
    if (norm === null) return false;
    const key = clauseKey(norm);
    const arr = keyMap.get(key);
    if (!arr || arr.length === 0) return false;
    const slot = arr.pop();
    if (slot.kind === 'empty') emptyCount--;
    else if (slot.kind === 'unit') units[slot.id].alive = false;
    else clauses[slot.id].alive = false;
    rootValid = false;
    return true;
  };

  const checkRUP = (raw) => {
    const norm = normClause(raw);
    if (norm === null) return true;
    let maxV = numVars;
    for (let i = 0; i < norm.length; i++) {
      const v = Math.abs(norm[i]);
      if (v > maxV) maxV = v;
    }
    if (maxV > numVars) ensureVars(maxV);
    ensureRoot();
    if (rootConflict) return true;

    const saved = rootTrailEnd;
    let conflict = false;
    for (let i = 0; i < norm.length; i++) {
      const negLit = toIntLit(norm[i]) ^ 1;
      const v = litVal(negLit);
      if (v === -1) {
        conflict = true;
        break;
      }
      if (v === 0) enqueue(negLit);
    }
    if (!conflict && !propagate()) {
      conflict = true;
    }
    undoTo(saved);
    return conflict;
  };

  for (let i = 0; i < originalClauses.length; i++) addClause(originalClauses[i]);
  for (let i = 0; i < coreAssumptions.length; i++) addClause([coreAssumptions[i]]);

  let additions = 0;
  let deletions = 0;
  let matchedDeletions = 0;
  for (let step = 0; step < proof.length; step++) {
    const item = proof[step];
    assert.ok(
      item && (item.op === 'a' || item.op === 'd') && Array.isArray(item.clause),
      `Malformed proof step #${step}: ${JSON.stringify(item)}`,
    );
    if (item.op === 'a') {
      assert.ok(
        checkRUP(item.clause),
        `DRAT RUP verification FAILED at step #${step}: a [${item.clause.join(', ')}]`,
      );
      addClause(item.clause);
      additions++;
    } else {
      deletions++;
      if (deleteClause(item.clause)) matchedDeletions++;
    }
  }
  return { additions, deletions, matchedDeletions };
}

function evalSoftCost(softClauses, model) {
  let cost = 0;
  for (const { clause, weight } of softClauses) {
    let sat = false;
    for (const l of clause) {
      const v = Math.abs(l);
      if ((l > 0 && model[v] === 1) || (l < 0 && model[v] === -1)) {
        sat = true;
        break;
      }
    }
    if (!sat) cost += weight;
  }
  return cost;
}

// ============================================================================
// Deterministic Problem Generators
// ============================================================================

function makeRng(seed) {
  let s = seed >>> 0;
  return () => {
    s = (Math.imul(s, 1664525) + 1013904223) >>> 0;
    return s / 4294967296;
  };
}

function genRandom3SAT(n, m, seed) {
  const rng = makeRng(seed);
  const clauses = [];
  for (let i = 0; i < m; i++) {
    const vars = [];
    while (vars.length < 3) {
      const v = 1 + Math.floor(rng() * n);
      if (!vars.includes(v)) vars.push(v);
    }
    clauses.push(vars.map((v) => (rng() < 0.5 ? v : -v)));
  }
  return clauses;
}

function genPHP(pigeons, holes) {
  const varId = (p, h) => p * holes + h + 1;
  const clauses = [];
  for (let p = 0; p < pigeons; p++) {
    const c = [];
    for (let h = 0; h < holes; h++) c.push(varId(p, h));
    clauses.push(c);
  }
  for (let h = 0; h < holes; h++) {
    for (let p1 = 0; p1 < pigeons; p1++) {
      for (let p2 = p1 + 1; p2 < pigeons; p2++) {
        clauses.push([-varId(p1, h), -varId(p2, h)]);
      }
    }
  }
  return { numVars: pigeons * holes, clauses };
}

function encodeSudoku(N, B, clues) {
  const v = (r, c, d) => (r * N + c) * N + d + 1;
  const clauses = [];
  for (let r = 0; r < N; r++) {
    for (let c = 0; c < N; c++) {
      const alo = [];
      for (let d = 0; d < N; d++) alo.push(v(r, c, d));
      clauses.push(alo);
      for (let d1 = 0; d1 < N; d1++) {
        for (let d2 = d1 + 1; d2 < N; d2++) clauses.push([-v(r, c, d1), -v(r, c, d2)]);
      }
    }
  }
  for (let r = 0; r < N; r++) {
    for (let d = 0; d < N; d++) {
      const alo = [];
      for (let c = 0; c < N; c++) alo.push(v(r, c, d));
      clauses.push(alo);
      for (let c1 = 0; c1 < N; c1++) {
        for (let c2 = c1 + 1; c2 < N; c2++) clauses.push([-v(r, c1, d), -v(r, c2, d)]);
      }
    }
  }
  for (let c = 0; c < N; c++) {
    for (let d = 0; d < N; d++) {
      const alo = [];
      for (let r = 0; r < N; r++) alo.push(v(r, c, d));
      clauses.push(alo);
      for (let r1 = 0; r1 < N; r1++) {
        for (let r2 = r1 + 1; r2 < N; r2++) clauses.push([-v(r1, c, d), -v(r2, c, d)]);
      }
    }
  }
  for (let br = 0; br < B; br++) {
    for (let bc = 0; bc < B; bc++) {
      const cells = [];
      for (let dr = 0; dr < B; dr++) for (let dc = 0; dc < B; dc++) cells.push([br * B + dr, bc * B + dc]);
      for (let d = 0; d < N; d++) {
        clauses.push(cells.map(([r, c]) => v(r, c, d)));
        for (let i = 0; i < N; i++) {
          for (let j = i + 1; j < N; j++) {
            clauses.push([-v(cells[i][0], cells[i][1], d), -v(cells[j][0], cells[j][1], d)]);
          }
        }
      }
    }
  }
  for (const [r, c, d] of clues) clauses.push([v(r, c, d)]);
  return { numVars: N * N * N, clauses };
}

function make16x16Clues(seed, keep) {
  const rng = makeRng(seed);
  let grid = Array.from({ length: 16 }, (_, r) =>
    Array.from({ length: 16 }, (_, c) => (4 * (r % 4) + Math.floor(r / 4) + c) % 16),
  );
  const perm = (arr) => {
    const a = arr.slice();
    for (let i = a.length - 1; i > 0; i--) {
      const j = Math.floor(rng() * (i + 1));
      [a[i], a[j]] = [a[j], a[i]];
    }
    return a;
  };
  const dPerm = perm([...Array(16).keys()]);
  const rowOrder = perm([0, 1, 2, 3]).flatMap((b) => perm([0, 1, 2, 3]).map((r) => b * 4 + r));
  const colOrder = perm([0, 1, 2, 3]).flatMap((s) => perm([0, 1, 2, 3]).map((c) => s * 4 + c));
  grid = rowOrder.map((r) => colOrder.map((c) => dPerm[grid[r][c]]));
  const pos = perm([...Array(256).keys()]);
  return pos.slice(0, keep).map((idx) => [Math.floor(idx / 16), idx % 16, grid[Math.floor(idx / 16)][idx % 16]]);
}

function mycielski(n, edges) {
  const out = edges.slice();
  const w = 2 * n;
  for (const [u, v] of edges) {
    out.push([u, n + v], [v, n + u]);
  }
  for (let i = 0; i < n; i++) out.push([n + i, w]);
  return { n: 2 * n + 1, edges: out };
}

function encodeColoring(n, edges, k) {
  const v = (u, c) => u * k + c + 1;
  const clauses = [];
  for (let u = 0; u < n; u++) {
    const alo = [];
    for (let c = 0; c < k; c++) alo.push(v(u, c));
    clauses.push(alo);
    for (let c1 = 0; c1 < k; c1++) {
      for (let c2 = c1 + 1; c2 < k; c2++) clauses.push([-v(u, c1), -v(u, c2)]);
    }
  }
  for (const [a, b] of edges) {
    for (let c = 0; c < k; c++) clauses.push([-v(a, c), -v(b, c)]);
  }
  return { numVars: n * k, clauses };
}

function encodeTseitin(n, edges, charges) {
  const adj = Array.from({ length: n }, () => []);
  edges.forEach(([u, v], idx) => {
    const eVar = idx + 1;
    adj[u].push(eVar);
    adj[v].push(eVar);
  });
  const clauses = [];
  for (let u = 0; u < n; u++) {
    const inc = adj[u];
    const d = inc.length;
    const parity = charges[u] & 1;
    for (let mask = 0; mask < (1 << d); mask++) {
      let pop = 0;
      for (let b = 0; b < d; b++) if ((mask >> b) & 1) pop++;
      if ((pop & 1) !== parity) {
        const clause = [];
        for (let b = 0; b < d; b++) clause.push(((mask >> b) & 1) ? -inc[b] : inc[b]);
        clauses.push(clause);
      }
    }
  }
  return { numVars: edges.length, clauses, adj };
}

function gen3Regular(n, seed) {
  const rng = makeRng(seed);
  while (true) {
    const edgeSet = new Set();
    const edges = [];
    const addE = (u, v) => {
      if (u === v) return false;
      const a = Math.min(u, v), b = Math.max(u, v);
      const k = `${a},${b}`;
      if (edgeSet.has(k)) return false;
      edgeSet.add(k);
      edges.push([a, b]);
      return true;
    };
    for (let i = 0; i < n; i++) addE(i, (i + 1) % n);
    const perm = [...Array(n).keys()];
    for (let i = n - 1; i > 0; i--) {
      const j = Math.floor(rng() * (i + 1));
      [perm[i], perm[j]] = [perm[j], perm[i]];
    }
    let ok = true;
    for (let i = 0; i < n; i += 2) {
      if (!addE(perm[i], perm[i + 1])) { ok = false; break; }
    }
    if (ok) return edges;
  }
}

function encodeAdderMiter(bits, injectBug = false) {
  let nextVar = 0;
  const fresh = () => ++nextVar;
  const clauses = [];
  const A = Array.from({ length: bits }, fresh);
  const B = Array.from({ length: bits }, fresh);
  const cin = fresh();

  const mkXor = (x, y) => {
    const z = fresh();
    clauses.push([-x, -y, -z], [x, y, -z], [x, -y, z], [-x, y, z]);
    return z;
  };
  const mkAnd = (x, y) => {
    const z = fresh();
    clauses.push([-x, -y, z], [x, -z], [y, -z]);
    return z;
  };
  const mkOr = (x, y) => {
    const z = fresh();
    clauses.push([x, y, -z], [-x, z], [-y, z]);
    return z;
  };

  const sum1 = [];
  let c1 = cin;
  for (let i = 0; i < bits; i++) {
    const p = mkXor(A[i], B[i]);
    const s = mkXor(p, c1);
    c1 = mkOr(mkAnd(A[i], B[i]), mkAnd(p, c1));
    sum1.push(s);
  }
  const cout1 = c1;

  const P = [];
  const G = [];
  for (let i = 0; i < bits; i++) {
    P.push(mkXor(A[i], B[i]));
    G.push(mkAnd(A[i], B[i]));
  }
  const C2 = [cin];
  for (let i = 0; i < bits; i++) {
    const buildPrefix = (lo, hi) => {
      if (lo === hi) return { p: P[lo], g: G[lo] };
      const mid = (lo + hi) >>> 1;
      const L = buildPrefix(lo, mid);
      const R = buildPrefix(mid + 1, hi);
      return { p: mkAnd(R.p, L.p), g: mkOr(R.g, mkAnd(R.p, L.g)) };
    };
    const grp = buildPrefix(0, i);
    C2.push(mkOr(grp.g, mkAnd(grp.p, cin)));
  }
  const sum2 = [];
  for (let i = 0; i < bits; i++) {
    let s = mkXor(P[i], C2[i]);
    if (injectBug && i === bits - 2) {
      const trig = mkAnd(mkAnd(mkAnd(A[0], B[0]), mkAnd(A[bits - 1], B[bits - 1])), cin);
      s = mkXor(s, trig);
    }
    sum2.push(s);
  }
  const cout2 = C2[bits];

  const diffs = [];
  for (let i = 0; i < bits; i++) diffs.push(mkXor(sum1[i], sum2[i]));
  diffs.push(mkXor(cout1, cout2));
  clauses.push(diffs);

  return { numVars: nextVar, clauses, A, B, cin };
}

function buildMaxCut40() {
  const rng = makeRng(3305);
  const hardClauses = [[1]];
  const softClauses = [];
  let totalEdgeWeight = 0;
  for (let i = 1; i <= 40; i++) {
    for (let j = i + 1; j <= 40; j++) {
      if (rng() < 0.14) {
        const w = 1 + Math.floor(rng() * 1000);
        totalEdgeWeight += w;
        softClauses.push({ clause: [i, j], weight: w }, { clause: [-i, -j], weight: w });
      }
    }
  }
  return { numVars: 40, hardClauses, softClauses, totalEdgeWeight };
}

function buildJobScheduling16() {
  const rng = makeRng(5520);
  const J = 16, M = 3, T = 5;
  const x = (j, m, t) => ((j * M + m) * T + t) + 1;
  const numVars = J * M * T;
  const hardClauses = [];
  const softClauses = [];

  for (let j = 0; j < J; j++) {
    const mA = j % M;
    const mB = (j + 1 + Math.floor(rng() * (M - 1))) % M;
    const eligibleM = new Set([mA, mB]);
    const rel = j < 4 ? 0 : Math.floor(rng() * 2);
    const validLits = [];
    for (let m = 0; m < M; m++) {
      for (let t = 0; t < T; t++) {
        if (!eligibleM.has(m) || t < rel) hardClauses.push([-x(j, m, t)]);
        else validLits.push(x(j, m, t));
      }
    }
    for (let a = 0; a < validLits.length; a++) {
      for (let b = a + 1; b < validLits.length; b++) hardClauses.push([-validLits[a], -validLits[b]]);
    }
    if (j < 4) hardClauses.push(validLits.slice());
    else softClauses.push({ clause: validLits.slice(), weight: 1500 + Math.floor(rng() * 8501) });
    const deadline = Math.min(T - 2, rel + Math.floor(rng() * 2));
    const onTimeLits = [];
    for (let m = 0; m < M; m++) {
      if (eligibleM.has(m)) for (let t = rel; t <= deadline; t++) onTimeLits.push(x(j, m, t));
    }
    if (onTimeLits.length > 0) softClauses.push({ clause: onTimeLits, weight: 400 + Math.floor(rng() * 3600) });
    const prefLits = [];
    for (let t = rel; t < T; t++) prefLits.push(x(j, mA, t));
    softClauses.push({ clause: prefLits, weight: 100 + Math.floor(rng() * 1400) });
  }
  for (let m = 0; m < M; m++) {
    for (let t = 0; t < T; t++) {
      for (let j1 = 0; j1 < J; j1++) {
        for (let j2 = j1 + 1; j2 < J; j2++) hardClauses.push([-x(j1, m, t), -x(j2, m, t)]);
      }
    }
  }
  for (const [j1, j2] of [[0, 4], [1, 5], [2, 6], [3, 7], [4, 10], [5, 11]]) {
    for (let m1 = 0; m1 < M; m1++) {
      for (let t1 = 0; t1 < T; t1++) {
        for (let m2 = 0; m2 < M; m2++) {
          for (let t2 = 0; t2 <= t1; t2++) hardClauses.push([-x(j1, m1, t1), -x(j2, m2, t2)]);
        }
      }
    }
  }
  for (const [j1, j2] of [[0, 1], [2, 3], [4, 5], [6, 7], [8, 9], [10, 11], [12, 13]]) {
    for (let t = 0; t < T; t++) {
      for (let m1 = 0; m1 < M; m1++) {
        for (let m2 = 0; m2 < M; m2++) hardClauses.push([-x(j1, m1, t), -x(j2, m2, t)]);
      }
    }
  }
  return { numVars, hardClauses, softClauses };
}

// ============================================================================
// 18 Hidden Frontier Evaluation Tests
// ============================================================================

test('01 Edge cases: empty formula, empty clause, tautologies, duplicates, unit chains & trivial UNSAT proofs', () => {
  // Empty formula
  const sEmpty = new SatSolver();
  const rEmpty = sEmpty.solve([]);
  assert.equal(rEmpty.status, 'SAT');

  // Empty clause -> UNSAT with verified DRAT proof
  const sBlank = new SatSolver(3);
  sBlank.addClause([1, 2]);
  sBlank.addClause([]);
  const rBlank = sBlank.solve([], { proof: true });
  assert.equal(rBlank.status, 'UNSAT');
  assert.deepEqual(rBlank.core, []);
  verifyDratProof([[1, 2], []], [], rBlank.proof);

  // Tautologies, duplicate literals, dynamic variable growth (numVars = 0 -> var 250)
  const sDyn = new SatSolver(0);
  const dynClauses = [
    [1, -1, 2],           // tautology
    [10, 10, -20, -20],   // duplicate literals
    [-10, -10],           // unit -10 -> forces -20
    [20, 250],            // forces +250
  ];
  for (const c of dynClauses) sDyn.addClause(c);
  const rDyn = sDyn.solve([]);
  assert.equal(rDyn.status, 'SAT');
  assertSatModel(dynClauses, rDyn.model, [], 250);
  assert.equal(rDyn.model[10], -1);
  assert.equal(rDyn.model[20], -1);
  assert.equal(rDyn.model[250], 1);

  // Unit propagation chain of length 500 -> SAT then contradicted -> UNSAT + proof
  const sChain = new SatSolver(500);
  const chainClauses = [[1]];
  for (let i = 1; i < 500; i++) chainClauses.push([-i, i + 1]);
  for (const c of chainClauses) sChain.addClause(c);
  const rChainSat = sChain.solve([]);
  assert.equal(rChainSat.status, 'SAT');
  assertSatModel(chainClauses, rChainSat.model, [], 500);
  assert.equal(rChainSat.model[500], 1);

  sChain.addClause([-500]);
  chainClauses.push([-500]);
  const rChainUnsat = sChain.solve([], { proof: true });
  assert.equal(rChainUnsat.status, 'UNSAT');
  assert.deepEqual(rChainUnsat.core, []);
  verifyDratProof(chainClauses, [], rChainUnsat.proof);

  // Contradictory unit clauses
  const sContra = new SatSolver(5);
  sContra.addClause([5]);
  sContra.addClause([-5]);
  const rContra = sContra.solve([], { proof: true });
  assert.equal(rContra.status, 'UNSAT');
  assert.deepEqual(rContra.core, []);
  verifyDratProof([[5], [-5]], [], rContra.proof);
});

test('02 Random 3-SAT at phase transition (n=60, n=110 SAT & UNSAT with verified DRAT proofs)', () => {
  const cases = [
    { n: 60, m: 255, seed: 100, expected: 'SAT' },
    { n: 60, m: 255, seed: 101, expected: 'UNSAT' },
    { n: 110, m: 468, seed: 203, expected: 'SAT' },
    { n: 110, m: 468, seed: 200, expected: 'UNSAT' },
  ];
  for (const tc of cases) {
    const clauses = genRandom3SAT(tc.n, tc.m, tc.seed);
    const solver = new SatSolver(tc.n);
    for (const c of clauses) solver.addClause(c);
    const res = solver.solve([], { proof: true });
    assert.equal(res.status, tc.expected, `Random 3-SAT n=${tc.n} seed=${tc.seed} expected ${tc.expected}`);
    if (tc.expected === 'SAT') {
      assertSatModel(clauses, res.model, [], tc.n);
    } else {
      assert.deepEqual(res.core, []);
      verifyDratProof(clauses, [], res.proof);
    }
  }
});

test('03 Hard random 3-SAT at phase transition (n=150 SAT & UNSAT with verified DRAT proofs)', () => {
  const satClauses = genRandom3SAT(150, 639, 301);
  const sSat = new SatSolver(150);
  for (const c of satClauses) sSat.addClause(c);
  const t0 = performance.now();
  const rSat = sSat.solve([]);
  const dtSat = performance.now() - t0;
  assert.equal(rSat.status, 'SAT');
  assertSatModel(satClauses, rSat.model, [], 150);
  assert.ok(dtSat < 1500, `n=150 SAT took ${dtSat.toFixed(1)}ms (limit 1500ms)`);

  const unsatClauses = genRandom3SAT(150, 639, 300);
  const sUnsat = new SatSolver(150);
  for (const c of unsatClauses) sUnsat.addClause(c);
  const t1 = performance.now();
  const rUnsat = sUnsat.solve([], { proof: true });
  const dtUnsat = performance.now() - t1;
  assert.equal(rUnsat.status, 'UNSAT');
  assert.deepEqual(rUnsat.core, []);
  verifyDratProof(unsatClauses, [], rUnsat.proof);
  assert.ok(dtUnsat < 1500, `n=150 UNSAT took ${dtUnsat.toFixed(1)}ms (limit 1500ms)`);
});

test('04 Pigeonhole Principle PHP(7,7) SAT, PHP(7,6) UNSAT & PHP(8,7) UNSAT with verified DRAT proofs', () => {
  const php77 = genPHP(7, 7);
  const s77 = new SatSolver(php77.numVars);
  for (const c of php77.clauses) s77.addClause(c);
  const r77 = s77.solve([]);
  assert.equal(r77.status, 'SAT');
  assertSatModel(php77.clauses, r77.model, [], php77.numVars);

  const php76 = genPHP(7, 6);
  const s76 = new SatSolver(php76.numVars);
  for (const c of php76.clauses) s76.addClause(c);
  const r76 = s76.solve([], { proof: true });
  assert.equal(r76.status, 'UNSAT');
  assert.deepEqual(r76.core, []);
  verifyDratProof(php76.clauses, [], r76.proof);

  const php87 = genPHP(8, 7);
  const s87 = new SatSolver(php87.numVars);
  for (const c of php87.clauses) s87.addClause(c);
  const t0 = performance.now();
  const r87 = s87.solve([], { proof: true });
  const dt = performance.now() - t0;
  assert.equal(r87.status, 'UNSAT');
  assert.deepEqual(r87.core, []);
  verifyDratProof(php87.clauses, [], r87.proof);
  assert.ok(dt < 1500, `PHP(8,7) solve took ${dt.toFixed(1)}ms (limit 1500ms)`);
});

test('05 Hard Sudoku: Arto Inkala 9x9 & 16x16 Hexadoku solved cleanly via SAT encoding', () => {
  const inkala =
    '8........' +
    '..36.....' +
    '.7..9.2..' +
    '.5...7...' +
    '....457..' +
    '...1...3.' +
    '..1....68' +
    '..85...1.' +
    '.9....4..';
  const expectedInkala =
    '812753649' +
    '943682175' +
    '675491283' +
    '154237896' +
    '369845721' +
    '287169534' +
    '521974368' +
    '438526917' +
    '796318452';
  const clues9 = [];
  for (let i = 0; i < 81; i++) {
    if (inkala[i] !== '.') clues9.push([Math.floor(i / 9), i % 9, Number(inkala[i]) - 1]);
  }
  const enc9 = encodeSudoku(9, 3, clues9);
  const s9 = new SatSolver(enc9.numVars);
  for (const c of enc9.clauses) s9.addClause(c);
  const r9 = s9.solve([]);
  assert.equal(r9.status, 'SAT');
  assertSatModel(enc9.clauses, r9.model, [], enc9.numVars);
  let decoded9 = '';
  for (let r = 0; r < 9; r++) {
    for (let c = 0; c < 9; c++) {
      let digit = -1;
      for (let d = 0; d < 9; d++) {
        if (r9.model[(r * 9 + c) * 9 + d + 1] === 1) digit = d + 1;
      }
      decoded9 += String(digit);
    }
  }
  assert.equal(decoded9, expectedInkala);

  const clues16 = make16x16Clues(4244, 48);
  const enc16 = encodeSudoku(16, 4, clues16);
  const t0 = performance.now();
  const s16 = new SatSolver(enc16.numVars);
  for (const c of enc16.clauses) s16.addClause(c);
  const r16 = s16.solve([]);
  const dt16 = performance.now() - t0;
  assert.equal(r16.status, 'SAT');
  assertSatModel(enc16.clauses, r16.model, [], enc16.numVars);
  assert.ok(dt16 < 1000, `16x16 Sudoku took ${dt16.toFixed(1)}ms (limit 1000ms)`);
});

test('06 Graph coloring near chromatic threshold: Mycielski M4/M5 & random graphs (SAT + UNSAT DRAT)', () => {
  const M2 = { n: 2, edges: [[0, 1]] };
  const M3 = mycielski(M2.n, M2.edges);
  const M4 = mycielski(M3.n, M3.edges); // Grötzsch, chi = 4
  const M5 = mycielski(M4.n, M4.edges); // 23v, 71e, chi = 5

  const m4u = encodeColoring(M4.n, M4.edges, 3);
  const sm4u = new SatSolver(m4u.numVars);
  for (const c of m4u.clauses) sm4u.addClause(c);
  const rm4u = sm4u.solve([], { proof: true });
  assert.equal(rm4u.status, 'UNSAT');
  verifyDratProof(m4u.clauses, [], rm4u.proof);

  const m4s = encodeColoring(M4.n, M4.edges, 4);
  const sm4s = new SatSolver(m4s.numVars);
  for (const c of m4s.clauses) sm4s.addClause(c);
  const rm4s = sm4s.solve([]);
  assert.equal(rm4s.status, 'SAT');
  assertSatModel(m4s.clauses, rm4s.model, [], m4s.numVars);

  const m5s = encodeColoring(M5.n, M5.edges, 5);
  const sm5s = new SatSolver(m5s.numVars);
  for (const c of m5s.clauses) sm5s.addClause(c);
  const rm5s = sm5s.solve([]);
  assert.equal(rm5s.status, 'SAT');
  assertSatModel(m5s.clauses, rm5s.model, [], m5s.numVars);

  const m5u = encodeColoring(M5.n, M5.edges, 4);
  const sm5u = new SatSolver(m5u.numVars);
  for (const c of m5u.clauses) sm5u.addClause(c);
  const t0 = performance.now();
  const rm5u = sm5u.solve([], { proof: true });
  const dtM5 = performance.now() - t0;
  assert.equal(rm5u.status, 'UNSAT');
  verifyDratProof(m5u.clauses, [], rm5u.proof);
  assert.ok(dtM5 < 1500, `Mycielski M5 4-coloring took ${dtM5.toFixed(1)}ms (limit 1500ms)`);

  const rng1 = makeRng(777);
  const n1 = 80;
  const col = Array.from({ length: n1 }, () => Math.floor(rng1() * 3));
  const edges1 = [];
  for (let i = 0; i < n1; i++) {
    for (let j = i + 1; j < n1; j++) {
      if (col[i] !== col[j] && rng1() < 0.14) edges1.push([i, j]);
    }
  }
  const encP = encodeColoring(n1, edges1, 3);
  const sP = new SatSolver(encP.numVars);
  for (const c of encP.clauses) sP.addClause(c);
  const rP = sP.solve([]);
  assert.equal(rP.status, 'SAT');
  assertSatModel(encP.clauses, rP.model, [], encP.numVars);

  const rng2 = makeRng(903);
  const n2 = 50;
  const adj = Array.from({ length: n2 }, () => new Set());
  const edges2 = [];
  let tries = 0;
  while (edges2.length < 125 && tries < 20000) {
    tries++;
    const u = Math.floor(rng2() * n2), v = Math.floor(rng2() * n2);
    if (u === v || adj[u].has(v)) continue;
    const common = [];
    for (const w of adj[u]) if (adj[v].has(w)) common.push(w);
    let makesK4 = false;
    for (let i = 0; i < common.length && !makesK4; i++) {
      for (let j = i + 1; j < common.length; j++) if (adj[common[i]].has(common[j])) { makesK4 = true; break; }
    }
    if (makesK4) continue;
    adj[u].add(v); adj[v].add(u);
    edges2.push([Math.min(u, v), Math.max(u, v)]);
  }
  const encK4 = encodeColoring(n2, edges2, 3);
  const sK4 = new SatSolver(encK4.numVars);
  for (const c of encK4.clauses) sK4.addClause(c);
  const rK4 = sK4.solve([], { proof: true });
  assert.equal(rK4.status, 'UNSAT');
  verifyDratProof(encK4.clauses, [], rK4.proof);
});

test('07 Tseitin parity formula on 3-regular expander & 5x5 grid (UNSAT DRAT proof & SAT even charge)', () => {
  const edgesExp = gen3Regular(32, 33);
  const chargesOdd = new Array(32).fill(0);
  chargesOdd[0] = 1;
  const tExpU = encodeTseitin(32, edgesExp, chargesOdd);
  const sExpU = new SatSolver(tExpU.numVars);
  for (const c of tExpU.clauses) sExpU.addClause(c);
  const t0 = performance.now();
  const rExpU = sExpU.solve([], { proof: true });
  const dt = performance.now() - t0;
  assert.equal(rExpU.status, 'UNSAT');
  verifyDratProof(tExpU.clauses, [], rExpU.proof);
  assert.ok(dt < 1500, `Tseitin 3-reg n=32 took ${dt.toFixed(1)}ms (limit 1500ms)`);

  const chargesEven = chargesOdd.slice();
  chargesEven[17] = 1;
  const tExpS = encodeTseitin(32, edgesExp, chargesEven);
  const sExpS = new SatSolver(tExpS.numVars);
  for (const c of tExpS.clauses) sExpS.addClause(c);
  const rExpS = sExpS.solve([]);
  assert.equal(rExpS.status, 'SAT');
  assertSatModel(tExpS.clauses, rExpS.model, [], tExpS.numVars);
  for (let u = 0; u < 32; u++) {
    let xorSum = 0;
    for (const eVar of tExpS.adj[u]) if (rExpS.model[eVar] === 1) xorSum ^= 1;
    assert.equal(xorSum, chargesEven[u], `Vertex ${u} parity mismatch`);
  }

  const edgesGrid = [];
  for (let r = 0; r < 5; r++) {
    for (let c = 0; c < 5; c++) {
      const u = r * 5 + c;
      if (c + 1 < 5) edgesGrid.push([u, u + 1]);
      if (r + 1 < 5) edgesGrid.push([u, u + 5]);
    }
  }
  const gCharges = new Array(25).fill(0);
  gCharges[12] = 1;
  const tGridU = encodeTseitin(25, edgesGrid, gCharges);
  const sGridU = new SatSolver(tGridU.numVars);
  for (const c of tGridU.clauses) sGridU.addClause(c);
  const rGridU = sGridU.solve([], { proof: true });
  assert.equal(rGridU.status, 'UNSAT');
  verifyDratProof(tGridU.clauses, [], rGridU.proof);
});

test('08 Incremental solve(assumptions) & dynamic addClause over 50 rounds with core & DRAT verification', () => {
  // Base formula:
  // - Vars 1..33: Mycielski M4 3-coloring gated by activation literal -34
  // - Vars 35..64: 10 implication blocks (v1 -> v2 -> v3)
  // - Vars 65..90: 26 free distraction variables
  const M2 = { n: 2, edges: [[0, 1]] };
  const M3 = mycielski(M2.n, M2.edges);
  const M4 = mycielski(M3.n, M3.edges);
  const m4Enc = encodeColoring(M4.n, M4.edges, 3);
  const actM4 = 34;

  const N = 90;
  const solver = new SatSolver(N);
  const allClauses = [];
  const add = (c) => {
    allClauses.push(c.slice());
    solver.addClause(c);
  };
  for (const c of m4Enc.clauses) {
    add([...c, -actM4]);
  }
  for (let b = 0; b < 10; b++) {
    const v1 = 35 + 3 * b, v2 = 36 + 3 * b, v3 = 37 + 3 * b;
    add([-v1, v2]);
    add([-v2, v3]);
  }
  add([35, 38, 41]);
  add([44, 47, 50]);

  let satRounds = 0;
  let unsatRounds = 0;
  let verifiedProofRounds = 0;

  for (let round = 0; round < 50; round++) {
    if (round > 0 && round % 5 === 0) {
      const dVar = 65 + ((round / 5 - 1) % 20);
      const b = round % 10;
      add([dVar, 37 + 3 * b]);
    }

    const distractions = [];
    for (let k = 0; k < 18; k++) {
      distractions.push(65 + ((round + k) % 26));
    }

    if (round % 2 === 0) {
      const b = round % 10;
      const v1 = 35 + 3 * b, v3 = 37 + 3 * b;
      const assumps = [-actM4, ...distractions.slice(0, 12), v1, v3];
      const res = solver.solve(assumps, { proof: round % 4 === 0 });
      assert.equal(res.status, 'SAT', `Round ${round} expected SAT`);
      assertSatModel(allClauses, res.model, assumps, N);
      satRounds++;
    } else if (round === 3 || round === 19 || round === 37 || round === 47) {
      const assumps = [...distractions.slice(0, 9), actM4, ...distractions.slice(9)];
      const wantProof = round !== 3;
      const res = solver.solve(assumps, { proof: wantProof });
      assert.equal(res.status, 'UNSAT', `Round ${round} (M4 gated) expected UNSAT`);
      assertValidCore(assumps, res.core);
      assert.deepEqual(res.core, [actM4], `Round ${round}: expected singleton core [${actM4}], got [${res.core.join(',')}]`);
      if (wantProof) {
        verifyDratProof(allClauses, res.core, res.proof);
        verifiedProofRounds++;
      }
      unsatRounds++;
    } else {
      const b = Math.floor(round / 2) % 10;
      const v1 = 35 + 3 * b, v3 = 37 + 3 * b;
      const assumps = [
        -actM4,
        ...distractions.slice(0, 9),
        v1,
        ...distractions.slice(9, 15),
        -v3,
        ...distractions.slice(15),
      ];
      const wantProof = round % 4 === 1 || round >= 43;
      const res = solver.solve(assumps, { proof: wantProof });
      assert.equal(res.status, 'UNSAT', `Round ${round} expected UNSAT`);
      assertValidCore(assumps, res.core);
      assert.ok(
        res.core.length < assumps.length && res.core.length <= 4,
        `Round ${round}: core [${res.core.join(',')}] should exclude irrelevant distractions (got ${res.core.length} of ${assumps.length})`,
      );
      if (wantProof) {
        verifyDratProof(allClauses, res.core, res.proof);
        verifiedProofRounds++;
      }
      unsatRounds++;
    }
  }

  const finalSat = solver.solve([]);
  assert.equal(finalSat.status, 'SAT');
  assertSatModel(allClauses, finalSat.model, [], N);
  assert.equal(satRounds, 25);
  assert.equal(unsatRounds, 25);
  assert.ok(verifiedProofRounds >= 14);
});

test('09 Clause deletion & large-conflict DRAT proof soundness stress (3,000+ conflicts)', () => {
  for (const { n, m, seed } of [
    { n: 165, m: 703, seed: 400 },
    { n: 170, m: 725, seed: 505 },
  ]) {
    const clauses = genRandom3SAT(n, m, seed);
    const solver = new SatSolver(n);
    for (const c of clauses) solver.addClause(c);
    const t0 = performance.now();
    const res = solver.solve([], { proof: true });
    const dt = performance.now() - t0;
    assert.equal(res.status, 'UNSAT');
    assert.deepEqual(res.core, []);
    const stats = verifyDratProof(clauses, [], res.proof);
    assert.ok(stats.additions >= 500, `Expected substantial DRAT derivation on n=${n}, got ${stats.additions} additions`);
    assert.ok(dt < 2500, `Large-conflict n=${n} seed=${seed} took ${dt.toFixed(1)}ms (limit 2500ms)`);
  }
});

test('10 Hardware circuit equivalence miter: 10-bit Ripple-Carry vs Carry-Lookahead Adder (UNSAT proof & SAT bug)', () => {
  const equiv = encodeAdderMiter(10, false);
  const sEq = new SatSolver(equiv.numVars);
  for (const c of equiv.clauses) sEq.addClause(c);
  const rEq = sEq.solve([], { proof: true });
  assert.equal(rEq.status, 'UNSAT');
  assert.deepEqual(rEq.core, []);
  verifyDratProof(equiv.clauses, [], rEq.proof);

  const buggy = encodeAdderMiter(10, true);
  const sBug = new SatSolver(buggy.numVars);
  for (const c of buggy.clauses) sBug.addClause(c);
  const rBug = sBug.solve([]);
  assert.equal(rBug.status, 'SAT');
  assertSatModel(buggy.clauses, rBug.model, [], buggy.numVars);
  assert.equal(rBug.model[buggy.A[0]], 1);
  assert.equal(rBug.model[buggy.B[0]], 1);
  assert.equal(rBug.model[buggy.A[9]], 1);
  assert.equal(rBug.model[buggy.B[9]], 1);
  assert.equal(rBug.model[buggy.cin], 1);
});

test('11 Multi-component incremental core pruning, contradictory assumptions & input immutability', () => {
  const solver = new SatSolver(50);
  const clauses = [];
  const add = (c) => {
    const snap = c.slice();
    clauses.push(snap);
    solver.addClause(c);
    assert.deepEqual(c, snap, 'addClause must not mutate caller clause array');
  };
  for (let k = 0; k < 10; k++) {
    const a = 5 * k + 1, b = 5 * k + 2, c = 5 * k + 3, d = 5 * k + 4, e = 5 * k + 5;
    add([-a, b]);
    add([-b, c]);
    add([-c, -d, -e]);
  }

  for (const target of [0, 3, 5, 7, 8, 9]) {
    const assumps = [];
    for (let k = 0; k < 10; k++) {
      const a = 5 * k + 1, d = 5 * k + 4, e = 5 * k + 5;
      if (k === target) {
        assumps.push(a, d, e);
      } else {
        assumps.push(a, d, -e, 5 * k + 3);
      }
    }
    const assumpsSnap = assumps.slice();
    const res = solver.solve(assumps, { proof: true });
    assert.deepEqual(assumps, assumpsSnap, 'solve must not mutate caller assumptions array');
    assert.equal(res.status, 'UNSAT');
    assertValidCore(assumps, res.core);
    assert.ok(
      res.core.length <= 3,
      `Component ${target}: expected core of size <= 3 out of ${assumps.length}, got [${res.core.join(', ')}]`,
    );
    verifyDratProof(clauses, res.core, res.proof);
  }

  const contraAssumps = [1, 6, 11, 16, -6, 21, 26];
  const rContra = solver.solve(contraAssumps, { proof: true });
  assert.equal(rContra.status, 'UNSAT');
  assertValidCore(contraAssumps, rContra.core);
  assert.ok(rContra.core.length <= 2, `Expected core <= 2 for [6, -6] contradiction, got [${rContra.core.join(', ')}]`);
  verifyDratProof(clauses, rContra.core, rContra.proof);
});

test('12 MaxSAT edge cases: UNSAT hard clauses, zero-cost SAT, duplicates, tautologies & empty soft clauses', () => {
  const rUnsat = solveWeightedMaxSat({
    numVars: 3,
    hardClauses: [[1, 2], [-1, 2], [1, -2], [-1, -2]],
    softClauses: [{ clause: [3], weight: 100 }],
  });
  assert.equal(rUnsat.status, 'UNSAT');

  const softZero = [
    { clause: [1], weight: 500 },
    { clause: [3], weight: 300 },
    { clause: [-2, 4], weight: 900 },
    { clause: [5], weight: 1000 },
  ];
  const rZero = solveWeightedMaxSat({
    numVars: 5,
    hardClauses: [[1, 2], [-2, 3], [4, 5]],
    softClauses: softZero,
  });
  assert.equal(rZero.status, 'OPTIMAL');
  assert.equal(rZero.cost, 0);
  assertSatModel([[1, 2], [-2, 3], [4, 5]], rZero.model, [], 5);
  assert.equal(evalSoftCost(softZero, rZero.model), 0);

  const rNoSoft = solveWeightedMaxSat({
    numVars: 2,
    hardClauses: [[1, -2]],
    softClauses: [],
  });
  assert.equal(rNoSoft.status, 'OPTIMAL');
  assert.equal(rNoSoft.cost, 0);
  assertSatModel([[1, -2]], rNoSoft.model, [], 2);

  const hard4 = [[1], [-2]];
  const soft4 = [
    { clause: [-1], weight: 70 },
    { clause: [-1], weight: 35 },
    { clause: [3, -3, 2], weight: 999 },
    { clause: [], weight: 42 },
    { clause: [2, 3, -4], weight: 200 },
    { clause: [-3], weight: 50 },
    { clause: [4], weight: 60 },
  ];
  const rEdge = solveWeightedMaxSat({ numVars: 4, hardClauses: hard4, softClauses: soft4 });
  assert.equal(rEdge.status, 'OPTIMAL');
  assert.equal(rEdge.cost, 197);
  assertSatModel(hard4, rEdge.model, [], 4);
  assert.equal(evalSoftCost(soft4, rEdge.model), 197);
});

test('13 MaxSAT: Unit-weight partial MaxSAT on hard + soft conflict graph (55 vars, exact optimum)', () => {
  const rng = makeRng(1101);
  const n = 55;
  const hardClauses = [];
  const softClauses = [];
  for (let g = 0; g < 15; g++) {
    const a = 3 * g + 1, b = 3 * g + 2, c = 3 * g + 3;
    hardClauses.push([a, b, c], [-a, -b], [-a, -c], [-b, -c]);
  }
  for (let i = 0; i < 25; i++) {
    const u = 1 + Math.floor(rng() * n);
    let v = 1 + Math.floor(rng() * n);
    while (v === u) v = 1 + Math.floor(rng() * n);
    hardClauses.push([rng() < 0.5 ? -u : u, rng() < 0.5 ? -v : v]);
  }
  for (let i = 0; i < 110; i++) {
    const len = i < 45 ? 1 : (i < 85 ? 2 : 3);
    const c = [];
    while (c.length < len) {
      const v = 1 + Math.floor(rng() * n);
      if (!c.includes(v) && !c.includes(-v)) c.push(rng() < 0.5 ? v : -v);
    }
    softClauses.push({ clause: c, weight: 1 });
  }
  const res = solveWeightedMaxSat({ numVars: n, hardClauses, softClauses });
  assert.equal(res.status, 'OPTIMAL');
  assert.equal(res.cost, 18);
  assertSatModel(hardClauses, res.model, [], n);
  assert.equal(evalSoftCost(softClauses, res.model), 18);
});

test('14 MaxSAT: Large non-uniform weights (1..10000) defeating greedy & unweighted solvers', () => {
  const hardA = [];
  const softA = [];
  let v = 0;
  const specs = [
    { wx: 7321, wys: [1830, 1830, 1830, 1830] },
    { wx: 7321, wys: [1831, 1830, 1830, 1831] },
    { wx: 9999, wys: [3333, 3333, 3332] },
    { wx: 9998, wys: [3333, 3333, 3333] },
    { wx: 5000, wys: [1250, 1250, 1250, 1249] },
    { wx: 4999, wys: [1250, 1250, 1250, 1250] },
  ];
  const xVars = [];
  for (const sp of specs) {
    const x = ++v;
    xVars.push(x);
    softA.push({ clause: [-x], weight: sp.wx });
    for (const wy of sp.wys) {
      const y = ++v;
      hardA.push([x, y]);
      softA.push({ clause: [-y], weight: wy });
    }
  }
  hardA.push([-xVars[1], -xVars[3]]);
  const resA = solveWeightedMaxSat({ numVars: v, hardClauses: hardA, softClauses: softA });
  assert.equal(resA.status, 'OPTIMAL');
  assert.equal(resA.cost, 44636);
  assertSatModel(hardA, resA.model, [], v);
  assert.equal(evalSoftCost(softA, resA.model), 44636);

  const rng = makeRng(2202);
  const n = 50;
  const hardB = [];
  const softB = [];
  for (let i = 0; i < 55; i++) {
    const u = 1 + Math.floor(rng() * n);
    let w2 = 1 + Math.floor(rng() * n);
    while (w2 === u) w2 = 1 + Math.floor(rng() * n);
    if (i < 35) {
      hardB.push([rng() < 0.5 ? u : -u, rng() < 0.5 ? w2 : -w2]);
    } else {
      let w3 = 1 + Math.floor(rng() * n);
      while (w3 === u || w3 === w2) w3 = 1 + Math.floor(rng() * n);
      hardB.push([rng() < 0.5 ? u : -u, rng() < 0.5 ? w2 : -w2, rng() < 0.5 ? w3 : -w3]);
    }
  }
  for (let i = 0; i < 95; i++) {
    const len = i < 50 ? 1 : 2;
    const c = [];
    while (c.length < len) {
      const q = 1 + Math.floor(rng() * n);
      if (!c.includes(q) && !c.includes(-q)) c.push(rng() < 0.5 ? q : -q);
    }
    softB.push({ clause: c, weight: 1 + Math.floor(rng() * 10000) });
  }
  const resB = solveWeightedMaxSat({ numVars: n, hardClauses: hardB, softClauses: softB });
  assert.equal(resB.status, 'OPTIMAL');
  assert.equal(resB.cost, 73014);
  assertSatModel(hardB, resB.model, [], n);
  assert.equal(evalSoftCost(softB, resB.model), 73014);
});

test('15 MaxSAT: Exact Weighted Max-Cut on 40-vertex graph (102 edges, weights 1..1000)', () => {
  const inst = buildMaxCut40();
  const t0 = performance.now();
  const res = solveWeightedMaxSat(inst);
  const dt = performance.now() - t0;
  assert.equal(res.status, 'OPTIMAL');
  assert.equal(res.cost, 7208);
  assertSatModel(inst.hardClauses, res.model, [], inst.numVars);
  assert.equal(evalSoftCost(inst.softClauses, res.model), 7208);
  assert.equal(inst.totalEdgeWeight - res.cost, 44316);
  assert.ok(dt < 2000, `Weighted Max-Cut 40v took ${dt.toFixed(1)}ms (limit 2000ms)`);
});

test('16 MaxSAT: Exact Weighted Minimum Vertex Cover with hard clique exclusions (50 vertices, weights 1..5000)', () => {
  const rng = makeRng(4402);
  const n = 50;
  const hardClauses = [];
  for (let i = 1; i <= n; i++) {
    for (let j = i + 1; j <= n; j++) {
      if (rng() < 0.25) hardClauses.push([i, j]);
    }
  }
  for (let g = 0; g < 5; g++) {
    const excl = [];
    for (let k = 1; k <= 5; k++) excl.push(-(g * 5 + k));
    hardClauses.push(excl);
  }
  const softClauses = [];
  for (let v = 1; v <= n; v++) {
    softClauses.push({ clause: [-v], weight: 1 + Math.floor(rng() * 5000) });
  }
  const t0 = performance.now();
  const res = solveWeightedMaxSat({ numVars: n, hardClauses, softClauses });
  const dt = performance.now() - t0;
  assert.equal(res.status, 'OPTIMAL');
  assert.equal(res.cost, 99069);
  assertSatModel(hardClauses, res.model, [], n);
  assert.equal(evalSoftCost(softClauses, res.model), 99069);
  assert.ok(dt < 2500, `Weighted MVC 50v took ${dt.toFixed(1)}ms (limit 2500ms)`);
});

test('17 MaxSAT: Job & resource scheduling with hard exclusivity & soft deadlines/priorities (< 1.5s)', () => {
  const inst = buildJobScheduling16();
  const t0 = performance.now();
  const res = solveWeightedMaxSat(inst);
  const dt = performance.now() - t0;
  assert.equal(res.status, 'OPTIMAL');
  assert.equal(res.cost, 16587);
  assertSatModel(inst.hardClauses, res.model, [], inst.numVars);
  assert.equal(evalSoftCost(inst.softClauses, res.model), 16587);
  assert.ok(dt < 1500, `Job Scheduling MaxSAT took ${dt.toFixed(1)}ms (limit 1500ms)`);
});

test('18 Strict wall-clock performance & scalability benchmark (combined SAT + DRAT + Weighted MaxSAT)', () => {
  const php87 = genPHP(8, 7);
  const sat150 = genRandom3SAT(150, 639, 300);
  const enc16 = encodeSudoku(16, 4, make16x16Clues(4244, 48));
  const maxCut = buildMaxCut40();
  const sched = buildJobScheduling16();

  let totalSolveMs = 0;

  {
    const s = new SatSolver(php87.numVars);
    for (const c of php87.clauses) s.addClause(c);
    const t0 = performance.now();
    const r = s.solve([], { proof: true });
    totalSolveMs += performance.now() - t0;
    assert.equal(r.status, 'UNSAT');
    verifyDratProof(php87.clauses, [], r.proof);
  }

  {
    const s = new SatSolver(150);
    for (const c of sat150) s.addClause(c);
    const t0 = performance.now();
    const r = s.solve([], { proof: true });
    totalSolveMs += performance.now() - t0;
    assert.equal(r.status, 'UNSAT');
    verifyDratProof(sat150, [], r.proof);
  }

  {
    const s = new SatSolver(enc16.numVars);
    for (const c of enc16.clauses) s.addClause(c);
    const t0 = performance.now();
    const r = s.solve([]);
    totalSolveMs += performance.now() - t0;
    assert.equal(r.status, 'SAT');
    assertSatModel(enc16.clauses, r.model, [], enc16.numVars);
  }

  {
    const t0 = performance.now();
    const r = solveWeightedMaxSat(maxCut);
    totalSolveMs += performance.now() - t0;
    assert.equal(r.status, 'OPTIMAL');
    assert.equal(r.cost, 7208);
  }

  {
    const t0 = performance.now();
    const r = solveWeightedMaxSat(sched);
    totalSolveMs += performance.now() - t0;
    assert.equal(r.status, 'OPTIMAL');
    assert.equal(r.cost, 16587);
  }

  assert.ok(
    totalSolveMs < 3500,
    `Combined frontier workload solve time ${totalSolveMs.toFixed(1)}ms exceeded 3500ms budget`,
  );
});
""",
}

CDCL_MAXSAT_TASK = NativeTask(
    id="native/cdcl-drat-maxsat",
    label="Solver SAT incremental con pruebas RUP/DRAT, UNSAT cores y MaxSAT ponderado exacto (Node.js)",
    category="Algoritmos & Optimización Combinatoria",
    runtime="node",
    summary=(
        "18 tests ocultos con verificador RUP/DRAT independiente: 3-SAT en transición de fase (n=60..170), "
        "PHP(7,6)/PHP(8,7), Sudoku 9x9/16x16, coloreo de grafos (Mycielski M4/M5), Tseitin en expansores, "
        "miter de circuitos 10-bit, resolución incremental con 50 rondas y cores podados, y 6 problemas "
        "exactos de Weighted Partial MaxSAT (pesos 1..10000, Max-Cut 40v, MVC 50v, Scheduling 240 vars)."
    ),
    prompt=(
        "You are working on `cdcl-drat-maxsat`, a zero-dependency Node.js 24 (ESM) incremental propositional "
        "SAT solver and exact Weighted Partial MaxSAT optimizer (`src/solver.mjs`, `src/maxsat.mjs`, `src/index.mjs`).\n\n"
        "Read `SPEC.md` completely and replace the starter stubs with production-grade implementations:\n"
        "1. **`SatSolver` (`src/solver.mjs`)**: high-performance incremental SAT solver supporting dynamic "
        "variable growth, repeated `addClause` / `solve(assumptions, { proof })` calls without leaking assumptions, "
        "conflict-derived pruned UNSAT cores, and independently verifiable RUP/DRAT UNSAT proofs (including "
        "self-contained proofs for `clauses ∧ core` across incremental calls).\n"
        "2. **`solveWeightedMaxSat` (`src/maxsat.mjs`)**: exact Weighted Partial MaxSAT solver over hard clauses "
        "and positive integer-weighted soft clauses (`1..10000`), returning `{ status: 'UNSAT' }` when hard clauses "
        "are unsatisfiable or `{ status: 'OPTIMAL', cost, model }` achieving the exact global minimum penalty.\n"
        "3. Must satisfy all correctness, proof-verification, core-pruning, and wall-clock scalability requirements "
        "specified in `SPEC.md`.\n\n"
        "Verify thoroughly with `node --test`."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/sat.eval.test.mjs"),
)
