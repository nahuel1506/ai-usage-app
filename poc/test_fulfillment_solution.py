"""Complete synthetic submission for the judge regression, excluded from the packaged runner."""

from copy import deepcopy
from hashlib import sha256
import json


def plan(free, lines):
    """Expand useful supply into slots, then solve a rectangular assignment."""
    n = len(lines)
    slots = [s for s in sorted(free) for _ in range(min(free[s], sum(s in line for line in lines)))]
    if len(slots) < n:
        return None
    rank = {s: i for i, s in enumerate(sorted(set(slots)))}
    base = len(rank) + 1
    scale = base ** n
    # One base digit per line breaks ties without modifying the cost objective.
    impossible = (1 + sum(max(line.values()) for line in lines)) * scale
    costs = [[line[s] * scale + rank[s] * base ** (n - i - 1) if s in line else impossible
              for s in slots] for i, line in enumerate(lines)]
    chosen = [None] * n
    for col, row in enumerate(_assign(costs)):
        if row:
            if slots[col] not in lines[row - 1]:
                return None
            chosen[row - 1] = slots[col]
    return chosen


def _assign(costs):
    """Hungarian algorithm with column 0 as the root of each augmenting path."""
    rows, cols = len(costs), len(costs[0])
    u, v = [0] * (rows + 1), [0] * (cols + 1)
    matched = [0] * (cols + 1)
    for row in range(1, rows + 1):
        matched[0] = row
        parent = [0] * (cols + 1)
        slack = [None] * (cols + 1)
        seen = set()
        j = 0
        while matched[j]:
            seen.add(j)
            i = matched[j]
            best = None
            for k in range(1, cols + 1):
                if k in seen:
                    continue
                cost = costs[i - 1][k - 1] - u[i] - v[k]
                if slack[k] is None or cost < slack[k]:
                    slack[k], parent[k] = cost, j
                if best is None or slack[k] < slack[best]:
                    best = k
            delta = slack[best]
            for k in range(cols + 1):
                if k in seen:
                    u[matched[k]] += delta
                    v[k] -= delta
                else:
                    slack[k] -= delta
            j = best
        while j:
            matched[j] = matched[parent[j]]
            j = parent[j]
    return matched[1:]


class Broker:
    def __init__(self, sources):
        self.offsets = dict.fromkeys(sources, 0)
        self.marks = dict.fromkeys(sources, 0)
        self.pending = {s: {} for s in sources}
        self.claims = {}
        self.free = {}
        self.orders = {}
        self.events = []
        self.serial = self.delivered = 0

    def offer(self, frame):
        src, seq = frame[:2]
        if seq <= self.offsets[src]:
            return []
        queue = self.pending[src]
        if str(seq) in queue and queue[str(seq)] != frame:
            raise ValueError("conflicting position")
        queue[str(seq)] = deepcopy(frame)
        results = []
        while True:
            for source in sorted(self.offsets):
                pos = str(self.offsets[source] + 1)
                candidate = self.pending[source].get(pos)
                if candidate and all(self.offsets[s] >= n for s, n in candidate[2].items()):
                    del self.pending[source][pos]
                    self.offsets[source] += 1
                    results.append([source, candidate[1], self._commit(candidate)])
                    break
            else:
                return results

    def _commit(self, frame):
        src, _, _, time, key, cmd = frame
        if time <= self.marks[src]:
            return "stale" if key is None else "late"
        if key is None:
            self.marks[src] = time
            closed = min(self.marks.values())
            self.claims = {t: claims for t, claims in self.claims.items() if int(t) > closed}
            for deadline, oid in sorted((value[0], oid) for oid, value in self.orders.items()):
                if deadline <= closed:
                    self._remove(oid, "expired")
            self._promote()
            return "marked"
        claims = self.claims.setdefault(str(time), {})
        if key in claims:
            return "duplicate" if claims[key] == cmd else "conflict"
        claims[key] = cmd
        match cmd:
            case ["stock", sku, amount]:
                self.free[sku] = self.free.get(sku, 0) + amount
                self._promote()
                return "stocked"
            case ["order", oid, deadline, lines] if oid not in self.orders:
                self.orders[oid] = [deadline, lines, None]
                if self._hold(oid):
                    return "held"
                self._notify(oid, "waiting", None)
                return "waiting"
            case ["ship", oid] if oid in self.orders and self.orders[oid][2] is not None:
                self._remove(oid, "shipped")
                return "shipped"
            case ["cancel", oid] if oid in self.orders:
                self._remove(oid, "cancelled")
                self._promote()
                return "cancelled"
        return "rejected"

    def _hold(self, oid):
        chosen = plan(self.free, self.orders[oid][1])
        if chosen is None:
            return False
        for sku in chosen:
            self.free[sku] -= 1
            if not self.free[sku]:
                del self.free[sku]
        self.orders[oid][2] = chosen
        self._notify(oid, "held", chosen)
        return True

    def _promote(self):
        for oid, (_, _, chosen) in self.orders.items():
            if chosen is None:
                self._hold(oid)

    def _remove(self, oid, state):
        _, _, chosen = self.orders.pop(oid)
        if state != "shipped":
            for sku in chosen or []:
                self.free[sku] = self.free.get(sku, 0) + 1
        self._notify(oid, state, chosen)

    def _notify(self, oid, state, chosen):
        self.serial += 1
        self.events.append([self.serial, oid, state, chosen])

    def poll(self, limit):
        batch = self.events[:limit]
        if batch:
            self.delivered = max(self.delivered, batch[-1][0])
        return deepcopy(batch)

    def ack(self, serial):
        if serial > self.delivered:
            raise ValueError("not delivered")
        self.events = [row for row in self.events if row[0] > serial]

    def view(self):
        orders = {oid: [deadline, chosen] for oid, (deadline, _, chosen) in self.orders.items()}
        return deepcopy({"offsets": self.offsets, "free": self.free, "marks": self.marks, "orders": orders})

    def checkpoint(self):
        payload = json.dumps(vars(self), separators=(",", ":")).encode()
        return b"FR1\n" + sha256(payload).digest() + payload

    @classmethod
    def restore(cls, blob):
        payload = blob[36:]
        if blob[:4] != b"FR1\n" or blob[4:36] != sha256(payload).digest():
            raise ValueError("bad checkpoint")
        data = json.loads(payload.decode())
        if not isinstance(data, dict):
            raise ValueError("expected object")
        restored = cls.__new__(cls)
        vars(restored).update(data)
        return restored
