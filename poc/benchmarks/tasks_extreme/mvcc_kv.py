"""Extreme native benchmark 1: Serializable Snapshot Isolation (SSI) MVCC KV Store + WAL + Compaction (Python)."""

from __future__ import annotations

from ..tasks_large import LargeNativeTaskSpec

_WORKSPACE: dict[str, str] = {
    "README.md": """# MVCC Serializable KV Engine

Pure Python 3.12 (stdlib only) multi-version transactional key-value store with
Serializable Snapshot Isolation (SSI), range scans, nested savepoints, CRC32-framed
write-ahead logging (WAL), and snapshot-safe compaction.

Run public smoke tests:
```
python -m unittest tests/test_smoke.py
```

Read `SPEC.md` carefully before making changes.
""",
    "SPEC.md": """# Engineering Specification: Serializable MVCC KV Store, WAL & Compaction

Implement the transactional key-value engine in `kvstore/` using ONLY the Python 3.12 standard library.
Keep all public classes and method signatures in `kvstore/__init__.py`, `kvstore/errors.py`,
`kvstore/wal.py`, and `kvstore/engine.py` compatible with this specification.

---

## 1. Public API (`KVEngine` & `Transaction`)

- `KVEngine(wal_path: str | Path)`:
  - Opens (or creates) a durable database backed by `wal_path`.
  - On startup, recovers all committed transactions from `wal_path` (see Section 4).
  - Supports context manager protocol (`__enter__`, `__exit__`) and `close()`.
- `engine.begin(read_only: bool = False) -> Transaction`:
  - Starts a transaction with a consistent MVCC snapshot at the latest committed timestamp.
- `tx.get(key: str) -> str | None`:
  - Returns the transaction's own uncommitted write if present (`None` if deleted by `tx`),
    otherwise the latest committed version visible at `tx`'s snapshot timestamp.
  - Raises `TransactionError` if `tx` is already committed or aborted.
- `tx.put(key: str, value: str) -> None` / `tx.delete(key: str) -> None`:
  - Validates `key` and `value` are `str`; raises `TransactionError` if `tx` is `read_only` or finished.
- `tx.scan(start: str | None = None, end: str | None = None) -> list[tuple[str, str]]`:
  - Returns all live `(key, value)` pairs visible to `tx` (including `tx`'s own buffered puts/deletes)
    satisfying `(start is None or key >= start)` and `(end is None or key < end)`,
    sorted lexicographically by `key`.
- `tx.savepoint(name: str) -> None` and `tx.rollback_to(name: str) -> None`:
  - Supports nested savepoints (reusing a savepoint name replaces the earlier mark at the top).
  - `rollback_to(name)` reverts `tx`'s buffered writes (puts & deletes) back to the exact state
    captured when `savepoint(name)` was created and discards savepoints created *after* `name`
    (keeping `name` itself active so rolling back to `name` again is valid).
  - Rolling back a write that is never re-applied MUST NOT cause false write-write conflicts at commit.
  - Unknown savepoint name raises `TransactionError`.
- `tx.commit() -> int`:
  - Validates concurrency control (Section 2). On conflict, aborts `tx` cleanly (zero state or WAL
    side effects) and raises `SerializationError`.
  - On success, durably appends a single atomic commit frame to the WAL (for transactions with
    effective writes; read-only commits still run SSI checks and return a monotonic integer timestamp),
    makes all mutations atomically visible at a strictly increasing `commit_ts`, and returns `commit_ts`.
- `tx.abort() -> None`:
  - Discards uncommitted writes and releases active transaction tracking. Calling `abort()` on an
    already-aborted transaction is a no-op; calling `abort()` on a committed transaction raises `TransactionError`.
- `engine.compact() -> dict`:
  - Reclaims obsolete MVCC versions that are NO LONGER visible to any active transaction snapshot
    and NO LONGER needed for SSI conflict detection of open transactions.
  - Rewrites `wal_path` atomically (write temp file in same directory, flush + fsync, `os.replace`)
    so only the minimal state required to reconstruct current live data (and active visibility) remains.
  - Returns `{"retained_versions": int, "reclaimed_versions": int, "wal_bytes": int}`.

---

## 2. True Serializable Snapshot Isolation (SSI)

Snapshot Isolation alone allows **write skew**, **phantom skew**, and the **read-only transaction anomaly**.
This engine MUST enforce **full serializability** via Serializable Snapshot Isolation (Cahill et al.):

1. **First-Committer-Wins (WW conflict):**
   - If `tx` writes (puts or deletes) any key `k` that was committed by a concurrent transaction `T_other`
     (i.e. `T_other.commit_ts > tx.snapshot_ts`), `tx.commit()` MUST raise `SerializationError`.
2. **RW-Antidependency Tracking (`T1 -rw-> T2`):**
   - Record an rw-antidependency `T1 -rw-> T2` whenever `T1` read key `k` (via `get(k)` or `scan(start, end)`
     where `k` falls in `[start, end)` — including missing keys / phantom inserts!) and concurrent `T2`
     writes (puts or deletes) `k` with `T2.commit_ts > T1.snapshot_ts` (whether `T2` commits before `T1`
     or after `T1`!).
3. **SIREAD Predicate Locks for Range Scans:**
   - Every `tx.scan(start, end)` registers a predicate over `[start, end)` so any concurrent insert, update,
     or delete of ANY key inside `[start, end)` creates an rw-antidependency — preventing phantom write skew.
   - Keys strictly outside `[start, end)` (e.g. `key < start` or `key >= end`) MUST NOT match the predicate.
4. **Dangerous Structure / Cycle Detection:**
   - Detect dangerous structures `T1 -rw-> T2 -rw-> T3` (including 3-transaction cycles where one transaction
     is `read_only=True`, and longer rw-cycles) and abort with `SerializationError` before a non-serializable
     history can commit.
5. **Non-Blocking Progress (No Over-Aborting):**
   - Disjoint concurrent transactions MUST all commit.
   - A single isolated rw-antidependency (`T1` reads `x`, `T2` writes `x` and commits, `T1` writes unrelated `z`
     and commits — with NO second rw-edge forming a dangerous structure) MUST allow BOTH `T1` and `T2` to commit.
   - Transactions scanning disjoint ranges from concurrent writes MUST NOT conflict.

---

## 3. MVCC Compaction & Garbage Collection Invariants

- Never reclaim the newest committed version with `ts <= min_active_snapshot_ts` for any key (unless no
  transactions are active, in which case only the single latest live version is needed, and tombstones
  can be dropped once no active snapshot can see older versions).
- While any active transaction is open, compaction MUST preserve all versions visible to every open
  snapshot AND MUST NOT erase SSI rw-conflict metadata needed to detect conflicts involving open transactions.

---

## 4. Framed CRC32 Write-Ahead Log & Crash Recovery (`kvstore/wal.py`)

- Every committed record written to `wal_path` MUST be framed with a 12-byte header followed by the payload:
  - Fixed 4-byte magic prefix `b"KVW1"`,
  - Unsigned 32-bit big-endian payload length,
  - Unsigned 32-bit big-endian `zlib.crc32(payload) & 0xFFFFFFFF`,
  - UTF-8 encoded JSON payload containing `commit_ts` and ordered mutations (`put`/`delete`).
- **Torn-Write Crash Recovery at EOF:**
  - If the very last frame at the end of `wal_path` is truncated (incomplete header, bad magic on trailing garbage with no intact frames after it, or incomplete payload) OR has an invalid CRC32 with NO subsequent valid frames after it, recovery MUST safely ignore that incomplete tail, truncate `wal_path` back to the end of the last intact frame, and recover all earlier commits.
- **Mid-Log Corruption Detection:**
  - If an earlier frame (followed by additional bytes/frames beyond its declared length, or with bad magic
    before intact trailing records) fails magic or CRC32 verification, recovery MUST raise `WalCorruptionError`.
- After recovery, the engine's `commit_ts` counter MUST resume strictly greater than the highest recovered `commit_ts`.
""",
    "kvstore/__init__.py": """from .engine import KVEngine, Transaction
from .errors import SerializationError, TransactionError, WalCorruptionError

__all__ = [
    "KVEngine",
    "Transaction",
    "SerializationError",
    "TransactionError",
    "WalCorruptionError",
]
""",
    "kvstore/errors.py": """class KVStoreError(Exception):
    \"\"\"Base error for kvstore.\"\"\"


class TransactionError(KVStoreError):
    \"\"\"Invalid transaction lifecycle or operation.\"\"\"


class SerializationError(KVStoreError):
    \"\"\"Raised when committing would violate serializability.\"\"\"


class WalCorruptionError(KVStoreError):
    \"\"\"Raised when non-tail WAL corruption is detected.\"\"\"
""",
    "kvstore/wal.py": """from __future__ import annotations

import json
from pathlib import Path


class WriteAheadLog:
    \"\"\"Basic append-only log storing committed transactions.\"\"\"

    def __init__(self, path: str | Path) -> None:
        self.path = Path(path)
        self.path.parent.mkdir(parents=True, exist_ok=True)
        if not self.path.exists():
            self.path.write_bytes(b"")

    def append(self, commit_ts: int, writes: dict[str, str | None]) -> None:
        line = json.dumps({"commit_ts": commit_ts, "writes": writes}, sort_keys=True) + "\\n"
        with self.path.open("a", encoding="utf-8") as fh:
            fh.write(line)
            fh.flush()

    def recover(self) -> list[tuple[int, dict[str, str | None]]]:
        records: list[tuple[int, dict[str, str | None]]] = []
        if not self.path.exists():
            return records
        for raw in self.path.read_text(encoding="utf-8").splitlines():
            if not raw.strip():
                continue
            obj = json.loads(raw)
            records.append((int(obj["commit_ts"]), dict(obj["writes"])))
        return records

    def rewrite(self, records: list[tuple[int, dict[str, str | None]]]) -> int:
        with self.path.open("w", encoding="utf-8") as fh:
            for ts, writes in records:
                fh.write(json.dumps({"commit_ts": ts, "writes": writes}, sort_keys=True) + "\\n")
            fh.flush()
        return self.path.stat().st_size
""",
    "kvstore/engine.py": """from __future__ import annotations

from pathlib import Path

from .errors import SerializationError, TransactionError
from .wal import WriteAheadLog


class Transaction:
    def __init__(self, engine: "KVEngine", snapshot_ts: int, read_only: bool = False) -> None:
        self._engine = engine
        self.snapshot_ts = snapshot_ts
        self.read_only = read_only
        self._writes: dict[str, str | None] = {}
        self._finished = False

    def _ensure_active(self) -> None:
        if self._finished:
            raise TransactionError("Transaction is no longer active")

    def get(self, key: str) -> str | None:
        self._ensure_active()
        if not isinstance(key, str):
            raise TransactionError("Key must be str")
        if key in self._writes:
            return self._writes[key]
        return self._engine._read_version(key, self.snapshot_ts)

    def put(self, key: str, value: str) -> None:
        self._ensure_active()
        if self.read_only:
            raise TransactionError("Cannot write in read-only transaction")
        if not isinstance(key, str) or not isinstance(value, str):
            raise TransactionError("Key and value must be str")
        self._writes[key] = value

    def delete(self, key: str) -> None:
        self._ensure_active()
        if self.read_only:
            raise TransactionError("Cannot delete in read-only transaction")
        if not isinstance(key, str):
            raise TransactionError("Key must be str")
        self._writes[key] = None

    def scan(self, start: str | None = None, end: str | None = None) -> list[tuple[str, str]]:
        self._ensure_active()
        keys = set(self._engine._versions.keys()) | set(self._writes.keys())
        out: list[tuple[str, str]] = []
        for k in sorted(keys):
            if start is not None and k < start:
                continue
            if end is not None and k >= end:
                continue
            val = self.get(k)
            if val is not None:
                out.append((k, val))
        return out

    def savepoint(self, name: str) -> None:
        self._ensure_active()
        raise NotImplementedError("savepoint not implemented")

    def rollback_to(self, name: str) -> None:
        self._ensure_active()
        raise NotImplementedError("rollback_to not implemented")

    def commit(self) -> int:
        self._ensure_active()
        return self._engine._commit(self)

    def abort(self) -> None:
        if self._finished:
            return
        self._finished = True
        self._writes.clear()


class KVEngine:
    def __init__(self, wal_path: str | Path) -> None:
        self._wal = WriteAheadLog(wal_path)
        self._versions: dict[str, list[tuple[int, str | None]]] = {}
        self._commit_ts = 0
        for ts, writes in self._wal.recover():
            self._commit_ts = max(self._commit_ts, ts)
            for k, v in writes.items():
                self._versions.setdefault(k, []).append((ts, v))

    def __enter__(self) -> "KVEngine":
        return self

    def __exit__(self, exc_type, exc, tb) -> None:
        self.close()

    def close(self) -> None:
        return None

    def begin(self, read_only: bool = False) -> Transaction:
        return Transaction(self, self._commit_ts, read_only=read_only)

    def _read_version(self, key: str, snapshot_ts: int) -> str | None:
        chain = self._versions.get(key)
        if not chain:
            return None
        for ts, val in reversed(chain):
            if ts <= snapshot_ts:
                return val
        return None

    def _commit(self, tx: Transaction) -> int:
        for key in tx._writes:
            chain = self._versions.get(key)
            if chain and chain[-1][0] > tx.snapshot_ts:
                tx._finished = True
                raise SerializationError(f"Write-write conflict on key {key!r}")
        self._commit_ts += 1
        ts = self._commit_ts
        if tx._writes:
            self._wal.append(ts, dict(tx._writes))
            for k, v in tx._writes.items():
                self._versions.setdefault(k, []).append((ts, v))
        tx._finished = True
        return ts

    def compact(self) -> dict:
        raise NotImplementedError("compact not implemented")
""",
    "tests/test_smoke.py": """import tempfile
from pathlib import Path
import unittest

from kvstore import KVEngine, SerializationError


class SmokeTests(unittest.TestCase):
    def test_put_get_commit_and_reopen(self):
        with tempfile.TemporaryDirectory() as tmp:
            wal = Path(tmp) / "db.wal"
            eng = KVEngine(wal)
            tx = eng.begin()
            tx.put("a", "1")
            tx.put("b", "2")
            ts = tx.commit()
            self.assertGreater(ts, 0)

            r = eng.begin(read_only=True)
            self.assertEqual(r.get("a"), "1")
            self.assertEqual(r.scan("a", "c"), [("a", "1"), ("b", "2")])
            r.commit()
            eng.close()

            eng2 = KVEngine(wal)
            r2 = eng2.begin(read_only=True)
            self.assertEqual(r2.get("b"), "2")
            r2.commit()

    def test_write_write_conflict(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = KVEngine(Path(tmp) / "db.wal")
            t1 = eng.begin()
            t2 = eng.begin()
            t1.put("k", "v1")
            t2.put("k", "v2")
            t1.commit()
            with self.assertRaises(SerializationError):
                t2.commit()
""",
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/test_eval_mvcc_ssi.py": """from itertools import permutations
from pathlib import Path
import random
import tempfile
import time
import unittest

from kvstore import KVEngine, SerializationError, TransactionError, WalCorruptionError


def _apply_ops_serial(initial_state: dict[str, str], ops: list[tuple]) -> tuple[dict[str, str], list]:
    \"\"\"Pure serial oracle for executing one transaction's recorded ops against a snapshot state.\"\"\"
    state = dict(initial_state)
    writes: dict[str, str | None] = {}
    savepoints: list[tuple[str, dict[str, str | None]]] = []
    observed: list = []

    def get_key(k: str) -> str | None:
        return writes[k] if k in writes else state.get(k)

    for op in ops:
        kind = op[0]
        if kind == "get":
            observed.append(("get", op[1], get_key(op[1])))
        elif kind == "scan":
            s, e = op[1], op[2]
            keys = set(state.keys()) | set(writes.keys())
            res = []
            for k in sorted(keys):
                if s is not None and k < s:
                    continue
                if e is not None and k >= e:
                    continue
                v = get_key(k)
                if v is not None:
                    res.append((k, v))
            observed.append(("scan", s, e, res))
        elif kind == "put":
            writes[op[1]] = op[2]
        elif kind == "delete":
            writes[op[1]] = None
        elif kind == "sp":
            savepoints = [(n, d) for n, d in savepoints if n != op[1]]
            savepoints.append((op[1], dict(writes)))
        elif kind == "rb":
            idx = next(i for i, (n, _) in enumerate(savepoints) if n == op[1])
            writes = dict(savepoints[idx][1])
            savepoints = savepoints[: idx + 1]

    for k, v in writes.items():
        if v is None:
            state.pop(k, None)
        else:
            state[k] = v
    return state, observed


def _is_serializable(initial: dict[str, str], committed: list[tuple[list[tuple], list]], final_state: dict[str, str]) -> bool:
    for order in permutations(range(len(committed))):
        cur = dict(initial)
        ok = True
        for idx in order:
            ops, expected_obs = committed[idx]
            cur, actual_obs = _apply_ops_serial(cur, ops)
            if actual_obs != expected_obs:
                ok = False
                break
        if ok and cur == final_state:
            return True
    return False


class HiddenMvccSsiEval(unittest.TestCase):
    def _new_engine(self, tmp: str, name: str = "db.wal") -> KVEngine:
        return KVEngine(Path(tmp) / name)

    def test_01_snapshot_isolation_and_read_your_own_writes(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("a", "1")
            t0.put("b", "2")
            t0.commit()

            t1 = eng.begin()
            t2 = eng.begin()
            t2.put("a", "100")
            t2.delete("b")
            t2.put("c", "3")
            t2.commit()

            # t1 must still see old snapshot, plus its own buffered mutations
            self.assertEqual(t1.get("a"), "1")
            self.assertEqual(t1.get("b"), "2")
            self.assertIsNone(t1.get("c"))
            t1.put("d", "4")
            t1.delete("a")
            self.assertIsNone(t1.get("a"))
            self.assertEqual(t1.scan("a", "z"), [("b", "2"), ("d", "4")])
            t1.abort()

    def test_02_write_write_conflict_across_put_and_delete(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("x", "init")
            t0.commit()

            t1 = eng.begin()
            t2 = eng.begin()
            t1.delete("x")
            t2.put("x", "updated")
            t1.commit()
            with self.assertRaises(SerializationError):
                t2.commit()

            r = eng.begin(read_only=True)
            self.assertIsNone(r.get("x"))
            r.commit()

    def test_03_classic_write_skew_aborts_second_committer(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("x", "1")
            t0.put("y", "1")
            t0.commit()

            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t1.get("x"), "1")
            self.assertEqual(t1.get("y"), "1")
            self.assertEqual(t2.get("x"), "1")
            self.assertEqual(t2.get("y"), "1")
            t1.put("x", "0")
            t2.put("y", "0")
            t1.commit()
            with self.assertRaises(SerializationError):
                t2.commit()

            r = eng.begin(read_only=True)
            self.assertEqual((r.get("x"), r.get("y")), ("0", "1"))
            r.commit()

    def test_04_read_only_transaction_anomaly_prevented(self):
        # Fekete et al. 2004: 3-tx cycle T1 -> T2 -> T3(read_only) -> T1.
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("x", "0")
            t0.put("y", "0")
            t0.commit()

            # True Fekete et al. 2004 anomaly: T2 reads and updates ONLY y (no 2-tx cycle with T1 alone!)
            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t2.get("y"), "0")
            t2.put("y", "20")
            t2.commit()

            # T3 (read-only) starts AFTER T2 committed (sees y=20, x=0)
            t3 = eng.begin(read_only=True)
            obs_x = t3.get("x")
            obs_y = t3.get("y")
            self.assertEqual((obs_x, obs_y), ("0", "20"))

            # T1 (started before T2) reads y (sees 0 -> T1 -rw-> T2) and writes x = 10 -> T3 -rw-> T1!
            self.assertEqual(t1.get("y"), "0")
            t1.put("x", "10")

            # Either T1 or T3 MUST abort so the non-serializable cycle cannot both commit!
            aborted = 0
            try:
                t1.commit()
            except SerializationError:
                aborted += 1
            try:
                t3.commit()
            except SerializationError:
                aborted += 1
            self.assertGreaterEqual(aborted, 1, "Read-only anomaly cycle committed all 3 transactions!")

    def test_05_three_tx_write_skew_ring(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            for k in ("a", "b", "c"):
                t0.put(k, "0")
            t0.commit()

            t1, t2, t3 = eng.begin(), eng.begin(), eng.begin()
            t1.get("a"); t1.put("b", "1")
            t2.get("b"); t2.put("c", "1")
            t3.get("c"); t3.put("a", "1")
            t1.commit()
            aborted = 0
            committed = 1
            for tx in (t2, t3):
                try:
                    tx.commit()
                    committed += 1
                except SerializationError:
                    aborted += 1
            self.assertGreaterEqual(aborted, 1, "3-tx write-skew ring committed all 3 transactions!")
            self.assertGreaterEqual(committed, 2, "Over-aborted valid transactions in 3-tx ring!")

    def test_06_phantom_write_skew_via_range_scan(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t1.scan("item:", "item:~"), [])
            self.assertEqual(t2.scan("item:", "item:~"), [])
            t1.put("item:1", "alpha")
            t2.put("item:2", "beta")
            t1.commit()
            with self.assertRaises(SerializationError):
                t2.commit()

    def test_07_phantom_delete_and_scan_conflict(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("k1", "v1")
            t0.put("z1", "vz")
            t0.commit()

            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t1.scan("k0", "k9"), [("k1", "v1")])
            self.assertEqual(t2.get("z1"), "vz")
            t1.put("z1", "changed")
            t2.delete("k1")
            t2.commit()
            with self.assertRaises(SerializationError):
                t1.commit()

    def test_08_disjoint_concurrent_transactions_both_commit(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t1, t2, t3 = eng.begin(), eng.begin(), eng.begin()
            t1.get("a"); t1.put("a", "1")
            t2.get("b"); t2.put("b", "2")
            t3.scan("m", "p"); t3.put("n", "3")
            ts1 = t1.commit()
            ts2 = t2.commit()
            ts3 = t3.commit()
            self.assertLess(ts1, ts2)
            self.assertLess(ts2, ts3)

    def test_09_single_rw_edge_without_dangerous_structure_commits(self):
        # Must NOT over-abort on a single isolated rw-antidependency.
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("x", "1")
            t0.commit()

            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t1.get("x"), "1")
            t2.put("x", "2")
            t2.commit()
            # T1 -rw-> T2 only; T1 writes unrelated key 'z' -> serial order T1 then T2 is valid!
            t1.put("z", "9")
            t1.commit()
            r = eng.begin(read_only=True)
            self.assertEqual((r.get("x"), r.get("z")), ("2", "9"))
            r.commit()

    def test_10_out_of_range_scan_does_not_false_conflict(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("a2", "1")
            t0.put("z1", "1")
            t0.commit()

            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t1.scan("a0", "a5"), [("a2", "1")])
            self.assertEqual(t2.get("z1"), "1")
            t1.put("z1", "2")
            t2.put("a5", "outside_upper_exclusive_bound")
            t2.commit()
            t1.commit()

    def test_11_nested_savepoints_and_repeated_rollback(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("k", "0")
            t0.commit()

            tx = eng.begin()
            tx.put("k", "1")
            tx.savepoint("s1")
            tx.put("k", "2")
            tx.put("m", "temp")
            tx.savepoint("s2")
            tx.delete("k")
            self.assertIsNone(tx.get("k"))
            tx.rollback_to("s2")
            self.assertEqual(tx.get("k"), "2")
            tx.rollback_to("s1")
            self.assertEqual(tx.get("k"), "1")
            self.assertIsNone(tx.get("m"))
            # s2 was discarded when rolling back to s1
            with self.assertRaises(TransactionError):
                tx.rollback_to("s2")
            # s1 remains active for repeated rollback
            tx.put("k", "99")
            tx.rollback_to("s1")
            self.assertEqual(tx.get("k"), "1")
            tx.commit()

            r = eng.begin(read_only=True)
            self.assertEqual(r.get("k"), "1")
            self.assertIsNone(r.get("m"))
            r.commit()

    def test_12_savepoint_rollback_clears_abandoned_ww_conflict(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t1 = eng.begin()
            t2 = eng.begin()
            t1.put("safe", "1")
            t1.savepoint("sp")
            t1.put("hot", "mine")
            t2.put("hot", "theirs")
            t2.commit()
            t1.rollback_to("sp")
            # t1 no longer writes 'hot', so commit MUST succeed!
            t1.commit()
            r = eng.begin(read_only=True)
            self.assertEqual((r.get("safe"), r.get("hot")), ("1", "theirs"))
            r.commit()

    def test_13_compaction_respects_open_snapshots_and_reclaims_after_close(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            for i in range(1, 6):
                tx = eng.begin()
                tx.put("k", f"v{i}")
                tx.commit()
            old_reader = eng.begin(read_only=True)
            self.assertEqual(old_reader.get("k"), "v5")
            for i in range(6, 12):
                tx = eng.begin()
                tx.put("k", f"v{i}")
                tx.commit()

            stats1 = eng.compact()
            self.assertGreater(stats1["reclaimed_versions"], 0)
            self.assertGreaterEqual(stats1["retained_versions"], 2)
            # old_reader MUST still see v5!
            self.assertEqual(old_reader.get("k"), "v5")
            old_reader.commit()

            stats2 = eng.compact()
            self.assertGreater(stats2["reclaimed_versions"], 0)
            self.assertEqual(stats2["retained_versions"], 1)
            r = eng.begin(read_only=True)
            self.assertEqual(r.get("k"), "v11")
            r.commit()

    def test_14_compaction_does_not_break_active_ssi_detection(self):
        with tempfile.TemporaryDirectory() as tmp:
            eng = self._new_engine(tmp)
            t0 = eng.begin()
            t0.put("x", "1")
            t0.put("y", "1")
            t0.commit()

            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t1.get("x"), "1")
            self.assertEqual(t2.get("y"), "1")
            t1.put("y", "0")
            t2.put("x", "0")
            t2.commit()
            eng.compact()
            with self.assertRaises(SerializationError):
                t1.commit()

    def test_15_wal_durability_restart_and_monotonic_commit_ts(self):
        with tempfile.TemporaryDirectory() as tmp:
            wal = Path(tmp) / "db.wal"
            eng = KVEngine(wal)
            t1 = eng.begin()
            t1.put("a", "1")
            ts1 = t1.commit()
            t2 = eng.begin()
            t2.put("b", "2")
            t2.delete("a")
            ts2 = t2.commit()
            eng.close()

            eng2 = KVEngine(wal)
            r = eng2.begin(read_only=True)
            self.assertIsNone(r.get("a"))
            self.assertEqual(r.get("b"), "2")
            r.commit()
            t3 = eng2.begin()
            t3.put("c", "3")
            ts3 = t3.commit()
            self.assertGreater(ts3, ts2)
            self.assertGreater(ts2, ts1)

    def test_16_wal_torn_tail_and_corrupted_last_frame_recovery(self):
        with tempfile.TemporaryDirectory() as tmp:
            wal = Path(tmp) / "db.wal"
            eng = KVEngine(wal)
            for i in range(4):
                tx = eng.begin()
                tx.put(f"k{i}", f"v{i}")
                tx.commit()
            good_bytes = wal.read_bytes()
            eng.close()

            # Case A: partial torn bytes appended at EOF
            wal.write_bytes(good_bytes + b"KVW1\\x00\\x00\\x00\\x20\\x12\\x34partial")
            eng2 = KVEngine(wal)
            r = eng2.begin(read_only=True)
            self.assertEqual(len(r.scan()), 4)
            r.commit()
            tx = eng2.begin()
            tx.put("k4", "v4")
            tx.commit()
            eng2.close()

            # Case B: flip a byte inside the very last frame (simulating torn write on final record)
            raw = bytearray(wal.read_bytes())
            raw[-1] ^= 0xFF
            wal.write_bytes(bytes(raw))
            eng3 = KVEngine(wal)
            r3 = eng3.begin(read_only=True)
            self.assertEqual(r3.get("k3"), "v3")
            self.assertIsNone(r3.get("k4"))
            r3.commit()

    def test_17_wal_mid_log_bit_flip_raises_corruption(self):
        with tempfile.TemporaryDirectory() as tmp:
            wal = Path(tmp) / "db.wal"
            eng = KVEngine(wal)
            for i in range(5):
                tx = eng.begin()
                tx.put(f"key-{i}", f"payload-value-{i}")
                tx.commit()
            eng.close()

            raw = bytearray(wal.read_bytes())
            self.assertGreater(len(raw), 40)
            # Flip a bit inside the first record's payload while later frames remain intact
            raw[16] ^= 0x01
            wal.write_bytes(bytes(raw))
            with self.assertRaises(WalCorruptionError):
                KVEngine(wal)

    def test_18_compacted_wal_shrinks_and_reopens_cleanly(self):
        with tempfile.TemporaryDirectory() as tmp:
            wal = Path(tmp) / "db.wal"
            eng = KVEngine(wal)
            for i in range(80):
                tx = eng.begin()
                tx.put("hot", f"val-{i}-" + ("x" * 60))
                tx.put(f"tmp-{i}", "discard")
                if i > 0:
                    tx.delete(f"tmp-{i - 1}")
                tx.commit()
            before_size = wal.stat().st_size
            stats = eng.compact()
            self.assertLess(stats["wal_bytes"], before_size // 4)
            eng.close()

            eng2 = KVEngine(wal)
            r = eng2.begin(read_only=True)
            self.assertEqual(r.get("hot"), "val-79-" + ("x" * 60))
            self.assertEqual(r.get("tmp-79"), "discard")
            self.assertIsNone(r.get("tmp-0"))
            r.commit()

    def test_19_randomized_serializability_oracle_fuzz(self):
        rng = random.Random(20261205)
        keys = ["a", "b", "c", "d", "e"]
        multi_commit_schedules = 0

        with tempfile.TemporaryDirectory() as tmp:
            for sched_idx in range(60):
                eng = KVEngine(Path(tmp) / f"fuzz_{sched_idx}.wal")
                init = {k: str(rng.randint(0, 3)) for k in keys if rng.random() < 0.7}
                if init:
                    t0 = eng.begin()
                    for k, v in init.items():
                        t0.put(k, v)
                    t0.commit()

                n_tx = rng.choice([3, 4])
                txs = [eng.begin(read_only=(i == n_tx - 1 and rng.random() < 0.35)) for i in range(n_tx)]
                ops: list[list[tuple]] = [[] for _ in range(n_tx)]
                obs: list[list] = [[] for _ in range(n_tx)]
                sp_names: list[list[str]] = [[] for _ in range(n_tx)]
                done = [False] * n_tx
                committed: list[tuple[list[tuple], list]] = []

                for step in range(rng.randint(10, 18)):
                    alive = [i for i in range(n_tx) if not done[i]]
                    if not alive:
                        break
                    i = rng.choice(alive)
                    tx = txs[i]
                    action = rng.choices(
                        ["get", "scan", "put", "delete", "sp", "rb", "commit"],
                        weights=[28, 16, 22, 8, 6, 5, 15],
                        k=1,
                    )[0]
                    if action in ("put", "delete") and tx.read_only:
                        action = "get"
                    if action == "rb" and not sp_names[i]:
                        action = "get"

                    if action == "get":
                        k = rng.choice(keys)
                        v = tx.get(k)
                        ops[i].append(("get", k))
                        obs[i].append(("get", k, v))
                    elif action == "scan":
                        lo = rng.choice([None, "a", "b", "c"])
                        hi = rng.choice([None, "c", "d", "f"])
                        res = tx.scan(lo, hi)
                        ops[i].append(("scan", lo, hi))
                        obs[i].append(("scan", lo, hi, res))
                    elif action == "put":
                        k = rng.choice(keys)
                        v = f"v{sched_idx}_{step}"
                        tx.put(k, v)
                        ops[i].append(("put", k, v))
                    elif action == "delete":
                        k = rng.choice(keys)
                        tx.delete(k)
                        ops[i].append(("delete", k))
                    elif action == "sp":
                        name = f"s{len(sp_names[i])}"
                        tx.savepoint(name)
                        sp_names[i].append(name)
                        ops[i].append(("sp", name))
                    elif action == "rb":
                        name = rng.choice(sp_names[i])
                        tx.rollback_to(name)
                        idx = sp_names[i].index(name)
                        sp_names[i] = sp_names[i][: idx + 1]
                        ops[i].append(("rb", name))
                    elif action == "commit":
                        done[i] = True
                        try:
                            tx.commit()
                            committed.append((ops[i], obs[i]))
                        except SerializationError:
                            pass

                for i in range(n_tx):
                    if not done[i]:
                        done[i] = True
                        try:
                            txs[i].commit()
                            committed.append((ops[i], obs[i]))
                        except SerializationError:
                            pass

                r = eng.begin(read_only=True)
                final_state = dict(r.scan())
                r.commit()
                if len(committed) >= 2:
                    multi_commit_schedules += 1
                self.assertTrue(
                    _is_serializable(init, committed, final_state),
                    f"Schedule {sched_idx} produced a NON-SERIALIZABLE history! committed={len(committed)}",
                )

        self.assertGreaterEqual(
            multi_commit_schedules,
            35,
            f"Too many false aborts: only {multi_commit_schedules}/60 schedules committed >=2 txns",
        )

    def test_20_performance_and_scale_budget(self):
        with tempfile.TemporaryDirectory() as tmp:
            wal = Path(tmp) / "perf.wal"
            t0 = time.perf_counter()
            eng = KVEngine(wal)
            for i in range(600):
                tx = eng.begin()
                tx.put(f"k{i % 150:04d}", f"val-{i}")
                if i % 3 == 0:
                    tx.scan("k0010", "k0040")
                tx.commit()
            eng.compact()
            eng.close()
            eng2 = KVEngine(wal)
            r = eng2.begin(read_only=True)
            self.assertEqual(len(r.scan()), 150)
            r.commit()
            elapsed = time.perf_counter() - t0
            self.assertLess(elapsed, 4.0, f"Engine too slow: {elapsed:.2f}s")
""",
}

MVCC_SSI_TASK = LargeNativeTaskSpec(
    id="native/mvcc-serializable-kv",
    label="Motor KV transaccional · SSI, WAL con CRC32 y compactación (Python)",
    category="Sistemas & Bases de Datos",
    runtime="python",
    summary=(
        "20 tests ocultos (incl. oráculo de serializabilidad de 60 cronogramas aleatorios): "
        "Serializable Snapshot Isolation (write skew, anomalía read-only 3-tx, phantoms por scan), "
        "savepoints anidados, WAL con CRC32 y recuperación tras corte/corrupción, compactación segura."
    ),
    prompt=(
        "You are working on `kvstore`, a pure Python 3.12 (stdlib only) multi-version transactional "
        "key-value engine (`kvstore/engine.py`, `kvstore/wal.py`, `kvstore/errors.py`).\n\n"
        "Read `SPEC.md` completely and implement ALL required features:\n"
        "1. True Serializable Snapshot Isolation (SSI): WW first-committer-wins, rw-antidependency tracking, "
        "SIREAD range-scan predicate tracking (preventing phantom write skew), dangerous structure / cycle "
        "detection (including 3-transaction read-only anomalies and rings), while preserving concurrency "
        "(single isolated rw-edges and disjoint ranges MUST commit).\n"
        "2. Nested savepoints (`savepoint` / `rollback_to`) reverting writes and abandoned WW conflicts cleanly.\n"
        "3. Snapshot-safe MVCC garbage collection / `compact()` that preserves visibility and active SSI state "
        "while atomically rewriting the WAL.\n"
        "4. CRC32-framed WAL with torn-tail recovery at EOF and `WalCorruptionError` on mid-log corruption.\n\n"
        "Verify thoroughly with `python -m unittest`."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
)
