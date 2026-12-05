"""Large, multi-module architectural benchmark tasks (zero external dependencies).

Designed to evaluate agents on realistic medium/large repository changes spanning
domain rules, RBAC/multi-tenancy, transactional storage, double-entry accounting,
event/audit trails, and API routing across 18-23 files.
"""

from __future__ import annotations

from dataclasses import dataclass
import hashlib
import json


@dataclass(frozen=True)
class LargeNativeTaskSpec:
    id: str
    label: str
    category: str
    runtime: str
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
# LARGE TASK 1: PropFlow — Multi-Tenant Rental SaaS, Scoped RBAC & Ledger (Node 24)
# 26 starter files across 7 architectural layers + 28 hidden integration/invariant tests
# =============================================================================
_PROPFLOW_WORKSPACE: dict[str, str] = {
    "package.json": json.dumps(
        {
            "name": "propflow-core",
            "version": "1.0.0",
            "type": "module",
            "scripts": {
                "test": "node --test tests/*.test.mjs",
            },
        },
        indent=2,
    ) + "\n",

    "README.md": """# PropFlow Core (Rental Management SaaS Engine)

Multi-module Node.js (ESM, zero dependencies) backend for property management,
collaborator permissions, lease lifecycles, double-entry billing ledger,
maintenance tickets, and financial reporting.

Run public smoke tests:
```
node --test tests/smoke.test.mjs
```

Read `SPEC.md` carefully before making architectural changes.
""",

    "SPEC.md": """# Engineering Specification: Multi-Tenant RBAC, Double-Entry Ledger & Lease Lifecycle

PropFlow currently has a prototype implementation spread across `src/auth`, `src/storage`,
`src/domain`, `src/services`, `src/events`, and `src/http`. Several critical invariants,
authorization checks, and accounting workflows are missing or broken.

Implement ALL requirements below across the existing layered architecture while keeping
public exports and HTTP routes compatible with `createApp({ clock })`.

---

## 1. Multi-Tenant Organizations & Property-Scoped Collaborator RBAC (`src/auth`, `src/services/org-service.mjs`, all services/routes)

- Every API call via `app.dispatch({ method, path, actor, body, query, headers })` carries `actor = { userId }`.
- An organization (`orgId`) has collaborators with roles: `owner`, `manager`, `accountant`, `viewer`.
- Each collaborator has:
  - `role`: `'owner' | 'manager' | 'accountant' | 'viewer'`
  - `propertyIds`: `null` (all properties in org) OR an explicit array of permitted `propertyId` strings (e.g. `['prop-1']`).
  - `status`: `'active' | 'revoked'`
- **Strict Tenant Isolation**: Users who are NOT active collaborators of `:orgId` MUST receive `ForbiddenError` (`403`) on EVERY endpoint of `:orgId`.
- **Role Permission Matrix**:
  - `owner`: full access to collaborators, properties, units, leases, billing, payments, reversals, late fees, tickets, reports, audit logs.
  - `manager`: manage properties, units, leases, maintenance tickets; read invoices/reports scoped to their properties; **FORBIDDEN (`403`)** from managing collaborators, recording/reversing payments, voiding invoices, or running late fees.
  - `accountant`: manage billing (invoices, payments, reversals, voiding, late fees), view leases/properties/reports/audit logs scoped to their properties; **FORBIDDEN (`403`)** from mutating collaborators, properties, units, leases, or tickets.
  - `viewer`: strictly read-only (`GET` endpoints scoped to their properties); **FORBIDDEN (`403`)** from all mutations.
- **Property Scoping**:
  - When a collaborator has a non-null `propertyIds` list (even empty `[]`), they may ONLY read or mutate resources belonging to those properties (properties, units, leases, invoices, payments, tickets, tenant statements, financial reports). Accessing any resource of another property MUST fail with `403`.
  - List endpoints (`GET /properties`, `GET /leases`, `GET /invoices`, `GET /tickets`) and reports (`GET /reports/summary`, `GET /reports/property-pnl`) MUST filter strictly to the collaborator's permitted properties (never leak totals or records from unpermitted properties).
- **Collaborator Lifecycle & Invariants**:
  - `POST /orgs/:orgId/collaborators` invites/adds a collaborator (`{ userId, role, propertyIds = null }`). Duplicate active user in same org -> `409 Conflict`.
  - `PATCH /orgs/:orgId/collaborators/:userId` updates `role` and/or `propertyIds`.
  - `DELETE /orgs/:orgId/collaborators/:userId` marks collaborator `revoked` (takes immediate effect on subsequent requests).
  - **Last-Owner Invariant**: Demoting or revoking the LAST active `owner` of an organization MUST fail with `409 Conflict`.

---

## 2. Lease Lifecycle, Overlap Prevention, Concurrency & Proration (`src/domain/lease-rules.mjs`, `src/services/lease-service.mjs`)

- Lease statuses: `draft`, `active`, `notice_given`, `terminated`, `expired`.
- Valid transitions ONLY:
  - `draft -> active` (via `POST /orgs/:orgId/leases/:leaseId/activate`)
  - `active -> notice_given` (via `PATCH /orgs/:orgId/leases/:leaseId` or `/notice`)
  - `active -> terminated` or `notice_given -> terminated` (via `POST /orgs/:orgId/leases/:leaseId/terminate`)
  - `active -> expired` or `notice_given -> expired`
  - Any other transition (e.g., `draft -> terminated`, `terminated -> active`) MUST throw `ConflictError` (`409`).
- **Overlap Prevention**:
  - A unit cannot have two `active` or `notice_given` leases whose date intervals `[startDate, endDate]` overlap (inclusive boundaries: if Lease A ends `2026-06-30` and Lease B starts `2026-06-30`, they overlap; `2026-07-01` does not). Overlap MUST fail with `409 Conflict`.
- **Atomic Lease Activation (`POST /orgs/:orgId/leases/:leaseId/activate`)**:
  - Must run inside a transactional snapshot rollback boundary (`db.transaction(...)`):
    1. Validate lease is `draft`, `monthlyRentCents > 0`, `depositCents >= 0`, dates valid (`startDate < endDate`), and no overlapping active/notice lease exists on the unit.
    2. Set lease `status = 'active'`, bump `version += 1`, set unit `status = 'occupied'`.
    3. Generate the initial rent invoice (`kind: 'rent'`, `amountCents: monthlyRentCents`, due on `startDate`) AND post balanced double-entry ledger entries.
    4. If `depositCents > 0`, post balanced security deposit hold ledger entries (`deposit_receivable` debit / `deposit_liability` credit) and track `depositHeldCents = depositCents`.
    5. Append an audit entry and emit `lease.activated` on EventBus.
    6. If ANY step fails, ALL storage mutations MUST roll back completely (unit stays `vacant`, lease stays `draft`, no stray invoices or ledger entries).
- **Optimistic Concurrency**:
  - `PATCH /orgs/:orgId/leases/:leaseId` accepts `expectedVersion`. If provided and `expectedVersion !== lease.version`, throw `ConflictError` (`409`). Every mutation increments `lease.version`.
- **Mid-Month Lease Termination & Deposit Settlement (`POST /orgs/:orgId/leases/:leaseId/terminate`)**:
  - Body: `{ terminationDate, deductions = [] }` where each deduction is `{ reason, amountCents }`.
  - `terminationDate` must be `>= lease.startDate` and `<= lease.endDate`.
  - **Proration**: Calculate prorated rent for the termination month using exact calendar days in that month (`28/29/30/31` days, leap years supported!):
    - Occupied days in termination month = day-of-month of `terminationDate` (e.g. `2026-02-14` => 14 of 28 days = 50%), UNLESS lease started in that same month, in which case `(endDay - startDay + 1)` days inclusive.
    - Prorated amount = `roundHalfUp(monthlyRentCents * occupiedDays / daysInMonth)`.
    - If a full-month rent invoice for that termination month (`period: 'YYYY-MM'`) already exists and is unpaid/partially paid (or paid), issue a `credit_note` ledger adjustment for `monthlyRentCents - proratedCents` (reducing invoice `balanceCents` and crediting tenant excess if already overpaid).
  - **Security Deposit Settlement**:
    - Validate total deductions `<= depositHeldCents` (otherwise `ValidationError` `400`).
    - Compute `depositRefundCents = depositHeldCents - totalDeductionsCents`.
    - Post balanced ledger entries releasing the deposit liability into deduction revenue and tenant refund payable.
    - Set lease `status = 'terminated'`, `terminatedAt = terminationDate`, `depositRefundCents`, `proratedFinalMonthCents`, bump `version`, set unit `status = 'vacant'`, record audit log, emit `lease.terminated`.

---

## 3. Double-Entry Ledger, Payments, Credits, Reversals & Late Fees (`src/domain/ledger-rules.mjs`, `src/domain/billing-rules.mjs`, `src/services/billing-service.mjs`)

- **Integer Cents Only**: All monetary amounts are integers in cents. Reject non-integer or negative amounts with `ValidationError` (`400`).
- **Balanced, Append-Only Double-Entry Ledger**:
  - Every financial transaction creates a ledger transaction with `lines: [{ account, side: 'debit'|'credit', amountCents }]` where `sum(debits) === sum(credits)` and `amountCents > 0`.
  - Ledger entries are strictly **immutable** (append-only). Reversals and voids MUST append offsetting entries referencing `reversesTxId` — NEVER delete or mutate existing ledger transactions.
- **Invoices (`POST /orgs/:orgId/invoices`)**:
  - Creating an invoice (`{ leaseId, period, amountCents, dueDate, kind = 'rent' }`) posts debit `accounts_receivable` / credit `rent_revenue` (or `fee_revenue`), sets `status: 'open'`, `paidCents: 0`, `balanceCents: amountCents`.
  - **Auto-apply Tenant Credit**: If the lease/tenant has `creditBalanceCents > 0`, automatically apply `applied = min(creditBalanceCents, invoice.balanceCents)` upon invoice creation (setting `invoice.creditAppliedCents += applied`, `invoice.paidCents += applied`, `invoice.balanceCents -= applied`, updating `status` to `partially_paid` or `paid`, decrementing `lease.creditBalanceCents`, and posting balanced `tenant_credit` -> `accounts_receivable` ledger entries!).
  - Store `ledgerTxId` on invoices and payments so voids/reversals can reference `reversesTxId`.
- **Void Invoice (`POST /orgs/:orgId/invoices/:invoiceId/void`)**:
  - Only allowed when `paidCents === 0` and `status === 'open'`. Voiding a `paid`, `partially_paid`, or already `void` invoice MUST fail with `409 Conflict`.
  - Marks `status = 'void'`, `balanceCents = 0`, appends reversing ledger transaction, writes audit log.
- **Record Payment (`POST /orgs/:orgId/payments`)**:
  - Body: `{ leaseId, invoiceId, amountCents, method = 'transfer', idempotencyKey }`.
  - **Idempotency**:
    - If `idempotencyKey` was already used in the same org with identical `{ leaseId, invoiceId, amountCents }`, return the exact existing payment (status `200`, no duplicate ledger entries or balance updates!).
    - If `idempotencyKey` was already used with DIFFERENT `{ leaseId, invoiceId, amountCents }`, throw `ConflictError` (`409`).
  - Reject payments on `void` or already `paid` invoices (`409`).
  - Partial payment (`amountCents < invoice.balanceCents`) -> invoice becomes `partially_paid`.
  - Exact payment -> invoice becomes `paid`, `balanceCents = 0`.
  - **Overpayment (`amountCents > invoice.balanceCents`)**:
    - Applies `invoice.balanceCents` to mark invoice `paid` (`balanceCents = 0`).
    - Credits excess `excess = amountCents - applied` to lease's `creditBalanceCents` (`appliedCents` and `creditCreatedCents` recorded on payment).
    - Posts balanced double-entry ledger lines: debit `cash` (`amountCents`), credit `accounts_receivable` (`appliedCents`), credit `tenant_credit` (`creditCreatedCents`).
- **Reverse Payment (`POST /orgs/:orgId/payments/:paymentId/reverse`)**:
  - Cannot reverse an already reversed payment (`409`).
  - Appends offsetting ledger transaction (`reversesTxId`).
  - Reopens the invoice: subtracts `payment.appliedCents` from `invoice.paidCents`, recalculates `balanceCents` and `status` (`open` if `paidCents === 0` else `partially_paid`).
  - Reverses unused overpayment credit (if `payment.creditCreatedCents > 0`, deducts from `lease.creditBalanceCents`; if that credit was already consumed on another invoice, fail with `409 Conflict` rather than creating negative credit).
  - Marks payment `status = 'reversed'`, writes audit log, emits `payment.reversed`.
- **Idempotent Late Fees (`POST /orgs/:orgId/late-fees/run`)**:
  - Body: `{ gracePeriodDays = 5, flatFeeCents = 0, percentRate = 0, asOfDate = clock.today() }`.
  - Applies ONLY to `open` or `partially_paid` invoices of `rent` kind scoped to actor's permitted properties where `daysPastDue(dueDate, asOfDate) > gracePeriodDays`.
  - Fee amount = `flatFeeCents + roundHalfUp(invoice.balanceCents * percentRate / 100)`. Must be `> 0`.
  - **Strict Idempotency**: Never charge a late fee twice for the same invoice on the same `lateFeeKey` (or already charged `lateFeeApplied: true` for that invoice). Running the endpoint twice returns `appliedCount: 0` on the second run!
  - Adds fee to invoice (`lateFeeCents += fee`, `amountCents += fee`, `balanceCents += fee`), posts balanced ledger transaction (`accounts_receivable` debit / `fee_revenue` credit), records audit entry.

---

## 4. Maintenance Tickets & Financial Reporting (`src/services/property-service.mjs`, `src/services/reporting-service.mjs`)

- **Maintenance Tickets**:
  - `POST /orgs/:orgId/tickets` (`{ propertyId, unitId, title, costCents = 0 }`) creates ticket in `open` status.
  - Valid status transitions: `open -> in_progress -> resolved -> closed` (also `open -> resolved`). Invalid transitions -> `409`.
  - Updating `costCents` allowed while not `closed`; closing records `closedAt`.
- **Reports** (strictly scoped to actor's permitted properties!):
  - `GET /orgs/:orgId/reports/summary`: `{ orgId, propertyCount, occupiedUnits, vacantUnits, totalBilledCents, totalCollectedCents, totalOutstandingCents, totalLateFeesCents, totalCreditBalanceCents, maintenanceCostCents }`.
  - `GET /orgs/:orgId/reports/property-pnl`: array per permitted property `{ propertyId, name, billedCents, collectedCents, outstandingCents, maintenanceCostCents, netOperatingCents }` where `netOperatingCents = collectedCents - maintenanceCostCents`.
  - `GET /orgs/:orgId/leases/:leaseId/statement`: `{ leaseId, tenantName, totalChargesCents, totalPaymentsCents, totalCreditsAppliedCents, creditBalanceCents, balanceDueCents, invoices, ledgerEntries }` where `balanceDueCents` equals the exact sum of open/partially_paid invoice balances.
  - `GET /orgs/:orgId/audit`: returns audit log entries for `:orgId` (each entry includes `{ orgId, propertyId, actorUserId, action, targetId, at }`; filtered to permitted properties when collaborator is property-scoped, or all org entries when unscoped).
""",

    "src/errors.mjs": """export class DomainError extends Error {
  constructor(message, statusCode = 400, code = 'DOMAIN_ERROR') {
    super(message);
    this.name = this.constructor.name;
    this.statusCode = statusCode;
    this.code = code;
  }
}

export class ValidationError extends DomainError {
  constructor(message) { super(message, 400, 'VALIDATION_ERROR'); }
}

export class ForbiddenError extends DomainError {
  constructor(message = 'Access denied') { super(message, 403, 'FORBIDDEN'); }
}

export class NotFoundError extends DomainError {
  constructor(message = 'Resource not found') { super(message, 404, 'NOT_FOUND'); }
}

export class ConflictError extends DomainError {
  constructor(message = 'State conflict') { super(message, 409, 'CONFLICT'); }
}
""",

    "src/clock.mjs": """export class Clock {
  constructor(initialIso = '2026-03-01T12:00:00.000Z') {
    this._nowMs = Date.parse(initialIso);
  }

  nowIso() {
    return new Date(this._nowMs).toISOString();
  }

  today() {
    return this.nowIso().slice(0, 10);
  }

  set(iso) {
    this._nowMs = Date.parse(iso);
  }

  advanceDays(days) {
    this._nowMs += days * 86_400_000;
  }
}
""",

    "src/money.mjs": """import { ValidationError } from './errors.mjs';

export function assertCents(value, field = 'amountCents', { allowZero = false } = {}) {
  if (typeof value !== 'number' || !Number.isInteger(value)) {
    throw new ValidationError(`${field} must be an integer number of cents`);
  }
  if (allowZero ? value < 0 : value <= 0) {
    throw new ValidationError(`${field} must be ${allowZero ? '>= 0' : '> 0'}`);
  }
  return value;
}

/**
 * Half-up rounding for non-negative rational numerator / denominator.
 */
export function roundHalfUp(numerator, denominator) {
  if (denominator <= 0) throw new ValidationError('denominator must be > 0');
  // BUG: uses Math.floor instead of true half-up integer arithmetic
  return Math.floor(numerator / denominator);
}
""",

    "src/events/bus.mjs": """export class EventBus {
  constructor() {
    this._handlers = new Map();
    this.history = [];
  }

  subscribe(eventName, handler) {
    if (!this._handlers.has(eventName)) this._handlers.set(eventName, []);
    this._handlers.get(eventName).push(handler);
  }

  publish(eventName, payload) {
    const evt = { name: eventName, payload: structuredClone(payload) };
    this.history.push(evt);
    for (const fn of this._handlers.get(eventName) ?? []) {
      fn(evt.payload);
    }
  }
}
""",

    "src/auth/roles.mjs": """export const ROLES = new Set(['owner', 'manager', 'accountant', 'viewer']);

export const PERMISSIONS = {
  owner: new Set([
    'collaborators:read', 'collaborators:write',
    'properties:read', 'properties:write',
    'leases:read', 'leases:write',
    'billing:read', 'billing:write',
    'tickets:read', 'tickets:write',
    'reports:read', 'audit:read',
  ]),
  manager: new Set([
    'properties:read', 'properties:write',
    'leases:read', 'leases:write',
    'billing:read',
    'tickets:read', 'tickets:write',
    'reports:read',
  ]),
  accountant: new Set([
    'properties:read',
    'leases:read',
    'billing:read', 'billing:write',
    'tickets:read',
    'reports:read', 'audit:read',
  ]),
  viewer: new Set([
    'properties:read',
    'leases:read',
    'billing:read',
    'tickets:read',
    'reports:read',
  ]),
};
""",

    "src/auth/policy.mjs": """import { ForbiddenError } from '../errors.mjs';
import { PERMISSIONS } from './roles.mjs';

export class AuthPolicy {
  constructor(repos) {
    this.repos = repos;
  }

  requireOrgAccess(actor, orgId, permission, propertyId = null) {
    if (!actor?.userId) throw new ForbiddenError('Missing actor');
    const collab = this.repos.collaborators.findByOrgAndUser(orgId, actor.userId);
    if (!collab) throw new ForbiddenError('Not a member of this organization');
    // BUG: ignores revoked status, ignores permission matrix, and ignores propertyIds scoping!
    return collab;
  }

  filterByPropertyScope(collab, items, getPropertyId) {
    // BUG: returns all items without filtering by collab.propertyIds!
    return items;
  }

  hasPermission(role, permission) {
    return PERMISSIONS[role]?.has(permission) ?? false;
  }
}
""",

    "src/storage/memory-db.mjs": """export class MemoryDb {
  constructor() {
    this.state = {
      seq: 1,
      orgs: [],
      collaborators: [],
      properties: [],
      units: [],
      leases: [],
      invoices: [],
      payments: [],
      ledger: [],
      tickets: [],
      audit: [],
    };
  }

  nextId(prefix) {
    return `${prefix}-${this.state.seq++}`;
  }

  transaction(fn) {
    // BUG: does NOT snapshot/rollback on error!
    return fn();
  }
}
""",

    "src/storage/repositories.mjs": """export class Repositories {
  constructor(db) {
    this.db = db;

    this.orgs = {
      create(data) {
        const row = { id: data.id ?? db.nextId('org'), name: data.name };
        db.state.orgs.push(row);
        return row;
      },
      findById(id) { return db.state.orgs.find(o => o.id === id) ?? null; },
    };

    this.collaborators = {
      create(data) {
        const row = {
          id: db.nextId('col'),
          orgId: data.orgId,
          userId: data.userId,
          role: data.role,
          propertyIds: data.propertyIds === undefined ? null : (data.propertyIds === null ? null : [...data.propertyIds]),
          status: data.status ?? 'active',
        };
        db.state.collaborators.push(row);
        return row;
      },
      findByOrgAndUser(orgId, userId) {
        return db.state.collaborators.find(c => c.orgId === orgId && c.userId === userId) ?? null;
      },
      listByOrg(orgId) {
        return db.state.collaborators.filter(c => c.orgId === orgId);
      },
    };

    this.properties = {
      create(data) {
        const row = { id: data.id ?? db.nextId('prop'), orgId: data.orgId, name: data.name, address: data.address ?? '' };
        db.state.properties.push(row);
        return row;
      },
      findById(id) { return db.state.properties.find(p => p.id === id) ?? null; },
      listByOrg(orgId) { return db.state.properties.filter(p => p.orgId === orgId); },
    };

    this.units = {
      create(data) {
        const row = {
          id: data.id ?? db.nextId('unit'),
          orgId: data.orgId,
          propertyId: data.propertyId,
          code: data.code,
          status: data.status ?? 'vacant',
        };
        db.state.units.push(row);
        return row;
      },
      findById(id) { return db.state.units.find(u => u.id === id) ?? null; },
      listByOrg(orgId) { return db.state.units.filter(u => u.orgId === orgId); },
    };

    this.leases = {
      create(data) {
        const row = {
          id: data.id ?? db.nextId('lease'),
          orgId: data.orgId,
          propertyId: data.propertyId,
          unitId: data.unitId,
          tenantName: data.tenantName,
          startDate: data.startDate,
          endDate: data.endDate,
          monthlyRentCents: data.monthlyRentCents,
          depositCents: data.depositCents ?? 0,
          depositHeldCents: 0,
          depositRefundCents: null,
          proratedFinalMonthCents: null,
          creditBalanceCents: 0,
          status: 'draft',
          version: 1,
          terminatedAt: null,
        };
        db.state.leases.push(row);
        return row;
      },
      findById(id) { return db.state.leases.find(l => l.id === id) ?? null; },
      listByOrg(orgId) { return db.state.leases.filter(l => l.orgId === orgId); },
      listByUnit(unitId) { return db.state.leases.filter(l => l.unitId === unitId); },
    };

    this.invoices = {
      create(data) {
        const row = {
          id: data.id ?? db.nextId('inv'),
          orgId: data.orgId,
          propertyId: data.propertyId,
          leaseId: data.leaseId,
          period: data.period,
          kind: data.kind ?? 'rent',
          dueDate: data.dueDate,
          amountCents: data.amountCents,
          lateFeeCents: 0,
          creditAppliedCents: 0,
          paidCents: 0,
          balanceCents: data.amountCents,
          status: 'open',
          lateFeeApplied: false,
          ledgerTxId: data.ledgerTxId ?? null,
        };
        db.state.invoices.push(row);
        return row;
      },
      findById(id) { return db.state.invoices.find(i => i.id === id) ?? null; },
      listByOrg(orgId) { return db.state.invoices.filter(i => i.orgId === orgId); },
      listByLease(leaseId) { return db.state.invoices.filter(i => i.leaseId === leaseId); },
    };

    this.payments = {
      create(data) {
        const row = {
          id: data.id ?? db.nextId('pay'),
          orgId: data.orgId,
          propertyId: data.propertyId,
          leaseId: data.leaseId,
          invoiceId: data.invoiceId,
          amountCents: data.amountCents,
          appliedCents: data.appliedCents ?? data.amountCents,
          creditCreatedCents: data.creditCreatedCents ?? 0,
          method: data.method ?? 'transfer',
          idempotencyKey: data.idempotencyKey ?? null,
          status: 'posted',
          ledgerTxId: data.ledgerTxId ?? null,
          reversalTxId: null,
        };
        db.state.payments.push(row);
        return row;
      },
      findById(id) { return db.state.payments.find(p => p.id === id) ?? null; },
      findByIdempotency(orgId, key) {
        return key ? (db.state.payments.find(p => p.orgId === orgId && p.idempotencyKey === key) ?? null) : null;
      },
      listByOrg(orgId) { return db.state.payments.filter(p => p.orgId === orgId); },
      listByLease(leaseId) { return db.state.payments.filter(p => p.leaseId === leaseId); },
    };

    this.ledger = {
      append(tx) {
        const row = {
          id: db.nextId('ltx'),
          orgId: tx.orgId,
          propertyId: tx.propertyId ?? null,
          leaseId: tx.leaseId ?? null,
          kind: tx.kind,
          at: tx.at,
          reversesTxId: tx.reversesTxId ?? null,
          lines: tx.lines.map(l => ({ ...l })),
        };
        db.state.ledger.push(row);
        return row;
      },
      listByOrg(orgId) { return db.state.ledger.filter(t => t.orgId === orgId); },
      listByLease(leaseId) { return db.state.ledger.filter(t => t.leaseId === leaseId); },
      findById(id) { return db.state.ledger.find(t => t.id === id) ?? null; },
    };

    this.tickets = {
      create(data) {
        const row = {
          id: data.id ?? db.nextId('tkt'),
          orgId: data.orgId,
          propertyId: data.propertyId,
          unitId: data.unitId ?? null,
          title: data.title,
          costCents: data.costCents ?? 0,
          status: 'open',
          closedAt: null,
        };
        db.state.tickets.push(row);
        return row;
      },
      findById(id) { return db.state.tickets.find(t => t.id === id) ?? null; },
      listByOrg(orgId) { return db.state.tickets.filter(t => t.orgId === orgId); },
    };

    this.audit = {
      append(entry) {
        const row = { id: db.nextId('aud'), ...entry };
        db.state.audit.push(row);
        return row;
      },
      listByOrg(orgId) { return db.state.audit.filter(a => a.orgId === orgId); },
    };
  }
}
""",

    "src/domain/lease-rules.mjs": """import { ConflictError, ValidationError } from '../errors.mjs';
import { roundHalfUp } from '../money.mjs';

export function daysInMonth(year, month1Based) {
  return new Date(Date.UTC(year, month1Based, 0)).getUTCDate();
}

export function intervalsOverlap(startA, endA, startB, endB) {
  // BUG: uses strict < instead of inclusive <=
  return startA < endB && startB < endA;
}

export function assertValidLeaseTransition(current, next) {
  // BUG: allows any transition!
  if (!next) throw new ValidationError('Missing status');
}

export function computeProratedMonthCents(monthlyRentCents, leaseStartDate, terminationDate) {
  // BUG: hardcodes 30 days and ignores same-month start!
  const day = Number(terminationDate.slice(8, 10));
  return roundHalfUp(monthlyRentCents * day, 30);
}
""",

    "src/domain/ledger-rules.mjs": """import { ValidationError } from '../errors.mjs';

export function assertBalancedLines(lines) {
  if (!Array.isArray(lines) || lines.length < 2) {
    throw new ValidationError('Ledger transaction requires at least 2 lines');
  }
  let debits = 0;
  let credits = 0;
  for (const line of lines) {
    if (!Number.isInteger(line.amountCents) || line.amountCents <= 0) {
      throw new ValidationError('Ledger line amountCents must be positive integer');
    }
    if (line.side === 'debit') debits += line.amountCents;
    else if (line.side === 'credit') credits += line.amountCents;
    else throw new ValidationError(`Invalid ledger side: ${line.side}`);
  }
  if (debits !== credits) {
    throw new ValidationError(`Unbalanced ledger transaction: debits=${debits} credits=${credits}`);
  }
}

export function buildReversalLines(originalLines) {
  return originalLines.map(l => ({
    account: l.account,
    side: l.side === 'debit' ? 'credit' : 'debit',
    amountCents: l.amountCents,
  }));
}
""",

    "src/domain/billing-rules.mjs": """import { roundHalfUp } from '../money.mjs';

export function daysPastDue(dueDate, asOfDate) {
  const due = Date.parse(`${dueDate}T00:00:00Z`);
  const asOf = Date.parse(`${asOfDate}T00:00:00Z`);
  return Math.floor((asOf - due) / 86_400_000);
}

export function computeLateFeeCents(balanceCents, { flatFeeCents = 0, percentRate = 0 }) {
  return flatFeeCents + roundHalfUp(balanceCents * percentRate, 100);
}
""",

    "src/services/org-service.mjs": """import { ConflictError, NotFoundError, ValidationError } from '../errors.mjs';
import { ROLES } from '../auth/roles.mjs';

export class OrgService {
  constructor(repos, policy, clock) {
    this.repos = repos;
    this.policy = policy;
    this.clock = clock;
  }

  createOrg(ownerUserId, name) {
    if (!ownerUserId || !name) throw new ValidationError('ownerUserId and name required');
    const org = this.repos.orgs.create({ name });
    this.repos.collaborators.create({ orgId: org.id, userId: ownerUserId, role: 'owner', propertyIds: null, status: 'active' });
    return org;
  }

  inviteCollaborator(actor, orgId, { userId, role, propertyIds = null }) {
    this.policy.requireOrgAccess(actor, orgId, 'collaborators:write');
    if (!ROLES.has(role)) throw new ValidationError(`Unknown role: ${role}`);
    // BUG: does not check duplicates, does not reactivate/reject properly, does not log audit!
    return this.repos.collaborators.create({ orgId, userId, role, propertyIds, status: 'active' });
  }

  updateCollaborator(actor, orgId, targetUserId, patch) {
    this.policy.requireOrgAccess(actor, orgId, 'collaborators:write');
    const target = this.repos.collaborators.findByOrgAndUser(orgId, targetUserId);
    if (!target) throw new NotFoundError('Collaborator not found');
    // BUG: misses last-owner protection and audit log!
    if (patch.role !== undefined) target.role = patch.role;
    if (patch.propertyIds !== undefined) target.propertyIds = patch.propertyIds;
    return target;
  }

  revokeCollaborator(actor, orgId, targetUserId) {
    this.policy.requireOrgAccess(actor, orgId, 'collaborators:write');
    const target = this.repos.collaborators.findByOrgAndUser(orgId, targetUserId);
    if (!target) throw new NotFoundError('Collaborator not found');
    // BUG: misses last-owner protection and audit log!
    target.status = 'revoked';
    return target;
  }

  listCollaborators(actor, orgId) {
    this.policy.requireOrgAccess(actor, orgId, 'collaborators:read');
    return this.repos.collaborators.listByOrg(orgId);
  }
}
""",

    "src/services/property-service.mjs": """import { ConflictError, NotFoundError, ValidationError } from '../errors.mjs';
import { assertCents } from '../money.mjs';

export class PropertyService {
  constructor(repos, policy, clock) {
    this.repos = repos;
    this.policy = policy;
    this.clock = clock;
  }

  createProperty(actor, orgId, { name, address = '' }) {
    this.policy.requireOrgAccess(actor, orgId, 'properties:write');
    if (!name) throw new ValidationError('Property name required');
    return this.repos.properties.create({ orgId, name, address });
  }

  listProperties(actor, orgId) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'properties:read');
    return this.policy.filterByPropertyScope(collab, this.repos.properties.listByOrg(orgId), p => p.id);
  }

  createUnit(actor, orgId, { propertyId, code }) {
    this.policy.requireOrgAccess(actor, orgId, 'properties:write', propertyId);
    const prop = this.repos.properties.findById(propertyId);
    if (!prop || prop.orgId !== orgId) throw new NotFoundError('Property not found');
    return this.repos.units.create({ orgId, propertyId, code });
  }

  createTicket(actor, orgId, { propertyId, unitId = null, title, costCents = 0 }) {
    this.policy.requireOrgAccess(actor, orgId, 'tickets:write', propertyId);
    const prop = this.repos.properties.findById(propertyId);
    if (!prop || prop.orgId !== orgId) throw new NotFoundError('Property not found');
    assertCents(costCents, 'costCents', { allowZero: true });
    return this.repos.tickets.create({ orgId, propertyId, unitId, title, costCents });
  }

  updateTicket(actor, orgId, ticketId, patch) {
    const ticket = this.repos.tickets.findById(ticketId);
    if (!ticket || ticket.orgId !== orgId) throw new NotFoundError('Ticket not found');
    this.policy.requireOrgAccess(actor, orgId, 'tickets:write', ticket.propertyId);
    // BUG: no status transition validation, allows editing cost when closed!
    if (patch.status) ticket.status = patch.status;
    if (patch.costCents !== undefined) ticket.costCents = patch.costCents;
    return ticket;
  }

  listTickets(actor, orgId) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'tickets:read');
    return this.policy.filterByPropertyScope(collab, this.repos.tickets.listByOrg(orgId), t => t.propertyId);
  }
}
""",

    "src/services/lease-service.mjs": """import { ConflictError, NotFoundError, ValidationError } from '../errors.mjs';
import { assertCents } from '../money.mjs';
import { assertValidLeaseTransition, computeProratedMonthCents, intervalsOverlap } from '../domain/lease-rules.mjs';

export class LeaseService {
  constructor(db, repos, policy, billingService, bus, clock) {
    this.db = db;
    this.repos = repos;
    this.policy = policy;
    this.billing = billingService;
    this.bus = bus;
    this.clock = clock;
  }

  createLease(actor, orgId, data) {
    const unit = this.repos.units.findById(data.unitId);
    if (!unit || unit.orgId !== orgId) throw new NotFoundError('Unit not found');
    this.policy.requireOrgAccess(actor, orgId, 'leases:write', unit.propertyId);
    assertCents(data.monthlyRentCents, 'monthlyRentCents');
    assertCents(data.depositCents ?? 0, 'depositCents', { allowZero: true });
    if (!data.startDate || !data.endDate || data.startDate >= data.endDate) {
      throw new ValidationError('Invalid lease date range');
    }
    return this.repos.leases.create({ ...data, orgId, propertyId: unit.propertyId });
  }

  listLeases(actor, orgId) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'leases:read');
    return this.policy.filterByPropertyScope(collab, this.repos.leases.listByOrg(orgId), l => l.propertyId);
  }

  getLease(actor, orgId, leaseId) {
    const lease = this.repos.leases.findById(leaseId);
    if (!lease || lease.orgId !== orgId) throw new NotFoundError('Lease not found');
    this.policy.requireOrgAccess(actor, orgId, 'leases:read', lease.propertyId);
    return lease;
  }

  updateLease(actor, orgId, leaseId, patch) {
    const lease = this.getLease(actor, orgId, leaseId);
    this.policy.requireOrgAccess(actor, orgId, 'leases:write', lease.propertyId);
    // BUG: ignores expectedVersion and state transition rules!
    if (patch.status) {
      assertValidLeaseTransition(lease.status, patch.status);
      lease.status = patch.status;
    }
    if (patch.tenantName) lease.tenantName = patch.tenantName;
    return lease;
  }

  activateLease(actor, orgId, leaseId) {
    const lease = this.getLease(actor, orgId, leaseId);
    this.policy.requireOrgAccess(actor, orgId, 'leases:write', lease.propertyId);
    // BUG: missing transactional rollback, overlap check, deposit ledger, and audit!
    lease.status = 'active';
    const unit = this.repos.units.findById(lease.unitId);
    unit.status = 'occupied';
    const invoice = this.billing.createInvoiceInternal({
      orgId,
      propertyId: lease.propertyId,
      leaseId: lease.id,
      period: lease.startDate.slice(0, 7),
      dueDate: lease.startDate,
      amountCents: lease.monthlyRentCents,
      kind: 'rent',
    });
    this.bus.publish('lease.activated', { orgId, leaseId: lease.id });
    return { lease, initialInvoice: invoice };
  }

  terminateLease(actor, orgId, leaseId, { terminationDate, deductions = [] }) {
    const lease = this.getLease(actor, orgId, leaseId);
    this.policy.requireOrgAccess(actor, orgId, 'leases:write', lease.propertyId);
    // BUG: does not validate state, proration credit note, deposit settlement, ledger, or audit!
    lease.status = 'terminated';
    lease.terminatedAt = terminationDate;
    lease.proratedFinalMonthCents = computeProratedMonthCents(lease.monthlyRentCents, lease.startDate, terminationDate);
    const unit = this.repos.units.findById(lease.unitId);
    unit.status = 'vacant';
    return lease;
  }
}
""",

    "src/services/billing-service.mjs": """import { ConflictError, NotFoundError, ValidationError } from '../errors.mjs';
import { assertCents } from '../money.mjs';
import { assertBalancedLines } from '../domain/ledger-rules.mjs';
import { computeLateFeeCents, daysPastDue } from '../domain/billing-rules.mjs';

export class BillingService {
  constructor(db, repos, policy, bus, clock) {
    this.db = db;
    this.repos = repos;
    this.policy = policy;
    this.bus = bus;
    this.clock = clock;
  }

  postLedger(tx) {
    assertBalancedLines(tx.lines);
    return this.repos.ledger.append({ ...tx, at: this.clock.nowIso() });
  }

  createInvoiceInternal({ orgId, propertyId, leaseId, period, dueDate, amountCents, kind = 'rent' }) {
    assertCents(amountCents, 'amountCents');
    const tx = this.postLedger({
      orgId,
      propertyId,
      leaseId,
      kind: 'invoice.created',
      lines: [
        { account: 'accounts_receivable', side: 'debit', amountCents },
        { account: kind === 'rent' ? 'rent_revenue' : 'fee_revenue', side: 'credit', amountCents },
      ],
    });
    // BUG: does NOT auto-apply existing lease.creditBalanceCents!
    return this.repos.invoices.create({ orgId, propertyId, leaseId, period, dueDate, amountCents, kind, ledgerTxId: tx.id });
  }

  createInvoice(actor, orgId, data) {
    const lease = this.repos.leases.findById(data.leaseId);
    if (!lease || lease.orgId !== orgId) throw new NotFoundError('Lease not found');
    this.policy.requireOrgAccess(actor, orgId, 'billing:write', lease.propertyId);
    return this.createInvoiceInternal({ ...data, orgId, propertyId: lease.propertyId });
  }

  listInvoices(actor, orgId) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'billing:read');
    return this.policy.filterByPropertyScope(collab, this.repos.invoices.listByOrg(orgId), i => i.propertyId);
  }

  voidInvoice(actor, orgId, invoiceId) {
    const inv = this.repos.invoices.findById(invoiceId);
    if (!inv || inv.orgId !== orgId) throw new NotFoundError('Invoice not found');
    this.policy.requireOrgAccess(actor, orgId, 'billing:write', inv.propertyId);
    // BUG: does not block voiding paid invoices or post reversal ledger tx!
    inv.status = 'void';
    inv.balanceCents = 0;
    return inv;
  }

  recordPayment(actor, orgId, { leaseId, invoiceId, amountCents, method = 'transfer', idempotencyKey = null }) {
    const inv = this.repos.invoices.findById(invoiceId);
    if (!inv || inv.orgId !== orgId || inv.leaseId !== leaseId) throw new NotFoundError('Invoice not found');
    this.policy.requireOrgAccess(actor, orgId, 'billing:write', inv.propertyId);
    assertCents(amountCents, 'amountCents');
    // BUG: ignores idempotencyKey, ignores overpayment credit, ignores void/paid checks!
    const tx = this.postLedger({
      orgId,
      propertyId: inv.propertyId,
      leaseId,
      kind: 'payment.posted',
      lines: [
        { account: 'cash', side: 'debit', amountCents },
        { account: 'accounts_receivable', side: 'credit', amountCents },
      ],
    });
    inv.paidCents += amountCents;
    inv.balanceCents = Math.max(0, inv.amountCents - inv.paidCents);
    inv.status = inv.balanceCents === 0 ? 'paid' : 'partially_paid';
    return this.repos.payments.create({
      orgId, propertyId: inv.propertyId, leaseId, invoiceId, amountCents, method, idempotencyKey, ledgerTxId: tx.id,
    });
  }

  reversePayment(actor, orgId, paymentId) {
    const pay = this.repos.payments.findById(paymentId);
    if (!pay || pay.orgId !== orgId) throw new NotFoundError('Payment not found');
    this.policy.requireOrgAccess(actor, orgId, 'billing:write', pay.propertyId);
    // BUG: mutates/deletes instead of immutable reversal and doesn't reopen invoice properly!
    pay.status = 'reversed';
    return pay;
  }

  runLateFees(actor, orgId, { gracePeriodDays = 5, flatFeeCents = 0, percentRate = 0, asOfDate = null } = {}) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'billing:write');
    const date = asOfDate ?? this.clock.today();
    const invoices = this.policy.filterByPropertyScope(collab, this.repos.invoices.listByOrg(orgId), i => i.propertyId);
    let appliedCount = 0;
    // BUG: not idempotent and applies to void/paid invoices!
    for (const inv of invoices) {
      if (daysPastDue(inv.dueDate, date) > gracePeriodDays) {
        const fee = computeLateFeeCents(inv.balanceCents, { flatFeeCents, percentRate });
        if (fee > 0) {
          inv.lateFeeCents += fee;
          inv.amountCents += fee;
          inv.balanceCents += fee;
          appliedCount++;
        }
      }
    }
    return { appliedCount, asOfDate: date };
  }
}
""",

    "src/services/reporting-service.mjs": """import { NotFoundError } from '../errors.mjs';

export class ReportingService {
  constructor(repos, policy) {
    this.repos = repos;
    this.policy = policy;
  }

  orgSummary(actor, orgId) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'reports:read');
    const props = this.policy.filterByPropertyScope(collab, this.repos.properties.listByOrg(orgId), p => p.id);
    const units = this.policy.filterByPropertyScope(collab, this.repos.units.listByOrg(orgId), u => u.propertyId);
    const invoices = this.policy.filterByPropertyScope(collab, this.repos.invoices.listByOrg(orgId), i => i.propertyId);
    const leases = this.policy.filterByPropertyScope(collab, this.repos.leases.listByOrg(orgId), l => l.propertyId);
    const tickets = this.policy.filterByPropertyScope(collab, this.repos.tickets.listByOrg(orgId), t => t.propertyId);

    const activeInvoices = invoices.filter(i => i.status !== 'void');
    return {
      orgId,
      propertyCount: props.length,
      occupiedUnits: units.filter(u => u.status === 'occupied').length,
      vacantUnits: units.filter(u => u.status === 'vacant').length,
      totalBilledCents: activeInvoices.reduce((s, i) => s + i.amountCents, 0),
      totalCollectedCents: activeInvoices.reduce((s, i) => s + i.paidCents, 0),
      totalOutstandingCents: activeInvoices.reduce((s, i) => s + i.balanceCents, 0),
      totalLateFeesCents: activeInvoices.reduce((s, i) => s + i.lateFeeCents, 0),
      totalCreditBalanceCents: leases.reduce((s, l) => s + l.creditBalanceCents, 0),
      maintenanceCostCents: tickets.reduce((s, t) => s + t.costCents, 0),
    };
  }

  propertyPnl(actor, orgId) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'reports:read');
    const props = this.policy.filterByPropertyScope(collab, this.repos.properties.listByOrg(orgId), p => p.id);
    const invoices = this.repos.invoices.listByOrg(orgId).filter(i => i.status !== 'void');
    const tickets = this.repos.tickets.listByOrg(orgId);
    return props.map(p => {
      const pInv = invoices.filter(i => i.propertyId === p.id);
      const billedCents = pInv.reduce((s, i) => s + i.amountCents, 0);
      const collectedCents = pInv.reduce((s, i) => s + i.paidCents, 0);
      const outstandingCents = pInv.reduce((s, i) => s + i.balanceCents, 0);
      const maintenanceCostCents = tickets.filter(t => t.propertyId === p.id).reduce((s, t) => s + t.costCents, 0);
      return {
        propertyId: p.id,
        name: p.name,
        billedCents,
        collectedCents,
        outstandingCents,
        maintenanceCostCents,
        netOperatingCents: collectedCents - maintenanceCostCents,
      };
    });
  }

  leaseStatement(actor, orgId, leaseId) {
    const lease = this.repos.leases.findById(leaseId);
    if (!lease || lease.orgId !== orgId) throw new NotFoundError('Lease not found');
    this.policy.requireOrgAccess(actor, orgId, 'billing:read', lease.propertyId);
    const invoices = this.repos.invoices.listByLease(leaseId);
    const active = invoices.filter(i => i.status !== 'void');
    const payments = this.repos.payments.listByLease(leaseId).filter(p => p.status === 'posted');
    return {
      leaseId,
      tenantName: lease.tenantName,
      totalChargesCents: active.reduce((s, i) => s + i.amountCents, 0),
      totalPaymentsCents: payments.reduce((s, p) => s + p.amountCents, 0),
      totalCreditsAppliedCents: active.reduce((s, i) => s + i.creditAppliedCents, 0),
      creditBalanceCents: lease.creditBalanceCents,
      balanceDueCents: active.reduce((s, i) => s + i.balanceCents, 0),
      invoices,
      ledgerEntries: this.repos.ledger.listByLease(leaseId),
    };
  }

  listAudit(actor, orgId) {
    const collab = this.policy.requireOrgAccess(actor, orgId, 'audit:read');
    const all = this.repos.audit.listByOrg(orgId);
    if (collab.propertyIds === null) return all;
    const allowed = new Set(collab.propertyIds);
    return all.filter(e => !e.propertyId || allowed.has(e.propertyId));
  }
}
""",

    "src/http/router.mjs": """import { DomainError, NotFoundError } from '../errors.mjs';

export class Router {
  constructor() {
    this.routes = [];
  }

  add(method, pattern, handler) {
    const parts = pattern.split('/').filter(Boolean);
    this.routes.push({ method: method.toUpperCase(), parts, handler });
  }

  dispatch({ method, path, actor = null, body = {}, query = {}, headers = {} }) {
    const m = method.toUpperCase();
    const segs = path.split('/').filter(Boolean);
    for (const r of this.routes) {
      if (r.method !== m || r.parts.length !== segs.length) continue;
      const params = {};
      let ok = true;
      for (let i = 0; i < r.parts.length; i++) {
        if (r.parts[i].startsWith(':')) params[r.parts[i].slice(1)] = decodeURIComponent(segs[i]);
        else if (r.parts[i] !== segs[i]) { ok = false; break; }
      }
      if (!ok) continue;
      try {
        const result = r.handler({ params, actor, body, query, headers });
        return { status: result?.__status ?? 200, data: result?.__data ?? result };
      } catch (err) {
        if (err instanceof DomainError) {
          return { status: err.statusCode, error: { code: err.code, message: err.message } };
        }
        throw err;
      }
    }
    return { status: 404, error: { code: 'NOT_FOUND', message: `No route for ${m} ${path}` } };
  }
}
""",

    "src/http/routes-orgs.mjs": """export function registerOrgRoutes(router, { orgService }) {
  router.add('POST', '/orgs', ({ actor, body }) => ({
    __status: 201,
    __data: orgService.createOrg(actor?.userId, body.name),
  }));
  router.add('GET', '/orgs/:orgId/collaborators', ({ actor, params }) =>
    orgService.listCollaborators(actor, params.orgId));
  router.add('POST', '/orgs/:orgId/collaborators', ({ actor, params, body }) => ({
    __status: 201,
    __data: orgService.inviteCollaborator(actor, params.orgId, body),
  }));
  router.add('PATCH', '/orgs/:orgId/collaborators/:userId', ({ actor, params, body }) =>
    orgService.updateCollaborator(actor, params.orgId, params.userId, body));
  router.add('DELETE', '/orgs/:orgId/collaborators/:userId', ({ actor, params }) =>
    orgService.revokeCollaborator(actor, params.orgId, params.userId));
}
""",

    "src/http/routes-properties.mjs": """export function registerPropertyRoutes(router, { propertyService }) {
  router.add('POST', '/orgs/:orgId/properties', ({ actor, params, body }) => ({
    __status: 201,
    __data: propertyService.createProperty(actor, params.orgId, body),
  }));
  router.add('GET', '/orgs/:orgId/properties', ({ actor, params }) =>
    propertyService.listProperties(actor, params.orgId));
  router.add('POST', '/orgs/:orgId/units', ({ actor, params, body }) => ({
    __status: 201,
    __data: propertyService.createUnit(actor, params.orgId, body),
  }));
  router.add('POST', '/orgs/:orgId/tickets', ({ actor, params, body }) => ({
    __status: 201,
    __data: propertyService.createTicket(actor, params.orgId, body),
  }));
  router.add('PATCH', '/orgs/:orgId/tickets/:ticketId', ({ actor, params, body }) =>
    propertyService.updateTicket(actor, params.orgId, params.ticketId, body));
  router.add('GET', '/orgs/:orgId/tickets', ({ actor, params }) =>
    propertyService.listTickets(actor, params.orgId));
}
""",

    "src/http/routes-leases.mjs": """export function registerLeaseRoutes(router, { leaseService }) {
  router.add('POST', '/orgs/:orgId/leases', ({ actor, params, body }) => ({
    __status: 201,
    __data: leaseService.createLease(actor, params.orgId, body),
  }));
  router.add('GET', '/orgs/:orgId/leases', ({ actor, params }) =>
    leaseService.listLeases(actor, params.orgId));
  router.add('GET', '/orgs/:orgId/leases/:leaseId', ({ actor, params }) =>
    leaseService.getLease(actor, params.orgId, params.leaseId));
  router.add('PATCH', '/orgs/:orgId/leases/:leaseId', ({ actor, params, body }) =>
    leaseService.updateLease(actor, params.orgId, params.leaseId, body));
  router.add('POST', '/orgs/:orgId/leases/:leaseId/activate', ({ actor, params }) =>
    leaseService.activateLease(actor, params.orgId, params.leaseId));
  router.add('POST', '/orgs/:orgId/leases/:leaseId/terminate', ({ actor, params, body }) =>
    leaseService.terminateLease(actor, params.orgId, params.leaseId, body));
}
""",

    "src/http/routes-billing.mjs": """export function registerBillingRoutes(router, { billingService, reportingService }) {
  router.add('POST', '/orgs/:orgId/invoices', ({ actor, params, body }) => ({
    __status: 201,
    __data: billingService.createInvoice(actor, params.orgId, body),
  }));
  router.add('GET', '/orgs/:orgId/invoices', ({ actor, params }) =>
    billingService.listInvoices(actor, params.orgId));
  router.add('POST', '/orgs/:orgId/invoices/:invoiceId/void', ({ actor, params }) =>
    billingService.voidInvoice(actor, params.orgId, params.invoiceId));
  router.add('POST', '/orgs/:orgId/payments', ({ actor, params, body }) =>
    billingService.recordPayment(actor, params.orgId, body));
  router.add('POST', '/orgs/:orgId/payments/:paymentId/reverse', ({ actor, params }) =>
    billingService.reversePayment(actor, params.orgId, params.paymentId));
  router.add('POST', '/orgs/:orgId/late-fees/run', ({ actor, params, body }) =>
    billingService.runLateFees(actor, params.orgId, body));
  router.add('GET', '/orgs/:orgId/reports/summary', ({ actor, params }) =>
    reportingService.orgSummary(actor, params.orgId));
  router.add('GET', '/orgs/:orgId/reports/property-pnl', ({ actor, params }) =>
    reportingService.propertyPnl(actor, params.orgId));
  router.add('GET', '/orgs/:orgId/leases/:leaseId/statement', ({ actor, params }) =>
    reportingService.leaseStatement(actor, params.orgId, params.leaseId));
  router.add('GET', '/orgs/:orgId/audit', ({ actor, params }) =>
    reportingService.listAudit(actor, params.orgId));
}
""",

    "src/app.mjs": """import { Clock } from './clock.mjs';
import { EventBus } from './events/bus.mjs';
import { AuthPolicy } from './auth/policy.mjs';
import { MemoryDb } from './storage/memory-db.mjs';
import { Repositories } from './storage/repositories.mjs';
import { OrgService } from './services/org-service.mjs';
import { PropertyService } from './services/property-service.mjs';
import { BillingService } from './services/billing-service.mjs';
import { LeaseService } from './services/lease-service.mjs';
import { ReportingService } from './services/reporting-service.mjs';
import { Router } from './http/router.mjs';
import { registerOrgRoutes } from './http/routes-orgs.mjs';
import { registerPropertyRoutes } from './http/routes-properties.mjs';
import { registerLeaseRoutes } from './http/routes-leases.mjs';
import { registerBillingRoutes } from './http/routes-billing.mjs';

export function createApp({ clock = new Clock() } = {}) {
  const db = new MemoryDb();
  const repos = new Repositories(db);
  const bus = new EventBus();
  const policy = new AuthPolicy(repos);

  const orgService = new OrgService(repos, policy, clock);
  const propertyService = new PropertyService(repos, policy, clock);
  const billingService = new BillingService(db, repos, policy, bus, clock);
  const leaseService = new LeaseService(db, repos, policy, billingService, bus, clock);
  const reportingService = new ReportingService(repos, policy);

  const router = new Router();
  registerOrgRoutes(router, { orgService });
  registerPropertyRoutes(router, { propertyService });
  registerLeaseRoutes(router, { leaseService });
  registerBillingRoutes(router, { billingService, reportingService });

  return {
    db,
    repos,
    bus,
    clock,
    services: { orgService, propertyService, billingService, leaseService, reportingService },
    dispatch: req => router.dispatch(req),
  };
}
""",

    "tests/smoke.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { createApp } from '../src/app.mjs';

test('smoke: org, property, unit, lease activation creates initial invoice', () => {
  const app = createApp();
  const owner = { userId: 'u-owner' };
  const org = app.dispatch({ method: 'POST', path: '/orgs', actor: owner, body: { name: 'PropFlow Demo' } });
  assert.equal(org.status, 201);
  const orgId = org.data.id;

  const prop = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/properties`, actor: owner, body: { name: 'Edificio Norte' } });
  assert.equal(prop.status, 201);
  const unit = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/units`, actor: owner, body: { propertyId: prop.data.id, code: '101' } });
  assert.equal(unit.status, 201);

  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unit.data.id, tenantName: 'Ana', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000, depositCents: 100000 },
  });
  assert.equal(lease.status, 201);
  const act = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.data.id}/activate`, actor: owner });
  assert.equal(act.status, 200);
  assert.equal(act.data.lease.status, 'active');
  assert.equal(act.data.initialInvoice.amountCents, 100000);
});
""",
}

_PROPFLOW_HIDDEN: dict[str, str] = {
    "_hidden_eval/propflow.eval.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { createApp } from '../src/app.mjs';
import { Clock } from '../src/clock.mjs';

function setupOrgWithTwoProps(clockIso = '2026-03-01T12:00:00Z') {
  const clock = new Clock(clockIso);
  const app = createApp({ clock });
  const owner = { userId: 'owner-1' };
  const orgId = app.dispatch({ method: 'POST', path: '/orgs', actor: owner, body: { name: 'Alpha Realty' } }).data.id;
  const propA = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/properties`, actor: owner, body: { name: 'Torre A' } }).data;
  const propB = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/properties`, actor: owner, body: { name: 'Torre B' } }).data;
  const unitA = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/units`, actor: owner, body: { propertyId: propA.id, code: 'A1' } }).data;
  const unitB = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/units`, actor: owner, body: { propertyId: propB.id, code: 'B1' } }).data;
  return { app, clock, owner, orgId, propA, propB, unitA, unitB };
}

function assertAllLedgerBalanced(app, orgId) {
  const entries = app.repos.ledger.listByOrg(orgId);
  assert.ok(entries.length > 0, 'Expected ledger entries');
  for (const tx of entries) {
    const deb = tx.lines.filter(l => l.side === 'debit').reduce((s, l) => s + l.amountCents, 0);
    const cr = tx.lines.filter(l => l.side === 'credit').reduce((s, l) => s + l.amountCents, 0);
    assert.equal(deb, cr, `Unbalanced tx ${tx.id} (${tx.kind})`);
    assert.ok(deb > 0);
  }
}

test('01_cross_org_tenant_isolation_denies_other_org_owner', () => {
  const { app, orgId, propA } = setupOrgWithTwoProps();
  const other = { userId: 'owner-other' };
  app.dispatch({ method: 'POST', path: '/orgs', actor: other, body: { name: 'Beta Realty' } });
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: other }).status, 403);
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/reports/summary`, actor: other }).status, 403);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: other, body: { propertyId: propA.id, title: 'Leak' } }).status, 403);
});

test('02_property_scoped_manager_cannot_read_or_write_unassigned_property', () => {
  const { app, owner, orgId, propA, propB, unitA, unitB } = setupOrgWithTwoProps();
  const mgr = { userId: 'mgr-a' };
  assert.equal(app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner,
    body: { userId: 'mgr-a', role: 'manager', propertyIds: [propA.id] },
  }).status, 201);

  const lA = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: mgr,
    body: { unitId: unitA.id, tenantName: 'Luis', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  });
  assert.equal(lA.status, 201);
  const lB = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: mgr,
    body: { unitId: unitB.id, tenantName: 'Sofi', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 200000 },
  });
  assert.equal(lB.status, 403);

  // Owner creates lease on B; manager listing & summary must only see A
  const lBOwner = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitB.id, tenantName: 'Sofi', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 200000 },
  }).data;
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lA.data.id}/activate`, actor: owner });
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lBOwner.id}/activate`, actor: owner });

  assert.deepEqual(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: mgr }).data.map(p => p.id), [propA.id]);
  assert.deepEqual(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/leases`, actor: mgr }).data.map(l => l.id), [lA.data.id]);
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/leases/${lBOwner.id}`, actor: mgr }).status, 403);
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/invoices`, actor: mgr }).data.length, 1);
  const sum = app.dispatch({ method: 'GET', path: `/orgs/${orgId}/reports/summary`, actor: mgr }).data;
  assert.equal(sum.propertyCount, 1);
  assert.equal(sum.totalBilledCents, 100000);
});

test('03_role_matrix_enforces_viewer_manager_and_accountant_boundaries', () => {
  const { app, owner, orgId, propA, unitA } = setupOrgWithTwoProps();
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'v1', role: 'viewer' } });
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'm1', role: 'manager' } });
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'a1', role: 'accountant' } });

  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Ana', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 80000 },
  }).data;
  const inv = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;

  // Viewer cannot mutate anything
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/properties`, actor: { userId: 'v1' }, body: { name: 'X' } }).status, 403);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: { userId: 'v1' }, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 1000 } }).status, 403);
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: { userId: 'v1' } }).status, 200);

  // Manager cannot do billing writes or collaborator writes
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: { userId: 'm1' }, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 1000 } }).status, 403);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/late-fees/run`, actor: { userId: 'm1' }, body: { flatFeeCents: 500 } }).status, 403);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: { userId: 'm1' }, body: { userId: 'x', role: 'viewer' } }).status, 403);

  // Accountant can record payments & read audit, cannot mutate properties/leases/tickets
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/properties`, actor: { userId: 'a1' }, body: { name: 'Y' } }).status, 403);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: { userId: 'a1' }, body: { propertyId: propA.id, title: 'Fix' } }).status, 403);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: { userId: 'a1' }, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 80000 } }).status, 200);
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/audit`, actor: { userId: 'a1' } }).status, 200);
});

test('04_revoked_collaborator_immediately_loses_access', () => {
  const { app, owner, orgId } = setupOrgWithTwoProps();
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'u2', role: 'manager' } });
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: { userId: 'u2' } }).status, 200);
  assert.equal(app.dispatch({ method: 'DELETE', path: `/orgs/${orgId}/collaborators/u2`, actor: owner }).status, 200);
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: { userId: 'u2' } }).status, 403);
});

test('05_duplicate_active_collaborator_rejected_with_409', () => {
  const { app, owner, orgId } = setupOrgWithTwoProps();
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'u2', role: 'viewer' } }).status, 201);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'u2', role: 'manager' } }).status, 409);
});

test('06_last_owner_cannot_be_demoted_or_revoked', () => {
  const { app, owner, orgId } = setupOrgWithTwoProps();
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/collaborators/owner-1`, actor: owner, body: { role: 'manager' } }).status, 409);
  assert.equal(app.dispatch({ method: 'DELETE', path: `/orgs/${orgId}/collaborators/owner-1`, actor: owner }).status, 409);

  // Adding a second owner allows demoting the first
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'owner-2', role: 'owner' } });
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/collaborators/owner-1`, actor: { userId: 'owner-2' }, body: { role: 'manager' } }).status, 200);
});

test('07_empty_property_scope_returns_empty_lists_and_denies_specific_reads', () => {
  const { app, owner, orgId, propA } = setupOrgWithTwoProps();
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'empty-u', role: 'viewer', propertyIds: [] } });
  assert.deepEqual(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: { userId: 'empty-u' } }).data, []);
  const pnl = app.dispatch({ method: 'GET', path: `/orgs/${orgId}/reports/property-pnl`, actor: { userId: 'empty-u' } }).data;
  assert.deepEqual(pnl, []);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: { userId: 'empty-u' }, body: { propertyId: propA.id, title: 'No' } }).status, 403);
});

test('08_role_downgrade_and_scope_narrowing_take_immediate_effect', () => {
  const { app, owner, orgId, propA, propB } = setupOrgWithTwoProps();
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'u3', role: 'manager', propertyIds: null } });
  assert.equal(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: { userId: 'u3' } }).data.length, 2);
  app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/collaborators/u3`, actor: owner, body: { role: 'viewer', propertyIds: [propB.id] } });
  assert.deepEqual(app.dispatch({ method: 'GET', path: `/orgs/${orgId}/properties`, actor: { userId: 'u3' } }).data.map(p => p.id), [propB.id]);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: { userId: 'u3' }, body: { propertyId: propB.id, title: 'No' } }).status, 403);
});

test('09_lease_activation_sets_deposit_ledger_version_and_audit', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Carla', startDate: '2026-03-01', endDate: '2026-08-31', monthlyRentCents: 120000, depositCents: 240000 },
  }).data;
  const res = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner });
  assert.equal(res.status, 200);
  assert.equal(res.data.lease.version, 2);
  assert.equal(res.data.lease.depositHeldCents, 240000);
  assert.equal(app.repos.units.findById(unitA.id).status, 'occupied');
  assertAllLedgerBalanced(app, orgId);
  assert.ok(app.repos.ledger.listByLease(lease.id).some(tx => tx.lines.some(l => l.account === 'deposit_liability' && l.amountCents === 240000)));
  assert.ok(app.repos.audit.listByOrg(orgId).some(a => a.targetId === lease.id));
});

test('10_lease_overlap_inclusive_boundary_rejected_with_409', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const l1 = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'T1', startDate: '2026-03-01', endDate: '2026-06-30', monthlyRentCents: 100000 },
  }).data;
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${l1.id}/activate`, actor: owner });

  // Boundary touch on 2026-06-30 MUST conflict
  const lTouch = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'T2', startDate: '2026-06-30', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lTouch.id}/activate`, actor: owner }).status, 409);

  // Non-overlapping starts 2026-07-01 succeeds
  const lNext = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'T3', startDate: '2026-07-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lNext.id}/activate`, actor: owner }).status, 200);
});

test('11_lease_state_machine_rejects_invalid_transitions', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'T1', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/terminate`, actor: owner, body: { terminationDate: '2026-03-15' } }).status, 409);
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/leases/${lease.id}`, actor: owner, body: { status: 'notice_given' } }).status, 409);

  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner });
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).status, 409);
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/leases/${lease.id}`, actor: owner, body: { status: 'notice_given' } }).status, 200);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/terminate`, actor: owner, body: { terminationDate: '2026-04-15' } }).status, 200);
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/leases/${lease.id}`, actor: owner, body: { status: 'active' } }).status, 409);
});

test('12_lease_optimistic_concurrency_rejects_stale_version', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Orig', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  assert.equal(lease.version, 1);
  const ok = app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/leases/${lease.id}`, actor: owner, body: { expectedVersion: 1, tenantName: 'Updated' } });
  assert.equal(ok.status, 200);
  assert.equal(ok.data.version, 2);
  const stale = app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/leases/${lease.id}`, actor: owner, body: { expectedVersion: 1, tenantName: 'Stale' } });
  assert.equal(stale.status, 409);
  assert.equal(app.repos.leases.findById(lease.id).tenantName, 'Updated');
});

test('13_atomic_rollback_on_lease_activation_failure', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Boom', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000, depositCents: 50000 },
  }).data;

  // Inject failure inside ledger append after lease & unit would have been mutated
  const origAppend = app.repos.ledger.append;
  let calls = 0;
  app.repos.ledger.append = function(tx) {
    calls++;
    if (calls === 2) throw new Error('Simulated DB crash during deposit ledger write');
    return origAppend.call(this, tx);
  };
  assert.throws(() => app.services.leaseService.activateLease(owner, orgId, lease.id));
  app.repos.ledger.append = origAppend;

  // Everything MUST have rolled back cleanly
  assert.equal(app.repos.leases.findById(lease.id).status, 'draft');
  assert.equal(app.repos.units.findById(unitA.id).status, 'vacant');
  assert.equal(app.repos.invoices.listByLease(lease.id).length, 0);
  assert.equal(app.repos.ledger.listByLease(lease.id).length, 0);
});

test('14_mid_month_termination_proration_leap_feb_and_credit_note_and_deposit_settlement', () => {
  // 2028 is a leap year (Feb has 29 days)
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps('2028-01-01T12:00:00Z');
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Nora', startDate: '2028-01-01', endDate: '2028-12-31', monthlyRentCents: 100000, depositCents: 200000 },
  }).data;
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner });
  const febInv = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/invoices`, actor: owner,
    body: { leaseId: lease.id, period: '2028-02', dueDate: '2028-02-01', amountCents: 100000 },
  }).data;

  // Terminate on 2028-02-15 => 15/29 of 100000 = 51724.137 -> half-up = 51724
  const term = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/terminate`, actor: owner,
    body: { terminationDate: '2028-02-15', deductions: [{ reason: 'Painting', amountCents: 35000 }] },
  });
  assert.equal(term.status, 200);
  assert.equal(term.data.proratedFinalMonthCents, 51724);
  assert.equal(term.data.depositRefundCents, 165000);
  assert.equal(app.repos.units.findById(unitA.id).status, 'vacant');
  // Feb invoice balance reduced by credit note (100000 - 51724 = 48276) -> balance 51724
  assert.equal(app.repos.invoices.findById(febInv.id).balanceCents, 51724);
  assertAllLedgerBalanced(app, orgId);
});

test('15_same_month_start_and_termination_prorates_inclusive_days_half_up', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps('2026-04-10T12:00:00Z');
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Short', startDate: '2026-04-10', endDate: '2026-12-31', monthlyRentCents: 100001, depositCents: 50000 },
  }).data;
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner });
  // April has 30 days. 10..24 inclusive = 15 days => 100001 * 15 / 30 = 50000.5 -> half-up = 50001!
  const res = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/terminate`, actor: owner,
    body: { terminationDate: '2026-04-24', deductions: [] },
  });
  assert.equal(res.status, 200);
  assert.equal(res.data.proratedFinalMonthCents, 50001);
  assert.equal(res.data.depositRefundCents, 50000);
});

test('16_termination_rejects_deductions_exceeding_deposit_or_invalid_date', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'X', startDate: '2026-03-01', endDate: '2026-06-30', monthlyRentCents: 100000, depositCents: 50000 },
  }).data;
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner });
  assert.equal(app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/terminate`, actor: owner,
    body: { terminationDate: '2026-04-10', deductions: [{ reason: 'Too much', amountCents: 60000 }] },
  }).status, 400);
  assert.equal(app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/terminate`, actor: owner,
    body: { terminationDate: '2026-02-01' },
  }).status, 400);
});

test('17_partial_payment_and_completion_update_invoice_and_ledger', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Mateo', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  const inv = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;

  const p1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 40000, idempotencyKey: 'k1' } });
  assert.equal(p1.status, 200);
  assert.equal(app.repos.invoices.findById(inv.id).status, 'partially_paid');
  assert.equal(app.repos.invoices.findById(inv.id).balanceCents, 60000);

  const p2 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 60000, idempotencyKey: 'k2' } });
  assert.equal(p2.status, 200);
  assert.equal(app.repos.invoices.findById(inv.id).status, 'paid');
  assert.equal(app.repos.invoices.findById(inv.id).balanceCents, 0);
  assertAllLedgerBalanced(app, orgId);
});

test('18_overpayment_creates_tenant_credit_and_auto_applies_to_next_invoice', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Elena', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  const inv1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;

  const p = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv1.id, amountCents: 130000, idempotencyKey: 'over1' } });
  assert.equal(p.status, 200);
  assert.equal(p.data.appliedCents, 100000);
  assert.equal(p.data.creditCreatedCents, 30000);
  assert.equal(app.repos.leases.findById(lease.id).creditBalanceCents, 30000);

  const inv2 = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/invoices`, actor: owner,
    body: { leaseId: lease.id, period: '2026-04', dueDate: '2026-04-01', amountCents: 100000 },
  }).data;
  assert.equal(inv2.creditAppliedCents, 30000);
  assert.equal(inv2.balanceCents, 70000);
  assert.equal(inv2.status, 'partially_paid');
  assert.equal(app.repos.leases.findById(lease.id).creditBalanceCents, 0);
  assertAllLedgerBalanced(app, orgId);
});

test('19_payment_idempotency_returns_same_payment_and_rejects_mismatched_payload', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Idem', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  const inv = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;

  const r1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 50000, idempotencyKey: 'dup-key' } });
  const ledgerCountAfterFirst = app.repos.ledger.listByOrg(orgId).length;
  const r2 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 50000, idempotencyKey: 'dup-key' } });
  assert.equal(r2.status, 200);
  assert.equal(r2.data.id, r1.data.id);
  assert.equal(app.repos.ledger.listByOrg(orgId).length, ledgerCountAfterFirst);
  assert.equal(app.repos.invoices.findById(inv.id).balanceCents, 50000);

  // Different amount with same key -> 409
  const conflict = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 60000, idempotencyKey: 'dup-key' } });
  assert.equal(conflict.status, 409);
});

test('20_payment_reversal_appends_immutable_ledger_reopens_invoice_and_reverses_credit', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Rev', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  const inv = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;
  const pay = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv.id, amountCents: 120000, idempotencyKey: 'rev1' } }).data;
  const ledgerBefore = app.repos.ledger.listByOrg(orgId).length;

  const rev = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments/${pay.id}/reverse`, actor: owner });
  assert.equal(rev.status, 200);
  assert.equal(rev.data.status, 'reversed');
  // Ledger grew (append-only, never deleted!)
  const ledgerAfter = app.repos.ledger.listByOrg(orgId);
  assert.ok(ledgerAfter.length > ledgerBefore);
  assert.ok(ledgerAfter.some(tx => tx.reversesTxId === pay.ledgerTxId));
  // Invoice reopened and credit reverted
  assert.equal(app.repos.invoices.findById(inv.id).status, 'open');
  assert.equal(app.repos.invoices.findById(inv.id).balanceCents, 100000);
  assert.equal(app.repos.leases.findById(lease.id).creditBalanceCents, 0);
  // Double reversal rejected
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments/${pay.id}/reverse`, actor: owner }).status, 409);
  assertAllLedgerBalanced(app, orgId);
});

test('21_payment_reversal_rejected_if_overpayment_credit_already_consumed', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Consumed', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  const inv1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;
  const pay = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv1.id, amountCents: 140000 } }).data;
  // Consume the 40000 credit on invoice 2
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/invoices`, actor: owner, body: { leaseId: lease.id, period: '2026-04', dueDate: '2026-04-01', amountCents: 100000 } });
  assert.equal(app.repos.leases.findById(lease.id).creditBalanceCents, 0);
  // Cannot reverse pay now because credit was already spent
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments/${pay.id}/reverse`, actor: owner }).status, 409);
});

test('22_void_invoice_reverses_ledger_and_blocks_voiding_paid_invoices', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({
    method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner,
    body: { unitId: unitA.id, tenantName: 'Void', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 },
  }).data;
  const inv1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;
  const inv2 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/invoices`, actor: owner, body: { leaseId: lease.id, period: '2026-04', dueDate: '2026-04-01', amountCents: 100000 } }).data;

  // Pay inv1 partially -> cannot void
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv1.id, amountCents: 10000 } });
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/invoices/${inv1.id}/void`, actor: owner }).status, 409);

  // Void unpaid inv2 -> succeeds & appends reversing ledger tx
  const v = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/invoices/${inv2.id}/void`, actor: owner });
  assert.equal(v.status, 200);
  assert.equal(v.data.status, 'void');
  assert.ok(app.repos.ledger.listByOrg(orgId).some(tx => tx.reversesTxId === inv2.ledgerTxId));
  // Cannot pay void invoice or void twice
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv2.id, amountCents: 10000 } }).status, 409);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/invoices/${inv2.id}/void`, actor: owner }).status, 409);
  assertAllLedgerBalanced(app, orgId);
});

test('23_late_fees_respect_grace_period_skip_paid_void_and_are_strictly_idempotent', () => {
  const { app, clock, owner, orgId, unitA, unitB } = setupOrgWithTwoProps('2026-03-01T12:00:00Z');
  const lA = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitA.id, tenantName: 'A', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 } }).data;
  const lB = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitB.id, tenantName: 'B', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 } }).data;
  const invA = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lA.id}/activate`, actor: owner }).data.initialInvoice;
  const invB = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lB.id}/activate`, actor: owner }).data.initialInvoice;
  // Pay invB completely
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lB.id, invoiceId: invB.id, amountCents: 100000 } });

  // At day 5 (within 5-day grace period) -> 0 applied
  clock.set('2026-03-06T12:00:00Z');
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/late-fees/run`, actor: owner, body: { gracePeriodDays: 5, flatFeeCents: 2500, percentRate: 5 } }).data.appliedCount, 0);

  // At day 6 -> applies ONLY to invA: 2500 + 5% of 100000 = 7500
  clock.set('2026-03-07T12:00:00Z');
  const r1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/late-fees/run`, actor: owner, body: { gracePeriodDays: 5, flatFeeCents: 2500, percentRate: 5 } });
  assert.equal(r1.data.appliedCount, 1);
  assert.equal(app.repos.invoices.findById(invA.id).lateFeeCents, 7500);
  assert.equal(app.repos.invoices.findById(invA.id).balanceCents, 107500);
  assert.equal(app.repos.invoices.findById(invB.id).lateFeeCents, 0);

  // Running again -> strictly idempotent (0 applied)
  const r2 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/late-fees/run`, actor: owner, body: { gracePeriodDays: 5, flatFeeCents: 2500, percentRate: 5 } });
  assert.equal(r2.data.appliedCount, 0);
  assert.equal(app.repos.invoices.findById(invA.id).balanceCents, 107500);
  assertAllLedgerBalanced(app, orgId);
});

test('24_non_integer_or_negative_money_rejected_across_endpoints', () => {
  const { app, owner, orgId, unitA, propA } = setupOrgWithTwoProps();
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitA.id, tenantName: 'Bad', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100.5 } }).status, 400);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitA.id, tenantName: 'Bad', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: -100 } }).status, 400);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: owner, body: { propertyId: propA.id, title: 'Bad', costCents: -1 } }).status, 400);
});

test('25_maintenance_tickets_enforce_transitions_and_closed_immutability', () => {
  const { app, owner, orgId, propA } = setupOrgWithTwoProps();
  const t = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: owner, body: { propertyId: propA.id, title: 'Boiler', costCents: 15000 } }).data;
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/tickets/${t.id}`, actor: owner, body: { status: 'closed' } }).status, 409);
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/tickets/${t.id}`, actor: owner, body: { status: 'in_progress', costCents: 18000 } }).status, 200);
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/tickets/${t.id}`, actor: owner, body: { status: 'resolved' } }).status, 200);
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/tickets/${t.id}`, actor: owner, body: { status: 'closed' } }).status, 200);
  assert.ok(app.repos.tickets.findById(t.id).closedAt);
  // Cannot modify cost once closed
  assert.equal(app.dispatch({ method: 'PATCH', path: `/orgs/${orgId}/tickets/${t.id}`, actor: owner, body: { costCents: 99999 } }).status, 409);
});

test('26_property_pnl_and_summary_respect_property_scoping_and_maintenance_costs', () => {
  const { app, owner, orgId, propA, propB, unitA, unitB } = setupOrgWithTwoProps();
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'acc-a', role: 'accountant', propertyIds: [propA.id] } });
  const lA = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitA.id, tenantName: 'A', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 } }).data;
  const lB = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitB.id, tenantName: 'B', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 200000 } }).data;
  const invA = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lA.id}/activate`, actor: owner }).data.initialInvoice;
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lB.id}/activate`, actor: owner });
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: { userId: 'acc-a' }, body: { leaseId: lA.id, invoiceId: invA.id, amountCents: 100000 } });
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: owner, body: { propertyId: propA.id, title: 'Plumbing', costCents: 22000 } });
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: owner, body: { propertyId: propB.id, title: 'Roof', costCents: 90000 } });

  const pnl = app.dispatch({ method: 'GET', path: `/orgs/${orgId}/reports/property-pnl`, actor: { userId: 'acc-a' } }).data;
  assert.equal(pnl.length, 1);
  assert.equal(pnl[0].propertyId, propA.id);
  assert.equal(pnl[0].collectedCents, 100000);
  assert.equal(pnl[0].maintenanceCostCents, 22000);
  assert.equal(pnl[0].netOperatingCents, 78000);
});

test('27_tenant_statement_reconciles_charges_payments_credits_and_ledger', () => {
  const { app, owner, orgId, unitA } = setupOrgWithTwoProps();
  const lease = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitA.id, tenantName: 'Clara', startDate: '2026-03-01', endDate: '2026-12-31', monthlyRentCents: 100000 } }).data;
  const inv1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: owner, body: { leaseId: lease.id, invoiceId: inv1.id, amountCents: 125000 } });
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/invoices`, actor: owner, body: { leaseId: lease.id, period: '2026-04', dueDate: '2026-04-01', amountCents: 100000 } });

  const stmt = app.dispatch({ method: 'GET', path: `/orgs/${orgId}/leases/${lease.id}/statement`, actor: owner }).data;
  assert.equal(stmt.totalChargesCents, 200000);
  assert.equal(stmt.totalPaymentsCents, 125000);
  assert.equal(stmt.totalCreditsAppliedCents, 25000);
  assert.equal(stmt.creditBalanceCents, 0);
  assert.equal(stmt.balanceDueCents, 75000);
  assert.ok(stmt.ledgerEntries.length >= 3);
});

test('28_end_to_end_multi_module_lifecycle_with_scoped_audit_trail', () => {
  const { app, clock, owner, orgId, propA, propB, unitA } = setupOrgWithTwoProps('2026-05-01T10:00:00Z');
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/collaborators`, actor: owner, body: { userId: 'acc-a', role: 'accountant', propertyIds: [propA.id] } });
  const lease = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases`, actor: owner, body: { unitId: unitA.id, tenantName: 'E2E', startDate: '2026-05-01', endDate: '2026-10-31', monthlyRentCents: 90000, depositCents: 90000 } }).data;
  const inv1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/activate`, actor: owner }).data.initialInvoice;

  // Late fee on May 10
  clock.set('2026-05-10T10:00:00Z');
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/late-fees/run`, actor: { userId: 'acc-a' }, body: { gracePeriodDays: 5, flatFeeCents: 5000 } }).data.appliedCount, 1);
  // Pay & reverse & re-pay
  const p1 = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: { userId: 'acc-a' }, body: { leaseId: lease.id, invoiceId: inv1.id, amountCents: 95000, idempotencyKey: 'e2e-1' } }).data;
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments/${p1.id}/reverse`, actor: { userId: 'acc-a' } }).status, 200);
  assert.equal(app.dispatch({ method: 'POST', path: `/orgs/${orgId}/payments`, actor: { userId: 'acc-a' }, body: { leaseId: lease.id, invoiceId: inv1.id, amountCents: 95000, idempotencyKey: 'e2e-2' } }).status, 200);

  // Mid-month June termination (15/30 days = 45000)
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/invoices`, actor: { userId: 'acc-a' }, body: { leaseId: lease.id, period: '2026-06', dueDate: '2026-06-01', amountCents: 90000 } });
  const term = app.dispatch({ method: 'POST', path: `/orgs/${orgId}/leases/${lease.id}/terminate`, actor: owner, body: { terminationDate: '2026-06-15', deductions: [{ reason: 'Keys', amountCents: 10000 }] } });
  assert.equal(term.status, 200);
  assert.equal(term.data.proratedFinalMonthCents, 45000);
  assert.equal(term.data.depositRefundCents, 80000);

  // Scoped accountant audit does not include propB actions
  app.dispatch({ method: 'POST', path: `/orgs/${orgId}/tickets`, actor: owner, body: { propertyId: propB.id, title: 'Secret B' } });
  const accAudit = app.dispatch({ method: 'GET', path: `/orgs/${orgId}/audit`, actor: { userId: 'acc-a' } }).data;
  assert.ok(accAudit.length >= 4);
  assert.ok(accAudit.every(a => a.propertyId !== propB.id));
  assertAllLedgerBalanced(app, orgId);
});
""",
}


# =============================================================================
# LARGE TASK 2: IncidentOps — Multi-Module SLA, DAG Workflows & RBAC Platform (Python 3.12)
# 23 starter files across 7 architectural layers + 20 hidden integration/invariant tests
# =============================================================================
_INCIDENT_WORKSPACE: dict[str, str] = {
    "README.md": """# IncidentOps Platform

Multi-module Python 3.12 (stdlib only) backend for incident management,
business-hours SLA tracking, DAG workflow automation, webhook ingestion,
and team-scoped RBAC.

Run smoke tests:
```
python -m unittest tests/test_smoke.py
```

Read `SPEC.md` carefully before implementing.
""",

    "SPEC.md": """# Engineering Specification: IncidentOps Multi-Module Overhaul

Complete and fix ALL architectural requirements across `ops_platform/`:

## 1. Business-Hours SLA Engine (`ops_platform/sla/calendar.py`, `ops_platform/sla/tracker.py`)
- Business hours are defined per `SlaPolicy`:
  - `work_start_hour` (inclusive, e.g. 9), `work_end_hour` (exclusive, e.g. 18) in UTC (or policy `utc_offset_hours`).
  - `workdays`: set of weekday ints (`0=Mon .. 4=Fri` by default).
  - `holidays`: set of `'YYYY-MM-DD'` dates excluded completely from business time.
  - `response_minutes` and `resolution_minutes` budgets by severity (`sev1`..`sev4`).
- **Business minutes elapsed**: `business_minutes_between(start_dt, end_dt, calendar)` MUST compute exact integer/float business minutes skipping nights, weekends, and holidays (and return `0` if `end_dt <= start_dt`).
- **Pause / Resume**:
  - SLA resolution clock runs while status is `open` or `in_progress`.
  - Moving to `waiting_customer` PAUSES the resolution clock; moving back to `in_progress` RESUMES it.
  - Multiple pause/resume cycles MUST accumulate active business minutes accurately without counting paused intervals!
  - `first_response_at` stops the response SLA clock once recorded; moving to `resolved` sets `resolved_at = clock.now()`, and reopening (`resolved -> in_progress`) clears `resolved_at = None` so resolution SLA continues tracking.
  - `breached_response` / `breached_resolution` compare active business minutes against policy budgets.
  - Escalation level (based on resolution SLA budget `resolution_minutes / resolution_budget`): `0` (< 75% budget), `1` (75%..99.9%), `2` (>= 100% breached).

## 2. Team-Scoped RBAC & Optimistic Concurrency (`ops_platform/auth/policy.py`, `ops_platform/services/incident_service.py`)
- Roles: `admin`, `responder`, `viewer`.
- Each user belongs to `team_ids: set[str] | None` (`None` = all teams for admins).
- `viewer`: read-only within their `team_ids` (`ForbiddenError` on writes or other teams).
- `responder`: read/write incidents and comments ONLY within their `team_ids`; forbidden from managing workflow definitions or teams.
- `admin`: full access across all teams.
- Listing incidents (`list_incidents(actor, ...)`) MUST filter strictly to the actor's allowed teams.
- Optimistic locking: `update_incident(..., expected_version=...)` MUST raise `ConflictError` if `expected_version != incident.version`, and every update increments `version`.
- Valid status transitions: `open -> in_progress`, `in_progress -> waiting_customer`, `waiting_customer -> in_progress`, `in_progress -> resolved`, `open -> resolved`, `resolved -> closed`, `resolved -> in_progress` (reopen). Invalid transitions (e.g. `closed -> open`, `open -> closed`, `waiting_customer -> closed`) raise `ConflictError`.

## 3. DAG Workflow Automation Engine (`ops_platform/workflows/engine.py`)
- A workflow defines `steps: list[WorkflowStep(id, action, depends_on, condition, params)]`.
- **DAG Validation**: Registering a workflow MUST reject cycles (`ValidationError`), missing dependencies (`ValidationError`), or duplicate step IDs (`ValidationError`).
- **Deterministic Topological Execution**:
  - Execute steps respecting `depends_on`; when multiple steps are ready simultaneously, run in lexicographical `step.id` order.
  - Supported `condition`: `None` or dict like `{"field": "severity", "op": "in"|"eq"|"neq", "value": ...}`. If condition evaluates False, mark step `skipped` (and any downstream step whose dependency was `skipped` is also `skipped` unless `run_if_skipped=True`).
  - Supported actions:
    - `assign_team` (`params={"team_id": ...}` -> updates `incident.team_id`)
    - `set_priority` (`params={"priority": ...}` -> updates `incident.priority`)
    - `add_tag` (`params={"tag": ...}` -> appends tag to `incident.tags`)
    - `notify_channel` (`params={"channel": ...}` -> appends a notification dict to `store.notifications`)
    - `escalate` (escalates the incident / records escalation).
  - **Dry-run mode** (`dry_run=True`): evaluates the full DAG and returns planned execution trace (`executed`, `skipped`) WITHOUT mutating the incident or publishing notifications!

## 4. Idempotent Webhook Ingestion & Audit Trail (`ops_platform/webhooks/ingestor.py`, `ops_platform/services/reporting_service.py`)
- `ingest_webhook(payload)` receives `{ event_id, source, external_id, team_id, title, severity, occurred_at, action }`:
  - Duplicate `event_id` MUST be ignored idempotently (`duplicate=True`, no duplicate incident or update).
  - Out-of-order events for the same `(source, external_id)`: if an older `occurred_at` arrives after a newer `resolve`/`update` event, do NOT overwrite newer state (record `stale=True`).
  - `action == 'trigger'` creates incident (or links existing active external_id); `action == 'resolve'` transitions to `resolved`.
  - Automatically triggers matching active workflows on `incident.created`.
- Every mutation (create, status change, workflow execution, webhook resolution) appends an immutable audit log entry.
- `sla_report(actor)` returns per-team SLA compliance (`total`, `resolved`, `breached_response`, `breached_resolution`, `compliance_pct`) strictly scoped to `actor`'s teams.
""",

    "ops_platform/__init__.py": "from .app import create_platform\n",
    "ops_platform/errors.py": """class PlatformError(Exception):
    pass

class ValidationError(PlatformError):
    pass

class ForbiddenError(PlatformError):
    pass

class NotFoundError(PlatformError):
    pass

class ConflictError(PlatformError):
    pass
""",

    "ops_platform/clock.py": """from datetime import datetime, timedelta, timezone


class Clock:
    def __init__(self, initial: datetime | None = None) -> None:
        self._now = initial or datetime(2026, 3, 2, 9, 0, tzinfo=timezone.utc)

    def now(self) -> datetime:
        return self._now

    def set(self, dt: datetime) -> None:
        self._now = dt

    def advance(self, *, minutes: int = 0, hours: int = 0, days: int = 0) -> None:
        self._now = self._now + timedelta(days=days, hours=hours, minutes=minutes)
""",

    "ops_platform/models/__init__.py": "",
    "ops_platform/models/entities.py": """from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime


@dataclass
class Actor:
    user_id: str
    role: str  # "admin" | "responder" | "viewer"
    team_ids: set[str] | None = None


@dataclass
class BusinessCalendar:
    work_start_hour: int = 9
    work_end_hour: int = 18
    workdays: set[int] = field(default_factory=lambda: {0, 1, 2, 3, 4})
    holidays: set[str] = field(default_factory=set)
    utc_offset_hours: int = 0


@dataclass
class SlaPolicy:
    calendar: BusinessCalendar = field(default_factory=BusinessCalendar)
    response_minutes: dict[str, int] = field(default_factory=lambda: {"sev1": 15, "sev2": 60, "sev3": 240, "sev4": 480})
    resolution_minutes: dict[str, int] = field(default_factory=lambda: {"sev1": 120, "sev2": 480, "sev3": 1440, "sev4": 2880})


@dataclass
class Incident:
    id: str
    team_id: str
    title: str
    severity: str
    status: str = "open"
    priority: str = "normal"
    tags: list[str] = field(default_factory=list)
    version: int = 1
    created_at: datetime | None = None
    first_response_at: datetime | None = None
    resolved_at: datetime | None = None
    closed_at: datetime | None = None
    paused_intervals: list[tuple[datetime, datetime | None]] = field(default_factory=list)
    external_key: str | None = None
    last_webhook_at: datetime | None = None


@dataclass
class WorkflowStep:
    id: str
    action: str
    depends_on: list[str] = field(default_factory=list)
    condition: dict | None = None
    params: dict = field(default_factory=dict)
    run_if_skipped: bool = False


@dataclass
class WorkflowDefinition:
    id: str
    trigger: str
    steps: list[WorkflowStep]
    active: bool = True
""",

    "ops_platform/storage/__init__.py": "",
    "ops_platform/storage/store.py": """from __future__ import annotations

from ops_platform.models.entities import Incident, WorkflowDefinition


class MemoryStore:
    def __init__(self) -> None:
        self._seq = 1
        self.incidents: dict[str, Incident] = {}
        self.workflows: dict[str, WorkflowDefinition] = {}
        self.seen_webhooks: set[str] = set()
        self.external_index: dict[str, str] = {}
        self.notifications: list[dict] = []
        self.audit: list[dict] = []

    def next_id(self, prefix: str) -> str:
        val = f"{prefix}-{self._seq}"
        self._seq += 1
        return val
""",

    "ops_platform/auth/__init__.py": "",
    "ops_platform/auth/policy.py": """from ops_platform.errors import ForbiddenError
from ops_platform.models.entities import Actor


class AccessPolicy:
    def check_team_access(self, actor: Actor, team_id: str, write: bool = False) -> None:
        # BUG: does not enforce viewer read-only or team_ids!
        if not actor or not actor.user_id:
            raise ForbiddenError("Missing actor")

    def require_admin(self, actor: Actor) -> None:
        if not actor or actor.role != "admin":
            raise ForbiddenError("Admin role required")

    def can_view_team(self, actor: Actor, team_id: str) -> bool:
        return True  # BUG
""",

    "ops_platform/sla/__init__.py": "",
    "ops_platform/sla/calendar.py": """from datetime import datetime
from ops_platform.models.entities import BusinessCalendar


def business_minutes_between(start_dt: datetime, end_dt: datetime, calendar: BusinessCalendar) -> float:
    # BUG: counts raw wall-clock minutes ignoring work hours, weekends, and holidays!
    if end_dt <= start_dt:
        return 0.0
    return (end_dt - start_dt).total_seconds() / 60.0
""",

    "ops_platform/sla/tracker.py": """from datetime import datetime
from ops_platform.models.entities import Incident, SlaPolicy
from ops_platform.sla.calendar import business_minutes_between


class SlaTracker:
    def __init__(self, policy: SlaPolicy) -> None:
        self.policy = policy

    def evaluate(self, incident: Incident, now: datetime) -> dict:
        # BUG: ignores paused_intervals and escalation thresholds!
        end_res = incident.resolved_at or now
        end_resp = incident.first_response_at or now
        resp_min = business_minutes_between(incident.created_at, end_resp, self.policy.calendar)
        res_min = business_minutes_between(incident.created_at, end_res, self.policy.calendar)
        resp_budget = self.policy.response_minutes.get(incident.severity, 240)
        res_budget = self.policy.resolution_minutes.get(incident.severity, 1440)
        return {
            "response_minutes": round(resp_min, 2),
            "resolution_minutes": round(res_min, 2),
            "breached_response": resp_min > resp_budget,
            "breached_resolution": res_min > res_budget,
            "escalation_level": 0,
        }
""",

    "ops_platform/workflows/__init__.py": "",
    "ops_platform/workflows/engine.py": """from __future__ import annotations

from ops_platform.errors import ValidationError
from ops_platform.models.entities import Incident, WorkflowDefinition


class WorkflowEngine:
    def __init__(self, store, clock) -> None:
        self.store = store
        self.clock = clock

    def register(self, wf: WorkflowDefinition) -> WorkflowDefinition:
        # BUG: does not validate cycles, missing deps, or duplicate step IDs!
        self.store.workflows[wf.id] = wf
        return wf

    def run(self, wf_id: str, incident: Incident, *, dry_run: bool = False) -> dict:
        wf = self.store.workflows[wf_id]
        # BUG: ignores topological order, conditions, skip propagation, and dry_run!
        executed = []
        for step in wf.steps:
            executed.append(step.id)
        return {"workflow_id": wf.id, "executed": executed, "skipped": [], "dry_run": dry_run}
""",

    "ops_platform/webhooks/__init__.py": "",
    "ops_platform/webhooks/ingestor.py": """from datetime import datetime


class WebhookIngestor:
    def __init__(self, store, incident_service, workflow_engine, clock) -> None:
        self.store = store
        self.incidents = incident_service
        self.workflows = workflow_engine
        self.clock = clock

    def ingest(self, payload: dict) -> dict:
        # BUG: no event_id deduplication, no out-of-order protection, no workflow triggering!
        inc = self.incidents.create_internal(
            team_id=payload["team_id"],
            title=payload["title"],
            severity=payload.get("severity", "sev3"),
            external_key=f"{payload['source']}:{payload['external_id']}",
        )
        return {"duplicate": False, "stale": False, "incident_id": inc.id}
""",

    "ops_platform/services/__init__.py": "",
    "ops_platform/services/incident_service.py": """from __future__ import annotations

from ops_platform.errors import ConflictError, NotFoundError
from ops_platform.models.entities import Actor, Incident


class IncidentService:
    def __init__(self, store, policy, sla_tracker, workflow_engine, clock) -> None:
        self.store = store
        self.policy = policy
        self.sla = sla_tracker
        self.workflows = workflow_engine
        self.clock = clock

    def create_internal(self, *, team_id: str, title: str, severity: str, external_key: str | None = None) -> Incident:
        inc = Incident(
            id=self.store.next_id("inc"),
            team_id=team_id,
            title=title,
            severity=severity,
            created_at=self.clock.now(),
            external_key=external_key,
        )
        self.store.incidents[inc.id] = inc
        return inc

    def create_incident(self, actor: Actor, *, team_id: str, title: str, severity: str = "sev3") -> Incident:
        self.policy.check_team_access(actor, team_id, write=True)
        return self.create_internal(team_id=team_id, title=title, severity=severity)

    def get_incident(self, actor: Actor, incident_id: str) -> Incident:
        inc = self.store.incidents.get(incident_id)
        if not inc:
            raise NotFoundError(incident_id)
        self.policy.check_team_access(actor, inc.team_id, write=False)
        return inc

    def list_incidents(self, actor: Actor) -> list[Incident]:
        return [i for i in self.store.incidents.values() if self.policy.can_view_team(actor, i.team_id)]

    def update_incident(self, actor: Actor, incident_id: str, *, status: str | None = None,
                        severity: str | None = None, first_response: bool = False,
                        expected_version: int | None = None) -> Incident:
        inc = self.get_incident(actor, incident_id)
        self.policy.check_team_access(actor, inc.team_id, write=True)
        # BUG: ignores expected_version, status transition rules, pause/resume intervals, and audit!
        if status is not None:
            inc.status = status
        if severity is not None:
            inc.severity = severity
        if first_response and inc.first_response_at is None:
            inc.first_response_at = self.clock.now()
        return inc
""",

    "ops_platform/services/reporting_service.py": """from ops_platform.models.entities import Actor


class ReportingService:
    def __init__(self, store, policy, sla_tracker, clock) -> None:
        self.store = store
        self.policy = policy
        self.sla = sla_tracker
        self.clock = clock

    def sla_report(self, actor: Actor) -> dict[str, dict]:
        now = self.clock.now()
        by_team: dict[str, dict] = {}
        for inc in self.store.incidents.values():
            if not self.policy.can_view_team(actor, inc.team_id):
                continue
            row = by_team.setdefault(inc.team_id, {
                "total": 0, "resolved": 0, "breached_response": 0, "breached_resolution": 0, "compliance_pct": 100.0,
            })
            ev = self.sla.evaluate(inc, now)
            row["total"] += 1
            if inc.status in {"resolved", "closed"}:
                row["resolved"] += 1
            if ev["breached_response"]:
                row["breached_response"] += 1
            if ev["breached_resolution"]:
                row["breached_resolution"] += 1
        for row in by_team.values():
            breached = max(row["breached_response"], row["breached_resolution"])
            row["compliance_pct"] = round(100.0 * (row["total"] - breached) / row["total"], 2) if row["total"] else 100.0
        return by_team
""",

    "ops_platform/app.py": """from ops_platform.clock import Clock
from ops_platform.models.entities import SlaPolicy
from ops_platform.storage.store import MemoryStore
from ops_platform.auth.policy import AccessPolicy
from ops_platform.sla.tracker import SlaTracker
from ops_platform.workflows.engine import WorkflowEngine
from ops_platform.services.incident_service import IncidentService
from ops_platform.services.reporting_service import ReportingService
from ops_platform.webhooks.ingestor import WebhookIngestor


def create_platform(clock: Clock | None = None, sla_policy: SlaPolicy | None = None) -> dict:
    clk = clock or Clock()
    store = MemoryStore()
    policy = AccessPolicy()
    sla = SlaTracker(sla_policy or SlaPolicy())
    workflows = WorkflowEngine(store, clk)
    incidents = IncidentService(store, policy, sla, workflows, clk)
    webhooks = WebhookIngestor(store, incidents, workflows, clk)
    reporting = ReportingService(store, policy, sla, clk)
    return {
        "clock": clk,
        "store": store,
        "policy": policy,
        "sla": sla,
        "workflows": workflows,
        "incidents": incidents,
        "webhooks": webhooks,
        "reporting": reporting,
    }
""",

    "tests/test_smoke.py": """import unittest
from ops_platform import create_platform
from ops_platform.models.entities import Actor


class SmokeTests(unittest.TestCase):
    def test_create_incident(self):
        p = create_platform()
        admin = Actor("u1", "admin")
        inc = p["incidents"].create_incident(admin, team_id="payments", title="Timeout", severity="sev2")
        self.assertEqual(inc.status, "open")
""",
}

_INCIDENT_HIDDEN: dict[str, str] = {
    "_hidden_eval/test_eval_platform.py": """from datetime import datetime, timezone
import unittest
from ops_platform import create_platform
from ops_platform.clock import Clock
from ops_platform.errors import ConflictError, ForbiddenError, ValidationError
from ops_platform.models.entities import Actor, BusinessCalendar, SlaPolicy, WorkflowDefinition, WorkflowStep
from ops_platform.sla.calendar import business_minutes_between


class HiddenIncidentOpsEval(unittest.TestCase):
    def test_01_business_minutes_skips_nights_weekends_and_holidays(self):
        cal = BusinessCalendar(work_start_hour=9, work_end_hour=18, workdays={0, 1, 2, 3, 4}, holidays={"2026-03-09"})
        # Friday 2026-03-06 17:00 -> Tuesday 2026-03-10 10:30 (Sat/Sun skipped, Mon holiday skipped)
        # Fri 17:00-18:00 (60m) + Tue 09:00-10:30 (90m) = 150m
        start = datetime(2026, 3, 6, 17, 0, tzinfo=timezone.utc)
        end = datetime(2026, 3, 10, 10, 30, tzinfo=timezone.utc)
        self.assertAlmostEqual(business_minutes_between(start, end, cal), 150.0, places=2)

    def test_02_business_minutes_handles_timezone_offset(self):
        cal = BusinessCalendar(work_start_hour=9, work_end_hour=17, workdays={0, 1, 2, 3, 4}, utc_offset_hours=-3)
        # Local 09:00-11:00 = UTC 12:00-14:00 (120m); UTC 10:00 is local 07:00 (outside work hours!)
        start = datetime(2026, 3, 2, 10, 0, tzinfo=timezone.utc)
        end = datetime(2026, 3, 2, 14, 0, tzinfo=timezone.utc)
        self.assertAlmostEqual(business_minutes_between(start, end, cal), 120.0, places=2)

    def test_03_business_minutes_non_positive_returns_zero(self):
        cal = BusinessCalendar()
        dt = datetime(2026, 3, 2, 10, 0, tzinfo=timezone.utc)
        self.assertEqual(business_minutes_between(dt, dt, cal), 0.0)

    def test_04_sla_pause_and_resume_multiple_cycles(self):
        clk = Clock(datetime(2026, 3, 2, 9, 0, tzinfo=timezone.utc))
        p = create_platform(clock=clk)
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Slow DB", severity="sev1")
        clk.advance(minutes=30)  # 30m active
        p["incidents"].update_incident(admin, inc.id, status="in_progress", first_response=True)
        clk.advance(minutes=20)  # 50m active
        p["incidents"].update_incident(admin, inc.id, status="waiting_customer")
        clk.advance(hours=3)     # 180m PAUSED (must NOT count!)
        p["incidents"].update_incident(admin, inc.id, status="in_progress")
        clk.advance(minutes=40)  # 90m active total (75% of 120m -> escalation_level 1)
        ev = p["sla"].evaluate(inc, clk.now())
        self.assertAlmostEqual(ev["response_minutes"], 30.0, places=1)
        self.assertTrue(ev["breached_response"])  # sev1 response budget is 15m
        self.assertAlmostEqual(ev["resolution_minutes"], 90.0, places=1)
        self.assertFalse(ev["breached_resolution"])
        self.assertEqual(ev["escalation_level"], 1)

    def test_05_sla_still_paused_at_evaluation_time(self):
        clk = Clock(datetime(2026, 3, 2, 9, 0, tzinfo=timezone.utc))
        p = create_platform(clock=clk)
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Wait", severity="sev1")
        p["incidents"].update_incident(admin, inc.id, status="in_progress")
        clk.advance(minutes=40)
        p["incidents"].update_incident(admin, inc.id, status="waiting_customer")
        clk.advance(hours=5)
        ev = p["sla"].evaluate(inc, clk.now())
        self.assertAlmostEqual(ev["resolution_minutes"], 40.0, places=1)
        self.assertEqual(ev["escalation_level"], 0)

    def test_06_sla_breach_sets_escalation_level_2(self):
        clk = Clock(datetime(2026, 3, 2, 9, 0, tzinfo=timezone.utc))
        p = create_platform(clock=clk)
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Outage", severity="sev1")
        clk.advance(minutes=130)
        ev = p["sla"].evaluate(inc, clk.now())
        self.assertTrue(ev["breached_resolution"])
        self.assertEqual(ev["escalation_level"], 2)

    def test_07_rbac_team_isolation_and_viewer_readonly(self):
        p = create_platform()
        admin = Actor("a", "admin")
        resp_pay = Actor("r1", "responder", {"payments"})
        view_pay = Actor("v1", "viewer", {"payments"})
        i_pay = p["incidents"].create_incident(admin, team_id="payments", title="Pay", severity="sev2")
        i_sec = p["incidents"].create_incident(admin, team_id="security", title="Sec", severity="sev1")

        self.assertEqual([i.id for i in p["incidents"].list_incidents(resp_pay)], [i_pay.id])
        self.assertEqual([i.id for i in p["incidents"].list_incidents(view_pay)], [i_pay.id])
        with self.assertRaises(ForbiddenError):
            p["incidents"].get_incident(resp_pay, i_sec.id)
        with self.assertRaises(ForbiddenError):
            p["incidents"].create_incident(resp_pay, team_id="security", title="No")
        with self.assertRaises(ForbiddenError):
            p["incidents"].update_incident(view_pay, i_pay.id, status="in_progress")

    def test_08_optimistic_concurrency_version_check(self):
        p = create_platform()
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Lock", severity="sev3")
        self.assertEqual(inc.version, 1)
        p["incidents"].update_incident(admin, inc.id, status="in_progress", expected_version=1)
        self.assertEqual(inc.version, 2)
        with self.assertRaises(ConflictError):
            p["incidents"].update_incident(admin, inc.id, severity="sev1", expected_version=1)

    def test_09_incident_status_transitions_enforced(self):
        p = create_platform()
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="SM", severity="sev3")
        with self.assertRaises(ConflictError):
            p["incidents"].update_incident(admin, inc.id, status="closed")
        p["incidents"].update_incident(admin, inc.id, status="in_progress")
        p["incidents"].update_incident(admin, inc.id, status="resolved")
        p["incidents"].update_incident(admin, inc.id, status="in_progress")  # reopen allowed
        p["incidents"].update_incident(admin, inc.id, status="resolved")
        p["incidents"].update_incident(admin, inc.id, status="closed")
        with self.assertRaises(ConflictError):
            p["incidents"].update_incident(admin, inc.id, status="open")

    def test_10_workflow_dag_rejects_cycles_missing_deps_and_duplicates(self):
        p = create_platform()
        with self.assertRaises(ValidationError):
            p["workflows"].register(WorkflowDefinition("c", "incident.created", [
                WorkflowStep("a", "add_tag", depends_on=["b"]),
                WorkflowStep("b", "add_tag", depends_on=["a"]),
            ]))
        with self.assertRaises(ValidationError):
            p["workflows"].register(WorkflowDefinition("m", "incident.created", [
                WorkflowStep("a", "add_tag", depends_on=["ghost"]),
            ]))
        with self.assertRaises(ValidationError):
            p["workflows"].register(WorkflowDefinition("d", "incident.created", [
                WorkflowStep("a", "add_tag"),
                WorkflowStep("a", "escalate"),
            ]))

    def test_11_workflow_topological_lexicographic_order(self):
        p = create_platform()
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="DAG", severity="sev1")
        p["workflows"].register(WorkflowDefinition("w1", "incident.created", [
            WorkflowStep("s_last", "add_tag", depends_on=["s_b", "s_a"], params={"tag": "done"}),
            WorkflowStep("s_b", "add_tag", depends_on=["s_root"], params={"tag": "b"}),
            WorkflowStep("s_a", "add_tag", depends_on=["s_root"], params={"tag": "a"}),
            WorkflowStep("s_root", "set_priority", params={"priority": "urgent"}),
        ]))
        res = p["workflows"].run("w1", inc)
        self.assertEqual(res["executed"], ["s_root", "s_a", "s_b", "s_last"])
        self.assertEqual(inc.priority, "urgent")
        self.assertEqual(inc.tags, ["a", "b", "done"])

    def test_12_workflow_conditions_and_skip_propagation(self):
        p = create_platform()
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Low", severity="sev4")
        p["workflows"].register(WorkflowDefinition("w2", "incident.created", [
            WorkflowStep("s1", "escalate", condition={"field": "severity", "op": "in", "value": ["sev1", "sev2"]}),
            WorkflowStep("s2", "notify_channel", depends_on=["s1"], params={"channel": "#oncall"}),
            WorkflowStep("s3", "add_tag", depends_on=["s1"], run_if_skipped=True, params={"tag": "standard"}),
        ]))
        res = p["workflows"].run("w2", inc)
        self.assertEqual(res["skipped"], ["s1", "s2"])
        self.assertEqual(res["executed"], ["s3"])
        self.assertEqual(inc.tags, ["standard"])
        self.assertEqual(len(p["store"].notifications), 0)

    def test_13_workflow_dry_run_makes_zero_mutations(self):
        p = create_platform()
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Dry", severity="sev1")
        p["workflows"].register(WorkflowDefinition("w3", "incident.created", [
            WorkflowStep("a", "set_priority", params={"priority": "p0"}),
            WorkflowStep("b", "notify_channel", depends_on=["a"], params={"channel": "#warroom"}),
        ]))
        res = p["workflows"].run("w3", inc, dry_run=True)
        self.assertEqual(res["executed"], ["a", "b"])
        self.assertEqual(inc.priority, "normal")
        self.assertEqual(len(p["store"].notifications), 0)

    def test_14_webhook_deduplication_by_event_id(self):
        p = create_platform()
        payload = {"event_id": "ev-1", "source": "dd", "external_id": "al-9", "team_id": "core", "title": "CPU", "severity": "sev2", "occurred_at": "2026-03-02T09:10:00+00:00", "action": "trigger"}
        r1 = p["webhooks"].ingest(payload)
        r2 = p["webhooks"].ingest(payload)
        self.assertFalse(r1["duplicate"])
        self.assertTrue(r2["duplicate"])
        self.assertEqual(len(p["store"].incidents), 1)

    def test_15_webhook_out_of_order_stale_event_does_not_regress_resolved_incident(self):
        p = create_platform()
        r1 = p["webhooks"].ingest({"event_id": "e1", "source": "dd", "external_id": "x1", "team_id": "core", "title": "Alert", "severity": "sev1", "occurred_at": "2026-03-02T10:00:00+00:00", "action": "trigger"})
        r2 = p["webhooks"].ingest({"event_id": "e2", "source": "dd", "external_id": "x1", "team_id": "core", "title": "Alert", "severity": "sev1", "occurred_at": "2026-03-02T10:30:00+00:00", "action": "resolve"})
        self.assertEqual(p["store"].incidents[r1["incident_id"]].status, "resolved")
        # Stale trigger from 10:05 arrives late -> must NOT reopen!
        r3 = p["webhooks"].ingest({"event_id": "e3", "source": "dd", "external_id": "x1", "team_id": "core", "title": "Alert", "severity": "sev1", "occurred_at": "2026-03-02T10:05:00+00:00", "action": "trigger"})
        self.assertTrue(r3["stale"])
        self.assertEqual(p["store"].incidents[r1["incident_id"]].status, "resolved")

    def test_16_webhook_triggers_active_incident_created_workflows(self):
        p = create_platform()
        p["workflows"].register(WorkflowDefinition("auto-sev1", "incident.created", [
            WorkflowStep("tag", "add_tag", condition={"field": "severity", "op": "eq", "value": "sev1"}, params={"tag": "paged"}),
            WorkflowStep("note", "notify_channel", depends_on=["tag"], params={"channel": "#sev1"}),
        ]))
        r = p["webhooks"].ingest({"event_id": "e10", "source": "pd", "external_id": "p1", "team_id": "core", "title": "Down", "severity": "sev1", "occurred_at": "2026-03-02T10:00:00+00:00", "action": "trigger"})
        inc = p["store"].incidents[r["incident_id"]]
        self.assertIn("paged", inc.tags)
        self.assertEqual(len(p["store"].notifications), 1)

    def test_17_workflow_assign_team_action(self):
        p = create_platform()
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="triage", title="DB", severity="sev2")
        p["workflows"].register(WorkflowDefinition("route", "incident.created", [
            WorkflowStep("r", "assign_team", params={"team_id": "dba"}),
        ]))
        p["workflows"].run("route", inc)
        self.assertEqual(inc.team_id, "dba")

    def test_18_audit_trail_records_create_update_and_webhook(self):
        p = create_platform()
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Audit", severity="sev3")
        p["incidents"].update_incident(admin, inc.id, status="in_progress")
        p["webhooks"].ingest({"event_id": "ew1", "source": "dd", "external_id": "z1", "team_id": "core", "title": "W", "severity": "sev2", "occurred_at": "2026-03-02T10:00:00+00:00", "action": "trigger"})
        self.assertGreaterEqual(len(p["store"].audit), 3)

    def test_19_sla_report_is_team_scoped_and_accurate(self):
        clk = Clock(datetime(2026, 3, 2, 9, 0, tzinfo=timezone.utc))
        p = create_platform(clock=clk)
        admin = Actor("a", "admin")
        resp_a = Actor("ra", "responder", {"team-a"})
        i1 = p["incidents"].create_incident(admin, team_id="team-a", title="Fast", severity="sev1")
        i2 = p["incidents"].create_incident(admin, team_id="team-b", title="Other", severity="sev1")
        clk.advance(minutes=10)
        p["incidents"].update_incident(admin, i1.id, status="resolved", first_response=True)
        clk.advance(minutes=150)  # i2 breaches both
        rep_a = p["reporting"].sla_report(resp_a)
        self.assertEqual(list(rep_a.keys()), ["team-a"])
        self.assertEqual(rep_a["team-a"]["compliance_pct"], 100.0)
        rep_all = p["reporting"].sla_report(admin)
        self.assertEqual(rep_all["team-b"]["breached_resolution"], 1)
        self.assertEqual(rep_all["team-b"]["compliance_pct"], 0.0)

    def test_20_reopened_incident_continues_accumulating_resolution_sla(self):
        clk = Clock(datetime(2026, 3, 2, 9, 0, tzinfo=timezone.utc))
        p = create_platform(clock=clk)
        admin = Actor("a", "admin")
        inc = p["incidents"].create_incident(admin, team_id="core", title="Flaky", severity="sev1")
        p["incidents"].update_incident(admin, inc.id, status="in_progress", first_response=True)
        clk.advance(minutes=50)
        p["incidents"].update_incident(admin, inc.id, status="resolved")
        self.assertIsNotNone(inc.resolved_at)
        clk.advance(minutes=20)
        # Reopen clears resolved_at so SLA continues tracking
        p["incidents"].update_incident(admin, inc.id, status="in_progress")
        self.assertIsNone(inc.resolved_at)
        clk.advance(minutes=80)
        ev = p["sla"].evaluate(inc, clk.now())
        self.assertTrue(ev["breached_resolution"])
""",
}


LARGE_NATIVE_TASKS: dict[str, LargeNativeTaskSpec] = {
    "propflow-rbac-ledger": LargeNativeTaskSpec(
        id="native/propflow-rbac-ledger",
        label="Arquitectura SaaS · alquileres, RBAC y ledger (26 archivos · Node.js)",
        category="Arquitectura multi-módulo",
        runtime="node",
        summary="28 tests ocultos en 26 archivos: multi-tenancy, RBAC por propiedad, máquina de estados de contratos, atomicidad/rollback, prorrateo bisiesto, ledger doble partida inmutable, créditos, reversiones y mora idempotente.",
        prompt=(
            "You are working on `propflow-core`, a multi-module Node.js (ESM, zero external dependencies) "
            "rental property management SaaS backend (`src/auth`, `src/storage`, `src/domain`, `src/services`, "
            "`src/events`, `src/http`).\n\n"
            "Read `SPEC.md` completely and inspect all modules across `src/`. Implement ALL missing requirements "
            "and fix all architectural bugs across every layer:\n"
            "1. Multi-tenant isolation, role permission matrix (`owner`, `manager`, `accountant`, `viewer`), "
            "property-scoped collaborator access/filtering, revocation, duplicate protection, and last-owner invariant.\n"
            "2. Lease state machine, inclusive overlap prevention, optimistic concurrency (`expectedVersion`), "
            "atomic transactional activation with rollback on failure, deposit ledger posting, and mid-month "
            "termination proration (exact calendar days incl. leap years, half-up cents) + credit note + deposit settlement.\n"
            "3. Balanced, immutable append-only double-entry ledger, tenant overpayment credits auto-applied to "
            "subsequent invoices, idempotent payment recording (and conflict on mismatched payload), cascading "
            "payment reversals, safe invoice voiding, and strictly idempotent late fees with grace period.\n"
            "4. Maintenance ticket transitions/closed immutability, property-scoped P&L/summary/audit reports, "
            "and accurate tenant statements.\n\n"
            "Keep `createApp({ clock })` and all HTTP routes compatible with `SPEC.md`. Write comprehensive tests "
            "and verify everything passes with `node --test`."
        ),
        workspace_files=_PROPFLOW_WORKSPACE,
        hidden_files=_PROPFLOW_HIDDEN,
        test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/propflow.eval.test.mjs"),
    ),

    "incident-ops-platform": LargeNativeTaskSpec(
        id="native/incident-ops-platform",
        label="Plataforma multi-módulo · SLAs, DAG workflows y RBAC (23 archivos · Python)",
        category="Arquitectura multi-módulo",
        runtime="python",
        summary="20 tests ocultos en 23 archivos: calendario laboral de SLAs (feriados, timezone, pausas), RBAC por equipo, bloqueo optimista, motor DAG topológico con dry-run y webhooks idempotentes fuera de orden.",
        prompt=(
            "You are working on `ops_platform`, a multi-module Python 3.12 (stdlib only) incident operations platform "
            "spanning `ops_platform/models`, `ops_platform/storage`, `ops_platform/auth`, `ops_platform/sla`, "
            "`ops_platform/workflows`, `ops_platform/webhooks`, and `ops_platform/services`.\n\n"
            "Read `SPEC.md` completely and inspect all modules across `ops_platform/`. Implement ALL requirements "
            "and fix all bugs:\n"
            "1. Business-hours SLA calendar (`business_minutes_between` skipping nights, weekends, holidays, and "
            "respecting `utc_offset_hours`) plus multi-cycle pause/resume on `waiting_customer`, reopen handling, "
            "and escalation levels (`0`, `1`, `2`).\n"
            "2. Team-scoped RBAC (`admin`, `responder`, `viewer`), optimistic concurrency (`expected_version`), "
            "strict status transition rules, and immutable audit log entries.\n"
            "3. DAG workflow engine validating cycles, missing dependencies, and duplicate step IDs; deterministic "
            "lexicographical topological execution; conditional skipping with `run_if_skipped`; and side-effect-free `dry_run`.\n"
            "4. Idempotent webhook ingestion (`event_id` dedup, out-of-order stale event guard, automatic workflow "
            "triggering on `incident.created`) and team-scoped SLA compliance reporting.\n\n"
            "Keep `create_platform` and all public interfaces compatible with `SPEC.md`. Add thorough unit tests "
            "and verify everything passes with `python -m unittest`."
        ),
        workspace_files=_INCIDENT_WORKSPACE,
        hidden_files=_INCIDENT_HIDDEN,
        test_command=("python", "-B", "-m", "unittest", "discover", "-s", "_hidden_eval", "-p", "test_*.py", "-v"),
    ),
}
