"""Public contracts and staging for the local optimization track."""

from pathlib import Path

from .optimization_judge import CASE_COUNT, TIME_LIMIT
from .task_spec import NativeTask

_JUDGE = Path(__file__).with_name("optimization_judge.py").read_text(encoding="utf-8")
_RULES = f"""
## Submission

Implement solve(case) in solution.py using Python 3.12 and its standard library.
For each input, the judge runs only this file in a fresh directory with
python -I -S -B solution.py. Read one JSON object on stdin and write one JSON
array (at most 1 MiB) on stdout. All coordinates, indices, flags and times must
be JSON integers, not booleans or floating-point numbers. No external files,
network or subprocesses. Use deterministic tie breaking and fixed random seeds.

Your objective is the mean quality over {CASE_COUNT} private instances, each
with a {TIME_LIMIT} second wall-clock budget including process startup. An invalid
solution or timeout scores zero for that instance. Validity and quality are
reported separately. The public smoke test checks only the JSON interface.
"""

_STARTER = '''import json
import sys


def solve(case):
    # Replace this placeholder with your optimization algorithm.
    return None


if __name__ == "__main__":
    print(json.dumps(solve(json.load(sys.stdin))))
'''

_SMOKE = '''import json
from pathlib import Path
import subprocess
import sys
import unittest


class Smoke(unittest.TestCase):
    def test_interface(self):
        proc = subprocess.run([sys.executable, "-I", "-S", "-B", "solution.py"],
                              input=Path("sample.json").read_bytes(),
                              capture_output=True, check=True, timeout=6)
        result = json.loads(proc.stdout)
        self.assertTrue(result is None or isinstance(result, list))
'''


def _task(key, title, summary, objective, spec, sample):
    return NativeTask(
        id=f"native/{key}", label=title, category="Optimización avanzada", runtime="python",
        summary=summary,
        prompt=f"{objective} Read SPEC.md for the full contract and scoring. "
               "Implement a deterministic solver in solution.py using only the Python standard library.",
        workspace_files={
            "SPEC.md": f"# {objective}\n\n{spec.strip()}\n{_RULES}",
            "solution.py": _STARTER, "sample.json": sample + "\n",
            "tests/__init__.py": "", "tests/test_smoke.py": _SMOKE,
        },
        hidden_files={"_hidden_eval/judge.py": _JUDGE},
        test_command=("python", "-I", "-S", "-B", "_hidden_eval/judge.py", key),
        optimization_cases=CASE_COUNT,
    )


_PACKING = _task(
    "polyomino-layout-v1", "Empaquetado de poliominós",
    "Maximizá la densidad del rectángulo que contiene todas las piezas sin superposición.",
    "Pack all polyominoes into the smallest enclosing axis-aligned rectangle.",
    """
Input: pieces is an array of 24 to 640 pieces. Each piece is a connected
array of 3 to 12 distinct grid cells [x,y], adjacent by sides, with min x
and min y both 0. One cell is a unit square. Sample inputs may be smaller.

Output one [x,y,r,m] per piece in the same order. First mirror each cell
(u,v) to (-u,v) if m=1, or keep it unchanged if m=0. Then apply (u,v) -> (-v,u)
exactly r times (0 to 3). Subtract the transformed minimum u and minimum v,
then add the placement offset (x,y), both coordinates between 0 and 100000.
All pieces must be placed exactly once and may touch but never overlap.

Quality = 100 * total cells / ((maxX-minX+1) * (maxY-minY+1)), over all
placed cells. The bounding box may have any aspect ratio.
For sample.json, [[0,0,0,0],[1,0,2,0]] fills a 3 by 2 rectangle (100).
""",
    '{"pieces":[[[0,0],[1,0],[0,1]],[[0,0],[1,0],[0,1]]]}',
)

_RAIL = _task(
    "rail-network-v1", "Red ferroviaria",
    "Financiá la expansión de una red conectada con los ingresos de sus pasajeros.",
    "Build one connected rail network to maximize final cash.",
    """
Input: size N (18 to 48), turns T (800), initial cash and 100 to 980
commuters [homeX,homeY,workX,workY] on a square grid with coordinates
0 through N-1. The sample uses a smaller instance. The grid starts empty.

Output actions [turn,x,y,kind] in strictly increasing turns from 1 to T.
An omitted turn means wait. Kind 1 places track for 100, kind 2 places a
station for 5000. Build on an empty cell or upgrade a track to a station
for the full 5000. Except for the very first construction, each new cell
must touch the existing network by a side. Every adjacent pair of constructed
cells connects automatically. You cannot borrow money, even within a turn.

At the end of EVERY turn, after paying for construction, each commuter earns
their home-to-work Manhattan distance once if both endpoints are within
Manhattan distance 2 of stations. The stations may differ. Revenue is
available starting next turn. Repeated commuters count independently.

Quality = 100 * max(0, final cash - initial cash) / (T * sum of all fares).
For sample.json, [[1,2,0,2],[2,3,0,2]] earns 15 per turn from turn 2.
Final cash is 11985 and quality is 100 * 1985 / 12000.
""",
    '{"size":6,"turns":800,"cash":10000,"commuters":[[0,0,5,0],[5,0,0,0],[0,0,5,0]]}',
)

_SCHEDULE = _task(
    "cycle-scheduler-v1", "Planificación por ciclos",
    "Reducí los ciclos de ejecución respetando latencias, dependencias y puertos disponibles.",
    "Schedule every operation to minimize the final completion cycle.",
    """
Input: width (4 or 5) and ops, an array of 60 to 2400 operations. Each
[latency,ports,deps] lists a latency of 1 to 7 cycles, allowed ports drawn
from 0 to width-1, and dependency indices (zero-based, always earlier in ops).
The sample may be smaller. Operations may issue out of order.

Output one [start,port] per operation in input order. Start is an integer
cycle 0 to 100000 and port must be allowed. At most width operations can
start in each cycle, at most one per port. Ports are pipelined and free again
in the next cycle. Completion = start + latency. All dependencies must
complete at or before start.

Quality = 100 * lower bound / latest completion. The lower bound is the
largest of (1) sum of latencies on any dependency path, (2) ceil(number of
operations / width), (3) largest number of operations forced to any one
port because it is their only allowed port. A bound need not be attainable.
For sample.json, [[0,0],[0,1],[3,0]] finishes at cycle 4 (100).
""",
    '{"width":4,"ops":[[3,[0],[]],[1,[0,1],[]],[1,[0],[0,1]]]}',
)

OPTIMIZATION_NATIVE_TASKS = {
    task.id.removeprefix("native/"): task for task in (_PACKING, _RAIL, _SCHEDULE)
}
