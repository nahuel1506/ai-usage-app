"""Extreme frontier-grade native benchmark tasks (zero external dependencies, no Docker)."""

from __future__ import annotations

from ..tasks_large import LargeNativeTaskSpec
from .mvcc_kv import MVCC_SSI_TASK
from .raft_sim import RAFT_SIM_TASK
from .spreadsheet import SPREADSHEET_TASK
from .typechecker import TYPECHECKER_TASK

EXTREME_NATIVE_TASKS: dict[str, LargeNativeTaskSpec] = {
    "mvcc-serializable-kv": MVCC_SSI_TASK,
    "reactive-spreadsheet-engine": SPREADSHEET_TASK,
    "mini-typechecker-hm": TYPECHECKER_TASK,
    "raft-consensus-sim": RAFT_SIM_TASK,
}

__all__ = ["EXTREME_NATIVE_TASKS"]
