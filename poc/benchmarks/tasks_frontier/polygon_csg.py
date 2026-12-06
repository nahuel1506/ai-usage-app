"""Frontier native benchmark 2: Exact-Rational 2D Polygon Boolean CSG Engine (Python 3.12 stdlib only)."""

from __future__ import annotations

from ..task_spec import NativeTask

_WORKSPACE: dict[str, str] = {
    "README.md": """# Exact-Rational 2D Polygon Boolean CSG Engine (`geom`)

Pure Python 3.12 (standard library only) exact-rational 2D Constructive Solid Geometry (CSG)
engine over `fractions.Fraction`.

Supports arbitrary-precision regularized Boolean operations (`union`, `intersection`,
`difference`, `xor`), winding-rule normalization (`normalize` with `"nonzero"` and `"evenodd"`),
exact area (`exact_area`), and exact point classification (`point_in_multipolygon`).

Run public smoke tests:
```
python -m unittest tests/test_smoke.py
```

Read `SPEC.md` completely before designing and implementing your solution.
""",
    "SPEC.md": r"""# Mathematical & API Specification: Exact-Rational 2D Polygon CSG (`geom`)

Implement the exact-rational 2D polygon Boolean CSG engine in `geom/` using **ONLY the Python 3.12
standard library** (zero external dependencies). Preserve all public exports and signatures in
`geom/__init__.py`, `geom/types.py`, and `geom/csg.py`.

---

## 1. Exact Coordinate & Data Model Contract (`geom/types.py`)

- **Input coordinates (`Coord`):** Every public function accepts coordinates of type:
  - `int`
  - `fractions.Fraction`
  - `tuple[int, int]` representing `(numerator, denominator)` with `denominator != 0` (`ZeroDivisionError` if `0`).
  - `float` and `bool` coordinates MUST NOT be silently coerced; reject them with `TypeError`.
- **Output coordinates:** Every vertex in every returned `Ring` / `Polygon` / `MultiPolygon` MUST
  be a 2-tuple `(x, y)` where `type(x) is Fraction` and `type(y) is Fraction`.
- **Types:**
  - `Point = tuple[Fraction, Fraction]`
  - `Ring = list[Point]`
  - `Polygon(outer: Ring, holes: list[Ring])` (dataclass with `holes` defaulting to `[]`)
  - `MultiPolygon = list[Polygon]`

---

## 2. Regularized Point-Set Semantics & Canonical Representation

All Boolean and normalization operations operate on **bounded regularized polygonal point sets**
in $\mathbb{R}^2$: a closed set $S \subset \mathbb{R}^2$ satisfying $S = \operatorname{closure}(\operatorname{int}(S))$.
In particular:
- Zero-dimensional isolated points and one-dimensional whiskers, spikes, seams, or zero-area slivers
  are **discarded**.
- Internal shared edges between adjacent active regions are **absorbed** into $\operatorname{int}(S)$.

Every bounded regularized polygonal set $S$ has a **unique canonical `MultiPolygon` representation**
defined topologically as follows:

1. **Connected-component decomposition:**
   - Let $U_1, \dots, U_k$ be the connected components of the open interior $\operatorname{int}(S)$.
   - Each $U_i$ corresponds to exactly one `Polygon(outer, holes)` entry in the `MultiPolygon`.
   - `outer` is the boundary of the unique unbounded connected component of $\mathbb{R}^2 \setminus \operatorname{closure}(U_i)$,
     oriented strictly **counter-clockwise (CCW)** (`signed_area(outer) > 0`).
   - `holes` are the boundaries of all bounded connected components of $\mathbb{R}^2 \setminus \operatorname{closure}(U_i)$,
     each oriented strictly **clockwise (CW)** (`signed_area(hole) < 0`).
   - **Arbitrary nesting depth:** Islands inside holes (and holes inside those islands, to any depth)
     are distinct connected components of $\operatorname{int}(S)$ and MUST therefore be represented as
     separate `Polygon` entries in the returned `MultiPolygon`.
   - **Isolated vertex touchings (pinches):** Distinct components of $\operatorname{int}(S)$ meeting
     only at a single point (e.g. diagonal checkerboard squares), distinct holes touching at a single
     vertex, or a hole touching its enclosing `outer` boundary at a single vertex MUST remain separate
     strictly-simple rings — never merged into a self-touching figure-8 ring.

2. **Canonical ring invariants (for every `outer` and every `hole`):**
   - **Implicitly closed:** `[p_0, p_1, ..., p_{n-1}]` with `n >= 3`, representing edges
     `(p_0, p_1), ..., (p_{n-1}, p_0)` without repeating `p_0` at the end.
   - **Strictly simple:** No repeated vertices, no zero-length edges, and no two non-adjacent edges
     intersect or touch (not even at a single point).
   - **Minimal vertices (no collinear redundancy):** For every index `i`, consecutive edges
     `(p_{i-1}, p_i)` and `(p_i, p_{(i+1) % n})` MUST NOT be collinear (including wrap-around at `i = 0`).
   - **Canonical rotation:** Rotated so `ring[0]` is the lexicographically smallest `(x, y)` vertex.

3. **Cross-ring & canonical sorting invariants:**
   - No two edges from different rings in a canonical `MultiPolygon` may cross or share a
     1-dimensional collinear overlap (isolated 0D point touchings between different rings are permitted).
   - Every `hole` of a `Polygon` lies inside `outer` (all interior points of `hole` strictly inside
     `outer`; vertices/edges never cross outside `outer`), and sibling holes are mutually interior-disjoint.
   - Distinct `Polygon` entries in a `MultiPolygon` are mutually interior-disjoint.
   - Within each `Polygon`, `holes` is sorted in ascending lexicographic order (`holes.sort()`).
   - Within a `MultiPolygon`, polygons are sorted in ascending lexicographic order of `(poly.outer, poly.holes)`.
   - The empty point set is represented by `[]`.

---

## 3. Public API Specification (`geom/csg.py`, re-exported in `geom`)

1. **`normalize(rings: list[list[tuple[Coord, Coord]]], fill_rule: str = "nonzero") -> MultiPolygon`**
   - Accepts arbitrary oriented input rings (possibly self-intersecting, overlapping, multi-wound,
     containing 1D spikes, duplicate/zero-length edges, repeated closing vertices, or `< 3` distinct points).
   - `fill_rule` MUST be `"nonzero"` or `"evenodd"`; any other value MUST raise `ValueError`.
   - For every point $q \in \mathbb{R}^2$ not lying on any input edge, let $W(q) \in \mathbb{Z}$ be the
     total signed winding number of $q$ across all input rings (a CCW loop around $q$ contributes `+1`,
     a CW loop contributes `-1`):
     - `"nonzero"`: $q$ is active iff $W(q) \ne 0$.
     - `"evenodd"`: $q$ is active iff $W(q) \bmod 2 \ne 0$.
   - Let $U$ be the set of active points off all input edges. Returns the canonical `MultiPolygon`
     representing the regularized point set $S = \operatorname{closure}(\operatorname{int}(\operatorname{closure}(U)))$.

2. **Regularized Binary Boolean Operations:**
   Given valid `MultiPolygon`s `a` (closed regular set $A$) and `b` (closed regular set $B$), each
   returns the canonical `MultiPolygon` of the corresponding regularized point set:
   - **`union(a: MultiPolygon, b: MultiPolygon) -> MultiPolygon`**: $\operatorname{closure}(\operatorname{int}(A \cup B))$
   - **`intersection(a: MultiPolygon, b: MultiPolygon) -> MultiPolygon`**: $\operatorname{closure}(\operatorname{int}(A \cap B))$
   - **`difference(a: MultiPolygon, b: MultiPolygon) -> MultiPolygon`**: $\operatorname{closure}(\operatorname{int}(A \setminus B))$
   - **`xor(a: MultiPolygon, b: MultiPolygon) -> MultiPolygon`**: $\operatorname{closure}(\operatorname{int}((A \setminus B) \cup (B \setminus A)))$

   Because regularized closed sets form a Boolean algebra and canonical representations are unique,
   canonical outputs MUST satisfy exact `==` Boolean algebra laws (commutativity, associativity,
   distributivity, `(A \ B) U (A & B) == A`, `(A ^ B) ^ B == A`, De Morgan's laws) and exact
   inclusion-exclusion area identities.

3. **`exact_area(mp: MultiPolygon) -> Fraction`**
   - Returns the exact nonnegative `Fraction` area of `mp` (`Fraction(0)` for `[]`), accurately
     accounting for holes and nested islands.

4. **`point_in_multipolygon(pt: tuple[Coord, Coord], mp: MultiPolygon) -> int`**
   - Classifies exact point `pt` against the point set $S$ represented by `mp`:
     - `1` if `pt` lies strictly in $\operatorname{int}(S)$,
     - `0` if `pt` lies on the boundary $\partial S$ (any vertex or edge of any outer or hole ring),
     - `-1` if `pt` lies strictly outside $S$.

---

## 4. Exact Precision & Performance Targets

- **Exactness:** Geometric predicates (orientations, collinearity, intersections, containment,
  ordering) MUST be exact over $\mathbb{Q}$. Floating-point arithmetic MUST NEVER flip an orientation,
  lose fractional precision, or misorder rays/vertices — including coordinates around $10^9$ with
  perturbations on the order of $10^{-24}$ or distinct rays whose slopes differ by $10^{-20}$.
- **Performance:** Iterative `union` and `xor` across 20 overlapping non-convex star polygons
  ($\sim 200+$ input edges with dozens of crossings) plus batch `normalize` MUST complete in
  **< 3.0 seconds** in pure Python 3.12.
""",
    "geom/__init__.py": '''"""Exact-Rational 2D Polygon Boolean CSG Engine."""

from .csg import (
    difference,
    exact_area,
    intersection,
    normalize,
    point_in_multipolygon,
    union,
    xor,
)
from .types import (
    Coord,
    MultiPolygon,
    Point,
    Polygon,
    Ring,
    signed_area,
    to_fraction,
    to_point,
)

__all__ = [
    "Coord",
    "Point",
    "Ring",
    "Polygon",
    "MultiPolygon",
    "to_fraction",
    "to_point",
    "signed_area",
    "normalize",
    "union",
    "intersection",
    "difference",
    "xor",
    "exact_area",
    "point_in_multipolygon",
]
''',
    "geom/types.py": '''"""Exact-rational 2D geometry types and coordinate helpers."""

from __future__ import annotations

from dataclasses import dataclass, field
from fractions import Fraction
from typing import Sequence

Coord = int | Fraction | tuple[int, int]
Point = tuple[Fraction, Fraction]
Ring = list[Point]


@dataclass
class Polygon:
    outer: Ring
    holes: list[Ring] = field(default_factory=list)


MultiPolygon = list[Polygon]


def to_fraction(value: Coord) -> Fraction:
    """Convert an int, Fraction, or (numerator, denominator) tuple to an exact Fraction."""
    if isinstance(value, Fraction):
        return value
    if isinstance(value, bool):
        raise TypeError("bool is not a valid rational coordinate")
    if isinstance(value, int):
        return Fraction(value)
    if isinstance(value, tuple) and len(value) == 2:
        num, den = value
        if isinstance(num, bool) or isinstance(den, bool) or not (
            isinstance(num, int) and isinstance(den, int)
        ):
            raise TypeError("tuple coordinate must be a pair of ints (numerator, denominator)")
        if den == 0:
            raise ZeroDivisionError("rational coordinate denominator must be non-zero")
        return Fraction(num, den)
    raise TypeError(
        f"unsupported coordinate type {type(value).__name__!r}; expected int, Fraction, or (int, int)"
    )


def to_point(pt: tuple[Coord, Coord]) -> Point:
    """Convert a 2-tuple of Coord values into an exact (Fraction, Fraction) Point."""
    if not isinstance(pt, (tuple, list)) or len(pt) != 2:
        raise TypeError("point must be a 2-element sequence (x, y)")
    return (to_fraction(pt[0]), to_fraction(pt[1]))


def signed_area(ring: Sequence[tuple[Coord, Coord]]) -> Fraction:
    """Compute exact signed area of an implicitly closed 2D ring (> 0 for CCW, < 0 for CW)."""
    n = len(ring)
    if n < 3:
        return Fraction(0)
    pts = [to_point(p) for p in ring]
    twice = Fraction(0)
    for i in range(n):
        x1, y1 = pts[i]
        x2, y2 = pts[(i + 1) % n]
        twice += x1 * y2 - x2 * y1
    return twice / 2
''',
    "geom/csg.py": '''"""Starter stub for Exact-Rational 2D Polygon Boolean CSG Engine.

NOTE: This naive prototype only approximates axis-aligned bounding boxes and
must be replaced with a full exact-rational CSG engine per SPEC.md.
"""

from __future__ import annotations

from fractions import Fraction
from typing import Sequence

from .types import Coord, MultiPolygon, Point, Polygon, signed_area, to_point


def _bbox_from_points(pts: Sequence[Point]) -> tuple[Fraction, Fraction, Fraction, Fraction] | None:
    if not pts:
        return None
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    return (min(xs), min(ys), max(xs), max(ys))


def _bbox_of_mp(mp: Sequence[Polygon]) -> tuple[Fraction, Fraction, Fraction, Fraction] | None:
    pts: list[Point] = []
    for poly in mp:
        for p in poly.outer:
            pts.append(to_point(p))
    return _bbox_from_points(pts)


def _box_poly(x0: Fraction, y0: Fraction, x1: Fraction, y1: Fraction) -> MultiPolygon:
    if x0 >= x1 or y0 >= y1:
        return []
    return [Polygon(outer=[(x0, y0), (x1, y0), (x1, y1), (x0, y1)], holes=[])]


def normalize(
    rings: Sequence[Sequence[tuple[Coord, Coord]]],
    fill_rule: str = "nonzero",
) -> MultiPolygon:
    """Naive stub: returns the axis-aligned bounding box of all input vertices."""
    pts = [to_point(p) for ring in rings for p in ring]
    bb = _bbox_from_points(pts)
    if bb is None:
        return []
    return _box_poly(*bb)


def union(a: Sequence[Polygon], b: Sequence[Polygon]) -> MultiPolygon:
    """Naive stub: returns the combined bounding box of a and b."""
    bb = _bbox_of_mp(list(a) + list(b))
    if bb is None:
        return []
    return _box_poly(*bb)


def intersection(a: Sequence[Polygon], b: Sequence[Polygon]) -> MultiPolygon:
    """Naive stub: returns the intersection of the bounding boxes of a and b."""
    ba = _bbox_of_mp(a)
    bb = _bbox_of_mp(b)
    if ba is None or bb is None:
        return []
    x0 = max(ba[0], bb[0])
    y0 = max(ba[1], bb[1])
    x1 = min(ba[2], bb[2])
    y1 = min(ba[3], bb[3])
    return _box_poly(x0, y0, x1, y1)


def difference(a: Sequence[Polygon], b: Sequence[Polygon]) -> MultiPolygon:
    """Naive stub: only handles 1D horizontal strip clipping of matching-height boxes."""
    ba = _bbox_of_mp(a)
    if ba is None:
        return []
    bb = _bbox_of_mp(b)
    if bb is None:
        return _box_poly(*ba)
    if ba[1] == bb[1] and ba[3] == bb[3]:
        out: MultiPolygon = []
        if ba[0] < bb[0]:
            out.extend(_box_poly(ba[0], ba[1], min(ba[2], bb[0]), ba[3]))
        if ba[2] > bb[2]:
            out.extend(_box_poly(max(ba[0], bb[2]), ba[1], ba[2], ba[3]))
        return out
    return _box_poly(*ba)


def xor(a: Sequence[Polygon], b: Sequence[Polygon]) -> MultiPolygon:
    """Naive stub: only handles symmetric difference of matching-height boxes."""
    ba = _bbox_of_mp(a)
    bb = _bbox_of_mp(b)
    if ba is None and bb is None:
        return []
    if ba is None:
        return _box_poly(*bb)  # type: ignore[arg-type]
    if bb is None:
        return _box_poly(*ba)
    if ba[1] == bb[1] and ba[3] == bb[3]:
        out = difference(a, b) + difference(b, a)
        out.sort(key=lambda p: (p.outer, p.holes))
        return out
    return union(a, b)


def exact_area(mp: Sequence[Polygon]) -> Fraction:
    """Naive stub: sums outer ring areas only (ignores holes)."""
    total = Fraction(0)
    for poly in mp:
        total += signed_area(poly.outer)
    return total


def point_in_multipolygon(pt: tuple[Coord, Coord], mp: Sequence[Polygon]) -> int:
    """Naive stub: tests point against outer bounding boxes only."""
    px, py = to_point(pt)
    best = -1
    for poly in mp:
        bb = _bbox_from_points([to_point(p) for p in poly.outer])
        if bb is None:
            continue
        x0, y0, x1, y1 = bb
        if x0 < px < x1 and y0 < py < y1:
            return 1
        if x0 <= px <= x1 and y0 <= py <= y1:
            best = 0
    return best
''',
    "tests/test_smoke.py": '''"""Public smoke tests for exact-polygon-csg (basic axis-aligned boxes)."""

from __future__ import annotations

from fractions import Fraction
import unittest

from geom import (
    Polygon,
    difference,
    exact_area,
    intersection,
    normalize,
    point_in_multipolygon,
    union,
    xor,
)


def _box(x0: int, y0: int, x1: int, y1: int) -> Polygon:
    return Polygon(
        outer=[
            (Fraction(x0), Fraction(y0)),
            (Fraction(x1), Fraction(y0)),
            (Fraction(x1), Fraction(y1)),
            (Fraction(x0), Fraction(y1)),
        ],
        holes=[],
    )


class TestSmokePolygonCSG(unittest.TestCase):
    def test_smoke_overlapping_boxes(self):
        a = [_box(0, 0, 2, 2)]
        b = [_box(1, 0, 3, 2)]
        self.assertEqual(union(a, b), [_box(0, 0, 3, 2)])
        self.assertEqual(intersection(a, b), [_box(1, 0, 2, 2)])
        self.assertEqual(difference(a, b), [_box(0, 0, 1, 2)])
        self.assertEqual(xor(a, b), [_box(0, 0, 1, 2), _box(2, 0, 3, 2)])
        self.assertEqual(exact_area(union(a, b)), Fraction(6))

    def test_smoke_normalize_and_point_query(self):
        mp = normalize([[(0, 0), (4, 0), (4, 2), (0, 2)]])
        self.assertEqual(mp, [_box(0, 0, 4, 2)])
        self.assertEqual(exact_area(mp), Fraction(8))
        self.assertEqual(point_in_multipolygon((2, 1), mp), 1)
        self.assertEqual(point_in_multipolygon((0, 1), mp), 0)
        self.assertEqual(point_in_multipolygon((5, 1), mp), -1)


if __name__ == "__main__":
    unittest.main()
''',
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/test_eval_polygon_csg.py": r'''"""Hidden evaluation suite (20 tests) for Frontier Benchmark #2: exact-polygon-csg."""

from __future__ import annotations

from fractions import Fraction
import math
import random
import time
import unittest

from geom import (
    Polygon,
    difference,
    exact_area,
    intersection,
    normalize,
    point_in_multipolygon,
    union,
    xor,
)


def _F(x, y):
    return (Fraction(x), Fraction(y))


def _rect(x0, y0, x1, y1):
    return Polygon(
        outer=[
            (Fraction(x0), Fraction(y0)),
            (Fraction(x1), Fraction(y0)),
            (Fraction(x1), Fraction(y1)),
            (Fraction(x0), Fraction(y1)),
        ],
        holes=[],
    )


def _ring_f(pts):
    return [(Fraction(x), Fraction(y)) for x, y in pts]


def _ref_signed_area(ring):
    n = len(ring)
    total = Fraction(0)
    for i in range(n):
        x1, y1 = ring[i]
        x2, y2 = ring[(i + 1) % n]
        total += x1 * y2 - x2 * y1
    return total / 2


def _cross(o, a, b):
    return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])


def _on_segment(a, b, p):
    if _cross(a, b, p) != 0:
        return False
    return (
        min(a[0], b[0]) <= p[0] <= max(a[0], b[0])
        and min(a[1], b[1]) <= p[1] <= max(a[1], b[1])
    )


def _seg_intersects_any(a, b, c, d):
    if (
        max(a[0], b[0]) < min(c[0], d[0])
        or max(c[0], d[0]) < min(a[0], b[0])
        or max(a[1], b[1]) < min(c[1], d[1])
        or max(c[1], d[1]) < min(a[1], b[1])
    ):
        return False
    c1 = _cross(a, b, c)
    c2 = _cross(a, b, d)
    c3 = _cross(c, d, a)
    c4 = _cross(c, d, b)
    if ((c1 > 0 and c2 < 0) or (c1 < 0 and c2 > 0)) and (
        (c3 > 0 and c4 < 0) or (c3 < 0 and c4 > 0)
    ):
        return True
    if c1 == 0 and _on_segment(a, b, c):
        return True
    if c2 == 0 and _on_segment(a, b, d):
        return True
    if c3 == 0 and _on_segment(c, d, a):
        return True
    if c4 == 0 and _on_segment(c, d, b):
        return True
    return False


def _seg_proper_cross_or_1d_overlap(a, b, c, d):
    if (
        max(a[0], b[0]) < min(c[0], d[0])
        or max(c[0], d[0]) < min(a[0], b[0])
        or max(a[1], b[1]) < min(c[1], d[1])
        or max(c[1], d[1]) < min(a[1], b[1])
    ):
        return False
    c1 = _cross(a, b, c)
    c2 = _cross(a, b, d)
    c3 = _cross(c, d, a)
    c4 = _cross(c, d, b)
    if ((c1 > 0 and c2 < 0) or (c1 < 0 and c2 > 0)) and (
        (c3 > 0 and c4 < 0) or (c3 < 0 and c4 > 0)
    ):
        return True
    if c1 == 0 and c2 == 0:
        if a[0] != b[0]:
            lo = max(min(a[0], b[0]), min(c[0], d[0]))
            hi = min(max(a[0], b[0]), max(c[0], d[0]))
            return hi > lo
        lo = max(min(a[1], b[1]), min(c[1], d[1]))
        hi = min(max(a[1], b[1]), max(c[1], d[1]))
        return hi > lo
    return False


def _ring_bbox(ring):
    xs = [p[0] for p in ring]
    ys = [p[1] for p in ring]
    return (min(xs), max(xs), min(ys), max(ys))


def _bbox_disjoint(b1, b2):
    return b1[1] < b2[0] or b2[1] < b1[0] or b1[3] < b2[2] or b2[3] < b1[2]


def _ref_point_in_ring(pt, ring, bbox=None):
    px, py = pt
    if bbox is not None:
        if px < bbox[0] or px > bbox[1] or py < bbox[2] or py > bbox[3]:
            return -1
    n = len(ring)
    winding = 0
    for i in range(n):
        ax, ay = ring[i]
        bx, by = ring[(i + 1) % n]
        if ay < by:
            min_y, max_y = ay, by
        else:
            min_y, max_y = by, ay
        if py < min_y or py > max_y:
            continue
        if ax < bx:
            min_x, max_x = ax, bx
        else:
            min_x, max_x = bx, ax
        if min_x <= px <= max_x and (bx - ax) * (py - ay) == (by - ay) * (px - ax):
            return 0
        if ay <= py < by:
            if px < min_x:
                winding += 1
            elif px <= max_x and (bx - ax) * (py - ay) > (px - ax) * (by - ay):
                winding += 1
        elif by <= py < ay:
            if px < min_x:
                winding -= 1
            elif px <= max_x and (bx - ax) * (py - ay) < (px - ax) * (by - ay):
                winding -= 1
    return 1 if winding != 0 else -1


def _ref_point_in_mp_fast(pt, mp_with_bboxes):
    best = -1
    for outer, ob, holes_wb in mp_with_bboxes:
        r = _ref_point_in_ring(pt, outer, ob)
        if r == 1:
            for h, hb in holes_wb:
                hr = _ref_point_in_ring(pt, h, hb)
                if hr == 0:
                    r = 0
                    break
                if hr == 1:
                    r = -1
                    break
        if r == 1:
            return 1
        if r > best:
            best = r
    return best


def _prep_mp_bboxes(mp):
    return [
        (p.outer, _ring_bbox(p.outer), [(h, _ring_bbox(h)) for h in p.holes])
        for p in mp
    ]


def _non_vertex_point_on_first_edge(ring, avoid_rings):
    a, b = ring[0], ring[1]
    dx = b[0] - a[0]
    dy = b[1] - a[1]
    k = 2
    while True:
        pt = (a[0] + dx / k, a[1] + dy / k)
        if all(_ref_point_in_ring(pt, r) != 0 for r in avoid_rings):
            return pt
        k += 1


def _edge_float_bbox(a, b):
    try:
        x0, x1 = float(a[0]), float(b[0])
        y0, y1 = float(a[1]), float(b[1])
        mnx, mxx = (x0, x1) if x0 < x1 else (x1, x0)
        mny, mxy = (y0, y1) if y0 < y1 else (y1, y0)
        tx = max(abs(mnx), abs(mxx)) * 1e-10 + 1e-10
        ty = max(abs(mny), abs(mxy)) * 1e-10 + 1e-10
        return (mnx - tx, mxx + tx, mny - ty, mxy + ty)
    except OverflowError:
        return (-math.inf, math.inf, -math.inf, math.inf)


def assert_valid_multipolygon(tc: unittest.TestCase, mp, msg: str = "") -> None:
    prefix = f"[{msg}] " if msg else ""
    tc.assertIsInstance(mp, list, f"{prefix}MultiPolygon must be a list")
    all_edges = []
    ring_id = 0

    for p_idx, poly in enumerate(mp):
        tc.assertIsInstance(poly, Polygon, f"{prefix}item {p_idx} is not Polygon")
        tc.assertIsInstance(poly.outer, list, f"{prefix}poly {p_idx} outer must be list")
        tc.assertIsInstance(poly.holes, list, f"{prefix}poly {p_idx} holes must be list")

        rings_to_check = [(poly.outer, True, "outer")] + [
            (h, False, f"hole[{hi}]") for hi, h in enumerate(poly.holes)
        ]

        for ring, expect_ccw, label in rings_to_check:
            n = len(ring)
            tc.assertGreaterEqual(n, 3, f"{prefix}poly {p_idx} {label} has < 3 vertices")
            for vi, pt in enumerate(ring):
                tc.assertIsInstance(pt, tuple, f"{prefix}vertex {vi} not tuple")
                tc.assertEqual(len(pt), 2, f"{prefix}vertex {vi} len != 2")
                tc.assertIs(type(pt[0]), Fraction, f"{prefix}x coord must be exact Fraction, got {type(pt[0])}")
                tc.assertIs(type(pt[1]), Fraction, f"{prefix}y coord must be exact Fraction, got {type(pt[1])}")

            # No duplicate vertices (forbids zero-length edges and figure-8 pinches)
            tc.assertEqual(len(set(ring)), n, f"{prefix}poly {p_idx} {label} has duplicate vertices")

            # Canonical rotation: smallest (x, y) first
            tc.assertEqual(ring[0], min(ring), f"{prefix}poly {p_idx} {label} not canonically rotated")

            # No consecutive collinear vertices including wrap-around
            for i in range(n):
                c = _cross(ring[i - 1], ring[i], ring[(i + 1) % n])
                tc.assertNotEqual(c, 0, f"{prefix}poly {p_idx} {label} has collinear vertex at index {i}")

            # Signed area orientation
            area = _ref_signed_area(ring)
            if expect_ccw:
                tc.assertGreater(area, 0, f"{prefix}poly {p_idx} outer must be CCW (area={area})")
            else:
                tc.assertLess(area, 0, f"{prefix}poly {p_idx} {label} must be CW (area={area})")

            # Strictly simple ring: non-adjacent edges must be completely disjoint
            ring_edges = []
            for i in range(n):
                a = ring[i]
                b = ring[(i + 1) % n]
                fb = _edge_float_bbox(a, b)
                ring_edges.append((fb[0], fb[1], fb[2], fb[3], i, a, b))
                all_edges.append((fb[0], fb[1], fb[2], fb[3], ring_id, i, a, b))
            ring_edges.sort(key=lambda e: e[0])
            for ii in range(n):
                mnx1, mxx1, mny1, mxy1, idx1, a1, b1 = ring_edges[ii]
                for jj in range(ii + 1, n):
                    mnx2, mxx2, mny2, mxy2, idx2, a2, b2 = ring_edges[jj]
                    if mnx2 > mxx1:
                        break
                    if mny2 > mxy1 or mxy2 < mny1:
                        continue
                    diff = abs(idx1 - idx2)
                    if diff == 1 or diff == n - 1:
                        continue
                    tc.assertFalse(
                        _seg_intersects_any(a1, b1, a2, b2),
                        f"{prefix}poly {p_idx} {label} self-intersects between edges {idx1} and {idx2}",
                    )
            ring_id += 1

        # Holes canonical ordering
        tc.assertEqual(poly.holes, sorted(poly.holes), f"{prefix}poly {p_idx} holes not sorted canonically")

        # Every hole strictly contained in outer & mutually interior-disjoint from sibling holes
        outer_area = _ref_signed_area(poly.outer)
        outer_bb = _ring_bbox(poly.outer)
        for hi, h in enumerate(poly.holes):
            tc.assertLess(-_ref_signed_area(h), outer_area, f"{prefix}hole area >= outer area")
            for v in h:
                tc.assertIn(
                    _ref_point_in_ring(v, poly.outer, outer_bb),
                    (0, 1),
                    f"{prefix}poly {p_idx} hole {hi} vertex {v} outside outer",
                )
            q = _non_vertex_point_on_first_edge(h, [poly.outer])
            tc.assertEqual(
                _ref_point_in_ring(q, poly.outer, outer_bb),
                1,
                f"{prefix}poly {p_idx} hole {hi} not strictly inside outer",
            )
        for hi in range(len(poly.holes)):
            hb1 = _ring_bbox(poly.holes[hi])
            for hj in range(hi + 1, len(poly.holes)):
                h1, h2 = poly.holes[hi], poly.holes[hj]
                hb2 = _ring_bbox(h2)
                if _bbox_disjoint(hb1, hb2):
                    continue
                for v in h1:
                    tc.assertIn(_ref_point_in_ring(v, h2, hb2), (-1, 0), f"{prefix}sibling holes overlap")
                for v in h2:
                    tc.assertIn(_ref_point_in_ring(v, h1, hb1), (-1, 0), f"{prefix}sibling holes overlap")
                q1 = _non_vertex_point_on_first_edge(h1, [h2])
                tc.assertEqual(_ref_point_in_ring(q1, h2, hb2), -1, f"{prefix}sibling holes nested/overlapping")
                q2 = _non_vertex_point_on_first_edge(h2, [h1])
                tc.assertEqual(_ref_point_in_ring(q2, h1, hb1), -1, f"{prefix}sibling holes nested/overlapping")

    # Cross-ring: zero proper crossings and zero 1D collinear overlaps across entire MultiPolygon
    all_edges.sort(key=lambda e: e[0])
    m = len(all_edges)
    for i in range(m):
        mnx1, mxx1, mny1, mxy1, rid1, _, a1, b1 = all_edges[i]
        for j in range(i + 1, m):
            mnx2, mxx2, mny2, mxy2, rid2, _, a2, b2 = all_edges[j]
            if mnx2 > mxx1:
                break
            if rid1 == rid2:
                continue
            if mny2 > mxy1 or mxy2 < mny1:
                continue
            tc.assertFalse(
                _seg_proper_cross_or_1d_overlap(a1, b1, a2, b2),
                f"{prefix}rings {rid1} and {rid2} cross or overlap in 1D ({a1}-{b1} vs {a2}-{b2})",
            )

    # Canonical polygon sorting
    tc.assertEqual(
        mp,
        sorted(mp, key=lambda p: (p.outer, p.holes)),
        f"{prefix}MultiPolygon not sorted canonically",
    )

    # Distinct polygons must be mutually interior-disjoint (allowing islands strictly inside holes)
    poly_bboxes = [_ring_bbox(p.outer) for p in mp]
    hole_bboxes = [[_ring_bbox(h) for h in p.holes] for p in mp]
    for i in range(len(mp)):
        b1 = poly_bboxes[i]
        p1 = mp[i]
        for j in range(len(mp)):
            if i == j:
                continue
            b2 = poly_bboxes[j]
            if _bbox_disjoint(b1, b2):
                continue
            p2 = mp[j]
            q2 = _non_vertex_point_on_first_edge(p2.outer, [p1.outer] + p1.holes)
            if _ref_point_in_ring(q2, p1.outer, b1) == 1:
                enclosing_holes = [
                    (h, hb)
                    for h, hb in zip(p1.holes, hole_bboxes[i])
                    if _ref_point_in_ring(q2, h, hb) == 1
                ]
                tc.assertEqual(
                    len(enclosing_holes),
                    1,
                    f"{prefix}poly {j} overlaps interior of poly {i} outside holes",
                )
                eh, ehb = enclosing_holes[0]
                for v in p2.outer:
                    tc.assertIn(
                        _ref_point_in_ring(v, eh, ehb),
                        (0, 1),
                        f"{prefix}island poly {j} extends outside enclosing hole of poly {i}",
                    )
            else:
                for v in p2.outer:
                    tc.assertIn(
                        _ref_point_in_ring(v, p1.outer, b1),
                        (-1, 0),
                        f"{prefix}poly {j} enters interior of poly {i}",
                    )


def _all_rings_of(mp):
    out = []
    for p in mp:
        out.append(p.outer)
        out.extend(p.holes)
    return out


def _pt_seg_dist_sq(px: float, py: float, ax: float, ay: float, bx: float, by: float) -> float:
    dx = bx - ax
    dy = by - ay
    l2 = dx * dx + dy * dy
    if l2 == 0.0:
        return (px - ax) ** 2 + (py - ay) ** 2
    t = ((px - ax) * dx + (py - ay) * dy) / l2
    if t < 0.0:
        t = 0.0
    elif t > 1.0:
        t = 1.0
    cx = ax + t * dx
    cy = ay + t * dy
    return (px - cx) ** 2 + (py - cy) ** 2


def _assert_edge_normal_oracle(
    tc: unittest.TestCase,
    res,
    a,
    b,
    truth_fn,
    label: str = "",
    max_edges_per_ring: int | None = None,
) -> None:
    a_wb = _prep_mp_bboxes(a)
    b_wb = _prep_mp_bboxes(b)
    res_wb = _prep_mp_bboxes(res)
    all_fsegs = []
    for r in _all_rings_of(a) + _all_rings_of(b) + _all_rings_of(res):
        rn = len(r)
        for ri in range(rn):
            u, v = r[ri], r[(ri + 1) % rn]
            all_fsegs.append((u, v, float(u[0]), float(u[1]), float(v[0]), float(v[1])))

    t_candidates = (Fraction(1, 2), Fraction(3, 7), Fraction(5, 11), Fraction(7, 17))
    for poly in res:
        for ring in [poly.outer] + poly.holes:
            n = len(ring)
            if max_edges_per_ring is not None and n > max_edges_per_ring:
                indices = sorted({(k * n) // max_edges_per_ring for k in range(max_edges_per_ring)})
            else:
                indices = range(n)
            for i in indices:
                p = ring[i]
                q = ring[(i + 1) % n]
                dx = q[0] - p[0]
                dy = q[1] - p[1]
                # Left normal of directed edge p -> q points strictly into res
                nx = -dy
                ny = dx
                seg_len = math.hypot(float(dx), float(dy))
                found = False
                for t in t_candidates:
                    mx = p[0] + dx * t
                    my = p[1] + dy * t
                    fmx, fmy = float(mx), float(my)
                    min_d2 = math.inf
                    blocked = False
                    for su, sv, sax, say, sbx, sby in all_fsegs:
                        d2 = _pt_seg_dist_sq(fmx, fmy, sax, say, sbx, sby)
                        if d2 >= min_d2:
                            continue
                        if _cross(p, q, su) == 0 and _cross(p, q, sv) == 0:
                            continue
                        if d2 < 1e-20:
                            blocked = True
                            break
                        min_d2 = d2
                    if blocked:
                        continue
                    if math.isfinite(min_d2) and min_d2 > 0.0 and seg_len > 0.0:
                        d_min = math.sqrt(min_d2)
                        ratio = 4.0 * seg_len / d_min
                        k_pow = max(6, int(math.ceil(math.log2(max(1.0, ratio)))))
                        k_pow = min(k_pow, 40)
                    else:
                        k_pow = 6
                    scale = Fraction(1, 1 << k_pow)
                    for _ in range(12):
                        p_in = (mx + nx * scale, my + ny * scale)
                        ra1 = _ref_point_in_mp_fast(p_in, a_wb)
                        if ra1 == 0:
                            scale /= 4
                            continue
                        rb1 = _ref_point_in_mp_fast(p_in, b_wb)
                        if rb1 == 0:
                            scale /= 4
                            continue
                        rr1 = _ref_point_in_mp_fast(p_in, res_wb)
                        if rr1 == 0:
                            scale /= 4
                            continue
                        p_out = (mx - nx * scale, my - ny * scale)
                        ra2 = _ref_point_in_mp_fast(p_out, a_wb)
                        if ra2 == 0:
                            scale /= 4
                            continue
                        rb2 = _ref_point_in_mp_fast(p_out, b_wb)
                        if rb2 == 0:
                            scale /= 4
                            continue
                        rr2 = _ref_point_in_mp_fast(p_out, res_wb)
                        if rr2 == 0:
                            scale /= 4
                            continue

                        in_a1, in_b1 = (ra1 == 1), (rb1 == 1)
                        tc.assertTrue(
                            truth_fn(in_a1, in_b1),
                            f"{label} inside normal {p_in} failed truth table (inA={in_a1}, inB={in_b1})",
                        )
                        tc.assertEqual(rr1, 1, f"{label} p_in not inside res")
                        tc.assertEqual(point_in_multipolygon(p_in, res), 1, f"{label} API p_in != 1")

                        in_a2, in_b2 = (ra2 == 1), (rb2 == 1)
                        tc.assertFalse(
                            truth_fn(in_a2, in_b2),
                            f"{label} outside normal {p_out} failed truth table (inA={in_a2}, inB={in_b2})",
                        )
                        tc.assertEqual(rr2, -1, f"{label} p_out not outside res")
                        tc.assertEqual(point_in_multipolygon(p_out, res), -1, f"{label} API p_out != -1")
                        found = True
                        break
                    if found:
                        break
                tc.assertTrue(found, f"{label} could not find non-boundary normal sample")


def _make_grid_polygon(rng: random.Random, grid_size: int = 5):
    rects = []
    for _ in range(rng.randint(2, 4)):
        x0 = rng.randint(0, grid_size - 1)
        y0 = rng.randint(0, grid_size - 1)
        x1 = rng.randint(x0 + 1, grid_size)
        y1 = rng.randint(y0 + 1, grid_size)
        rects.append(_ring_f([(x0, y0), (x1, y0), (x1, y1), (x0, y1)]))
    mp = normalize(rects, "nonzero")
    if rng.random() < 0.5:
        hx0 = rng.randint(0, grid_size - 1)
        hy0 = rng.randint(0, grid_size - 1)
        hx1 = rng.randint(hx0 + 1, grid_size)
        hy1 = rng.randint(hy0 + 1, grid_size)
        mp = difference(mp, [_rect(hx0, hy0, hx1, hy1)])
    return mp


def _make_oblique_star_ring(cx, cy, n_tips, r_outer, r_inner, phase_deg):
    pts = []
    for i in range(2 * n_tips):
        ang = math.radians(phase_deg + i * 180.0 / n_tips)
        r = r_outer if i % 2 == 0 else r_inner
        x = cx + Fraction(round(r * math.cos(ang) * 12), 12)
        y = cy + Fraction(round(r * math.sin(ang) * 12), 12)
        pts.append((x, y))
    return pts


def _make_random_oblique_mp(rng: random.Random):
    cx = Fraction(rng.randint(-2, 2), 2)
    cy = Fraction(rng.randint(-2, 2), 2)
    n_pts = rng.randint(5, 8)
    angles = sorted(rng.uniform(0, 2 * math.pi) for _ in range(n_pts))
    pts = []
    for ang in angles:
        rad = rng.choice([Fraction(3, 2), Fraction(2, 1), Fraction(5, 2), Fraction(3, 1)])
        dx = Fraction(round(float(rad) * math.cos(ang) * 4), 4)
        dy = Fraction(round(float(rad) * math.sin(ang) * 4), 4)
        p = (cx + dx, cy + dy)
        if not pts or p != pts[-1]:
            pts.append(p)
    mp = normalize([pts], "nonzero")
    if rng.random() < 0.45 and mp:
        d = Fraction(rng.choice([1, 2]), 2)
        cut = normalize(
            [[(cx - d, cy), (cx, cy - d), (cx + d, cy), (cx, cy + d)]],
            "nonzero",
        )
        mp = difference(mp, cut)
    return mp


class TestExactPolygonCSG(unittest.TestCase):
    def test_01_disjoint_touching_edge_and_touching_corner(self):
        # Disjoint rectangles
        a = [_rect(0, 0, 2, 2)]
        b = [_rect(4, 0, 6, 2)]
        u = union(a, b)
        assert_valid_multipolygon(self, u, "disjoint union")
        self.assertEqual(len(u), 2)
        self.assertEqual(exact_area(u), Fraction(8))
        self.assertEqual(intersection(a, b), [])
        self.assertEqual(difference(a, b), a)
        self.assertEqual(xor(a, b), u)

        # Touching edge: shared edge and collinear vertices MUST disappear
        c = [_rect(2, 0, 5, 2)]
        u_touch = union(a, c)
        assert_valid_multipolygon(self, u_touch, "touching edge union")
        self.assertEqual(u_touch, [_rect(0, 0, 5, 2)])
        self.assertEqual(len(u_touch[0].outer), 4)
        self.assertEqual(intersection(a, c), [])
        self.assertEqual(difference(a, c), a)
        self.assertEqual(xor(a, c), [_rect(0, 0, 5, 2)])

        # Touching corner: two diagonal squares meeting at (1, 1)
        s1 = [_rect(0, 0, 1, 1)]
        s2 = [_rect(1, 1, 2, 2)]
        u_corner = union(s1, s2)
        assert_valid_multipolygon(self, u_corner, "touching corner union")
        self.assertEqual(len(u_corner), 2)
        self.assertEqual(exact_area(u_corner), Fraction(2))
        self.assertEqual(intersection(s1, s2), [])
        self.assertEqual(point_in_multipolygon((1, 1), u_corner), 0)

        # Tuple (num, den) coordinate inputs, float rejection, invalid fill_rule
        tri = normalize([[(0, 0), ((3, 2), 0), (0, (5, 3))]])
        assert_valid_multipolygon(self, tri, "tuple coords")
        self.assertEqual(exact_area(tri), Fraction(5, 4))
        with self.assertRaises(TypeError):
            normalize([[(0.5, 0), (1, 0), (0, 1)]])
        with self.assertRaises(ValueError):
            normalize([[(0, 0), (1, 0), (0, 1)]], fill_rule="positive")

    def test_02_collinear_overlapping_edges_same_and_opposite(self):
        # Partial same-direction and opposite-direction overlaps on axis-aligned boxes
        a = [_rect(0, 0, 4, 2)]
        b = [_rect(2, 0, 6, 3)]
        c = [_rect(1, 2, 3, 4)]
        u = union(union(a, b), c)
        assert_valid_multipolygon(self, u, "3-way collinear union")
        # a(8) + b(12) - a&b(4) = 16; c(4) overlaps b on [2,3]x[2,3] (area 1) -> total 19
        self.assertEqual(exact_area(u), Fraction(19))

        # Diagonal collinear overlapping parallelograms (slope 3/7)
        p1 = normalize([[(0, 0), (7, 3), (7, 6), (0, 3)]])
        p2 = normalize([[(Fraction(7, 2), Fraction(3, 2)), (14, 6), (14, 9), (Fraction(7, 2), Fraction(9, 2))]])
        p3 = normalize([[(7, 3), (14, 6), (14, 3), (7, 0)]])
        assert_valid_multipolygon(self, p1)
        assert_valid_multipolygon(self, p2)
        assert_valid_multipolygon(self, p3)
        u12 = union(p1, p2)
        assert_valid_multipolygon(self, u12, "diag overlap union")
        self.assertEqual(len(u12), 1)
        self.assertEqual(len(u12[0].outer), 4)
        self.assertEqual(exact_area(u12), Fraction(42))
        i12 = intersection(p1, p2)
        assert_valid_multipolygon(self, i12, "diag overlap inter")
        self.assertEqual(exact_area(i12), Fraction(21, 2))
        u23 = union(p2, p3)
        assert_valid_multipolygon(self, u23, "diag opposite edge union")
        self.assertEqual(exact_area(u23), exact_area(p2) + exact_area(p3))
        self.assertEqual(intersection(p2, p3), [])
        _assert_edge_normal_oracle(self, u23, p2, p3, lambda x, y: x or y, "diag u23")

    def test_03_t_junctions_axis_and_oblique_rational(self):
        # Oblique triangle whose vertices lie strictly inside edges of another polygon
        base = normalize([[(0, 0), (6, 2), (4, 6), (0, 4)]])
        wedge = normalize([[(3, 1), (5, 4), (2, 3)]])
        d = difference(base, wedge)
        assert_valid_multipolygon(self, d, "oblique T-junction diff")
        self.assertEqual(exact_area(d), exact_area(base) - exact_area(wedge))
        self.assertEqual(union(d, wedge), base)
        self.assertEqual(intersection(base, wedge), wedge)

        # External oblique T-junction touching along partial edge
        ext = normalize([[(Fraction(3, 2), Fraction(1, 2)), (Fraction(9, 2), Fraction(3, 2)), (3, -2)]])
        u = union(base, ext)
        assert_valid_multipolygon(self, u, "external oblique T-junction union")
        self.assertEqual(exact_area(u), exact_area(base) + exact_area(ext))
        self.assertEqual(intersection(base, ext), [])
        self.assertEqual(difference(u, ext), base)
        _assert_edge_normal_oracle(self, u, base, ext, lambda x, y: x or y, "t-junction u")

    def test_04_kissing_checkerboard_and_pinched_holes(self):
        # 3x3 checkerboard (5 diagonal kissing squares)
        cb = []
        for r in range(3):
            for c in range(3):
                if (r + c) % 2 == 0:
                    cb = union(cb, [_rect(c, r, c + 1, r + 1)])
        assert_valid_multipolygon(self, cb, "3x3 checkerboard")
        self.assertEqual(len(cb), 5)
        self.assertEqual(exact_area(cb), Fraction(5))

        # Pinched figure-8 hole via difference: [0,4]^2 \ ([1,2]^2 U [2,3]^2)
        outer = [_rect(0, 0, 4, 4)]
        pinch_cut = union([_rect(1, 1, 2, 2)], [_rect(2, 2, 3, 3)])
        res = difference(outer, pinch_cut)
        assert_valid_multipolygon(self, res, "pinched figure-8 hole")
        self.assertEqual(len(res), 1)
        self.assertEqual(len(res[0].holes), 2)
        self.assertEqual(exact_area(res), Fraction(14))
        self.assertEqual(point_in_multipolygon((2, 2), res), 0)
        self.assertEqual(point_in_multipolygon((Fraction(3, 2), Fraction(5, 2)), res), 1)
        self.assertEqual(point_in_multipolygon((Fraction(3, 2), Fraction(3, 2)), res), -1)

        # Hole touching outer boundary at single vertex (2, 0)
        tri_hole = normalize([[(2, 0), (3, 2), (1, 2)]])
        touch_res = difference(outer, tri_hole)
        assert_valid_multipolygon(self, touch_res, "hole kissing outer")
        self.assertEqual(len(touch_res), 1)
        self.assertEqual(len(touch_res[0].outer), 4)
        self.assertEqual(len(touch_res[0].holes), 1)
        self.assertEqual(exact_area(touch_res), Fraction(14))

        # Stacked two diamond holes: bottom touches outer at (3,0), middle touches at (3,2)
        big = [_rect(0, 0, 6, 6)]
        d1 = normalize([[(3, 0), (4, 1), (3, 2), (2, 1)]])
        d2 = normalize([[(3, 2), (4, 3), (3, 4), (2, 3)]])
        stacked = difference(difference(big, d1), d2)
        assert_valid_multipolygon(self, stacked, "stacked kissing holes")
        self.assertEqual(len(stacked), 1)
        self.assertEqual(len(stacked[0].outer), 4)
        self.assertEqual(len(stacked[0].holes), 2)
        self.assertEqual(exact_area(stacked), Fraction(32))

    def test_05_five_way_star_crossing_single_rational_point(self):
        # 5 thin strips crossing through the exact same rational point P = (1/3, 2/7)
        px, py = Fraction(1, 3), Fraction(2, 7)
        dirs = [(1, 0), (2, 1), (1, 2), (-1, 3), (-3, 1)]
        strips = []
        w = Fraction(1, 20)
        for dx, dy in dirs:
            nx, ny = Fraction(-dy) * w, Fraction(dx) * w
            p0 = (px - dx - nx, py - dy - ny)
            p1 = (px + dx - nx, py + dy - ny)
            p2 = (px + dx + nx, py + dy + ny)
            p3 = (px - dx + nx, py - dy + ny)
            strips.append(normalize([[p0, p1, p2, p3]]))

        # 5 wedges whose apexes all meet exactly at P = (1/3, 2/7)
        wedges = []
        for dx, dy in dirs:
            p1 = (px + dx, py + dy)
            p2 = (px + dx - Fraction(dy, 4), py + dy + Fraction(dx, 4))
            wedges.append(normalize([[(px, py), p1, p2]]))

        u_strips = []
        for s in strips:
            u_strips = union(u_strips, s)
        assert_valid_multipolygon(self, u_strips, "5-way strips union")
        self.assertEqual(len(u_strips), 1)
        self.assertEqual(point_in_multipolygon((px, py), u_strips), 1)

        inter_all = strips[0]
        for s in strips[1:]:
            inter_all = intersection(inter_all, s)
        assert_valid_multipolygon(self, inter_all, "5-way strips intersection")
        self.assertEqual(len(inter_all), 1)
        self.assertEqual(point_in_multipolygon((px, py), inter_all), 1)
        self.assertGreater(exact_area(inter_all), 0)

        u_wedges = []
        for wg in wedges:
            u_wedges = union(u_wedges, wg)
        assert_valid_multipolygon(self, u_wedges, "5-way wedges kissing at P")
        self.assertEqual(len(u_wedges), 5)
        self.assertEqual(exact_area(u_wedges), sum(exact_area(wg) for wg in wedges))
        self.assertEqual(point_in_multipolygon((px, py), u_wedges), 0)

    def test_06_normalize_bowtie_pentagram_evenodd_vs_nonzero(self):
        # Figure-8 bowtie
        bowtie = [[(0, 0), (2, 2), (2, 0), (0, 2)]]
        b_nz = normalize(bowtie, "nonzero")
        b_eo = normalize(bowtie, "evenodd")
        assert_valid_multipolygon(self, b_nz, "bowtie nonzero")
        assert_valid_multipolygon(self, b_eo, "bowtie evenodd")
        self.assertEqual(len(b_nz), 2)
        self.assertEqual(b_nz, b_eo)
        self.assertEqual(exact_area(b_nz), Fraction(2))

        # 5-pointed pentagram star (CCW order 0 -> 2 -> 4 -> 1 -> 3)
        pent = [(0, 10), (-9, 3), (-6, -8), (6, -8), (9, 3)]
        star_ring = [pent[0], pent[2], pent[4], pent[1], pent[3]]
        nz = normalize([star_ring], "nonzero")
        eo = normalize([star_ring], "evenodd")
        assert_valid_multipolygon(self, nz, "pentagram nonzero")
        assert_valid_multipolygon(self, eo, "pentagram evenodd")

        # Under nonzero, central pentagon (W=2) is filled -> 1 solid 10-vertex star polygon
        self.assertEqual(len(nz), 1)
        self.assertEqual(len(nz[0].outer), 10)
        self.assertEqual(len(nz[0].holes), 0)
        self.assertEqual(point_in_multipolygon((0, 0), nz), 1)

        # Under evenodd, central pentagon (W=2) is excluded -> 5 simple tip triangles kissing at 5 inner vertices
        self.assertEqual(len(eo), 5)
        for poly in eo:
            self.assertEqual(len(poly.outer), 3)
            self.assertEqual(len(poly.holes), 0)
        self.assertEqual(point_in_multipolygon((0, 0), eo), -1)

        # Difference between filled star and 5 tips equals the exact 5-vertex central pentagon
        center = difference(nz, eo)
        assert_valid_multipolygon(self, center, "pentagram center pentagon")
        self.assertEqual(len(center), 1)
        self.assertEqual(len(center[0].outer), 5)
        self.assertEqual(point_in_multipolygon((0, 0), center), 1)
        self.assertEqual(exact_area(nz) - exact_area(eo), exact_area(center))

        # Single self-intersecting bridged CCW double-loop: nonzero fills center, evenodd punches a true hole
        hollow_core = [
            (0, 0), (6, 0), (6, 6), (0, 6), (0, 3),
            (2, 3), (2, 2), (4, 2), (4, 4), (2, 4), (2, 3), (0, 3),
        ]
        hc_nz = normalize([hollow_core], "nonzero")
        hc_eo = normalize([hollow_core], "evenodd")
        assert_valid_multipolygon(self, hc_nz, "hollow core nonzero")
        assert_valid_multipolygon(self, hc_eo, "hollow core evenodd")
        self.assertEqual(hc_nz, [_rect(0, 0, 6, 6)])
        self.assertEqual(len(hc_eo), 1)
        self.assertEqual(len(hc_eo[0].holes), 1)
        self.assertEqual(exact_area(hc_eo), Fraction(32))
        self.assertEqual(point_in_multipolygon((3, 3), hc_nz), 1)
        self.assertEqual(point_in_multipolygon((3, 3), hc_eo), -1)

    def test_07_normalize_double_wound_overlapping_spiral_and_spikes(self):
        # Double-wound and triple-wound squares
        sq = [(0, 0), (4, 0), (4, 4), (0, 4)]
        self.assertEqual(normalize([sq, sq], "nonzero"), [_rect(0, 0, 4, 4)])
        self.assertEqual(normalize([sq, sq], "evenodd"), [])
        self.assertEqual(normalize([sq + sq], "nonzero"), [_rect(0, 0, 4, 4)])
        self.assertEqual(normalize([sq + sq], "evenodd"), [])
        self.assertEqual(normalize([sq, sq, sq], "evenodd"), [_rect(0, 0, 4, 4)])

        # Overlapping concentric 3-layer CCW squares: W = 1, 2, 3
        s1 = [(0, 0), (6, 0), (6, 6), (0, 6)]
        s2 = [(1, 1), (5, 1), (5, 5), (1, 5)]
        s3 = [(2, 2), (4, 2), (4, 4), (2, 4)]
        nz = normalize([s1, s2, s3], "nonzero")
        eo = normalize([s1, s2, s3], "evenodd")
        assert_valid_multipolygon(self, nz, "3-layer nonzero")
        assert_valid_multipolygon(self, eo, "3-layer evenodd")
        self.assertEqual(nz, [_rect(0, 0, 6, 6)])
        self.assertEqual(len(eo), 2)
        self.assertEqual(exact_area(eo), Fraction(36 - 16 + 4))
        self.assertEqual(point_in_multipolygon((Fraction(1, 2), Fraction(1, 2)), eo), 1)
        self.assertEqual(point_in_multipolygon((Fraction(3, 2), Fraction(3, 2)), eo), -1)
        self.assertEqual(point_in_multipolygon((3, 3), eo), 1)

        # Self-intersecting single-loop rectangular spiral reaching winding +2 in center
        spiral = [
            (0, 0), (5, 0), (5, 5), (0, 5), (0, 1),
            (4, 1), (4, 4), (1, 4), (1, 2), (3, 2), (3, 3), (2, 3),
            (2, 0),
        ]
        sp_nz = normalize([spiral], "nonzero")
        sp_eo = normalize([spiral], "evenodd")
        assert_valid_multipolygon(self, sp_nz, "spiral nonzero")
        assert_valid_multipolygon(self, sp_eo, "spiral evenodd")
        self.assertGreater(exact_area(sp_nz), exact_area(sp_eo))

        # 1D spikes, duplicate consecutive points, repeated closing point, zero-area slivers
        spiky = [
            (0, 0), (0, 0), (2, 0), (9, 0), (2, 0), (4, 0),
            (4, 4), (4, 9), (4, 4), (0, 4), (0, 0),
        ]
        degenerate = [(1, 1), (5, 5), (9, 9)]
        clean = normalize([spiky, degenerate], "nonzero")
        assert_valid_multipolygon(self, clean, "spiky normalize")
        self.assertEqual(clean, [_rect(0, 0, 4, 4)])

    def test_08_nested_3_level_islands_in_holes(self):
        # 5 concentric rings -> 3 nested solid levels (outer -> hole -> island -> hole -> innermost island)
        r0 = [(0, 0), (12, 0), (12, 12), (0, 12)]
        r1 = [(1, 1), (11, 1), (11, 11), (1, 11)]
        r2 = [(2, 2), (10, 2), (10, 10), (2, 10)]
        r3 = [(3, 3), (9, 3), (9, 9), (3, 9)]
        r4 = [(4, 4), (8, 4), (8, 8), (4, 8)]
        nested_eo = normalize([r0, r1, r2, r3, r4], "evenodd")
        nested_nz = normalize([r0, list(reversed(r1)), r2, list(reversed(r3)), r4], "nonzero")
        assert_valid_multipolygon(self, nested_eo, "3-level nested eo")
        assert_valid_multipolygon(self, nested_nz, "3-level nested nz")
        self.assertEqual(nested_eo, nested_nz)
        self.assertEqual(len(nested_eo), 3)
        expected_area = Fraction(144 - 100 + 64 - 36 + 16)
        self.assertEqual(exact_area(nested_eo), expected_area)

        via_xor = xor(
            xor(
                xor(
                    xor([_rect(0, 0, 12, 12)], [_rect(1, 1, 11, 11)]),
                    [_rect(2, 2, 10, 10)],
                ),
                [_rect(3, 3, 9, 9)],
            ),
            [_rect(4, 4, 8, 8)],
        )
        self.assertEqual(via_xor, nested_eo)

        # Slice across all 3 nested levels with a vertical bar [5, 7] x [-1, 13]
        bar = [_rect(5, -1, 7, 13)]
        u = union(nested_eo, bar)
        i = intersection(nested_eo, bar)
        d = difference(nested_eo, bar)
        x = xor(nested_eo, bar)
        for name, res in [("u", u), ("i", i), ("d", d), ("x", x)]:
            assert_valid_multipolygon(self, res, f"3-level slice {name}")
        self.assertEqual(exact_area(u) + exact_area(i), exact_area(nested_eo) + exact_area(bar))
        self.assertEqual(exact_area(d) + exact_area(i), exact_area(nested_eo))
        self.assertEqual(union(d, i), nested_eo)
        self.assertEqual(xor(x, bar), nested_eo)

        self.assertEqual(point_in_multipolygon((Fraction(1, 2), 6), nested_eo), 1)
        self.assertEqual(point_in_multipolygon((Fraction(3, 2), 6), nested_eo), -1)
        self.assertEqual(point_in_multipolygon((Fraction(5, 2), 6), nested_eo), 1)
        self.assertEqual(point_in_multipolygon((Fraction(7, 2), 6), nested_eo), -1)
        self.assertEqual(point_in_multipolygon((6, 6), nested_eo), 1)

    def test_09_island_touching_hole_boundary_at_vertices(self):
        # Frame [0,6]^2 with hole [1,5]^2, plus island diamond touching all 4 midpoints of the hole
        frame = difference([_rect(0, 0, 6, 6)], [_rect(1, 1, 5, 5)])
        diamond = normalize([[(3, 1), (5, 3), (3, 5), (1, 3)]])
        res = union(frame, diamond)
        assert_valid_multipolygon(self, res, "diamond kissing 4 hole midpoints")
        self.assertEqual(len(res), 2)
        self.assertEqual(exact_area(res), Fraction(36 - 16 + 8))
        for pt in [(3, 1), (5, 3), (3, 5), (1, 3)]:
            self.assertEqual(point_in_multipolygon(pt, res), 0)
        self.assertEqual(point_in_multipolygon((3, 3), res), 1)
        self.assertEqual(point_in_multipolygon((Fraction(5, 4), Fraction(5, 4)), res), -1)

        # Adding a bridge merges the diamond into the outer frame
        bridge = [_rect(Fraction(5, 2), 0, Fraction(7, 2), 2)]
        merged = union(res, bridge)
        assert_valid_multipolygon(self, merged, "diamond bridged into frame")
        self.assertEqual(len(merged), 1)
        _assert_edge_normal_oracle(self, merged, res, bridge, lambda x, y: x or y, "bridged diamond")

    def test_10_regularized_whisker_spike_and_sliver_removal(self):
        # 1D shared edge intersection -> empty
        a = [_rect(0, 0, 2, 2)]
        b = [_rect(2, 0, 4, 2)]
        self.assertEqual(intersection(a, b), [])

        # 0D shared vertex intersection -> empty
        c = [_rect(2, 2, 4, 4)]
        self.assertEqual(intersection(a, c), [])

        # Subtracting two touching halves from a box leaves zero 1D seam whisker
        big = [_rect(0, 0, 4, 4)]
        left_half = [_rect(0, 0, 2, 4)]
        right_half = [_rect(2, 0, 4, 4)]
        self.assertEqual(difference(difference(big, left_half), right_half), [])

        # Subtracting leaving a 0-thickness hair along y=2 between two cutouts
        cut_top = [_rect(1, 2, 3, 4)]
        cut_bot = [_rect(1, 0, 3, 2)]
        split = difference(difference(big, cut_top), cut_bot)
        assert_valid_multipolygon(self, split, "split no 1D hair")
        self.assertEqual(len(split), 2)
        self.assertEqual(exact_area(split), Fraction(8))

        # Identities with self and empty
        self.assertEqual(xor(a, a), [])
        self.assertEqual(difference(a, a), [])
        self.assertEqual(intersection(a, []), [])
        self.assertEqual(union(a, []), a)
        self.assertEqual(difference([], a), [])

    def test_11_float64_killer_high_precision_rationals(self):
        # Coordinates around 10^9 + 1/999983 with 10^-24 perturbation defeating both raw float64
        # coordinates and relative-vector float64 cross products / atan2 angle sorting.
        B = 10**9
        p1 = 999983
        p2 = 999979
        eps1 = Fraction(1, p1)
        eps2 = Fraction(1, p1**4)

        v0 = (Fraction(B), Fraction(B))
        v1 = (Fraction(B + 1), Fraction(B) + eps1)
        v2 = (Fraction(B + 2), Fraction(B) + 2 * eps1 + eps2)
        tri = normalize([[v0, v1, v2]])
        assert_valid_multipolygon(self, tri, "float64 killer triangle")
        self.assertEqual(len(tri), 1)
        self.assertEqual(exact_area(tri), eps2 / 2)

        # atan2-killer pinch vertex: two thin wedges kissing at (0, 0) with slopes differing by 10^-20
        tiny = Fraction(1, 10**20)
        w1 = normalize([[(0, 0), (1, 1), (1, 1 + tiny)]])
        w2 = normalize([[(0, 0), (1, 1 + 2 * tiny), (1, 1 + 3 * tiny)]])
        u_pinch = union(w1, w2)
        assert_valid_multipolygon(self, u_pinch, "atan2-killer pinch union")
        self.assertEqual(len(u_pinch), 2)
        self.assertEqual(exact_area(u_pinch), tiny)
        self.assertEqual(intersection(w1, w2), [])

        # Intersect two ultra-close crossing parallelograms shifted to ~10^9
        base_x = Fraction(B) + Fraction(1, p1)
        base_y = Fraction(B) + Fraction(2, p2)
        d = Fraction(1, 1000003)
        delta = Fraction(1, p1 * p2)
        s1 = normalize(
            [[
                (base_x, base_y),
                (base_x + 1, base_y + eps1),
                (base_x + 1, base_y + eps1 + d),
                (base_x, base_y + d),
            ]]
        )
        s2 = normalize(
            [[
                (base_x, base_y + Fraction(1, 2) * d),
                (base_x + 1, base_y + eps1 + Fraction(1, 2) * d + delta * 1000),
                (base_x + 1, base_y + eps1 + Fraction(3, 2) * d + delta * 1000),
                (base_x, base_y + Fraction(3, 2) * d),
            ]]
        )
        u = union(s1, s2)
        inter = intersection(s1, s2)
        diff = difference(s1, s2)
        xr = xor(s1, s2)
        for name, mp in [("u", u), ("i", inter), ("d", diff), ("x", xr)]:
            assert_valid_multipolygon(self, mp, f"float64 killer {name}")
        self.assertEqual(exact_area(u) + exact_area(inter), exact_area(s1) + exact_area(s2))
        self.assertEqual(exact_area(diff) + exact_area(inter), exact_area(s1))
        self.assertEqual(union(diff, inter), s1)

        # Point classification 10^-25 inside vs outside the slant triangle
        mid_top = ((v0[0] + v2[0]) / 2, (v0[1] + v2[1]) / 2)
        p_in = (Fraction(B + 1), Fraction(B) + eps1 + eps2 / 4)
        p_out = (Fraction(B + 1), Fraction(B) + eps1 - eps2 / 4)
        self.assertEqual(point_in_multipolygon(mid_top, tri), 0)
        self.assertEqual(point_in_multipolygon(p_in, tri), 1)
        self.assertEqual(point_in_multipolygon(p_out, tri), -1)

    def test_12_point_in_multipolygon_exhaustive_boundary_and_vertices(self):
        # Non-convex comb with hole & island, testing horizontal ray-casting corner cases
        comb = normalize(
            [[(0, 0), (8, 0), (8, 6), (6, 6), (6, 3), (5, 3), (5, 6), (3, 6), (3, 3), (2, 3), (2, 6), (0, 6)]]
        )
        hole = [_rect(1, 1, 7, 2)]
        island = [_rect(3, Fraction(5, 4), 5, Fraction(7, 4))]
        mp = union(difference(comb, hole), island)
        assert_valid_multipolygon(self, mp, "comb with hole and island")

        for poly in mp:
            for ring in [poly.outer] + poly.holes:
                for i in range(len(ring)):
                    v1, v2 = ring[i], ring[(i + 1) % len(ring)]
                    self.assertEqual(point_in_multipolygon(v1, mp), 0)
                    mid = ((v1[0] + v2[0]) / 2, (v1[1] + v2[1]) / 2)
                    self.assertEqual(point_in_multipolygon(mid, mp), 0)

        self.assertEqual(point_in_multipolygon((-1, 3), mp), -1)
        self.assertEqual(point_in_multipolygon((1, 3), mp), 1)
        self.assertEqual(point_in_multipolygon((Fraction(5, 2), 3), mp), 0)
        self.assertEqual(point_in_multipolygon((4, 3), mp), 1)
        self.assertEqual(point_in_multipolygon((Fraction(11, 2), 3), mp), 0)
        self.assertEqual(point_in_multipolygon((7, 3), mp), 1)
        self.assertEqual(point_in_multipolygon((9, 3), mp), -1)
        self.assertEqual(point_in_multipolygon((2, Fraction(3, 2)), mp), -1)
        self.assertEqual(point_in_multipolygon((4, Fraction(3, 2)), mp), 1)
        self.assertEqual(point_in_multipolygon((Fraction(1, 2), 2), mp), 1)
        self.assertEqual(point_in_multipolygon((Fraction(15, 2), 1), mp), 1)

    def test_13_nonconvex_interlocking_gears_and_combs(self):
        # Two interlocking 5-tooth combs creating 5 disconnected intersections & 4 holes
        comb_a = [_rect(0, 0, 10, 1)]
        for i in range(5):
            comb_a = union(comb_a, [_rect(2 * i, 1, 2 * i + 1, 4)])

        comb_b = [_rect(0, 5, 10, 6)]
        for i in range(5):
            comb_b = union(comb_b, [_rect(2 * i + Fraction(1, 2), 2, 2 * i + Fraction(3, 2), 5)])

        assert_valid_multipolygon(self, comb_a, "comb_a")
        assert_valid_multipolygon(self, comb_b, "comb_b")
        inter = intersection(comb_a, comb_b)
        u = union(comb_a, comb_b)
        x = xor(comb_a, comb_b)
        assert_valid_multipolygon(self, inter, "combs intersection")
        assert_valid_multipolygon(self, u, "combs union")
        assert_valid_multipolygon(self, x, "combs xor")

        self.assertEqual(len(inter), 5)
        self.assertEqual(exact_area(inter), Fraction(5))
        self.assertEqual(len(u), 1)
        self.assertEqual(len(u[0].holes), 4)
        self.assertEqual(exact_area(u), exact_area(comb_a) + exact_area(comb_b) - Fraction(5))
        self.assertEqual(union(comb_b, comb_a), u)
        self.assertEqual(difference(u, inter), x)

    def test_14_boolean_algebra_identities_with_holes_and_oblique_cuts(self):
        a = difference(
            normalize([[(0, 0), (6, 0), (7, 4), (3, 7), (-1, 4)]]),
            normalize([[(2, 2), (4, 2), (4, 4), (2, 4)]]),
        )
        b = difference(
            normalize([[(1, -1), (8, 1), (6, 6), (2, 5)]]),
            normalize([[(3, 1), (5, 2), (4, 4)]]),
        )
        c = normalize([[(0, 2), (7, 2), (7, 5), (4, 3), (0, 5)]])
        bbox = [_rect(-2, -2, 10, 9)]

        self.assertEqual(union(a, b), union(b, a))
        self.assertEqual(intersection(a, b), intersection(b, a))
        self.assertEqual(xor(a, b), xor(b, a))

        self.assertEqual(union(union(a, b), c), union(a, union(b, c)))
        self.assertEqual(intersection(intersection(a, b), c), intersection(a, intersection(b, c)))
        self.assertEqual(xor(xor(a, b), c), xor(a, xor(b, c)))

        d1_l = intersection(a, union(b, c))
        d1_r = union(intersection(a, b), intersection(a, c))
        assert_valid_multipolygon(self, d1_l, "dist1")
        self.assertEqual(d1_l, d1_r)

        d2_l = union(a, intersection(b, c))
        d2_r = intersection(union(a, b), union(a, c))
        assert_valid_multipolygon(self, d2_l, "dist2")
        self.assertEqual(d2_l, d2_r)

        self.assertEqual(union(difference(a, b), intersection(a, b)), a)
        self.assertEqual(xor(xor(a, b), b), a)
        self.assertEqual(difference(union(a, b), b), difference(a, b))
        self.assertEqual(xor(a, b), union(difference(a, b), difference(b, a)))
        self.assertEqual(xor(a, b), difference(union(a, b), intersection(a, b)))

        self.assertEqual(
            difference(bbox, union(a, b)),
            intersection(difference(bbox, a), difference(bbox, b)),
        )
        self.assertEqual(
            difference(bbox, intersection(a, b)),
            union(difference(bbox, a), difference(bbox, b)),
        )

    def test_15_normalize_vs_boolean_equivalence_and_idempotence(self):
        a = union(
            difference([_rect(0, 0, 8, 8)], [_rect(1, 1, 7, 7)]),
            [_rect(2, 2, 6, 6)],
        )
        b = difference(
            normalize([[(3, -1), (9, 3), (5, 9), (-1, 5)]]),
            [_rect(3, 3, 5, 5)],
        )
        rings_a = _all_rings_of(a)
        rings_b = _all_rings_of(b)

        u = union(a, b)
        x = xor(a, b)
        inter = intersection(a, b)
        assert_valid_multipolygon(self, u)
        assert_valid_multipolygon(self, x)
        assert_valid_multipolygon(self, inter)
        self.assertGreater(exact_area(inter), 0)
        self.assertGreater(exact_area(u), exact_area(x))
        self.assertEqual(exact_area(u) - exact_area(x), exact_area(inter))
        # Point (Fraction(5, 2), Fraction(5, 2)) is inside island [2,6]^2 of a AND inside b (outside b's hole [3,5]^2)
        self.assertEqual(point_in_multipolygon((Fraction(5, 2), Fraction(5, 2)), u), 1)
        self.assertEqual(point_in_multipolygon((Fraction(5, 2), Fraction(5, 2)), x), -1)

        self.assertEqual(normalize(rings_a + rings_b, "nonzero"), u)
        self.assertEqual(normalize(rings_a + rings_b, "evenodd"), x)
        rev_b = [list(reversed(r)) for r in rings_b]
        self.assertEqual(normalize(rings_a + rev_b, "nonzero"), x)

        self.assertEqual(normalize(_all_rings_of(u), "nonzero"), u)
        self.assertEqual(normalize(_all_rings_of(u), "evenodd"), u)
        self.assertEqual(normalize(_all_rings_of(x), "nonzero"), x)
        self.assertEqual(normalize(_all_rings_of(x), "evenodd"), x)

    def test_16_randomized_degenerate_grid_snapped_pairs_oracle(self):
        rng = random.Random(20260401)
        for idx in range(60):
            a = _make_grid_polygon(rng, grid_size=5)
            b = _make_grid_polygon(rng, grid_size=5)
            u = union(a, b)
            inter = intersection(a, b)
            d1 = difference(a, b)
            d2 = difference(b, a)
            xr = xor(a, b)

            for op_name, res in [("U", u), ("I", inter), ("D1", d1), ("D2", d2), ("X", xr)]:
                assert_valid_multipolygon(self, res, f"grid#{idx}.{op_name}")

            aa, ab = exact_area(a), exact_area(b)
            au, ai, ad1, ad2, ax = (
                exact_area(u),
                exact_area(inter),
                exact_area(d1),
                exact_area(d2),
                exact_area(xr),
            )
            self.assertEqual(au + ai, aa + ab, f"grid#{idx} inclusion-exclusion")
            self.assertEqual(ax, ad1 + ad2, f"grid#{idx} xor area")
            self.assertEqual(aa, ad1 + ai, f"grid#{idx} partition A area")
            self.assertEqual(union(d1, inter), a, f"grid#{idx} (A\\B)U(A&B)==A")
            self.assertEqual(union(d1, d2), xr, f"grid#{idx} (A\\B)U(B\\A)==A^B")
            self.assertEqual(union(b, a), u, f"grid#{idx} commutativity")

            a_wb = _prep_mp_bboxes(a)
            b_wb = _prep_mp_bboxes(b)
            for gx in range(5):
                for gy in range(5):
                    pt = (Fraction(gx) + Fraction(1, 2), Fraction(gy) + Fraction(1, 2))
                    in_a = _ref_point_in_mp_fast(pt, a_wb) == 1
                    in_b = _ref_point_in_mp_fast(pt, b_wb) == 1
                    self.assertEqual(point_in_multipolygon(pt, u) == 1, in_a or in_b)
                    self.assertEqual(point_in_multipolygon(pt, inter) == 1, in_a and in_b)
                    self.assertEqual(point_in_multipolygon(pt, d1) == 1, in_a and not in_b)
                    self.assertEqual(point_in_multipolygon(pt, xr) == 1, in_a != in_b)

    def test_17_randomized_oblique_rational_pairs_oracle(self):
        rng = random.Random(20260402)
        for idx in range(50):
            a = _make_random_oblique_mp(rng)
            b = _make_random_oblique_mp(rng)
            u = union(a, b)
            inter = intersection(a, b)
            d1 = difference(a, b)
            d2 = difference(b, a)
            xr = xor(a, b)

            for op_name, res in [("U", u), ("I", inter), ("D1", d1), ("D2", d2), ("X", xr)]:
                assert_valid_multipolygon(self, res, f"oblique#{idx}.{op_name}")

            self.assertEqual(exact_area(u) + exact_area(inter), exact_area(a) + exact_area(b))
            self.assertEqual(exact_area(xr), exact_area(d1) + exact_area(d2))
            self.assertEqual(union(d1, inter), a)
            self.assertEqual(union(d1, d2), xr)

            _assert_edge_normal_oracle(self, u, a, b, lambda x, y: x or y, f"oblique#{idx}.U", max_edges_per_ring=5)
            _assert_edge_normal_oracle(self, inter, a, b, lambda x, y: x and y, f"oblique#{idx}.I", max_edges_per_ring=5)
            _assert_edge_normal_oracle(self, xr, a, b, lambda x, y: x != y, f"oblique#{idx}.X", max_edges_per_ring=5)

    def test_18_randomized_triples_distributivity_and_associativity(self):
        rng = random.Random(20260403)
        for idx in range(20):
            if idx % 2 == 0:
                a = _make_grid_polygon(rng, grid_size=4)
                b = _make_grid_polygon(rng, grid_size=4)
                c = _make_grid_polygon(rng, grid_size=4)
            else:
                a = _make_random_oblique_mp(rng)
                b = _make_random_oblique_mp(rng)
                c = _make_random_oblique_mp(rng)

            lhs_dist = intersection(a, union(b, c))
            rhs_dist = union(intersection(a, b), intersection(a, c))
            assert_valid_multipolygon(self, lhs_dist, f"triple#{idx}.dist")
            self.assertEqual(lhs_dist, rhs_dist, f"triple#{idx} distributivity")

            lhs_xor = xor(xor(a, b), c)
            rhs_xor = xor(a, xor(b, c))
            assert_valid_multipolygon(self, lhs_xor, f"triple#{idx}.xor")
            self.assertEqual(lhs_xor, rhs_xor, f"triple#{idx} xor associativity")

            self.assertEqual(
                difference(a, union(b, c)),
                difference(difference(a, b), c),
                f"triple#{idx} diff over union",
            )

    def test_19_progressive_xor_cancellation_and_tiling(self):
        # 16-triangle exact triangulation of square frame [0,4]^2 minus hole [1,3]^2
        quads = [
            [(0, 0), (1, 0), (1, 1), (0, 1)],
            [(1, 0), (3, 0), (3, 1), (1, 1)],
            [(3, 0), (4, 0), (4, 1), (3, 1)],
            [(3, 1), (4, 1), (4, 3), (3, 3)],
            [(3, 3), (4, 3), (4, 4), (3, 4)],
            [(1, 3), (3, 3), (3, 4), (1, 4)],
            [(0, 3), (1, 3), (1, 4), (0, 4)],
            [(0, 1), (1, 1), (1, 3), (0, 3)],
        ]
        tris = []
        for q in quads:
            tris.append(normalize([[q[0], q[1], q[2]]]))
            tris.append(normalize([[q[0], q[2], q[3]]]))
        self.assertEqual(len(tris), 16)

        rng = random.Random(999)
        order1 = list(range(16))
        rng.shuffle(order1)

        reconstructed = []
        for idx in order1:
            reconstructed = union(reconstructed, tris[idx])
        assert_valid_multipolygon(self, reconstructed, "triangulation union")
        expected = difference([_rect(0, 0, 4, 4)], [_rect(1, 1, 3, 3)])
        self.assertEqual(reconstructed, expected)

        order2 = list(range(16))
        rng.shuffle(order2)
        acc_xor = []
        for idx in order1 + order2:
            acc_xor = xor(acc_xor, tris[idx])
        self.assertEqual(acc_xor, [])

        rem = reconstructed
        prev_area = exact_area(rem)
        for idx in order2:
            rem = difference(rem, tris[idx])
            assert_valid_multipolygon(self, rem, f"sub tri {idx}")
            new_area = exact_area(rem)
            self.assertLess(new_area, prev_area)
            prev_area = new_area
        self.assertEqual(rem, [])
        self.assertEqual(prev_area, Fraction(0))

    def test_20_stress_performance_20_overlapping_stars(self):
        # 20 overlapping 10-vertex non-convex star polygons (200 input edges, dozens of crossings)
        star_rings = []
        star_mps = []
        for i in range(20):
            cx = Fraction((i % 5) * 3, 2)
            cy = Fraction((i // 5) * 3, 2)
            ring = _make_oblique_star_ring(cx, cy, n_tips=5, r_outer=1.6, r_inner=0.7, phase_deg=i * 11)
            star_rings.append(ring)
            star_mps.append(normalize([ring], "nonzero"))

        t0 = time.perf_counter()
        acc_u = []
        acc_x = []
        for mp in star_mps:
            acc_u = union(acc_u, mp)
            acc_x = xor(acc_x, mp)
        batch_u = normalize(star_rings, "nonzero")
        batch_x = normalize(star_rings, "evenodd")
        elapsed = time.perf_counter() - t0

        self.assertLess(elapsed, 3.0, f"Stress test exceeded 3.0s budget: {elapsed:.2f}s")
        assert_valid_multipolygon(self, acc_u, "stress union")
        assert_valid_multipolygon(self, acc_x, "stress xor")
        self.assertEqual(acc_u, batch_u)
        self.assertEqual(acc_x, batch_x)
        self.assertGreater(exact_area(acc_u), exact_area(acc_x))
        self.assertGreater(exact_area(acc_x), 0)


if __name__ == "__main__":
    unittest.main()
''',
}

POLYGON_CSG_TASK = NativeTask(
    id="native/exact-polygon-csg",
    label="Motor CSG 2D Exacto-Racional · Booleanos, Winding & Degeneracias (Python)",
    category="Geometría Computacional & Algoritmos",
    runtime="python",
    summary=(
        "20 tests ocultos (incl. verificador geométrico independiente, float64-killer 10^9+10^-24, "
        "oráculo de 110 pares + 20 ternas aleatorias degeneradas y stress de 20 estrellas en <3s): "
        "union/intersection/difference/xor regularizados, normalize (nonzero/evenodd), "
        "pinches/checkerboard, cruces 5-way e islas anidadas de 3 niveles sobre fractions.Fraction."
    ),
    prompt=(
        "You are working on `geom`, a pure Python 3.12 (stdlib only) exact-rational 2D polygon "
        "Boolean CSG engine (`geom/types.py`, `geom/csg.py`, `geom/__init__.py`).\n\n"
        "Read `SPEC.md` completely and replace the naive bounding-box stub in `geom/csg.py` with a "
        "complete, exact-rational implementation satisfying every mathematical invariant and API contract:\n"
        "1. `normalize(rings, fill_rule='nonzero')` supporting `'nonzero'` and `'evenodd'` winding rules "
        "over arbitrary self-intersecting, multi-wound, overlapping, or spiky rings.\n"
        "2. Regularized Boolean operations `union`, `intersection`, `difference`, and `xor` returning "
        "unique canonical `MultiPolygon` outputs (strictly simple CCW outers, CW holes, no collinear "
        "vertices, canonical rotation/sorting, isolated-vertex pinch decomposition, arbitrary-depth "
        "islands inside holes, and elimination of 0D/1D whiskers).\n"
        "3. Exact `exact_area` and `point_in_multipolygon` (1 inside, 0 on boundary, -1 outside) over "
        "`int | Fraction | tuple[int, int]` inputs with exact `Fraction` outputs and zero floating-point "
        "precision loss on extreme rationals.\n"
        "4. Meet the performance target (< 3.0s on 20 overlapping non-convex star polygons).\n\n"
        "Verify thoroughly with `python -m unittest`."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
)
