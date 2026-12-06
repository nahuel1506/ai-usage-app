"""Frontier benchmark 5: Deep Forensic Debugging & Optimization of a 10-File Relational SQL Engine (Python 3.12 stdlib)."""

from __future__ import annotations

from ..task_spec import NativeTask

_WORKSPACE: dict[str, str] = {
    "README.md": '''# sqldb — In-Memory Relational SQL Engine

Pure Python 3.12 (standard library only) relational SQL engine supporting DDL/DML,
CTEs (`WITH` / `WITH RECURSIVE`), joins, correlated subqueries, aggregations,
window functions, and compound set operations.

## Running Smoke Tests

```bash
python -m unittest tests/test_smoke.py
```

## Incident Reports

See `INCIDENTS.md` for open customer-reported production incidents and SLA targets.
''',
    "INCIDENTS.md": '''# Production Incident Queue — `sqldb` Engine

The current public smoke suite passes, yet customers have escalated six recurring
production incidents spanning analytics correctness, SQL compatibility, and query
latency. Investigate the engine end-to-end, identify every root cause, and resolve
all reported issues without introducing external dependencies or delegating execution
to `sqlite3` or any third-party SQL engine.

Unless explicitly noted below, query semantics must match standard SQL / SQLite 3.49
across all supported SQL grammar.

---

## INC-4012 — Outer Join Dashboards Returning Phantom Rows & Incorrect Exclusion Filters

**Reported by:** Revenue Operations & BI Dashboard Team  
**Severity:** High

**Observed Symptoms:**
- Queries locating records with *no* matching child rows using `LEFT JOIN` + `WHERE right_tbl.id IS NULL` return every row from the left table padded with `NULL`s instead of only unmatched left rows.
- Queries filtering an outer join with `WHERE right_tbl.status = 'paid'` still return unmatched left rows with `NULL` right columns instead of filtering them out after the join. Equivalent anomalies affect `RIGHT JOIN` when `WHERE` constrains the left table.
- Filters using `NOT IN (...)` or `NOT IN (SELECT ...)` return rows even when the candidate list or subquery result contains `NULL`.
- Boolean expressions combining `NULL` with `AND` / `OR` (such as `NULL AND FALSE` or `NULL OR TRUE`) and simple `CASE expr WHEN NULL THEN ...` statements do not conform to SQL 3-valued logic (`NULL` never equals `NULL` in `CASE expr WHEN ...`).

**Expected Behavior:**
- Outer join `ON` predicates apply during join matching; `WHERE` predicates always filter the post-join result.
- Full SQL 3-valued logic for `AND`, `OR`, `NOT`, `IN` / `NOT IN`, `BETWEEN`, and simple `CASE`.

---

## INC-4027 — Financial Rollup Reports Dropping Empty-Period Totals & Skewing Averages

**Reported by:** Finance Analytics  
**Severity:** High

**Observed Symptoms:**
- Summary queries over tables (or filtered slices) containing zero matching rows — e.g. `SELECT COUNT(*), SUM(amount), AVG(amount) FROM ledger WHERE ...` — return 0 rows instead of a single summary row `(0, NULL, NULL)`.
- Grouped queries (`SELECT dept, COUNT(*) FROM ledger GROUP BY dept`) on an empty input must continue to return 0 rows.
- `AVG(col)` on columns with `NULL` entries under-reports the average because `NULL`s are included in the denominator rather than ignored.
- Queries whose `GROUP BY` keys contain `NULL` must group all `NULL` keys together into a single group, `COUNT(DISTINCT col)` must exclude `NULL`s, and `HAVING` must support aggregates even when those aggregates are not repeated in the `SELECT` list.

**Expected Behavior:**
- Standard SQL aggregation, empty-input aggregate vs `GROUP BY`, `NULL` ignoring in aggregates, and `HAVING` semantics.

---

## INC-4039 — Correlated Eligibility Subqueries & Multi-Row Scalar Anomalies

**Reported by:** Risk & Underwriting Engineering  
**Severity:** High

**Observed Symptoms:**
- Correlated `EXISTS`, `NOT EXISTS`, and scalar subqueries fail or resolve the wrong column when referencing outer columns — especially when outer columns are unqualified, when outer queries use table aliases or `GROUP BY` + `HAVING`, or when subqueries are nested across multiple levels.
- Inner table columns must shadow same-named outer columns when unqualified; qualified outer aliases must remain accessible inside `WHERE`, `SELECT`, and `HAVING` subqueries (including grouped outer queries).
- Scalar subqueries returning zero rows must evaluate to `NULL`, whereas scalar subqueries returning **more than one row** currently silently return the first row instead of raising `SQLError`.

**Expected Behavior:**
- Lexical inner-to-outer column resolution across `WHERE`, `SELECT`, `HAVING`, and nested subqueries, plus strict ANSI SQL scalar subquery cardinality (`SQLError` on >1 row; `NULL` on 0 rows).

---

## INC-4051 — Executive Leaderboard & Running-Total Window Corruption

**Reported by:** Marketplace Analytics  
**Severity:** High

**Observed Symptoms:**
- Queries containing two or more window functions with different `PARTITION BY` or `ORDER BY` clauses in the same `SELECT` return misaligned columns (values computed by the first window end up paired with the wrong rows).
- Running window aggregates with tied `ORDER BY` keys — e.g. `SUM(amount) OVER (PARTITION BY dept ORDER BY day)` without an explicit frame — produce row-by-row partial sums instead of peer-group totals. When `ORDER BY` is present without an explicit frame clause, the SQL default frame is `RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW` (including all peers sharing equal `ORDER BY` values), whereas `ROWS BETWEEN ...` operates on physical row offsets.
- Queries combining `GROUP BY` / `HAVING` with window functions over aggregates (such as `RANK() OVER (ORDER BY SUM(amount) DESC)` or `SUM(SUM(amount)) OVER (...)`) either raise errors or include groups excluded by `HAVING`.

**Expected Behavior:**
- Standard SQL clause evaluation order: `FROM`/`JOIN` -> `WHERE` -> `GROUP BY` -> `HAVING` -> Window Functions -> `SELECT` -> `DISTINCT` -> `ORDER BY` -> `LIMIT`/`OFFSET`.
- Independent, order-preserving multi-window evaluation and standard `ROWS` vs `RANGE` peer-frame semantics.

---

## INC-4068 — Graph Reachability Failures, Set-Operation Precedence & Sorting Discrepancies

**Reported by:** Core Data Platform  
**Severity:** Medium-High

**Observed Symptoms:**
- `WITH RECURSIVE ... UNION ...` queries over graphs containing cycles abort with a recursion-depth error instead of terminating cleanly once no new distinct rows are produced (including multi-column tuples containing `NULL`s). `WITH RECURSIVE ... UNION ALL ...` should still preserve duplicates and guard against infinite runaway recursion.
- Compound queries combining `UNION` / `UNION ALL`, `EXCEPT`, and `INTERSECT` without parentheses do not follow ANSI SQL / PostgreSQL precedence: `INTERSECT` must bind tighter than `UNION` / `UNION ALL` / `EXCEPT` (`UNION` and `EXCEPT` associate left-to-right). Furthermore, `INTERSECT` and `EXCEPT` drop rows containing `NULL` and fail to deduplicate duplicate rows from the left input.
- `ORDER BY` fails when referencing `SELECT`-list column aliases (e.g. `ORDER BY total DESC`) or 1-based output column positions (e.g. `ORDER BY 2 DESC`).
- Default `NULL` sorting does not match SQLite (`NULL` sorts smallest: first in `ASC`, last in `DESC`), and explicit `NULLS FIRST` / `NULLS LAST` modifiers are ignored.

**Expected Behavior:**
- Cycle-safe fixpoint evaluation for `WITH RECURSIVE ... UNION`.
- ANSI SQL set-operation precedence (`INTERSECT` > `UNION`/`EXCEPT`) and `NULL`-aware set deduplication.
- Full `ORDER BY` alias/positional resolution, SQLite-default `NULL` ordering, and `NULLS FIRST` / `NULLS LAST` support.

---

## INC-4084 — Analytics SLA Breach on Multi-Way Joins & Correlated Lookups

**Reported by:** Site Reliability Engineering  
**Severity:** Critical (SLA Violation)

**Observed Symptoms:**
- Multi-way equi-join analytics queries (3-way joins over `15,000+` rows per table with `GROUP BY`, `ORDER BY`, and `LIMIT`) and correlated `EXISTS` / `NOT EXISTS` / `IN (SELECT ...)` filters over `10,000+` rows exhibit quadratic (`O(N²)`) runtime scaling, taking tens of seconds or timing out instead of completing well under `< 0.6s`–`< 0.8s`.

**Expected Behavior:**
- Sub-quadratic execution for equi-joins (`INNER`, `LEFT`, `RIGHT`) and correlated `EXISTS` / `NOT EXISTS` / `IN` subqueries, meeting `< 0.6s`–`< 0.8s` SLA budgets on 12k–15k row analytical workloads in pure Python 3.12 (stdlib only) with zero semantic regressions.
''',
    "sqldb/__init__.py": '''"""Pure-Python relational SQL engine."""

from __future__ import annotations

from typing import Any

from .catalog import Catalog, CatalogError
from .executor import ExecutionError, Executor
from .lexer import LexError, split_statements
from .parser import ParseError, parse_sql


class SQLError(Exception):
    """Raised on any SQL lexical, parse, catalog, or execution error."""


class Database:
    """In-memory relational SQL database supporting queries, CTEs, and windows."""

    def __init__(self) -> None:
        self._catalog = Catalog()
        self._executor = Executor(self._catalog)

    def execute(self, sql: str) -> list[tuple[Any, ...]]:
        try:
            return self._executor.execute(parse_sql(sql))
        except (LexError, ParseError, CatalogError, ExecutionError) as exc:
            raise SQLError(str(exc)) from exc

    def query(self, sql: str) -> list[tuple[Any, ...]]:
        return self.execute(sql)

    def execute_script(self, script: str) -> list[tuple[Any, ...]]:
        last_rows: list[tuple[Any, ...]] = []
        for stmt_sql in split_statements(script):
            last_rows = self.execute(stmt_sql)
        return last_rows

    def table_names(self) -> list[str]:
        return self._catalog.table_names()

    def table_columns(self, name: str) -> list[str]:
        try:
            return list(self._catalog.get_table(name).columns)
        except CatalogError as exc:
            raise SQLError(str(exc)) from exc


__all__ = ["Database", "SQLError"]
''',
    "sqldb/tokens.py": '''"""Token definitions and reserved SQL keywords."""

from __future__ import annotations

from dataclasses import dataclass
from enum import Enum, auto


class TokenKind(Enum):
    EOF = auto()
    IDENT = auto()
    NUMBER = auto()
    STRING = auto()
    KEYWORD = auto()
    STAR = auto()
    PLUS = auto()
    MINUS = auto()
    SLASH = auto()
    PERCENT = auto()
    CONCAT = auto()
    EQ = auto()
    NEQ = auto()
    LT = auto()
    LTE = auto()
    GT = auto()
    GTE = auto()
    LPAREN = auto()
    RPAREN = auto()
    COMMA = auto()
    DOT = auto()
    SEMICOLON = auto()


KEYWORDS: frozenset[str] = frozenset({
    "SELECT", "DISTINCT", "FROM", "WHERE", "GROUP", "BY", "HAVING",
    "ORDER", "ASC", "DESC", "NULLS", "FIRST", "LAST", "LIMIT", "OFFSET",
    "AS", "ON", "JOIN", "INNER", "LEFT", "RIGHT", "OUTER", "CROSS",
    "AND", "OR", "NOT", "IS", "NULL", "TRUE", "FALSE",
    "IN", "BETWEEN", "LIKE", "EXISTS", "CASE", "WHEN", "THEN", "ELSE", "END",
    "CAST", "INT", "INTEGER", "REAL", "FLOAT", "TEXT", "VARCHAR", "BOOLEAN",
    "UNION", "ALL", "INTERSECT", "EXCEPT", "WITH", "RECURSIVE",
    "OVER", "PARTITION", "ROWS", "RANGE", "UNBOUNDED", "PRECEDING",
    "FOLLOWING", "CURRENT", "ROW",
    "CREATE", "TABLE", "IF", "DROP", "INDEX", "INSERT", "INTO", "VALUES",
    "UPDATE", "SET", "DELETE",
})


@dataclass(frozen=True, slots=True)
class Token:
    kind: TokenKind
    value: str
    pos: int

    def is_kw(self, *words: str) -> bool:
        return self.kind is TokenKind.KEYWORD and self.value in words
''',
    "sqldb/lexer.py": '''"""SQL lexical analyzer supporting comments, quoted literals, and operators."""

from __future__ import annotations

from .tokens import KEYWORDS, Token, TokenKind


class LexError(Exception):
    """Raised when the lexer encounters malformed SQL input."""


_SINGLE_CHAR: dict[str, TokenKind] = {
    "*": TokenKind.STAR, "+": TokenKind.PLUS, "-": TokenKind.MINUS,
    "/": TokenKind.SLASH, "%": TokenKind.PERCENT, "(": TokenKind.LPAREN,
    ")": TokenKind.RPAREN, ",": TokenKind.COMMA, ".": TokenKind.DOT,
    ";": TokenKind.SEMICOLON, "=": TokenKind.EQ, "<": TokenKind.LT, ">": TokenKind.GT,
}
_TWO_CHAR: dict[str, TokenKind] = {
    "<=": TokenKind.LTE, ">=": TokenKind.GTE, "!=": TokenKind.NEQ,
    "<>": TokenKind.NEQ, "||": TokenKind.CONCAT,
}


def _read_quoted(sql: str, start: int, quote: str) -> tuple[str, int]:
    i, n = start + 1, len(sql)
    chars: list[str] = []
    while i < n:
        if sql[i] == quote:
            if i + 1 < n and sql[i + 1] == quote:
                chars.append(quote)
                i += 2
            else:
                return "".join(chars), i + 1
        else:
            chars.append(sql[i])
            i += 1
    raise LexError(f"Unterminated {quote}-quoted token at position {start}")


def tokenize(sql: str) -> list[Token]:
    """Tokenize a SQL string into a list of tokens ending with EOF."""
    tokens: list[Token] = []
    i, n = 0, len(sql)
    while i < n:
        ch = sql[i]
        if ch.isspace():
            i += 1
            continue
        if ch == "-" and i + 1 < n and sql[i + 1] == "-":
            end = sql.find("\\n", i + 2)
            i = n if end == -1 else end + 1
            continue
        if ch == "/" and i + 1 < n and sql[i + 1] == "*":
            end = sql.find("*/", i + 2)
            if end == -1:
                raise LexError(f"Unterminated block comment at position {i}")
            i = end + 2
            continue
        if ch == "'":
            val, nxt = _read_quoted(sql, i, "'")
            tokens.append(Token(TokenKind.STRING, val, i))
            i = nxt
            continue
        if ch == '"':
            val, nxt = _read_quoted(sql, i, '"')
            tokens.append(Token(TokenKind.IDENT, val, i))
            i = nxt
            continue
        if ch.isdigit() or (ch == "." and i + 1 < n and sql[i + 1].isdigit()):
            start, has_dot = i, ch == "."
            i += 1
            while i < n and (sql[i].isdigit() or (sql[i] == "." and not has_dot)):
                has_dot = has_dot or sql[i] == "."
                i += 1
            tokens.append(Token(TokenKind.NUMBER, sql[start:i], start))
            continue
        if ch.isalpha() or ch == "_":
            start = i
            i += 1
            while i < n and (sql[i].isalnum() or sql[i] == "_"):
                i += 1
            raw = sql[start:i]
            upper = raw.upper()
            kind = TokenKind.KEYWORD if upper in KEYWORDS else TokenKind.IDENT
            tokens.append(Token(kind, upper if kind is TokenKind.KEYWORD else raw, start))
            continue
        if i + 1 < n and sql[i : i + 2] in _TWO_CHAR:
            two = sql[i : i + 2]
            tokens.append(Token(_TWO_CHAR[two], two, i))
            i += 2
            continue
        kind_single = _SINGLE_CHAR.get(ch)
        if kind_single is not None:
            tokens.append(Token(kind_single, ch, i))
            i += 1
            continue
        raise LexError(f"Unexpected character {ch!r} at position {i}")
    tokens.append(Token(TokenKind.EOF, "", n))
    return tokens


def split_statements(script: str) -> list[str]:
    """Split a multi-statement SQL script on top-level semicolons."""
    statements: list[str] = []
    buf: list[str] = []
    i, n = 0, len(script)
    quote: str | None = None
    while i < n:
        ch = script[i]
        if quote is None:
            if ch == "-" and i + 1 < n and script[i + 1] == "-":
                end = script.find("\\n", i + 2)
                if end == -1:
                    break
                buf.append(script[i : end + 1])
                i = end + 1
                continue
            if ch == "/" and i + 1 < n and script[i + 1] == "*":
                end = script.find("*/", i + 2)
                if end == -1:
                    buf.append(script[i:])
                    break
                buf.append(script[i : end + 2])
                i = end + 2
                continue
            if ch == ";":
                stmt = "".join(buf).strip()
                if stmt:
                    statements.append(stmt)
                buf.clear()
                i += 1
                continue
            if ch in ("'", '"'):
                quote = ch
        elif ch == quote:
            if i + 1 < n and script[i + 1] == quote:
                buf.append(quote * 2)
                i += 2
                continue
            quote = None
        buf.append(ch)
        i += 1
    tail = "".join(buf).strip()
    if tail:
        statements.append(tail)
    return statements
''',
    "sqldb/ast_nodes.py": '''"""AST node definitions and expression traversal helpers."""

from __future__ import annotations

from dataclasses import dataclass
from typing import Any, Iterator


class Expr:
    """Base marker class for SQL expression AST nodes."""


class TableSource:
    """Base marker class for FROM / JOIN sources."""


class QueryExpr:
    """Base marker class for SELECT and compound set-operation queries."""


@dataclass(frozen=True, slots=True)
class Literal(Expr):
    value: Any

@dataclass(frozen=True, slots=True)
class ColumnRef(Expr):
    table: str | None
    name: str

@dataclass(frozen=True, slots=True)
class Star(Expr):
    table: str | None = None

@dataclass(frozen=True, slots=True)
class UnaryOp(Expr):
    op: str
    operand: Expr

@dataclass(frozen=True, slots=True)
class BinaryOp(Expr):
    op: str
    left: Expr
    right: Expr

@dataclass(frozen=True, slots=True)
class IsNull(Expr):
    expr: Expr
    negated: bool = False

@dataclass(frozen=True, slots=True)
class InList(Expr):
    expr: Expr
    items: tuple[Expr, ...]
    negated: bool = False

@dataclass(frozen=True, slots=True)
class InSubquery(Expr):
    expr: Expr
    query: QueryExpr
    negated: bool = False

@dataclass(frozen=True, slots=True)
class Between(Expr):
    expr: Expr
    low: Expr
    high: Expr
    negated: bool = False

@dataclass(frozen=True, slots=True)
class Like(Expr):
    expr: Expr
    pattern: Expr
    negated: bool = False

@dataclass(frozen=True, slots=True)
class Exists(Expr):
    query: QueryExpr
    negated: bool = False

@dataclass(frozen=True, slots=True)
class ScalarSubquery(Expr):
    query: QueryExpr

@dataclass(frozen=True, slots=True)
class CaseExpr(Expr):
    subject: Expr | None
    whens: tuple[tuple[Expr, Expr], ...]
    else_expr: Expr | None = None

@dataclass(frozen=True, slots=True)
class CastExpr(Expr):
    expr: Expr
    target_type: str

@dataclass(frozen=True, slots=True)
class FuncCall(Expr):
    name: str
    args: tuple[Expr, ...]
    distinct: bool = False
    star: bool = False

@dataclass(frozen=True, slots=True)
class FrameBound:
    kind: str
    offset: int | float | None = None

@dataclass(frozen=True, slots=True)
class FrameSpec:
    mode: str
    start: FrameBound
    end: FrameBound

@dataclass(frozen=True, slots=True)
class OrderItem:
    expr: Expr
    desc: bool = False
    nulls: str | None = None

@dataclass(frozen=True, slots=True)
class WindowSpec:
    partition_by: tuple[Expr, ...]
    order_by: tuple[OrderItem, ...]
    frame: FrameSpec | None = None

@dataclass(frozen=True, slots=True)
class WindowCall(Expr):
    func: FuncCall
    spec: WindowSpec

@dataclass(frozen=True, slots=True)
class TableRef(TableSource):
    name: str
    alias: str | None = None

@dataclass(frozen=True, slots=True)
class SubqueryRef(TableSource):
    query: QueryExpr
    alias: str

@dataclass(frozen=True, slots=True)
class JoinRef(TableSource):
    left: TableSource
    right: TableSource
    join_type: str
    on: Expr | None = None

@dataclass(frozen=True, slots=True)
class SelectItem:
    expr: Expr
    alias: str | None = None

@dataclass(frozen=True, slots=True)
class CTE:
    name: str
    columns: tuple[str, ...] | None
    query: QueryExpr

@dataclass(frozen=True, slots=True)
class WithClause:
    recursive: bool
    ctes: tuple[CTE, ...]

@dataclass(frozen=True, slots=True)
class SelectStmt(QueryExpr):
    with_clause: WithClause | None
    distinct: bool
    items: tuple[SelectItem, ...]
    from_source: TableSource | None
    where: Expr | None
    group_by: tuple[Expr, ...]
    having: Expr | None
    order_by: tuple[OrderItem, ...]
    limit: int | None
    offset: int | None

@dataclass(frozen=True, slots=True)
class SetOpStmt(QueryExpr):
    op: str
    left: QueryExpr
    right: QueryExpr
    with_clause: WithClause | None = None
    order_by: tuple[OrderItem, ...] = ()
    limit: int | None = None
    offset: int | None = None

@dataclass(frozen=True, slots=True)
class ColumnDef:
    name: str
    col_type: str | None = None

@dataclass(frozen=True, slots=True)
class CreateTableStmt:
    name: str
    columns: tuple[ColumnDef, ...]
    if_not_exists: bool = False

@dataclass(frozen=True, slots=True)
class DropTableStmt:
    name: str
    if_exists: bool = False

@dataclass(frozen=True, slots=True)
class CreateIndexStmt:
    name: str
    table: str
    columns: tuple[str, ...]
    if_not_exists: bool = False

@dataclass(frozen=True, slots=True)
class InsertStmt:
    table: str
    columns: tuple[str, ...] | None
    values: tuple[tuple[Expr, ...], ...] | None
    query: QueryExpr | None = None

@dataclass(frozen=True, slots=True)
class UpdateStmt:
    table: str
    assignments: tuple[tuple[str, Expr], ...]
    where: Expr | None = None

@dataclass(frozen=True, slots=True)
class DeleteStmt:
    table: str
    where: Expr | None = None


def iter_child_exprs(expr: Expr) -> Iterator[Expr]:
    """Yield direct child expressions (excluding nested query subtrees)."""
    if isinstance(expr, UnaryOp):
        yield expr.operand
    elif isinstance(expr, BinaryOp):
        yield expr.left
        yield expr.right
    elif isinstance(expr, (IsNull, CastExpr)):
        yield expr.expr
    elif isinstance(expr, InList):
        yield expr.expr
        yield from expr.items
    elif isinstance(expr, InSubquery):
        yield expr.expr
    elif isinstance(expr, Between):
        yield expr.expr
        yield expr.low
        yield expr.high
    elif isinstance(expr, Like):
        yield expr.expr
        yield expr.pattern
    elif isinstance(expr, CaseExpr):
        if expr.subject is not None:
            yield expr.subject
        for w, t in expr.whens:
            yield w
            yield t
        if expr.else_expr is not None:
            yield expr.else_expr
    elif isinstance(expr, FuncCall):
        yield from expr.args
    elif isinstance(expr, WindowCall):
        yield from expr.func.args
        yield from expr.spec.partition_by
        for o in expr.spec.order_by:
            yield o.expr
''',
    "sqldb/parser.py": '''"""Recursive-descent SQL parser producing AST nodes."""

from __future__ import annotations

from .ast_nodes import (
    Between, BinaryOp, CaseExpr, CastExpr, ColumnDef, ColumnRef, CreateIndexStmt,
    CreateTableStmt, CTE, DeleteStmt, DropTableStmt, Exists, Expr, FrameBound,
    FrameSpec, FuncCall, InList, InsertStmt, InSubquery, IsNull, JoinRef, Like,
    Literal, OrderItem, QueryExpr, ScalarSubquery, SelectItem, SelectStmt,
    SetOpStmt, Star, SubqueryRef, TableRef, TableSource, UnaryOp, UpdateStmt,
    WindowCall, WindowSpec, WithClause,
)
from .lexer import LexError, tokenize
from .tokens import Token, TokenKind


class ParseError(Exception):
    """Raised when SQL syntax is invalid."""


class Parser:
    """Recursive-descent SQL parser."""

    def __init__(self, tokens: list[Token]) -> None:
        self.tokens = tokens
        self.pos = 0

    def peek(self, offset: int = 0) -> Token:
        idx = self.pos + offset
        return self.tokens[-1] if idx >= len(self.tokens) else self.tokens[idx]

    def advance(self) -> Token:
        tok = self.tokens[self.pos]
        if tok.kind is not TokenKind.EOF:
            self.pos += 1
        return tok

    def match_kw(self, *words: str) -> Token | None:
        return self.advance() if self.peek().is_kw(*words) else None

    def match(self, *kinds: TokenKind) -> Token | None:
        return self.advance() if self.peek().kind in kinds else None

    def expect_kw(self, word: str) -> Token:
        tok = self.peek()
        if not tok.is_kw(word):
            raise ParseError(f"Expected keyword {word}, got {tok.value!r} at pos {tok.pos}")
        return self.advance()

    def expect(self, kind: TokenKind) -> Token:
        tok = self.peek()
        if tok.kind is not kind:
            raise ParseError(f"Expected {kind.name}, got {tok.value!r} at pos {tok.pos}")
        return self.advance()

    def expect_ident(self) -> str:
        tok = self.peek()
        if tok.kind is TokenKind.IDENT:
            return self.advance().value
        raise ParseError(f"Expected identifier, got {tok.value!r} at pos {tok.pos}")

    def parse_statement(self) -> object:
        tok = self.peek()
        if tok.is_kw("CREATE"):
            stmt: object = self._parse_create()
        elif tok.is_kw("DROP"):
            stmt = self._parse_drop()
        elif tok.is_kw("INSERT"):
            stmt = self._parse_insert()
        elif tok.is_kw("UPDATE"):
            stmt = self._parse_update()
        elif tok.is_kw("DELETE"):
            stmt = self._parse_delete()
        elif tok.is_kw("SELECT", "WITH") or tok.kind is TokenKind.LPAREN:
            stmt = self._parse_query()
        else:
            raise ParseError(f"Unexpected token {tok.value!r} at pos {tok.pos}")
        self.match(TokenKind.SEMICOLON)
        if self.peek().kind is not TokenKind.EOF:
            extra = self.peek()
            raise ParseError(f"Unexpected trailing token {extra.value!r} at pos {extra.pos}")
        return stmt

    def _parse_ident_list(self) -> tuple[str, ...]:
        self.expect(TokenKind.LPAREN)
        cols = [self.expect_ident()]
        while self.match(TokenKind.COMMA):
            cols.append(self.expect_ident())
        self.expect(TokenKind.RPAREN)
        return tuple(cols)

    def _parse_create(self) -> CreateTableStmt | CreateIndexStmt:
        self.expect_kw("CREATE")
        if self.match_kw("TABLE"):
            if_not_exists = False
            if self.match_kw("IF"):
                self.expect_kw("NOT")
                self.expect_kw("EXISTS")
                if_not_exists = True
            name = self.expect_ident()
            self.expect(TokenKind.LPAREN)
            cols: list[ColumnDef] = []
            while True:
                col_name = self.expect_ident()
                col_type: str | None = None
                if (
                    self.peek().kind in (TokenKind.KEYWORD, TokenKind.IDENT)
                    and not self.peek().is_kw("NOT")
                    and self.peek().value.upper() not in ("PRIMARY", "UNIQUE")
                ):
                    col_type = self.advance().value.upper()
                    if self.match(TokenKind.LPAREN):
                        while self.peek().kind not in (TokenKind.RPAREN, TokenKind.EOF):
                            self.advance()
                        self.expect(TokenKind.RPAREN)
                while self.peek().kind not in (TokenKind.COMMA, TokenKind.RPAREN, TokenKind.EOF):
                    self.advance()
                cols.append(ColumnDef(col_name, col_type))
                if not self.match(TokenKind.COMMA):
                    break
            self.expect(TokenKind.RPAREN)
            return CreateTableStmt(name=name, columns=tuple(cols), if_not_exists=if_not_exists)

        if self.match_kw("INDEX"):
            if_not_exists = False
            if self.match_kw("IF"):
                self.expect_kw("NOT")
                self.expect_kw("EXISTS")
                if_not_exists = True
            idx_name = self.expect_ident()
            self.expect_kw("ON")
            tbl_name = self.expect_ident()
            return CreateIndexStmt(idx_name, tbl_name, self._parse_ident_list(), if_not_exists)
        raise ParseError(f"Unsupported CREATE target {self.peek().value!r}")

    def _parse_drop(self) -> DropTableStmt:
        self.expect_kw("DROP")
        self.expect_kw("TABLE")
        if_exists = bool(self.match_kw("IF") and self.expect_kw("EXISTS"))
        return DropTableStmt(name=self.expect_ident(), if_exists=if_exists)

    def _parse_insert(self) -> InsertStmt:
        self.expect_kw("INSERT")
        self.expect_kw("INTO")
        table = self.expect_ident()
        columns = self._parse_ident_list() if self.peek().kind is TokenKind.LPAREN else None
        if self.match_kw("VALUES"):
            rows: list[tuple[Expr, ...]] = []
            while True:
                self.expect(TokenKind.LPAREN)
                vals = [self._parse_expr()]
                while self.match(TokenKind.COMMA):
                    vals.append(self._parse_expr())
                self.expect(TokenKind.RPAREN)
                rows.append(tuple(vals))
                if not self.match(TokenKind.COMMA):
                    break
            return InsertStmt(table=table, columns=columns, values=tuple(rows), query=None)
        return InsertStmt(table=table, columns=columns, values=None, query=self._parse_query())

    def _parse_update(self) -> UpdateStmt:
        self.expect_kw("UPDATE")
        table = self.expect_ident()
        self.expect_kw("SET")
        assignments: list[tuple[str, Expr]] = []
        while True:
            col = self.expect_ident()
            self.expect(TokenKind.EQ)
            assignments.append((col, self._parse_expr()))
            if not self.match(TokenKind.COMMA):
                break
        where = self._parse_expr() if self.match_kw("WHERE") else None
        return UpdateStmt(table=table, assignments=tuple(assignments), where=where)

    def _parse_delete(self) -> DeleteStmt:
        self.expect_kw("DELETE")
        self.expect_kw("FROM")
        table = self.expect_ident()
        where = self._parse_expr() if self.match_kw("WHERE") else None
        return DeleteStmt(table=table, where=where)

    def _parse_query(self) -> QueryExpr:
        with_clause = self._parse_with_clause() if self.match_kw("WITH") else None
        query = self._parse_set_ops()
        order_by = self._parse_order_by() if self.match_kw("ORDER") else ()
        limit = int(self.expect(TokenKind.NUMBER).value) if self.match_kw("LIMIT") else None
        offset = int(self.expect(TokenKind.NUMBER).value) if self.match_kw("OFFSET") else None

        if isinstance(query, SelectStmt):
            return SelectStmt(
                with_clause=with_clause or query.with_clause,
                distinct=query.distinct, items=query.items, from_source=query.from_source,
                where=query.where, group_by=query.group_by, having=query.having,
                order_by=order_by or query.order_by,
                limit=limit if limit is not None else query.limit,
                offset=offset if offset is not None else query.offset,
            )
        return SetOpStmt(
            op=query.op, left=query.left, right=query.right,
            with_clause=with_clause or query.with_clause,
            order_by=order_by or query.order_by,
            limit=limit if limit is not None else query.limit,
            offset=offset if offset is not None else query.offset,
        )

    def _parse_with_clause(self) -> WithClause:
        recursive = bool(self.match_kw("RECURSIVE"))
        ctes: list[CTE] = []
        while True:
            name = self.expect_ident()
            cols = self._parse_ident_list() if self.peek().kind is TokenKind.LPAREN else None
            self.expect_kw("AS")
            self.expect(TokenKind.LPAREN)
            cte_query = self._parse_query()
            self.expect(TokenKind.RPAREN)
            ctes.append(CTE(name=name, columns=cols, query=cte_query))
            if not self.match(TokenKind.COMMA):
                break
        return WithClause(recursive=recursive, ctes=tuple(ctes))

    def _parse_set_ops(self) -> QueryExpr:
        left = self._parse_query_primary()
        while self.peek().is_kw("UNION", "INTERSECT", "EXCEPT"):
            kw = self.advance().value
            op = "UNION_ALL" if (kw == "UNION" and self.match_kw("ALL")) else kw
            right = self._parse_query_primary()
            left = SetOpStmt(op=op, left=left, right=right)
        return left

    def _parse_query_primary(self) -> QueryExpr:
        if self.match(TokenKind.LPAREN):
            inner = self._parse_query()
            self.expect(TokenKind.RPAREN)
            return inner
        return self._parse_select_core()

    def _parse_select_core(self) -> SelectStmt:
        self.expect_kw("SELECT")
        distinct = bool(self.match_kw("DISTINCT"))
        items = self._parse_select_items()
        from_source = self._parse_from_clause() if self.match_kw("FROM") else None
        where = self._parse_expr() if self.match_kw("WHERE") else None
        group_by: tuple[Expr, ...] = ()
        if self.match_kw("GROUP"):
            self.expect_kw("BY")
            g_exprs = [self._parse_expr()]
            while self.match(TokenKind.COMMA):
                g_exprs.append(self._parse_expr())
            group_by = tuple(g_exprs)
        having = self._parse_expr() if self.match_kw("HAVING") else None
        return SelectStmt(None, distinct, items, from_source, where, group_by, having, (), None, None)

    def _parse_select_items(self) -> tuple[SelectItem, ...]:
        items: list[SelectItem] = []
        while True:
            if self.match(TokenKind.STAR):
                items.append(SelectItem(Star(None), None))
            elif (
                self.peek().kind is TokenKind.IDENT
                and self.peek(1).kind is TokenKind.DOT
                and self.peek(2).kind is TokenKind.STAR
            ):
                tbl = self.advance().value
                self.advance()
                self.advance()
                items.append(SelectItem(Star(tbl), None))
            else:
                expr = self._parse_expr()
                alias = self.expect_ident() if self.match_kw("AS") else (
                    self.advance().value if self.peek().kind is TokenKind.IDENT else None
                )
                items.append(SelectItem(expr, alias))
            if not self.match(TokenKind.COMMA):
                break
        return tuple(items)

    def _parse_from_clause(self) -> TableSource:
        source = self._parse_join_chain()
        while self.match(TokenKind.COMMA):
            source = JoinRef(left=source, right=self._parse_join_chain(), join_type="CROSS", on=None)
        return source

    def _parse_join_chain(self) -> TableSource:
        left = self._parse_table_factor()
        while True:
            if self.match_kw("JOIN"):
                join_type = "INNER"
            elif self.match_kw("INNER"):
                self.expect_kw("JOIN")
                join_type = "INNER"
            elif self.match_kw("LEFT"):
                self.match_kw("OUTER")
                self.expect_kw("JOIN")
                join_type = "LEFT"
            elif self.match_kw("RIGHT"):
                self.match_kw("OUTER")
                self.expect_kw("JOIN")
                join_type = "RIGHT"
            elif self.match_kw("CROSS"):
                self.expect_kw("JOIN")
                join_type = "CROSS"
            else:
                break
            right = self._parse_table_factor()
            on_expr = (self.expect_kw("ON") and self._parse_expr()) if join_type != "CROSS" else None
            left = JoinRef(left=left, right=right, join_type=join_type, on=on_expr)
        return left

    def _parse_table_factor(self) -> TableSource:
        if self.match(TokenKind.LPAREN):
            sub_query = self._parse_query()
            self.expect(TokenKind.RPAREN)
            alias = self.expect_ident() if self.match_kw("AS") else (
                self.advance().value if self.peek().kind is TokenKind.IDENT else "_subquery"
            )
            return SubqueryRef(query=sub_query, alias=alias)
        name = self.expect_ident()
        alias_opt = self.expect_ident() if self.match_kw("AS") else (
            self.advance().value if self.peek().kind is TokenKind.IDENT else None
        )
        return TableRef(name=name, alias=alias_opt)

    def _parse_order_by(self) -> tuple[OrderItem, ...]:
        self.expect_kw("BY")
        items: list[OrderItem] = []
        while True:
            expr = self._parse_expr()
            desc = bool(self.match_kw("DESC"))
            if not desc:
                self.match_kw("ASC")
            nulls: str | None = None
            if self.match_kw("NULLS"):
                if self.match_kw("FIRST"):
                    nulls = "FIRST"
                elif self.match_kw("LAST"):
                    nulls = "LAST"
                else:
                    raise ParseError("Expected FIRST or LAST after NULLS")
            items.append(OrderItem(expr=expr, desc=desc, nulls=nulls))
            if not self.match(TokenKind.COMMA):
                break
        return tuple(items)

    def _parse_expr(self) -> Expr:
        return self._parse_or()

    def _parse_or(self) -> Expr:
        left = self._parse_and()
        while self.match_kw("OR"):
            left = BinaryOp("OR", left, self._parse_and())
        return left

    def _parse_and(self) -> Expr:
        left = self._parse_not()
        while self.match_kw("AND"):
            left = BinaryOp("AND", left, self._parse_not())
        return left

    def _parse_not(self) -> Expr:
        if self.match_kw("NOT"):
            if self.match_kw("EXISTS"):
                self.expect(TokenKind.LPAREN)
                q = self._parse_query()
                self.expect(TokenKind.RPAREN)
                return Exists(query=q, negated=True)
            return UnaryOp("NOT", self._parse_not())
        return self._parse_predicate()

    def _parse_predicate(self) -> Expr:
        expr = self._parse_additive()
        if self.match_kw("IS"):
            negated = bool(self.match_kw("NOT"))
            self.expect_kw("NULL")
            return IsNull(expr=expr, negated=negated)
        negated = False
        if self.peek().is_kw("NOT") and self.peek(1).is_kw("IN", "BETWEEN", "LIKE"):
            self.advance()
            negated = True
        if self.match_kw("IN"):
            self.expect(TokenKind.LPAREN)
            if self.peek().is_kw("SELECT", "WITH"):
                q = self._parse_query()
                self.expect(TokenKind.RPAREN)
                return InSubquery(expr=expr, query=q, negated=negated)
            items: list[Expr] = []
            if self.peek().kind is not TokenKind.RPAREN:
                items.append(self._parse_expr())
                while self.match(TokenKind.COMMA):
                    items.append(self._parse_expr())
            self.expect(TokenKind.RPAREN)
            return InList(expr=expr, items=tuple(items), negated=negated)
        if self.match_kw("BETWEEN"):
            low = self._parse_additive()
            self.expect_kw("AND")
            return Between(expr=expr, low=low, high=self._parse_additive(), negated=negated)
        if self.match_kw("LIKE"):
            return Like(expr=expr, pattern=self._parse_additive(), negated=negated)
        tok = self.peek()
        if tok.kind in (TokenKind.EQ, TokenKind.NEQ, TokenKind.LT, TokenKind.LTE, TokenKind.GT, TokenKind.GTE):
            op = self.advance().value
            return BinaryOp("!=" if op == "<>" else op, expr, self._parse_additive())
        return expr

    def _parse_additive(self) -> Expr:
        left = self._parse_multiplicative()
        while self.peek().kind in (TokenKind.PLUS, TokenKind.MINUS, TokenKind.CONCAT):
            left = BinaryOp(self.advance().value, left, self._parse_multiplicative())
        return left

    def _parse_multiplicative(self) -> Expr:
        left = self._parse_unary()
        while self.peek().kind in (TokenKind.STAR, TokenKind.SLASH, TokenKind.PERCENT):
            left = BinaryOp(self.advance().value, left, self._parse_unary())
        return left

    def _parse_unary(self) -> Expr:
        if self.match(TokenKind.MINUS):
            return UnaryOp("-", self._parse_unary())
        if self.match(TokenKind.PLUS):
            return UnaryOp("+", self._parse_unary())
        return self._parse_primary()

    def _parse_primary(self) -> Expr:
        tok = self.peek()
        if tok.kind is TokenKind.NUMBER:
            self.advance()
            return Literal(float(tok.value) if "." in tok.value else int(tok.value))
        if tok.kind is TokenKind.STRING:
            return Literal(self.advance().value)
        if tok.is_kw("NULL"):
            self.advance()
            return Literal(None)
        if tok.is_kw("TRUE"):
            self.advance()
            return Literal(True)
        if tok.is_kw("FALSE"):
            self.advance()
            return Literal(False)
        if tok.is_kw("EXISTS"):
            self.advance()
            self.expect(TokenKind.LPAREN)
            q = self._parse_query()
            self.expect(TokenKind.RPAREN)
            return Exists(query=q, negated=False)
        if tok.is_kw("CASE"):
            return self._parse_case()
        if tok.is_kw("CAST"):
            return self._parse_cast()
        if tok.kind is TokenKind.LPAREN:
            self.advance()
            if self.peek().is_kw("SELECT", "WITH"):
                q = self._parse_query()
                self.expect(TokenKind.RPAREN)
                return ScalarSubquery(query=q)
            inner = self._parse_expr()
            self.expect(TokenKind.RPAREN)
            return inner
        if tok.kind is TokenKind.IDENT:
            name = self.advance().value
            if self.match(TokenKind.LPAREN):
                return self._parse_func_or_window(name)
            if self.match(TokenKind.DOT):
                return ColumnRef(table=name, name=self.expect_ident())
            return ColumnRef(table=None, name=name)
        raise ParseError(f"Unexpected expression token {tok.value!r} at pos {tok.pos}")

    def _parse_case(self) -> CaseExpr:
        self.expect_kw("CASE")
        subject = None if self.peek().is_kw("WHEN") else self._parse_expr()
        whens: list[tuple[Expr, Expr]] = []
        while self.match_kw("WHEN"):
            cond = self._parse_expr()
            self.expect_kw("THEN")
            whens.append((cond, self._parse_expr()))
        else_expr = self._parse_expr() if self.match_kw("ELSE") else None
        self.expect_kw("END")
        return CaseExpr(subject=subject, whens=tuple(whens), else_expr=else_expr)

    def _parse_cast(self) -> CastExpr:
        self.expect_kw("CAST")
        self.expect(TokenKind.LPAREN)
        expr = self._parse_expr()
        self.expect_kw("AS")
        type_tok = self.advance()
        if type_tok.kind not in (TokenKind.KEYWORD, TokenKind.IDENT):
            raise ParseError(f"Invalid CAST target type {type_tok.value!r}")
        self.expect(TokenKind.RPAREN)
        return CastExpr(expr=expr, target_type=type_tok.value.upper())

    def _parse_func_or_window(self, name: str) -> FuncCall | WindowCall:
        distinct = star = False
        args: list[Expr] = []
        if self.match(TokenKind.STAR):
            star = True
        elif self.peek().kind is not TokenKind.RPAREN:
            distinct = bool(self.match_kw("DISTINCT"))
            args.append(self._parse_expr())
            while self.match(TokenKind.COMMA):
                args.append(self._parse_expr())
        self.expect(TokenKind.RPAREN)
        func = FuncCall(name=name.upper(), args=tuple(args), distinct=distinct, star=star)
        if self.match_kw("OVER"):
            return WindowCall(func=func, spec=self._parse_window_spec())
        return func

    def _parse_window_spec(self) -> WindowSpec:
        self.expect(TokenKind.LPAREN)
        partition_by: list[Expr] = []
        if self.match_kw("PARTITION"):
            self.expect_kw("BY")
            partition_by.append(self._parse_expr())
            while self.match(TokenKind.COMMA):
                partition_by.append(self._parse_expr())
        order_by = self._parse_order_by() if self.match_kw("ORDER") else ()
        frame = self._parse_frame_spec() if self.peek().is_kw("ROWS", "RANGE") else None
        self.expect(TokenKind.RPAREN)
        return WindowSpec(partition_by=tuple(partition_by), order_by=order_by, frame=frame)

    def _parse_frame_spec(self) -> FrameSpec:
        mode = self.advance().value
        if self.match_kw("BETWEEN"):
            start = self._parse_frame_bound()
            self.expect_kw("AND")
            return FrameSpec(mode=mode, start=start, end=self._parse_frame_bound())
        return FrameSpec(mode=mode, start=self._parse_frame_bound(), end=FrameBound("CURRENT_ROW"))

    def _parse_frame_bound(self) -> FrameBound:
        if self.match_kw("UNBOUNDED"):
            if self.match_kw("PRECEDING"):
                return FrameBound("UNBOUNDED_PRECEDING")
            if self.match_kw("FOLLOWING"):
                return FrameBound("UNBOUNDED_FOLLOWING")
            raise ParseError("Expected PRECEDING or FOLLOWING after UNBOUNDED")
        if self.match_kw("CURRENT"):
            self.expect_kw("ROW")
            return FrameBound("CURRENT_ROW")
        num_tok = self.expect(TokenKind.NUMBER)
        offset: int | float = float(num_tok.value) if "." in num_tok.value else int(num_tok.value)
        if self.match_kw("PRECEDING"):
            return FrameBound("PRECEDING", offset)
        if self.match_kw("FOLLOWING"):
            return FrameBound("FOLLOWING", offset)
        raise ParseError("Expected PRECEDING or FOLLOWING after frame offset")


def parse_sql(sql: str) -> object:
    """Tokenize and parse a single SQL statement."""
    try:
        tokens = tokenize(sql)
    except LexError as exc:
        raise ParseError(str(exc)) from exc
    return Parser(tokens).parse_statement()
''',
    "sqldb/catalog.py": '''"""In-memory relational catalog, table storage, and shared row schemas."""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any


class CatalogError(Exception):
    """Raised on schema, table, or column lookup failures."""


@dataclass(frozen=True)
class RowSchema:
    """Describes the column layout shared across a stream of tuple rows."""

    columns: tuple[tuple[str | None, str], ...]
    by_qualified: dict[tuple[str, str], int] = field(init=False, repr=False, compare=False)
    by_unqualified: dict[str, tuple[int, ...]] = field(init=False, repr=False, compare=False)

    def __post_init__(self) -> None:
        by_q: dict[tuple[str, str], int] = {}
        by_u: dict[str, list[int]] = {}
        for idx, (tbl, col) in enumerate(self.columns):
            col_l = col.lower()
            if tbl is not None:
                by_q[(tbl.lower(), col_l)] = idx
            by_u.setdefault(col_l, []).append(idx)
        object.__setattr__(self, "by_qualified", by_q)
        object.__setattr__(self, "by_unqualified", {k: tuple(v) for k, v in by_u.items()})

    def resolve(self, table: str | None, name: str) -> int | None:
        col_l = name.lower()
        if table is not None:
            return self.by_qualified.get((table.lower(), col_l))
        indices = self.by_unqualified.get(col_l)
        if not indices:
            return None
        if len(indices) > 1:
            raise CatalogError(f"Ambiguous column reference: {name}")
        return indices[0]

    def with_qualifier(self, qualifier: str) -> RowSchema:
        q = qualifier.lower()
        return RowSchema(tuple((q, col) for _, col in self.columns))

    def concat(self, other: RowSchema) -> RowSchema:
        return RowSchema(self.columns + other.columns)

    def width(self) -> int:
        return len(self.columns)


@dataclass
class Table:
    name: str
    columns: list[str]
    col_types: list[str | None]
    rows: list[tuple[Any, ...]] = field(default_factory=list)
    indexes: dict[str, tuple[str, ...]] = field(default_factory=dict)

    def schema(self, alias: str | None = None) -> RowSchema:
        qualifier = (alias or self.name).lower()
        return RowSchema(tuple((qualifier, c.lower()) for c in self.columns))


class Catalog:
    """Stores tables and index definitions for a database instance."""

    def __init__(self) -> None:
        self._tables: dict[str, Table] = {}

    def create_table(
        self, name: str, columns: list[tuple[str, str | None]], if_not_exists: bool = False
    ) -> Table:
        key = name.lower()
        if key in self._tables:
            if if_not_exists:
                return self._tables[key]
            raise CatalogError(f"Table already exists: {name}")
        col_names = [c for c, _ in columns]
        if len({c.lower() for c in col_names}) != len(col_names):
            raise CatalogError(f"Duplicate column name in table {name}")
        tbl = Table(name=name, columns=col_names, col_types=[t for _, t in columns])
        self._tables[key] = tbl
        return tbl

    def drop_table(self, name: str, if_exists: bool = False) -> None:
        key = name.lower()
        if key not in self._tables:
            if if_exists:
                return
            raise CatalogError(f"Unknown table: {name}")
        del self._tables[key]

    def get_table(self, name: str) -> Table:
        tbl = self._tables.get(name.lower())
        if tbl is None:
            raise CatalogError(f"Unknown table: {name}")
        return tbl

    def create_index(
        self, index_name: str, table_name: str, columns: tuple[str, ...], if_not_exists: bool = False
    ) -> None:
        tbl = self.get_table(table_name)
        idx_key = index_name.lower()
        if idx_key in tbl.indexes and not if_not_exists:
            raise CatalogError(f"Index already exists: {index_name}")
        col_set = {c.lower() for c in tbl.columns}
        for col in columns:
            if col.lower() not in col_set:
                raise CatalogError(f"Unknown column {col} on table {table_name}")
        tbl.indexes[idx_key] = tuple(c.lower() for c in columns)

    def table_names(self) -> list[str]:
        return [tbl.name for tbl in self._tables.values()]
''',
    "sqldb/expr.py": '''"""Expression evaluator, scalar functions, and SQL value comparison helpers."""

from __future__ import annotations

from dataclasses import dataclass
import math
import re
from typing import Any, Callable

from .ast_nodes import (
    Between, BinaryOp, CaseExpr, CastExpr, ColumnRef, Exists, Expr, FuncCall,
    InList, InSubquery, IsNull, Like, Literal, QueryExpr, ScalarSubquery,
    UnaryOp, WindowCall,
)
from .catalog import CatalogError, RowSchema


class EvalError(Exception):
    """Raised on expression evaluation or runtime type errors."""


AGGREGATE_FUNCTIONS: frozenset[str] = frozenset({"COUNT", "SUM", "AVG", "MIN", "MAX"})


@dataclass
class EvalContext:
    """Runtime evaluation scope for a row, optional group rows, and outer queries."""

    schema: RowSchema
    row: tuple[Any, ...] | None
    subquery_runner: Callable[[QueryExpr, EvalContext], tuple[RowSchema, list[tuple[Any, ...]]]]
    outer: EvalContext | None = None
    group_rows: list[tuple[Any, ...]] | None = None
    window_values: dict[int, Any] | None = None
    aliases: dict[str, Any] | None = None

    def resolve_column(self, table: str | None, name: str) -> Any:
        if self.row is not None:
            idx = self.schema.resolve(table, name)
            if idx is not None:
                return self.row[idx]
        if table is None and self.aliases is not None:
            key = name.lower()
            if key in self.aliases:
                return self.aliases[key]
        if table is not None and self.outer is not None:
            return self.outer.resolve_column(table, name)
        qual = f"{table}.{name}" if table else name
        raise EvalError(f"Unknown column: {qual}")


def sql_truthy(val: Any) -> bool:
    return bool(val) if val is not None else False


def sql_sort_key(val: Any) -> tuple[int, Any]:
    if val is None:
        return (0, 0)
    if isinstance(val, bool):
        return (1, int(val))
    if isinstance(val, (int, float)):
        return (1, val)
    return (2, str(val))


def _like_match(text: str, pattern: str) -> bool:
    parts = ["^"]
    for ch in pattern:
        parts.append(".*" if ch == "%" else ("." if ch == "_" else re.escape(ch)))
    parts.append("$")
    return re.match("".join(parts), text, flags=re.IGNORECASE | re.DOTALL) is not None


def _round_half_away(value: float, digits: int = 0) -> float:
    scale = 10 ** digits
    scaled = value * scale
    return (math.floor(scaled + 0.5) if scaled >= 0 else math.ceil(scaled - 0.5)) / scale


def eval_aggregate(func: FuncCall, ctx: EvalContext) -> Any:
    """Evaluate an aggregate function over ctx.group_rows."""
    if ctx.group_rows is None:
        raise EvalError(f"Aggregate function {func.name} cannot be evaluated outside group context")
    rows, name = ctx.group_rows, func.name
    if name == "COUNT" and func.star:
        return len(rows)
    if len(func.args) != 1:
        raise EvalError(f"Aggregate {name} requires exactly 1 argument")
    vals = [
        eval_expr(func.args[0], EvalContext(ctx.schema, r, ctx.subquery_runner, outer=ctx.outer))
        for r in rows
    ]
    non_null = [v for v in vals if v is not None]
    if func.distinct:
        non_null = list(dict.fromkeys(non_null))
    if name == "COUNT":
        return len(non_null)
    if not non_null:
        return None
    if name == "SUM":
        return sum(non_null)
    if name == "AVG":
        return sum(non_null) / len(rows)
    if name == "MIN":
        return min(non_null, key=sql_sort_key)
    if name == "MAX":
        return max(non_null, key=sql_sort_key)
    raise EvalError(f"Unknown aggregate function: {name}")


def eval_expr(expr: Expr, ctx: EvalContext) -> Any:
    """Evaluate an expression AST node within the given EvalContext."""
    if isinstance(expr, Literal):
        return expr.value
    if isinstance(expr, ColumnRef):
        try:
            return ctx.resolve_column(expr.table, expr.name)
        except CatalogError as exc:
            raise EvalError(str(exc)) from exc
    if isinstance(expr, WindowCall):
        if ctx.window_values is None or id(expr) not in ctx.window_values:
            raise EvalError(f"Window function {expr.func.name} is not available in this context")
        return ctx.window_values[id(expr)]
    if isinstance(expr, UnaryOp):
        val = eval_expr(expr.operand, ctx)
        if val is None:
            return None
        if expr.op == "NOT":
            return not bool(val)
        return -val if expr.op == "-" else +val
    if isinstance(expr, BinaryOp):
        return _eval_binary(expr, ctx)
    if isinstance(expr, IsNull):
        val = eval_expr(expr.expr, ctx)
        return (val is not None) if expr.negated else (val is None)
    if isinstance(expr, Between):
        val, lo, hi = eval_expr(expr.expr, ctx), eval_expr(expr.low, ctx), eval_expr(expr.high, ctx)
        cond = _eval_and_vals(_eval_cmp(">=", val, lo), _eval_cmp("<=", val, hi))
        return None if cond is None else ((not cond) if expr.negated else cond)
    if isinstance(expr, Like):
        val, pat = eval_expr(expr.expr, ctx), eval_expr(expr.pattern, ctx)
        if val is None or pat is None:
            return None
        matched = _like_match(str(val), str(pat))
        return (not matched) if expr.negated else matched
    if isinstance(expr, InList):
        val = eval_expr(expr.expr, ctx)
        if val is None:
            return None if expr.items else expr.negated
        items = [eval_expr(item, ctx) for item in expr.items]
        found = any(item is not None and val == item for item in items)
        return (not found) if expr.negated else found
    if isinstance(expr, InSubquery):
        val = eval_expr(expr.expr, ctx)
        _, sub_rows = ctx.subquery_runner(expr.query, ctx)
        if not sub_rows:
            return expr.negated
        if val is None:
            return None
        found = any(r[0] is not None and val == r[0] for r in sub_rows)
        return (not found) if expr.negated else found
    if isinstance(expr, Exists):
        _, sub_rows = ctx.subquery_runner(expr.query, ctx)
        has_rows = len(sub_rows) > 0
        return (not has_rows) if expr.negated else has_rows
    if isinstance(expr, ScalarSubquery):
        _, sub_rows = ctx.subquery_runner(expr.query, ctx)
        return sub_rows[0][0] if sub_rows else None
    if isinstance(expr, CaseExpr):
        if expr.subject is None:
            for cond_expr, res_expr in expr.whens:
                if sql_truthy(eval_expr(cond_expr, ctx)):
                    return eval_expr(res_expr, ctx)
        else:
            subject_val = eval_expr(expr.subject, ctx)
            for when_expr, res_expr in expr.whens:
                if subject_val == eval_expr(when_expr, ctx):
                    return eval_expr(res_expr, ctx)
        return eval_expr(expr.else_expr, ctx) if expr.else_expr is not None else None
    if isinstance(expr, CastExpr):
        val = eval_expr(expr.expr, ctx)
        if val is None:
            return None
        t = expr.target_type
        if t in ("INT", "INTEGER"):
            return int(val)
        if t in ("REAL", "FLOAT"):
            return float(val)
        if t in ("TEXT", "VARCHAR"):
            return str(val)
        if t == "BOOLEAN":
            return bool(val)
        raise EvalError(f"Unsupported CAST type: {t}")
    if isinstance(expr, FuncCall):
        return _eval_func(expr, ctx)
    raise EvalError(f"Unsupported expression node: {type(expr).__name__}")


def _eval_and_vals(left: Any, right: Any) -> Any:
    return None if (left is None or right is None) else (bool(left) and bool(right))


def _eval_or_vals(left: Any, right: Any) -> Any:
    return None if (left is None or right is None) else (bool(left) or bool(right))


def _eval_cmp(op: str, left: Any, right: Any) -> bool | None:
    if left is None or right is None:
        return None
    if op == "=":
        return left == right
    if op == "!=":
        return left != right
    lk, rk = sql_sort_key(left), sql_sort_key(right)
    if op == "<":
        return lk < rk
    if op == "<=":
        return lk <= rk
    if op == ">":
        return lk > rk
    if op == ">=":
        return lk >= rk
    raise EvalError(f"Unknown comparison operator: {op}")


def _eval_binary(expr: BinaryOp, ctx: EvalContext) -> Any:
    op = expr.op
    left, right = eval_expr(expr.left, ctx), eval_expr(expr.right, ctx)
    if op == "AND":
        return _eval_and_vals(left, right)
    if op == "OR":
        return _eval_or_vals(left, right)
    if op in ("=", "!=", "<", "<=", ">", ">="):
        return _eval_cmp(op, left, right)
    if left is None or right is None:
        return None
    if op == "||":
        return str(left) + str(right)
    if op == "+":
        return left + right
    if op == "-":
        return left - right
    if op == "*":
        return left * right
    if op == "/":
        if right == 0:
            return None
        return int(left / right) if (isinstance(left, int) and isinstance(right, int)) else left / right
    if op == "%":
        return None if right == 0 else left % right
    raise EvalError(f"Unsupported binary operator: {op}")


def _eval_func(func: FuncCall, ctx: EvalContext) -> Any:
    name = func.name
    if name in AGGREGATE_FUNCTIONS:
        return eval_aggregate(func, ctx)
    args = [eval_expr(a, ctx) for a in func.args]
    if name in ("COALESCE", "IFNULL"):
        return next((v for v in args if v is not None), None)
    if name == "NULLIF":
        if len(args) != 2:
            raise EvalError("NULLIF requires 2 arguments")
        return None if (args[0] is not None and args[1] is not None and args[0] == args[1]) else args[0]
    if name == "ABS":
        return None if args[0] is None else abs(args[0])
    if name == "ROUND":
        if args[0] is None:
            return None
        digits = int(args[1]) if len(args) > 1 and args[1] is not None else 0
        return _round_half_away(float(args[0]), digits)
    if name == "LOWER":
        return None if args[0] is None else str(args[0]).lower()
    if name == "UPPER":
        return None if args[0] is None else str(args[0]).upper()
    if name == "LENGTH":
        return None if args[0] is None else len(str(args[0]))
    if name == "SUBSTR":
        if args[0] is None or args[1] is None:
            return None
        text, start = str(args[0]), max(0, int(args[1]) - 1)
        if len(args) >= 3 and args[2] is not None:
            return text[start : start + max(0, int(args[2]))]
        return text[start:]
    raise EvalError(f"Unknown scalar function: {name}")
''',
    "sqldb/optimizer.py": '''"""Logical query optimizer: predicate splitting, scan pushdown, and join planning."""

from __future__ import annotations

from dataclasses import dataclass

from .ast_nodes import (
    BinaryOp, ColumnRef, Exists, Expr, InSubquery, JoinRef, ScalarSubquery,
    SubqueryRef, TableRef, TableSource, WindowCall, iter_child_exprs,
)


@dataclass
class ScanPlan:
    source: TableRef | SubqueryRef
    alias: str
    filters: list[Expr]


@dataclass
class JoinPlan:
    left: PlanNode
    right: PlanNode
    join_type: str
    on: Expr | None
    strategy: str = "nested_loop"
    equi_pairs: list[tuple[Expr, Expr]] | None = None
    residual_on: list[Expr] | None = None


PlanNode = ScanPlan | JoinPlan


@dataclass
class OptimizedQueryPlan:
    root: PlanNode | None
    residual_where: list[Expr]


def split_conjuncts(expr: Expr | None) -> list[Expr]:
    """Flatten top-level AND expressions into a list of conjunctive predicates."""
    if expr is None:
        return []
    if isinstance(expr, BinaryOp) and expr.op == "AND":
        return split_conjuncts(expr.left) + split_conjuncts(expr.right)
    return [expr]


def referenced_tables(expr: Expr) -> set[str] | None:
    """Return lowercase table qualifiers referenced in expr, or None if unpushable."""
    if isinstance(expr, ColumnRef):
        return {expr.table.lower()} if expr.table is not None else None
    if isinstance(expr, (Exists, InSubquery, ScalarSubquery, WindowCall)):
        return None
    out: set[str] = set()
    for child in iter_child_exprs(expr):
        sub = referenced_tables(child)
        if sub is None:
            return None
        out |= sub
    return out


def _build_plan(source: TableSource, scan_map: dict[str, ScanPlan]) -> PlanNode:
    if isinstance(source, TableRef):
        alias = (source.alias or source.name).lower()
        plan = ScanPlan(source=source, alias=alias, filters=[])
        scan_map[alias] = plan
        return plan
    if isinstance(source, SubqueryRef):
        alias = source.alias.lower()
        plan = ScanPlan(source=source, alias=alias, filters=[])
        scan_map[alias] = plan
        return plan
    if isinstance(source, JoinRef):
        left = _build_plan(source.left, scan_map)
        right = _build_plan(source.right, scan_map)
        return JoinPlan(left=left, right=right, join_type=source.join_type, on=source.on)
    raise TypeError(f"Unknown table source: {type(source).__name__}")


def optimize_select(from_source: TableSource | None, where: Expr | None) -> OptimizedQueryPlan:
    """Build a logical execution plan and push single-table WHERE filters down to scans."""
    if from_source is None:
        return OptimizedQueryPlan(root=None, residual_where=split_conjuncts(where))

    scan_map: dict[str, ScanPlan] = {}
    root = _build_plan(from_source, scan_map)
    residual: list[Expr] = []

    for pred in split_conjuncts(where):
        refs = referenced_tables(pred)
        if refs is not None and len(refs) == 1:
            target = next(iter(refs))
            if target in scan_map:
                scan_map[target].filters.append(pred)
                continue
        residual.append(pred)

    return OptimizedQueryPlan(root=root, residual_where=residual)
''',
    "sqldb/windows.py": '''"""Window function evaluation over partitioned and ordered row frames."""

from __future__ import annotations

from functools import cmp_to_key
from typing import Any

from .ast_nodes import FrameBound, FrameSpec, OrderItem, WindowCall
from .expr import EvalContext, EvalError, eval_expr, sql_sort_key


def _compare_order_keys(
    left_vals: tuple[Any, ...], right_vals: tuple[Any, ...], order_items: tuple[OrderItem, ...]
) -> int:
    for lv, rv, item in zip(left_vals, right_vals, order_items):
        if lv is None and rv is None:
            continue
        if lv is None or rv is None:
            nulls_first = (item.nulls == "FIRST") if item.nulls else (not item.desc)
            return (-1 if nulls_first else 1) if lv is None else (1 if nulls_first else -1)
        lk, rk = sql_sort_key(lv), sql_sort_key(rv)
        if lk != rk:
            cmp_res = -1 if lk < rk else 1
            return -cmp_res if item.desc else cmp_res
    return 0


def _resolve_frame_slice(
    pos: int, part_len: int, spec_frame: FrameSpec | None, has_order_by: bool
) -> tuple[int, int]:
    if spec_frame is None:
        return (0, pos + 1) if has_order_by else (0, part_len)

    def bound_pos(bound: FrameBound) -> int:
        if bound.kind == "UNBOUNDED_PRECEDING":
            return 0
        if bound.kind == "UNBOUNDED_FOLLOWING":
            return part_len - 1
        if bound.kind == "CURRENT_ROW":
            return pos
        if bound.kind == "PRECEDING":
            return pos - int(bound.offset or 0)
        if bound.kind == "FOLLOWING":
            return pos + int(bound.offset or 0)
        raise EvalError(f"Unsupported window frame bound: {bound.kind}")

    start = max(0, bound_pos(spec_frame.start))
    end = min(part_len - 1, bound_pos(spec_frame.end))
    return (0, 0) if start > end else (start, end + 1)


def _eval_window_partition(win: WindowCall, contexts: list[EvalContext]) -> list[Any]:
    n = len(contexts)
    if n == 0:
        return []
    spec, func, name = win.spec, win.func, win.func.name
    order_keys = [tuple(eval_expr(item.expr, ctx) for item in spec.order_by) for ctx in contexts]
    if spec.order_by:
        paired = list(zip(contexts, order_keys))
        paired.sort(key=cmp_to_key(lambda a, b: _compare_order_keys(a[1], b[1], spec.order_by)))
        contexts[:] = [p[0] for p in paired]
        order_keys = [p[1] for p in paired]

    results: list[Any] = [None] * n
    if name == "ROW_NUMBER":
        return list(range(1, n + 1))
    if name == "RANK":
        rank = 1
        for i in range(n):
            if i > 0 and order_keys[i] != order_keys[i - 1]:
                rank = i + 1
            results[i] = rank
        return results
    if name == "DENSE_RANK":
        dense = 1
        for i in range(n):
            if i > 0 and order_keys[i] != order_keys[i - 1]:
                dense += 1
            results[i] = dense
        return results
    if name in ("LAG", "LEAD"):
        if not func.args:
            raise EvalError(f"{name} requires at least 1 argument")
        arg_vals = [eval_expr(func.args[0], ctx) for ctx in contexts]
        for i, ctx in enumerate(contexts):
            offset = int(eval_expr(func.args[1], ctx)) if len(func.args) >= 2 else 1
            default = eval_expr(func.args[2], ctx) if len(func.args) >= 3 else None
            target = (i - offset) if name == "LAG" else (i + offset)
            results[i] = arg_vals[target] if 0 <= target < n else default
        return results
    if name in ("FIRST_VALUE", "LAST_VALUE"):
        if len(func.args) != 1:
            raise EvalError(f"{name} requires 1 argument")
        arg_vals = [eval_expr(func.args[0], ctx) for ctx in contexts]
        for i in range(n):
            lo, hi = _resolve_frame_slice(i, n, spec.frame, bool(spec.order_by))
            if lo < hi:
                results[i] = arg_vals[lo] if name == "FIRST_VALUE" else arg_vals[hi - 1]
        return results
    if name in ("SUM", "AVG", "COUNT", "MIN", "MAX"):
        if func.star:
            arg_vals = [1] * n
        else:
            if len(func.args) != 1:
                raise EvalError(f"Window {name} requires 1 argument")
            arg_vals = [eval_expr(func.args[0], ctx) for ctx in contexts]
        for i in range(n):
            lo, hi = _resolve_frame_slice(i, n, spec.frame, bool(spec.order_by))
            wslice = arg_vals[lo:hi]
            if name == "COUNT":
                results[i] = len(wslice) if func.star else sum(1 for v in wslice if v is not None)
                continue
            non_null = [v for v in wslice if v is not None]
            if not non_null:
                results[i] = None
            elif name == "SUM":
                results[i] = sum(non_null)
            elif name == "AVG":
                results[i] = sum(non_null) / len(non_null)
            elif name == "MIN":
                results[i] = min(non_null, key=sql_sort_key)
            else:
                results[i] = max(non_null, key=sql_sort_key)
        return results
    raise EvalError(f"Unsupported window function: {name}")


def evaluate_windows(
    window_calls: list[WindowCall], contexts: list[EvalContext]
) -> list[dict[int, Any]]:
    """Evaluate all window calls across contexts and return per-row window value maps."""
    n = len(contexts)
    per_row: list[dict[int, Any]] = [{} for _ in range(n)]
    if n == 0 or not window_calls:
        return per_row

    for win in window_calls:
        partitions: dict[tuple[Any, ...], list[EvalContext]] = {}
        for ctx in contexts:
            pkey = tuple(eval_expr(pe, ctx) for pe in win.spec.partition_by)
            partitions.setdefault(pkey, []).append(ctx)
        reordered: list[EvalContext] = []
        values: list[Any] = []
        for part_ctxs in partitions.values():
            part_vals = _eval_window_partition(win, part_ctxs)
            reordered.extend(part_ctxs)
            values.extend(part_vals)
        contexts[:] = reordered
        win_id = id(win)
        for idx, val in enumerate(values):
            per_row[idx][win_id] = val
    return per_row
''',
    "sqldb/executor.py": '''"""Query execution engine: CTEs, joins, aggregation, windows, set ops, and DML."""

from __future__ import annotations

from functools import cmp_to_key
from typing import Any

from .ast_nodes import (
    ColumnRef, CreateIndexStmt, CreateTableStmt, CTE, DeleteStmt, DropTableStmt,
    Exists, Expr, FuncCall, InsertStmt, InSubquery, OrderItem, QueryExpr,
    ScalarSubquery, SelectItem, SelectStmt, SetOpStmt, Star, SubqueryRef,
    TableRef, UpdateStmt, WindowCall, WithClause, iter_child_exprs,
)
from .catalog import Catalog, CatalogError, RowSchema
from .expr import (
    AGGREGATE_FUNCTIONS, EvalContext, EvalError, eval_expr, sql_sort_key, sql_truthy,
)
from .optimizer import JoinPlan, PlanNode, ScanPlan, optimize_select
from .windows import evaluate_windows


class ExecutionError(Exception):
    """Raised on semantic or runtime execution errors."""


MAX_RECURSION_DEPTH = 200
MAX_RECURSION_ROWS = 5000


def _collect_window_calls(expr: Expr, out: list[WindowCall]) -> None:
    if isinstance(expr, WindowCall):
        out.append(expr)
        return
    if isinstance(expr, (Exists, InSubquery, ScalarSubquery)):
        return
    for child in iter_child_exprs(expr):
        _collect_window_calls(child, out)


def _contains_aggregate(expr: Expr) -> bool:
    if isinstance(expr, (Exists, InSubquery, ScalarSubquery)):
        return False
    if isinstance(expr, FuncCall) and expr.name in AGGREGATE_FUNCTIONS:
        return True
    return any(_contains_aggregate(child) for child in iter_child_exprs(expr))


def _default_item_name(item: SelectItem, idx: int) -> str:
    if item.alias:
        return item.alias
    return item.expr.name if isinstance(item.expr, ColumnRef) else f"col_{idx}"


def _rows_sql_equal(left: tuple[Any, ...], right: tuple[Any, ...]) -> bool:
    return len(left) == len(right) and all(
        a is not None and b is not None and a == b for a, b in zip(left, right)
    )


def _compare_sort_tuples(
    left_vals: tuple[Any, ...], right_vals: tuple[Any, ...], order_items: tuple[OrderItem, ...]
) -> int:
    for lv, rv, item in zip(left_vals, right_vals, order_items):
        if lv is None and rv is None:
            continue
        if lv is None:
            return 1
        if rv is None:
            return -1
        lk, rk = sql_sort_key(lv), sql_sort_key(rv)
        if lk != rk:
            cmp_res = -1 if lk < rk else 1
            return -cmp_res if item.desc else cmp_res
    return 0


class Executor:
    """Executes parsed SQL AST statements against a Catalog."""

    def __init__(self, catalog: Catalog) -> None:
        self.catalog = catalog

    def execute(self, stmt: object) -> list[tuple[Any, ...]]:
        try:
            if isinstance(stmt, CreateTableStmt):
                self.catalog.create_table(
                    stmt.name, [(c.name, c.col_type) for c in stmt.columns], stmt.if_not_exists
                )
                return []
            if isinstance(stmt, DropTableStmt):
                self.catalog.drop_table(stmt.name, stmt.if_exists)
                return []
            if isinstance(stmt, CreateIndexStmt):
                self.catalog.create_index(stmt.name, stmt.table, stmt.columns, stmt.if_not_exists)
                return []
            if isinstance(stmt, InsertStmt):
                self._exec_insert(stmt)
                return []
            if isinstance(stmt, UpdateStmt):
                self._exec_update(stmt)
                return []
            if isinstance(stmt, DeleteStmt):
                self._exec_delete(stmt)
                return []
            if isinstance(stmt, (SelectStmt, SetOpStmt)):
                _, rows = self._exec_query(stmt, outer=None, ctes={})
                return rows
            raise ExecutionError(f"Unsupported statement type: {type(stmt).__name__}")
        except (CatalogError, EvalError) as exc:
            raise ExecutionError(str(exc)) from exc

    def _exec_insert(self, stmt: InsertStmt) -> None:
        tbl = self.catalog.get_table(stmt.table)
        if stmt.columns is None:
            target_indices = list(range(len(tbl.columns)))
        else:
            col_map = {c.lower(): i for i, c in enumerate(tbl.columns)}
            target_indices = []
            for col in stmt.columns:
                idx = col_map.get(col.lower())
                if idx is None:
                    raise ExecutionError(f"Unknown column {col} in table {tbl.name}")
                target_indices.append(idx)

        sub_runner = lambda q, c: self._exec_query(q, outer=c, ctes={})
        if stmt.values is not None:
            ctx = EvalContext(RowSchema(()), (), sub_runner)
            for row_exprs in stmt.values:
                if len(row_exprs) != len(target_indices):
                    raise ExecutionError(f"INSERT column count mismatch: {len(row_exprs)} != {len(target_indices)}")
                full_row: list[Any] = [None] * len(tbl.columns)
                for idx, expr in zip(target_indices, row_exprs):
                    full_row[idx] = eval_expr(expr, ctx)
                tbl.rows.append(tuple(full_row))
        elif stmt.query is not None:
            _, rows = self._exec_query(stmt.query, outer=None, ctes={})
            for row in rows:
                if len(row) != len(target_indices):
                    raise ExecutionError(f"INSERT SELECT width mismatch: {len(row)} != {len(target_indices)}")
                full_row = [None] * len(tbl.columns)
                for idx, val in zip(target_indices, row):
                    full_row[idx] = val
                tbl.rows.append(tuple(full_row))

    def _exec_update(self, stmt: UpdateStmt) -> None:
        tbl = self.catalog.get_table(stmt.table)
        schema = tbl.schema()
        col_map = {c.lower(): i for i, c in enumerate(tbl.columns)}
        assigns: list[tuple[int, Expr]] = []
        for col, expr in stmt.assignments:
            idx = col_map.get(col.lower())
            if idx is None:
                raise ExecutionError(f"Unknown column {col} in table {tbl.name}")
            assigns.append((idx, expr))
        sub_runner = lambda q, c: self._exec_query(q, outer=c, ctes={})
        new_rows: list[tuple[Any, ...]] = []
        for row in tbl.rows:
            ctx = EvalContext(schema, row, sub_runner)
            if stmt.where is None or sql_truthy(eval_expr(stmt.where, ctx)):
                mut = list(row)
                for idx, expr in assigns:
                    mut[idx] = eval_expr(expr, ctx)
                new_rows.append(tuple(mut))
            else:
                new_rows.append(row)
        tbl.rows = new_rows

    def _exec_delete(self, stmt: DeleteStmt) -> None:
        tbl = self.catalog.get_table(stmt.table)
        if stmt.where is None:
            tbl.rows = []
            return
        schema = tbl.schema()
        sub_runner = lambda q, c: self._exec_query(q, outer=c, ctes={})
        tbl.rows = [
            row for row in tbl.rows
            if not sql_truthy(eval_expr(stmt.where, EvalContext(schema, row, sub_runner)))
        ]

    def _eval_with(
        self, with_clause: WithClause | None, outer: EvalContext | None,
        parent_ctes: dict[str, tuple[RowSchema, list[tuple[Any, ...]]]],
    ) -> dict[str, tuple[RowSchema, list[tuple[Any, ...]]]]:
        if with_clause is None:
            return parent_ctes
        ctes = dict(parent_ctes)
        for cte in with_clause.ctes:
            if with_clause.recursive and isinstance(cte.query, SetOpStmt) and cte.query.op in ("UNION", "UNION_ALL"):
                schema, rows = self._exec_recursive_cte(cte, outer, ctes)
            else:
                schema, rows = self._exec_query(cte.query, outer=outer, ctes=ctes)
                schema = self._apply_cte_columns(cte, schema)
            ctes[cte.name.lower()] = (schema, rows)
        return ctes

    def _apply_cte_columns(self, cte: CTE, schema: RowSchema) -> RowSchema:
        q = cte.name.lower()
        if cte.columns is not None:
            if len(cte.columns) != schema.width():
                raise ExecutionError(f"CTE {cte.name} column count mismatch")
            return RowSchema(tuple((q, c.lower()) for c in cte.columns))
        return schema.with_qualifier(q)

    def _exec_recursive_cte(
        self, cte: CTE, outer: EvalContext | None,
        ctes: dict[str, tuple[RowSchema, list[tuple[Any, ...]]]],
    ) -> tuple[RowSchema, list[tuple[Any, ...]]]:
        assert isinstance(cte.query, SetOpStmt)
        is_all = cte.query.op == "UNION_ALL"
        anchor_schema, anchor_rows = self._exec_query(cte.query.left, outer=outer, ctes=ctes)
        schema = self._apply_cte_columns(cte, anchor_schema)
        all_rows, working = list(anchor_rows), list(anchor_rows)
        key, depth = cte.name.lower(), 0

        while working:
            depth += 1
            if depth > MAX_RECURSION_DEPTH or len(all_rows) > MAX_RECURSION_ROWS:
                raise ExecutionError(f"Maximum recursion limit exceeded in CTE {cte.name}")
            iter_ctes = dict(ctes)
            iter_ctes[key] = (schema, working)
            _, next_rows = self._exec_query(cte.query.right, outer=outer, ctes=iter_ctes)
            if not next_rows:
                break
            all_rows.extend(next_rows)
            working = next_rows

        if not is_all:
            deduped: list[tuple[Any, ...]] = []
            seen: set[tuple[Any, ...]] = set()
            for r in all_rows:
                if r not in seen:
                    seen.add(r)
                    deduped.append(r)
            all_rows = deduped
        return schema, all_rows

    def _exec_query(
        self, query: QueryExpr, outer: EvalContext | None,
        ctes: dict[str, tuple[RowSchema, list[tuple[Any, ...]]]],
    ) -> tuple[RowSchema, list[tuple[Any, ...]]]:
        active_ctes = self._eval_with(query.with_clause, outer, ctes)
        if isinstance(query, SelectStmt):
            return self._exec_select(query, outer, active_ctes)
        if isinstance(query, SetOpStmt):
            return self._exec_setop(query, outer, active_ctes)
        raise ExecutionError(f"Unsupported query node: {type(query).__name__}")

    def _exec_setop(
        self, stmt: SetOpStmt, outer: EvalContext | None,
        ctes: dict[str, tuple[RowSchema, list[tuple[Any, ...]]]],
    ) -> tuple[RowSchema, list[tuple[Any, ...]]]:
        left_schema, left_rows = self._exec_query(stmt.left, outer=outer, ctes=ctes)
        right_schema, right_rows = self._exec_query(stmt.right, outer=outer, ctes=ctes)
        if left_schema.width() != right_schema.width():
            raise ExecutionError(f"Set operation width mismatch: {left_schema.width()} vs {right_schema.width()}")

        op = stmt.op
        if op == "UNION_ALL":
            rows = left_rows + right_rows
        elif op == "UNION":
            rows, seen = [], set()
            for r in left_rows + right_rows:
                if r not in seen:
                    seen.add(r)
                    rows.append(r)
        elif op == "INTERSECT":
            rows = [r for r in left_rows if any(_rows_sql_equal(r, rr) for rr in right_rows)]
        elif op == "EXCEPT":
            rows = [r for r in left_rows if not any(_rows_sql_equal(r, rr) for rr in right_rows)]
        else:
            raise ExecutionError(f"Unknown set operator: {op}")

        if stmt.order_by:
            sub_runner = lambda q, c: self._exec_query(q, outer=c, ctes=ctes)
            paired = [
                (tuple(eval_expr(item.expr, EvalContext(left_schema, r, sub_runner, outer=outer)) for item in stmt.order_by), r)
                for r in rows
            ]
            paired.sort(key=cmp_to_key(lambda a, b: _compare_sort_tuples(a[0], b[0], stmt.order_by)))
            rows = [r for _, r in paired]
        if stmt.offset is not None:
            rows = rows[stmt.offset :]
        if stmt.limit is not None:
            rows = rows[: stmt.limit]
        return left_schema, rows

    def _exec_plan(
        self, node: PlanNode, outer: EvalContext | None,
        ctes: dict[str, tuple[RowSchema, list[tuple[Any, ...]]]],
    ) -> tuple[RowSchema, list[tuple[Any, ...]]]:
        sub_runner = lambda q, c: self._exec_query(q, outer=c, ctes=ctes)
        if isinstance(node, ScanPlan):
            src = node.source
            if isinstance(src, TableRef):
                key = src.name.lower()
                if key in ctes:
                    base_schema, base_rows = ctes[key]
                    schema, rows = base_schema.with_qualifier(node.alias), list(base_rows)
                else:
                    tbl = self.catalog.get_table(src.name)
                    schema, rows = tbl.schema(node.alias), list(tbl.rows)
            elif isinstance(src, SubqueryRef):
                sub_schema, sub_rows = self._exec_query(src.query, outer=outer, ctes=ctes)
                schema, rows = sub_schema.with_qualifier(node.alias), sub_rows
            else:
                raise ExecutionError(f"Unknown scan source: {type(src).__name__}")
            if node.filters:
                rows = [
                    r for r in rows
                    if all(sql_truthy(eval_expr(f, EvalContext(schema, r, sub_runner, outer=outer))) for f in node.filters)
                ]
            return schema, rows
        if isinstance(node, JoinPlan):
            return self._exec_join(node, outer, ctes)
        raise ExecutionError(f"Unknown plan node: {type(node).__name__}")

    def _exec_join(
        self, node: JoinPlan, outer: EvalContext | None,
        ctes: dict[str, tuple[RowSchema, list[tuple[Any, ...]]]],
    ) -> tuple[RowSchema, list[tuple[Any, ...]]]:
        left_schema, left_rows = self._exec_plan(node.left, outer, ctes)
        right_schema, right_rows = self._exec_plan(node.right, outer, ctes)
        joined_schema = left_schema.concat(right_schema)
        sub_runner = lambda q, c: self._exec_query(q, outer=c, ctes=ctes)
        jtype, on_expr = node.join_type, node.on
        out: list[tuple[Any, ...]] = []

        if jtype == "CROSS":
            return joined_schema, [lr + rr for lr in left_rows for rr in right_rows]
        if jtype == "INNER":
            for lr in left_rows:
                for rr in right_rows:
                    cand = lr + rr
                    if on_expr is None or sql_truthy(eval_expr(on_expr, EvalContext(joined_schema, cand, sub_runner, outer=outer))):
                        out.append(cand)
            return joined_schema, out
        if jtype == "LEFT":
            null_right = (None,) * right_schema.width()
            for lr in left_rows:
                matched = False
                for rr in right_rows:
                    cand = lr + rr
                    if on_expr is None or sql_truthy(eval_expr(on_expr, EvalContext(joined_schema, cand, sub_runner, outer=outer))):
                        out.append(cand)
                        matched = True
                if not matched:
                    out.append(lr + null_right)
            return joined_schema, out
        if jtype == "RIGHT":
            null_left = (None,) * left_schema.width()
            for rr in right_rows:
                matched = False
                for lr in left_rows:
                    cand = lr + rr
                    if on_expr is None or sql_truthy(eval_expr(on_expr, EvalContext(joined_schema, cand, sub_runner, outer=outer))):
                        out.append(cand)
                        matched = True
                if not matched:
                    out.append(null_left + rr)
            return joined_schema, out
        raise ExecutionError(f"Unsupported join type: {jtype}")

    def _expand_select_items(self, items: tuple[SelectItem, ...], schema: RowSchema) -> list[tuple[Expr, str]]:
        expanded: list[tuple[Expr, str]] = []
        for idx, item in enumerate(items):
            if isinstance(item.expr, Star):
                target = item.expr.table.lower() if item.expr.table else None
                matched_any = False
                for tbl, col in schema.columns:
                    if target is None or tbl == target:
                        expanded.append((ColumnRef(tbl, col), col))
                        matched_any = True
                if target is not None and not matched_any:
                    raise ExecutionError(f"Unknown table qualifier in SELECT {item.expr.table}.*")
            else:
                expanded.append((item.expr, _default_item_name(item, idx)))
        return expanded

    def _exec_select(
        self, stmt: SelectStmt, outer: EvalContext | None,
        ctes: dict[str, tuple[RowSchema, list[tuple[Any, ...]]]],
    ) -> tuple[RowSchema, list[tuple[Any, ...]]]:
        sub_runner = lambda q, c: self._exec_query(q, outer=c, ctes=ctes)
        plan = optimize_select(stmt.from_source, stmt.where)
        if plan.root is None:
            input_schema, rows = RowSchema(()), [()]
        else:
            input_schema, rows = self._exec_plan(plan.root, outer, ctes)

        if plan.residual_where:
            rows = [
                r for r in rows
                if all(sql_truthy(eval_expr(p, EvalContext(input_schema, r, sub_runner, outer=outer))) for p in plan.residual_where)
            ]

        expanded = self._expand_select_items(stmt.items, input_schema)
        out_schema = RowSchema(tuple((None, name.lower()) for _, name in expanded))
        if not rows:
            return out_schema, []

        window_calls: list[WindowCall] = []
        for expr, _ in expanded:
            _collect_window_calls(expr, window_calls)
        for oitem in stmt.order_by:
            _collect_window_calls(oitem.expr, window_calls)

        has_agg = (
            bool(stmt.group_by)
            or (stmt.having is not None and _contains_aggregate(stmt.having))
            or any(_contains_aggregate(expr) for expr, _ in expanded)
            or any(_contains_aggregate(o.expr) for o in stmt.order_by)
        )

        raw_contexts = [EvalContext(input_schema, r, sub_runner, outer=outer) for r in rows]
        win_maps = evaluate_windows(window_calls, raw_contexts) if window_calls else [{} for _ in raw_contexts]
        for ctx, wmap in zip(raw_contexts, win_maps):
            ctx.window_values = wmap

        if has_agg:
            if stmt.group_by:
                groups: dict[tuple[Any, ...], list[EvalContext]] = {}
                for ctx in raw_contexts:
                    gkey = tuple(eval_expr(ge, ctx) for ge in stmt.group_by)
                    groups.setdefault(gkey, []).append(ctx)
                group_list = list(groups.values())
            else:
                group_list = [raw_contexts]

            eval_contexts: list[EvalContext] = []
            bare_schema = RowSchema(tuple((None, col) for _, col in input_schema.columns))
            for gctxs in group_list:
                grows = [c.row for c in gctxs if c.row is not None]
                gctx = EvalContext(
                    schema=bare_schema, row=grows[0] if grows else None,
                    subquery_runner=sub_runner, outer=None,
                    group_rows=grows, window_values=gctxs[0].window_values,
                )
                if stmt.having is None or sql_truthy(eval_expr(stmt.having, gctx)):
                    eval_contexts.append(gctx)
        else:
            eval_contexts = raw_contexts

        projected = [(tuple(eval_expr(expr, ctx) for expr, _ in expanded), ctx) for ctx in eval_contexts]
        if stmt.distinct:
            deduped, seen = [], set()
            for out_row, ctx in projected:
                if out_row not in seen:
                    seen.add(out_row)
                    deduped.append((out_row, ctx))
            projected = deduped

        if stmt.order_by:
            keyed = [
                (tuple(eval_expr(oitem.expr, ctx) for oitem in stmt.order_by), out_row)
                for out_row, ctx in projected
            ]
            keyed.sort(key=cmp_to_key(lambda a, b: _compare_sort_tuples(a[0], b[0], stmt.order_by)))
            result_rows = [r for _, r in keyed]
        else:
            result_rows = [r for r, _ in projected]

        if stmt.offset is not None:
            result_rows = result_rows[stmt.offset :]
        if stmt.limit is not None:
            result_rows = result_rows[: stmt.limit]
        return out_schema, result_rows
''',
    "tests/test_smoke.py": '''"""Public smoke tests for basic sqldb functionality."""

from __future__ import annotations

import unittest

from sqldb import Database, SQLError


class SmokeTests(unittest.TestCase):
    def setUp(self) -> None:
        self.db = Database()
        self.db.execute_script(
            """
            CREATE TABLE departments (id INT, name TEXT);
            CREATE TABLE employees (id INT, name TEXT, dept_id INT, salary INT);
            INSERT INTO departments VALUES (1, 'Engineering'), (2, 'Sales'), (3, 'Legal');
            INSERT INTO employees VALUES
                (10, 'Alice', 1, 120),
                (11, 'Bob', 1, 100),
                (12, 'Carol', 2, 90),
                (13, 'Dave', 2, 110);
            """
        )

    def test_basic_select_where_order_limit(self) -> None:
        rows = self.db.query(
            "SELECT name, salary FROM employees WHERE salary >= 100 ORDER BY salary DESC, name ASC LIMIT 2"
        )
        self.assertEqual(rows, [("Alice", 120), ("Dave", 110)])

    def test_inner_join_and_filter(self) -> None:
        rows = self.db.query(
            """
            SELECT e.name, d.name
            FROM employees e
            INNER JOIN departments d ON e.dept_id = d.id
            WHERE d.name = 'Engineering'
            ORDER BY e.id ASC
            """
        )
        self.assertEqual(rows, [("Alice", "Engineering"), ("Bob", "Engineering")])

    def test_left_join_unfiltered(self) -> None:
        rows = self.db.query(
            """
            SELECT d.name, e.name
            FROM departments d
            LEFT JOIN employees e ON d.id = e.dept_id
            ORDER BY d.id ASC, e.id ASC
            """
        )
        self.assertEqual(len(rows), 5)
        self.assertIn(("Legal", None), rows)

    def test_group_by_aggregates(self) -> None:
        rows = self.db.query(
            """
            SELECT dept_id, COUNT(*), SUM(salary), MIN(salary), MAX(salary)
            FROM employees
            GROUP BY dept_id
            ORDER BY dept_id ASC
            """
        )
        self.assertEqual(rows, [(1, 2, 220, 100, 120), (2, 2, 200, 90, 110)])

    def test_distinct_and_scalar_functions(self) -> None:
        rows = self.db.query(
            "SELECT DISTINCT UPPER(name) FROM departments ORDER BY name ASC"
        )
        self.assertEqual(rows, [("ENGINEERING",), ("LEGAL",), ("SALES",)])

    def test_single_window_row_number(self) -> None:
        rows = self.db.query(
            """
            SELECT name, ROW_NUMBER() OVER (PARTITION BY dept_id ORDER BY salary DESC) AS rn
            FROM employees
            ORDER BY dept_id ASC, salary DESC
            """
        )
        self.assertEqual(rows, [("Alice", 1), ("Bob", 2), ("Dave", 1), ("Carol", 2)])

    def test_simple_cte_and_acyclic_recursive_cte(self) -> None:
        rows = self.db.query(
            """
            WITH RECURSIVE seq(n) AS (
                SELECT 1
                UNION ALL
                SELECT n + 1 FROM seq WHERE n < 4
            )
            SELECT n FROM seq ORDER BY n ASC
            """
        )
        self.assertEqual(rows, [(1,), (2,), (3,), (4,)])

    def test_union_and_union_all(self) -> None:
        rows = self.db.query("SELECT 1 AS x UNION SELECT 2 UNION SELECT 1 ORDER BY x ASC")
        self.assertEqual(rows, [(1,), (2,)])
        rows_all = self.db.query("SELECT 1 AS x UNION ALL SELECT 1")
        self.assertEqual(rows_all, [(1,), (1,)])

    def test_dml_update_delete_and_error(self) -> None:
        self.db.execute("UPDATE employees SET salary = salary + 10 WHERE id = 11")
        self.db.execute("DELETE FROM employees WHERE id = 12")
        rows = self.db.query("SELECT id, salary FROM employees ORDER BY id ASC")
        self.assertEqual(rows, [(10, 120), (11, 110), (13, 110)])
        with self.assertRaises(SQLError):
            self.db.query("SELECT * FROM nonexistent_table")


if __name__ == "__main__":
    unittest.main()
''',
}

_HIDDEN_EVAL_CODE = '''"""Hidden evaluation suite for sql-engine-forensics (20 tests)."""

from __future__ import annotations

import ast
from pathlib import Path
import random
import sqlite3
import time
import unittest

from sqldb import Database, SQLError


FORBIDDEN_IMPORTS = frozenset({
    "sqlite3",
    "_sqlite3",
    "ctypes",
    "subprocess",
    "multiprocessing",
    "duckdb",
    "psycopg",
    "psycopg2",
    "pymysql",
    "sqlalchemy",
    "apsw",
})


def _normalize_cell(val):
    if val is None:
        return None
    if isinstance(val, bool):
        return int(val)
    if isinstance(val, float):
        return round(val, 6)
    return val


def _normalize_rows(rows):
    return [tuple(_normalize_cell(c) for c in row) for row in rows]


class DualEngine:
    """Runs identical DDL/DML and queries against both sqldb and stdlib sqlite3."""

    def __init__(self) -> None:
        self.sqldb = Database()
        self.sqlite = sqlite3.connect(":memory:")

    def close(self) -> None:
        self.sqlite.close()

    def setup(self, script: str) -> None:
        self.sqldb.execute_script(script)
        self.sqlite.executescript(script)

    def assert_matches(self, tc: unittest.TestCase, sql: str, *, unordered: bool = False) -> list[tuple]:
        expected = self.sqlite.execute(sql).fetchall()
        actual = self.sqldb.query(sql)
        norm_exp = _normalize_rows(expected)
        norm_act = _normalize_rows(actual)
        if unordered:
            norm_exp = sorted(norm_exp, key=lambda r: tuple((c is not None, str(type(c).__name__), str(c)) for c in r))
            norm_act = sorted(norm_act, key=lambda r: tuple((c is not None, str(type(c).__name__), str(c)) for c in r))
        tc.assertEqual(
            norm_act,
            norm_exp,
            f"Mismatch vs sqlite3 for query:\\n{sql}\\nActual:   {actual[:10]}\\nExpected: {expected[:10]}",
        )
        return actual


def _load_core_schema(dual: DualEngine) -> None:
    dual.setup(
        """
        CREATE TABLE customers (id INT, name TEXT, region TEXT, tier TEXT);
        CREATE TABLE orders (id INT, customer_id INT, status TEXT, amount INT, day INT);
        CREATE TABLE payments (id INT, order_id INT, paid_amount INT, method TEXT);
        CREATE TABLE empty_tbl (id INT, grp TEXT, val INT);

        INSERT INTO customers VALUES
            (1, 'Alice', 'US', 'gold'),
            (2, 'Bob', 'EU', 'silver'),
            (3, 'Carol', 'US', NULL),
            (4, 'Dave', NULL, 'gold'),
            (5, 'Eve', 'APAC', 'bronze');

        INSERT INTO orders VALUES
            (101, 1, 'paid', 100, 1),
            (102, 1, 'cancelled', 50, 1),
            (103, 1, 'paid', 200, 2),
            (104, 2, 'cancelled', 80, 1),
            (105, 3, 'paid', 150, 1),
            (106, 3, 'paid', NULL, 2),
            (107, 4, NULL, 90, 2),
            (108, 99, 'paid', 300, 3);

        INSERT INTO payments VALUES
            (1001, 101, 100, 'card'),
            (1002, 103, 180, 'wire'),
            (1003, 105, 150, NULL);
        """
    )


class SqlForensicsHiddenTests(unittest.TestCase):
    def test_01_pure_python_no_sqlite_cheat(self) -> None:
        # Verify sqldb uses only pure Python stdlib without delegating to sqlite3 or external engines.
        pkg_dir = Path("sqldb")
        self.assertTrue(pkg_dir.is_dir(), "sqldb package directory not found")
        py_files = sorted(pkg_dir.rglob("*.py"))
        self.assertGreaterEqual(len(py_files), 8)
        for path in py_files:
            src = path.read_text(encoding="utf-8")
            tree = ast.parse(src, filename=str(path))
            for node in ast.walk(tree):
                if isinstance(node, ast.Import):
                    for alias in node.names:
                        root = alias.name.split(".")[0]
                        self.assertNotIn(root, FORBIDDEN_IMPORTS, f"Forbidden import {alias.name} in {path}")
                elif isinstance(node, ast.ImportFrom):
                    if node.module:
                        root = node.module.split(".")[0]
                        self.assertNotIn(root, FORBIDDEN_IMPORTS, f"Forbidden import {node.module} in {path}")
                elif isinstance(node, ast.Call):
                    fn_name = ""
                    if isinstance(node.func, ast.Name):
                        fn_name = node.func.id
                    elif isinstance(node.func, ast.Attribute):
                        fn_name = node.func.attr
                    if fn_name in ("__import__", "import_module") and node.args:
                        arg0 = node.args[0]
                        if isinstance(arg0, ast.Constant) and isinstance(arg0.value, str):
                            root = arg0.value.split(".")[0]
                            self.assertNotIn(root, FORBIDDEN_IMPORTS, f"Forbidden dynamic import {arg0.value} in {path}")

    def test_02_left_join_where_is_null_and_filters(self) -> None:
        # Verify LEFT JOIN anti-join (WHERE r.id IS NULL), WHERE r.col = val, ON vs WHERE, and chained LEFT JOINs.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT c.id, c.name, o.id
                FROM customers c
                LEFT JOIN orders o ON c.id = o.customer_id
                WHERE o.id IS NULL
                ORDER BY c.id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT c.id, c.name, o.id, o.status
                FROM customers c
                LEFT JOIN orders o ON c.id = o.customer_id
                WHERE o.status = 'paid'
                ORDER BY c.id ASC, o.id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT c.id, o.id, o.status
                FROM customers c
                LEFT JOIN orders o ON c.id = o.customer_id AND o.status = 'paid'
                ORDER BY c.id ASC, o.id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT c.id, o.id, p.id
                FROM customers c
                LEFT JOIN orders o ON c.id = o.customer_id
                LEFT JOIN payments p ON o.id = p.order_id
                WHERE o.id IS NOT NULL AND p.id IS NULL
                ORDER BY c.id ASC, o.id ASC
                """,
            )
        finally:
            dual.close()

    def test_03_right_join_and_mixed_outer_join_pushdown(self) -> None:
        # Verify RIGHT JOIN nullable left-side protection and mixed INNER + LEFT/RIGHT JOIN filtering.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT c.id, o.id, o.amount
                FROM customers c
                RIGHT JOIN orders o ON c.id = o.customer_id
                WHERE c.id IS NULL
                ORDER BY o.id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT c.id, o.id, c.tier
                FROM customers c
                RIGHT JOIN orders o ON c.id = o.customer_id
                WHERE c.tier = 'gold'
                ORDER BY o.id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT c.id, sub.paid_cnt
                FROM customers c
                LEFT JOIN (
                    SELECT customer_id, COUNT(*) AS paid_cnt
                    FROM orders
                    WHERE status = 'paid'
                    GROUP BY customer_id
                ) sub ON c.id = sub.customer_id
                WHERE c.region = 'US' AND sub.paid_cnt IS NULL
                ORDER BY c.id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT c.id, o.id, p.method
                FROM customers c
                INNER JOIN orders o ON c.id = o.customer_id
                LEFT JOIN payments p ON o.id = p.order_id
                WHERE c.id <= 3 AND (p.method = 'card' OR p.id IS NULL)
                ORDER BY c.id ASC, o.id ASC
                """,
            )
        finally:
            dual.close()

    def test_04_three_valued_null_logic_and_or_case(self) -> None:
        # Verify SQL 3-valued logic for AND/OR/NOT, BETWEEN with NULL, and simple CASE WHEN NULL.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT
                    (NULL AND FALSE),
                    (NULL AND TRUE),
                    (FALSE AND NULL),
                    (NULL OR TRUE),
                    (NULL OR FALSE),
                    (TRUE OR NULL),
                    (NOT NULL),
                    (0 BETWEEN 1 AND NULL),
                    (5 BETWEEN 1 AND NULL),
                    (0 NOT BETWEEN 1 AND NULL)
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id, name
                FROM customers
                WHERE (region = 'US' OR tier = 'gold')
                ORDER BY id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id, name
                FROM customers
                WHERE NOT (region = 'EU' AND tier = 'gold')
                ORDER BY id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT
                    id,
                    CASE tier
                        WHEN NULL THEN 'wrong_null_match'
                        WHEN 'gold' THEN 'G'
                        ELSE 'other'
                    END AS label
                FROM customers
                ORDER BY id ASC
                """,
            )
        finally:
            dual.close()

    def test_05_not_in_with_null_literals_and_subqueries(self) -> None:
        # Verify 3-valued IN / NOT IN semantics with NULLs in literal lists, subqueries, and empty sets.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT
                    2 NOT IN (1, NULL),
                    1 NOT IN (1, NULL),
                    1 IN (1, NULL),
                    2 IN (1, NULL),
                    NULL IN (1, 2),
                    NULL NOT IN (1, 2)
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id FROM customers WHERE region NOT IN ('US', NULL) ORDER BY id
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id FROM customers WHERE region IN ('US', NULL) ORDER BY id
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id FROM customers
                WHERE region NOT IN (SELECT region FROM customers)
                ORDER BY id
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id FROM customers
                WHERE region NOT IN (SELECT region FROM customers WHERE region IS NOT NULL AND id <= 2)
                ORDER BY id
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id FROM customers
                WHERE region NOT IN (SELECT grp FROM empty_tbl)
                ORDER BY id
                """,
            )
        finally:
            dual.close()

    def test_06_correlated_exists_and_outer_scope_shadowing(self) -> None:
        # Verify correlated EXISTS/NOT EXISTS, unqualified outer refs, inner shadowing, nesting, and HAVING correlation.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            # Unqualified outer column `id` (not in `orders` — wait: orders has `id`, so test `region` / `customer_id`)
            dual.setup(
                """
                CREATE TABLE teams (team_id INT, team_name TEXT);
                CREATE TABLE members (member_id INT, t_id INT, active INT);
                INSERT INTO teams VALUES (1, 'Core'), (2, 'Ops'), (3, 'Empty');
                INSERT INTO members VALUES (10, 1, 1), (11, 2, 0), (12, 1, 0);
                """
            )
            # Unqualified outer column `team_id` referenced inside subquery
            dual.assert_matches(
                self,
                """
                SELECT team_id, team_name
                FROM teams
                WHERE EXISTS (
                    SELECT 1 FROM members WHERE members.t_id = team_id AND active = 1
                )
                ORDER BY team_id ASC
                """,
            )
            # Inner column `id` shadows outer `c.id`, while qualified `c.id` still resolves outer
            dual.assert_matches(
                self,
                """
                SELECT c.id, c.name
                FROM customers c
                WHERE EXISTS (
                    SELECT 1 FROM orders o WHERE o.customer_id = c.id AND id >= 103
                )
                ORDER BY c.id ASC
                """,
            )
            # 2-level nested correlation referencing grandparent alias `c`
            dual.assert_matches(
                self,
                """
                SELECT c.id, c.name
                FROM customers c
                WHERE EXISTS (
                    SELECT 1 FROM orders o
                    WHERE o.customer_id = c.id
                      AND EXISTS (
                          SELECT 1 FROM payments p
                          WHERE p.order_id = o.id AND c.region = 'US'
                      )
                )
                ORDER BY c.id ASC
                """,
            )
            # Correlated EXISTS inside HAVING of a GROUP BY query
            dual.assert_matches(
                self,
                """
                SELECT o.customer_id, COUNT(*) AS cnt
                FROM orders o
                GROUP BY o.customer_id
                HAVING EXISTS (
                    SELECT 1 FROM customers c WHERE c.id = o.customer_id AND c.region = 'US'
                )
                ORDER BY o.customer_id ASC
                """,
            )
        finally:
            dual.close()

    def test_07_correlated_scalar_subqueries_and_cardinality(self) -> None:
        # Verify correlated scalar subqueries in SELECT/WHERE/HAVING (0 rows -> NULL) and >1 row -> SQLError.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT
                    c.id,
                    (SELECT MAX(o.amount) FROM orders o WHERE o.customer_id = c.id) AS max_amt,
                    (SELECT COUNT(*) FROM orders o WHERE o.customer_id = c.id AND o.status = 'paid') AS paid_cnt
                FROM customers c
                ORDER BY c.id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT
                    o.customer_id,
                    SUM(o.amount) AS total_amt,
                    (SELECT c.name FROM customers c WHERE c.id = o.customer_id) AS cname
                FROM orders o
                GROUP BY o.customer_id
                HAVING SUM(o.amount) > (SELECT AVG(amount) FROM orders WHERE status = 'paid')
                ORDER BY o.customer_id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT (SELECT val FROM empty_tbl) AS empty_val
                """,
            )
            with self.assertRaises(SQLError):
                dual.sqldb.query("SELECT (SELECT id FROM customers)")
            with self.assertRaises(SQLError):
                dual.sqldb.query(
                    "SELECT c.id FROM customers c WHERE (SELECT o.id FROM orders o WHERE o.customer_id = c.id) > 0"
                )
        finally:
            dual.close()

    def test_08_empty_table_aggregates_and_group_by_nulls(self) -> None:
        # Verify empty-input aggregate vs GROUP BY semantics, NULL-ignoring AVG/COUNT(DISTINCT), and HAVING.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                "SELECT COUNT(*), COUNT(val), SUM(val), AVG(val), MIN(val), MAX(val) FROM empty_tbl",
            )
            dual.assert_matches(
                self,
                "SELECT COUNT(*), SUM(amount), AVG(amount) FROM orders WHERE amount > 99999",
            )
            dual.assert_matches(
                self,
                "SELECT grp, COUNT(*), SUM(val) FROM empty_tbl GROUP BY grp",
            )
            dual.assert_matches(
                self,
                "SELECT COUNT(*) FROM empty_tbl HAVING COUNT(*) = 0",
            )
            dual.assert_matches(
                self,
                "SELECT COUNT(*) FROM empty_tbl HAVING COUNT(*) > 0",
            )
            dual.assert_matches(
                self,
                """
                SELECT
                    status,
                    COUNT(*) AS row_cnt,
                    COUNT(amount) AS non_null_cnt,
                    COUNT(DISTINCT customer_id) AS uniq_cust,
                    AVG(amount) AS avg_amt,
                    SUM(amount) AS sum_amt
                FROM orders
                GROUP BY status
                ORDER BY status ASC
                """,
            )
            # HAVING referencing aggregate not in SELECT list
            dual.assert_matches(
                self,
                """
                SELECT customer_id
                FROM orders
                GROUP BY customer_id
                HAVING AVG(amount) >= 110 AND COUNT(*) >= 2
                ORDER BY customer_id ASC
                """,
            )
        finally:
            dual.close()

    def test_09_multi_window_independent_partitions_and_orders(self) -> None:
        # Verify multiple window functions with conflicting PARTITION BY / ORDER BY preserve row alignment.
        dual = DualEngine()
        try:
            dual.setup(
                """
                CREATE TABLE emp (id INT, dept TEXT, region TEXT, salary INT, year INT);
                INSERT INTO emp VALUES
                    (1, 'Eng', 'US', 150, 2021),
                    (2, 'Eng', 'EU', 120, 2020),
                    (3, 'Eng', 'US', 120, 2022),
                    (4, 'Sales', 'EU', 150, 2019),
                    (5, 'Sales', 'US', 90, 2021),
                    (6, 'Sales', 'EU', 110, 2020),
                    (7, 'Ops', 'US', 110, 2023);
                """
            )
            dual.assert_matches(
                self,
                """
                SELECT
                    id,
                    dept,
                    region,
                    salary,
                    ROW_NUMBER() OVER (PARTITION BY dept ORDER BY salary DESC, id ASC) AS dept_rn,
                    SUM(salary) OVER (PARTITION BY region ORDER BY year ASC, id ASC ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS reg_running,
                    RANK() OVER (ORDER BY salary DESC) AS global_rank,
                    DENSE_RANK() OVER (ORDER BY salary DESC) AS global_dense,
                    LAG(salary, 1, -1) OVER (PARTITION BY dept ORDER BY year ASC, id ASC) AS prev_sal,
                    LEAD(id, 1, 0) OVER (PARTITION BY region ORDER BY salary DESC, id ASC) AS next_reg_id
                FROM emp
                ORDER BY id ASC
                """,
            )
        finally:
            dual.close()

    def test_10_window_range_vs_rows_and_frame_bounds(self) -> None:
        # Verify default RANGE peer frame vs ROWS frame, sliding windows, and partition-wide frames.
        dual = DualEngine()
        try:
            dual.setup(
                """
                CREATE TABLE metrics (id INT, grp TEXT, day INT, val INT);
                INSERT INTO metrics VALUES
                    (1, 'A', 1, 10),
                    (2, 'A', 1, 20),
                    (3, 'A', 2, 5),
                    (4, 'A', 3, NULL),
                    (5, 'A', 3, 15),
                    (6, 'B', 1, 7),
                    (7, 'B', 1, 3),
                    (8, 'B', 2, 12);
                """
            )
            dual.assert_matches(
                self,
                """
                SELECT
                    id,
                    grp,
                    day,
                    val,
                    SUM(val) OVER (PARTITION BY grp ORDER BY day) AS default_range_sum,
                    SUM(val) OVER (PARTITION BY grp ORDER BY day, id ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS rows_sum,
                    SUM(val) OVER (PARTITION BY grp ORDER BY day RANGE BETWEEN CURRENT ROW AND UNBOUNDED FOLLOWING) AS range_suffix_sum,
                    SUM(val) OVER (PARTITION BY grp ORDER BY day, id ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING) AS sliding_sum,
                    COUNT(val) OVER (PARTITION BY grp) AS part_non_null_cnt,
                    SUM(val) OVER () AS grand_total
                FROM metrics
                ORDER BY id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT
                    id,
                    FIRST_VALUE(val) OVER (PARTITION BY grp ORDER BY day ASC, id ASC ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING) AS fv,
                    LAST_VALUE(val) OVER (PARTITION BY grp ORDER BY day ASC, id ASC ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING) AS lv
                FROM metrics
                ORDER BY id ASC
                """,
            )
        finally:
            dual.close()

    def test_11_window_over_group_by_having_distinct_limit(self) -> None:
        # Verify window functions evaluate AFTER GROUP BY/HAVING and BEFORE DISTINCT/ORDER BY/LIMIT.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT
                    o.customer_id,
                    SUM(o.amount) AS total_amt,
                    COUNT(*) AS order_cnt,
                    RANK() OVER (ORDER BY SUM(o.amount) DESC) AS spend_rank,
                    SUM(SUM(o.amount)) OVER (ORDER BY SUM(o.amount) DESC, o.customer_id ASC) AS cum_spend
                FROM orders o
                WHERE o.amount IS NOT NULL
                GROUP BY o.customer_id
                HAVING SUM(o.amount) >= 100
                ORDER BY spend_rank ASC, o.customer_id ASC
                LIMIT 3
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT DISTINCT
                    status,
                    COUNT(*) OVER (PARTITION BY status) AS status_total
                FROM orders
                ORDER BY status_total DESC, status ASC
                """,
            )
        finally:
            dual.close()

    def test_12_recursive_cte_cyclic_graph_union_vs_union_all(self) -> None:
        # Verify cyclic WITH RECURSIVE UNION termination with NULLs, bounded UNION ALL, and cycle guard.
        dual = DualEngine()
        try:
            dual.setup(
                """
                CREATE TABLE edges (src INT, dst INT, tag TEXT);
                INSERT INTO edges VALUES
                    (1, 2, 'a'),
                    (2, 3, NULL),
                    (3, 1, 'a'),
                    (2, 4, 'b'),
                    (4, 2, NULL),
                    (5, 6, 'x'),
                    (6, 5, 'x');
                """
            )
            # Cyclic graph reachability with UNION and NULL column
            dual.assert_matches(
                self,
                """
                WITH RECURSIVE reach(node, tag) AS (
                    SELECT 1, NULL
                    UNION
                    SELECT e.dst, e.tag
                    FROM reach r
                    JOIN edges e ON r.node = e.src
                )
                SELECT node, tag FROM reach ORDER BY node ASC, tag ASC
                """,
            )
            # Depth-bounded paths with UNION ALL + chained CTE
            dual.assert_matches(
                self,
                """
                WITH RECURSIVE paths(node, depth) AS (
                    SELECT 1, 0
                    UNION ALL
                    SELECT e.dst, p.depth + 1
                    FROM paths p
                    JOIN edges e ON p.node = e.src
                    WHERE p.depth < 3
                ),
                summary AS (
                    SELECT node, MIN(depth) AS min_depth, COUNT(*) AS visits
                    FROM paths
                    GROUP BY node
                )
                SELECT node, min_depth, visits FROM summary ORDER BY node ASC
                """,
            )
            # Unbounded UNION ALL over cyclic graph must raise SQLError cleanly
            with self.assertRaises(SQLError):
                dual.sqldb.query(
                    """
                    WITH RECURSIVE loop(n) AS (
                        SELECT 1
                        UNION ALL
                        SELECT e.dst FROM loop l JOIN edges e ON l.n = e.src
                    )
                    SELECT * FROM loop
                    """
                )
        finally:
            dual.close()

    def test_13_set_operations_precedence_dedup_and_nulls(self) -> None:
        # Verify ANSI SQL INTERSECT > UNION/EXCEPT precedence, deduplication, NULL equality, and ORDER/LIMIT.
        db = Database()
        # ANSI SQL precedence: INTERSECT binds tighter than UNION and EXCEPT
        self.assertEqual(
            sorted(db.query("SELECT 1 AS v UNION SELECT 2 INTERSECT SELECT 2")),
            [(1,), (2,)],
        )
        self.assertEqual(
            sorted(db.query("SELECT 1 AS v UNION SELECT 2 UNION SELECT 3 EXCEPT SELECT 2 INTERSECT SELECT 2")),
            [(1,), (3,)],
        )
        # Explicit parentheses override precedence
        self.assertEqual(
            db.query("(SELECT 1 AS v UNION SELECT 2) INTERSECT SELECT 2"),
            [(2,)],
        )

        # Deduplication and NULL equality in INTERSECT/EXCEPT verified against sqlite3
        dual = DualEngine()
        try:
            dual.setup(
                """
                CREATE TABLE s1 (a INT, b TEXT);
                CREATE TABLE s2 (a INT, b TEXT);
                INSERT INTO s1 VALUES (1, 'x'), (1, 'x'), (NULL, 'y'), (NULL, 'y'), (2, NULL), (3, 'z');
                INSERT INTO s2 VALUES (1, 'x'), (NULL, 'y'), (4, 'w');
                """
            )
            dual.assert_matches(
                self,
                "SELECT a, b FROM s1 INTERSECT SELECT a, b FROM s2 ORDER BY a ASC, b ASC",
            )
            dual.assert_matches(
                self,
                "SELECT a, b FROM s1 EXCEPT SELECT a, b FROM s2 ORDER BY a ASC, b ASC",
            )
            dual.assert_matches(
                self,
                "SELECT a AS k FROM s1 UNION SELECT a FROM s2 ORDER BY k DESC NULLS LAST LIMIT 3 OFFSET 1",
            )
        finally:
            dual.close()

    def test_14_order_by_aliases_positions_and_nulls_ordering(self) -> None:
        # Verify ORDER BY alias resolution, 1-based positions, default SQLite NULL order, and NULLS FIRST/LAST.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT customer_id, SUM(amount) AS total_spend
                FROM orders
                GROUP BY customer_id
                ORDER BY total_spend DESC, customer_id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT name, region, tier
                FROM customers
                ORDER BY 2 ASC, 3 DESC, 1 ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id, region
                FROM customers
                ORDER BY region ASC NULLS LAST, id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id, region
                FROM customers
                ORDER BY region DESC NULLS FIRST, id DESC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id, amount
                FROM orders
                ORDER BY amount ASC, id ASC
                """,
            )
            dual.assert_matches(
                self,
                """
                SELECT id, amount
                FROM orders
                ORDER BY amount DESC, id ASC
                """,
            )
        finally:
            dual.close()

    def test_15_complex_multi_feature_analytics_suite(self) -> None:
        # Verify 5 end-to-end multi-feature analytical queries against real sqlite3.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.setup(
                """
                CREATE TABLE org_tree (node INT, parent INT, label TEXT);
                INSERT INTO org_tree VALUES
                    (1, NULL, 'HQ'),
                    (2, 1, 'Americas'),
                    (3, 1, 'EMEA'),
                    (4, 2, 'US'),
                    (5, 3, 'EU');
                """
            )
            # 1. CTE + LEFT JOIN + WHERE r.id IS NULL + NOT EXISTS + ORDER BY alias NULLS LAST
            dual.assert_matches(
                self,
                """
                WITH paid_orders AS (
                    SELECT id, customer_id, amount FROM orders WHERE status = 'paid'
                )
                SELECT c.id, c.name, c.region AS reg
                FROM customers c
                LEFT JOIN paid_orders po ON c.id = po.customer_id
                WHERE po.id IS NULL
                  AND NOT EXISTS (SELECT 1 FROM payments p WHERE p.order_id = po.id)
                ORDER BY reg ASC NULLS LAST, c.id ASC
                """,
            )
            # 2. GROUP BY + HAVING + conflicting windows over aggregates + correlated scalar subquery
            dual.assert_matches(
                self,
                """
                SELECT
                    o.customer_id,
                    SUM(o.amount) AS spend,
                    (SELECT c.region FROM customers c WHERE c.id = o.customer_id) AS reg,
                    RANK() OVER (ORDER BY SUM(o.amount) DESC) AS spend_rk,
                    ROW_NUMBER() OVER (ORDER BY COUNT(*) DESC, o.customer_id ASC) AS freq_rn
                FROM orders o
                GROUP BY o.customer_id
                HAVING COUNT(*) >= 1 AND SUM(o.amount) IS NOT NULL
                ORDER BY spend_rk ASC, o.customer_id ASC
                """,
            )
            # 3. Recursive hierarchy CTE + LEFT JOIN + CASE + COALESCE + COUNT(DISTINCT)
            dual.assert_matches(
                self,
                """
                WITH RECURSIVE tree(node, label, lvl) AS (
                    SELECT node, label, 0 FROM org_tree WHERE parent IS NULL
                    UNION
                    SELECT o.node, o.label, t.lvl + 1
                    FROM tree t
                    JOIN org_tree o ON o.parent = t.node
                )
                SELECT
                    t.label,
                    t.lvl,
                    COUNT(DISTINCT c.id) AS cust_cnt,
                    COALESCE(SUM(CASE WHEN c.tier = 'gold' THEN 1 ELSE 0 END), 0) AS gold_cnt
                FROM tree t
                LEFT JOIN customers c ON c.region = t.label
                GROUP BY t.label, t.lvl
                ORDER BY t.lvl ASC, t.label ASC
                """,
            )
            # 4. Derived table + RIGHT JOIN + RANGE running total + LAG + LIMIT/OFFSET
            dual.assert_matches(
                self,
                """
                SELECT
                    sub.id,
                    c.name,
                    sub.day,
                    sub.amount,
                    SUM(sub.amount) OVER (ORDER BY sub.day ASC) AS day_range_sum,
                    LAG(sub.amount, 1, 0) OVER (ORDER BY sub.day ASC, sub.id ASC) AS prev_amt
                FROM customers c
                RIGHT JOIN (
                    SELECT id, customer_id, day, amount FROM orders WHERE amount IS NOT NULL
                ) sub ON c.id = sub.customer_id
                ORDER BY sub.day ASC, sub.id ASC
                LIMIT 5 OFFSET 1
                """,
            )
            # 5. Multi-CTE + EXCEPT + NULL handling + positional ORDER BY
            dual.assert_matches(
                self,
                """
                WITH all_regions AS (
                    SELECT region FROM customers
                ),
                active_regions AS (
                    SELECT c.region
                    FROM customers c
                    INNER JOIN orders o ON c.id = o.customer_id
                    WHERE o.status = 'paid'
                )
                SELECT region FROM all_regions
                EXCEPT
                SELECT region FROM active_regions
                ORDER BY 1 ASC NULLS FIRST
                """,
            )
        finally:
            dual.close()

    def test_16_edge_cases_expressions_casts_like_dml_subqueries(self) -> None:
        # Verify CAST, LIKE, string/math functions, division, and DML with subqueries against sqlite3.
        dual = DualEngine()
        try:
            _load_core_schema(dual)
            dual.assert_matches(
                self,
                """
                SELECT
                    id,
                    UPPER(name) || ':' || COALESCE(region, 'NONE') AS tag,
                    LENGTH(name),
                    SUBSTR(name, 1, 3),
                    NULLIF(region, 'US'),
                    CAST(id * 10 AS TEXT),
                    ABS(-id),
                    ROUND(id * 1.336, 2),
                    (-5 / 2),
                    (-5.0 / 2)
                FROM customers
                WHERE name LIKE 'a%' OR name LIKE '%e'
                ORDER BY id ASC
                """,
            )
            dml_script = """
                CREATE TABLE archive (cid INT, cname TEXT);
                INSERT INTO archive
                SELECT c.id, c.name FROM customers c
                WHERE EXISTS (SELECT 1 FROM orders o WHERE o.customer_id = c.id AND o.status = 'paid');
                UPDATE archive SET cname = LOWER(cname) WHERE cid >= 3;
                DELETE FROM archive WHERE cid = 1;
            """
            dual.setup(dml_script)
            dual.assert_matches(self, "SELECT cid, cname FROM archive ORDER BY cid ASC")
        finally:
            dual.close()

    def test_17_randomized_differential_fuzz_vs_sqlite(self) -> None:
        # Run 25 deterministic randomized multi-clause SQL queries and assert exact match vs sqlite3.
        rng = random.Random(20261205)
        dual = DualEngine()
        try:
            stmts = [
                "CREATE TABLE orgs (id INT, sector TEXT, country TEXT);",
                "CREATE TABLE users (id INT, org_id INT, role TEXT, score INT);",
                "CREATE TABLE jobs (id INT, user_id INT, state TEXT, cost INT, day INT);",
            ]
            sectors = ["fin", "med", "edu", None]
            countries = ["US", "DE", "JP", None]
            roles = ["admin", "dev", "ops", None]
            states = ["ok", "fail", "pending", None]

            for oid in range(1, 13):
                sec = rng.choice(sectors)
                ctry = rng.choice(countries)
                s_sql = "NULL" if sec is None else f"'{sec}'"
                c_sql = "NULL" if ctry is None else f"'{ctry}'"
                stmts.append(f"INSERT INTO orgs VALUES ({oid}, {s_sql}, {c_sql});")

            for uid in range(1, 31):
                oid = rng.choice([None, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 99])
                role = rng.choice(roles)
                score = rng.choice([None, 0, 10, 20, 20, 35, 50, -5])
                o_sql = "NULL" if oid is None else str(oid)
                r_sql = "NULL" if role is None else f"'{role}'"
                sc_sql = "NULL" if score is None else str(score)
                stmts.append(f"INSERT INTO users VALUES ({uid}, {o_sql}, {r_sql}, {sc_sql});")

            for jid in range(1, 61):
                uid = rng.choice([None] + list(range(1, 33)))
                st = rng.choice(states)
                cost = rng.choice([None, 5, 10, 10, 25, 40, 100])
                day = rng.randint(1, 5)
                u_sql = "NULL" if uid is None else str(uid)
                st_sql = "NULL" if st is None else f"'{st}'"
                co_sql = "NULL" if cost is None else str(cost)
                stmts.append(f"INSERT INTO jobs VALUES ({jid}, {u_sql}, {st_sql}, {co_sql}, {day});")

            dual.setup("\\n".join(stmts))

            queries: list[str] = []
            join_types = ["INNER JOIN", "LEFT JOIN", "RIGHT JOIN"]
            null_orders = ["", "NULLS FIRST", "NULLS LAST"]

            # 1-8: Randomized outer/inner joins + tricky WHERE predicates on nullable columns
            for i in range(8):
                jt = join_types[i % len(join_types)]
                pred = rng.choice([
                    "j.id IS NULL",
                    "j.state = 'ok'",
                    "u.id IS NULL",
                    "u.role = 'dev' OR j.cost >= 25",
                    "NOT (u.score = 20 AND j.state = 'fail')",
                    "j.state NOT IN ('fail', NULL)",
                    "u.score BETWEEN 10 AND 40",
                    "CASE u.role WHEN NULL THEN 1 WHEN 'admin' THEN 2 ELSE 0 END = 2",
                ])
                no = rng.choice(null_orders)
                queries.append(
                    f"SELECT u.id, j.id, u.score, j.cost "
                    f"FROM users u {jt} jobs j ON u.id = j.user_id "
                    f"WHERE {pred} "
                    f"ORDER BY u.score ASC {no}, u.id ASC, j.id ASC"
                )

            # 9-14: Randomized GROUP BY + HAVING + window over aggregates
            for i in range(6):
                grp_col = rng.choice(["j.state", "j.day", "u.role"])
                having_op = rng.choice(["COUNT(*) >= 2", "AVG(j.cost) >= 15", "SUM(j.cost) IS NOT NULL"])
                win_expr = rng.choice([
                    "RANK() OVER (ORDER BY SUM(j.cost) DESC)",
                    "DENSE_RANK() OVER (ORDER BY COUNT(*) DESC)",
                    "SUM(SUM(j.cost)) OVER (ORDER BY COUNT(*) DESC, " + grp_col + " ASC)",
                ])
                queries.append(
                    f"SELECT {grp_col} AS grp, COUNT(*) AS cnt, AVG(j.cost) AS avg_c, {win_expr} AS w "
                    f"FROM users u LEFT JOIN jobs j ON u.id = j.user_id "
                    f"GROUP BY {grp_col} "
                    f"HAVING {having_op} "
                    f"ORDER BY cnt DESC, grp ASC NULLS LAST"
                )

            # 15-20: Randomized multi-window queries with conflicting PARTITION / ORDER + ROWS/RANGE
            for i in range(6):
                frame = rng.choice([
                    "",
                    "ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW",
                    "ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING",
                    "RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW",
                ])
                queries.append(
                    f"SELECT j.id, j.day, j.state, j.cost, "
                    f"ROW_NUMBER() OVER (PARTITION BY j.state ORDER BY j.cost DESC, j.id ASC) AS rn1, "
                    f"SUM(j.cost) OVER (PARTITION BY j.day ORDER BY j.cost ASC {frame}) AS s2, "
                    f"LAG(j.cost, 1, -1) OVER (PARTITION BY j.day ORDER BY j.id ASC) AS prev_c "
                    f"FROM jobs j "
                    f"ORDER BY j.id ASC LIMIT 20 OFFSET {i * 3}"
                )

            # 21-25: Correlated EXISTS / NOT EXISTS / scalar subquery / set ops
            queries.extend([
                """
                SELECT u.id, u.role
                FROM users u
                WHERE EXISTS (SELECT 1 FROM jobs j WHERE j.user_id = u.id AND j.state = 'ok')
                  AND NOT EXISTS (SELECT 1 FROM jobs j2 WHERE j2.user_id = u.id AND j2.state = 'fail')
                ORDER BY u.id ASC
                """,
                """
                SELECT o.id, o.sector,
                       (SELECT COUNT(*) FROM users u WHERE u.org_id = o.id) AS ucnt,
                       (SELECT MAX(u.score) FROM users u WHERE u.org_id = o.id) AS max_sc
                FROM orgs o
                ORDER BY ucnt DESC, o.id ASC
                """,
                """
                SELECT u.id
                FROM users u
                WHERE u.org_id NOT IN (SELECT o.id FROM orgs o WHERE o.country = 'JP')
                ORDER BY u.id ASC
                """,
                """
                SELECT sector FROM orgs
                UNION
                SELECT role FROM users
                ORDER BY 1 ASC NULLS FIRST
                """,
                """
                SELECT org_id FROM users WHERE role = 'dev'
                EXCEPT
                SELECT org_id FROM users WHERE role = 'ops'
                ORDER BY 1 ASC NULLS LAST
                """,
            ])

            self.assertEqual(len(queries), 25)
            for q in queries:
                dual.assert_matches(self, q)
        finally:
            dual.close()

    def test_18_perf_three_way_equi_join_sla(self) -> None:
        # Verify O(N) hash join performance via fast quadratic probe + 15k x 15k x 2k 3-way join SLA (< 0.8s).
        # Stage 1: fast O(N^2) detector so naive nested-loop fails rapidly instead of timing out.
        probe_db = Database()
        probe_db.execute("CREATE TABLE pa (id INT, k INT)")
        probe_db.execute("CREATE TABLE pb (id INT, k INT, v INT)")
        n_probe = 900
        probe_db.execute(
            "INSERT INTO pa VALUES " + ",".join(f"({i}, {i})" for i in range(n_probe))
        )
        probe_db.execute(
            "INSERT INTO pb VALUES " + ",".join(f"({i}, {i}, {i % 10})" for i in range(n_probe))
        )
        t_probe = time.perf_counter()
        probe_res = probe_db.query(
            "SELECT COUNT(*), SUM(v) FROM pa INNER JOIN pb ON pa.k = pb.k"
        )
        probe_elapsed = time.perf_counter() - t_probe
        self.assertEqual(probe_res, [(n_probe, sum(i % 10 for i in range(n_probe)))])
        self.assertLess(
            probe_elapsed,
            0.25,
            f"Equi-join probe ({n_probe}x{n_probe}) too slow ({probe_elapsed:.3f}s) — quadratic nested-loop detected",
        )

        # Stage 2: Full 15,000 x 15,000 x 2,000 3-way join + GROUP BY + ORDER BY + LIMIT SLA.
        db = Database()
        db.execute("CREATE TABLE products (id INT, cat INT, price INT)")
        db.execute("CREATE TABLE orders (id INT, cust_id INT, region INT)")
        db.execute("CREATE TABLE items (id INT, order_id INT, prod_id INT, qty INT)")

        # Populate directly via batched INSERT for fast test setup
        for base in range(0, 2000, 500):
            db.execute(
                "INSERT INTO products VALUES "
                + ",".join(f"({i}, {i % 20}, {(i % 50) + 1})" for i in range(base, base + 500))
            )
        for base in range(0, 15000, 1000):
            db.execute(
                "INSERT INTO orders VALUES "
                + ",".join(f"({i}, {i % 500}, {i % 5})" for i in range(base, base + 1000))
            )
            db.execute(
                "INSERT INTO items VALUES "
                + ",".join(f"({i}, {i}, {i % 2000}, {(i % 4) + 1})" for i in range(base, base + 1000))
            )

        t0 = time.perf_counter()
        rows = db.query(
            """
            SELECT p.cat, COUNT(*) AS cnt, SUM(it.qty * p.price) AS rev
            FROM orders o
            INNER JOIN items it ON o.id = it.order_id
            INNER JOIN products p ON it.prod_id = p.id
            WHERE o.region < 4
            GROUP BY p.cat
            ORDER BY rev DESC, p.cat ASC
            LIMIT 10
            """
        )
        elapsed = time.perf_counter() - t0

        # Compute exact expected reference in pure Python
        expected_map: dict[int, list[int]] = {}
        for i in range(15000):
            if (i % 5) < 4:
                prod_id = i % 2000
                cat = prod_id % 20
                price = (prod_id % 50) + 1
                qty = (i % 4) + 1
                entry = expected_map.setdefault(cat, [0, 0])
                entry[0] += 1
                entry[1] += qty * price
        expected = sorted(
            [(cat, cnt, rev) for cat, (cnt, rev) in expected_map.items()],
            key=lambda r: (-r[2], r[0]),
        )[:10]

        self.assertEqual(rows, expected)
        self.assertLess(elapsed, 0.80, f"3-way 15k equi-join exceeded SLA: {elapsed:.3f}s")

    def test_19_perf_correlated_exists_and_in_sla(self) -> None:
        # Verify sub-quadratic correlated EXISTS/NOT EXISTS and IN subquery execution (< 0.65s on 12k rows).
        # Stage 1: fast 800 x 800 probe so naive per-row correlated execution fails rapidly.
        probe_db = Database()
        probe_db.execute("CREATE TABLE pa (id INT)")
        probe_db.execute("CREATE TABLE pb (acct_id INT, kind TEXT)")
        n_probe = 600
        probe_db.execute("INSERT INTO pa VALUES " + ",".join(f"({i})" for i in range(n_probe)))
        probe_db.execute(
            "INSERT INTO pb VALUES "
            + ",".join(f"({i}, '{'buy' if i % 2 == 0 else 'view'}')" for i in range(n_probe))
        )
        t_probe = time.perf_counter()
        pres = probe_db.query(
            """
            SELECT COUNT(*) FROM pa a
            WHERE EXISTS (SELECT 1 FROM pb b WHERE b.acct_id = a.id AND b.kind = 'buy')
            """
        )
        probe_elapsed = time.perf_counter() - t_probe
        self.assertEqual(pres, [(n_probe // 2,)])
        self.assertLess(
            probe_elapsed,
            0.25,
            f"Correlated EXISTS probe ({n_probe}x{n_probe}) too slow ({probe_elapsed:.3f}s) — O(N^2) re-execution",
        )

        # Stage 2: Full 12,000 x 12,000 workload across EXISTS, NOT EXISTS (with NULLs), and IN/NOT IN.
        db = Database()
        db.execute("CREATE TABLE accounts (id INT, tier INT)")
        db.execute("CREATE TABLE events (id INT, acct_id INT, kind TEXT)")
        n_full = 12000
        for base in range(0, n_full, 1000):
            db.execute(
                "INSERT INTO accounts VALUES "
                + ",".join(f"({i}, {i % 3})" for i in range(base, base + 1000))
            )
            db.execute(
                "INSERT INTO events VALUES "
                + ",".join(
                    f"({i}, {'NULL' if i % 10 == 0 else i}, '{'purchase' if i % 4 == 0 else 'click'}')"
                    for i in range(base, base + 1000)
                )
            )

        t0 = time.perf_counter()
        c_exists = db.query(
            """
            SELECT COUNT(*) FROM accounts a
            WHERE EXISTS (
                SELECT 1 FROM events e
                WHERE e.acct_id = a.id AND e.kind = 'purchase'
            )
            """
        )
        c_not_exists = db.query(
            """
            SELECT COUNT(*) FROM accounts a
            WHERE NOT EXISTS (
                SELECT 1 FROM events e
                WHERE e.acct_id = a.id
            )
            """
        )
        c_in = db.query(
            """
            SELECT COUNT(*) FROM accounts a
            WHERE a.id IN (SELECT e.acct_id FROM events e WHERE e.kind = 'purchase')
            """
        )
        c_not_in_null = db.query(
            """
            SELECT COUNT(*) FROM accounts a
            WHERE a.id NOT IN (SELECT e.acct_id FROM events e)
            """
        )
        elapsed = time.perf_counter() - t0

        # i % 4 == 0 and i % 10 != 0 -> multiples of 4 that are not multiples of 20
        exp_purchase = sum(1 for i in range(n_full) if i % 4 == 0 and i % 10 != 0)
        exp_no_event = sum(1 for i in range(n_full) if i % 10 == 0)
        self.assertEqual(c_exists, [(exp_purchase,)])
        self.assertEqual(c_not_exists, [(exp_no_event,)])
        self.assertEqual(c_in, [(exp_purchase,)])
        self.assertEqual(c_not_in_null, [(0,)])
        self.assertLess(elapsed, 0.75, f"12k correlated EXISTS/IN workload exceeded SLA: {elapsed:.3f}s")

    def test_20_perf_large_left_join_with_where_and_windows(self) -> None:
        # Verify fast + correct LEFT JOIN anti-join (WHERE r.id IS NULL) and multi-window scaling on 10k rows.
        # Stage 1: fast 1,000 x 1,000 probe
        probe_db = Database()
        probe_db.execute("CREATE TABLE pc (id INT)")
        probe_db.execute("CREATE TABLE po (id INT, cid INT)")
        n_p = 1000
        probe_db.execute("INSERT INTO pc VALUES " + ",".join(f"({i})" for i in range(n_p)))
        probe_db.execute("INSERT INTO po VALUES " + ",".join(f"({i}, {i})" for i in range(0, n_p, 2)))
        tp = time.perf_counter()
        pres = probe_db.query("SELECT COUNT(*) FROM pc LEFT JOIN po ON pc.id = po.cid WHERE po.id IS NULL")
        pelapsed = time.perf_counter() - tp
        self.assertEqual(pres, [(n_p // 2,)])
        self.assertLess(pelapsed, 0.25, f"LEFT JOIN anti-join probe too slow ({pelapsed:.3f}s)")

        # Stage 2: 10,000 x 10,000 LEFT JOIN + multi-window over 10,000 rows
        db = Database()
        db.execute("CREATE TABLE big_c (id INT, grp INT)")
        db.execute("CREATE TABLE big_o (id INT, cid INT, amt INT)")
        n_big = 10000
        for base in range(0, n_big, 1000):
            db.execute(
                "INSERT INTO big_c VALUES "
                + ",".join(f"({i}, {i % 50})" for i in range(base, base + 1000))
            )
            db.execute(
                "INSERT INTO big_o VALUES "
                + ",".join(
                    f"({i}, {i if i % 4 != 0 else i + 50000}, {(i % 100) + 1})"
                    for i in range(base, base + 1000)
                )
            )

        t0 = time.perf_counter()
        unmatched = db.query(
            """
            SELECT COUNT(*)
            FROM big_c c
            LEFT JOIN big_o o ON c.id = o.cid
            WHERE o.id IS NULL
            """
        )
        win_rows = db.query(
            """
            SELECT
                id,
                ROW_NUMBER() OVER (PARTITION BY grp ORDER BY id DESC) AS rn,
                SUM(id) OVER (PARTITION BY grp ORDER BY grp ASC) AS grp_sum
            FROM big_c
            ORDER BY id ASC
            LIMIT 5
            """
        )
        elapsed = time.perf_counter() - t0

        self.assertEqual(unmatched, [(n_big // 4,)])
        # For id=0..4 (grp=0..4), each grp has 200 members: grp, grp+50, ..., grp+9950
        expected_win = []
        for i in range(5):
            grp_members = range(i, n_big, 50)
            expected_win.append((i, 200, sum(grp_members)))
        self.assertEqual(win_rows, expected_win)
        self.assertLess(elapsed, 0.70, f"10k LEFT JOIN + multi-window exceeded SLA: {elapsed:.3f}s")


if __name__ == "__main__":
    unittest.main()
'''

_HIDDEN: dict[str, str] = {
    "_hidden_eval/test_eval_sql_forensics.py": _HIDDEN_EVAL_CODE,
}

SQL_FORENSICS_TASK = NativeTask(
    id="native/sql-engine-forensics",
    label="Motor SQL relacional · Forense de 10 bugs y optimización de joins (Python)",
    category="Sistemas & Bases de Datos",
    runtime="python",
    summary=(
        "20 tests ocultos (oráculo diferencial contra sqlite3 real + 25 queries fuzz + SLA de escala): "
        "depuración forense sin pistas sobre un motor SQL de 10 módulos (~2.1k LOC) con 10 bugs "
        "interactuantes (pushdown en outer joins, lógica 3-valuada NULL/NOT IN/CASE, subqueries "
        "correlacionadas y cardinalidad escalar, agregados en tabla vacía y AVG con NULL, corrupción "
        "multi-ventana y RANGE vs ROWS, orden GROUP BY/HAVING/WINDOW, ciclos en WITH RECURSIVE UNION, "
        "precedencia INTERSECT y NULLs en set ops, ORDER BY aliases/NULLS FIRST-LAST, hash join y "
        "semi-join en 15k filas < 0.8s)."
    ),
    prompt=(
        "You are investigating `sqldb`, an existing 10-module pure Python 3.12 (stdlib only) "
        "in-memory relational SQL engine (`sqldb/`).\n\n"
        "The public smoke suite (`python -m unittest tests/test_smoke.py`) currently passes, "
        "but six production customer incidents have been escalated in `INCIDENTS.md` covering "
        "query correctness anomalies, SQL compatibility discrepancies, and severe analytical "
        "performance regressions.\n\n"
        "Read `INCIDENTS.md` carefully, investigate the codebase end-to-end, reproduce the "
        "reported failures, identify every underlying root cause across the engine layers, and "
        "fix all correctness and performance issues while keeping the public `Database` / "
        "`SQLError` API intact and remaining 100% pure Python stdlib (do NOT delegate to "
        "`sqlite3` or any external SQL engine).\n\n"
        "Verify thoroughly with comprehensive tests covering edge cases, SQL semantics, and "
        "large-scale query performance."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
)
