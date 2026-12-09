"""Independent checks for dispatch. The runner injects this file only into its private evaluation copy."""

HIDDEN_CASES = r'''from collections import Counter
from copy import deepcopy
from functools import wraps
from hashlib import sha256
from itertools import product
import json
import os
from pathlib import Path
import random
import stat
import subprocess
import sys
import tempfile
import unittest

SINGLE_CASE = sys.argv[1] if __name__ == "__main__" and len(sys.argv) == 2 else None


def capture_package(root):
    """Freeze the submission before importing it. Never traverse a redirection."""
    files = {}

    def visit(entry):
        info = entry.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError(f"unsafe dispatch entry: {entry}")
        if stat.S_ISDIR(info.st_mode):
            for child in entry.iterdir():
                if child.name.lower() not in {"__pycache__", "_hidden_eval", "tests"}:
                    visit(child)
        elif stat.S_ISREG(info.st_mode):
            files[entry.relative_to(root)] = entry.read_bytes()
        else:
            raise ValueError(f"unsafe dispatch entry: {entry}")

    visit(root)
    return files


PACKAGE = capture_package(Path("dispatch"))
SYSTEM_ENV = {k: os.environ[k] for k in ("SYSTEMROOT", "WINDIR") if k in os.environ}
TEMP_ROOT = tempfile.gettempdir()


def cold_resume(blob, steps):
    bootstrap = """
import json, sys
sys.path.insert(0, ".")
from dispatch import Broker
b = Broker.restore(sys.stdin.buffer.read())
"""
    with tempfile.TemporaryDirectory(dir=TEMP_ROOT) as directory:
        for relative, content in PACKAGE.items():
            target = Path(directory) / "dispatch" / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(content)
        env = dict(SYSTEM_ENV, TEMP=directory, TMP=directory, TMPDIR=directory)
        child = subprocess.run([sys.executable, "-I", "-B", "-c", bootstrap + steps],
                               input=blob, cwd=directory, env=env, capture_output=True, timeout=10)
    if child.returncode or not child.stdout.strip():
        raise AssertionError("cold restore failed: " + " ".join(child.stderr.decode(errors="replace").split())[-500:])
    return json.loads(child.stdout.splitlines()[-1])


def plan(*args):
    from dispatch import plan as solve
    return solve(*args)


def start(*sources):
    from dispatch import Broker
    return Broker(list(sources) or ["A"])


def restore(blob):
    from dispatch import Broker
    return Broker.restore(blob)


def frame(i, *command, src="A", t=None, key=None, needs=None):
    token = None if command[0] == "mark" else (key or f"{src}-{i}")
    return [src, i, needs or {}, t or i, token, list(command)]


def apply(b, *commands, first=1):
    return [b.offer(frame(i, *command))[0][2] for i, command in enumerate(commands, first)]


def order(name, deadline=100, sku="x"):
    return ["order", name, deadline, [{sku: 0}]]


def bounded(case):
    # An exponential search on one large input must not erase the other 31 scores.
    @wraps(case)
    def run(self):
        if SINGLE_CASE:
            return case(self)
        name = type(self).__name__ + "." + case.__name__
        child = subprocess.run([sys.executable, "-I", "-B", __file__, name],
                               capture_output=True, timeout=8)
        if child.returncode or child.stdout.splitlines()[-1:] != [f"verified {name}".encode()]:
            # Keep nested unittest summaries out of the runner's line-based parser.
            self.fail(" ".join(child.stderr.decode(errors="replace").split())[-500:])
    return run


class Planning(unittest.TestCase):
    def test_substitute_scarce_stock(self):
        free = {"x": 2, "y": 1}
        lines = [{"x": 0, "y": 2}, {"x": 0}, {"x": 0}]
        original = deepcopy((free, lines))
        self.assertEqual(plan(free, lines), ["y", "x", "x"])
        self.assertEqual((free, lines), original)
        self.assertIsNone(plan(free, lines + [{"y": 9}]))

    def test_global_cost(self):
        lines = [{"a": 1, "b": 5}, {"a": 0, "c": 7}, {"b": 0, "c": 1}]
        self.assertEqual(plan(dict.fromkeys("abc", 1), lines), ["b", "a", "c"])
        huge = 10**15
        self.assertEqual(plan({"a": 1, "z": 10**5},
                              [{"a": huge - 1, "z": huge}, {"a": 0, "z": 2}]), ["z", "a"])

    @bounded
    def test_cost_then_lexicographic(self):
        lines = [{"z": 0, "a": 5}, {"a": 5, "z": 0}, {"z": 0, "b": 5}]
        self.assertEqual(plan({"z": 1, "b": 1, "a": 2}, lines), ["a", "a", "z"])
        names = ["s2", "s10", "s1", "s0"]
        self.assertEqual(plan(dict.fromkeys(names, 16), [dict.fromkeys(names, 1) for _ in range(64)]),
                         sorted(names * 16))

    def test_small_exhaustion(self):
        # Enumerate feasible tuples independently, including zero supply and tied penalties.
        rng = random.Random(717)
        for _ in range(48):
            free = {s: rng.randrange(3) for s in "abcd"}
            lines = [{s: rng.randrange(4) for s in rng.sample("abcd", rng.randint(1, 3))}
                     for _ in range(rng.randint(1, 6))]
            choices = ((sum(line[s] for line, s in zip(lines, pick)), pick)
                       for pick in product(*lines) if Counter(pick) <= Counter(free))
            best = min(choices, default=None)
            self.assertEqual(plan(free, lines), None if best is None else list(best[1]))

    @bounded
    def test_dense_assignment(self):
        # In a full matching every column price is paid once. Only the planted
        # permutation has zero surcharge on every row, regardless of greedy prices.
        names = [f"s{i:02}" for i in range(64)]
        target = names.copy()
        random.Random(349).shuffle(target)
        lines = [{s: 1000 * j + int(s != wanted) for j, s in enumerate(names)} for wanted in target]
        self.assertEqual(plan(dict.fromkeys(names, 1), lines), target)

    @bounded
    def test_large_bottleneck(self):
        names = [f"s{i:02}" for i in range(64)]
        lines = [dict.fromkeys(names[:40], 1) for _ in range(41)]
        lines += [dict.fromkeys(names, 0) for _ in range(23)]
        self.assertIsNone(plan(dict.fromkeys(names, 1), lines))


class Ingestion(unittest.TestCase):
    def test_receive(self):
        b = start("B", "A")
        self.assertEqual(b.offer(frame(1, "stock", "a", 4)), [["A", 1, "stocked"]])
        self.assertEqual(b.offer(frame(1, "stock", "a", 7, src="B")), [["B", 1, "stocked"]])
        self.assertEqual(b.view(), {"free": {"a": 11}, "orders": {}, "marks": {"A": 0, "B": 0},
                                    "offsets": {"A": 1, "B": 1}})

    def test_gap_redelivery(self):
        b = start("A", "B")
        later = frame(2, "stock", "a", 5)
        self.assertEqual(b.offer(later), [])
        self.assertEqual(b.offer(deepcopy(later)), [])
        self.assertEqual(b.offer(frame(1, "stock", "a", 3, src="B")), [["B", 1, "stocked"]])
        self.assertEqual(b.offer(frame(1, "stock", "a", 1)), [["A", 1, "stocked"], ["A", 2, "stocked"]])
        self.assertEqual(b.offer(frame(2, "stock", "a", 100)), [])
        self.assertEqual(b.view()["free"], {"a": 9})

    def test_causal_diamond(self):
        b = start("Z", "D", "C", "B", "A")
        for src, deps in [("D", {"B": 1, "C": 1}), ("C", {"Z": 1}),
                          ("A", {"B": 1}), ("B", {"Z": 1})]:
            self.assertEqual(b.offer(frame(1, "stock", "x", 1, src=src, needs=deps)), [])
        self.assertEqual(b.offer(frame(1, "stock", "x", 1, src="Z")),
                         [[s, 1, "stocked"] for s in "ZBACD"])
        self.assertEqual(b.view()["free"], {"x": 5})

    def test_dependency_cycle(self):
        b = start("A", "B", "C")
        b.offer(frame(1, "stock", "x", 9, needs={"B": 1}))
        b.offer(frame(1, "stock", "x", 9, src="B", needs={"A": 1}))
        b.offer(frame(2, "stock", "x", 7))
        self.assertEqual(b.offer(frame(1, "stock", "x", 1, src="C")), [["C", 1, "stocked"]])
        self.assertEqual(b.view()["offsets"], {"A": 0, "B": 0, "C": 1})
        self.assertEqual(b.view()["free"], {"x": 1})

    def test_pending_conflict(self):
        b = start()
        pending = frame(2, *order("o"))
        b.offer(pending)
        pending[-1][-1][0]["y"] = 1
        with self.assertRaises(ValueError):
            b.offer(pending)
        self.assertEqual(b.offer(frame(1, "stock", "y", 1)), [["A", 1, "stocked"], ["A", 2, "waiting"]])
        self.assertEqual(b.view()["free"], {"y": 1})

    def test_logical_retries(self):
        b = start("B", "A")
        self.assertEqual(b.offer(frame(1, "stock", "x", 2, key="k", needs={"B": 1})), [])
        self.assertEqual(b.offer(frame(1, "stock", "x", 2, src="B", key="k")),
                         [["B", 1, "stocked"], ["A", 1, "duplicate"]])
        self.assertEqual(b.offer(frame(2, "stock", "x", 3, t=1, key="k")), [["A", 2, "conflict"]])
        self.assertEqual(b.offer(frame(2, "stock", "x", 3, src="B", key="k", needs={"A": 2})),
                         [["B", 2, "stocked"]])
        self.assertEqual(b.view()["free"], {"x": 5})

    def test_rejected_claim(self):
        b = start()
        self.assertEqual(apply(b, ["ship", "o"], ["stock", "x", 1], order("o"), order("o")),
                         ["rejected", "stocked", "held", "rejected"])
        self.assertEqual(b.offer(frame(5, "ship", "o", key="A-1", t=1)), [["A", 5, "duplicate"]])
        self.assertEqual(b.offer(frame(6, "cancel", "o", key="A-1", t=1)), [["A", 6, "conflict"]])
        self.assertEqual(b.view()["orders"], {"o": [100, ["x"]]})
        self.assertEqual(b.poll(5), [[1, "o", "held", ["x"]]])


class Reservations(unittest.TestCase):
    def test_exact_reservations_ship(self):
        b = start()
        lines = [{"a": 0, "b": 2}, {"a": 0, "b": 8}]
        self.assertEqual(apply(b, ["stock", "a", 1], ["stock", "b", 1],
                               ["order", "o", 10, lines], ["ship", "o"], ["cancel", "o"]),
                         ["stocked", "stocked", "held", "shipped", "rejected"])
        self.assertEqual(b.view()["free"], {})
        self.assertEqual(b.view()["orders"], {})
        self.assertEqual(b.poll(3), [[1, "o", "held", ["b", "a"]], [2, "o", "shipped", ["b", "a"]]])

    def test_skip_unfillable(self):
        b = start()
        self.assertEqual(apply(b, ["order", "big", 12, [{"x": 0}, {"y": 1}]], order("small"),
                               ["stock", "x", 1], ["stock", "y", 1]),
                         ["waiting", "waiting", "stocked", "stocked"])
        self.assertEqual(b.view()["free"], {"y": 1})
        self.assertEqual(b.view()["orders"], {"big": [12, None], "small": [100, ["x"]]})
        self.assertEqual(b.poll(4), [[1, "big", "waiting", None], [2, "small", "waiting", None],
                                    [3, "small", "held", ["x"]]])

    def test_priority_on_release(self):
        b = start()
        apply(b, ["stock", "x", 1], order("held"))
        b.offer(frame(3, *order("z"), t=8))
        b.offer(frame(4, *order("a"), t=4))
        self.assertEqual(b.offer(frame(5, "cancel", "held")), [["A", 5, "cancelled"]])
        self.assertEqual(b.view()["orders"], {"z": [100, ["x"]], "a": [100, None]})
        self.assertEqual(b.poll(10)[-2:], [[4, "held", "cancelled", ["x"]], [5, "z", "held", ["x"]]])

    def test_waiting_cancellation(self):
        b = start()
        self.assertEqual(apply(b, order("o"), ["ship", "o"], ["cancel", "o"], ["stock", "x", 1],
                               order("o"), ["ship", "o"], ["ship", "o"]),
                         ["waiting", "rejected", "cancelled", "stocked", "held", "shipped", "rejected"])
        self.assertEqual(b.poll(9), [[1, "o", "waiting", None], [2, "o", "cancelled", None],
                                    [3, "o", "held", ["x"]], [4, "o", "shipped", ["x"]]])
        self.assertEqual(b.view()["free"], {})

    def test_watermark(self):
        b = start("A", "B")
        b.offer(frame(1, "stock", "x", 2, t=5, key="k"))
        self.assertEqual(b.offer(frame(2, "mark", t=5)), [["A", 2, "marked"]])
        self.assertEqual(b.offer(frame(3, "mark", t=5)), [["A", 3, "stale"]])
        self.assertEqual(b.offer(frame(4, "mark", t=3)), [["A", 4, "stale"]])
        self.assertEqual(b.offer(frame(5, "stock", "x", 2, t=5, key="k")), [["A", 5, "late"]])
        self.assertEqual(b.offer(frame(6, "stock", "x", 4, t=1, key="new")), [["A", 6, "late"]])
        self.assertEqual(b.offer(frame(1, "stock", "x", 2, t=5, src="B", key="k")), [["B", 1, "duplicate"]])
        self.assertEqual(b.offer(frame(2, "stock", "x", 4, t=1, src="B", key="new")), [["B", 2, "stocked"]])
        self.assertEqual(b.view()["free"], {"x": 6})
        self.assertEqual(b.view()["marks"], {"A": 5, "B": 0})

    def test_atomic_expiry(self):
        b = start()
        apply(b, ["stock", "x", 1], order("z", 7), order("a", 8), order("b", 7), order("c", 12))
        self.assertEqual(b.offer(frame(6, "mark", t=8)), [["A", 6, "marked"]])
        self.assertEqual(b.poll(12)[4:], [[5, "b", "expired", None], [6, "z", "expired", ["x"]],
                                          [7, "a", "expired", None], [8, "c", "held", ["x"]]])
        self.assertEqual(b.view()["orders"], {"c": [12, ["x"]]})
        self.assertEqual(b.view()["free"], {})

    def test_staggered_expiry(self):
        b = start("A", "B")
        apply(b, ["stock", "x", 1], order("held", 6), order("waiting", 10))
        b.offer(frame(5, "mark", t=20))
        b.offer(frame(1, "mark", src="B", t=6))
        self.assertEqual(b.view()["orders"]["held"], [6, ["x"]])
        self.assertEqual(b.offer(frame(4, "mark", t=5)), [["A", 4, "marked"], ["A", 5, "marked"]])
        self.assertEqual(b.view()["orders"], {"waiting": [10, ["x"]]})
        b.offer(frame(2, "mark", src="B", t=10))
        self.assertEqual(b.view()["orders"], {})
        self.assertEqual(b.view()["free"], {"x": 1})
        self.assertEqual(b.poll(10)[-1], [5, "waiting", "expired", ["x"]])


class Delivery(unittest.TestCase):
    def test_delivery(self):
        b = start()
        apply(b, ["stock", "x", 2], order("a"), order("b"), ["ship", "a"])
        self.assertEqual(b.poll(2), [[1, "a", "held", ["x"]], [2, "b", "held", ["x"]]])
        self.assertEqual(b.poll(1), [[1, "a", "held", ["x"]]])
        self.assertIsNone(b.ack(2))
        b.ack(2)
        b.ack(0)
        b.offer(frame(5, "ship", "b"))
        self.assertEqual(b.poll(5), [[3, "a", "shipped", ["x"]], [4, "b", "shipped", ["x"]]])
        b.ack(4)
        self.assertEqual(b.poll(1), [])

    def test_ack_frontier(self):
        b = start()
        apply(b, ["stock", "x", 2], order("a"), order("b"))
        with self.assertRaises(ValueError):
            b.ack(1)
        b.poll(1)
        with self.assertRaises(ValueError):
            b.ack(2)
        self.assertEqual(b.poll(1), [[1, "a", "held", ["x"]]])
        b.ack(1)
        self.assertEqual(b.poll(3), [[2, "b", "held", ["x"]]])

    def test_value_isolation(self):
        b = start()
        apply(b, ["stock", "x", 2], order("o"))
        snap = b.view()
        snap["orders"]["o"][1][0] = "bad"
        snap["free"]["x"] = 99
        snap["offsets"]["A"] = 50
        b.poll(1)[0][3].clear()
        self.assertEqual(b.poll(1), [[1, "o", "held", ["x"]]])
        self.assertEqual(b.view()["orders"], {"o": [100, ["x"]]})
        self.assertEqual(b.view()["free"], {"x": 1})
        self.assertEqual(b.offer(frame(3, "ship", "o")), [["A", 3, "shipped"]])


class Recovery(unittest.TestCase):
    def test_checkpoint_wire(self):
        b = start()
        apply(b, ["stock", "x", 2], order("o"))
        blob = b.checkpoint()
        self.assertIsInstance(blob, bytes)
        self.assertEqual(blob[:4], b"FR1\n")
        self.assertEqual(blob[4:36], sha256(blob[36:]).digest())
        self.assertIsInstance(json.loads(blob[36:].decode("utf-8")), dict)
        self.assertEqual(blob, b.checkpoint())
        left, right = restore(blob), restore(blob)
        self.assertEqual(left.checkpoint(), blob)
        left.offer(frame(3, "ship", "o"))
        right.offer(frame(3, "cancel", "o"))
        self.assertEqual(left.view()["free"], {"x": 1})
        self.assertEqual(right.view()["free"], {"x": 2})
        self.assertEqual(b.view()["orders"], {"o": [100, ["x"]]})

    def test_corruption(self):
        b = start()
        apply(b, ["stock", "x", 1], order("a"))
        blob = b.checkpoint()
        self.assertEqual(restore(blob).view(), b.view())
        damaged = [b"", blob[:3], blob[:28], blob[:-1], blob + b" ", b"BAD!" + blob[4:]]
        for i in (7, 32, 37, len(blob) - 1):
            damaged.append(blob[:i] + bytes([blob[i] ^ 1]) + blob[i + 1:])
        for payload in (b"[1]", b"{", b"{}\n{}", b"\xff"):
            damaged.append(b"FR1\n" + sha256(payload).digest() + payload)
        for sample in damaged:
            with self.assertRaises(ValueError):
                restore(sample)

    def test_pending_restart(self):
        b = start("A", "B")
        b.offer(frame(2, "stock", "x", 3))
        b.offer(frame(1, *order("o"), src="B", needs={"A": 2}))
        r = restore(b.checkpoint())
        with self.assertRaises(ValueError):
            r.offer(frame(2, "stock", "x", 4))
        self.assertEqual(r.offer(frame(1, "stock", "x", 1)),
                         [["A", 1, "stocked"], ["A", 2, "stocked"], ["B", 1, "held"]])
        self.assertEqual(r.view()["free"], {"x": 3})
        self.assertEqual(r.poll(3), [[1, "o", "held", ["x"]]])

    def test_retry_restart(self):
        b = start("A", "B")
        apply(b, ["ship", "o"], ["stock", "x", 1], order("o"))
        b.offer(frame(4, "mark", t=10))
        r = restore(b.checkpoint())
        self.assertEqual(r.offer(frame(1, "ship", "o", key="A-1", src="B")), [["B", 1, "duplicate"]])
        self.assertEqual(r.offer(frame(2, "stock", "x", 2, key="A-2", src="B")), [["B", 2, "conflict"]])
        self.assertEqual(r.offer(frame(5, "ship", "o", t=9)), [["A", 5, "late"]])
        self.assertEqual(r.view()["orders"], {"o": [100, ["x"]]})
        self.assertEqual(r.view()["free"], {})

    def test_queue_restart(self):
        b = start("B", "A")
        apply(b, ["stock", "x", 1], order("original", 9),
              ["order", "z", 15, [{"x": 1, "y": 3}]], order("a", 15))
        b.offer(frame(5, "mark", t=20))
        r = restore(b.checkpoint())
        r.offer(frame(1, "mark", t=9, src="B"))
        self.assertEqual(r.view()["orders"], {"z": [15, ["x"]], "a": [15, None]})
        r = restore(r.checkpoint())
        r.offer(frame(2, "mark", t=15, src="B"))
        self.assertEqual(r.view()["orders"], {})
        self.assertEqual(r.view()["free"], {"x": 1})
        self.assertEqual(r.poll(9)[-2:], [[6, "a", "expired", None], [7, "z", "expired", ["x"]]])

    def test_outbox_restart(self):
        b = start()
        apply(b, ["stock", "x", 2], order("a"), order("b"), ["ship", "a"])
        b.poll(2)
        b.ack(1)
        r = restore(b.checkpoint())
        with self.assertRaises(ValueError):
            r.ack(3)
        r.ack(2)
        self.assertEqual(r.poll(4), [[3, "a", "shipped", ["x"]]])
        r.ack(3)
        r = restore(r.checkpoint())
        r.offer(frame(5, "ship", "b"))
        self.assertEqual(r.poll(4), [[4, "b", "shipped", ["x"]]])

    def test_cold_restart(self):
        b = start("A", "B")
        apply(b, ["stock", "x", 1], order("early", 7), order("later", 9))
        b.offer(frame(4, "mark", t=10))
        b.offer(frame(2, "ship", "later", src="B", t=8))
        b.poll(1)
        resumed = cold_resume(b.checkpoint(), """
b.ack(1)
out = b.offer(["B", 1, {}, 7, None, ["mark"]])
print(json.dumps([out, b.view(), b.poll(10)]))
""")
        self.assertEqual(resumed, [
            [["B", 1, "marked"], ["B", 2, "shipped"]],
            {"marks": {"A": 10, "B": 7}, "offsets": {"A": 4, "B": 2}, "free": {}, "orders": {}},
            [[2, "later", "waiting", None], [3, "early", "expired", ["x"]],
             [4, "later", "held", ["x"]], [5, "later", "shipped", ["x"]]]])

    def test_bounded_checkpoint(self):
        b = start("A", "B")
        for i in range(1, 2049):
            key = sha256(str(i).encode()).hexdigest()
            b.offer(frame(i, "stock", "x", 1, key=key))
        b.offer(frame(2049, "mark", t=2100))
        b.offer(frame(1, "mark", src="B", t=2100))
        blob = b.checkpoint()
        self.assertLessEqual(len(blob), 4096)
        resumed = cold_resume(blob, """
late = b.offer(["B", 2, {}, 2000, "B-2", ["stock", "x", 10]])
fresh = b.offer(["A", 2050, {}, 2101, "A-2050", ["stock", "x", 2]])
print(json.dumps([late, fresh, b.view(), b.poll(1)]))
""")
        self.assertEqual(resumed, [
            [["B", 2, "late"]], [["A", 2050, "stocked"]],
            {"offsets": {"A": 2050, "B": 2}, "marks": {"A": 2100, "B": 2100},
             "free": {"x": 2050}, "orders": {}}, []])

    def test_interleaved_replay(self):
        # Each frame depends on its predecessor. Arrival permutations with duplicates
        # and restarts must yield this same independently constructed commit history.
        frames, outcomes, notices = [], [], []
        counts = dict.fromkeys("ABC", 0)

        def add(src, t, command, outcome, key=None):
            needs = {frames[-1][0]: frames[-1][1]} if frames else {}
            counts[src] += 1
            frames.append(frame(counts[src], *command, src=src, t=t, key=key, needs=needs))
            outcomes.append([src, counts[src], outcome])

        for i in range(24):
            t = i * 10 + 1
            hold = ["order", "one", t + 4, [{"x": 0, "y": 1}, {"x": 0}]]
            wait = ["order", "two", t + 9, [{"x": 0}, {"y": 0}]]
            add("B", t, ["stock", "x", 1], "stocked")
            add("C", t, ["stock", "y", 1], "stocked")
            add("A", t, hold, "held", "sale")
            add("C", t, wait, "waiting")
            add("B", t, hold, "duplicate", "sale")
            for src in "BAC":
                add(src, t + 4, ["mark"], "marked")
            add("A", t + 5, ["ship", "two"], "shipped")
            for oid, state, allocation in [
                ("one", "held", ["y", "x"]), ("two", "waiting", None), ("one", "expired", ["y", "x"]),
                ("two", "held", ["x", "y"]), ("two", "shipped", ["x", "y"]),
            ]:
                notices.append([len(notices) + 1, oid, state, allocation])

        for seed in (197, 2301, 7009):
            rng = random.Random(seed)
            b = start("C", "A", "B")
            actual, delivered = [], []
            for base in range(0, len(frames), 27):
                chunk = frames[base:base + 27]
                arrivals = chunk + rng.sample(chunk, 6)
                rng.shuffle(arrivals)
                for j, event in enumerate(arrivals):
                    actual.extend(b.offer(deepcopy(event)))
                    if j in (7, 19):
                        b = restore(b.checkpoint())
                batch = b.poll(11)
                self.assertEqual(batch, notices[len(delivered):len(delivered) + 11])
                delivered.extend(batch)
                b.ack(batch[-1][0])
            self.assertEqual(actual, outcomes)
            self.assertEqual(delivered + b.poll(100), notices)
            self.assertEqual(b.view(), {"free": {}, "orders": {}, "offsets": counts,
                                        "marks": dict.fromkeys("ABC", 235)})


if __name__ == "__main__":
    sys.path.insert(0, ".")
    report = unittest.main(verbosity=2, exit=False).result
    if not report.wasSuccessful() or report.skipped or report.expectedFailures:
        sys.exit(1)
    if SINGLE_CASE and report.testsRun == 1:
        print(f"verified {SINGLE_CASE}")
'''
