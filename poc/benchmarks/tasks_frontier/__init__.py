"""Frontier-grade native benchmark tasks designed to challenge even top models (zero Docker, zero external deps)."""

from __future__ import annotations

from ..task_spec import NativeTask
from .cdcl_maxsat import CDCL_MAXSAT_TASK
from .cvrptw_opt import CVRPTW_OPT_TASK
from .fulfillment_replay import FULFILLMENT_REPLAY_TASK
from .lossless_codec import LOSSLESS_CODEC_TASK
from .paged_btree import PAGED_BTREE_TASK
from .polygon_csg import POLYGON_CSG_TASK
from .sql_forensics import SQL_FORENSICS_TASK
from .ssa_compiler import SSA_COMPILER_TASK

FRONTIER_NATIVE_TASKS: dict[str, NativeTask] = {
    "paged-btree-aries": PAGED_BTREE_TASK,
    "exact-polygon-csg": POLYGON_CSG_TASK,
    "ssa-regalloc-compiler": SSA_COMPILER_TASK,
    "cdcl-drat-maxsat": CDCL_MAXSAT_TASK,
    "sql-engine-forensics": SQL_FORENSICS_TASK,
    "lossless-codec-frontier": LOSSLESS_CODEC_TASK,
    "cvrptw-exact-opt": CVRPTW_OPT_TASK,
    "fulfillment-replay-v1": FULFILLMENT_REPLAY_TASK,
}

__all__ = ["FRONTIER_NATIVE_TASKS"]
