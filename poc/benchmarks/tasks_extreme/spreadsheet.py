"""Extreme native benchmark 2: Reactive Incremental Spreadsheet Engine (Node.js 24 ESM)."""

from __future__ import annotations

import json

from ..tasks_large import LargeNativeTaskSpec

_WORKSPACE: dict[str, str] = {
    "package.json": json.dumps(
        {
            "name": "reactive-spreadsheet-engine",
            "version": "1.0.0",
            "type": "module",
            "scripts": {"test": "node --test tests/*.test.mjs"},
        },
        indent=2,
    ) + "\n",
    "README.md": """# Reactive Spreadsheet Engine

Zero-dependency Node.js (ESM) incremental formula compiler and reactive spreadsheet engine
supporting AST compilation, dynamic dependencies (`INDIRECT`/`OFFSET`), dynamic spill arrays
(`#SPILL!` and `A1#`), cross-sheet structural formula rewriting, cycle detection, and optional
iterative fixed-point evaluation.

Run public smoke tests:
```
node --test tests/smoke.test.mjs
```

Read `SPEC.md` completely before implementing.
""",
    "SPEC.md": """# Engineering Specification: Reactive Spreadsheet Engine

Implement `createWorkbook(options)` in `src/engine.mjs` (and supporting modules under `src/`)
using pure Node.js ESM with ZERO external dependencies and WITHOUT using `eval` or `new Function`.

---

## 1. Public API

- `createWorkbook({ iterative = { enabled: false, maxIterations: 100, tolerance: 1e-6 } } = {})`
  - Starts with one default sheet `'Sheet1'`.
  - `wb.addSheet(name)`: creates a new empty sheet (throws if name already exists or empty).
  - `wb.renameSheet(oldName, newName)`: renames sheet AND rewrites all cross-sheet references in
    all formulas across all sheets (quoting sheet names with single quotes when needed, escaping `'` as `''`).
  - `wb.deleteSheet(name)`: deletes sheet (throws if it is the last sheet) AND rewrites references
    to that sheet in all remaining formulas to `#REF!`, recomputing affected cells.
  - `wb.setCell(sheet, ref, input)`:
    - `ref` is an A1 coordinate (case-insensitive, e.g. `'B2'`, `'AA10'`).
    - If `input` is a string starting with `'='`, stores & compiles it as a formula; otherwise stores
      the literal value (`number`, `boolean`, `string`, or `null`/empty string clears the cell).
    - Recomputes ONLY the affected dependency subgraph incrementally (glitch-free topological order!).
  - `wb.clearCell(sheet, ref)`: clears raw cell input and triggers incremental recomputation.
  - `wb.getValue(sheet, ref)`: returns the current evaluated value at `(sheet, ref)` — including
    values spilled from another anchor cell, `null` for empty cells, or a `SheetError` object
    `{ error: '#DIV/0!' | '#REF!' | '#VALUE!' | '#NAME?' | '#CYCLE!' | '#SPILL!' | '#N/A' | '#NUM!' }`
    (instances of `SheetError` exported from `src/errors.mjs` where `val instanceof SheetError` and `val.error === '#...'`).
  - `wb.getFormula(sheet, ref)`: returns the current raw formula string (including structural/rename rewrites) or `null` if not a formula.
  - `wb.getStats()`: returns `{ totalEvals: number, lastRecalcCells: number }` where `lastRecalcCells`
    counts how many formula cells were evaluated during the most recent mutation (`setCell`, `clearCell`,
    `insertRows`, `deleteRows`, `insertCols`, `deleteCols`, `renameSheet`, `deleteSheet`).
  - Structural mutations (1-based `atRow` / `atCol`, `count >= 1`):
    - `wb.insertRows(sheet, atRow, count)`
    - `wb.deleteRows(sheet, atRow, count)`
    - `wb.insertCols(sheet, atCol, count)`
    - `wb.deleteCols(sheet, atCol, count)`

---

## 2. Formula Grammar, Precedence & Semantics

Implement a proper lexer + recursive-descent AST parser (NO `eval` / `Function`):
- **Literals:** numbers (`42`, `3.14`, `1e-3`), strings (`"hello"`, escaped quote `"a""b"`), booleans (`TRUE`, `FALSE` case-insensitive), error literals (`#DIV/0!`, `#REF!`, `#VALUE!`, `#NAME?`, `#CYCLE!`, `#SPILL!`, `#N/A`, `#NUM!`).
- **References:**
  - Single cell: `A1`, `$A1`, `A$1`, `$A$1`, multi-letter columns (`AA1`, `AZ10`, `BA1`).
  - Cross-sheet: `Sheet2!A1`, `'Sales 2026'!$B$2:D5`, `'Q1 ''26'!A1`.
  - Ranges: `A1:C5`, `Sheet2!A1:B3` (normalize reversed ranges like `B3:A1` -> `A1:B3`).
  - Dynamic spill reference: `A1#`, `Sheet2!C2#` (resolves to the current spilled 2D rectangle anchored at that cell, or a 1x1 cell if scalar, or `#REF!` if the anchor is empty/non-formula, or propagates anchor's error if anchor is an error).
- **Operator precedence (highest to lowest):**
  1. Primary (`(...)`, literals, function calls, references, ranges `:`, postfix `#`)
  2. Unary `+`, `-` (binds tighter than `^`, per Excel: `=-2^2` is `4`; `=0-2^2` is `-4`)
  3. Postfix `%` (divides operand by `100`)
  4. `^` (**right-associative**: `=2^3^2` is `512`)
  5. `*`, `/` (division by `0` yields `#DIV/0!`)
  6. `+`, `-`
  7. `&` (string concatenation; errors propagate; `null` -> `""`; `true`/`false` -> `"TRUE"`/`"FALSE"`)
  8. Comparisons: `=`, `<>`, `<`, `<=`, `>`, `>=` (string comparisons are **case-insensitive**; empty cell equals `0` and `""` in `=`/`<>` comparisons when compared against number/string respectively).
- **Coercion & Errors:**
  - Arithmetic coerces booleans (`TRUE -> 1`, `FALSE -> 0`), empty -> `0`, numeric strings -> number, non-numeric strings -> `#VALUE!`.
  - Errors propagate through operators and non-error-handling functions (first error wins left-to-right).

---

## 3. Built-in Functions (Case-Insensitive Names)

Unknown function names evaluate to `#NAME?`.
- **Aggregates** (ignore empty cells and strings inside ranges; propagate errors inside ranges):
  - `SUM(...)`, `AVERAGE(...)` (`#DIV/0!` if 0 numeric values), `MIN(...)` (`0` if empty), `MAX(...)` (`0` if empty), `COUNT(...)` (numeric cells), `COUNTA(...)` (non-empty cells).
- **Short-Circuit Control Flow (CRITICAL: MUST NOT evaluate untaken branch!):**
  - `IF(cond, ifTrue, [ifFalse=FALSE])`: evaluates `cond` first; ONLY evaluates the chosen branch (so `=IF(A1=0, 0, 10/A1)` MUST NOT trigger `#DIV/0!` and MUST NOT trigger a false `#CYCLE!` on an untaken cyclic branch!).
  - `IFERROR(expr, fallback)`: evaluates `expr`; ONLY evaluates `fallback` if `expr` produces a `SheetError`.
  - `IFS(c1, v1, c2, v2, ...)`: evaluates conditions sequentially, returning first truthy branch without evaluating later conditions/values; returns `#N/A` if none match.
  - `AND(...)`, `OR(...)`, `NOT(x)`.
- **Math & String:** `ABS(x)`, `ROUND(x, digits=0)` (half away from zero), `LEN(s)`, `CONCAT(...)`, `LEFT(s, n=1)`, `RIGHT(s, n=1)`.
- **Lookup & Reference:**
  - `INDEX(rangeOrArray, rowNum, [colNum=1])` (1-based; out of bounds -> `#REF!`).
  - `MATCH(lookup, range1D, [matchType=1])`: `0` exact (case-insensitive for strings, supports `*`/`?` wildcards); `1` largest `<= lookup` in ascending array; `-1` smallest `>= lookup` in descending array; `#N/A` if not found.
  - `XLOOKUP(lookup, lookupArray, returnArray, [ifNotFound=#N/A], [matchMode=0])`:
    - `matchMode`: `0` exact; `-1` exact or next smaller; `1` exact or next larger; `2` wildcard (`*` matches 0+ chars, `?` matches 1 char, `~*`/`~?` literal).
    - Works over 1D horizontal or vertical ranges/arrays; mismatched lengths -> `#VALUE!`.
  - `INDIRECT(refText)`: parses `refText` dynamically (supports same-sheet and `Sheet2!A1` / ranges) and **dynamically registers upstream dependency edges** (detaching stale edges when `refText` changes!). Invalid ref -> `#REF!`.
  - `OFFSET(baseRef, rowOffset, colOffset, [height], [width])`: shifts `baseRef` by integer row/col offset and resizes to `height x width` (defaults to `baseRef` dimensions), dynamically registering dependencies on the resolved target cells! Out of bounds (`row < 1` or `col < 1`) -> `#REF!`.
- **Dynamic Arrays & Vectorized Arithmetic:**
  - Element-wise arithmetic/comparison broadcasting on 2D arrays of matching shape or scalar/1D broadcast (so `SUMPRODUCT((A1:A5="x")*(B1:B5))` works cleanly!).
  - `SUMPRODUCT(arr1, [arr2, ...])`: multiplies corresponding numeric/coerced elements (non-numeric strings in a standalone arg treated as `0`, booleans coerced `TRUE=1, FALSE=0`) and sums them; mismatched dimensions -> `#VALUE!`.
  - `SEQUENCE(rows, [cols=1], [start=1], [step=1])`: returns `rows x cols` 2D array filled row-major.
  - `TRANSPOSE(rangeOrArray)`: swaps rows and columns.
  - `FILTER(array, include, [ifEmpty=#CALC! or #N/A -> use #N/A if omitted])`: filters rows (if `include` is vertical) or columns (if `include` is horizontal) where truthy; if empty returns `ifEmpty` if provided else `#N/A`.
  - `SORT(array, [sortIndex=1], [sortOrder=1])`: sorts rows by 1-based column `sortIndex` (`1` ascending, `-1` descending; numbers before strings, strings case-insensitive).
  - `UNIQUE(array)`: returns distinct rows preserving first-seen order (or distinct columns if 1-row horizontal).

---

## 4. Dynamic Spill Arrays & `#SPILL!` Semantics

- When a formula evaluates to a 2D array of size `R x C` (with `R > 1` or `C > 1`) anchored at `(r0, c0)`:
  - Target footprint is rows `[r0, r0 + R - 1]`, cols `[c0, c0 + C - 1]`.
  - If ANY non-anchor cell in the footprint has a user-entered value/formula OR is already occupied by another active spill, the anchor evaluates to `#SPILL!` and MUST NOT overwrite blocking cells.
  - The anchor MUST subscribe to changes in blocking cells: when a blocking cell is cleared, the anchor MUST automatically re-evaluate, spill into the now-free footprint, and notify dependents of every newly spilled cell!
  - When a spill shrinks or disappears, previously spilled cells revert to `null` (empty) and notify their dependents!
  - `A1#` tracks the dynamic footprint of anchor `A1` so `=SUM(A1#)` updates whenever `A1`'s spill size or values change.

---

## 5. Structural Row/Column Edits & Formula Rewriting

- `insertRows(sheet, atRow, count)` shifts rows `>= atRow` down by `count` (moving cell inputs and formulas).
- `deleteRows(sheet, atRow, count)` removes rows `[atRow, atRow + count - 1]` and shifts rows `>= atRow + count` up by `count`.
- `insertCols` / `deleteCols` act symmetrically on 1-based columns (supporting multi-letter columns `Z -> AA -> AZ -> BA`).
- **Formula rewriting rules across ALL sheets** for every reference targeting `sheet`:
  - **Insert:**
    - Single cell ref `row >= atRow` shifts by `+count` (note: in Excel, structural insert shifts BOTH relative `A5` AND absolute `$A$5` so formulas keep pointing at the same logical cell!).
    - Range `r1:r2`: if `atRow <= r1`, both shift by `+count`; if `r1 < atRow <= r2`, `r2` expands by `+count`!
  - **Delete:**
    - Single cell ref inside `[atRow, atRow + count - 1]` becomes `#REF!`; `row >= atRow + count` shifts by `-count`.
    - Range `r1:r2`: if completely contained inside deleted band -> `#REF!`; otherwise clip overlapping start/end to remaining cells and shift appropriately!
  - Always preserve `$` lock flags on surviving references (`$A$1`, `$A1`, `A$1`, `A1`) and update `getFormula(sheet, ref)`.

---

## 6. Incremental Recomputation, Diamond Glitch-Freedom & Cycles

- Dependency graph updates incrementally: mutating a cell MUST re-evaluate ONLY its reachable downstream dependents (plus dynamically affected spill blockers/consumers), in topological order so diamond dependencies (`D = B + C` where `B` and `C` both depend on `A`) evaluate `D` **at most once** per update!
- **Cycle handling:**
  - When `iterative.enabled === false`: every cell participating in a cycle (direct, indirect, or dynamically created via `INDIRECT`/`OFFSET`) evaluates to `#CYCLE!` (never stack overflow), and automatically recovers when the cycle is broken.
  - When `iterative.enabled === true`: cycles in an SCC are evaluated iteratively starting from previous numeric values (or `0`) up to `maxIterations` until `max(|v_new - v_old|) <= tolerance`; if it fails to converge within `maxIterations` (or produces `NaN`/`Infinity`), cells in the cycle evaluate to `#CYCLE!`.
""",
    "src/errors.mjs": """export class SheetError {
  constructor(code) {
    this.error = code;
  }

  toString() {
    return this.error;
  }
}

export function isSheetError(value) {
  return value instanceof SheetError || (typeof value === 'object' && value !== null && typeof value.error === 'string' && value.error.startsWith('#'));
}

export const ERR = {
  DIV0: new SheetError('#DIV/0!'),
  REF: new SheetError('#REF!'),
  VALUE: new SheetError('#VALUE!'),
  NAME: new SheetError('#NAME?'),
  CYCLE: new SheetError('#CYCLE!'),
  SPILL: new SheetError('#SPILL!'),
  NA: new SheetError('#N/A'),
  NUM: new SheetError('#NUM!'),
};
""",
    "src/coords.mjs": """export function colLettersToIndex(letters) {
  let n = 0;
  const upper = letters.toUpperCase();
  for (let i = 0; i < upper.length; i++) {
    n = n * 26 + (upper.charCodeAt(i) - 64);
  }
  return n;
}

export function indexToColLetters(index) {
  let n = index;
  let out = '';
  while (n > 0) {
    const rem = (n - 1) % 26;
    out = String.fromCharCode(65 + rem) + out;
    n = Math.floor((n - 1) / 26);
  }
  return out;
}

export function parseA1(ref) {
  const m = /^(\\$?)([A-Za-z]+)(\\$?)(\\d+)$/.exec(ref.trim());
  if (!m) throw new Error(`Invalid cell reference: ${ref}`);
  return {
    colAbs: m[1] === '$',
    col: colLettersToIndex(m[2]),
    rowAbs: m[3] === '$',
    row: Number(m[4]),
  };
}

export function formatA1({ col, row, colAbs = false, rowAbs = false }) {
  return `${colAbs ? '$' : ''}${indexToColLetters(col)}${rowAbs ? '$' : ''}${row}`;
}
""",
    "src/engine.mjs": """import { parseA1, formatA1 } from './coords.mjs';
import { ERR } from './errors.mjs';

export function createWorkbook(options = {}) {
  const sheets = new Map([['Sheet1', new Map()]]);
  let totalEvals = 0;
  let lastRecalcCells = 0;

  function normRef(ref) {
    const p = parseA1(ref);
    return formatA1({ col: p.col, row: p.row });
  }

  function getSheet(name) {
    const s = sheets.get(name);
    if (!s) throw new Error(`Unknown sheet: ${name}`);
    return s;
  }

  function evalBasic(sheetName, raw) {
    if (typeof raw !== 'string' || !raw.startsWith('=')) return raw;
    totalEvals++;
    lastRecalcCells++;
    const expr = raw.slice(1).trim();
    const m = /^([A-Za-z]+\\d+)\\s*\\+\\s*([A-Za-z]+\\d+)$/.exec(expr);
    if (m) {
      const a = getValue(sheetName, m[1]) ?? 0;
      const b = getValue(sheetName, m[2]) ?? 0;
      return Number(a) + Number(b);
    }
    const num = Number(expr);
    if (!Number.isNaN(num)) return num;
    return ERR.NAME;
  }

  function getValue(sheetName, ref) {
    const s = getSheet(sheetName);
    const key = normRef(ref);
    if (!s.has(key)) return null;
    const cell = s.get(key);
    return cell.value;
  }

  function recalc(sheetName) {
    const s = getSheet(sheetName);
    lastRecalcCells = 0;
    for (const [, cell] of s) {
      if (typeof cell.raw === 'string' && cell.raw.startsWith('=')) {
        cell.value = evalBasic(sheetName, cell.raw);
      }
    }
  }

  return {
    addSheet(name) {
      if (!name || sheets.has(name)) throw new Error(`Invalid sheet: ${name}`);
      sheets.set(name, new Map());
    },
    renameSheet() { throw new Error('Not implemented'); },
    deleteSheet() { throw new Error('Not implemented'); },
    setCell(sheetName, ref, input) {
      const s = getSheet(sheetName);
      const key = normRef(ref);
      if (input === null || input === undefined || input === '') {
        s.delete(key);
      } else {
        s.set(key, { raw: input, value: typeof input === 'string' && input.startsWith('=') ? null : input });
      }
      recalc(sheetName);
    },
    clearCell(sheetName, ref) {
      const s = getSheet(sheetName);
      s.delete(normRef(ref));
      recalc(sheetName);
    },
    getValue,
    getFormula(sheetName, ref) {
      const cell = getSheet(sheetName).get(normRef(ref));
      return cell && typeof cell.raw === 'string' && cell.raw.startsWith('=') ? cell.raw : null;
    },
    getStats() { return { totalEvals, lastRecalcCells }; },
    insertRows() { throw new Error('Not implemented'); },
    deleteRows() { throw new Error('Not implemented'); },
    insertCols() { throw new Error('Not implemented'); },
    deleteCols() { throw new Error('Not implemented'); },
  };
}
""",
    "tests/smoke.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { createWorkbook } from '../src/engine.mjs';

test('basic literals and simple addition', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', 10);
  wb.setCell('Sheet1', 'B1', 25);
  wb.setCell('Sheet1', 'C1', '=A1 + B1');
  assert.equal(wb.getValue('Sheet1', 'C1'), 35);
  wb.setCell('Sheet1', 'A1', 15);
  assert.equal(wb.getValue('Sheet1', 'C1'), 40);
});
""",
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/spreadsheet.eval.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { createWorkbook } from '../src/engine.mjs';
import { isSheetError } from '../src/errors.mjs';

function errCode(val) {
  return isSheetError(val) ? val.error : null;
}

test('01 operator precedence: right-assoc ^, Excel unary -, postfix %, concat, case-insensitive =', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', '=2^3^2');
  wb.setCell('Sheet1', 'A2', '=-2^2');
  wb.setCell('Sheet1', 'A3', '=0-2^2');
  wb.setCell('Sheet1', 'A4', '=50% * 80');
  wb.setCell('Sheet1', 'A5', '="a""b" & "-" & (1+2)');
  wb.setCell('Sheet1', 'A6', '="Hello" = "HELLO"');
  wb.setCell('Sheet1', 'A7', '=10 / 0');
  assert.equal(wb.getValue('Sheet1', 'A1'), 512);
  assert.equal(wb.getValue('Sheet1', 'A2'), 4);
  assert.equal(wb.getValue('Sheet1', 'A3'), -4);
  assert.equal(wb.getValue('Sheet1', 'A4'), 40);
  assert.equal(wb.getValue('Sheet1', 'A5'), 'a"b-3');
  assert.equal(wb.getValue('Sheet1', 'A6'), true);
  assert.equal(errCode(wb.getValue('Sheet1', 'A7')), '#DIV/0!');
});

test('02 cross-sheet quoted names, renameSheet rewrites formulas, deleteSheet yields #REF!', () => {
  const wb = createWorkbook();
  wb.addSheet("Q1 '26");
  wb.setCell("Q1 '26", 'B2', 100);
  wb.setCell("Q1 '26", 'B3', 200);
  wb.setCell('Sheet1', 'A1', "=SUM('Q1 ''26'!$B$2:B3)");
  assert.equal(wb.getValue('Sheet1', 'A1'), 300);

  wb.renameSheet("Q1 '26", 'Sales Data');
  assert.equal(wb.getValue('Sheet1', 'A1'), 300);
  assert.match(wb.getFormula('Sheet1', 'A1'), /'Sales Data'!/);
  wb.setCell('Sales Data', 'B2', 150);
  assert.equal(wb.getValue('Sheet1', 'A1'), 350);

  wb.deleteSheet('Sales Data');
  assert.equal(errCode(wb.getValue('Sheet1', 'A1')), '#REF!');
});

test('03 short-circuit IF / IFERROR / IFS avoid #DIV/0! and untaken cycle', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', 0);
  wb.setCell('Sheet1', 'B1', '=IF(A1=0, 42, 10/A1)');
  wb.setCell('Sheet1', 'C1', '=IF(A1=0, 100, C1+1)');
  wb.setCell('Sheet1', 'D1', '=IFS(A1>5, 1/0, A1=0, 99, TRUE, 0)');
  wb.setCell('Sheet1', 'E1', '=IFERROR(10/A1, "safe")');
  assert.equal(wb.getValue('Sheet1', 'B1'), 42);
  assert.equal(wb.getValue('Sheet1', 'C1'), 100);
  assert.equal(wb.getValue('Sheet1', 'D1'), 99);
  assert.equal(wb.getValue('Sheet1', 'E1'), 'safe');
  // Switching A1=2 activates the cycle on C1 and evaluates 10/2 on B1 and E1
  wb.setCell('Sheet1', 'A1', 2);
  assert.equal(wb.getValue('Sheet1', 'B1'), 5);
  assert.equal(errCode(wb.getValue('Sheet1', 'C1')), '#CYCLE!');
  assert.equal(wb.getValue('Sheet1', 'E1'), 5);
  // Switching back to 0 recovers C1 cleanly
  wb.setCell('Sheet1', 'A1', 0);
  assert.equal(wb.getValue('Sheet1', 'C1'), 100);
});

test('04 dynamic INDIRECT rewires upstream edges and detaches stale ones', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', 10);
  wb.setCell('Sheet1', 'A2', 200);
  wb.setCell('Sheet1', 'B1', 1);
  wb.setCell('Sheet1', 'C1', '=INDIRECT("A" & B1) * 3');
  assert.equal(wb.getValue('Sheet1', 'C1'), 30);

  wb.setCell('Sheet1', 'B1', 2);
  assert.equal(wb.getValue('Sheet1', 'C1'), 600);

  // A1 is now detached: changing A1 MUST NOT re-evaluate C1!
  wb.setCell('Sheet1', 'A1', 999);
  assert.equal(wb.getValue('Sheet1', 'C1'), 600);
  assert.equal(wb.getStats().lastRecalcCells, 0);

  // A2 IS attached: changing A2 MUST re-evaluate C1!
  wb.setCell('Sheet1', 'A2', 300);
  assert.equal(wb.getValue('Sheet1', 'C1'), 900);
});

test('05 dynamic OFFSET sliding window tracks moved target range', () => {
  const wb = createWorkbook();
  for (let i = 1; i <= 6; i++) wb.setCell('Sheet1', `A${i}`, i * 10);
  wb.setCell('Sheet1', 'B1', 0);
  wb.setCell('Sheet1', 'C1', '=SUM(OFFSET(A1, B1, 0, 3, 1))');
  assert.equal(wb.getValue('Sheet1', 'C1'), 60); // 10+20+30
  wb.setCell('Sheet1', 'B1', 2);
  assert.equal(wb.getValue('Sheet1', 'C1'), 120); // 30+40+50
  wb.setCell('Sheet1', 'A4', 400);
  assert.equal(wb.getValue('Sheet1', 'C1'), 480); // 30+400+50
  wb.setCell('Sheet1', 'B1', -1);
  assert.equal(errCode(wb.getValue('Sheet1', 'C1')), '#REF!');
});

test('06 dynamic spill arrays: SEQUENCE, TRANSPOSE, FILTER, SORT, UNIQUE', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', '=SEQUENCE(3, 2, 10, 5)');
  assert.equal(wb.getValue('Sheet1', 'A1'), 10);
  assert.equal(wb.getValue('Sheet1', 'B1'), 15);
  assert.equal(wb.getValue('Sheet1', 'A2'), 20);
  assert.equal(wb.getValue('Sheet1', 'B3'), 35);

  wb.setCell('Sheet1', 'D1', '=TRANSPOSE(A1#)');
  assert.equal(wb.getValue('Sheet1', 'D1'), 10);
  assert.equal(wb.getValue('Sheet1', 'E1'), 20);
  assert.equal(wb.getValue('Sheet1', 'F2'), 35);

  wb.addSheet('Data');
  const rows = [['pear', 30], ['apple', 10], ['pear', 30], ['banana', 20]];
  rows.forEach(([k, v], idx) => {
    wb.setCell('Data', `A${idx + 1}`, k);
    wb.setCell('Data', `B${idx + 1}`, v);
  });
  wb.setCell('Data', 'D1', '=SORT(UNIQUE(A1:B4), 2, -1)');
  assert.equal(wb.getValue('Data', 'D1'), 'pear');
  assert.equal(wb.getValue('Data', 'E1'), 30);
  assert.equal(wb.getValue('Data', 'D2'), 'banana');
  assert.equal(wb.getValue('Data', 'D3'), 'apple');
  assert.equal(wb.getValue('Data', 'D4'), null);
});

test('07 spill collision yields #SPILL!, protects blocker, and auto-unblocks on clear', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'B2', 'BLOCKER');
  wb.setCell('Sheet1', 'A1', '=SEQUENCE(3, 2, 1, 1)');
  wb.setCell('Sheet1', 'D1', '=B3 * 10');
  assert.equal(errCode(wb.getValue('Sheet1', 'A1')), '#SPILL!');
  assert.equal(wb.getValue('Sheet1', 'B2'), 'BLOCKER');
  assert.equal(wb.getValue('Sheet1', 'B3'), null);

  wb.clearCell('Sheet1', 'B2');
  assert.equal(wb.getValue('Sheet1', 'A1'), 1);
  assert.equal(wb.getValue('Sheet1', 'B2'), 4);
  assert.equal(wb.getValue('Sheet1', 'B3'), 6);
  assert.equal(wb.getValue('Sheet1', 'D1'), 60);
});

test('08 dynamic spill reference A1# resizes cleanly on FILTER growth, shrink, and empty', () => {
  const wb = createWorkbook();
  const vals = [5, 15, 25, 35, 45];
  vals.forEach((v, i) => wb.setCell('Sheet1', `A${i + 1}`, v));
  wb.setCell('Sheet1', 'B1', 20);
  wb.setCell('Sheet1', 'C1', '=FILTER(A1:A5, A1:A5 > B1, 0)');
  wb.setCell('Sheet1', 'D1', '=SUM(C1#)');
  wb.setCell('Sheet1', 'D2', '=COUNT(C1#)');
  assert.equal(wb.getValue('Sheet1', 'D1'), 105); // 25+35+45
  assert.equal(wb.getValue('Sheet1', 'D2'), 3);

  wb.setCell('Sheet1', 'B1', 40);
  assert.equal(wb.getValue('Sheet1', 'C1'), 45);
  assert.equal(wb.getValue('Sheet1', 'C2'), null);
  assert.equal(wb.getValue('Sheet1', 'D1'), 45);
  assert.equal(wb.getValue('Sheet1', 'D2'), 1);

  wb.setCell('Sheet1', 'B1', 100);
  assert.equal(wb.getValue('Sheet1', 'C1'), 0);
  assert.equal(wb.getValue('Sheet1', 'D1'), 0);
});

test('09 XLOOKUP exact, ifNotFound, wildcard, and approximate modes (-1 / 1)', () => {
  const wb = createWorkbook();
  const items = [['SKU-100', 10], ['SKU-250', 25], ['SKU-500', 50]];
  items.forEach(([k, v], i) => {
    wb.setCell('Sheet1', `A${i + 1}`, k);
    wb.setCell('Sheet1', `B${i + 1}`, v);
  });
  wb.setCell('Sheet1', 'D1', '=XLOOKUP("sku-250", A1:A3, B1:B3)');
  wb.setCell('Sheet1', 'D2', '=XLOOKUP("MISSING", A1:A3, B1:B3, -1)');
  wb.setCell('Sheet1', 'D3', '=XLOOKUP("*500", A1:A3, B1:B3, 0, 2)');
  wb.setCell('Sheet1', 'D4', '=XLOOKUP(30, B1:B3, A1:A3, "none", -1)');
  wb.setCell('Sheet1', 'D5', '=XLOOKUP(30, B1:B3, A1:A3, "none", 1)');
  assert.equal(wb.getValue('Sheet1', 'D1'), 25);
  assert.equal(wb.getValue('Sheet1', 'D2'), -1);
  assert.equal(wb.getValue('Sheet1', 'D3'), 50);
  assert.equal(wb.getValue('Sheet1', 'D4'), 'SKU-250');
  assert.equal(wb.getValue('Sheet1', 'D5'), 'SKU-500');
});

test('10 INDEX + MATCH + SUMPRODUCT with vectorized boolean masks', () => {
  const wb = createWorkbook();
  const data = [['east', 10, 2], ['west', 20, 3], ['east', 15, 4], ['west', 5, 1]];
  data.forEach(([r, p, q], i) => {
    wb.setCell('Sheet1', `A${i + 1}`, r);
    wb.setCell('Sheet1', `B${i + 1}`, p);
    wb.setCell('Sheet1', `C${i + 1}`, q);
  });
  wb.setCell('Sheet1', 'E1', '=SUMPRODUCT((A1:A4="east")*(B1:B4)*(C1:C4))');
  wb.setCell('Sheet1', 'E2', '=INDEX(B1:B4, MATCH("west", A1:A4, 0))');
  assert.equal(wb.getValue('Sheet1', 'E1'), 10 * 2 + 15 * 4);
  assert.equal(wb.getValue('Sheet1', 'E2'), 20);
});

test('11 insertRows / deleteRows rewrites formulas across sheets and marks deleted refs #REF!', () => {
  const wb = createWorkbook();
  wb.addSheet('Summary');
  for (let r = 1; r <= 5; r++) wb.setCell('Sheet1', `A${r}`, r * 10);
  wb.setCell('Summary', 'A1', '=SUM(Sheet1!$A$2:A4)');
  wb.setCell('Summary', 'A2', '=Sheet1!A3');
  wb.setCell('Summary', 'A3', '=Sheet1!$A$5');
  assert.equal(wb.getValue('Summary', 'A1'), 90); // 20+30+40
  assert.equal(wb.getValue('Summary', 'A2'), 30);
  assert.equal(wb.getValue('Summary', 'A3'), 50);

  // Insert 2 rows inside range (at row 3): A2:A4 -> A2:A6, A3 -> A5, $A$5 -> $A$7
  wb.insertRows('Sheet1', 3, 2);
  assert.equal(wb.getFormula('Summary', 'A1'), '=SUM(Sheet1!$A$2:A6)');
  assert.equal(wb.getFormula('Summary', 'A2'), '=Sheet1!A5');
  assert.equal(wb.getFormula('Summary', 'A3'), '=Sheet1!$A$7');
  wb.setCell('Sheet1', 'A3', 100);
  assert.equal(wb.getValue('Summary', 'A1'), 190);
  assert.equal(wb.getValue('Summary', 'A2'), 30);
  assert.equal(wb.getValue('Summary', 'A3'), 50);

  // Delete row 5 (where A5=30 sits): Summary!A2 becomes #REF!, A1 shrinks to A2:A5
  wb.deleteRows('Sheet1', 5, 1);
  assert.equal(errCode(wb.getValue('Summary', 'A2')), '#REF!');
  assert.equal(wb.getValue('Summary', 'A1'), 160); // 20+100+40
  assert.equal(wb.getValue('Summary', 'A3'), 50);
});

test('12 insertCols / deleteCols multi-letter columns beyond Z (AA/AZ/BA)', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'Z1', 7);
  wb.setCell('Sheet1', 'AA1', 13);
  wb.setCell('Sheet1', 'AB1', '=Z1 + AA1');
  assert.equal(wb.getValue('Sheet1', 'AB1'), 20);

  wb.insertCols('Sheet1', 26, 2); // insert 2 cols at Z -> Z->AB, AA->AC, AB->AD
  assert.equal(wb.getValue('Sheet1', 'AB1'), 7);
  assert.equal(wb.getValue('Sheet1', 'AC1'), 13);
  assert.equal(wb.getValue('Sheet1', 'AD1'), 20);
  assert.match(wb.getFormula('Sheet1', 'AD1'), /^=\\s*AB1\\s*\\+\\s*AC1\\s*$/);

  wb.deleteCols('Sheet1', 26, 1); // shift back by 1 -> AA=7, AB=13, AC=20
  assert.equal(wb.getValue('Sheet1', 'AC1'), 20);
});

test('13 indirect cycle yields #CYCLE! cleanly and recovers when broken', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', '=B1 + 1');
  wb.setCell('Sheet1', 'B1', '=C1 + 1');
  wb.setCell('Sheet1', 'C1', '=A1 + 1');
  wb.setCell('Sheet1', 'D1', '=A1 * 2');
  assert.equal(errCode(wb.getValue('Sheet1', 'A1')), '#CYCLE!');
  assert.equal(errCode(wb.getValue('Sheet1', 'B1')), '#CYCLE!');
  assert.equal(errCode(wb.getValue('Sheet1', 'C1')), '#CYCLE!');
  assert.equal(errCode(wb.getValue('Sheet1', 'D1')), '#CYCLE!');

  wb.setCell('Sheet1', 'C1', 10);
  assert.equal(wb.getValue('Sheet1', 'B1'), 11);
  assert.equal(wb.getValue('Sheet1', 'A1'), 12);
  assert.equal(wb.getValue('Sheet1', 'D1'), 24);
});

test('14 dynamic cycle induced and broken via INDIRECT', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'C1', 2);
  wb.setCell('Sheet1', 'B2', 50);
  wb.setCell('Sheet1', 'A1', '=INDIRECT("B" & C1) + 5');
  wb.setCell('Sheet1', 'B1', '=A1 * 2');
  assert.equal(wb.getValue('Sheet1', 'A1'), 55);
  assert.equal(wb.getValue('Sheet1', 'B1'), 110);

  wb.setCell('Sheet1', 'C1', 1); // A1 -> B1 -> A1
  assert.equal(errCode(wb.getValue('Sheet1', 'A1')), '#CYCLE!');
  assert.equal(errCode(wb.getValue('Sheet1', 'B1')), '#CYCLE!');

  wb.setCell('Sheet1', 'C1', 2); // cycle broken
  assert.equal(wb.getValue('Sheet1', 'A1'), 55);
  assert.equal(wb.getValue('Sheet1', 'B1'), 110);
});

test('15 iterative calculation converges convergent cycles and rejects divergent cycles', () => {
  const wb = createWorkbook({ iterative: { enabled: true, maxIterations: 200, tolerance: 1e-6 } });
  // A1 = 1000 + 0.1 * B1, B1 = 0.2 * A1 => A1 = 1000 / 0.98 = 1020.408163..., B1 = 204.081632...
  wb.setCell('Sheet1', 'A1', '=1000 + 0.1 * B1');
  wb.setCell('Sheet1', 'B1', '=0.2 * A1');
  assert.ok(Math.abs(wb.getValue('Sheet1', 'A1') - 1000 / 0.98) < 1e-4);
  assert.ok(Math.abs(wb.getValue('Sheet1', 'B1') - 200 / 0.98) < 1e-4);

  // Divergent cycle must still yield #CYCLE!
  wb.setCell('Sheet1', 'D1', '=2 * D1 + 1');
  assert.equal(errCode(wb.getValue('Sheet1', 'D1')), '#CYCLE!');
});

test('16 error propagation through ranges, aggregates, and IFERROR recovery', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', 10);
  wb.setCell('Sheet1', 'A2', '=1/0');
  wb.setCell('Sheet1', 'A3', 20);
  wb.setCell('Sheet1', 'B1', '=SUM(A1:A3)');
  wb.setCell('Sheet1', 'B2', '=IFERROR(B1, -1)');
  assert.equal(errCode(wb.getValue('Sheet1', 'B1')), '#DIV/0!');
  assert.equal(wb.getValue('Sheet1', 'B2'), -1);

  wb.setCell('Sheet1', 'A2', 5);
  assert.equal(wb.getValue('Sheet1', 'B1'), 35);
  assert.equal(wb.getValue('Sheet1', 'B2'), 35);
});

test('17 diamond DAG glitch-freedom evaluates join node once per edit', () => {
  const wb = createWorkbook();
  wb.setCell('Sheet1', 'A1', 2);
  wb.setCell('Sheet1', 'B1', '=A1 * 3');
  wb.setCell('Sheet1', 'C1', '=A1 * 5');
  wb.setCell('Sheet1', 'D1', '=B1 + C1');
  wb.setCell('Sheet1', 'E1', '=D1 * 2');
  assert.equal(wb.getValue('Sheet1', 'E1'), 32);

  wb.setCell('Sheet1', 'A1', 10);
  assert.equal(wb.getValue('Sheet1', 'E1'), 160);
  // Exactly 4 formula cells (B1, C1, D1, E1) — never double-evaluating D1 or E1!
  assert.equal(wb.getStats().lastRecalcCells, 4);
});

test('18 strict incremental recomputation on 1,200-cell workbook', () => {
  const wb = createWorkbook();
  for (let i = 1; i <= 400; i++) {
    wb.setCell('Sheet1', `A${i}`, i);
    wb.setCell('Sheet1', `B${i}`, `=A${i} * 2`);
    wb.setCell('Sheet1', `C${i}`, `=B${i} + 1`);
  }
  const t0 = performance.now();
  for (let k = 1; k <= 50; k++) {
    wb.setCell('Sheet1', `A${k}`, k * 10);
    assert.equal(wb.getValue('Sheet1', `C${k}`), k * 20 + 1);
    assert.ok(wb.getStats().lastRecalcCells <= 4, `Expected <=4 evals, got ${wb.getStats().lastRecalcCells}`);
  }
  assert.ok(performance.now() - t0 < 1000, 'Incremental updates too slow');
});

test('19 combined structural edit + spill unblock + sheet rename stress', () => {
  const wb = createWorkbook();
  wb.addSheet('Inputs');
  wb.setCell('Inputs', 'A1', 10);
  wb.setCell('Inputs', 'A2', 20);
  wb.setCell('Inputs', 'A3', 30);
  wb.setCell('Sheet1', 'A1', '=FILTER(Inputs!A1:A3, Inputs!A1:A3 >= 20)');
  wb.setCell('Sheet1', 'B1', '=SUM(A1#)');
  assert.equal(wb.getValue('Sheet1', 'B1'), 50);

  wb.renameSheet('Inputs', 'Raw Data');
  wb.insertRows('Raw Data', 2, 1);
  wb.setCell('Raw Data', 'A2', 25);
  assert.equal(wb.getValue('Sheet1', 'B1'), 75); // 25 + 20 + 30
});

test('20 randomized 150-step differential oracle matches clean-room full recomputation', () => {
  // Deterministic LCG PRNG
  let seed = 133742;
  const rand = () => {
    seed = (seed * 1664525 + 1013904223) >>> 0;
    return seed / 4294967296;
  };
  const pick = arr => arr[Math.floor(rand() * arr.length)];

  const wb = createWorkbook();
  const rawState = new Map();
  const cols = ['A', 'B', 'C', 'D', 'E'];
  const rows = [1, 2, 3, 4, 5, 6];
  const allRefs = [];
  for (const c of cols) for (const r of rows) allRefs.push(`${c}${r}`);

  function setBoth(ref, val) {
    wb.setCell('Sheet1', ref, val);
    if (val === null || val === '') rawState.delete(ref);
    else rawState.set(ref, val);
  }

  // Seed initial values
  for (const r of rows) {
    setBoth(`A${r}`, r * 3);
    setBoth(`B${r}`, r * 5);
  }
  setBoth('C1', '=A1 + B1');
  setBoth('C2', '=SUM(A1:B3)');
  setBoth('C3', '=IF(A1>10, B2*2, B3+1)');
  setBoth('D1', '=INDIRECT("A" & IF(A2>10, 4, 2))');
  setBoth('E1', '=C1 + C2 + C3 + D1');

  for (let step = 0; step < 150; step++) {
    const mode = rand();
    if (mode < 0.55) {
      const ref = `${pick(['A', 'B'])}${pick(rows)}`;
      setBoth(ref, Math.floor(rand() * 25));
    } else if (mode < 0.85) {
      const ref = `${pick(['C', 'D', 'E'])}${pick([1, 2, 3, 4])}`;
      const r1 = pick([1, 2, 3]);
      const r2 = r1 + pick([0, 1, 2]);
      const formula = pick([
        `=A${r1} + B${r2}`,
        `=SUM(A${r1}:B${r2})`,
        `=IF(A${r1}>12, B${r2}*2, A${r2}-1)`,
        `=IFERROR(B${r1} / (A${r2} - 6), -99)`,
        `=INDIRECT("B" & IF(A${r1}>10, 5, 2))`,
        `=AVERAGE(A${r1}:A${r2})`,
      ]);
      setBoth(ref, formula);
    } else {
      setBoth(`${pick(['C', 'D'])}${pick([2, 3, 4])}`, null);
    }

    if (step % 25 === 24) {
      // Rebuild fresh clean-room workbook from scratch and compare EVERY cell!
      const fresh = createWorkbook();
      for (const [k, v] of rawState) fresh.setCell('Sheet1', k, v);
      for (const ref of allRefs) {
        const a = wb.getValue('Sheet1', ref);
        const b = fresh.getValue('Sheet1', ref);
        if (isSheetError(a) || isSheetError(b)) {
          assert.equal(errCode(a), errCode(b), `Step ${step} mismatch at ${ref}`);
        } else if (typeof a === 'number' && typeof b === 'number') {
          assert.ok(Math.abs(a - b) < 1e-9, `Step ${step} numeric mismatch at ${ref}: ${a} vs ${b}`);
        } else {
          assert.equal(a, b, `Step ${step} mismatch at ${ref}`);
        }
      }
    }
  }
});
""",
}

SPREADSHEET_TASK = LargeNativeTaskSpec(
    id="native/reactive-spreadsheet-engine",
    label="Motor de planilla reactiva · AST, spill arrays e incrementalidad (Node.js)",
    category="Compiladores & Reactividad",
    runtime="node",
    summary=(
        "20 tests ocultos (incl. oráculo diferencial de 150 pasos y benchmark incremental de 1.200 celdas): "
        "compilador AST sin eval, INDIRECT/OFFSET dinámicos, spill arrays (#SPILL! y A1#), XLOOKUP, "
        "reescritura estructural de fórmulas entre hojas, ciclos/modo iterativo y DAG libre de glitches."
    ),
    prompt=(
        "You are working on `reactive-spreadsheet-engine`, a zero-dependency Node.js (ESM) incremental "
        "spreadsheet engine (`src/engine.mjs`, `src/coords.mjs`, `src/errors.mjs`).\n\n"
        "Read `SPEC.md` completely and implement the full engine WITHOUT using `eval` or `new Function`:\n"
        "1. Recursive-descent AST formula compiler with exact Excel precedence (`^` right-associative, "
        "unary `-`, `%`, `&`, case-insensitive comparisons), cross-sheet quoted refs, ranges, and error propagation.\n"
        "2. Short-circuiting `IF`/`IFERROR`/`IFS`, dynamic dependency tracking (`INDIRECT`, `OFFSET`) with "
        "stale-edge detachment, `XLOOKUP` (exact/approximate/wildcard), `INDEX`/`MATCH`, `SUMPRODUCT`.\n"
        "3. Dynamic spill arrays (`SEQUENCE`, `TRANSPOSE`, `FILTER`, `SORT`, `UNIQUE`), `#SPILL!` collision "
        "detection with automatic unblocking, and resizing `A1#` spill references.\n"
        "4. Cross-sheet structural rewriting (`insertRows`/`deleteRows`/`insertCols`/`deleteCols`, `renameSheet`, "
        "`deleteSheet`), strict incremental topological recomputation (diamond glitch-freedom), `#CYCLE!` "
        "detection, and optional iterative fixed-point convergence.\n\n"
        "Verify thoroughly with `node --test`."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/spreadsheet.eval.test.mjs"),
)
