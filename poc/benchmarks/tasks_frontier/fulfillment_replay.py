"""Native fulfillment service repair task. Only the public project is staged for the agent."""

from __future__ import annotations

import re

from ..task_spec import NativeTask
from .fulfillment_cases import HIDDEN_CASES


_SPEC = r"""# Dispatch service v1

Our single-feed prototype oversells substitutes, ships twice after retries and loses
reservations when it restarts. Repair the package under dispatch/ using only the
Python 3.12 standard library. Keep the public imports "from dispatch import plan, Broker".
Everything runs in memory. There is no external database, clock, network or file store.
All inputs and returned views/notifications are independent values. Do not mutate
inputs, retain caller-owned mutable state, or expose internal objects.

## Planning one order

plan(free, lines) returns a list of SKU strings in line order, or None if infeasible.
Each line is a nonempty dict mapping acceptable SKUs to nonnegative integer penalties.
Supply exactly one unit per line. Across the order, use each SKU at most free.get(sku, 0)
times. First minimize the SUM of penalties. Break ties by the lexicographically smallest
tuple of SKU strings in original line order (ordinary Python string order).
For example, plan({"a":1,"b":1}, [{"a":0,"b":3},{"a":1}]) == ["b","a"].
Support 1..64 lines, up to 64 distinct SKUs per plan, stock up to 10**5 per SKU and
penalties up to 10**15. Dense feasible and infeasible instances occur. Each large
planning scenario runs in its own process with an 8-second limit.

## Delivery protocol

Broker(sources) starts empty. Sources is a nonempty list of distinct partition names.
Each source's committed offset and watermark start at zero. All calls are sequential.
offer(frame) takes a JSON array [source, offset, needs, time, key, command].
Offsets and times are positive integers. The needs dict maps known sources to required
committed offsets. The key is a string except on watermark frames. Names are nonempty
ASCII strings. Input shapes, types and bounds are valid unless specified below.

* An offset at or below that source's committed offset is ignored, even if changed.
  Buffer any other position once. An identical buffered copy is a no-op. Different
  content at the same buffered position raises ValueError without changing any state.
* Drain to a fixed point after each arrival. A buffered frame is ready only if it is
  the next offset of its source AND every offset in needs has committed. Commit ONE
  ready frame from the lexicographically smallest ready source, then recompute.
  Missing offsets or cycles block only affected streams. Never synthesize a gap.
* Return [[source, offset, outcome], ...] in this call's commit order (possibly []).
  Every outcome advances its offset, even rejection, conflict or duplicate.
* A watermark has key None and command ["mark"]. If time is at or below that source's
  watermark, return "stale" for it. Otherwise set that watermark to time ("marked").
  The global closed time is the MINIMUM watermark, including untouched sources.
* For other frames, check lateness FIRST. If time <= this source's watermark, commit
  "late" without claiming a key. Otherwise (time, key) identifies a command globally.
  The first COMMIT claims it, including rejected operations. A later claim with the
  same command is "duplicate", a different command is "conflict". Neither runs again.
  Source, offset and needs are not part of the command. Once global time closes a
  timestamp, all its keys can be forgotten. Event time need not follow arrival order.

## Stock, reservations and notifications

* ["stock", sku, units] adds positive units to free stock ("stocked"). Then promote.
* ["order", order_id, deadline, lines] requires a currently unused order_id. The
  deadline is guaranteed greater than the frame's time. Use the exact plan above.
  If possible, allocate all units immediately ("held"). Otherwise keep the entire
  order waiting without taking stock ("waiting"). Notify the resulting state.
* ["ship", order_id] requires a held order. Remove it permanently, consuming its
  allocation ("shipped"). ["cancel", order_id] removes a held or waiting order,
  returning any allocation ("cancelled"). Notify removal before promoting on cancel.
  A removed order_id may be reused by a fresh command. A failed requirement commits
  "rejected" without a notification or business change.
* When global closed time increases, remove ALL orders with deadline <= closed time,
  including waiting orders. Release any held units and notify "expired" in ascending
  (deadline, order_id) order. Only AFTER this whole group is gone, promote.
* Promotion scans surviving waiting orders in original acceptance (commit) order.
  For each, recompute the best complete plan against current free stock. Skip infeasible
  orders, reserve for feasible ones and notify "held". Never reassign a held order.
* view() returns exactly {"offsets":{source:offset,...}, "marks":{source:time,...},
  "free":{sku:positive_units,...}, "orders":{order_id:[deadline, allocation],...}}.
  Both source maps include every source. An allocation is a list of SKUs or None
  while waiting. Only live orders appear. Omit zero stock.

poll(limit) returns the oldest up to limit unacknowledged notifications, without
removing them. Each is [serial, order_id, state, allocation]. Serials start at 1 and
increase by one, without reuse. For removal use the allocation just before removal.
Only the transitions explicitly listed above notify. limit is a positive integer.
ack(serial) acknowledges through that serial inclusively, returning None. A repeat
or smaller acknowledgment (including zero) is a no-op. A serial above the highest
ever returned by poll raises ValueError and changes nothing.

Example using b = Broker(["A","B"])
  b.offer(["A",2,{},3,"sale",["order","o",9,[{"x":0}]]]) == []
  b.offer(["A",1,{},2,"in",["stock","x",1]]) == [["A",1,"stocked"],["A",2,"held"]]
  b.poll(1) == [[1,"o","held",["x"]]]
  b.offer(["B",1,{"A":2},3,"sale",["order","o",9,[{"x":0}]]]) == [["B",1,"duplicate"]]

## Recovery

checkpoint() returns deterministic bytes of the form
b"FR1\n" + hashlib.sha256(payload).digest() + payload,
where payload is a UTF-8 JSON object of your design. Repeated checkpoints
of unchanged state, including immediately after restore, must be byte-identical.
Broker.restore(blob) returns an independent broker. Reject damaged headers, truncation,
checksum mismatch, trailing bytes and invalid JSON/non-object payloads with ValueError.
Only restore your own intact valid states. No executable serialization. A new interpreter
with just the package and these bytes must resume all behavior, including gaps, retry
claims, waiting priority, unacknowledged deliveries and acknowledgment limits.
Compact closed history: with two sources, one stocked SKU, and no orders, buffered
frames, unacknowledged notifications or unclosed claims, fit within 4096 bytes after
thousands of commits. The compact checkpoint must still support exact continuation.

Run python -B -m unittest tests/test_smoke.py. The starter passes only basic examples.
"""


_WORKSPACE = {
    "SPEC.md": _SPEC,
    "dispatch/__init__.py": '''from .broker import Broker
from .planner import plan
''',
    "dispatch/planner.py": '''"""Current picker takes each line's cheapest available option."""


def plan(free, lines):
    left = free.copy()
    result = []
    for line in lines:
        available = [sku for sku in line if left.get(sku, 0)]
        if not available:
            return None
        sku = min(available, key=lambda name: (line[name], name))
        left[sku] -= 1
        result.append(sku)
    return result
''',
    "dispatch/outbox.py": '''"""In-memory notification queue used by the prototype."""


class Outbox:
    def __init__(self):
        self.rows = []

    def emit(self, order, state, allocation):
        self.rows.append([len(self.rows) + 1, order, state, allocation])

    def poll(self, limit):
        return self.rows[:limit]

    def ack(self, serial):
        self.rows = [row for row in self.rows if row[0] > serial]
''',
    "dispatch/broker.py": '''"""First deployment assumed one reliable producer and no restarts."""

from .outbox import Outbox
from .planner import plan


class Broker:
    def __init__(self, sources):
        self.offsets = dict.fromkeys(sources, 0)
        self.marks = dict.fromkeys(sources, 0)
        self.free = {}
        self.orders = {}
        self.outbox = Outbox()

    def offer(self, frame):
        src, offset, needs, time, key, command = frame
        self.offsets[src] = offset
        return [[src, offset, self._apply(command)]]

    def _apply(self, command):
        match command:
            case ["stock", sku, count]:
                self.free[sku] = self.free.get(sku, 0) + count
                return "stocked"
            case ["order", oid, deadline, lines]:
                chosen = plan(self.free, lines)
                if chosen is None:
                    return "rejected"
                for sku in chosen:
                    self.free[sku] -= 1
                    if not self.free[sku]:
                        del self.free[sku]
                self.orders[oid] = [deadline, chosen]
                self.outbox.emit(oid, "held", chosen)
                return "held"
            case ["ship", oid] if oid in self.orders:
                _, allocation = self.orders.pop(oid)
                self.outbox.emit(oid, "shipped", allocation)
                return "shipped"
        return "rejected"

    def poll(self, limit):
        return self.outbox.poll(limit)

    def ack(self, serial):
        self.outbox.ack(serial)

    def view(self):
        return {"offsets": self.offsets, "marks": self.marks,
                "free": self.free, "orders": self.orders}

    def checkpoint(self):
        raise NotImplementedError

    @classmethod
    def restore(cls, blob):
        raise NotImplementedError
''',
    "tests/__init__.py": "",
    "tests/test_smoke.py": '''import unittest

from dispatch import Broker, plan


class Smoke(unittest.TestCase):
    def test_cheapest(self):
        self.assertEqual(plan({"x": 1, "y": 1}, [{"x": 2, "y": 1}]), ["y"])

    def test_single_sale(self):
        b = Broker(["west"])
        b.offer(["west", 1, {}, 2, "in", ["stock", "x", 1]])
        b.offer(["west", 2, {}, 3, "hold", ["order", "o", 8, [{"x": 0}]]])
        self.assertEqual(b.view()["orders"], {"o": [8, ["x"]]})
        b.offer(["west", 3, {}, 4, "out", ["ship", "o"]])
        self.assertEqual(b.view()["orders"], {})
        self.assertEqual(b.poll(5), [[1, "o", "held", ["x"]], [2, "o", "shipped", ["x"]]])
''',
}


FULFILLMENT_REPLAY_TASK = NativeTask(
    id="native/fulfillment-replay-v1",
    label="Reservas y despachos con eventos fuera de orden (Python)",
    category="Sistemas distribuidos",
    runtime="python",
    summary=(
        "32 pruebas ocultas de asignación óptima de stock, causalidad, reintentos, vencimientos, "
        "confirmación de entregas y recuperación en un proceso nuevo."
    ),
    prompt=(
        "Repair the multi-source order fulfillment service in dispatch/. Read SPEC.md for the complete "
        "contract. Preserve its public API and implement exact substitute planning, causal ingestion, "
        "reservation expiry, reliable notifications and compact restartable checkpoints. "
        "Use only the Python 3.12 standard library. Add regression tests and run the public suite."
    ),
    workspace_files=_WORKSPACE,
    hidden_files={"_hidden_eval/test_fulfillment.py": HIDDEN_CASES},
    test_command=("python", "-I", "-B", "_hidden_eval/test_fulfillment.py"),
    required_unittests=tuple(re.findall(r"(?m)^    def (test_\w+)\(self\):$", HIDDEN_CASES)),
)
