"""Frontier benchmark 1: Disk-Resident Slotted-Page B+Tree + Pinned Buffer Pool + ARIES Crash Recovery (Python 3.12 stdlib)."""

from __future__ import annotations

from ..task_spec import NativeTask

_WORKSPACE: dict[str, str] = {
    "README.md": """# Paged Transactional KV Storage Engine

Pure Python 3.12 (stdlib only) disk-resident transactional key-value storage engine
operating exclusively over an injected fixed-page-size `BlockDevice` (default 512 bytes/page).

Run public smoke tests:
```
python -m unittest tests/test_smoke.py
```

Read `SPEC.md` carefully before designing and implementing the engine.
""",
    "SPEC.md": """# Engineering Specification: Disk-Resident Transactional KV Storage Engine

Implement a crash-safe, disk-resident transactional key-value engine in `storage/` using
ONLY the Python 3.12 standard library.

Keep `storage/block_device.py` and `storage/errors.py` interface-compatible (do NOT alter
`BlockDevice` or `MemoryBlockDevice` durability/crash semantics; hidden tests also inject
custom fault-injecting `BlockDevice` wrappers).

---

## 1. Public API (`storage/engine.py`, `storage/__init__.py`)

### Exceptions (`storage/errors.py`)
- `StorageError(Exception)` — base storage exception.
- `TransactionError(StorageError)` — invalid transaction lifecycle, argument type, or key/value bounds.
- `ConflictError(StorageError)` — concurrent transaction serialization/lock conflict.
- `CorruptionError(StorageError)` — irreparable corruption of durable on-disk state.

### `PagedKVEngine(device: BlockDevice, pool_size: int = 8)`
- Opens an existing database on `device` (performing crash recovery if needed) or initializes
  a new database when `device.num_pages == 0`.
- `pool_size` is the maximum number of pages the engine may keep resident in its page buffer pool
  (must support `pool_size` as small as `6`; raise `ValueError` if `pool_size < 4`).
- `device.page_size` defaults to `512` bytes (must support at least `512`-byte pages).
- All persistent state MUST be stored exclusively inside the injected `device` (NO SQLite, NO
  external/temp files, NO cross-instance module globals).
- Methods:
  - `engine.begin() -> Transaction`: starts a new transaction. Raises `StorageError` if closed.
  - `engine.checkpoint() -> None`: durably flushes committed state, reclaims obsolete log and
    freed page space, shrinks unused trailing pages on `device` via `device.truncate(...)`, and
    `fsync()`s. Must itself be crash-safe at every intermediate write.
  - `engine.close() -> None`: aborts any still-open uncommitted transactions, cleanly finalizes
    durable state (so subsequent reopen incurs minimal I/O), and marks the engine closed.
    Calling `close()` more than once is a safe no-op. Operations on a closed engine raise `StorageError`.
  - Context manager protocol (`__enter__`, `__exit__`) calling `close()` on exit.
  - `engine.stats() -> dict`: returns optional diagnostic statistics as a `dict`.

### `Transaction`
- Key/value constraints:
  - `key`: `bytes`, length `1..120` bytes (arbitrary binary bytes including `\\x00` and `\\xff`).
  - `value`: `bytes`, length `0..200` bytes (`b""` is a valid stored value, distinct from `None`).
  - Invalid types or lengths MUST raise `TransactionError`.
- Lifecycle:
  - Operations (`get`, `put`, `delete`, `scan`, `commit`) on an already-committed or already-aborted
    transaction (or after `engine.close()`) MUST raise `TransactionError`.
  - `abort()` on an already-aborted transaction is a safe no-op.
  - `abort()` on an already-committed transaction MUST raise `TransactionError`.
  - Supports context manager protocol (`__enter__` returns `self`; `__exit__` aborts if still active).
- Operations:
  - `tx.get(key: bytes) -> bytes | None`: returns the visible value for `key` (including `tx`'s own
    uncommitted writes), or `None` if absent/deleted.
  - `tx.put(key: bytes, value: bytes) -> None`: inserts or updates `key` with `value`.
  - `tx.delete(key: bytes) -> None`: removes `key` if present (deleting an absent key is a no-op).
  - `tx.scan(start: bytes | None = None, end: bytes | None = None) -> list[tuple[bytes, bytes]]`:
    returns all visible `(key, value)` pairs satisfying `(start is None or key >= start)` and
    `(end is None or key < end)`, sorted in ascending byte-lexicographical order.
    Validates `start` and `end` are `bytes | None` (else raises `TransactionError`).
    If `start is not None and end is not None and start >= end`, returns `[]`.
  - `tx.commit() -> None`: atomically and durably commits all mutations of `tx` (all mutations
    MUST be durable via `device.fsync()` before `commit()` returns).
  - `tx.abort() -> None`: undoes all uncommitted mutations of `tx` so zero trace remains in memory
    or on disk.

---

## 2. `BlockDevice` Durability & Failure Model (`storage/block_device.py`)

- `device.read_page(page_id)` returns the latest written bytes (including un-fsynced writes).
- `device.write_page(page_id, data)` writes exactly `device.page_size` bytes to volatile storage.
- `device.allocate_page()` appends a zeroed page to volatile storage and returns its `page_id`.
- `device.truncate(num_pages)` shrinks volatile page count to `num_pages`.
- `device.fsync()` atomically makes all preceding writes, allocations, and truncations durable.
- **Crash semantics between `fsync()` calls:**
  - On sudden power loss, any un-fsynced `write_page`, `allocate_page`, or `truncate` calls may be:
    - completely lost,
    - partially persisted (an arbitrary prefix or reordered subset of un-fsynced writes reaches disk), or
    - **torn / corrupted** (an in-flight un-fsynced page write ends up with partially written or
      corrupted bytes on disk).
  - Once `fsync()` completes, all prior writes are durable and intact unless later overwritten by
    an un-fsynced write.

---

## 3. ACID, Recovery & Concurrency Invariants

1. **Atomicity & Durability:**
   - Every transaction whose `commit()` returned MUST survive clean reopens and sudden power cuts.
   - Any uncommitted transaction (aborted explicitly or interrupted by a crash) MUST leave zero
     visible or persistent mutations.
   - A transaction interrupted mid-commit (after any intermediate `write_page` before `commit()`
     returns) MUST recover to EITHER its exact pre-transaction state OR its exact post-transaction
     state (strict all-or-nothing atomicity).
2. **Bounded Buffer Pool & Steal/Spill Behavior:**
   - The engine MUST operate strictly within its `pool_size` page cache (as small as `6` pages),
     even when the database holds `1,500+` keys across `50+` pages.
   - Large uncommitted transactions (e.g., `250+` key writes under `pool_size=6`) MUST evict/write
     dirty pages to `device` prior to `commit()` rather than buffering unbounded key-value state in RAM.
   - Both explicit `tx.abort()` and crash recovery MUST cleanly undo/discard all uncommitted mutations
     even after dirty pages were evicted to `device`.
3. **Crash-During-Recovery Idempotency:**
   - Power loss occurring repeatedly during `PagedKVEngine(device, ...)` recovery (double or triple
     crash after arbitrary numbers of recovery writes) MUST still recover cleanly to the exact
     committed state on the next open, and subsequent transactions MUST continue working normally.
4. **Torn-Write Resilience:**
   - A torn/corrupted in-flight (un-fsynced) page write during uncommitted writes, mid-commit, or
     mid-checkpoint MUST NOT corrupt previously committed data or prevent clean recovery.
5. **Concurrent Transactions & Strict Serializability:**
   - Multiple transactions may be active concurrently.
   - Concurrent transactions operating on **disjoint keys** MUST be able to execute and commit
     concurrently without raising `ConflictError`.
   - If transaction `T1` commits, concurrent `T2` writes many uncommitted keys, and concurrent `T3`
     commits disjoint keys before a power cut, recovery MUST preserve `T1` and `T3` while completely
     eliminating `T2`.
   - Conflicting concurrent transactions MUST NOT allow dirty reads, lost updates, or write skew.
     When a conflict is detected (either during an operation or at `commit()`), the conflicting
     transaction MUST raise `ConflictError` and be automatically aborted with zero partial effects
     remaining on disk or in memory.

---

## 4. Operational I/O and Space Bounds

- **Cold Reopen Logarithmic I/O Bound:**
  - On a cleanly closed or checkpointed database of `1,200` keys (`page_size=512`), opening a fresh
    `PagedKVEngine(device, pool_size=6)` and executing a single `get(key)` MUST perform **`<= 14`
    total `device.read_page` calls** (forbids loading the full database on open or linearly scanning
    a flat log).
  - Executing `20` subsequent random `get(key)` calls MUST average **`<= 8` `device.read_page` calls
    per `get`**.
- **Space Reclamation & Checkpoint Bound:**
  - After inserting `600` keys (~16B keys, ~32B values), updating them `2,400` times across commits,
    deleting `500` keys, and calling `engine.checkpoint()`, `device.num_pages` MUST be **`<= 80` pages**
    (obsolete log records, freed/underfull pages, and unused trailing pages MUST be reclaimed and
    truncated).
""",
    "storage/__init__.py": """from .block_device import BlockDevice, DeviceStats, MemoryBlockDevice
from .engine import PagedKVEngine, Transaction
from .errors import ConflictError, CorruptionError, StorageError, TransactionError

__all__ = [
    "BlockDevice",
    "DeviceStats",
    "MemoryBlockDevice",
    "PagedKVEngine",
    "Transaction",
    "StorageError",
    "TransactionError",
    "ConflictError",
    "CorruptionError",
]
""",
    "storage/errors.py": """\"\"\"Exception hierarchy for the paged transactional storage engine.\"\"\"

from __future__ import annotations


class StorageError(Exception):
    \"\"\"Base error for paged storage operations.\"\"\"


class TransactionError(StorageError):
    \"\"\"Raised for invalid transaction lifecycle, argument types, or key/value bounds.\"\"\"


class ConflictError(StorageError):
    \"\"\"Raised when a concurrent transaction violates isolation or lock ordering.\"\"\"


class CorruptionError(StorageError):
    \"\"\"Raised when durable storage metadata is irreparably corrupted.\"\"\"
""",
    "storage/block_device.py": """\"\"\"Fixed-size page BlockDevice abstraction and realistic crash-simulating MemoryBlockDevice.\"\"\"

from __future__ import annotations

from abc import ABC, abstractmethod
from dataclasses import dataclass
import random


@dataclass
class DeviceStats:
    reads: int = 0
    writes: int = 0
    fsyncs: int = 0

    def reset(self) -> None:
        self.reads = 0
        self.writes = 0
        self.fsyncs = 0


class BlockDevice(ABC):
    \"\"\"Abstract fixed-size block device interface.\"\"\"

    page_size: int
    stats: DeviceStats

    @property
    @abstractmethod
    def num_pages(self) -> int:
        \"\"\"Return current number of addressable pages.\"\"\"

    @abstractmethod
    def read_page(self, page_id: int) -> bytes:
        \"\"\"Read exactly `page_size` bytes from `page_id`.\"\"\"

    @abstractmethod
    def write_page(self, page_id: int, data: bytes) -> None:
        \"\"\"Write exactly `page_size` bytes to `page_id` (volatile until `fsync()`).\"\"\"

    @abstractmethod
    def allocate_page(self) -> int:
        \"\"\"Allocate a new zero-filled page and return its `page_id` (volatile until `fsync()`).\"\"\"

    @abstractmethod
    def truncate(self, num_pages: int) -> None:
        \"\"\"Truncate device to `num_pages` pages (volatile until `fsync()`).\"\"\"

    @abstractmethod
    def fsync(self) -> None:
        \"\"\"Flush all volatile writes, allocations, and truncations durably.\"\"\"


class MemoryBlockDevice(BlockDevice):
    \"\"\"Deterministic in-memory BlockDevice with realistic volatile cache and crash semantics.

    Writes, allocations, and truncations live in a volatile buffer until `fsync()` commits
    them to durable storage. `crash(...)` simulates sudden power loss where un-fsynced
    operations may be dropped, partially persisted, reordered, or have an in-flight write torn.
    \"\"\"

    def __init__(self, page_size: int = 512, initial_pages: int = 0) -> None:
        if page_size < 64:
            raise ValueError("page_size must be >= 64")
        if initial_pages < 0:
            raise ValueError("initial_pages must be >= 0")
        self.page_size = int(page_size)
        self.stats = DeviceStats()
        zero = b"\\x00" * self.page_size
        self._durable: list[bytes] = [zero for _ in range(initial_pages)]
        self._volatile: list[bytes] = list(self._durable)
        self._pending: list[tuple[str, int, bytes | None]] = []

    @property
    def num_pages(self) -> int:
        return len(self._volatile)

    @property
    def durable_num_pages(self) -> int:
        return len(self._durable)

    def read_page(self, page_id: int) -> bytes:
        if not isinstance(page_id, int) or isinstance(page_id, bool):
            raise TypeError("page_id must be int")
        if page_id < 0 or page_id >= len(self._volatile):
            raise IndexError(f"page_id out of range: {page_id} (num_pages={len(self._volatile)})")
        self.stats.reads += 1
        return self._volatile[page_id]

    def write_page(self, page_id: int, data: bytes) -> None:
        if not isinstance(page_id, int) or isinstance(page_id, bool):
            raise TypeError("page_id must be int")
        if not isinstance(data, (bytes, bytearray, memoryview)):
            raise TypeError("data must be bytes-like")
        raw = bytes(data)
        if len(raw) != self.page_size:
            raise ValueError(f"Expected {self.page_size} bytes, got {len(raw)}")
        if page_id < 0 or page_id >= len(self._volatile):
            raise IndexError(f"page_id out of range: {page_id} (num_pages={len(self._volatile)})")
        self._volatile[page_id] = raw
        self._pending.append(("write", page_id, raw))
        self.stats.writes += 1

    def allocate_page(self) -> int:
        pid = len(self._volatile)
        self._volatile.append(b"\\x00" * self.page_size)
        self._pending.append(("alloc", len(self._volatile), None))
        return pid

    def truncate(self, num_pages: int) -> None:
        if not isinstance(num_pages, int) or isinstance(num_pages, bool):
            raise TypeError("num_pages must be int")
        if num_pages < 0 or num_pages > len(self._volatile):
            raise ValueError(f"Invalid truncate size {num_pages} (num_pages={len(self._volatile)})")
        del self._volatile[num_pages:]
        self._pending.append(("truncate", num_pages, None))

    def fsync(self) -> None:
        self._durable = list(self._volatile)
        self._pending.clear()
        self.stats.fsyncs += 1

    def crash(
        self,
        seed: int = 0,
        drop_prob: float = 0.5,
        reorder: bool = True,
        partial_flushes: bool = True,
        tear_last: bool = False,
    ) -> None:
        \"\"\"Simulate sudden power loss on un-fsynced operations.\"\"\"
        disk = list(self._durable)
        pending = list(self._pending)
        if not pending:
            self._volatile = list(disk)
            return

        rng = random.Random(seed)
        zero = b"\\x00" * self.page_size

        if partial_flushes:
            if not reorder:
                if drop_prob <= 0.0:
                    prefix_len = len(pending)
                elif drop_prob >= 1.0:
                    prefix_len = 0
                else:
                    prefix_len = sum(1 for _ in pending if rng.random() >= drop_prob)
                for op, arg, raw in pending[:prefix_len]:
                    if op == "alloc":
                        while len(disk) < arg:
                            disk.append(zero)
                    elif op == "write":
                        assert raw is not None
                        while len(disk) <= arg:
                            disk.append(zero)
                        disk[arg] = raw
                    elif op == "truncate":
                        if arg < len(disk):
                            del disk[arg:]
            else:
                writes_by_pid: dict[int, list[bytes]] = {}
                last_truncate: int | None = None
                for op, arg, raw in pending:
                    if op == "write":
                        assert raw is not None
                        writes_by_pid.setdefault(arg, []).append(raw)
                    elif op == "truncate":
                        last_truncate = arg
                for pid, versions in writes_by_pid.items():
                    if drop_prob <= 0.0 or (drop_prob < 1.0 and rng.random() >= drop_prob):
                        chosen = rng.choice(versions)
                        while len(disk) <= pid:
                            disk.append(zero)
                        disk[pid] = chosen
                if last_truncate is not None and (
                    drop_prob <= 0.0 or (drop_prob < 1.0 and rng.random() >= drop_prob)
                ):
                    if last_truncate < len(disk):
                        del disk[last_truncate:]

        if tear_last:
            last_write: tuple[int, bytes] | None = None
            for op, arg, raw in reversed(pending):
                if op == "write" and raw is not None:
                    last_write = (arg, raw)
                    break
            if last_write is not None:
                pid, raw = last_write
                while len(disk) <= pid:
                    disk.append(zero)
                old = disk[pid]
                cut = rng.randint(1, self.page_size - 1)
                corrupt_tail = bytes(
                    (old[i] ^ 0xA5 ^ ((i * 31 + seed) & 0xFF))
                    for i in range(cut, self.page_size)
                )
                torn = raw[:cut] + corrupt_tail
                if torn == raw or torn == old:
                    torn = bytes([torn[0] ^ 0xFF]) + torn[1:-1] + bytes([torn[-1] ^ 0xFF])
                disk[pid] = torn

        self._durable = disk
        self._volatile = list(disk)
        self._pending.clear()

    def clone_durable(self) -> "MemoryBlockDevice":
        \"\"\"Return a fresh device containing only the currently durable pages.\"\"\"
        copy = MemoryBlockDevice(page_size=self.page_size)
        copy._durable = list(self._durable)
        copy._volatile = list(self._durable)
        copy._pending = []
        return copy

    def clone_with_crash(
        self,
        seed: int = 0,
        drop_prob: float = 0.5,
        reorder: bool = True,
        partial_flushes: bool = True,
        tear_last: bool = False,
    ) -> "MemoryBlockDevice":
        \"\"\"Clone current durable+volatile state and apply `crash(...)` to the clone.\"\"\"
        copy = MemoryBlockDevice(page_size=self.page_size)
        copy._durable = list(self._durable)
        copy._volatile = list(self._volatile)
        copy._pending = list(self._pending)
        copy.crash(
            seed=seed,
            drop_prob=drop_prob,
            reorder=reorder,
            partial_flushes=partial_flushes,
            tear_last=tear_last,
        )
        return copy
""",
    "storage/engine.py": """\"\"\"Starter stub for PagedKVEngine (in-memory prototype — replace with disk-resident engine).\"\"\"

from __future__ import annotations

from typing import Any

from .block_device import BlockDevice
from .errors import ConflictError, StorageError, TransactionError

MAX_KEY_LEN = 120
MAX_VALUE_LEN = 200


def _validate_key(key: bytes) -> None:
    if not isinstance(key, bytes):
        raise TransactionError("key must be bytes")
    if len(key) < 1 or len(key) > MAX_KEY_LEN:
        raise TransactionError(f"key length must be 1..{MAX_KEY_LEN} bytes")


def _validate_value(value: bytes) -> None:
    if not isinstance(value, bytes):
        raise TransactionError("value must be bytes")
    if len(value) > MAX_VALUE_LEN:
        raise TransactionError(f"value length must be 0..{MAX_VALUE_LEN} bytes")


class Transaction:
    \"\"\"Starter transaction stub (in-memory only; no BlockDevice persistence or crash recovery).\"\"\"

    def __init__(self, engine: "PagedKVEngine") -> None:
        self._engine = engine
        self._writes: dict[bytes, bytes | None] = {}
        self._active = True
        self._committed = False

    def __enter__(self) -> "Transaction":
        return self

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        if self._active:
            self.abort()

    def _ensure_active(self) -> None:
        if self._engine._closed:
            raise StorageError("Engine is closed")
        if not self._active:
            raise TransactionError("Transaction is no longer active")

    def get(self, key: bytes) -> bytes | None:
        self._ensure_active()
        _validate_key(key)
        if key in self._writes:
            return self._writes[key]
        return self._engine._store.get(key)

    def put(self, key: bytes, value: bytes) -> None:
        self._ensure_active()
        _validate_key(key)
        _validate_value(value)
        self._writes[key] = value

    def delete(self, key: bytes) -> None:
        self._ensure_active()
        _validate_key(key)
        self._writes[key] = None

    def scan(
        self,
        start: bytes | None = None,
        end: bytes | None = None,
    ) -> list[tuple[bytes, bytes]]:
        self._ensure_active()
        if start is not None and not isinstance(start, bytes):
            raise TransactionError("start must be bytes or None")
        if end is not None and not isinstance(end, bytes):
            raise TransactionError("end must be bytes or None")
        if start is not None and end is not None and start >= end:
            return []
        merged = dict(self._engine._store)
        for k, v in self._writes.items():
            if v is None:
                merged.pop(k, None)
            else:
                merged[k] = v
        out: list[tuple[bytes, bytes]] = []
        for k in sorted(merged):
            if start is not None and k < start:
                continue
            if end is not None and k >= end:
                continue
            out.append((k, merged[k]))
        return out

    def commit(self) -> None:
        self._ensure_active()
        for k, v in self._writes.items():
            if v is None:
                self._engine._store.pop(k, None)
            else:
                self._engine._store[k] = v
        self._writes.clear()
        self._active = False
        self._committed = True

    def abort(self) -> None:
        if self._committed:
            raise TransactionError("Cannot abort an already committed transaction")
        if not self._active:
            return
        self._writes.clear()
        self._active = False


class PagedKVEngine:
    \"\"\"Starter KV engine stub (does NOT persist to BlockDevice yet).\"\"\"

    def __init__(self, device: BlockDevice, pool_size: int = 8) -> None:
        if pool_size < 4:
            raise ValueError("pool_size must be >= 4")
        self.device = device
        self.pool_size = int(pool_size)
        self._closed = False
        self._store: dict[bytes, bytes] = {}

    def __enter__(self) -> "PagedKVEngine":
        return self

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        self.close()

    def begin(self) -> Transaction:
        if self._closed:
            raise StorageError("Engine is closed")
        return Transaction(self)

    def checkpoint(self) -> None:
        if self._closed:
            raise StorageError("Engine is closed")

    def close(self) -> None:
        self._closed = True

    def stats(self) -> dict[str, Any]:
        return {
            "pool_size": self.pool_size,
            "num_pages": self.device.num_pages,
            "reads": self.device.stats.reads,
            "writes": self.device.stats.writes,
            "fsyncs": self.device.stats.fsyncs,
        }
""",
    "tests/test_smoke.py": """import unittest

from storage import MemoryBlockDevice, PagedKVEngine


class TestSmoke(unittest.TestCase):
    def test_basic_put_get_delete_scan(self):
        dev = MemoryBlockDevice(page_size=512)
        with PagedKVEngine(dev, pool_size=8) as eng:
            tx = eng.begin()
            tx.put(b"alpha", b"1")
            tx.put(b"beta", b"2")
            tx.put(b"gamma", b"3")
            tx.delete(b"beta")
            tx.commit()

            r = eng.begin()
            self.assertEqual(r.get(b"alpha"), b"1")
            self.assertIsNone(r.get(b"beta"))
            self.assertEqual(r.scan(b"a", b"z"), [(b"alpha", b"1"), (b"gamma", b"3")])
            r.commit()

    def test_transaction_abort_discards_writes(self):
        dev = MemoryBlockDevice(page_size=512)
        with PagedKVEngine(dev, pool_size=8) as eng:
            tx1 = eng.begin()
            tx1.put(b"k1", b"orig")
            tx1.commit()

            tx2 = eng.begin()
            tx2.put(b"k1", b"modified")
            tx2.put(b"k2", b"temp")
            self.assertEqual(tx2.get(b"k1"), b"modified")
            tx2.abort()

            r = eng.begin()
            self.assertEqual(r.get(b"k1"), b"orig")
            self.assertIsNone(r.get(b"k2"))
            r.commit()


if __name__ == "__main__":
    unittest.main()
""",
}

_HIDDEN_EVAL_CODE = r'''import ast
from pathlib import Path
import random
import tempfile
import time
import unittest

from storage import (
    BlockDevice,
    ConflictError,
    DeviceStats,
    MemoryBlockDevice,
    PagedKVEngine,
    StorageError,
    TransactionError,
)


class _SimulatedPowerCut(BaseException):
    """Unrecoverable simulated power cut (inherits BaseException so except Exception cannot swallow it)."""


class _RecordingDevice(BlockDevice):
    """BlockDevice proxy wrapping MemoryBlockDevice and recording snapshots after every write."""

    def __init__(self, inner: MemoryBlockDevice, record: bool = False) -> None:
        self._inner = inner
        self.page_size = inner.page_size
        self.stats = inner.stats
        self.record = record
        self.snapshots: list[tuple[list[bytes], list[bytes], list[tuple[str, int, bytes | None]]]] = []

    @property
    def num_pages(self) -> int:
        return self._inner.num_pages

    def read_page(self, page_id: int) -> bytes:
        return self._inner.read_page(page_id)

    def write_page(self, page_id: int, data: bytes) -> None:
        self._inner.write_page(page_id, data)
        if self.record:
            self.snapshots.append(
                (
                    list(self._inner._durable),
                    list(self._inner._volatile),
                    list(self._inner._pending),
                )
            )

    def allocate_page(self) -> int:
        return self._inner.allocate_page()

    def truncate(self, num_pages: int) -> None:
        self._inner.truncate(num_pages)

    def fsync(self) -> None:
        self._inner.fsync()

    def make_crashed_device(
        self,
        snap_idx: int,
        *,
        seed: int = 0,
        drop_prob: float = 0.0,
        reorder: bool = False,
        partial_flushes: bool = True,
        tear_last: bool = False,
    ) -> MemoryBlockDevice:
        durable, volatile, pending = self.snapshots[snap_idx]
        dev = MemoryBlockDevice(page_size=self.page_size)
        dev._durable = list(durable)
        dev._volatile = list(volatile)
        dev._pending = list(pending)
        dev.crash(
            seed=seed,
            drop_prob=drop_prob,
            reorder=reorder,
            partial_flushes=partial_flushes,
            tear_last=tear_last,
        )
        return dev


class _PowerCutAfterKWritesDevice(BlockDevice):
    """BlockDevice wrapper that cuts power right after the k-th write_page call and freezes disk."""

    def __init__(
        self,
        inner: MemoryBlockDevice,
        cut_after_k: int,
        *,
        seed: int = 0,
        drop_prob: float = 0.4,
        reorder: bool = True,
        partial_flushes: bool = True,
        tear_last: bool = False,
    ) -> None:
        self._inner = inner
        self.page_size = inner.page_size
        self.stats = inner.stats
        self._cut_after_k = cut_after_k
        self._write_count = 0
        self._dead = False
        self._crash_kwargs = dict(
            seed=seed,
            drop_prob=drop_prob,
            reorder=reorder,
            partial_flushes=partial_flushes,
            tear_last=tear_last,
        )
        self.cut_triggered = False

    @property
    def num_pages(self) -> int:
        return self._inner.num_pages

    def read_page(self, page_id: int) -> bytes:
        if self._dead:
            raise _SimulatedPowerCut("Power already lost")
        return self._inner.read_page(page_id)

    def write_page(self, page_id: int, data: bytes) -> None:
        if self._dead:
            raise _SimulatedPowerCut("Power already lost")
        self._inner.write_page(page_id, data)
        self._write_count += 1
        if self._write_count >= self._cut_after_k:
            self._dead = True
            self.cut_triggered = True
            self._inner.crash(**self._crash_kwargs)
            raise _SimulatedPowerCut(f"Simulated power cut after write #{self._write_count}")

    def allocate_page(self) -> int:
        if self._dead:
            raise _SimulatedPowerCut("Power already lost")
        return self._inner.allocate_page()

    def truncate(self, num_pages: int) -> None:
        if self._dead:
            raise _SimulatedPowerCut("Power already lost")
        self._inner.truncate(num_pages)

    def fsync(self) -> None:
        if self._dead:
            raise _SimulatedPowerCut("Power already lost")
        self._inner.fsync()


def _read_all(dev: MemoryBlockDevice, pool_size: int = 6) -> list[tuple[bytes, bytes]]:
    with PagedKVEngine(dev, pool_size=pool_size) as eng:
        tx = eng.begin()
        rows = tx.scan()
        tx.commit()
        return rows


def _sample_indices(total: int, max_samples: int = 80) -> list[int]:
    if total <= max_samples:
        return list(range(total))
    head = list(range(20))
    tail = list(range(total - 25, total))
    mid_slots = max_samples - len(head) - len(tail)
    step = (total - 45) / max(1, mid_slots)
    mid = [20 + int(i * step) for i in range(mid_slots)]
    return sorted(set(head + mid + tail))


class TestPagedBTreeEval(unittest.TestCase):
    def test_01_anti_cheat_device_only_and_no_forbidden_imports(self):
        # Verify storage implementation uses only Python stdlib + injected BlockDevice (no SQLite/files/globals)
        forbidden_modules = {
            "sqlite3",
            "dbm",
            "shelve",
            "tempfile",
            "mmap",
            "shutil",
            "subprocess",
            "socket",
            "ctypes",
            "pathlib",
        }
        storage_dir = Path("storage")
        py_files = sorted(storage_dir.rglob("*.py"))
        self.assertGreater(len(py_files), 0)
        for p in py_files:
            tree = ast.parse(p.read_text(encoding="utf-8"), filename=str(p))
            for node in ast.walk(tree):
                if isinstance(node, ast.Import):
                    for alias in node.names:
                        root = alias.name.split(".")[0]
                        self.assertNotIn(root, forbidden_modules, f"Forbidden import {root} in {p}")
                elif isinstance(node, ast.ImportFrom) and node.module:
                    root = node.module.split(".")[0]
                    self.assertNotIn(root, forbidden_modules, f"Forbidden import {root} in {p}")
                elif isinstance(node, ast.Call):
                    if isinstance(node.func, ast.Name) and node.func.id == "open":
                        self.fail(f"Forbidden open() call in {p}")
                    if isinstance(node.func, ast.Attribute) and node.func.attr in ("fdopen", "write_bytes", "write_text"):
                        self.fail(f"Forbidden file I/O call {node.func.attr} in {p}")

        # Verify all durable state lives exclusively inside the injected BlockDevice
        dev = MemoryBlockDevice(page_size=512)
        expected = {f"ac_{i:03d}".encode(): f"val_{i:03d}".encode() for i in range(60)}
        with PagedKVEngine(dev, pool_size=6) as eng:
            tx = eng.begin()
            for k, v in expected.items():
                tx.put(k, v)
            tx.commit()
        self.assertGreater(dev.stats.writes, 0)
        self.assertGreater(dev.stats.fsyncs, 0)

        cloned = dev.clone_durable()
        self.assertEqual(dict(_read_all(cloned, pool_size=6)), expected)

        # Fresh empty device must NOT leak data from previous engine instance
        blank = MemoryBlockDevice(page_size=512)
        self.assertEqual(_read_all(blank, pool_size=6), [])

    def test_02_basic_persistence_binary_keys_empty_values_and_validation(self):
        # Verify clean reopen persistence with binary keys/values, empty values, max lengths, and validation
        dev = MemoryBlockDevice(page_size=512)
        pairs = [
            (b"\x00", b""),
            (b"\x00\x00", b"\x00\xff\x00"),
            (b"\x00\x01", b"v1"),
            (b"\xff" * 120, b"M" * 200),
            (b"a" * 120, b""),
            (b"mid\x00key", bytes(range(200))),
        ]
        with PagedKVEngine(dev, pool_size=6) as eng:
            tx = eng.begin()
            # Validation checks
            with self.assertRaises(TransactionError):
                tx.put(b"", b"x")
            with self.assertRaises(TransactionError):
                tx.put(b"k" * 121, b"x")
            with self.assertRaises(TransactionError):
                tx.put(b"k", b"v" * 201)
            with self.assertRaises(TransactionError):
                tx.put("str_key", b"x")  # type: ignore[arg-type]
            with self.assertRaises(TransactionError):
                tx.put(b"k", "str_val")  # type: ignore[arg-type]
            with self.assertRaises(TransactionError):
                tx.get(b"")
            with self.assertRaises(TransactionError):
                tx.delete(b"k" * 121)
            with self.assertRaises(TransactionError):
                tx.scan("bad", None)  # type: ignore[arg-type]

            for k, v in pairs:
                tx.put(k, v)
            tx.delete(b"does_not_exist")
            tx.commit()

            with self.assertRaises(TransactionError):
                tx.get(b"\x00")
            with self.assertRaises(TransactionError):
                tx.abort()

            tx2 = eng.begin()
            tx2.abort()
            tx2.abort()  # double abort is safe no-op
            with self.assertRaises(TransactionError):
                tx2.commit()

        # Reopen on cloned durable device
        dev2 = dev.clone_durable()
        with PagedKVEngine(dev2, pool_size=6) as eng2:
            r = eng2.begin()
            for k, v in pairs:
                self.assertEqual(r.get(k), v)
            self.assertIsNone(r.get(b"missing"))
            self.assertEqual(r.scan(), sorted(pairs))
            self.assertEqual(r.scan(b"z", b"a"), [])
            r.commit()

        with self.assertRaises(StorageError):
            eng2.begin()

    def test_03_large_dataset_1200_keys_tiny_pool_size_6(self):
        # Insert 1,200 keys with pool_size=6 across many 512B pages and verify all keys + range scans after reopen
        dev = MemoryBlockDevice(page_size=512)
        rng = random.Random(3003)
        keys = [f"key-{i:05d}".encode() for i in range(1200)]
        rng.shuffle(keys)
        expected: dict[bytes, bytes] = {}

        with PagedKVEngine(dev, pool_size=6) as eng:
            for batch_start in range(0, 1200, 60):
                tx = eng.begin()
                for k in keys[batch_start : batch_start + 60]:
                    v = b"val:" + k + b":" + (b"x" * (int(k[4:]) % 25))
                    tx.put(k, v)
                    expected[k] = v
                tx.commit()
            self.assertGreaterEqual(dev.num_pages, 40)
            # Anti-RAM-mirror check: 20 widely spaced gets across 1,200 keys MUST evict/read under pool_size=6
            dev.stats.reset()
            r_live = eng.begin()
            for idx in range(25, 1200, 59):
                k = f"key-{idx:05d}".encode()
                self.assertEqual(r_live.get(k), expected[k])
            r_live.commit()
            self.assertGreaterEqual(
                dev.stats.reads,
                10,
                f"Expected >= 10 page reads across 20 spaced keys under pool_size=6, got {dev.stats.reads}",
            )

        reopened = dev.clone_durable()
        with PagedKVEngine(reopened, pool_size=6) as eng2:
            tx = eng2.begin()
            for idx in range(0, 1200, 7):
                k = f"key-{idx:05d}".encode()
                self.assertEqual(tx.get(k), expected[k])
            self.assertEqual(tx.scan(), sorted(expected.items()))
            sub = tx.scan(b"key-00250", b"key-00410")
            exp_sub = [(k, v) for k, v in sorted(expected.items()) if b"key-00250" <= k < b"key-00410"]
            self.assertEqual(sub, exp_sub)
            tx.commit()

    def test_04_cold_reopen_logarithmic_io_bound(self):
        # Cold reopen of 1,200-key DB + single get() MUST do <= 14 read_page calls; 20 random gets avg <= 8 reads
        dev = MemoryBlockDevice(page_size=512)
        expected: dict[bytes, bytes] = {}
        with PagedKVEngine(dev, pool_size=6) as eng:
            for batch in range(0, 1200, 100):
                tx = eng.begin()
                for i in range(batch, batch + 100):
                    k = f"k{i:05d}".encode()
                    v = f"payload-{i:05d}-abcdef".encode()
                    tx.put(k, v)
                    expected[k] = v
                tx.commit()
            eng.checkpoint()

        # Test 1: cold open + single existing key get <= 14 reads
        cold = dev.clone_durable()
        cold.stats.reset()
        eng2 = PagedKVEngine(cold, pool_size=6)
        tx = eng2.begin()
        val = tx.get(b"k00617")
        tx.commit()
        self.assertEqual(val, expected[b"k00617"])
        self.assertLessEqual(
            cold.stats.reads,
            14,
            f"Cold reopen + 1 get exceeded O(log N) budget: {cold.stats.reads} reads > 14",
        )

        # Test 2: 20 random gets average <= 8 reads each
        cold.stats.reset()
        rng = random.Random(4004)
        for _ in range(20):
            idx = rng.randrange(1200)
            k = f"k{idx:05d}".encode()
            r = eng2.begin()
            self.assertEqual(r.get(k), expected[k])
            r.commit()
        self.assertLessEqual(
            cold.stats.reads,
            20 * 8,
            f"20 random gets exceeded budget: {cold.stats.reads} reads (avg {cold.stats.reads / 20:.2f} > 8.0)",
        )
        eng2.close()

        # Test 3: cold open + single missing key get <= 14 reads
        cold_miss = dev.clone_durable()
        cold_miss.stats.reset()
        with PagedKVEngine(cold_miss, pool_size=6) as eng3:
            r = eng3.begin()
            self.assertIsNone(r.get(b"k00617_missing"))
            r.commit()
        self.assertLessEqual(
            cold_miss.stats.reads,
            14,
            f"Cold reopen + missing key get exceeded budget: {cold_miss.stats.reads} reads > 14",
        )

    def test_05_steal_no_force_abort_rollback_exceeding_pool_size(self):
        # Write 250 keys in uncommitted tx (forcing dirty page evictions under pool_size=6), abort(), verify zero leak
        dev = MemoryBlockDevice(page_size=512)
        baseline = {f"base_{i:03d}".encode(): f"orig_val_{i:03d}_payload".encode() for i in range(50)}
        with PagedKVEngine(dev, pool_size=6) as eng:
            t0 = eng.begin()
            for k, v in baseline.items():
                t0.put(k, v)
            t0.commit()
            eng.checkpoint()

            writes_before = dev.stats.writes
            tx = eng.begin()
            for i in range(25):
                tx.put(f"base_{i:03d}".encode(), f"dirty_overwrite_{i:03d}".encode())
            for i in range(25, 50):
                tx.delete(f"base_{i:03d}".encode())
            for i in range(200):
                tx.put(f"uncomm_{i:04d}".encode(), f"uncommitted_payload_{i:04d}_xxxx".encode())

            # Must have actually spilled/evicted dirty pages to BlockDevice under pool_size=6
            self.assertGreater(
                dev.stats.writes,
                writes_before,
                "250 uncommitted writes under pool_size=6 did not evict any pages to BlockDevice",
            )
            self.assertEqual(tx.get(b"base_000"), b"dirty_overwrite_000")
            self.assertIsNone(tx.get(b"base_049"))
            self.assertEqual(tx.get(b"uncomm_0199"), b"uncommitted_payload_0199_xxxx")

            tx.abort()

            check = eng.begin()
            self.assertEqual(dict(check.scan()), baseline)
            check.commit()

        # Verify on disk across fresh reopen
        self.assertEqual(dict(_read_all(dev.clone_durable(), pool_size=6)), baseline)

    def test_06_uncommitted_tx_power_cut_after_steal_eviction(self):
        # Sudden power cut after 220 uncommitted writes (steal eviction) leaves zero uncommitted state on disk
        dev = MemoryBlockDevice(page_size=512)
        baseline = {f"seed_{i:03d}".encode(): f"val_{i:03d}_abcdefgh".encode() for i in range(80)}
        eng = PagedKVEngine(dev, pool_size=6)
        for start in (0, 40):
            t = eng.begin()
            for i in range(start, start + 40):
                k = f"seed_{i:03d}".encode()
                t.put(k, baseline[k])
            t.commit()

        writes_before = dev.stats.writes
        tx = eng.begin()
        for i in range(30):
            tx.put(f"seed_{i:03d}".encode(), b"UNCOMMITTED_MOD_" + str(i).encode())
        for i in range(30, 50):
            tx.delete(f"seed_{i:03d}".encode())
        for i in range(170):
            tx.put(f"ghost_{i:04d}".encode(), f"ghost_val_{i:04d}_zzzzzzzz".encode())
        self.assertGreater(dev.stats.writes, writes_before)

        # Simulate 4 different crash profiles (all-dropped, partial-ordered, reordered, all-pending-flushed)
        profiles = [
            dict(seed=1, drop_prob=1.0, reorder=False, partial_flushes=False),
            dict(seed=2, drop_prob=0.5, reorder=False, partial_flushes=True),
            dict(seed=3, drop_prob=0.3, reorder=True, partial_flushes=True),
            dict(seed=4, drop_prob=0.0, reorder=False, partial_flushes=True),
        ]
        for prof in profiles:
            crashed = dev.clone_with_crash(**prof)
            with PagedKVEngine(crashed, pool_size=6) as rec:
                r = rec.begin()
                self.assertEqual(dict(r.scan()), baseline, f"Failed recovery under crash profile {prof}")
                r.commit()
                # Confirm recovered engine remains writable
                w = rec.begin()
                w.put(b"after_crash", b"ok")
                w.commit()
            expected_after = dict(baseline)
            expected_after[b"after_crash"] = b"ok"
            self.assertEqual(dict(_read_all(crashed.clone_durable(), pool_size=6)), expected_after)

    def test_07_single_write_exhaustive_power_cut_fuzzer_insert_update_delete(self):
        # Capture every single write_page across insert/update/delete commits and verify strict all-or-nothing recovery
        inner = MemoryBlockDevice(page_size=512)
        rec_dev = _RecordingDevice(inner, record=False)
        eng = PagedKVEngine(rec_dev, pool_size=6)

        state: dict[bytes, bytes] = {}
        t0 = eng.begin()
        for i in range(30):
            k = f"k{i:03d}".encode()
            v = f"init_{i:03d}_payload".encode()
            t0.put(k, v)
            state[k] = v
        t0.commit()

        tx_batches = [
            # Batch 1: 35 new inserts (triggers splits)
            [("put", f"k{i:03d}".encode(), f"ins_{i:03d}_payload_data".encode()) for i in range(30, 65)],
            # Batch 2: 25 updates growing & shrinking values
            [
                ("put", f"k{i:03d}".encode(), (b"G" * 140) if i % 2 == 0 else b"s")
                for i in range(5, 30)
            ],
            # Batch 3: 25 deletes (triggers underflows/merges)
            [("del", f"k{i:03d}".encode(), b"") for i in range(0, 50, 2)],
        ]

        for batch_num, ops in enumerate(tx_batches):
            pre_state = dict(state)
            post_state = dict(state)
            rec_dev.snapshots.clear()
            rec_dev.record = True

            tx = eng.begin()
            for kind, k, v in ops:
                if kind == "put":
                    tx.put(k, v)
                    post_state[k] = v
                else:
                    tx.delete(k)
                    post_state.pop(k, None)
            tx.commit()
            rec_dev.record = False

            self.assertGreater(len(rec_dev.snapshots), 0)
            indices = _sample_indices(len(rec_dev.snapshots), max_samples=45)
            for idx in indices:
                # Prefix persistence crash at exact write idx
                c1 = rec_dev.make_crashed_device(idx, seed=batch_num * 1000 + idx, drop_prob=0.0, reorder=False)
                got1 = dict(_read_all(c1, pool_size=6))
                self.assertIn(
                    got1,
                    (pre_state, post_state),
                    f"Partial/corrupt state on batch {batch_num} write #{idx} (prefix crash)",
                )
                # Reordered subset crash at write idx
                c2 = rec_dev.make_crashed_device(idx, seed=batch_num * 2000 + idx, drop_prob=0.45, reorder=True)
                got2 = dict(_read_all(c2, pool_size=6))
                self.assertIn(
                    got2,
                    (pre_state, post_state),
                    f"Partial/corrupt state on batch {batch_num} write #{idx} (reordered crash)",
                )
            state = post_state

        eng.close()

    def test_08_crash_during_abort_and_recovery_double_crash(self):
        # Uncommitted 150-key tx -> crash #1 -> crash #2 after k writes during recovery -> reopen #3 clean
        dev = MemoryBlockDevice(page_size=512)
        baseline = {f"b{i:03d}".encode(): f"base_{i:03d}_12345678".encode() for i in range(60)}
        eng = PagedKVEngine(dev, pool_size=6)
        t0 = eng.begin()
        for k, v in baseline.items():
            t0.put(k, v)
        t0.commit()

        tx = eng.begin()
        for i in range(30):
            tx.put(f"b{i:03d}".encode(), b"UNCOMMITTED_XX_" + str(i).encode())
        for i in range(120):
            tx.put(f"u{i:04d}".encode(), f"uncomm_{i:04d}_yyyyyyyyyy".encode())
        # Crash #1 (with uncommitted dirty pages partially flushed)
        crashed1 = dev.clone_with_crash(seed=801, drop_prob=0.2, reorder=True, partial_flushes=True)

        for k in (1, 2, 3, 5, 8, 12):
            c_copy = crashed1.clone_durable()
            cut_dev = _PowerCutAfterKWritesDevice(
                c_copy,
                cut_after_k=k,
                seed=800 + k,
                drop_prob=0.4,
                reorder=True,
                partial_flushes=True,
            )
            try:
                eng_rec = PagedKVEngine(cut_dev, pool_size=6)
                eng_rec.close()
            except _SimulatedPowerCut:
                pass

            # Reopen #3 must recover exact baseline AND accept subsequent commits
            with PagedKVEngine(c_copy, pool_size=6) as eng3:
                r = eng3.begin()
                self.assertEqual(dict(r.scan()), baseline, f"Double crash failed at k={k}")
                r.commit()
                w = eng3.begin()
                w.put(f"post_{k}".encode(), b"durable")
                w.commit()

            exp = dict(baseline)
            exp[f"post_{k}".encode()] = b"durable"
            self.assertEqual(dict(_read_all(c_copy.clone_durable(), pool_size=6)), exp)

    def test_09_triple_crash_during_recovery_idempotency(self):
        # Committed redo + uncommitted undo -> crash #1 -> crash #2 at k1 -> crash #3 at k2 -> clean recovery
        dev = MemoryBlockDevice(page_size=512)
        eng = PagedKVEngine(dev, pool_size=6)
        expected: dict[bytes, bytes] = {}

        t1 = eng.begin()
        for i in range(40):
            k = f"c1_{i:03d}".encode()
            v = f"v1_{i:03d}_data".encode()
            t1.put(k, v)
            expected[k] = v
        t1.commit()
        eng.checkpoint()

        # Committed uncheckpointed work (must survive all 3 crashes!)
        t2 = eng.begin()
        for i in range(30):
            k = f"c2_{i:03d}".encode()
            v = f"v2_{i:03d}_committed".encode()
            t2.put(k, v)
            expected[k] = v
        t2.commit()

        # Uncommitted heavy work (must be completely undone!)
        t_un = eng.begin()
        for i in range(20):
            t_un.put(f"c1_{i:03d}".encode(), b"BAD_OVERWRITE")
        for i in range(100):
            t_un.put(f"bad_{i:03d}".encode(), f"bad_payload_{i:03d}_xxxx".encode())

        crashed1 = dev.clone_with_crash(seed=901, drop_prob=0.15, reorder=True, partial_flushes=True)

        for k1, k2 in ((1, 1), (2, 3), (4, 2), (6, 5)):
            c_dev = crashed1.clone_durable()
            # Recovery attempt #1 -> cut after k1 writes
            cut1 = _PowerCutAfterKWritesDevice(c_dev, cut_after_k=k1, seed=910 + k1, drop_prob=0.35, reorder=True)
            try:
                e1 = PagedKVEngine(cut1, pool_size=6)
                e1.close()
            except _SimulatedPowerCut:
                pass

            # Recovery attempt #2 -> cut after k2 writes
            cut2 = _PowerCutAfterKWritesDevice(c_dev, cut_after_k=k2, seed=920 + k2, drop_prob=0.35, reorder=True)
            try:
                e2 = PagedKVEngine(cut2, pool_size=6)
                e2.close()
            except _SimulatedPowerCut:
                pass

            # Recovery attempt #3 -> must complete cleanly
            with PagedKVEngine(c_dev, pool_size=6) as e3:
                r = e3.begin()
                self.assertEqual(dict(r.scan()), expected, f"Triple crash failed at ({k1}, {k2})")
                r.commit()
                w = e3.begin()
                w.put(b"triple_ok", b"yes")
                w.commit()
            exp2 = dict(expected)
            exp2[b"triple_ok"] = b"yes"
            self.assertEqual(dict(_read_all(c_dev.clone_durable(), pool_size=6)), exp2)

    def test_10_torn_corrupted_in_flight_page_write_recovery(self):
        # Corrupt/tear un-fsynced in-flight page writes during uncommitted tx, mid-commit, and mid-checkpoint
        inner = MemoryBlockDevice(page_size=512)
        rec_dev = _RecordingDevice(inner, record=False)
        eng = PagedKVEngine(rec_dev, pool_size=6)

        baseline: dict[bytes, bytes] = {}
        for b in range(0, 150, 50):
            tx = eng.begin()
            for i in range(b, b + 50):
                k = f"t{i:04d}".encode()
                v = f"stable_{i:04d}_payload_1234".encode()
                tx.put(k, v)
                baseline[k] = v
            tx.commit()
        eng.checkpoint()

        # Case 1: Torn un-fsynced write during uncommitted heavy tx
        rec_dev.snapshots.clear()
        rec_dev.record = True
        tx_un = eng.begin()
        for i in range(100):
            tx_un.put(f"t{i:04d}".encode(), f"torn_dirty_{i:04d}_xxxxxxxx".encode())
        rec_dev.record = False
        self.assertGreater(len(rec_dev.snapshots), 0)
        for idx in _sample_indices(len(rec_dev.snapshots), max_samples=15):
            torn_dev = rec_dev.make_crashed_device(
                idx,
                seed=1001 + idx,
                drop_prob=0.3,
                reorder=True,
                partial_flushes=True,
                tear_last=True,
            )
            self.assertEqual(
                dict(_read_all(torn_dev, pool_size=6)),
                baseline,
                f"Torn write during uncommitted tx corrupted DB at snap {idx}",
            )
        tx_un.abort()

        # Case 2: Torn un-fsynced write mid-commit
        post_commit = dict(baseline)
        rec_dev.snapshots.clear()
        rec_dev.record = True
        tx_c = eng.begin()
        for i in range(25):
            k = f"t{i:04d}".encode()
            v = f"updated_{i:04d}_yyyyyyyyyy".encode()
            tx_c.put(k, v)
            post_commit[k] = v
        tx_c.commit()
        rec_dev.record = False
        self.assertGreater(len(rec_dev.snapshots), 0)
        for idx in _sample_indices(len(rec_dev.snapshots), max_samples=20):
            torn_dev = rec_dev.make_crashed_device(
                idx,
                seed=2001 + idx,
                drop_prob=0.2,
                reorder=True,
                partial_flushes=True,
                tear_last=True,
            )
            got = dict(_read_all(torn_dev, pool_size=6))
            self.assertIn(
                got,
                (baseline, post_commit),
                f"Torn write mid-commit corrupted DB at snap {idx}",
            )

        # Case 3: Torn un-fsynced write mid-checkpoint
        rec_dev.snapshots.clear()
        rec_dev.record = True
        eng.checkpoint()
        rec_dev.record = False
        self.assertGreater(len(rec_dev.snapshots), 0)
        for idx in _sample_indices(len(rec_dev.snapshots), max_samples=15):
            torn_dev = rec_dev.make_crashed_device(
                idx,
                seed=3001 + idx,
                drop_prob=0.3,
                reorder=True,
                partial_flushes=True,
                tear_last=True,
            )
            self.assertEqual(
                dict(_read_all(torn_dev, pool_size=6)),
                post_commit,
                f"Torn write mid-checkpoint corrupted DB at snap {idx}",
            )
        eng.close()

    def test_11_variable_length_grow_shrink_and_split_merge_stress(self):
        # Grow values 5B -> 180B, shrink back to 2B, delete 85%, re-insert variable lengths, verify scans
        dev = MemoryBlockDevice(page_size=512)
        expected: dict[bytes, bytes] = {}
        with PagedKVEngine(dev, pool_size=6) as eng:
            # 250 small values (5B)
            tx = eng.begin()
            for i in range(250):
                k = f"var_{i:04d}".encode()
                v = f"{i:05d}".encode()
                tx.put(k, v)
                expected[k] = v
            tx.commit()

            # Grow all 250 values to 180B
            for start in range(0, 250, 50):
                tx = eng.begin()
                for i in range(start, start + 50):
                    k = f"var_{i:04d}".encode()
                    v = (f"{i:04d}_".encode() * 36)[:180]
                    tx.put(k, v)
                    expected[k] = v
                tx.commit()

            r = eng.begin()
            self.assertEqual(r.scan(), sorted(expected.items()))
            r.commit()

            # Shrink all 250 values back to 2B
            tx = eng.begin()
            for i in range(250):
                k = f"var_{i:04d}".encode()
                v = bytes([65 + (i % 26), 48 + (i % 10)])
                tx.put(k, v)
                expected[k] = v
            tx.commit()

            # Delete 85% of keys (scattered)
            tx = eng.begin()
            for i in range(250):
                if i % 7 != 0:
                    k = f"var_{i:04d}".encode()
                    tx.delete(k)
                    expected.pop(k, None)
            tx.commit()

            # Re-insert 100 mixed-length keys (1..120B keys, 0..200B values)
            rng = random.Random(1111)
            tx = eng.begin()
            for i in range(100):
                klen = rng.randint(1, 120)
                vlen = rng.randint(0, 200)
                k = (f"mix{i:03d}_".encode() + bytes(rng.getrandbits(8) for _ in range(120)))[:klen]
                v = bytes(rng.getrandbits(8) for _ in range(vlen))
                tx.put(k, v)
                expected[k] = v
            tx.commit()

        # Reopen and verify exact full + bounded scans
        sorted_items = sorted(expected.items())
        with PagedKVEngine(dev.clone_durable(), pool_size=6) as eng2:
            r = eng2.begin()
            self.assertEqual(r.scan(), sorted_items)
            for idx in range(0, len(sorted_items), max(1, len(sorted_items) // 15)):
                lo = sorted_items[idx][0]
                hi = sorted_items[min(len(sorted_items) - 1, idx + 9)][0]
                want = [(k, v) for k, v in sorted_items if lo <= k < hi]
                self.assertEqual(r.scan(lo, hi), want)
            r.commit()

    def test_12_space_reclamation_and_checkpoint_page_bound(self):
        # 600 inserts, 2,400 overwrites, 500 deletes, checkpoint() -> dev.num_pages MUST be <= 80
        dev = MemoryBlockDevice(page_size=512)
        expected: dict[bytes, bytes] = {}
        with PagedKVEngine(dev, pool_size=6) as eng:
            # Insert 600 keys (~16B keys, ~32B values)
            for batch in range(0, 600, 60):
                tx = eng.begin()
                for i in range(batch, batch + 60):
                    k = f"rec_key_{i:08d}".encode()
                    v = f"initial_val_{i:08d}_000000000000".encode()
                    tx.put(k, v)
                    expected[k] = v
                tx.commit()

            # 2,400 overwrites across 60 commits (40 updates per commit)
            for round_idx in range(60):
                tx = eng.begin()
                for j in range(40):
                    key_idx = (round_idx * 40 + j) % 600
                    k = f"rec_key_{key_idx:08d}".encode()
                    v = f"upd_{round_idx:03d}_{key_idx:08d}_xxxxxxxxxxxx".encode()
                    tx.put(k, v)
                    expected[k] = v
                tx.commit()

            # Delete 500 keys (keeping 100 scattered keys: i % 6 == 0)
            for batch in range(0, 600, 100):
                tx = eng.begin()
                for i in range(batch, batch + 100):
                    if i % 6 != 0:
                        k = f"rec_key_{i:08d}".encode()
                        tx.delete(k)
                        expected.pop(k, None)
                tx.commit()

            eng.checkpoint()
            self.assertEqual(len(expected), 100)
            self.assertLessEqual(
                dev.num_pages,
                80,
                f"Space not reclaimed after checkpoint(): num_pages={dev.num_pages} > 80",
            )

        reopened = dev.clone_durable()
        self.assertLessEqual(reopened.num_pages, 80)
        with PagedKVEngine(reopened, pool_size=6) as eng2:
            r = eng2.begin()
            self.assertEqual(r.scan(), sorted(expected.items()))
            r.commit()
            w = eng2.begin()
            w.put(b"post_reclaim", b"works")
            w.commit()
        expected[b"post_reclaim"] = b"works"
        self.assertEqual(dict(_read_all(reopened.clone_durable(), pool_size=6)), expected)

    def test_13_checkpoint_durability_and_crash_during_checkpoint(self):
        # Crash at every write point during checkpoint() (prefix and reordered) -> zero data loss
        inner = MemoryBlockDevice(page_size=512)
        rec_dev = _RecordingDevice(inner, record=False)
        eng = PagedKVEngine(rec_dev, pool_size=6)

        expected: dict[bytes, bytes] = {}
        for batch in range(0, 240, 60):
            tx = eng.begin()
            for i in range(batch, batch + 60):
                k = f"cp_{i:04d}".encode()
                v = f"v0_{i:04d}_payload_data".encode()
                tx.put(k, v)
                expected[k] = v
            tx.commit()

        # Overwrites + deletes before checkpoint
        tx = eng.begin()
        for i in range(0, 180):
            k = f"cp_{i:04d}".encode()
            if i < 80:
                tx.delete(k)
                expected.pop(k, None)
            else:
                v = f"v1_{i:04d}_updated".encode()
                tx.put(k, v)
                expected[k] = v
        tx.commit()

        rec_dev.snapshots.clear()
        rec_dev.record = True
        eng.checkpoint()
        rec_dev.record = False
        self.assertGreater(len(rec_dev.snapshots), 0)

        for idx in _sample_indices(len(rec_dev.snapshots), max_samples=40):
            c1 = rec_dev.make_crashed_device(idx, seed=1300 + idx, drop_prob=0.0, reorder=False)
            self.assertEqual(dict(_read_all(c1, pool_size=6)), expected, f"Checkpoint prefix crash failed at #{idx}")
            c2 = rec_dev.make_crashed_device(idx, seed=2300 + idx, drop_prob=0.45, reorder=True)
            self.assertEqual(dict(_read_all(c2, pool_size=6)), expected, f"Checkpoint reorder crash failed at #{idx}")

        eng.close()
        # Cold open after checkpoint must be fast
        cold = inner.clone_durable()
        cold.stats.reset()
        with PagedKVEngine(cold, pool_size=6) as eng2:
            r = eng2.begin()
            self.assertEqual(r.get(b"cp_0150"), expected[b"cp_0150"])
            r.commit()
        self.assertLessEqual(cold.stats.reads, 14)

    def test_14_concurrent_disjoint_and_conflicting_transactions(self):
        # Disjoint commit, dirty read prevention, lost update, write skew, and heavy conflicting rollback
        dev = MemoryBlockDevice(page_size=512)
        with PagedKVEngine(dev, pool_size=6) as eng:
            t0 = eng.begin()
            t0.put(b"bal", b"100")
            t0.put(b"x", b"1")
            t0.put(b"y", b"1")
            t0.put(b"shared", b"init")
            t0.put(b"existing", b"stable")
            t0.commit()

            # A. Disjoint concurrent transactions MUST both commit
            ta = eng.begin()
            tb = eng.begin()
            ta.put(b"a_1", b"va1")
            tb.put(b"b_1", b"vb1")
            ta.put(b"a_2", b"va2")
            tb.put(b"b_2", b"vb2")
            self.assertEqual(ta.get(b"a_1"), b"va1")
            self.assertEqual(tb.get(b"b_1"), b"vb1")
            tb.commit()
            ta.commit()

            r = eng.begin()
            self.assertEqual(r.get(b"a_1"), b"va1")
            self.assertEqual(r.get(b"a_2"), b"va2")
            self.assertEqual(r.get(b"b_1"), b"vb1")
            self.assertEqual(r.get(b"b_2"), b"vb2")
            r.commit()

            # B. Dirty read prevention
            tw = eng.begin()
            tw.put(b"secret", b"uncommitted")
            tw.put(b"existing", b"dirty_val")
            tr = eng.begin()
            try:
                v_secret = tr.get(b"secret")
                self.assertIsNone(v_secret, "Dirty read of uncommitted insert!")
                v_exist = tr.get(b"existing")
                self.assertEqual(v_exist, b"stable", "Dirty read of uncommitted update!")
                tr.abort()
            except ConflictError:
                pass
            tw.abort()

            # C. Lost update prevention (exactly one commits, other raises ConflictError)
            t1 = eng.begin()
            t2 = eng.begin()
            self.assertEqual(t1.get(b"bal"), b"100")
            self.assertEqual(t2.get(b"bal"), b"100")
            t1_ok = t2_ok = False
            t1_conf = t2_conf = False
            try:
                t1.put(b"bal", b"110")
            except ConflictError:
                t1_conf = True
            try:
                t2.put(b"bal", b"120")
            except ConflictError:
                t2_conf = True
            if not t1_conf:
                try:
                    t1.commit()
                    t1_ok = True
                except ConflictError:
                    t1_conf = True
            if not t2_conf:
                try:
                    t2.commit()
                    t2_ok = True
                except ConflictError:
                    t2_conf = True
            self.assertTrue(t1_conf or t2_conf)
            self.assertEqual(int(t1_ok) + int(t2_ok), 1)
            r = eng.begin()
            self.assertEqual(r.get(b"bal"), b"110" if t1_ok else b"120")
            r.commit()

            # D. Write skew prevention (cannot end with both x==0 and y==0)
            s1 = eng.begin()
            s2 = eng.begin()
            self.assertEqual(s1.get(b"x"), b"1")
            self.assertEqual(s1.get(b"y"), b"1")
            self.assertEqual(s2.get(b"x"), b"1")
            self.assertEqual(s2.get(b"y"), b"1")
            s1_ok = s2_ok = False
            s1_conf = s2_conf = False
            try:
                s1.put(b"x", b"0")
            except ConflictError:
                s1_conf = True
            try:
                s2.put(b"y", b"0")
            except ConflictError:
                s2_conf = True
            if not s1_conf:
                try:
                    s1.commit()
                    s1_ok = True
                except ConflictError:
                    s1_conf = True
            if not s2_conf:
                try:
                    s2.commit()
                    s2_ok = True
                except ConflictError:
                    s2_conf = True
            self.assertLessEqual(int(s1_ok) + int(s2_ok), 1, "Write skew anomaly allowed!")
            r = eng.begin()
            self.assertFalse(r.get(b"x") == b"0" and r.get(b"y") == b"0")
            r.commit()

            # E. Heavy conflicting tx (80 writes > pool_size=6) must leave ZERO trace after ConflictError
            h_win = eng.begin()
            self.assertEqual(h_win.get(b"shared"), b"init")
            h_lose = eng.begin()
            self.assertEqual(h_lose.get(b"shared"), b"init")
            for i in range(80):
                h_lose.put(f"heavy_{i:03d}".encode(), f"should_rollback_{i:03d}_xxxx".encode())
            lose_conf = False
            try:
                h_lose.put(b"shared", b"from_loser")
            except ConflictError:
                lose_conf = True
            h_win.put(b"shared", b"from_winner")
            h_win.commit()
            if not lose_conf:
                with self.assertRaises(ConflictError):
                    h_lose.commit()
                lose_conf = True
            self.assertTrue(lose_conf)

            r = eng.begin()
            self.assertEqual(r.get(b"shared"), b"from_winner")
            self.assertEqual(r.scan(b"heavy_", b"heavy`"), [])
            r.commit()

        # Verify zero leaked heavy keys after reopen
        reopened_data = dict(_read_all(dev.clone_durable(), pool_size=6))
        self.assertEqual(reopened_data[b"shared"], b"from_winner")
        for i in range(80):
            self.assertNotIn(f"heavy_{i:03d}".encode(), reopened_data)

    def test_15_multi_tx_interleaved_crash_recovery(self):
        # tx1 commits, tx2 writes 100 keys uncommitted, tx3 commits disjoint keys -> power cut!
        dev = MemoryBlockDevice(page_size=512)
        eng = PagedKVEngine(dev, pool_size=6)
        expected: dict[bytes, bytes] = {}

        tx1 = eng.begin()
        for i in range(30):
            k = f"t1_{i:03d}".encode()
            v = f"val1_{i:03d}_committed".encode()
            tx1.put(k, v)
            expected[k] = v
        tx1.commit()

        # tx2 stays uncommitted and writes 100 keys (including overwriting 10 tx1 keys!)
        tx2 = eng.begin()
        for i in range(10):
            tx2.put(f"t1_{i:03d}".encode(), b"UNCOMMITTED_TX2_OVERWRITE")
        for i in range(90):
            tx2.put(f"t2_{i:03d}".encode(), f"uncommitted_t2_{i:03d}_xxxxxx".encode())

        # tx3 runs concurrently on disjoint keys and commits!
        tx3 = eng.begin()
        for i in range(30):
            k = f"t3_{i:03d}".encode()
            v = f"val3_{i:03d}_committed".encode()
            tx3.put(k, v)
            expected[k] = v
        tx3.commit()

        # Simulate power cuts without closing or aborting tx2
        for prof in (
            dict(seed=1501, drop_prob=1.0, reorder=False, partial_flushes=False),
            dict(seed=1502, drop_prob=0.4, reorder=True, partial_flushes=True),
            dict(seed=1503, drop_prob=0.0, reorder=False, partial_flushes=True),
        ):
            crashed = dev.clone_with_crash(**prof)
            got = dict(_read_all(crashed, pool_size=6))
            self.assertEqual(got, expected, f"Interleaved crash recovery failed under {prof}")

    def test_16_deep_tree_splits_merges_and_root_collapse(self):
        # 100-byte keys force tiny branching factor (tree height >= 4); delete all keys to empty root and re-insert
        dev = MemoryBlockDevice(page_size=512)
        expected: dict[bytes, bytes] = {}
        with PagedKVEngine(dev, pool_size=6) as eng:
            for batch in range(0, 220, 44):
                tx = eng.begin()
                for i in range(batch, batch + 44):
                    k = (f"deep_{i:04d}_".encode() + (b"K" * 90))[:100]
                    v = f"v_{i:04d}_".encode() + (b"V" * 40)
                    tx.put(k, v)
                    expected[k] = v
                tx.commit()

            r = eng.begin()
            self.assertEqual(r.scan(), sorted(expected.items()))
            r.commit()

            # Delete ALL 220 keys (collapsing deep tree all the way to empty!)
            all_keys = list(expected.keys())
            random.Random(1616).shuffle(all_keys)
            for batch in range(0, 220, 44):
                tx = eng.begin()
                for k in all_keys[batch : batch + 44]:
                    tx.delete(k)
                tx.commit()
            eng.checkpoint()

        # Verify empty across reopen
        reopened = dev.clone_durable()
        self.assertEqual(_read_all(reopened, pool_size=6), [])

        # Re-insert 100 keys into collapsed empty tree
        re_expected: dict[bytes, bytes] = {}
        with PagedKVEngine(reopened, pool_size=6) as eng2:
            tx = eng2.begin()
            for i in range(100):
                k = f"reborn_{i:03d}".encode()
                v = f"alive_{i:03d}".encode()
                tx.put(k, v)
                re_expected[k] = v
            tx.commit()

        self.assertEqual(dict(_read_all(reopened.clone_durable(), pool_size=6)), re_expected)

    def test_17_repeated_abort_commit_cycles_and_pin_leak_check(self):
        # 35 alternating cycles of commit + heavy 40-key abort under pool_size=6 (catches pin leaks & undo bugs)
        dev = MemoryBlockDevice(page_size=512)
        expected: dict[bytes, bytes] = {}
        with PagedKVEngine(dev, pool_size=6) as eng:
            for cyc in range(35):
                # Commit 10 keys
                tc = eng.begin()
                for j in range(10):
                    k = f"c_{cyc:02d}_{j:02d}".encode()
                    v = f"ok_{cyc:02d}_{j:02d}_payload".encode()
                    tc.put(k, v)
                    expected[k] = v
                if cyc > 0:
                    del_k = f"c_{cyc - 1:02d}_00".encode()
                    tc.delete(del_k)
                    expected.pop(del_k, None)
                tc.commit()

                # Heavy abort (40 ops exceeding pool_size=6)
                ta = eng.begin()
                for j in range(40):
                    ta.put(f"ab_{cyc:02d}_{j:02d}".encode(), f"discard_{j:02d}_xxxxxxxxxx".encode())
                # Also overwrite and delete committed keys in aborted tx
                ta.put(f"c_{cyc:02d}_01".encode(), b"NEVER_VISIBLE")
                ta.delete(f"c_{cyc:02d}_02".encode())
                ta.abort()

                if cyc % 10 == 9:
                    eng.checkpoint()
                    r = eng.begin()
                    self.assertEqual(dict(r.scan()), expected)
                    r.commit()

        self.assertEqual(dict(_read_all(dev.clone_durable(), pool_size=6)), expected)

    def test_18_range_scan_accuracy_and_large_scan_under_tiny_pool(self):
        # Tricky binary boundaries, full scan across 50+ pages with pool_size=6, and uncommitted scan visibility
        dev = MemoryBlockDevice(page_size=512)
        expected: dict[bytes, bytes] = {}
        tricky = [
            b"\x00",
            b"\x00\x00",
            b"\x00\x01",
            b"\x01",
            b"a",
            b"aa",
            b"ab",
            b"b",
            b"\x7f",
            b"\x80",
            b"\xfe",
            b"\xff",
            b"\xff\x00",
            b"\xff\xff",
        ]
        with PagedKVEngine(dev, pool_size=6) as eng:
            tx = eng.begin()
            for k in tricky:
                v = b"tricky:" + k
                tx.put(k, v)
                expected[k] = v
            for i in range(480):
                k = f"m_{i:04d}".encode()
                v = f"val_{i:04d}_1234567890".encode()
                tx.put(k, v)
                expected[k] = v
            tx.commit()

            # Test uncommitted visibility in scan() + rollback
            tu = eng.begin()
            tu.put(b"a_new", b"uncomm_a")
            tu.put(b"aa", b"overwritten_aa")
            tu.delete(b"ab")
            scan_u = tu.scan(b"a", b"b")
            self.assertEqual(
                scan_u,
                [(b"a", b"tricky:a"), (b"a_new", b"uncomm_a"), (b"aa", b"overwritten_aa")],
            )
            tu.abort()

            # Verify tricky boundaries after abort
            r = eng.begin()
            self.assertEqual(r.scan(b"a", b"b"), [(b"a", b"tricky:a"), (b"aa", b"tricky:aa"), (b"ab", b"tricky:ab")])
            self.assertEqual(r.scan(b"\x00", b"\x00\x01"), [(b"\x00", b"tricky:\x00"), (b"\x00\x00", b"tricky:\x00\x00")])
            self.assertEqual(r.scan(b"\xfe", None), [(k, expected[k]) for k in (b"\xfe", b"\xff", b"\xff\x00", b"\xff\xff")])
            self.assertEqual(r.scan(None, b"\x01"), [(k, expected[k]) for k in (b"\x00", b"\x00\x00", b"\x00\x01")])
            self.assertEqual(r.scan(b"m_0100", b"m_0100"), [])
            self.assertEqual(r.scan(), sorted(expected.items()))
            r.commit()

        self.assertEqual(_read_all(dev.clone_durable(), pool_size=6), sorted(expected.items()))

    def test_19_reopen_after_many_uncheckpointed_commits_and_re_recovery(self):
        # 120 uncheckpointed commits -> power cut -> recover -> 30 more uncheckpointed commits -> power cut -> recover
        dev = MemoryBlockDevice(page_size=512)
        expected: dict[bytes, bytes] = {}
        eng = PagedKVEngine(dev, pool_size=6)
        for i in range(120):
            tx = eng.begin()
            k = f"u_{i % 60:03d}".encode()
            v = f"round_{i:03d}_durable".encode()
            tx.put(k, v)
            expected[k] = v
            if i % 7 == 0 and i > 0:
                dk = f"u_{(i - 3) % 60:03d}".encode()
                tx.delete(dk)
                expected.pop(dk, None)
            tx.commit()

        # Crash #1 (no close, no checkpoint!)
        dev_c1 = dev.clone_with_crash(seed=1901, drop_prob=0.5, reorder=True, partial_flushes=True)
        eng2 = PagedKVEngine(dev_c1, pool_size=6)
        r = eng2.begin()
        self.assertEqual(dict(r.scan()), expected)
        r.commit()

        # 30 more commits without checkpointing
        for i in range(120, 150):
            tx = eng2.begin()
            k = f"u_{i % 60:03d}".encode()
            v = f"round_{i:03d}_durable2".encode()
            tx.put(k, v)
            expected[k] = v
            tx.commit()

        # Crash #2 (again no close, no checkpoint!)
        dev_c2 = dev_c1.clone_with_crash(seed=1902, drop_prob=0.5, reorder=True, partial_flushes=True)
        self.assertEqual(dict(_read_all(dev_c2, pool_size=6)), expected)

    def test_20_300_op_randomized_transactional_crash_checkpoint_fuzz_oracle(self):
        # 300-op deterministic fuzz test against Python dict oracle with commits, aborts, concurrent txs, checkpoints, crashes
        t_start = time.perf_counter()
        rng = random.Random(20261205)
        dev = MemoryBlockDevice(page_size=512)
        eng = PagedKVEngine(dev, pool_size=6)
        oracle: dict[bytes, bytes] = {}
        key_pool = [f"fk_{i:03d}".encode() for i in range(180)]

        for step in range(300):
            op_roll = rng.random()

            if op_roll < 0.50:
                # Normal multi-op committed transaction
                tx = eng.begin()
                n_ops = rng.randint(1, 6)
                staged: dict[bytes, bytes | None] = {}
                for _ in range(n_ops):
                    k = rng.choice(key_pool)
                    if rng.random() < 0.72:
                        vlen = rng.choice([0, 3, 18, 65, 160])
                        v = bytes(rng.getrandbits(8) for _ in range(vlen))
                        tx.put(k, v)
                        staged[k] = v
                    else:
                        tx.delete(k)
                        staged[k] = None
                # Spot-check own visibility
                for k, v in staged.items():
                    self.assertEqual(tx.get(k), v)
                tx.commit()
                for k, v in staged.items():
                    if v is None:
                        oracle.pop(k, None)
                    else:
                        oracle[k] = v

            elif op_roll < 0.65:
                # Aborted transaction (sometimes heavy to trigger eviction)
                tx = eng.begin()
                n_ops = rng.choice([4, 8, 28])
                for j in range(n_ops):
                    k = rng.choice(key_pool) if j % 2 == 0 else f"tmp_{step}_{j}".encode()
                    if rng.random() < 0.75:
                        tx.put(k, b"A" * rng.randint(1, 120))
                    else:
                        tx.delete(k)
                tx.abort()

            elif op_roll < 0.77:
                # Verified range scan against oracle
                a, b = sorted([rng.choice(key_pool), rng.choice(key_pool)])
                if rng.random() < 0.2:
                    a = None
                if rng.random() < 0.2:
                    b = None
                tx = eng.begin()
                got = tx.scan(a, b)
                tx.commit()
                want = [
                    (k, v)
                    for k, v in sorted(oracle.items())
                    if (a is None or k >= a) and (b is None or k < b)
                ]
                self.assertEqual(got, want, f"Scan mismatch at step {step}")

            elif op_roll < 0.85:
                # Concurrent disjoint transactions (one commits, one aborts)
                left_keys = [k for k in key_pool if k < b"fk_090"]
                right_keys = [k for k in key_pool if k >= b"fk_090"]
                t_ok = eng.begin()
                t_ab = eng.begin()
                k1 = rng.choice(left_keys)
                k2 = rng.choice(right_keys)
                v1 = f"conc_{step}".encode()
                t_ok.put(k1, v1)
                t_ab.put(k2, b"aborted_conc_" + str(step).encode())
                t_ok.commit()
                oracle[k1] = v1
                t_ab.abort()

            elif op_roll < 0.92:
                # Checkpoint
                eng.checkpoint()

            else:
                # Simulated sudden power cut (with optional uncommitted writes + torn write!)
                if rng.random() < 0.6:
                    tu = eng.begin()
                    for j in range(rng.randint(5, 25)):
                        tu.put(rng.choice(key_pool), b"CRASH_DIRTY_" + str(j).encode())
                tear = rng.random() < 0.35
                dev = dev.clone_with_crash(
                    seed=step + 5000,
                    drop_prob=rng.uniform(0.0, 1.0),
                    reorder=True,
                    partial_flushes=True,
                    tear_last=tear,
                )
                eng = PagedKVEngine(dev, pool_size=6)
                r = eng.begin()
                self.assertEqual(r.scan(), sorted(oracle.items()), f"Post-crash mismatch at step {step}")
                r.commit()

        eng.checkpoint()
        r = eng.begin()
        self.assertEqual(r.scan(), sorted(oracle.items()))
        r.commit()
        eng.close()

        # Final cold reopen verification
        self.assertEqual(_read_all(dev.clone_durable(), pool_size=6), sorted(oracle.items()))
        elapsed = time.perf_counter() - t_start
        self.assertLess(elapsed, 15.0, f"Fuzz oracle too slow: {elapsed:.2f}s")
'''

_HIDDEN: dict[str, str] = {
    "_hidden_eval/test_eval_paged_btree.py": _HIDDEN_EVAL_CODE,
}

PAGED_BTREE_TASK = NativeTask(
    id="native/paged-btree-aries",
    label="Motor B+Tree en disco · Buffer Pool, WAL ARIES y Crash Recovery (Python)",
    category="Sistemas & Bases de Datos",
    runtime="python",
    summary=(
        "20 tests ocultos con BlockDevice con inyección de fallas (512B/página, pool_size=6): "
        "B+Tree en disco con lectura O(log N) en frío (<=14 lecturas en 1.200 claves), "
        "evicción steal/no-force y rollback, cortes tras cada escritura y reordenamiento, "
        "doble/triple corte durante recovery, páginas truncadas/corruptas en vuelo, "
        "reclamación de espacio en checkpoint (<=80 páginas), concurrencia serializable "
        "y oráculo fuzz de 300 ops."
    ),
    prompt=(
        "You are working on `storage`, a pure Python 3.12 (stdlib only) disk-resident transactional "
        "key-value storage engine operating exclusively over an injected fixed-page-size `BlockDevice` "
        "(default 512 bytes/page).\n\n"
        "Read `SPEC.md` completely and implement the storage engine in `storage/engine.py` (and any "
        "supporting modules you add under `storage/`), keeping `storage/block_device.py` and "
        "`storage/errors.py` interface-compatible:\n"
        "1. Disk-resident ordered key-value storage over `BlockDevice` supporting arbitrary binary keys "
        "(1..120B) and values (0..200B), range scans, and bounded `pool_size` (down to 6 pages) across "
        "1,500+ keys and 50+ pages, meeting the cold-reopen `<= 14` `read_page` bound on 1,200 keys.\n"
        "2. Full crash-safe ACID transactions with steal/spill under tiny `pool_size`: clean `abort()` "
        "rollback, all-or-nothing durability across power cuts at any write with reordered/partial "
        "un-fsynced flushes, idempotent recovery across double/triple crashes during recovery, and "
        "tolerance of torn/corrupted in-flight un-fsynced page writes.\n"
        "3. Crash-safe `checkpoint()` that reclaims obsolete log/freed space and truncates unused pages "
        "(meeting `device.num_pages <= 80` after 600 inserts, 2,400 updates, and 500 deletes).\n"
        "4. Concurrent transactions: disjoint concurrent transactions must commit without false conflicts, "
        "while conflicting transactions enforce strict serializability (`ConflictError` auto-aborting "
        "with zero partial effects) and interleaved crash recovery preserves committed transactions while "
        "eliminating uncommitted ones.\n\n"
        "Verify thoroughly with `python -m unittest` and stress-test crash/recovery scenarios."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
)
