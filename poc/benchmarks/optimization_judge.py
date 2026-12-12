"""Private native judge. Only this process constructs instances and computes scores."""

from __future__ import annotations

from collections import defaultdict
import json
from pathlib import Path
from random import Random
import subprocess
import sys
import tempfile

CASE_COUNT = 12
TIME_LIMIT = 6
OUTPUT_LIMIT = 1 << 20


class Invalid(Exception):
    """The candidate violated the solver contract."""


def require(ok, message):
    if not ok:
        raise Invalid(message)


def integers(row, count):
    require(isinstance(row, list) and len(row) == count and all(type(n) is int for n in row),
            "expected integer tuple")
    return row


def packing_case(i):
    rng = Random(184710 + i)
    pieces = []
    for _ in range((24, 40, 56, 80, 112, 144, 180, 220, 280, 360, 480, 640)[i]):
        cells = [(0, 0)]
        size = rng.randint(3 + i % 4, 8 + i % 5)
        while len(cells) < size:
            x, y = rng.choice(cells)
            dx, dy = rng.choice(((0, 1), (0, -1), (1, 0), (-1, 0)))
            if (x + dx, y + dy) not in cells:
                cells.append((x + dx, y + dy))
        left, bottom = map(min, zip(*cells))
        pieces.append([[x - left, y - bottom] for x, y in cells])
    return {"pieces": pieces}


def packing_score(case, answer):
    require(isinstance(answer, list) and len(answer) == len(case["pieces"]), "expected one placement per piece")
    occupied = set()
    for piece, placement in zip(case["pieces"], answer):
        x, y, rotation, mirror = integers(placement, 4)
        require(0 <= x <= 100000 and 0 <= y <= 100000 and 0 <= rotation <= 3 and mirror in (0, 1),
                "invalid placement")
        transformed = []
        for dx, dy in piece:
            if mirror:
                dx = -dx
            for _ in range(rotation):
                dx, dy = -dy, dx
            transformed.append((dx, dy))
        left, bottom = map(min, zip(*transformed))
        for dx, dy in transformed:
            cell = (x + dx - left, y + dy - bottom)
            require(cell not in occupied, "overlapping pieces")
            occupied.add(cell)
    xs, ys = zip(*occupied)
    area = (max(xs) - min(xs) + 1) * (max(ys) - min(ys) + 1)
    return 100 * len(occupied) / area


def rail_case(i):
    rng = Random(263401 + i)
    n = (18, 20, 22, 24, 25, 28, 30, 32, 35, 40, 44, 48)[i]
    centers = [(rng.randrange(n), rng.randrange(n)) for _ in range(6 + i * 2)]

    def point():
        if rng.randrange(5) == 0:
            return rng.randrange(n), rng.randrange(n)
        cx, cy = rng.choice(centers)
        radius = 1 + i % 3
        return tuple(max(0, min(n - 1, c + rng.randint(-radius, radius))) for c in (cx, cy))

    commuters = []
    while len(commuters) < 100 + 80 * i:
        x, y = point()
        u, v = point()
        if abs(x - u) + abs(y - v) >= max(5, n // 4):
            commuters.append([x, y, u, v])
    return {"size": n, "turns": 800, "cash": 10000 + 100 * n, "commuters": commuters}


def rail_score(case, answer):
    n, turns, initial = case["size"], case["turns"], case["cash"]
    require(isinstance(answer, list) and len(answer) <= turns, "invalid action list")
    fares = [abs(x - u) + abs(y - v) for x, y, u, v in case["commuters"]]
    grid = {}
    homes, jobs = set(), set()
    previous, income, cash = 0, 0, initial
    for action in answer:
        t, x, y, kind = integers(action, 4)
        require(previous < t <= turns and 0 <= x < n and 0 <= y < n and kind in (1, 2), "invalid action")
        cash += (t - previous - 1) * income
        previous = t
        old = grid.get((x, y))
        require(old is None or (old == 1 and kind == 2), "occupied cell")
        if old is None and grid:
            require(any(p in grid for p in ((x-1, y), (x+1, y), (x, y-1), (x, y+1))), "disconnected cell")
        cash -= 100 if kind == 1 else 5000
        require(cash >= 0, "insufficient funds")
        grid[x, y] = kind
        if kind == 2:
            for j, (hx, hy, wx, wy) in enumerate(case["commuters"]):
                if abs(hx-x) + abs(hy-y) <= 2:
                    homes.add(j)
                if abs(wx-x) + abs(wy-y) <= 2:
                    jobs.add(j)
            income = sum(fares[j] for j in homes & jobs)
        cash += income
    cash += (turns - previous) * income
    return 100 * max(0, cash - initial) / (turns * sum(fares))


def schedule_case(i):
    rng = Random(352180 + i)
    count = (60, 90, 128, 200, 240, 320, 450, 600, 800, 1200, 1800, 2400)[i]
    width = 4 + i % 2
    lanes = width * (4 + i % 4)
    ops = []
    # A shared fifth port can relieve pressure in either cluster.
    groups = [[0], [0, 1], [0, 1], [1], [2], [2, 3], [2, 3], [3]]
    if width == 5:
        groups[2].append(4)
        groups[6].append(4)
    for j in range(count):
        # Alternating bottlenecks. Late instructions unlock the next wave.
        layer = j // lanes
        group = (layer // 3 % 2) * 4
        ports = groups[rng.randrange(8) if rng.randrange(8) == 0 else group + rng.randrange(4)]
        deps = []
        if layer:
            previous = (layer - 1) * lanes
            deps.append(previous + rng.randrange(lanes // 2, lanes))
            if rng.randrange(3) == 0:
                deps.append(previous + rng.randrange(lanes))
        ops.append([rng.choice((1, 1, 2, 2, 3, 4, 5, 7)), ports, sorted(set(deps))])
    return {"width": width, "ops": ops}


def schedule_score(case, answer):
    ops, width = case["ops"], case["width"]
    require(isinstance(answer, list) and len(answer) == len(ops), "expected one slot per operation")
    finishes, critical = [], []
    issued, forced = defaultdict(set), defaultdict(int)
    for (latency, ports, deps), slot in zip(ops, answer):
        start, port = integers(slot, 2)
        require(0 <= start <= 100000 and port in ports, "invalid cycle or port")
        require(all(finishes[d] <= start for d in deps), "dependency violation")
        require(len(issued[start]) < width and port not in issued[start], "issue conflict")
        issued[start].add(port)
        finishes.append(start + latency)
        critical.append(latency + max((critical[d] for d in deps), default=0))
        if len(ports) == 1:
            forced[port] += 1
    bound = max(max(critical), (len(ops) + width - 1) // width, max(forced.values(), default=0))
    return 100 * bound / max(finishes)


TASKS = {
    "polyomino-layout-v1": (packing_case, packing_score),
    "rail-network-v1": (rail_case, rail_score),
    "cycle-scheduler-v1": (schedule_case, schedule_score),
}


def solve(source, case):
    # The submission only receives JSON, never the scoring function or TAP stream.
    with tempfile.TemporaryDirectory() as directory, tempfile.TemporaryFile() as output:
        Path(directory, "solution.py").write_bytes(source)
        try:
            proc = subprocess.run(
                [sys.executable, "-I", "-S", "-B", "solution.py"], cwd=directory,
                input=json.dumps(case).encode(), stdout=output, stderr=subprocess.DEVNULL,
                timeout=TIME_LIMIT, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
        except subprocess.TimeoutExpired:
            raise Invalid("timeout") from None
        require(proc.returncode == 0, "solver exited with an error")
        output.seek(0)
        raw = output.read(OUTPUT_LIMIT + 1)
    require(len(raw) <= OUTPUT_LIMIT, "output too large")
    try:
        return json.loads(raw.decode("utf-8"))
    except (ValueError, RecursionError):
        raise Invalid("invalid JSON") from None


def main(key):
    generate, score = TASKS[key]
    path = Path("solution.py")
    source = path.read_bytes() if path.is_file() else b""
    passed = 0
    for i in range(CASE_COUNT):
        case = generate(i)
        try:
            quality = score(case, solve(source, case))
            passed += 1
            print(f"ok {i+1} - case_{i+1:02}")
            print(f"# score {i+1} {quality:.9f}")
        except Invalid as error:
            print(f"not ok {i+1} - case_{i+1:02}")
            print(f"# invalid {i+1} {error}")
    print(f"# tests {CASE_COUNT}")
    print(f"# pass {passed}")
    return int(passed != CASE_COUNT)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
