"""Extreme native benchmark 3: Hindley-Milner Type Checker with Value Restriction, Row Polymorphism & Maranget Exhaustiveness (Python)."""

from __future__ import annotations

from ..tasks_large import LargeNativeTaskSpec

_WORKSPACE: dict[str, str] = {
    "README.md": """# Mini-ML Static Type Checker

Pure Python 3.12 (stdlib only) lexer, parser, and static type inference engine implementing
Hindley-Milner let-polymorphism with the value restriction, skolemized polymorphic annotations,
row-polymorphic extensible records with lacks constraints, algebraic data types, and Maranget-style
nested pattern exhaustiveness and redundancy checking.

Run public smoke tests:
```
python -m unittest tests/test_smoke.py
```

Read `SPEC.md` completely before implementing.
""",
    "SPEC.md": """# Engineering Specification: Hindley-Milner + Row Polymorphism + Maranget Pattern Checker

Implement the full front-end and static type checker in `typecheck/` using ONLY the Python 3.12
standard library.

---

## 1. Public API (`typecheck/__init__.py`)

- `check_program(source: str) -> dict[str, str]`:
  - Parses and type-checks a Mini-ML program consisting of zero or more top-level declarations
    (`type ...`, `let ...`, `let rec ...`) followed by an optional trailing expression.
  - Returns a dictionary mapping each top-level `let`/`let rec` binding name to its canonicalized
    type string, plus `"__result__"` if a trailing expression is present.
- `infer_expr(source: str) -> str`:
  - Convenience helper for a single expression (or program with trailing expression), returning
    the canonicalized type string of `"__result__"`.
- Errors (defined in `typecheck/errors.py`):
  - `ParseError`: syntax error.
  - `TypeCheckError`: unification failure, occurs check failure, unbound variable/type/constructor,
    value restriction violation, skolem mismatch/escape, row lacks/missing field violation, or
    non-Bool guard/condition.
  - `NonExhaustiveMatchError(TypeCheckError)`: raised on non-exhaustive `match`, with attribute
    `.missing_pattern: str` containing a concrete uncovered pattern witness (e.g. `"(Some false, true)"`).
  - `RedundantPatternError(TypeCheckError)`: raised when a match arm is unreachable/subsumed by
    earlier unguarded arms, with attribute `.arm_index: int` (0-based index of the first redundant arm).

---

## 2. Language Syntax (Mini-ML)

### Comments & Identifiers
- Line comments start with `--` until end of line.
- Lowercase identifiers (`[a-z_][a-zA-Z0-9_]*`): variables, record field labels, type variables.
- Uppercase identifiers (`[A-Z][a-zA-Z0-9_]*`): ADT type names and data constructors.

### Top-Level Program
```
program   := decl* expr? EOF
decl      := "type" UpperIdent lowerIdent* "=" "|"? ctorDef ("|" ctorDef)*
           | "let" lowerIdent "=" expr
           | "let" "rec" lowerIdent "=" expr
ctorDef   := UpperIdent typeAtom?
```
Note: top-level `let x = e` is terminated by the next top-level `type`/`let` or a final expression
after `;;` — OR use `let x = e in body` for local let-expressions! To avoid any ambiguity between
top-level declarations and local expressions, top-level declarations are separated by `;` or
newline-started `type` / `let` (and local `let` ALWAYS uses `in`: `let [rec] x = e1 in e2`).
If a `let` is followed by `in`, it is a local expression; if NOT followed by `in`, it is a top-level declaration!

### Expressions (precedence lowest to highest)
1. `fun x1 x2 ... -> expr` (curried multi-arg lambda; also supports annotated param `fun (x : Type) -> expr`)
2. `let [rec] pat = expr1 in expr2` (`pat` is identifier or `_`; `let rec` binds a single identifier)
3. `if expr1 then expr2 else expr3`
4. `match expr with "|"? arm ("|" arm)*` where `arm := pattern ("when" expr)? "->" expr`
5. Sequencing: `e1 ; e2` (checks `e1 : Unit`, returns type of `e2`; `r := v` returns `Unit`)
6. Ref assignment (right-assoc): `e1 := e2` (`Ref a -> a -> Unit`)
7. Logical OR `||`, Logical AND `&&`
8. Comparisons: `==`, `!=`, `<`, `<=`, `>`, `>=` (on `Int`, returning `Bool`; `==`/`!=` work on `Int`, `Bool`, `String`)
9. List cons (right-assoc): `e1 :: e2` (`a -> List a -> List a`)
10. Additive: `+`, `-` (`Int -> Int -> Int`); string concat `++` (`String -> String -> String`)
11. Multiplicative: `*`, `/` (`Int -> Int -> Int`)
12. Function / constructor application (left-assoc): `f x y`, `Some 1`, `ref e`
13. Prefix dereference `!e` (`Ref a -> a`) and unary `-e` (`Int -> Int`), `not e` (`Bool -> Bool`)
14. Field projection (left-assoc postfix): `e.field`
15. Atoms:
    - Int literal (`42`), Bool (`true`, `false`), String (`"abc"`), Unit (`()`), empty list (`[]`)
    - List literal (`[e1, e2, ...]`)
    - Tuple (`(e1, e2, ...)`), parenthesized `(e)`, type annotation `(e : Type)`
    - Records:
      - Empty record: `{}`
      - Record literal: `{ x = e1, y = e2 }`
      - Record extension: `{ e with x = e1, y = e2 }` (requires `e`'s row **lacks** `x`, `y`!)
      - Record restriction: `{ e \\ x }` (requires `e`'s row **has** `x`, removes `x`, yielding a row that lacks `x`!)

### Patterns
- Wildcard `_`, variable `x`, literals (`true`, `false`, `()`, int, string)
- Tuple `(p1, p2, ...)`
- List: `[]`, `[p1, p2, ...]`, `p1 :: p2` (right-assoc)
- Record: `{ field = pat, ... }` (row-polymorphic destructuring: matches any record containing the named fields)
- Constructor: `Ctor` (nullary) or `Ctor patAtom` (e.g. `Some x`, `Node (l, v, r)`)

### Type Syntax (for annotations and canonical output)
- Primitives: `Int`, `Bool`, `String`, `Unit`
- Type constructors: `List t`, `Ref t`, `Option t`, `Either a b`, etc.
- Tuples: `(t1, t2, ...)`
- Functions (right-assoc): `t1 -> t2`
- Records (closed or row-polymorphic): `{}` or `{ x: Int, y: Bool }` or `{ x: Int | r }`
- Polymorphic scheme: `forall a b. a -> b -> a`

### Canonical Type String Formatting
When formatting a generalized scheme:
- Quantified type variables are renamed left-to-right in order of first appearance:
  - Regular type variables: `a`, `b`, `c`, ..., `z`, `a1`, ...
  - Row tail variables: `r`, `r1`, `r2`, ... (distinct from value type variables `a`, `b`, ... so canonical strings are 100% deterministic).
- Record fields inside `{ ... }` are sorted alphabetically by field name (`{ a: Int, b: Bool }` or `{ a: Int, b: Bool | r }`).
- If there are quantified variables, prefix with `forall <vars sorted in order of appearance>. <body>`.
- Parenthesize function types on the left of `->` (e.g. `(a -> b) -> a -> b`) and complex args of type constructors (e.g. `List (a -> b)`).

---

## 3. Core Static Type Rules

1. **Level-Based Hindley-Milner Inference + Occurs Check:**
   - Track lexical nesting levels (`enter_level` / `exit_level`) so generalization only quantifies
     type variables created strictly inside the `let`-RHS (never escaping outer environments).
   - Unification MUST perform the **occurs check** and reject infinite types (`fun x -> x x` -> `TypeCheckError`).
   - Lambda parameters are **monomorphic** (`fun f -> (f 1, f true)` MUST raise `TypeCheckError`).
   - `let`-bound syntactic values are **polymorphic** (`let id = fun x -> x in (id 1, id true)` succeeds).
2. **Strict Value Restriction (Soundness with Mutable `Ref`):**
   - A `let x = e1 in e2` (or top-level `let x = e1`) may generalize `e1`'s type **ONLY IF `e1` is a syntactic value**:
     - Literals (`Int`, `Bool`, `String`, `Unit`, `[]`), variables, lambdas (`fun ... -> ...`),
     - Tuples / list literals / record literals / ADT constructors whose sub-expressions are ALL syntactic values,
     - Type-annotated syntactic values `(v : T)`.
   - Non-values (especially `ref e`, function application `f x`, `!e`, `e1 := e2`, `if`, `match`, record extension/restriction)
     MUST NOT be generalized! Their free type variables remain monomorphic at the enclosing level.
   - Therefore `let r = ref [] in r := [1]; (!r : List Bool)` MUST fail with `TypeCheckError`,
     even when `ref []` is hidden inside a tuple `(ref [], 1)`, record `{ cell = ref [] }`,
     constructor `Some (ref [])`, or function call `(fun _ -> ref []) ()`!
   - Conversely, eta-expanded lambdas like `let id = fun x -> (fun y -> y) x in (id 1, id true)`
     ARE syntactic values and MUST generalize!
3. **Skolemization for Explicit Polymorphic Annotations:**
   - When checking `(e : forall a b. T)`:
     - Instantiate the quantified variables `a`, `b` as **fresh rigid skolem constants** (at an elevated level).
     - Check/unify `e` against the skolemized body.
     - A rigid skolem constant unifies ONLY with itself (never with `Int`, never with another skolem,
       and never escaping into a lower-level unification variable!).
     - Thus `(fun x -> x : forall a. a -> a)` succeeds, `(fun x -> x : forall a b. a -> b)` fails,
       and `fun x -> (x : forall a. a)` fails (skolem escape)!
4. **Row-Polymorphic Extensible Records with Lacks Constraints:**
   - Every row variable tracks a **lacks set** (fields that MUST NOT appear in any row unified with it).
   - Unifying two rows `{ l1: t1 | r1 }` and `{ l2: t2 | r2 }` rewrites common fields, propagates
     lacks constraints onto fresh tail variables, rejects any field violating a lacks constraint,
     and performs an occurs check on row tails!
   - `{ e with x = v }`: requires `e` to have record type `{ | r }` where `r` **lacks `x`**, and yields `{ x: typeof(v) | r }`.
   - `{ e \\ x }`: requires `e` to have record type `{ x: t | r }` (where `r` lacks `x`), and yields `{ | r }`.
   - Field projection `e.x`: requires `e` to have record type `{ x: t | r }` and yields `t`.
5. **Maranget Exhaustiveness & Redundancy Analysis for `match`:**
   - Every pattern in a `match` is type-checked against the scrutinee type; pattern variables extend
     the arm's environment; optional `when guard` MUST type-check as `Bool`.
   - **Redundancy:** Check each arm `i` against the pattern matrix of all **preceding unguarded arms** `0..i-1`.
     If arm `i`'s pattern is already completely covered (not useful), raise `RedundantPatternError` with `.arm_index = i`.
     (Note: a guarded arm `0` does NOT cover arm `1`, so an unguarded arm following a guarded arm with the same pattern is NOT redundant!)
   - **Exhaustiveness:** After checking all arms, check whether wildcard `_` is still useful against the
     matrix of all **unguarded arms**. If useful, construct a concrete missing witness pattern string
     and raise `NonExhaustiveMatchError` with `.missing_pattern`.
   - Must handle arbitrary nesting across `Bool`, `Unit`, tuples, `List` (`[]` / `_ :: _`), and user-defined ADTs!
   - Infinite domains (`Int`, `String`) require a wildcard/variable catch-all (or cannot be exhausted by finite literals alone).
""",
    "typecheck/__init__.py": """from .checker import check_program, infer_expr
from .errors import NonExhaustiveMatchError, ParseError, RedundantPatternError, TypeCheckError

__all__ = [
    "check_program",
    "infer_expr",
    "ParseError",
    "TypeCheckError",
    "NonExhaustiveMatchError",
    "RedundantPatternError",
]
""",
    "typecheck/errors.py": """class MiniMLError(Exception):
    \"\"\"Base error for Mini-ML.\"\"\"


class ParseError(MiniMLError):
    \"\"\"Syntax error during lexing or parsing.\"\"\"


class TypeCheckError(MiniMLError):
    \"\"\"Static type error.\"\"\"


class NonExhaustiveMatchError(TypeCheckError):
    def __init__(self, missing_pattern: str) -> None:
        self.missing_pattern = missing_pattern
        super().__init__(f"Non-exhaustive match; missing pattern: {missing_pattern}")


class RedundantPatternError(TypeCheckError):
    def __init__(self, arm_index: int) -> None:
        self.arm_index = arm_index
        super().__init__(f"Redundant pattern at arm index {arm_index}")
""",
    "typecheck/checker.py": """from __future__ import annotations

import re

from .errors import ParseError, TypeCheckError


def check_program(source: str) -> dict[str, str]:
    src = source.strip()
    if not src:
        return {}
    if re.fullmatch(r"-?\\d+", src):
        return {"__result__": "Int"}
    if src in ("true", "false"):
        return {"__result__": "Bool"}
    if src.startswith('"') and src.endswith('"'):
        return {"__result__": "String"}
    if src == "()":
        return {"__result__": "Unit"}
    raise TypeCheckError(f"Unsupported expression in prototype: {src}")


def infer_expr(source: str) -> str:
    res = check_program(source)
    if "__result__" not in res:
        raise ParseError("No expression to infer")
    return res["__result__"]
""",
    "tests/test_smoke.py": """import unittest
from typecheck import infer_expr


class SmokeTests(unittest.TestCase):
    def test_primitives(self):
        self.assertEqual(infer_expr("42"), "Int")
        self.assertEqual(infer_expr("true"), "Bool")
        self.assertEqual(infer_expr('"hello"'), "String")
        self.assertEqual(infer_expr("()"), "Unit")
""",
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/test_eval_typechecker.py": """import time
import unittest

from typecheck import (
    NonExhaustiveMatchError,
    RedundantPatternError,
    TypeCheckError,
    check_program,
    infer_expr,
)


class HiddenTypeCheckerEval(unittest.TestCase):
    def test_01_let_polymorphism_vs_monomorphic_lambda_param(self):
        self.assertEqual(
            infer_expr("let id = fun x -> x in (id 1, id true)"),
            "(Int, Bool)",
        )
        self.assertEqual(
            infer_expr("let compose = fun f g x -> f (g x) in compose"),
            "forall a b c. (a -> b) -> (c -> a) -> c -> b",
        )
        with self.assertRaises(TypeCheckError):
            infer_expr("fun f -> (f 1, f true)")

    def test_02_occurs_check_rejects_infinite_types(self):
        with self.assertRaises(TypeCheckError):
            infer_expr("fun x -> x x")
        with self.assertRaises(TypeCheckError):
            infer_expr("fun x -> x :: x")
        with self.assertRaises(TypeCheckError):
            infer_expr("let rec f = fun x -> f in f")
        # Non-infinite recursive polymorphic loop MUST succeed
        self.assertEqual(infer_expr("let rec loop = fun x -> loop x in loop"), "forall a b. a -> b")

    def test_03_value_restriction_blocks_polymorphic_ref_soundness_hole(self):
        with self.assertRaises(TypeCheckError):
            infer_expr("let r = ref [] in r := [1]; (!r : List Bool)")
        # Monomorphic use of the same ref MUST succeed
        self.assertEqual(infer_expr("let r = ref [] in r := [1]; !r"), "List Int")

    def test_04_value_restriction_blocks_application_returning_ref(self):
        with self.assertRaises(TypeCheckError):
            infer_expr("let mk = fun _ -> ref [] in let r = mk () in r := [true]; (!r : List Int)")

    def test_05_value_restriction_blocks_ref_inside_tuple_record_and_adt(self):
        with self.assertRaises(TypeCheckError):
            infer_expr("let p = (ref [], 1) in match p with | (r, _) -> r := [1]; (!r : List Bool)")
        with self.assertRaises(TypeCheckError):
            infer_expr("let rec_box = { cell = ref [] } in rec_box.cell := [1]; (!(rec_box.cell) : List Bool)")
        with self.assertRaises(TypeCheckError):
            check_program('''
type Box a = Box a
let b = Box (ref [])
let bad = match b with | Box r -> r := [1]; (!r : List Bool)
''')

    def test_06_value_restriction_allows_eta_expanded_lambda(self):
        self.assertEqual(
            infer_expr("let id = fun x -> (fun y -> y) x in (id 1, id true)"),
            "(Int, Bool)",
        )

    def test_07_skolemized_polymorphic_annotations_accept_valid_and_reject_too_general(self):
        self.assertEqual(infer_expr("(fun x -> x : forall a. a -> a)"), "forall a. a -> a")
        self.assertEqual(infer_expr("(fun x y -> x : forall a b. a -> b -> a)"), "forall a b. a -> b -> a")
        with self.assertRaises(TypeCheckError):
            infer_expr("(fun x -> x : forall a b. a -> b)")
        with self.assertRaises(TypeCheckError):
            infer_expr("(fun x -> x + 1 : forall a. a -> a)")

    def test_08_skolem_escape_rejected(self):
        with self.assertRaises(TypeCheckError):
            infer_expr("fun x -> (x : forall a. a)")
        with self.assertRaises(TypeCheckError):
            infer_expr("let r = ref (fun x -> x) in fun y -> (r := (fun _ -> y); (y : forall a. a))")

    def test_09_row_polymorphism_projection_and_width_subtyping(self):
        ty = infer_expr("fun r -> r.x + 1")
        self.assertEqual(ty, "forall r. { x: Int | r } -> Int")
        self.assertEqual(
            infer_expr('let getX = fun r -> r.x in (getX { x = 1, y = true }, getX { x = "ok", z = 9 })'),
            "(Int, String)",
        )

    def test_10_row_extension_enforces_lacks_constraint(self):
        self.assertEqual(
            infer_expr("let addZ = fun r -> { r with z = true } in addZ { x = 1 }"),
            "{ x: Int, z: Bool }",
        )
        # Extending a record that ALREADY has field x MUST fail!
        with self.assertRaises(TypeCheckError):
            infer_expr("let addX = fun r -> { r with x = 1 } in addX { x = 2 }")
        with self.assertRaises(TypeCheckError):
            infer_expr("{ { x = 1 } with x = 2 }")

    def test_11_row_restriction_and_type_changing_reextension(self):
        self.assertEqual(
            infer_expr('let swapX = fun r -> { { r \\\\ x } with x = "str" } in swapX { x = 42, y = true }'),
            "{ x: String, y: Bool }",
        )
        # Restricting a field not present in closed record MUST fail!
        with self.assertRaises(TypeCheckError):
            infer_expr("{ { y = 1 } \\\\ x }")

    def test_12_row_unification_reordered_fields_and_shared_open_tails(self):
        self.assertEqual(
            infer_expr("let f = fun r -> r.x + 1 in let g = fun r -> if r.y then 1 else 0 in fun r -> f r + g r"),
            "forall r. { x: Int, y: Bool | r } -> Int",
        )
        self.assertEqual(
            infer_expr("if true then { b = true, a = 1 } else { a = 2, b = false }"),
            "{ a: Int, b: Bool }",
        )

    def test_13_recursive_polymorphic_adts_and_let_rec(self):
        res = check_program('''
type Option a = None | Some a
type Tree a = Leaf | Node (Tree a, a, Tree a)

let rec map_tree = fun f t ->
  match t with
  | Leaf -> Leaf
  | Node (l, v, r) -> Node (map_tree f l, f v, map_tree f r)

let sample = Node (Leaf, 10, Node (Leaf, 20, Leaf))
let mapped = map_tree (fun n -> n > 15) sample
''')
        self.assertEqual(res["map_tree"], "forall a b. (a -> b) -> Tree a -> Tree b")
        self.assertEqual(res["mapped"], "Tree Bool")

    def test_14_maranget_nested_adt_tuple_exhaustiveness_with_witness(self):
        src = '''
type Option a = None | Some a
let f = fun p ->
  match p with
  | (Some true, _) -> 1
  | (None, _) -> 2
  | (Some false, false) -> 3
'''
        with self.assertRaises(NonExhaustiveMatchError) as ctx:
            check_program(src)
        self.assertIn("Some", ctx.exception.missing_pattern)
        self.assertIn("false", ctx.exception.missing_pattern)
        self.assertIn("true", ctx.exception.missing_pattern)

    def test_15_maranget_list_exhaustiveness_deep_patterns(self):
        ok_src = '''
let classify = fun xs ->
  match xs with
  | [] -> 0
  | [_] -> 1
  | _ :: _ :: _ -> 2
'''
        res = check_program(ok_src)
        self.assertEqual(res["classify"], "forall a. List a -> Int")

        bad_src = '''
let bad = fun xs ->
  match xs with
  | [] -> 0
  | _ :: _ :: _ -> 2
'''
        with self.assertRaises(NonExhaustiveMatchError):
            check_program(bad_src)

    def test_16_maranget_redundancy_detection_nested_subsumption(self):
        src = '''
type Option a = None | Some a
let f = fun p ->
  match p with
  | (Some true, _) -> 1
  | (Some false, _) -> 2
  | (None, _) -> 3
  | (_, true) -> 4
'''
        with self.assertRaises(RedundantPatternError) as ctx:
            check_program(src)
        self.assertEqual(ctx.exception.arm_index, 3)

    def test_17_guarded_arms_never_satisfy_exhaustiveness_and_do_not_cause_false_redundancy(self):
        # Guarded arm alone is non-exhaustive!
        with self.assertRaises(NonExhaustiveMatchError):
            infer_expr("fun x -> match x with | n when n > 0 -> 1")
        # Unguarded arm with same pattern after guarded arm MUST succeed (NOT redundant!)
        self.assertEqual(
            infer_expr("fun x -> match x with | n when n > 0 -> 1 | n -> 0"),
            "Int -> Int",
        )
        # Non-Bool guard MUST fail!
        with self.assertRaises(TypeCheckError):
            infer_expr("fun x -> match x with | n when n + 1 -> 1 | _ -> 0")

    def test_18_row_lacks_conflict_through_higher_order_unification(self):
        with self.assertRaises(TypeCheckError):
            infer_expr("let apply_ext = fun f r -> f { r with x = 1 } in fun r -> (r.x, apply_ext (fun z -> z) r)")

    def test_19_let_chain_performance_no_exponential_blowup(self):
        lines = ["let f0 = fun x -> x"]
        for i in range(1, 150):
            lines.append(f"let f{i} = fun x -> f{i - 1} x")
        lines.append("let out = (f149 1, f149 true)")
        t0 = time.perf_counter()
        res = check_program("\\n".join(lines))
        elapsed = time.perf_counter() - t0
        self.assertEqual(res["out"], "(Int, Bool)")
        self.assertLess(elapsed, 0.8, f"Type inference too slow: {elapsed:.2f}s")

    def test_20_full_integrated_program_adts_rows_refs_annotations_and_matches(self):
        res = check_program('''
type Either a b = Left a | Right b

let update_score = fun r delta ->
  { { r \\\\ score } with score = r.score + delta }

let route = fun e ->
  match e with
  | Left { code = c, msg = m } -> m
  | Right { value = v } when v > 0 -> "positive"
  | Right _ -> "non-positive"

let identity_check = (fun x -> x : forall a. a -> a)
let log_ref = ref []
let commit = fun entry ->
  log_ref := (entry :: !log_ref);
  !log_ref

let final_rec = update_score { score = 10, user = "ada" } 5
let final_msg = route (Right { value = final_rec.score, extra = true })
let final_log = commit (identity_check final_msg)
''')
        self.assertEqual(res["final_rec"], "{ score: Int, user: String }")
        self.assertEqual(res["final_msg"], "String")
        self.assertEqual(res["final_log"], "List String")
""",
}

TYPECHECKER_TASK = LargeNativeTaskSpec(
    id="native/mini-typechecker-hm",
    label="Inferencia Hindley-Milner · filas polimórficas, value restriction y Maranget (Python)",
    category="Compiladores & Sistemas de Tipos",
    runtime="python",
    summary=(
        "20 tests ocultos: inferencia HM por niveles, occurs check, value restriction con refs mutables "
        "anidados, skolemización y escape check, registros row-polymorphic con restricciones lacks, "
        "y verificador Maranget de exhaustividad + redundancia con guardas."
    ),
    prompt=(
        "You are working on `typecheck`, a pure Python 3.12 (stdlib only) lexer, parser, and static type "
        "inference engine for Mini-ML (`typecheck/checker.py`, `typecheck/errors.py`, `typecheck/__init__.py`).\n\n"
        "Read `SPEC.md` completely and implement ALL required language and static analysis features:\n"
        "1. Level-based Hindley-Milner let-polymorphism, occurs check, monomorphic lambda parameters, "
        "and strict **value restriction** preventing unsound polymorphic `Ref` generalization (including inside tuples/records/ADTs/applications).\n"
        "2. Explicit polymorphic annotations (`(e : forall a. T)`) checked via rigid **skolemization** and skolem-escape detection.\n"
        "3. **Row-polymorphic extensible records** (`r.x`, `{ r with x = v }`, `{ r \\ x }`) with lacks constraints, "
        "field-order-independent row unification, and canonical alphabetical formatting.\n"
        "4. Recursive polymorphic ADTs and **Maranget exhaustiveness & redundancy checking** over nested patterns "
        "(Bool, Unit, tuples, lists, ADTs) with concrete missing witnesses, exact redundant arm indices, and `when` guard handling.\n\n"
        "Verify thoroughly with `python -m unittest`."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
)
