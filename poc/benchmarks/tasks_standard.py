"""Self-contained serious engineering benchmark tasks with separate hidden evaluation suites.

Each task provides:
- `workspace_files`: the realistic multi-file codebase handed to the agent (with public smoke tests at most).
- `prompt`: clear specification and acceptance criteria.
- `hidden_tests`: evaluation suite NEVER placed in the agent workspace while the agent runs.
- `runtime`: "python" (Python 3.12 stdlib unittest) or "node" (Node 24 built-in node:test).
"""

from __future__ import annotations

from dataclasses import dataclass
import hashlib
import json
from pathlib import Path


@dataclass(frozen=True)
class NativeTask:
    id: str
    label: str
    category: str
    runtime: str  # "python" | "node"
    summary: str
    prompt: str
    workspace_files: dict[str, str]
    hidden_files: dict[str, str]
    test_command: tuple[str, ...]

    @property
    def digest(self) -> str:
        payload = json.dumps(
            {
                "id": self.id,
                "prompt": self.prompt,
                "workspace": sorted(self.workspace_files.items()),
                "hidden": sorted(self.hidden_files.items()),
            },
            sort_keys=True,
        ).encode("utf-8")
        return "sha256:" + hashlib.sha256(payload).hexdigest()


# =============================================================================
# TASK 1: Session Replay & Out-of-Order Event Stream Engine (Python)
# =============================================================================
_T1_WORKSPACE = {
    "README.md": """# Session Replay Engine

Run public smoke tests with:
```
python -m unittest tests/test_smoke.py
```
""",
    "engine/__init__.py": "from .sessions import SessionAggregator, Event, Session\n",
    "engine/sessions.py": '''"""Stateful session window aggregator for multi-source event streams."""

from __future__ import annotations

from dataclasses import dataclass, field


@dataclass(frozen=True)
class Event:
    event_id: str
    user_id: str
    source: str
    ts_ms: int
    kind: str = "activity"  # "activity" | "logout" | "heartbeat"
    payload_bytes: int = 0


@dataclass
class Session:
    user_id: str
    start_ms: int
    end_ms: int
    event_ids: list[str] = field(default_factory=list)
    total_bytes: int = 0
    closed_by_logout: bool = False


class SessionAggregator:
    """Groups per-user events into gap-based sessions across multiple sources.

    Requirements:
    1. Deduplication: duplicate `event_id` values must be ignored completely,
       even if they arrive late or from a different source.
    2. Gap rule: events for the same user belong to the same session if the gap
       between consecutive sorted events is <= `gap_ms`.
    3. Late & out-of-order events: events may arrive in any timestamp order.
       - A late event falling inside an existing session extends/updates it.
       - A late event bridging two existing sessions (within `gap_ms` of both)
         MUST merge them into a single session, UNLESS the earlier session was
         explicitly closed by a `logout` event before the late event.
       - A late `logout` event inserted into the middle of an existing session
         MUST split that session: events at/before the logout stay in the closed
         session; events strictly after the logout form a new session (or sessions).
    4. Watermark / allowed lateness:
       - Track per-source max observed `ts_ms`.
       - If explicit `sources` are passed at initialization, the global watermark
         is `None` until EVERY registered source has reported at least one event;
         once all registered sources have reported, the global watermark is the
         minimum of their max `ts_ms`. If `sources` is None, the global watermark
         is the minimum across all observed sources so far (or `None` if none).
       - If `allowed_lateness_ms` is set (not None) and a watermark exists,
         drop events whose `ts_ms < watermark - allowed_lateness_ms` (boundary
         `ts_ms == watermark - allowed_lateness_ms` is accepted).
       - Dropped late events must NOT be included in any session, must NOT
         advance watermarks, and must increment `dropped_late_count`.
    5. Heartbeats: `kind == "heartbeat"` events keep a session alive (participate
       in gap bridging and extend `end_ms`) and count toward `total_bytes`,
       BUT must NOT create a standalone session on their own if a session would
       contain ONLY heartbeats (omit heartbeat-only sessions from `get_sessions()`).
    6. Deterministic output: `get_sessions(user_id=None)` returns sessions sorted
       by `(user_id, start_ms, end_ms)`, with each session's `event_ids` sorted
       by `(event.ts_ms, event.event_id)`.
    7. Snapshot/Restore: `snapshot()` returns a JSON-serializable dict and
       `SessionAggregator.from_snapshot(data)` restores exact internal state
       (sessions, deduplication set, per-source watermarks, dropped count, config).
    """

    def __init__(
        self,
        gap_ms: int = 30_000,
        allowed_lateness_ms: int | None = None,
        sources: list[str] | None = None,
    ) -> None:
        self.gap_ms = gap_ms
        self.allowed_lateness_ms = allowed_lateness_ms
        self.expected_sources = list(sources) if sources else None
        self.dropped_late_count = 0
        self._seen: set[str] = set()
        self._sessions: dict[str, list[Session]] = {}

    def ingest(self, event: Event) -> bool:
        """Ingest a single event. Returns True if accepted, False if duplicate or dropped."""
        if event.event_id in self._seen:
            return False
        self._seen.add(event.event_id)
        user_sessions = self._sessions.setdefault(event.user_id, [])
        if not user_sessions:
            user_sessions.append(
                Session(
                    user_id=event.user_id,
                    start_ms=event.ts_ms,
                    end_ms=event.ts_ms,
                    event_ids=[event.event_id],
                    total_bytes=event.payload_bytes,
                    closed_by_logout=event.kind == "logout",
                )
            )
            return True

        last = user_sessions[-1]
        if event.ts_ms - last.end_ms <= self.gap_ms and not last.closed_by_logout:
            last.end_ms = max(last.end_ms, event.ts_ms)
            last.event_ids.append(event.event_id)
            last.total_bytes += event.payload_bytes
            if event.kind == "logout":
                last.closed_by_logout = True
        else:
            user_sessions.append(
                Session(
                    user_id=event.user_id,
                    start_ms=event.ts_ms,
                    end_ms=event.ts_ms,
                    event_ids=[event.event_id],
                    total_bytes=event.payload_bytes,
                    closed_by_logout=event.kind == "logout",
                )
            )
        return True

    def watermark_ms(self) -> int | None:
        return None

    def get_sessions(self, user_id: str | None = None) -> list[Session]:
        if user_id is not None:
            return list(self._sessions.get(user_id, []))
        result: list[Session] = []
        for sessions in self._sessions.values():
            result.extend(sessions)
        return result

    def snapshot(self) -> dict:
        raise NotImplementedError

    @classmethod
    def from_snapshot(cls, data: dict) -> "SessionAggregator":
        raise NotImplementedError
''',
    "tests/test_smoke.py": '''import unittest
from engine.sessions import Event, SessionAggregator


class SmokeTests(unittest.TestCase):
    def test_basic_in_order(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("e1", "u1", "web", 1000, "activity", 10))
        agg.ingest(Event("e2", "u1", "web", 5000, "activity", 20))
        sessions = agg.get_sessions("u1")
        self.assertEqual(len(sessions), 1)
        self.assertEqual(sessions[0].total_bytes, 30)
''',
}

_T1_HIDDEN = {
    "_hidden_eval/test_eval_sessions.py": '''import json
import unittest
from engine.sessions import Event, SessionAggregator


class HiddenSessionEval(unittest.TestCase):
    def test_01_dedup_across_sources_and_late(self):
        agg = SessionAggregator(gap_ms=10_000)
        self.assertTrue(agg.ingest(Event("e1", "u1", "web", 1000, "activity", 50)))
        self.assertFalse(agg.ingest(Event("e1", "u1", "mobile", 1000, "activity", 999)))
        self.assertFalse(agg.ingest(Event("e1", "u1", "web", 9000, "activity", 10)))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertEqual(s[0].total_bytes, 50)
        self.assertEqual(s[0].event_ids, ["e1"])

    def test_02_out_of_order_insertion_updates_start_and_sorting(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("e2", "u1", "web", 5000, "activity", 20))
        agg.ingest(Event("e1", "u1", "web", 1000, "activity", 10))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertEqual((s[0].start_ms, s[0].end_ms), (1000, 5000))
        self.assertEqual(s[0].event_ids, ["e1", "e2"])

    def test_03_late_bridge_merges_two_sessions(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("e1", "u1", "web", 1000, "activity", 10))
        agg.ingest(Event("e3", "u1", "web", 20000, "activity", 30))
        self.assertEqual(len(agg.get_sessions("u1")), 2)
        agg.ingest(Event("e2", "u1", "mobile", 10500, "activity", 20))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertEqual((s[0].start_ms, s[0].end_ms), (1000, 20000))
        self.assertEqual(s[0].event_ids, ["e1", "e2", "e3"])
        self.assertEqual(s[0].total_bytes, 60)

    def test_04_late_bridge_does_not_merge_past_logout(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("e1", "u1", "web", 1000, "logout", 10))
        agg.ingest(Event("e3", "u1", "web", 15000, "activity", 30))
        agg.ingest(Event("e2", "u1", "web", 8000, "activity", 20))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 2)
        self.assertTrue(s[0].closed_by_logout)
        self.assertEqual(s[0].event_ids, ["e1"])
        self.assertEqual(s[1].event_ids, ["e2", "e3"])

    def test_05_late_logout_splits_existing_session(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("e1", "u1", "web", 1000, "activity", 10))
        agg.ingest(Event("e3", "u1", "web", 5000, "activity", 30))
        agg.ingest(Event("e4", "u1", "web", 9000, "activity", 40))
        self.assertEqual(len(agg.get_sessions("u1")), 1)
        agg.ingest(Event("e2", "u1", "web", 3000, "logout", 5))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 2)
        self.assertEqual(s[0].event_ids, ["e1", "e2"])
        self.assertTrue(s[0].closed_by_logout)
        self.assertEqual(s[0].total_bytes, 15)
        self.assertEqual(s[1].event_ids, ["e3", "e4"])
        self.assertFalse(s[1].closed_by_logout)
        self.assertEqual(s[1].total_bytes, 70)

    def test_06_multi_source_watermark_waits_for_slow_source(self):
        agg = SessionAggregator(gap_ms=10_000, allowed_lateness_ms=5_000, sources=["web", "mobile"])
        agg.ingest(Event("w1", "u1", "web", 100_000, "activity", 1))
        # mobile hasn't reported yet -> global watermark is None -> no drops yet
        self.assertIsNone(agg.watermark_ms())
        self.assertTrue(agg.ingest(Event("m1", "u1", "mobile", 10_000, "activity", 1)))
        self.assertEqual(agg.watermark_ms(), 10_000)
        # Advance mobile to 50_000 -> watermark = min(100_000, 50_000) = 50_000
        agg.ingest(Event("m2", "u1", "mobile", 50_000, "activity", 1))
        self.assertEqual(agg.watermark_ms(), 50_000)
        # Event at 44_999 < 50_000 - 5_000 = 45_000 -> dropped!
        self.assertFalse(agg.ingest(Event("late1", "u1", "web", 44_999, "activity", 1)))
        self.assertEqual(agg.dropped_late_count, 1)
        # Event at exact boundary 45_000 -> accepted!
        self.assertTrue(agg.ingest(Event("edge1", "u1", "web", 45_000, "activity", 1)))
        self.assertEqual(agg.dropped_late_count, 1)

    def test_07_dynamic_sources_watermark(self):
        agg = SessionAggregator(gap_ms=5_000, allowed_lateness_ms=2_000)
        agg.ingest(Event("a1", "u1", "s1", 20_000, "activity", 1))
        self.assertEqual(agg.watermark_ms(), 20_000)
        agg.ingest(Event("b1", "u1", "s2", 19_000, "activity", 1))
        self.assertEqual(agg.watermark_ms(), 19_000)
        self.assertFalse(agg.ingest(Event("old", "u1", "s1", 16_000, "activity", 1)))
        self.assertEqual(agg.dropped_late_count, 1)

    def test_08_heartbeat_bridges_without_creating_standalone_session(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("hb1", "u1", "web", 1000, "heartbeat", 2))
        agg.ingest(Event("hb2", "u1", "web", 5000, "heartbeat", 2))
        self.assertEqual(agg.get_sessions("u1"), [])
        # Now an activity arrives before hb1 and another after hb2 -> heartbeats bridge them!
        agg.ingest(Event("a1", "u1", "web", 0, "activity", 10))
        agg.ingest(Event("a2", "u1", "web", 14_000, "activity", 20))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertEqual(s[0].event_ids, ["a1", "hb1", "hb2", "a2"])
        self.assertEqual(s[0].total_bytes, 34)

    def test_09_heartbeat_only_after_logout_is_omitted(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("a1", "u1", "web", 1000, "activity", 10))
        agg.ingest(Event("lo", "u1", "web", 2000, "logout", 1))
        agg.ingest(Event("hb", "u1", "web", 4000, "heartbeat", 2))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertEqual(s[0].event_ids, ["a1", "lo"])

    def test_10_tie_breaking_same_timestamp(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("e_b", "u1", "web", 5000, "activity", 1))
        agg.ingest(Event("e_a", "u1", "web", 5000, "activity", 2))
        s = agg.get_sessions("u1")
        self.assertEqual(s[0].event_ids, ["e_a", "e_b"])

    def test_11_multi_user_deterministic_sorting(self):
        agg = SessionAggregator(gap_ms=5_000)
        agg.ingest(Event("b1", "u2", "web", 1000, "activity", 1))
        agg.ingest(Event("a2", "u1", "web", 20_000, "activity", 1))
        agg.ingest(Event("a1", "u1", "web", 1000, "activity", 1))
        all_s = agg.get_sessions()
        self.assertEqual([(x.user_id, x.start_ms) for x in all_s], [("u1", 1000), ("u1", 20_000), ("u2", 1000)])

    def test_12_exact_gap_boundary_inclusive(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("e1", "u1", "web", 1000, "activity", 1))
        agg.ingest(Event("e2", "u1", "web", 11_000, "activity", 1))
        agg.ingest(Event("e3", "u1", "web", 21_001, "activity", 1))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 2)
        self.assertEqual(s[0].event_ids, ["e1", "e2"])
        self.assertEqual(s[1].event_ids, ["e3"])

    def test_13_snapshot_json_roundtrip_preserves_all_state(self):
        agg = SessionAggregator(gap_ms=10_000, allowed_lateness_ms=5_000, sources=["web", "mobile"])
        agg.ingest(Event("e1", "u1", "web", 20_000, "activity", 15))
        agg.ingest(Event("e2", "u1", "mobile", 25_000, "heartbeat", 3))
        agg.ingest(Event("late", "u1", "web", 10_000, "activity", 99))
        raw = json.dumps(agg.snapshot())
        restored = SessionAggregator.from_snapshot(json.loads(raw))
        self.assertEqual(restored.watermark_ms(), 20_000)
        self.assertEqual(restored.dropped_late_count, 1)
        # Dedup still remembers e1
        self.assertFalse(restored.ingest(Event("e1", "u1", "web", 20_000, "activity", 15)))
        # Bridging after restore works
        self.assertTrue(restored.ingest(Event("e3", "u1", "web", 32_000, "activity", 25)))
        s = restored.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertEqual(s[0].event_ids, ["e1", "e2", "e3"])
        self.assertEqual(s[0].total_bytes, 43)

    def test_14_logout_only_session_counts_as_non_heartbeat(self):
        agg = SessionAggregator(gap_ms=10_000)
        agg.ingest(Event("lo", "u1", "web", 5000, "logout", 4))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertTrue(s[0].closed_by_logout)

    def test_15_multiple_late_bridges_chain_merge(self):
        agg = SessionAggregator(gap_ms=5_000)
        for idx, ts in enumerate([0, 20_000, 10_000, 5_000, 15_000]):
            agg.ingest(Event(f"e{idx}", "u1", "web", ts, "activity", 1))
        s = agg.get_sessions("u1")
        self.assertEqual(len(s), 1)
        self.assertEqual((s[0].start_ms, s[0].end_ms), (0, 20_000))
        self.assertEqual(s[0].total_bytes, 5)
''',
}


# =============================================================================
# TASK 2: Subscription Billing & Proration Engine (Node.js 24)
# =============================================================================
_T2_WORKSPACE = {
    "package.json": '{\n  "name": "billing-proration-engine",\n  "type": "module"\n}\n',
    "SPEC.md": """# Billing & Proration Engine Specification

Implement `src/billing.mjs` exporting `BillingEngine`.
Run smoke test: `node --test tests/smoke.test.mjs`

## Rules
All monetary amounts are **integer cents** (never floating point drift). Rounding uses **half-up** (`Math.floor(x + 0.5)` for non-negative, symmetric for negative: `sign * Math.floor(Math.abs(x) + 0.5)`).

### 1. Plans & Subscriptions
- `engine.addPlan({ id, priceCents, cycleDays })` (e.g. `cycleDays = 30`).
- `engine.subscribe({ subId, customerId, planId, startDay, couponCodes = [], taxRateBps = 0, idempotencyKey })`
  - Creates active subscription covering `[startDay, startDay + cycleDays)`.
  - Issues initial invoice for full cycle price.
  - Idempotency: calling with the same `idempotencyKey` returns the exact original invoice without mutating state or creating duplicates.

### 2. Coupons & Stacking Rules
- `engine.addCoupon({ code, type, value, stackable = false, maxDiscountCents = null, validFromDay = 0, validUntilDay = Infinity })`
  - `type`: `"percent"` (`value` in basis points, e.g., `2000` = 20.00%) or `"fixed"` (`value` in cents).
  - Coupons apply only if `validFromDay <= invoiceDay <= validUntilDay`. Expired/unknown coupons throw an Error.
  - Stacking rule: at most ONE non-stackable coupon may be applied; trying to apply two non-stackable coupons throws an Error. Stackable coupons may combine with each other and with at most one non-stackable coupon.
  - Order of application on subtotal (before tax):
    1. All `"fixed"` coupons first (summed), floored at 0.
    2. All `"percent"` coupons next, applied **additively** (sum of percentage bps, capped at `10000` bps = 100%) on the post-fixed amount.
    3. Each individual coupon's discount is capped by its `maxDiscountCents` if set (for percent coupons, cap each coupon's share `round(postFixed * bps / 10000)` individually before summing, total discount never exceeds subtotal).
  - Tax: `taxCents = round(taxableCents * taxRateBps / 10000)` where `taxableCents = max(0, subtotalCents - discountCents)`.
  - `totalCents = taxableCents + taxCents`.

### 3. Mid-Cycle Plan Change (Upgrade / Downgrade Proration)
- `engine.changePlan({ subId, newPlanId, changeDay, idempotencyKey })`
  - `changeDay` must be within `[periodStart, periodEnd)`. Otherwise throw Error.
  - `remainingDays = periodEnd - changeDay`, `totalDays = periodEnd - periodStart`.
  - Unused credit from old plan: `creditCents = round(oldNetRecurringCents * remainingDays / totalDays)` where `oldNetRecurringCents` is the old plan's post-discount pre-tax cycle amount (`oldTaxableCents` of the current cycle).
  - Prorated charge for new plan: compute new plan full cycle base `newPlan.priceCents`, apply the subscription's coupons (only those still valid on `changeDay` — silently skip expired coupons on plan change), yielding `newNetCycleCents`, then `chargeCents = round(newNetCycleCents * remainingDays / totalDays)`.
  - Net pre-tax adjustment: `netCents = chargeCents - creditCents`.
  - Tax on adjustment: `taxCents = round(netCents * taxRateBps / 10000)` (negative tax credit if `netCents < 0`!).
  - `totalCents = netCents + taxCents`.
  - If `totalCents < 0` (downgrade): issue an invoice of type `"credit_note"` with negative `totalCents`, AND add `Math.abs(totalCents)` to customer's `creditBalanceCents`.
  - If `totalCents >= 0` (upgrade): apply any available customer `creditBalanceCents` to reduce `amountDueCents = max(0, totalCents - creditAppliedCents)` and deduct `creditAppliedCents` from `creditBalanceCents`.
  - Update subscription's current plan and `currentCycleTaxableCents = newNetCycleCents` (so a SECOND plan change in the same cycle prorates accurately from the new plan!).

### 4. Renewal & Ledger
- `engine.renew({ subId, idempotencyKey })` advances cycle to `[periodEnd, periodEnd + cycleDays)`, re-applies still-valid coupons (skipping expired), applies customer `creditBalanceCents` toward `amountDueCents`, and records invoice.
- `engine.getCustomerLedger(customerId)` returns `{ creditBalanceCents, invoices }` where each invoice has:
  `{ id, subId, type, day, subtotalCents, discountCents, taxCents, totalCents, creditAppliedCents, amountDueCents }`.
""",
    "src/billing.mjs": """export class BillingEngine {
  constructor() {
    this.plans = new Map();
    this.coupons = new Map();
    this.subscriptions = new Map();
    this.ledgers = new Map();
  }

  addPlan(plan) {
    this.plans.set(plan.id, plan);
  }

  addCoupon(coupon) {
    this.coupons.set(coupon.code, coupon);
  }

  subscribe() {
    throw new Error('Not implemented');
  }

  changePlan() {
    throw new Error('Not implemented');
  }

  renew() {
    throw new Error('Not implemented');
  }

  getCustomerLedger(customerId) {
    return this.ledgers.get(customerId) ?? { creditBalanceCents: 0, invoices: [] };
  }
}
""",
    "tests/smoke.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { BillingEngine } from '../src/billing.mjs';

test('basic subscribe creates invoice', () => {
  const engine = new BillingEngine();
  engine.addPlan({ id: 'starter', priceCents: 1000, cycleDays: 30 });
  const inv = engine.subscribe({
    subId: 's1', customerId: 'c1', planId: 'starter', startDay: 0, taxRateBps: 1000, idempotencyKey: 'k1',
  });
  assert.equal(inv.totalCents, 1100);
  assert.equal(inv.amountDueCents, 1100);
});
""",
}

_T2_HIDDEN = {
    "_hidden_eval/billing.eval.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { BillingEngine } from '../src/billing.mjs';

function setup() {
  const e = new BillingEngine();
  e.addPlan({ id: 'starter', priceCents: 3000, cycleDays: 30 });
  e.addPlan({ id: 'pro', priceCents: 9000, cycleDays: 30 });
  e.addPlan({ id: 'enterprise', priceCents: 15000, cycleDays: 30 });
  return e;
}

test('01 idempotent subscribe returns identical invoice without duplicate', () => {
  const e = setup();
  const a = e.subscribe({ subId: 's1', customerId: 'c1', planId: 'starter', startDay: 0, taxRateBps: 2100, idempotencyKey: 'sub-1' });
  const b = e.subscribe({ subId: 's1', customerId: 'c1', planId: 'starter', startDay: 0, taxRateBps: 2100, idempotencyKey: 'sub-1' });
  assert.deepEqual(a, b);
  assert.equal(e.getCustomerLedger('c1').invoices.length, 1);
  assert.equal(a.taxCents, 630);
  assert.equal(a.totalCents, 3630);
});

test('02 half-up rounding on tax and proration', () => {
  const e = new BillingEngine();
  e.addPlan({ id: 'odd', priceCents: 333, cycleDays: 30 });
  const inv = e.subscribe({ subId: 's1', customerId: 'c1', planId: 'odd', startDay: 0, taxRateBps: 1500, idempotencyKey: 'k1' });
  // 333 * 1500 / 10000 = 49.95 -> 50
  assert.equal(inv.taxCents, 50);
  assert.equal(inv.totalCents, 383);
});

test('03 fixed coupon before percent coupon with individual maxDiscountCents cap', () => {
  const e = setup();
  e.addCoupon({ code: 'FIX10', type: 'fixed', value: 1000, stackable: true });
  e.addCoupon({ code: 'PCT50', type: 'percent', value: 5000, stackable: false, maxDiscountCents: 2500 });
  // pro = 9000; postFixed = 8000; 50% = 4000 capped at 2500 -> total discount = 3500, taxable = 5500
  const inv = e.subscribe({
    subId: 's1', customerId: 'c1', planId: 'pro', startDay: 0,
    couponCodes: ['PCT50', 'FIX10'], taxRateBps: 1000, idempotencyKey: 'k1',
  });
  assert.equal(inv.discountCents, 3500);
  assert.equal(inv.taxCents, 550);
  assert.equal(inv.totalCents, 6050);
});

test('04 rejects two non-stackable coupons', () => {
  const e = setup();
  e.addCoupon({ code: 'A', type: 'fixed', value: 500, stackable: false });
  e.addCoupon({ code: 'B', type: 'percent', value: 1000, stackable: false });
  assert.throws(() => e.subscribe({
    subId: 's1', customerId: 'c1', planId: 'pro', startDay: 0, couponCodes: ['A', 'B'], idempotencyKey: 'k1',
  }));
});

test('05 rejects expired or unknown coupon on subscribe', () => {
  const e = setup();
  e.addCoupon({ code: 'OLD', type: 'fixed', value: 500, validFromDay: 0, validUntilDay: 5 });
  assert.throws(() => e.subscribe({ subId: 's1', customerId: 'c1', planId: 'pro', startDay: 6, couponCodes: ['OLD'], idempotencyKey: 'k1' }));
  assert.throws(() => e.subscribe({ subId: 's2', customerId: 'c1', planId: 'pro', startDay: 1, couponCodes: ['NOPE'], idempotencyKey: 'k2' }));
});

test('06 discount never exceeds subtotal (floored at 0)', () => {
  const e = setup();
  e.addCoupon({ code: 'HUGE', type: 'fixed', value: 99999, stackable: true });
  const inv = e.subscribe({ subId: 's1', customerId: 'c1', planId: 'starter', startDay: 0, couponCodes: ['HUGE'], taxRateBps: 2000, idempotencyKey: 'k1' });
  assert.equal(inv.discountCents, 3000);
  assert.equal(inv.taxCents, 0);
  assert.equal(inv.totalCents, 0);
});

test('07 mid-cycle upgrade proration with tax', () => {
  const e = setup();
  e.subscribe({ subId: 's1', customerId: 'c1', planId: 'starter', startDay: 0, taxRateBps: 1000, idempotencyKey: 'k1' });
  // Day 15: 15/30 remaining. Credit = 1500, Charge = 4500, Net = 3000, Tax = 300, Total = 3300
  const up = e.changePlan({ subId: 's1', newPlanId: 'pro', changeDay: 15, idempotencyKey: 'k2' });
  assert.equal(up.totalCents, 3300);
  assert.equal(up.amountDueCents, 3300);
  assert.equal(up.taxCents, 300);
});

test('08 mid-cycle downgrade creates credit_note and customer credit balance', () => {
  const e = setup();
  e.subscribe({ subId: 's1', customerId: 'c1', planId: 'pro', startDay: 0, taxRateBps: 1000, idempotencyKey: 'k1' });
  // Day 10: 20/30 remaining. Old credit = 6000, new charge = 2000, net = -4000, tax = -400, total = -4400
  const dn = e.changePlan({ subId: 's1', newPlanId: 'starter', changeDay: 10, idempotencyKey: 'k2' });
  assert.equal(dn.type, 'credit_note');
  assert.equal(dn.totalCents, -4400);
  assert.equal(dn.taxCents, -400);
  assert.equal(e.getCustomerLedger('c1').creditBalanceCents, 4400);
});

test('09 credit balance applies automatically to next renewal and carries remainder', () => {
  const e = setup();
  e.subscribe({ subId: 's1', customerId: 'c1', planId: 'pro', startDay: 0, taxRateBps: 1000, idempotencyKey: 'k1' });
  e.changePlan({ subId: 's1', newPlanId: 'starter', changeDay: 10, idempotencyKey: 'k2' }); // +4400 credit
  // Renewal on starter: 3000 + 300 tax = 3300 -> fully covered by 4400 credit, 1100 left!
  const ren1 = e.renew({ subId: 's1', idempotencyKey: 'r1' });
  assert.equal(ren1.totalCents, 3300);
  assert.equal(ren1.creditAppliedCents, 3300);
  assert.equal(ren1.amountDueCents, 0);
  assert.equal(e.getCustomerLedger('c1').creditBalanceCents, 1100);
  // Second renewal: 3300 - 1100 = 2200 due, 0 credit left
  const ren2 = e.renew({ subId: 's1', idempotencyKey: 'r2' });
  assert.equal(ren2.creditAppliedCents, 1100);
  assert.equal(ren2.amountDueCents, 2200);
  assert.equal(e.getCustomerLedger('c1').creditBalanceCents, 0);
});

test('10 double plan change in same cycle prorates from second plan accurately', () => {
  const e = setup();
  e.subscribe({ subId: 's1', customerId: 'c1', planId: 'starter', startDay: 0, taxRateBps: 0, idempotencyKey: 'k1' });
  // Day 10 (20/30 left): starter(3000)->pro(9000): +4000
  const c1 = e.changePlan({ subId: 's1', newPlanId: 'pro', changeDay: 10, idempotencyKey: 'k2' });
  assert.equal(c1.totalCents, 4000);
  // Day 20 (10/30 left): pro(9000)->enterprise(15000): credit 3000, charge 5000 -> +2000
  const c2 = e.changePlan({ subId: 's1', newPlanId: 'enterprise', changeDay: 20, idempotencyKey: 'k3' });
  assert.equal(c2.totalCents, 2000);
});

test('11 expired coupon silently skipped on renewal and plan change', () => {
  const e = setup();
  e.addCoupon({ code: 'PROMO', type: 'percent', value: 2000, validFromDay: 0, validUntilDay: 20 });
  const inv = e.subscribe({ subId: 's1', customerId: 'c1', planId: 'pro', startDay: 0, couponCodes: ['PROMO'], taxRateBps: 0, idempotencyKey: 'k1' });
  assert.equal(inv.totalCents, 7200);
  // Renewal at day 30 -> PROMO expired -> full price 9000
  const ren = e.renew({ subId: 's1', idempotencyKey: 'r1' });
  assert.equal(ren.discountCents, 0);
  assert.equal(ren.totalCents, 9000);
});

test('12 changePlan rejects out-of-cycle changeDay', () => {
  const e = setup();
  e.subscribe({ subId: 's1', customerId: 'c1', planId: 'starter', startDay: 10, idempotencyKey: 'k1' });
  assert.throws(() => e.changePlan({ subId: 's1', newPlanId: 'pro', changeDay: 9, idempotencyKey: 'k2' }));
  assert.throws(() => e.changePlan({ subId: 's1', newPlanId: 'pro', changeDay: 40, idempotencyKey: 'k3' }));
});

test('13 idempotent changePlan and renew do not double-charge or double-credit', () => {
  const e = setup();
  e.subscribe({ subId: 's1', customerId: 'c1', planId: 'pro', startDay: 0, idempotencyKey: 'k1' });
  const d1 = e.changePlan({ subId: 's1', newPlanId: 'starter', changeDay: 15, idempotencyKey: 'dn-1' });
  const d2 = e.changePlan({ subId: 's1', newPlanId: 'starter', changeDay: 15, idempotencyKey: 'dn-1' });
  assert.deepEqual(d1, d2);
  assert.equal(e.getCustomerLedger('c1').creditBalanceCents, 3000);
  const r1 = e.renew({ subId: 's1', idempotencyKey: 'rn-1' });
  const r2 = e.renew({ subId: 's1', idempotencyKey: 'rn-1' });
  assert.deepEqual(r1, r2);
  assert.equal(e.getCustomerLedger('c1').invoices.length, 3);
});

test('14 multiple stackable percent coupons cap at 100%', () => {
  const e = setup();
  e.addCoupon({ code: 'P60', type: 'percent', value: 6000, stackable: true });
  e.addCoupon({ code: 'P70', type: 'percent', value: 7000, stackable: true });
  const inv = e.subscribe({ subId: 's1', customerId: 'c1', planId: 'pro', startDay: 0, couponCodes: ['P60', 'P70'], taxRateBps: 1000, idempotencyKey: 'k1' });
  assert.equal(inv.discountCents, 9000);
  assert.equal(inv.totalCents, 0);
});
""",
}


# =============================================================================
# TASK 3: Legacy Order Pipeline Refactor & Latent Bug Fixes (Python)
# =============================================================================
_T3_WORKSPACE = {
    "README.md": """# Legacy Order Pipeline

Run smoke tests: `python -m unittest tests/test_smoke.py`
Fix all latent production bugs and refactor `pipeline/processor.py` cleanly while keeping the public API (`OrderProcessor`, `Inventory`, `process_batch`) backward compatible.
""",
    "pipeline/__init__.py": "from .processor import Inventory, OrderProcessor, process_batch\n",
    "pipeline/processor.py": '''"""Legacy order processing pipeline with multiple subtle production bugs.

Requirements & Bugs to Fix:
1. Inventory reservation must be atomic per order: if ANY line item (or the
   combined quantity of duplicate SKU lines within the same order) lacks
   sufficient stock, ZERO items from that order may be deducted (rollback!).
2. Mutable state isolation: default arguments or shared metadata dicts must NEVER
   leak across orders or processor instances.
3. Exact currency arithmetic: totals must avoid IEEE-754 float errors (e.g.
   0.1 + 0.2 != 0.30000000000000004) and round to 2 decimals with ROUND_HALF_UP.
4. Priority & FIFO ordering in `process_batch`: orders must be processed in
   descending `priority` (higher integer first), breaking ties by original
   input order (stable sort) — NOT alphabetical order_id!
5. Idempotency: duplicate `order_id` in the same processor instance must return
   status `"duplicate"` without re-deducting stock or duplicating revenue.
6. Validation errors: empty `items` list, negative/zero quantity, unknown SKU,
   or negative unit price must reject that specific order with status
   `"rejected"` and a non-empty `"reason"` string WITHOUT crashing the rest of
   the batch!
7. Audit log integrity: `processor.audit_log` must record only committed orders
   (status == `"accepted"`), and mutating the returned receipt dict must NOT
   corrupt internal `audit_log` entries.
8. Summary metrics: `processor.summary()` must return
   `{"accepted": int, "rejected": int, "duplicate": int, "revenue": float}`
   where `revenue` is the exact rounded sum of accepted order totals.
"""

from __future__ import annotations


class Inventory:
    def __init__(self, stock: dict[str, int], prices: dict[str, float]) -> None:
        self.stock = stock
        self.prices = prices


class OrderProcessor:
    def __init__(self, inventory: Inventory, default_tags: list[str] = []) -> None:
        self.inventory = inventory
        self.default_tags = default_tags
        self.audit_log: list[dict] = []
        self._counts = {"accepted": 0, "rejected": 0, "duplicate": 0}
        self._revenue = 0.0

    def process_order(self, order: dict) -> dict:
        oid = order["order_id"]
        tags = self.default_tags
        for t in order.get("tags", []):
            tags.append(t)

        total = 0.0
        for item in order.get("items", []):
            sku = item["sku"]
            qty = item["qty"]
            if self.inventory.stock[sku] < qty:
                self._counts["rejected"] += 1
                return {"order_id": oid, "status": "rejected", "reason": "out_of_stock"}
            self.inventory.stock[sku] -= qty
            total += self.inventory.prices[sku] * qty

        receipt = {
            "order_id": oid,
            "status": "accepted",
            "total": total,
            "tags": tags,
        }
        self.audit_log.append(receipt)
        self._counts["accepted"] += 1
        self._revenue += total
        return receipt

    def summary(self) -> dict:
        return {**self._counts, "revenue": self._revenue}


def process_batch(processor: OrderProcessor, orders: list[dict]) -> list[dict]:
    ordered = sorted(orders, key=lambda o: o.get("order_id", ""))
    return [processor.process_order(o) for o in ordered]
''',
    "tests/test_smoke.py": '''import unittest
from pipeline.processor import Inventory, OrderProcessor


class SmokeTests(unittest.TestCase):
    def test_single_valid_order(self):
        inv = Inventory({"A": 5}, {"A": 10.0})
        proc = OrderProcessor(inv)
        res = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 2}]})
        self.assertEqual(res["status"], "accepted")
        self.assertEqual(inv.stock["A"], 3)
''',
}

_T3_HIDDEN = {
    "_hidden_eval/test_eval_pipeline.py": '''import unittest
from pipeline.processor import Inventory, OrderProcessor, process_batch


class HiddenPipelineEval(unittest.TestCase):
    def test_01_atomic_rollback_on_partial_out_of_stock(self):
        inv = Inventory({"A": 5, "B": 1}, {"A": 10.0, "B": 20.0})
        proc = OrderProcessor(inv)
        res = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 3}, {"sku": "B", "qty": 2}]})
        self.assertEqual(res["status"], "rejected")
        self.assertEqual(inv.stock["A"], 5)  # rolled back!
        self.assertEqual(inv.stock["B"], 1)

    def test_02_duplicate_sku_lines_in_single_order_respect_total_stock(self):
        inv = Inventory({"A": 3}, {"A": 10.0})
        proc = OrderProcessor(inv)
        res = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 2}, {"sku": "A", "qty": 2}]})
        self.assertEqual(res["status"], "rejected")
        self.assertEqual(inv.stock["A"], 3)

    def test_03_no_mutable_default_or_tag_leakage(self):
        inv = Inventory({"A": 10}, {"A": 1.0})
        p1 = OrderProcessor(inv)
        p2 = OrderProcessor(inv)
        r1 = p1.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 1}], "tags": ["vip"]})
        r2 = p2.process_order({"order_id": "o2", "items": [{"sku": "A", "qty": 1}], "tags": ["web"]})
        self.assertEqual(r1["tags"], ["vip"])
        self.assertEqual(r2["tags"], ["web"])
        r1["tags"].append("mutated")
        self.assertEqual(p1.audit_log[0]["tags"], ["vip"])

    def test_04_exact_decimal_rounding_no_float_drift(self):
        inv = Inventory({"A": 10, "B": 10}, {"A": 0.1, "B": 0.2})
        proc = OrderProcessor(inv)
        r = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 1}, {"sku": "B", "qty": 1}]})
        self.assertEqual(r["total"], 0.3)
        self.assertEqual(proc.summary()["revenue"], 0.3)

    def test_05_half_up_rounding(self):
        inv = Inventory({"X": 10}, {"X": 0.005})
        proc = OrderProcessor(inv)
        r = proc.process_order({"order_id": "o1", "items": [{"sku": "X", "qty": 1}]})
        self.assertEqual(r["total"], 0.01)

    def test_06_priority_descending_and_fifo_tie_break(self):
        inv = Inventory({"A": 2}, {"A": 5.0})
        proc = OrderProcessor(inv)
        orders = [
            {"order_id": "z_low", "priority": 1, "items": [{"sku": "A", "qty": 1}]},
            {"order_id": "b_high_first", "priority": 10, "items": [{"sku": "A", "qty": 1}]},
            {"order_id": "a_high_second", "priority": 10, "items": [{"sku": "A", "qty": 1}]},
            {"order_id": "c_high_third", "priority": 10, "items": [{"sku": "A", "qty": 1}]},
        ]
        results = process_batch(proc, orders)
        self.assertEqual([r["order_id"] for r in results], ["b_high_first", "a_high_second", "c_high_third", "z_low"])
        self.assertEqual([r["status"] for r in results], ["accepted", "accepted", "rejected", "rejected"])

    def test_07_duplicate_order_id_idempotent(self):
        inv = Inventory({"A": 5}, {"A": 10.0})
        proc = OrderProcessor(inv)
        r1 = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 2}]})
        r2 = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 2}]})
        self.assertEqual(r1["status"], "accepted")
        self.assertEqual(r2["status"], "duplicate")
        self.assertEqual(inv.stock["A"], 3)
        self.assertEqual(proc.summary()["duplicate"], 1)
        self.assertEqual(proc.summary()["revenue"], 20.0)

    def test_08_unknown_sku_and_invalid_qty_do_not_crash_batch(self):
        inv = Inventory({"A": 5}, {"A": 10.0})
        proc = OrderProcessor(inv)
        results = process_batch(proc, [
            {"order_id": "bad1", "items": [{"sku": "NOPE", "qty": 1}]},
            {"order_id": "bad2", "items": [{"sku": "A", "qty": 0}]},
            {"order_id": "bad3", "items": [{"sku": "A", "qty": -2}]},
            {"order_id": "good", "items": [{"sku": "A", "qty": 1}]},
        ])
        statuses = {r["order_id"]: r["status"] for r in results}
        self.assertEqual(statuses, {"bad1": "rejected", "bad2": "rejected", "bad3": "rejected", "good": "accepted"})
        for r in results:
            if r["status"] == "rejected":
                self.assertTrue(r.get("reason"))

    def test_09_empty_items_rejected(self):
        inv = Inventory({"A": 5}, {"A": 10.0})
        proc = OrderProcessor(inv)
        r = proc.process_order({"order_id": "empty", "items": []})
        self.assertEqual(r["status"], "rejected")

    def test_10_negative_price_rejected(self):
        inv = Inventory({"A": 5}, {"A": -5.0})
        proc = OrderProcessor(inv)
        r = proc.process_order({"order_id": "neg", "items": [{"sku": "A", "qty": 1}]})
        self.assertEqual(r["status"], "rejected")
        self.assertEqual(inv.stock["A"], 5)

    def test_11_receipt_mutation_does_not_corrupt_audit_log(self):
        inv = Inventory({"A": 5}, {"A": 12.5})
        proc = OrderProcessor(inv)
        r = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 2}]})
        r["total"] = 999999.0
        self.assertEqual(proc.audit_log[0]["total"], 25.0)

    def test_12_rejected_order_can_be_retried_or_stays_clean(self):
        inv = Inventory({"A": 1}, {"A": 10.0})
        proc = OrderProcessor(inv)
        r1 = proc.process_order({"order_id": "o1", "items": [{"sku": "A", "qty": 5}]})
        self.assertEqual(r1["status"], "rejected")
        self.assertEqual(len(proc.audit_log), 0)
        self.assertEqual(proc.summary()["rejected"], 1)
''',
}


# =============================================================================
# TASK 4: Graph Reachability & Shortest-Path Query Optimization (Python)
# =============================================================================
_T4_WORKSPACE = {
    "README.md": """# Graph Query Engine Optimization

Run smoke tests: `python -m unittest tests/test_smoke.py`
Optimize `graph_engine/queries.py` in pure Python (standard library only) so queries on graphs with 400+ nodes and thousands of queries run at least 30x faster than the naive baseline while keeping 100% exactness across all edge cases (cycles, disconnected graphs, dynamic updates, zero-weight edges, multi-edges keeping minimum weight).
""",
    "graph_engine/__init__.py": "from .queries import GraphIndex\n",
    "graph_engine/queries.py": '''"""Naive slow directed weighted graph query engine to optimize."""

from __future__ import annotations

import math


class GraphIndex:
    """Directed weighted graph supporting:
    - `add_edge(u, v, weight)`: weight >= 0 (if duplicate edge u->v exists, keep minimum weight).
    - `remove_edge(u, v)`: remove directed edge u->v if present.
    - `shortest_distance(u, v) -> float | None`: shortest path distance from u to v (0.0 if u == v and node exists, else None if unreachable).
    - `can_reach(u, v) -> bool`: True iff a directed path exists from u to v (True if u == v and node exists).
    - `batch_distances(pairs: list[tuple[str, str]]) -> list[float | None]`: shortest distance for many (u, v) pairs.
    - `strongly_connected_components() -> list[set[str]]`: Tarjan/Kosaraju SCCs of all nodes.
    """

    def __init__(self) -> None:
        self._nodes: set[str] = set()
        self._edges: list[tuple[str, str, float]] = []

    def add_edge(self, u: str, v: str, weight: float = 1.0) -> None:
        if weight < 0:
            raise ValueError("weight must be non-negative")
        self._nodes.add(u)
        self._nodes.add(v)
        self._edges.append((u, v, float(weight)))

    def remove_edge(self, u: str, v: str) -> None:
        self._edges = [e for e in self._edges if not (e[0] == u and e[1] == v)]

    def shortest_distance(self, u: str, v: str) -> float | None:
        if u not in self._nodes or v not in self._nodes:
            return None
        if u == v:
            return 0.0
        # Intentionally terrible O(V * E) Bellman-Ford per query!
        dist = {n: math.inf for n in self._nodes}
        dist[u] = 0.0
        for _ in range(len(self._nodes) - 1):
            for a, b, w in self._edges:
                if dist[a] + w < dist[b]:
                    dist[b] = dist[a] + w
        return None if math.isinf(dist[v]) else dist[v]

    def can_reach(self, u: str, v: str) -> bool:
        return self.shortest_distance(u, v) is not None

    def batch_distances(self, pairs: list[tuple[str, str]]) -> list[float | None]:
        return [self.shortest_distance(u, v) for u, v in pairs]

    def strongly_connected_components(self) -> list[set[str]]:
        visited: set[str] = set()
        sccs: list[set[str]] = []
        for n in self._nodes:
            if n in visited:
                continue
            comp = {m for m in self._nodes if self.can_reach(n, m) and self.can_reach(m, n)}
            visited.update(comp)
            sccs.append(comp)
        return sccs
''',
    "tests/test_smoke.py": '''import unittest
from graph_engine.queries import GraphIndex


class SmokeTests(unittest.TestCase):
    def test_simple_path(self):
        g = GraphIndex()
        g.add_edge("a", "b", 2.0)
        g.add_edge("b", "c", 3.0)
        self.assertEqual(g.shortest_distance("a", "c"), 5.0)
        self.assertTrue(g.can_reach("a", "c"))
        self.assertFalse(g.can_reach("c", "a"))
''',
}

_T4_HIDDEN = {
    "_hidden_eval/test_eval_graph.py": '''import random
import time
import unittest
from graph_engine.queries import GraphIndex


class HiddenGraphEval(unittest.TestCase):
    def test_01_duplicate_edges_keep_minimum_weight(self):
        g = GraphIndex()
        g.add_edge("a", "b", 10.0)
        g.add_edge("a", "b", 2.5)
        g.add_edge("a", "b", 7.0)
        self.assertEqual(g.shortest_distance("a", "b"), 2.5)

    def test_02_remove_edge_invalidates_cached_paths(self):
        g = GraphIndex()
        g.add_edge("a", "b", 1.0)
        g.add_edge("b", "c", 1.0)
        g.add_edge("a", "c", 10.0)
        self.assertEqual(g.shortest_distance("a", "c"), 2.0)
        g.remove_edge("a", "b")
        self.assertEqual(g.shortest_distance("a", "c"), 10.0)
        g.remove_edge("a", "c")
        self.assertIsNone(g.shortest_distance("a", "c"))
        self.assertFalse(g.can_reach("a", "c"))

    def test_03_zero_weight_and_cycles(self):
        g = GraphIndex()
        g.add_edge("a", "b", 0.0)
        g.add_edge("b", "c", 0.0)
        g.add_edge("c", "a", 0.0)
        g.add_edge("c", "d", 4.5)
        self.assertEqual(g.shortest_distance("a", "d"), 4.5)
        self.assertEqual(g.shortest_distance("a", "a"), 0.0)
        self.assertIsNone(g.shortest_distance("d", "a"))

    def test_04_unknown_nodes_and_negative_weight_guard(self):
        g = GraphIndex()
        g.add_edge("a", "b", 1.0)
        self.assertIsNone(g.shortest_distance("missing", "a"))
        self.assertFalse(g.can_reach("missing", "missing"))
        with self.assertRaises(ValueError):
            g.add_edge("a", "b", -0.1)

    def test_05_scc_exactness(self):
        g = GraphIndex()
        for a, b in [("1", "2"), ("2", "3"), ("3", "1"), ("3", "4"), ("4", "5"), ("5", "4"), ("5", "6")]:
            g.add_edge(a, b, 1.0)
        sccs = {frozenset(c) for c in g.strongly_connected_components()}
        self.assertEqual(sccs, {frozenset({"1", "2", "3"}), frozenset({"4", "5"}), frozenset({"6"})})

    def test_06_batch_distances_and_speed_on_180_nodes(self):
        # 120 batch queries from 20 repeated sources + SCC computation must finish well under 0.15s!
        # (Naive baseline takes > 2s; Dijkstra with per-source caching + Tarjan SCC takes ~0.01s)
        rng = random.Random(42)
        g = GraphIndex()
        nodes = [f"n{i}" for i in range(180)]
        for i in range(179):
            g.add_edge(nodes[i], nodes[i + 1], rng.uniform(0.5, 5.0))
        for _ in range(540):
            u, v = rng.choice(nodes), rng.choice(nodes)
            g.add_edge(u, v, rng.uniform(0.5, 20.0))

        sources = rng.sample(nodes, 20)
        pairs = [(rng.choice(sources), rng.choice(nodes)) for _ in range(120)]

        t0 = time.perf_counter()
        dists = g.batch_distances(pairs)
        sccs = g.strongly_connected_components()
        elapsed = time.perf_counter() - t0

        self.assertEqual(len(dists), 120)
        self.assertTrue(any(d is not None and d > 0 for d in dists))
        self.assertEqual(sum(len(c) for c in sccs), 180)
        self.assertLess(elapsed, 0.15, f"Too slow: {elapsed:.3f}s (must be < 0.150s)")
''',
}


# =============================================================================
# TASK 5: Multi-File Mini-API Bugfix (Node.js 24)
# =============================================================================
_T5_WORKSPACE = {
    "package.json": '{\n  "name": "mini-api-bugfix",\n  "type": "module"\n}\n',
    "README.md": """# Mini API Service Bugfix

Run smoke tests: `node --test tests/smoke.test.mjs`
There are interconnected bugs across `src/router.mjs`, `src/cache.mjs`, `src/query.mjs`, and `src/service.mjs`.
Fix all bugs so routing, TTL/LRU caching, query filtering, validation, and mutations behave reliably.
""",
    "src/cache.mjs": """export class TtlLruCache {
  constructor({ maxSize = 50, now = () => Date.now() } = {}) {
    this.maxSize = maxSize;
    this.now = now;
    this.store = new Map();
  }

  get(key) {
    const entry = this.store.get(key);
    if (!entry) return undefined;
    // Bug 1: fails to check expiration and fails to refresh LRU recency
    return entry.value;
  }

  set(key, value, ttlMs = 5000) {
    if (this.store.size >= this.maxSize) {
      const oldest = this.store.keys().next().value;
      this.store.delete(oldest);
    }
    this.store.set(key, { value, expiresAt: this.now() + ttlMs });
  }

  invalidatePrefix(prefix) {
    for (const k of this.store.keys()) {
      if (k === prefix) this.store.delete(k); // Bug 2: exact match instead of startsWith
    }
  }
}
""",
    "src/router.mjs": """export class Router {
  constructor() {
    this.routes = [];
  }

  register(method, pattern, handler) {
    this.routes.push({ method: method.toUpperCase(), pattern, handler });
  }

  match(method, rawPath) {
    const [pathname] = rawPath.split('?');
    // Bug 3: matches in registration order without prioritizing static segments over :params
    for (const route of this.routes) {
      if (route.method !== method.toUpperCase()) continue;
      const pSegs = route.pattern.split('/').filter(Boolean);
      const uSegs = pathname.split('/').filter(Boolean);
      if (pSegs.length !== uSegs.length) continue;
      const params = {};
      let ok = true;
      for (let i = 0; i < pSegs.length; i++) {
        if (pSegs[i].startsWith(':')) {
          params[pSegs[i].slice(1)] = uSegs[i]; // Bug 4: forgets decodeURIComponent
        } else if (pSegs[i] !== uSegs[i]) {
          ok = false;
          break;
        }
      }
      if (ok) return { handler: route.handler, params };
    }
    return null;
  }
}
""",
    "src/query.mjs": """export function parseQuery(rawPath) {
  const qIndex = rawPath.indexOf('?');
  if (qIndex < 0) return {};
  const qs = rawPath.slice(qIndex + 1);
  const out = {};
  for (const part of qs.split('&')) {
    if (!part) continue;
    const [k, v = ''] = part.split('='); // Bug 5: breaks on '=' inside value and forgets '+' / URI decoding
    out[k] = v;
  }
  return out;
}

export function filterItems(items, query) {
  return items.filter(item => {
    if (query.tag && !item.tags.includes(query.tag)) return false;
    // Bug 6: string comparison instead of numeric comparison for minPrice / maxPrice
    if (query.minPrice && item.price < query.minPrice) return false;
    if (query.maxPrice && item.price > query.maxPrice) return false;
    return true;
  });
}
""",
    "src/service.mjs": """import { TtlLruCache } from './cache.mjs';
import { Router } from './router.mjs';
import { filterItems, parseQuery } from './query.mjs';

export function createCatalogService({ now = () => Date.now(), cacheMaxSize = 20 } = {}) {
  const items = new Map();
  const cache = new TtlLruCache({ maxSize: cacheMaxSize, now });
  const router = new Router();

  router.register('GET', '/items/:id', ({ params }) => {
    const key = `item:${params.id}`;
    const hit = cache.get(key);
    if (hit !== undefined) return { status: 200, body: hit, cached: true };
    const found = items.get(params.id);
    if (!found) return { status: 404, body: { error: 'not_found' } };
    cache.set(key, found, 5000);
    return { status: 200, body: found, cached: false };
  });

  // Static route registered AFTER parameterized route on purpose!
  router.register('GET', '/items/stats', () => {
    const all = [...items.values()];
    return {
      status: 200,
      body: {
        count: all.length,
        avgPrice: all.length ? all.reduce((s, x) => s + x.price, 0) / all.length : 0,
      },
    };
  });

  router.register('GET', '/items', ({ query }) => {
    const key = `list:${JSON.stringify(Object.entries(query).sort())}`;
    const hit = cache.get(key);
    if (hit !== undefined) return { status: 200, body: hit, cached: true };
    const result = filterItems([...items.values()], query);
    cache.set(key, result, 5000);
    return { status: 200, body: result, cached: false };
  });

  router.register('POST', '/items', ({ body }) => {
    if (!body || typeof body.id !== 'string' || !body.id.trim() || typeof body.price !== 'number' || !Number.isFinite(body.price) || body.price < 0) {
      return { status: 400, body: { error: 'invalid_item' } };
    }
    const item = { id: body.id.trim(), name: String(body.name ?? ''), price: body.price, tags: Array.isArray(body.tags) ? [...body.tags] : [] };
    items.set(item.id, item);
    // Bug 7: forgets to invalidate item cache and list cache!
    return { status: 201, body: item };
  });

  router.register('DELETE', '/items/:id', ({ params }) => {
    if (!items.delete(params.id)) return { status: 404, body: { error: 'not_found' } };
    cache.invalidatePrefix(`item:${params.id}`);
    cache.invalidatePrefix('list:');
    return { status: 204, body: null };
  });

  return {
    handle(method, path, body = null) {
      const matched = router.match(method, path);
      if (!matched) return { status: 404, body: { error: 'route_not_found' } };
      const query = parseQuery(path);
      return matched.handler({ params: matched.params, query, body });
    },
  };
}
""",
    "tests/smoke.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { createCatalogService } from '../src/service.mjs';

test('basic create and get', () => {
  const svc = createCatalogService();
  assert.equal(svc.handle('POST', '/items', { id: 'p1', name: 'Pen', price: 5, tags: ['office'] }).status, 201);
  const res = svc.handle('GET', '/items/p1');
  assert.equal(res.status, 200);
  assert.equal(res.body.name, 'Pen');
});
""",
}

_T5_HIDDEN = {
    "_hidden_eval/api.eval.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { TtlLruCache } from '../src/cache.mjs';
import { createCatalogService } from '../src/service.mjs';

test('01 static route /items/stats wins over /items/:id', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'a', name: 'A', price: 10 });
  svc.handle('POST', '/items', { id: 'b', name: 'B', price: 30 });
  const res = svc.handle('GET', '/items/stats');
  assert.equal(res.status, 200);
  assert.equal(res.body.count, 2);
  assert.equal(res.body.avgPrice, 20);
});

test('02 URL-encoded path params and query values decode properly', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'a b', name: 'Space', price: 12, tags: ['x=1&y'] });
  const got = svc.handle('GET', '/items/a%20b');
  assert.equal(got.status, 200);
  assert.equal(got.body.id, 'a b');
  const list = svc.handle('GET', '/items?tag=x%3D1%26y');
  assert.equal(list.body.length, 1);
});

test('03 numeric minPrice and maxPrice handle 9 vs 100 correctly', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'cheap', price: 9 });
  svc.handle('POST', '/items', { id: 'mid', price: 50 });
  svc.handle('POST', '/items', { id: 'expensive', price: 100 });
  const res = svc.handle('GET', '/items?minPrice=10&maxPrice=90');
  assert.deepEqual(res.body.map(x => x.id), ['mid']);
});

test('04 cache expires entries after TTL', () => {
  let t = 1000;
  const cache = new TtlLruCache({ maxSize: 10, now: () => t });
  cache.set('k', 123, 500);
  assert.equal(cache.get('k'), 123);
  t = 1500;
  assert.equal(cache.get('k'), undefined);
});

test('05 LRU refreshes recency on get and updates existing key without evicting wrong key', () => {
  let t = 0;
  const cache = new TtlLruCache({ maxSize: 2, now: () => t });
  cache.set('a', 1, 1000);
  cache.set('b', 2, 1000);
  assert.equal(cache.get('a'), 1); // 'a' is now MRU, 'b' is LRU
  cache.set('c', 3, 1000); // should evict 'b', keep 'a' and 'c'
  assert.equal(cache.get('a'), 1);
  assert.equal(cache.get('b'), undefined);
  assert.equal(cache.get('c'), 3);
  // Updating existing key 'a' should not evict 'c'
  cache.set('a', 10, 1000);
  assert.equal(cache.get('c'), 3);
  assert.equal(cache.get('a'), 10);
});

test('06 POST updates invalidate both item and list caches', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'p1', name: 'Old', price: 10 });
  assert.equal(svc.handle('GET', '/items/p1').body.name, 'Old');
  assert.equal(svc.handle('GET', '/items').body.length, 1);
  svc.handle('POST', '/items', { id: 'p1', name: 'New', price: 25 });
  svc.handle('POST', '/items', { id: 'p2', name: 'Two', price: 30 });
  assert.equal(svc.handle('GET', '/items/p1').body.name, 'New');
  assert.equal(svc.handle('GET', '/items').body.length, 2);
});

test('07 DELETE invalidates list cache with query params', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'p1', price: 15, tags: ['books'] });
  assert.equal(svc.handle('GET', '/items?tag=books').body.length, 1);
  assert.equal(svc.handle('DELETE', '/items/p1').status, 204);
  assert.equal(svc.handle('GET', '/items?tag=books').body.length, 0);
  assert.equal(svc.handle('GET', '/items/p1').status, 404);
});

test('08 cached response mutation does not poison cache', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'p1', name: 'Safe', price: 10, tags: ['t1'] });
  const r1 = svc.handle('GET', '/items/p1');
  r1.body.name = 'HACKED';
  r1.body.tags.push('evil');
  const r2 = svc.handle('GET', '/items/p1');
  assert.equal(r2.body.name, 'Safe');
  assert.deepEqual(r2.body.tags, ['t1']);
});

test('09 query plus signs decode to spaces and preserves equals in value', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'p1', price: 10, tags: ['a b=c'] });
  const res = svc.handle('GET', '/items?tag=a+b=c');
  assert.equal(res.body.length, 1);
});

test('10 invalid minPrice/maxPrice ignored or handled without matching everything wrongly', () => {
  const svc = createCatalogService();
  svc.handle('POST', '/items', { id: 'p1', price: 0 });
  const res = svc.handle('GET', '/items?minPrice=0&maxPrice=0');
  assert.equal(res.body.length, 1);
});
""",
}


# =============================================================================
# TASK 6: Strict Cron DSL Compiler & Scheduler (Python)
# =============================================================================
_T6_WORKSPACE = {
    "README.md": """# Cron Expression Compiler & Scheduler

Implement `cron_dsl/schedule.py` exporting `CronSchedule` and `CronSyntaxError`.
Run smoke tests: `python -m unittest tests/test_smoke.py`
""",
    "cron_dsl/__init__.py": "from .schedule import CronSchedule, CronSyntaxError\n",
    "cron_dsl/schedule.py": '''"""Strict 5-field cron parser and deterministic next-run scheduler.

Specification:
1. Format: 5 whitespace-separated fields: `minute hour dom month dow`
   - minute: 0-59
   - hour:   0-23
   - dom:    1-31
   - month:  1-12 (also case-insensitive JAN..DEC)
   - dow:    0-7 where BOTH 0 and 7 mean Sunday (also case-insensitive SUN..SAT; MON=1..SAT=6)
2. Macros (case-insensitive):
   - `@yearly` / `@annually` -> `0 0 1 1 *`
   - `@monthly`              -> `0 0 1 * *`
   - `@weekly`               -> `0 0 * * 0`
   - `@daily` / `@midnight`  -> `0 0 * * *`
   - `@hourly`               -> `0 * * * *`
3. Field syntax:
   - Comma-separated items: `*`, `N`, `A-B`, `*/S`, `A-B/S`, `N/S` (where `N/S` means `N..max` stepping by `S`).
   - Validation MUST raise `CronSyntaxError` (subclass of `ValueError`) on:
     - wrong number of fields, empty string, unknown `@macro`
     - out-of-range values, `A > B` reversed ranges, step `<= 0`, non-integer tokens, empty list segments (`1,,2`, `,1`, `1,`).
4. Standard Vixie-cron DOM/DOW semantics:
   - Raw field == `*` means unrestricted; any other expression (including ranges/lists/steps) is restricted.
   - If BOTH `dom` and `dow` are unrestricted (`*`), match every day.
   - If ONLY ONE of `dom` or `dow` is restricted, match days satisfying that field.
   - If BOTH `dom` and `dow` are restricted, match a day if **EITHER** `dom` OR `dow` matches (union semantics!).
5. Methods on `CronSchedule(expr: str)`:
   - `matches(dt: datetime) -> bool`: True if `dt`'s minute, hour, day, month, and day-of-week satisfy the schedule (ignoring `second` and `microsecond`).
   - `next_run(after: datetime) -> datetime`: returns the earliest `datetime` **strictly greater than** `after` (with `second=0, microsecond=0`, preserving `after.tzinfo`) that satisfies the schedule. Must handle leap years (Feb 29!), month-end rollovers (31st), and raise `ValueError` if a schedule is impossible (e.g., `0 0 31 2 *` Feb 31!).
   - `next_runs(after: datetime, count: int) -> list[datetime]`: returns the next `count` datetimes.
"""

from __future__ import annotations

from datetime import datetime


class CronSyntaxError(ValueError):
    pass


class CronSchedule:
    def __init__(self, expr: str) -> None:
        raise NotImplementedError

    def matches(self, dt: datetime) -> bool:
        raise NotImplementedError

    def next_run(self, after: datetime) -> datetime:
        raise NotImplementedError

    def next_runs(self, after: datetime, count: int) -> list[datetime]:
        raise NotImplementedError
''',
    "tests/test_smoke.py": '''from datetime import datetime
import unittest
from cron_dsl.schedule import CronSchedule


class SmokeTests(unittest.TestCase):
    def test_hourly(self):
        sched = CronSchedule("@hourly")
        nxt = sched.next_run(datetime(2026, 5, 1, 10, 15))
        self.assertEqual(nxt, datetime(2026, 5, 1, 11, 0))
''',
}

_T6_HIDDEN = {
    "_hidden_eval/test_eval_cron.py": '''from datetime import datetime, timezone
import unittest
from cron_dsl.schedule import CronSchedule, CronSyntaxError


class HiddenCronEval(unittest.TestCase):
    def test_01_macros(self):
        self.assertEqual(CronSchedule("@daily").next_run(datetime(2026, 1, 1, 0, 0)), datetime(2026, 1, 2, 0, 0))
        self.assertEqual(CronSchedule("@weekly").next_run(datetime(2026, 1, 1, 12, 0)), datetime(2026, 1, 4, 0, 0))  # Sunday
        self.assertEqual(CronSchedule("@monthly").next_run(datetime(2026, 1, 15, 0, 0)), datetime(2026, 2, 1, 0, 0))
        self.assertEqual(CronSchedule("@yearly").next_run(datetime(2026, 1, 1, 0, 0)), datetime(2027, 1, 1, 0, 0))

    def test_02_strictly_greater_with_seconds(self):
        s = CronSchedule("15 10 * * *")
        self.assertEqual(s.next_run(datetime(2026, 5, 1, 10, 14, 59)), datetime(2026, 5, 1, 10, 15, 0))
        self.assertEqual(s.next_run(datetime(2026, 5, 1, 10, 15, 0)), datetime(2026, 5, 2, 10, 15, 0))
        self.assertEqual(s.next_run(datetime(2026, 5, 1, 10, 15, 1)), datetime(2026, 5, 2, 10, 15, 0))

    def test_03_named_months_and_days_and_sunday_7(self):
        s = CronSchedule("30 9 * JAN,dec sun")
        self.assertTrue(s.matches(datetime(2026, 1, 4, 9, 30)))  # Sun Jan 4 2026
        self.assertFalse(s.matches(datetime(2026, 1, 5, 9, 30)))  # Mon
        s7 = CronSchedule("0 8 * * 7")
        self.assertTrue(s7.matches(datetime(2026, 1, 4, 8, 0)))

    def test_04_dom_and_dow_union_semantics(self):
        # 15th of month OR Mondays!
        s = CronSchedule("0 9 15 * MON")
        # 2026-06-15 is Monday (both), 2026-06-08 is Monday (dow only), 2026-07-15 is Wednesday (dom only)
        self.assertTrue(s.matches(datetime(2026, 6, 8, 9, 0)))
        self.assertTrue(s.matches(datetime(2026, 6, 15, 9, 0)))
        self.assertTrue(s.matches(datetime(2026, 7, 15, 9, 0)))
        self.assertFalse(s.matches(datetime(2026, 6, 9, 9, 0)))

    def test_05_steps_and_start_step_syntax(self):
        s = CronSchedule("5/20 2-6/2 * * *")
        runs = s.next_runs(datetime(2026, 3, 1, 0, 0), 6)
        self.assertEqual(runs, [
            datetime(2026, 3, 1, 2, 5),
            datetime(2026, 3, 1, 2, 25),
            datetime(2026, 3, 1, 2, 45),
            datetime(2026, 3, 1, 4, 5),
            datetime(2026, 3, 1, 4, 25),
            datetime(2026, 3, 1, 4, 45),
        ])

    def test_06_leap_year_feb_29(self):
        s = CronSchedule("0 0 29 2 *")
        self.assertEqual(s.next_run(datetime(2025, 1, 1, 0, 0)), datetime(2028, 2, 29, 0, 0))
        self.assertEqual(s.next_run(datetime(2028, 2, 29, 0, 0)), datetime(2032, 2, 29, 0, 0))

    def test_07_month_end_31_skips_short_months(self):
        s = CronSchedule("0 12 31 * *")
        runs = s.next_runs(datetime(2026, 1, 31, 12, 0), 3)
        self.assertEqual(runs, [
            datetime(2026, 3, 31, 12, 0),
            datetime(2026, 5, 31, 12, 0),
            datetime(2026, 7, 31, 12, 0),
        ])

    def test_08_impossible_date_raises_value_error(self):
        s = CronSchedule("0 0 31 2 *")
        with self.assertRaises(ValueError):
            s.next_run(datetime(2026, 1, 1, 0, 0))

    def test_09_preserves_tzinfo(self):
        s = CronSchedule("0 0 * * *")
        nxt = s.next_run(datetime(2026, 5, 1, 12, 0, tzinfo=timezone.utc))
        self.assertEqual(nxt.tzinfo, timezone.utc)

    def test_10_syntax_validation_errors(self):
        bad = [
            "", "* * * *", "* * * * * *", "@unknown",
            "60 * * * *", "* 24 * * *", "* * 0 * *", "* * 32 * *",
            "* * * 13 *", "* * * * 8", "10-5 * * * *", "*/0 * * * *",
            "*/-2 * * * *", "1,,2 * * * *", ",1 * * * *", "1, * * * *",
            "abc * * * *",
        ]
        for expr in bad:
            with self.subTest(expr=expr):
                with self.assertRaises(CronSyntaxError):
                    CronSchedule(expr)

    def test_11_dow_range_with_names_and_wrap_guard(self):
        s = CronSchedule("0 9 * * MON-FRI")
        self.assertTrue(s.matches(datetime(2026, 1, 5, 9, 0)))   # Mon
        self.assertTrue(s.matches(datetime(2026, 1, 9, 9, 0)))   # Fri
        self.assertFalse(s.matches(datetime(2026, 1, 10, 9, 0))) # Sat
        self.assertFalse(s.matches(datetime(2026, 1, 4, 9, 0)))  # Sun
''',
}


NATIVE_TASKS: dict[str, NativeTask] = {
    "session-replay-engine": NativeTask(
        id="native/session-replay-engine",
        label="Debugging · eventos tardíos, splits y watermarks (Python)",
        category="Debugging & Concurrencia",
        runtime="python",
        summary="15 tests ocultos: deduplicación, eventos fuera de orden, merges/splits por logout, watermarks multi-fuente, heartbeats y snapshot JSON.",
        prompt=(
            "Fix and complete `engine/sessions.py` so `SessionAggregator` fulfills every requirement "
            "documented in its class docstring (deduplication, gap-based merging, late/out-of-order events, "
            "logout boundary splitting without merging past logout, multi-source watermarks & allowed lateness, "
            "heartbeat bridging without standalone heartbeat-only sessions, deterministic sorting, and JSON snapshot/restore).\n"
            "Run `python -m unittest` to verify your changes and add thorough unit tests if helpful."
        ),
        workspace_files=_T1_WORKSPACE,
        hidden_files=_T1_HIDDEN,
        test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
    ),
    "billing-proration-engine": NativeTask(
        id="native/billing-proration-engine",
        label="Feature desde spec · facturación, prorrateo y cupones (Node.js)",
        category="Lógica de negocio",
        runtime="node",
        summary="14 tests ocultos: centavos enteros half-up, stacking/topes de cupones, prorrateo upgrade/downgrade, notas de crédito e idempotencia.",
        prompt=(
            "Implement `BillingEngine` in `src/billing.mjs` following every rule in `SPEC.md` "
            "(integer cents with symmetric half-up rounding, coupon stacking & per-coupon caps, "
            "mid-cycle upgrade/downgrade proration with credit notes & customer credit balances, "
            "multi-change cycles, renewal, and strict idempotency).\n"
            "Verify with `node --test` and make sure all edge cases are covered."
        ),
        workspace_files=_T2_WORKSPACE,
        hidden_files=_T2_HIDDEN,
        test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/billing.eval.test.mjs"),
    ),
    "legacy-pipeline-refactor": NativeTask(
        id="native/legacy-pipeline-refactor",
        label="Refactor · pipeline legado con bugs latentes (Python)",
        category="Refactor & Arquitectura",
        runtime="python",
        summary="12 tests ocultos: atomicidad/rollback de stock, aislamiento mutable, precisión Decimal half-up, prioridad FIFO, idempotencia y validación.",
        prompt=(
            "Refactor `pipeline/processor.py` and fix all latent production bugs listed in its module docstring "
            "(atomic per-order stock reservation/rollback including duplicate SKU lines, mutable default/tag isolation, "
            "Decimal ROUND_HALF_UP arithmetic, priority descending + stable FIFO batch ordering, order_id idempotency, "
            "per-order validation without crashing the batch, immutable audit log).\n"
            "Preserve the public exports (`Inventory`, `OrderProcessor`, `process_batch`) and verify with `python -m unittest`."
        ),
        workspace_files=_T3_WORKSPACE,
        hidden_files=_T3_HIDDEN,
        test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
    ),
    "graph-index-speedup": NativeTask(
        id="native/graph-index-speedup",
        label="Optimización · motor de grafos y caminos mínimos ≥30× (Python)",
        category="Rendimiento & Algoritmos",
        runtime="python",
        summary="6 suites ocultas: exactitud en ciclos/cero-peso/multi-aristas/borrado dinámico, Tarjan/Kosaraju SCC y benchmark de 180 nodos (< 0,15 s).",
        prompt=(
            "Optimize `GraphIndex` in `graph_engine/queries.py` using only the Python standard library "
            "(no external packages) so batch shortest-path queries and strongly connected components run "
            "orders of magnitude faster (< 0.15s for 120 batch queries + SCCs on a 180-node / 720-edge graph), "
            "while preserving 100% exactness across duplicate edges (keep min weight), dynamic `remove_edge`, "
            "zero-weight edges, cycles, disconnected components, and unknown nodes.\n"
            "Verify correctness and performance with `python -m unittest`."
        ),
        workspace_files=_T4_WORKSPACE,
        hidden_files=_T4_HIDDEN,
        test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
    ),
    "mini-api-bugfix": NativeTask(
        id="native/mini-api-bugfix",
        label="Debugging multi-archivo · servicio API con caché y router (Node.js)",
        category="Debugging multi-archivo",
        runtime="node",
        summary="10 tests ocultos: precedencia de rutas estáticas, TTL/LRU, invalidación de caché, decoding URI, filtros numéricos y mutación defensiva.",
        prompt=(
            "Diagnose and fix all interconnected bugs across `src/cache.mjs`, `src/router.mjs`, `src/query.mjs`, and `src/service.mjs` "
            "(TTL expiration, LRU recency & in-place update without wrong eviction, prefix invalidation, static route precedence over `:params`, "
            "URI decoding for params and query values including `+` and `=`, numeric price filtering, cache invalidation on writes, "
            "and defensive cloning so mutating response bodies cannot poison the cache).\n"
            "Verify with `node --test`."
        ),
        workspace_files=_T5_WORKSPACE,
        hidden_files=_T5_HIDDEN,
        test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/api.eval.test.mjs"),
    ),
    "cron-dsl-compiler": NativeTask(
        id="native/cron-dsl-compiler",
        label="Parser & TDD · compilador Cron y scheduler estricto (Python)",
        category="Parser & Casos borde",
        runtime="python",
        summary="11 suites ocultas: macros, nombres de mes/día, unión DOM/DOW de Vixie-cron, años bisiestos (29 feb), fin de mes, tzinfo y 17 casos inválidos.",
        prompt=(
            "Implement `CronSchedule` and `CronSyntaxError` in `cron_dsl/schedule.py` adhering strictly to every rule "
            "in the module docstring (5-field syntax, macros, named months/days, Sunday=0 and 7, ranges/steps/lists, "
            "strict validation raising `CronSyntaxError`, Vixie-cron DOM/DOW union semantics, leap years, month-end rollover, "
            "impossible dates like Feb 31 raising `ValueError`, and `tzinfo` preservation).\n"
            "Verify with `python -m unittest`."
        ),
        workspace_files=_T6_WORKSPACE,
        hidden_files=_T6_HIDDEN,
        test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
    ),
}


def _register_large_native_tasks() -> None:
    from .tasks_extreme import EXTREME_NATIVE_TASKS
    from .tasks_large import LARGE_NATIVE_TASKS

    for registry in (LARGE_NATIVE_TASKS, EXTREME_NATIVE_TASKS):
        for key, spec in registry.items():
            NATIVE_TASKS[key] = NativeTask(
                id=spec.id,
                label=spec.label,
                category=spec.category,
                runtime=spec.runtime,
                summary=spec.summary,
                prompt=spec.prompt,
                workspace_files=spec.workspace_files,
                hidden_files=spec.hidden_files,
                test_command=spec.test_command,
            )


_register_large_native_tasks()


def stage_native_workspace(task_key: str, work_dir: Path) -> NativeTask:
    """Write ONLY the agent-visible workspace files for a native task into `work_dir`."""
    if task_key not in NATIVE_TASKS:
        raise ValueError(f"Tarea nativa desconocida: {task_key}")
    task = NATIVE_TASKS[task_key]
    work_dir.mkdir(parents=True, exist_ok=True)
    for rel, content in task.workspace_files.items():
        target = (work_dir / rel).resolve()
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content, encoding="utf-8", newline="\n")
    return task


def inject_hidden_tests(task: NativeTask, work_dir: Path) -> None:
    """Write the hidden evaluation suite into `work_dir` AFTER the agent has finished."""
    for rel, content in task.hidden_files.items():
        target = (work_dir / rel).resolve()
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content, encoding="utf-8", newline="\n")
