"""Extreme native benchmark 4: Deterministic Raft Consensus with Pre-Vote, Fig. 8 Safety, ReadIndex & Snapshots (Node.js 24 ESM)."""

from __future__ import annotations

import json

from ..tasks_large import LargeNativeTaskSpec

_WORKSPACE: dict[str, str] = {
    "package.json": json.dumps(
        {
            "name": "raft-consensus-sim",
            "version": "1.0.0",
            "type": "module",
            "scripts": {"test": "node --test tests/*.test.mjs"},
        },
        indent=2,
    ) + "\n",
    "README.md": """# Deterministic Raft Consensus Engine & Chaos Simulator

Zero-dependency Node.js (ESM) discrete-event implementation of Raft consensus supporting
Pre-Vote, Figure 8 commit safety, fast log conflict backup, crash-safe durable persistence,
linearizable `readIndex`, and `InstallSnapshot` log compaction.

Run public smoke tests:
```
node --test tests/smoke.test.mjs
```

Read `SPEC.md` completely before implementing.
""",
    "SPEC.md": """# Engineering Specification: Deterministic Raft Consensus (Sections 5–7 + Pre-Vote + ReadIndex)

Implement the Raft consensus node in `src/raft-node.mjs` (compatible with `src/storage.mjs` and
`src/cluster-sim.mjs`) using pure Node.js ESM with ZERO external dependencies and ZERO wall-clock
timers (`setTimeout` / `Math.random` MUST NOT be used — use `tick()` and the injected deterministic seed).

---

## 1. Durable Storage Contract (`src/storage.mjs`)

`MemoryStorage` persists across node crashes & restarts:
- `storage.save({ currentTerm, votedFor, log, snapshot })`
- `storage.load()` -> `{ currentTerm, votedFor, log, snapshot }` (deep-cloned)
  - `log`: array of `{ index, term, command }` for entries strictly after `snapshot.lastIncludedIndex`.
  - `snapshot`: `{ lastIncludedIndex: number, lastIncludedTerm: number, state: Record<string, string> }` (starts at `{ lastIncludedIndex: 0, lastIncludedTerm: 0, state: {} }`).
- **Durability invariant:** `RaftNode` MUST call `storage.save(...)` whenever `currentTerm`,
  `votedFor`, `log`, or `snapshot` changes, BEFORE emitting RPCs or replies.

---

## 2. Deterministic `RaftNode` Public Interface (`src/raft-node.mjs`)

Constructor:
```js
new RaftNode({
  id,                   // string, e.g. 'n1'
  peers,                // string[], all cluster member IDs INCLUDING id (e.g. ['n1','n2','n3','n4','n5'])
  storage,              // MemoryStorage instance
  send,                 // (toId, msg) => void — enqueues outbound RPC
  seed = 1,             // integer deterministic PRNG seed for election timeout jitter
  electionTimeoutMin = 10,
  electionTimeoutMax = 20,
  heartbeatInterval = 3,
  snapshotThreshold = 0, // 0 = disabled; > 0 = compact applied prefix when log.length >= snapshotThreshold
})
```

Methods & getters required by `ClusterSim` and tests:
- `node.tick()`: advances logical clock by 1 tick (drives election timers, pre-vote / election retries, heartbeats, ReadIndex heartbeat confirmation).
- `node.receive(fromId, msg)`: handles an inbound RPC message.
- `node.submit(command)`:
  - `command` is `{ op: 'set', key, value }` or `{ op: 'del', key }` (or `{ op: 'noop' }`).
  - If NOT currently `'leader'`, returns `{ ok: false, leaderId: this.leaderId }`.
  - If `'leader'`, appends `{ index, term: currentTerm, command }` to durable log, persists, immediately broadcasts `AppendEntries` to peers, and returns `{ ok: true, index, term }`.
- `node.readIndex(reqId)`:
  - Initiates a linearizable read identified by `reqId`.
  - If NOT `'leader'`, returns `{ ok: false, leaderId: this.leaderId }`.
  - If `'leader'`, records `readIndex = commitIndex` and sends a fresh heartbeat round to confirm quorum leadership (single-node cluster resolves immediately).
  - Once a majority (including self) acknowledges heartbeats for this round (at the same `currentTerm`) AND `lastApplied >= readIndex`, resolves the read with a snapshot copy of the KV state at that point!
  - If the node steps down from leadership before confirmation, rejects pending reads (`status: 'rejected'`).
  - `node.pollReadResult(reqId)` -> `null` (pending) | `{ status: 'ok', readIndex, state }` | `{ status: 'rejected' }`.
- `node.getState()` -> inspection snapshot:
  ```js
  {
    id,
    role,            // 'follower' | 'pre_candidate' | 'candidate' | 'leader'
    currentTerm,
    votedFor,
    leaderId,        // string | null
    commitIndex,
    lastApplied,
    lastLogIndex,
    lastLogTerm,
    snapshotIndex,   // snapshot.lastIncludedIndex
    snapshotTerm,    // snapshot.lastIncludedTerm
    logLength,       // in-memory log entries after snapshot
    kv,              // shallow/deep copy of applied KV state machine ({ [key]: value })
    appliedLog,      // array of { index, term, command } applied in order since last snapshot (or full history)
  }
  ```
- `node.getEntry(index)` -> `{ index, term, command } | null` (for `index > snapshot.lastIncludedIndex`).
- `node.getTerm(index)` -> term at `index` (returns `0` for `index === 0`, `snapshot.lastIncludedTerm` for `index === snapshot.lastIncludedIndex`, or entry term, or `null` if compacted/missing).

---

## 3. RPC Message Schemas (All JSON-Serializable Plain Objects)

1. **Pre-Vote (Prevents partitioned nodes from disrupting healthy leaders!):**
   - Request: `{ type: 'PreVoteRequest', term: currentTerm + 1, candidateId, lastLogIndex, lastLogTerm }`
     - IMPORTANT: Initiating a Pre-Vote MUST NOT increment `currentTerm` or change `votedFor`!
   - Reply: `{ type: 'PreVoteResponse', term: currentTerm, voteGranted: boolean }`
   - Grant rule: grant pre-vote ONLY IF `msg.term >= currentTerm` AND candidate's log is at least as up-to-date AND receiver has NOT heard from a valid leader within `electionTimeoutMin` ticks!
   - Receiving a `PreVoteRequest` MUST NOT cause a healthy leader/follower to step down or bump its `currentTerm`.
   - Upon receiving a majority of `voteGranted: true` pre-votes (including self), transition to `'candidate'`, increment `currentTerm`, vote for self, persist, and send `RequestVoteRequest`.
2. **Leader Election (`RequestVoteRequest` / `RequestVoteResponse`):**
   - Request: `{ type: 'RequestVoteRequest', term, candidateId, lastLogIndex, lastLogTerm }`
   - Reply: `{ type: 'RequestVoteResponse', term, voteGranted }`
   - Standard Raft log up-to-date check: `(candLastTerm > myLastTerm) || (candLastTerm === myLastTerm && candLastIndex >= myLastIndex)`.
   - Remember `votedFor` durably across restarts — NEVER grant two votes to different candidates in the same term!
   - Upon winning majority: become `'leader'`, initialize `nextIndex[p] = lastLogIndex + 1`, `matchIndex[p] = 0`, immediately send initial heartbeats (`AppendEntriesRequest`).
3. **Log Replication (`AppendEntriesRequest` / `AppendEntriesResponse`):**
   - Request: `{ type: 'AppendEntriesRequest', term, leaderId, prevLogIndex, prevLogTerm, entries, leaderCommit, roundId? }`
   - Reply: `{ type: 'AppendEntriesResponse', term, success, matchIndex, conflictTerm?, conflictIndex?, roundId? }`
   - **CRITICAL Non-Truncation Rule (Stale / Out-of-Order RPC Safety):**
     - When appending `entries` after matching `prevLogIndex`/`prevLogTerm`: iterate through `entries`; ONLY truncate existing suffix if an existing entry at the same index has a **DIFFERENT term**!
     - If all incoming `entries` already exist in the follower's log with matching terms (e.g., an older/shorter reordered `AppendEntries` arrives AFTER a longer one), DO NOT truncate the follower's longer suffix!
   - **Fast Log Conflict Backup:**
     - On `prevLogIndex` mismatch, follower returns `conflictTerm` & `conflictIndex`:
       - If follower's log is shorter than `prevLogIndex`: `conflictTerm = null`, `conflictIndex = lastLogIndex + 1`.
       - If follower has an entry at `prevLogIndex` with conflicting term `T`: `conflictTerm = T`, `conflictIndex =` first index in follower's log with term `T` (or `snapshot.lastIncludedIndex + 1`).
     - Leader uses `conflictTerm` / `conflictIndex` to jump `nextIndex[peer]` back in O(terms) RTTs instead of decrementing by 1!
   - **CRITICAL Figure 8 Commit Safety:**
     - Leader may advance `commitIndex` to `N > commitIndex` ONLY IF a majority of nodes have `matchIndex >= N` AND **`log[N].term === currentTerm`**!
     - NEVER commit an entry from a previous term directly by replica count!
   - **Follower `commitIndex` update:**
     - On success, `commitIndex = Math.max(commitIndex, Math.min(leaderCommit, lastNewEntryIndex))` where `lastNewEntryIndex = prevLogIndex + entries.length` (NOT `follower.lastLogIndex`, which could include unverified tail entries if `entries` was shorter!).
4. **Log Compaction & `InstallSnapshot` (`InstallSnapshotRequest` / `InstallSnapshotResponse`):**
   - When `snapshotThreshold > 0` and `log.length >= snapshotThreshold` and `lastApplied > snapshot.lastIncludedIndex`:
     - Compact all applied entries up to `lastApplied` into `snapshot = { lastIncludedIndex: lastApplied, lastIncludedTerm: termAt(lastApplied), state: clone(kv) }`, slice them out of `log`, and persist to `storage`.
   - When leader needs to send to peer with `nextIndex[peer] <= snapshot.lastIncludedIndex`:
     - Send `{ type: 'InstallSnapshotRequest', term: currentTerm, leaderId: id, lastIncludedIndex, lastIncludedTerm, state: clone(snapshot.state) }`.
   - Follower receiving `InstallSnapshotRequest`:
     - Ignore if `msg.term < currentTerm` (reply with `currentTerm`).
     - If `msg.lastIncludedIndex <= snapshot.lastIncludedIndex` (stale snapshot), reply success with current `snapshot.lastIncludedIndex` without rolling back state!
     - Otherwise install snapshot, preserve any existing log entries strictly after `lastIncludedIndex` ONLY if the entry at `lastIncludedIndex` matched `lastIncludedTerm` (otherwise discard log), update `commitIndex = Math.max(commitIndex, lastIncludedIndex)`, `lastApplied = lastIncludedIndex`, replace `kv` with cloned `msg.state`, persist, and reply `{ type: 'InstallSnapshotResponse', term: currentTerm, matchIndex: lastIncludedIndex }`.

---

## 4. State Machine Semantics

- Deterministic KV store starting empty `{}`:
  - `{ op: 'set', key, value }` -> `kv[key] = value`
  - `{ op: 'del', key }` -> `delete kv[key]`
  - `{ op: 'noop' }` -> no-op
- Entries are applied immediately whenever `commitIndex` advances (and during `tick()`), strictly in index order `lastApplied + 1 .. commitIndex`.
""",
    "src/storage.mjs": """export class MemoryStorage {
  constructor() {
    this._state = {
      currentTerm: 0,
      votedFor: null,
      log: [],
      snapshot: { lastIncludedIndex: 0, lastIncludedTerm: 0, state: {} },
    };
    this.saveCount = 0;
  }

  save(data) {
    this._state = structuredClone({
      currentTerm: data.currentTerm ?? 0,
      votedFor: data.votedFor ?? null,
      log: data.log ?? [],
      snapshot: data.snapshot ?? { lastIncludedIndex: 0, lastIncludedTerm: 0, state: {} },
    });
    this.saveCount++;
  }

  load() {
    return structuredClone(this._state);
  }
}
""",
    "src/raft-node.mjs": """export class RaftNode {
  constructor({
    id,
    peers,
    storage,
    send,
    seed = 1,
    electionTimeoutMin = 10,
    electionTimeoutMax = 20,
    heartbeatInterval = 3,
    snapshotThreshold = 0,
  }) {
    this.id = id;
    this.peers = [...peers];
    this.storage = storage;
    this.send = send;
    this.electionTimeoutMin = electionTimeoutMin;
    this.electionTimeoutMax = electionTimeoutMax;
    this.heartbeatInterval = heartbeatInterval;
    this.snapshotThreshold = snapshotThreshold;
    this._rng = (seed >>> 0) || 1;

    const loaded = storage.load();
    this.currentTerm = loaded.currentTerm;
    this.votedFor = loaded.votedFor;
    this.log = loaded.log;
    this.snapshot = loaded.snapshot;

    this.role = 'follower';
    this.leaderId = null;
    this.commitIndex = this.snapshot.lastIncludedIndex;
    this.lastApplied = this.snapshot.lastIncludedIndex;
    this.kv = structuredClone(this.snapshot.state);
    this.appliedLog = [];
    this._ticks = 0;
    this._timeout = electionTimeoutMin + (this._nextRand() % (electionTimeoutMax - electionTimeoutMin + 1));
    this._votes = new Set();
    this._reads = new Map();
  }

  _nextRand() {
    this._rng = (Math.imul(this._rng, 1664525) + 1013904223) >>> 0;
    return this._rng;
  }

  _persist() {
    this.storage.save({
      currentTerm: this.currentTerm,
      votedFor: this.votedFor,
      log: this.log,
      snapshot: this.snapshot,
    });
  }

  get lastLogIndex() {
    return this.log.length > 0 ? this.log[this.log.length - 1].index : this.snapshot.lastIncludedIndex;
  }

  get lastLogTerm() {
    return this.log.length > 0 ? this.log[this.log.length - 1].term : this.snapshot.lastIncludedTerm;
  }

  getEntry(index) {
    const offset = index - this.snapshot.lastIncludedIndex - 1;
    if (offset < 0 || offset >= this.log.length) return null;
    return this.log[offset];
  }

  getTerm(index) {
    if (index === 0) return 0;
    if (index === this.snapshot.lastIncludedIndex) return this.snapshot.lastIncludedTerm;
    const entry = this.getEntry(index);
    return entry ? entry.term : null;
  }

  tick() {
    this._ticks++;
    if (this.role === 'leader') {
      if (this._ticks >= this.heartbeatInterval) {
        this._ticks = 0;
        for (const p of this.peers) {
          if (p === this.id) continue;
          this.send(p, {
            type: 'AppendEntriesRequest',
            term: this.currentTerm,
            leaderId: this.id,
            prevLogIndex: this.lastLogIndex,
            prevLogTerm: this.lastLogTerm,
            entries: [],
            leaderCommit: this.commitIndex,
          });
        }
      }
      return;
    }
    if (this._ticks >= this._timeout) {
      this._ticks = 0;
      this.role = 'candidate';
      this.currentTerm++;
      this.votedFor = this.id;
      this._votes = new Set([this.id]);
      this._persist();
      for (const p of this.peers) {
        if (p === this.id) continue;
        this.send(p, {
          type: 'RequestVoteRequest',
          term: this.currentTerm,
          candidateId: this.id,
          lastLogIndex: this.lastLogIndex,
          lastLogTerm: this.lastLogTerm,
        });
      }
    }
  }

  receive(fromId, msg) {
    if (msg.term > this.currentTerm) {
      this.currentTerm = msg.term;
      this.role = 'follower';
      this.votedFor = null;
      this._persist();
    }
    if (msg.type === 'RequestVoteRequest') {
      const grant = msg.term === this.currentTerm && (this.votedFor === null || this.votedFor === msg.candidateId);
      if (grant) {
        this.votedFor = msg.candidateId;
        this._ticks = 0;
        this._persist();
      }
      this.send(fromId, { type: 'RequestVoteResponse', term: this.currentTerm, voteGranted: grant });
    } else if (msg.type === 'RequestVoteResponse' && this.role === 'candidate' && msg.term === this.currentTerm) {
      if (msg.voteGranted) {
        this._votes.add(fromId);
        if (this._votes.size > Math.floor(this.peers.length / 2)) {
          this.role = 'leader';
          this.leaderId = this.id;
          this._ticks = 0;
        }
      }
    } else if (msg.type === 'AppendEntriesRequest') {
      if (msg.term < this.currentTerm) {
        this.send(fromId, { type: 'AppendEntriesResponse', term: this.currentTerm, success: false, matchIndex: 0 });
        return;
      }
      this.role = 'follower';
      this.leaderId = msg.leaderId;
      this._ticks = 0;
      this.send(fromId, { type: 'AppendEntriesResponse', term: this.currentTerm, success: true, matchIndex: this.lastLogIndex });
    }
  }

  submit(command) {
    if (this.role !== 'leader') return { ok: false, leaderId: this.leaderId };
    const entry = { index: this.lastLogIndex + 1, term: this.currentTerm, command: structuredClone(command) };
    this.log.push(entry);
    this._persist();
    return { ok: true, index: entry.index, term: entry.term };
  }

  readIndex(reqId) {
    return { ok: false, leaderId: this.leaderId };
  }

  pollReadResult(reqId) {
    return this._reads.get(reqId) ?? null;
  }

  getState() {
    return {
      id: this.id,
      role: this.role,
      currentTerm: this.currentTerm,
      votedFor: this.votedFor,
      leaderId: this.leaderId,
      commitIndex: this.commitIndex,
      lastApplied: this.lastApplied,
      lastLogIndex: this.lastLogIndex,
      lastLogTerm: this.lastLogTerm,
      snapshotIndex: this.snapshot.lastIncludedIndex,
      snapshotTerm: this.snapshot.lastIncludedTerm,
      logLength: this.log.length,
      kv: structuredClone(this.kv),
      appliedLog: structuredClone(this.appliedLog),
    };
  }
}
""",
    "src/cluster-sim.mjs": """import { MemoryStorage } from './storage.mjs';
import { RaftNode } from './raft-node.mjs';

export class ClusterSim {
  constructor(nodeIds, options = {}) {
    this.nodeIds = [...nodeIds];
    this.options = options;
    this.storages = new Map();
    this.nodes = new Map();
    this.crashed = new Set();
    this.blockedLinks = new Set(); // "from->to"
    this.queue = [];
    this.dropRate = options.dropRate ?? 0;
    this.dupRate = options.dupRate ?? 0;
    this.reorder = options.reorder ?? false;
    this.tickCount = 0;
    this._rng = (options.seed ?? 42) >>> 0 || 1;
    this.leadersByTerm = new Map(); // term -> Set<nodeId>
    this.rpcCount = 0;

    for (let i = 0; i < this.nodeIds.length; i++) {
      const id = this.nodeIds[i];
      const storage = new MemoryStorage();
      this.storages.set(id, storage);
      this._spawn(id, (options.seed ?? 42) * 31 + i + 7);
    }
  }

  _rand() {
    this._rng = (Math.imul(this._rng, 1664525) + 1013904223) >>> 0;
    return this._rng / 4294967296;
  }

  _spawn(id, seed) {
    const node = new RaftNode({
      id,
      peers: this.nodeIds,
      storage: this.storages.get(id),
      send: (to, msg) => this._enqueue(id, to, msg),
      seed,
      electionTimeoutMin: this.options.electionTimeoutMin ?? 10,
      electionTimeoutMax: this.options.electionTimeoutMax ?? 20,
      heartbeatInterval: this.options.heartbeatInterval ?? 3,
      snapshotThreshold: this.options.snapshotThreshold ?? 0,
    });
    this.nodes.set(id, node);
    return node;
  }

  _enqueue(from, to, msg) {
    this.rpcCount++;
    if (this.crashed.has(from) || this.crashed.has(to)) return;
    if (this.blockedLinks.has(`${from}->${to}`)) return;
    if (this.dropRate > 0 && this._rand() < this.dropRate) return;
    const clone = structuredClone(msg);
    this.queue.push({ from, to, msg: clone });
    if (this.dupRate > 0 && this._rand() < this.dupRate) {
      this.queue.push({ from, to, msg: structuredClone(msg) });
    }
  }

  blockLink(from, to) { this.blockedLinks.add(`${from}->${to}`); }
  unblockLink(from, to) { this.blockedLinks.delete(`${from}->${to}`); }

  partition(groups) {
    this.blockedLinks.clear();
    for (const a of this.nodeIds) {
      for (const b of this.nodeIds) {
        if (a === b) continue;
        const ga = groups.findIndex(g => g.includes(a));
        const gb = groups.findIndex(g => g.includes(b));
        if (ga !== gb) this.blockedLinks.add(`${a}->${b}`);
      }
    }
  }

  heal() { this.blockedLinks.clear(); }

  crash(id) {
    this.crashed.add(id);
    this.queue = this.queue.filter(m => m.from !== id && m.to !== id);
  }

  restart(id) {
    this.crashed.delete(id);
    return this._spawn(id, ((this._rng ^ this.tickCount) >>> 0) + 13);
  }

  step(ticks = 1) {
    for (let t = 0; t < ticks; t++) {
      this.tickCount++;
      for (const id of this.nodeIds) {
        if (!this.crashed.has(id)) this.nodes.get(id).tick();
      }
      this.deliverAll();
      this._recordLeaders();
    }
  }

  deliverAll(maxMsgs = 500) {
    let delivered = 0;
    while (this.queue.length > 0 && delivered < maxMsgs) {
      let idx = 0;
      if (this.reorder && this.queue.length > 1) {
        idx = Math.floor(this._rand() * this.queue.length);
      }
      const [item] = this.queue.splice(idx, 1);
      if (this.crashed.has(item.to) || this.blockedLinks.has(`${item.from}->${item.to}`)) continue;
      this.nodes.get(item.to).receive(item.from, item.msg);
      delivered++;
    }
  }

  _recordLeaders() {
    for (const id of this.nodeIds) {
      if (this.crashed.has(id)) continue;
      const st = this.nodes.get(id).getState();
      if (st.role === 'leader') {
        if (!this.leadersByTerm.has(st.currentTerm)) this.leadersByTerm.set(st.currentTerm, new Set());
        this.leadersByTerm.get(st.currentTerm).add(id);
      }
    }
  }

  leaders() {
    return this.nodeIds
      .filter(id => !this.crashed.has(id) && this.nodes.get(id).getState().role === 'leader')
      .map(id => this.nodes.get(id));
  }

  waitForLeader(maxTicks = 100) {
    for (let i = 0; i < maxTicks; i++) {
      const ls = this.leaders();
      if (ls.length === 1) return ls[0];
      this.step(1);
    }
    return null;
  }

  assertSafetyInvariants() {
    // 1. Election safety: at most 1 leader per term
    for (const [term, set] of this.leadersByTerm) {
      if (set.size > 1) {
        throw new Error(`Election safety violated in term ${term}: leaders=${[...set].join(',')}`);
      }
    }
    // 2. Log matching: same index + same term => identical command
    const seen = new Map();
    for (const id of this.nodeIds) {
      if (this.crashed.has(id)) continue;
      const node = this.nodes.get(id);
      const st = node.getState();
      for (let idx = st.snapshotIndex + 1; idx <= st.lastLogIndex; idx++) {
        const entry = node.getEntry(idx);
        if (!entry) continue;
        const key = `${entry.index}:${entry.term}`;
        const cmd = JSON.stringify(entry.command);
        if (seen.has(key) && seen.get(key) !== cmd) {
          throw new Error(`Log matching violated at ${key}: ${seen.get(key)} vs ${cmd}`);
        }
        seen.set(key, cmd);
      }
    }
    // 3. State machine safety: same committed index => identical applied command across all nodes
    const committedByIndex = new Map();
    for (const id of this.nodeIds) {
      if (this.crashed.has(id)) continue;
      const st = this.nodes.get(id).getState();
      for (const item of st.appliedLog) {
        const serialized = JSON.stringify({ term: item.term, command: item.command });
        if (committedByIndex.has(item.index) && committedByIndex.get(item.index) !== serialized) {
          throw new Error(`State machine safety violated at index ${item.index}`);
        }
        committedByIndex.set(item.index, serialized);
      }
    }
  }
}
""",
    "tests/smoke.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { ClusterSim } from '../src/cluster-sim.mjs';

test('smoke: 3-node cluster elects a single leader', () => {
  const sim = new ClusterSim(['n1', 'n2', 'n3'], { seed: 7 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader, 'Expected a leader to be elected');
  sim.assertSafetyInvariants();
});
""",
}

_HIDDEN: dict[str, str] = {
    "_hidden_eval/raft.eval.test.mjs": """import test from 'node:test';
import assert from 'node:assert/strict';
import { ClusterSim } from '../src/cluster-sim.mjs';
import { MemoryStorage } from '../src/storage.mjs';
import { RaftNode } from '../src/raft-node.mjs';

const IDS5 = ['n1', 'n2', 'n3', 'n4', 'n5'];

test('01 initial election produces exactly one leader in 5-node cluster', () => {
  const sim = new ClusterSim(IDS5, { seed: 101 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  sim.step(25);
  assert.equal(sim.leaders().length, 1);
  sim.assertSafetyInvariants();
});

test('02 basic replication and deterministic KV state machine convergence', () => {
  const sim = new ClusterSim(IDS5, { seed: 102 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  assert.equal(leader.submit({ op: 'set', key: 'a', value: '1' }).ok, true);
  assert.equal(leader.submit({ op: 'set', key: 'b', value: '2' }).ok, true);
  assert.equal(leader.submit({ op: 'del', key: 'a' }).ok, true);
  sim.step(30);
  for (const id of IDS5) {
    assert.deepEqual(sim.nodes.get(id).getState().kv, { b: '2' });
  }
  sim.assertSafetyInvariants();
});

test('03 Figure 8 safety: leader MUST NOT commit old-term entry by replica count alone', () => {
  // Construct exact Raft Paper Figure 8 scenario:
  // Leader n1 in term >= 4 has entry (idx=2, term=2) replicated on n1, n2, n3 (a majority!),
  // while n4 & n5 have term 3 at idx=2. n1 MUST NOT commit idx=2 until a current-term entry is replicated!
  const s1 = new MemoryStorage();
  s1.save({
    currentTerm: 3,
    votedFor: null,
    log: [
      { index: 1, term: 1, command: { op: 'set', key: 'k', value: 'v1' } },
      { index: 2, term: 2, command: { op: 'set', key: 'k', value: 'old_term_entry' } },
    ],
    snapshot: { lastIncludedIndex: 0, lastIncludedTerm: 0, state: {} },
  });
  const sent = [];
  const leader = new RaftNode({
    id: 'n1',
    peers: IDS5,
    storage: s1,
    send: (to, msg) => sent.push({ to, msg }),
    seed: 5,
    electionTimeoutMin: 5,
    electionTimeoutMax: 5,
  });
  // Tick until pre-vote/vote starts and grant votes from n2 and n3
  for (let i = 0; i < 12 && leader.getState().role !== 'leader'; i++) {
    leader.tick();
    while (sent.length > 0) {
      const { to, msg } = sent.shift();
      if ((to === 'n2' || to === 'n3') && msg.type === 'PreVoteRequest') {
        leader.receive(to, { type: 'PreVoteResponse', term: msg.term - 1, voteGranted: true });
      } else if ((to === 'n2' || to === 'n3') && msg.type === 'RequestVoteRequest') {
        leader.receive(to, { type: 'RequestVoteResponse', term: msg.term, voteGranted: true });
      }
    }
  }
  assert.equal(leader.getState().role, 'leader');
  const leaderTerm = leader.getState().currentTerm;
  assert.ok(leaderTerm >= 4);

  // Acknowledge idx=2 (term 2) on BOTH n2 and n3 -> now on 3/5 nodes (majority!)
  leader.receive('n2', { type: 'AppendEntriesResponse', term: leaderTerm, success: true, matchIndex: 2 });
  leader.receive('n3', { type: 'AppendEntriesResponse', term: leaderTerm, success: true, matchIndex: 2 });
  assert.ok(
    leader.getState().commitIndex < 2,
    `Figure 8 violation! Leader committed old-term idx=2 in term ${leaderTerm} (commitIndex=${leader.getState().commitIndex})`,
  );

  // Now submit a CURRENT-term entry (idx=3) and replicate on n2 & n3 -> NOW idx=2 and idx=3 commit!
  const sub = leader.submit({ op: 'set', key: 'k', value: 'current_term_entry' });
  assert.equal(sub.ok, true);
  leader.receive('n2', { type: 'AppendEntriesResponse', term: leaderTerm, success: true, matchIndex: sub.index });
  leader.receive('n3', { type: 'AppendEntriesResponse', term: leaderTerm, success: true, matchIndex: sub.index });
  assert.equal(leader.getState().commitIndex, sub.index);
  assert.equal(leader.getState().kv.k, 'current_term_entry');
});

test('04 stale out-of-order AppendEntries MUST NOT truncate matching follower suffix', () => {
  const storage = new MemoryStorage();
  const sent = [];
  const follower = new RaftNode({ id: 'n2', peers: IDS5, storage, send: (to, msg) => sent.push({ to, msg }), seed: 9 });

  // First receives entries 1, 2, 3 in term 2
  follower.receive('n1', {
    type: 'AppendEntriesRequest',
    term: 2,
    leaderId: 'n1',
    prevLogIndex: 0,
    prevLogTerm: 0,
    entries: [
      { index: 1, term: 2, command: { op: 'set', key: 'a', value: '1' } },
      { index: 2, term: 2, command: { op: 'set', key: 'b', value: '2' } },
      { index: 3, term: 2, command: { op: 'set', key: 'c', value: '3' } },
    ],
    leaderCommit: 3,
  });
  assert.equal(follower.getState().lastLogIndex, 3);

  // Delayed/reordered shorter AppendEntries containing only entry 1 arrives!
  follower.receive('n1', {
    type: 'AppendEntriesRequest',
    term: 2,
    leaderId: 'n1',
    prevLogIndex: 0,
    prevLogTerm: 0,
    entries: [{ index: 1, term: 2, command: { op: 'set', key: 'a', value: '1' } }],
    leaderCommit: 1,
  });
  assert.equal(follower.getState().lastLogIndex, 3, 'Stale AppendEntries truncated matching suffix!');
  assert.equal(follower.getState().commitIndex, 3, 'Stale AppendEntries rolled back commitIndex!');
  assert.deepEqual(follower.getEntry(3)?.command, { op: 'set', key: 'c', value: '3' });
});

test('05 Pre-Vote prevents partitioned follower from bumping term or disrupting healthy leader', () => {
  const sim = new ClusterSim(IDS5, { seed: 205 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  sim.step(20);
  const stableTerm = leader.getState().currentTerm;
  const victim = IDS5.find(id => id !== leader.id);

  // Isolate 1 follower for 100 ticks
  sim.partition([[victim], IDS5.filter(id => id !== victim)]);
  sim.step(100);
  assert.equal(
    sim.nodes.get(victim).getState().currentTerm,
    stableTerm,
    'Partitioned follower bumped currentTerm despite Pre-Vote!',
  );

  // Heal partition: original leader MUST keep leadership at the exact same term!
  sim.heal();
  sim.step(40);
  assert.equal(leader.getState().role, 'leader');
  assert.equal(leader.getState().currentTerm, stableTerm);
  sim.assertSafetyInvariants();
});

test('06 persistence across crash/restart prevents double-voting in same term', () => {
  const storage = new MemoryStorage();
  const sent = [];
  const n1 = new RaftNode({ id: 'n1', peers: IDS5, storage, send: (to, msg) => sent.push({ to, msg }), seed: 3 });

  n1.receive('n2', { type: 'RequestVoteRequest', term: 3, candidateId: 'n2', lastLogIndex: 0, lastLogTerm: 0 });
  const r1 = sent.pop().msg;
  assert.equal(r1.voteGranted, true);

  // Crash & restart from same durable storage!
  const n1Restarted = new RaftNode({ id: 'n1', peers: IDS5, storage, send: (to, msg) => sent.push({ to, msg }), seed: 4 });
  n1Restarted.receive('n3', { type: 'RequestVoteRequest', term: 3, candidateId: 'n3', lastLogIndex: 0, lastLogTerm: 0 });
  const r2 = sent.pop().msg;
  assert.equal(r2.voteGranted, false, 'Restarted node double-voted in term 3!');
});

test('07 leader crash failover preserves all committed entries (Leader Completeness)', () => {
  const sim = new ClusterSim(IDS5, { seed: 307 });
  const leader1 = sim.waitForLeader(80);
  assert.ok(leader1);
  for (let i = 1; i <= 5; i++) leader1.submit({ op: 'set', key: `k${i}`, value: `v${i}` });
  sim.step(30);

  sim.crash(leader1.id);
  const leader2 = sim.waitForLeader(100);
  assert.ok(leader2 && leader2.id !== leader1.id);
  assert.equal(leader2.submit({ op: 'set', key: 'after', value: 'ok' }).ok, true);
  sim.step(30);

  sim.restart(leader1.id);
  sim.step(40);
  for (const id of IDS5) {
    const kv = sim.nodes.get(id).getState().kv;
    assert.equal(kv.k5, 'v5');
    assert.equal(kv.after, 'ok');
  }
  sim.assertSafetyInvariants();
});

test('08 split-brain partition: minority cannot commit, heals and truncates conflicting entries', () => {
  const sim = new ClusterSim(IDS5, { seed: 408 });
  const oldLeader = sim.waitForLeader(80);
  assert.ok(oldLeader);
  oldLeader.submit({ op: 'set', key: 'base', value: '1' });
  sim.step(25);

  const others = IDS5.filter(id => id !== oldLeader.id);
  const minority = [oldLeader.id, others[0]];
  const majority = others.slice(1);
  sim.partition([minority, majority]);

  // Submit uncommitted writes on isolated old leader
  oldLeader.submit({ op: 'set', key: 'ghost', value: 'bad' });
  oldLeader.submit({ op: 'set', key: 'base', value: 'stale' });
  sim.step(80);

  // Majority elects new leader and commits authoritative writes
  const newLeader = majority.map(id => sim.nodes.get(id)).find(n => n.getState().role === 'leader');
  assert.ok(newLeader, 'Majority partition failed to elect new leader');
  newLeader.submit({ op: 'set', key: 'base', value: '2' });
  newLeader.submit({ op: 'set', key: 'real', value: 'yes' });
  sim.step(35);

  // Old leader must NOT have committed 'ghost'
  assert.equal(oldLeader.getState().kv.ghost, undefined);

  // Heal and converge
  sim.heal();
  sim.step(50);
  for (const id of IDS5) {
    assert.deepEqual(sim.nodes.get(id).getState().kv, { base: '2', real: 'yes' });
  }
  sim.assertSafetyInvariants();
});

test('09 linearizable readIndex rejects stale reads on partitioned old leader', () => {
  const sim = new ClusterSim(IDS5, { seed: 509 });
  const oldLeader = sim.waitForLeader(80);
  assert.ok(oldLeader);
  oldLeader.submit({ op: 'set', key: 'x', value: 'v1' });
  sim.step(25);

  const majority = IDS5.filter(id => id !== oldLeader.id);
  sim.partition([[oldLeader.id], majority]);

  // Issue linearizable read on isolated old leader
  const req = oldLeader.readIndex('stale-read-1');
  assert.equal(req.ok, true);
  sim.step(40);
  // Majority commits v2
  const newLeader = majority.map(id => sim.nodes.get(id)).find(n => n.getState().role === 'leader');
  assert.ok(newLeader);
  newLeader.submit({ op: 'set', key: 'x', value: 'v2' });
  sim.step(30);

  // Isolated old leader MUST NOT have returned stale 'v1'!
  const staleRes = oldLeader.pollReadResult('stale-read-1');
  assert.notEqual(staleRes?.status, 'ok', 'Partitioned stale leader served a stale linearizable read!');

  // On heal, old leader steps down and rejects the pending read
  sim.heal();
  sim.step(30);
  assert.equal(oldLeader.pollReadResult('stale-read-1')?.status, 'rejected');
});

test('10 linearizable readIndex confirms quorum and returns fresh committed state', () => {
  const sim = new ClusterSim(IDS5, { seed: 610 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  leader.submit({ op: 'set', key: 'price', value: '99' });
  sim.step(20);
  const r = leader.readIndex('read-ok-1');
  assert.equal(r.ok, true);
  sim.step(15);
  const res = leader.pollReadResult('read-ok-1');
  assert.equal(res?.status, 'ok');
  assert.equal(res.state.price, '99');
});

test('11 fast log conflict backup converges 80 conflicting entries in <= 15 ticks', () => {
  const sim = new ClusterSim(IDS5, { seed: 711 });
  const l1 = sim.waitForLeader(80);
  assert.ok(l1);
  const t1 = l1.getState().currentTerm;
  l1.submit({ op: 'set', key: 'init', value: 'ok' });
  sim.step(20);

  // Crash lagId and inject 80 bogus uncommitted entries from term t1 into its durable storage
  const lagId = IDS5.find(id => id !== l1.id);
  sim.crash(lagId);
  const stData = sim.storages.get(lagId).load();
  const baseIdx = stData.log[stData.log.length - 1]?.index ?? 0;
  for (let i = 1; i <= 80; i++) {
    stData.log.push({ index: baseIdx + i, term: t1, command: { op: 'set', key: 'bogus', value: `${i}` } });
  }
  sim.storages.get(lagId).save(stData);

  // Crash l1 so remaining 3 nodes elect l2 in a strictly higher term and commit 80 real entries
  sim.crash(l1.id);
  const l2 = sim.waitForLeader(100);
  assert.ok(l2 && l2.getState().currentTerm > t1);
  for (let i = 1; i <= 80; i++) l2.submit({ op: 'set', key: 'k', value: `v${i}` });
  sim.step(20);

  // Restart l1, let it catch up, then crash l2 so l3 is elected with nextIndex[lagId] >= baseIdx + 81
  sim.restart(l1.id);
  sim.step(20);
  sim.crash(l2.id);
  const l3 = sim.waitForLeader(100);
  assert.ok(l3 && l3.getState().currentTerm > l2.getState().currentTerm);

  // Restart lagId: naive nextIndex-- would take ~240 ticks; fast conflict backup converges in <= 15 ticks!
  sim.restart(lagId);
  sim.step(15);
  assert.deepEqual(sim.nodes.get(lagId).getState().kv, { init: 'ok', k: 'v80' });
  sim.assertSafetyInvariants();
});

test('12 log compaction shrinks in-memory logs when snapshotThreshold is exceeded', () => {
  const sim = new ClusterSim(IDS5, { seed: 812, snapshotThreshold: 10 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  for (let i = 1; i <= 35; i++) {
    leader.submit({ op: 'set', key: `k${i % 8}`, value: `val-${i}` });
    sim.step(4);
  }
  sim.step(25);
  for (const id of IDS5) {
    const st = sim.nodes.get(id).getState();
    assert.ok(st.snapshotIndex >= 20, `Node ${id} did not compact (snapshotIndex=${st.snapshotIndex})`);
    assert.ok(st.logLength < 15, `Node ${id} log still huge (logLength=${st.logLength})`);
    assert.equal(st.kv.k3, 'val-35');
  }
  sim.assertSafetyInvariants();
});

test('13 InstallSnapshot brings partitioned follower up to date after compaction', () => {
  const sim = new ClusterSim(IDS5, { seed: 913, snapshotThreshold: 8 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  const lagId = IDS5.find(id => id !== leader.id);

  sim.partition([[lagId], IDS5.filter(id => id !== lagId)]);
  for (let i = 1; i <= 30; i++) {
    const cur = sim.leaders().find(n => n.id !== lagId);
    assert.ok(cur);
    cur.submit({ op: 'set', key: `item${i % 5}`, value: `v${i}` });
    sim.step(4);
  }
  sim.step(20);
  assert.ok(sim.leaders()[0].getState().snapshotIndex >= 20);

  // Heal partitioned follower: leader MUST send InstallSnapshot and catch it up!
  sim.heal();
  sim.step(45);
  const expected = sim.leaders()[0].getState().kv;
  assert.deepEqual(sim.nodes.get(lagId).getState().kv, expected);
  assert.ok(sim.nodes.get(lagId).getState().snapshotIndex >= 20);

  // Subsequent entries replicate cleanly after snapshot install
  sim.leaders()[0].submit({ op: 'set', key: 'post_snap', value: 'done' });
  sim.step(25);
  assert.equal(sim.nodes.get(lagId).getState().kv.post_snap, 'done');
  sim.assertSafetyInvariants();
});

test('14 crash and restart after compaction recovers exact snapshot + trailing log', () => {
  const sim = new ClusterSim(['n1', 'n2', 'n3'], { seed: 1014, snapshotThreshold: 8 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  for (let i = 1; i <= 22; i++) {
    leader.submit({ op: 'set', key: `k${i % 4}`, value: `v${i}` });
    sim.step(4);
  }
  sim.step(20);
  const target = ['n1', 'n2', 'n3'].find(id => id !== leader.id);
  const before = sim.nodes.get(target).getState().kv;
  sim.crash(target);
  const restarted = sim.restart(target);
  sim.step(10); // Leader heartbeat delivers leaderCommit so persisted trailing log replays
  assert.deepEqual(restarted.getState().kv, before);
  leader.submit({ op: 'set', key: 'after_restart', value: 'ok' });
  sim.step(25);
  assert.equal(restarted.getState().kv.after_restart, 'ok');
  sim.assertSafetyInvariants();
});

test('15 resilient to heavy RPC duplication and random message reordering', () => {
  const sim = new ClusterSim(IDS5, { seed: 1115, dupRate: 0.6, reorder: true });
  const leader = sim.waitForLeader(100);
  assert.ok(leader);
  for (let i = 1; i <= 20; i++) {
    const cur = sim.leaders()[0];
    if (cur) cur.submit({ op: 'set', key: `k${i % 6}`, value: `v${i}` });
    sim.step(5);
  }
  sim.dupRate = 0;
  sim.reorder = false;
  sim.step(40);
  const ref = sim.nodes.get(IDS5[0]).getState().kv;
  for (const id of IDS5) assert.deepEqual(sim.nodes.get(id).getState().kv, ref);
  assert.ok(Object.keys(ref).length >= 5);
  sim.assertSafetyInvariants();
});

test('16 asymmetric network partition maintains Election and State Machine Safety', () => {
  const sim = new ClusterSim(IDS5, { seed: 1216 });
  const leader = sim.waitForLeader(80);
  assert.ok(leader);
  leader.submit({ op: 'set', key: 'a', value: '1' });
  sim.step(20);

  // One-way blackhole: leader can send to n2/n3/n4/n5, but cannot receive replies from 3 of them!
  const others = IDS5.filter(id => id !== leader.id);
  for (const id of others.slice(0, 3)) sim.blockLink(id, leader.id);
  sim.step(90);
  sim.assertSafetyInvariants();

  const active = sim.leaders().find(n => n.id !== leader.id);
  if (active) active.submit({ op: 'set', key: 'b', value: '2' });
  sim.heal();
  sim.step(50);
  const ref = sim.nodes.get(IDS5[0]).getState().kv;
  for (const id of IDS5) assert.deepEqual(sim.nodes.get(id).getState().kv, ref);
  sim.assertSafetyInvariants();
});

test('17 adversarial chaos fuzz (Seed A: drops, dups, reorder, partitions, crashes, snapshots)', () => {
  const sim = new ClusterSim(IDS5, { seed: 202601, dropRate: 0.2, dupRate: 0.15, reorder: true, snapshotThreshold: 8 });
  let prng = 99123;
  const rand = () => { prng = (Math.imul(prng, 1664525) + 1013904223) >>> 0; return prng / 4294967296; };

  let submitted = 0;
  for (let tick = 0; tick < 280; tick++) {
    sim.step(1);
    sim.assertSafetyInvariants();
    if (tick % 7 === 0) {
      const ls = sim.leaders();
      if (ls.length > 0) {
        const l = ls[Math.floor(rand() * ls.length)];
        const res = l.submit({ op: rand() < 0.8 ? 'set' : 'del', key: `k${tick % 6}`, value: `v${tick}` });
        if (res.ok) submitted++;
      }
    }
    if (tick === 60) sim.partition([['n1', 'n2'], ['n3', 'n4', 'n5']]);
    if (tick === 115) sim.heal();
    if (tick === 140) {
      const ls = sim.leaders();
      if (ls.length > 0) sim.crash(ls[0].id);
    }
    if (tick === 185) {
      for (const id of [...sim.crashed]) sim.restart(id);
    }
    if (tick === 210) sim.partition([['n1', 'n3', 'n5'], ['n2', 'n4']]);
    if (tick === 255) sim.heal();
  }

  // Heal all faults & verify full convergence + post-chaos liveness
  sim.dropRate = 0;
  sim.dupRate = 0;
  sim.reorder = false;
  sim.heal();
  for (const id of [...sim.crashed]) sim.restart(id);
  const finalLeader = sim.waitForLeader(100);
  assert.ok(finalLeader, 'Cluster failed to elect leader after chaos healed');
  finalLeader.submit({ op: 'set', key: 'sentinel', value: 'converged' });
  sim.step(60);
  sim.assertSafetyInvariants();
  assert.ok(submitted > 5);
  const expected = finalLeader.getState().kv;
  assert.equal(expected.sentinel, 'converged');
  for (const id of IDS5) assert.deepEqual(sim.nodes.get(id).getState().kv, expected);
});

test('18 adversarial chaos fuzz (Seed B: concurrent writes + linearizable readIndex verification)', () => {
  const sim = new ClusterSim(IDS5, { seed: 202602, dropRate: 0.15, dupRate: 0.15, reorder: true, snapshotThreshold: 10 });
  let lastCommittedCounter = 0;
  const pendingWrites = new Map(); // index -> { counter, term }
  const pendingReads = []; // { nodeId, reqId, minExpected }
  let completedReads = 0;

  for (let tick = 0; tick < 260; tick++) {
    sim.step(1);
    sim.assertSafetyInvariants();

    // Update highest known committed counter across all nodes
    for (const id of IDS5) {
      if (sim.crashed.has(id)) continue;
      const val = Number(sim.nodes.get(id).getState().kv.counter ?? 0);
      if (val > lastCommittedCounter) lastCommittedCounter = val;
    }

    if (tick % 9 === 0) {
      const ls = sim.leaders();
      if (ls.length > 0) {
        const l = ls[0];
        const nextVal = lastCommittedCounter + 1;
        const r = l.submit({ op: 'set', key: 'counter', value: String(nextVal) });
        if (r.ok) pendingWrites.set(r.index, { counter: nextVal, term: r.term });
      }
    }
    if (tick % 13 === 0) {
      const ls = sim.leaders();
      if (ls.length > 0) {
        const reqId = `r-${tick}`;
        const minExpected = lastCommittedCounter;
        if (ls[0].readIndex(reqId).ok) pendingReads.push({ nodeId: ls[0].id, reqId, minExpected });
      }
    }
    if (tick === 75) sim.partition([['n1', 'n4'], ['n2', 'n3', 'n5']]);
    if (tick === 130) sim.heal();
    if (tick === 170) sim.crash('n2');
    if (tick === 210) sim.restart('n2');

    // Verify every completed linearizable read never sees a value older than minExpected!
    for (let i = pendingReads.length - 1; i >= 0; i--) {
      const item = pendingReads[i];
      if (sim.crashed.has(item.nodeId)) { pendingReads.splice(i, 1); continue; }
      const res = sim.nodes.get(item.nodeId).pollReadResult(item.reqId);
      if (res) {
        pendingReads.splice(i, 1);
        if (res.status === 'ok') {
          completedReads++;
          const observed = Number(res.state.counter ?? 0);
          assert.ok(
            observed >= item.minExpected,
            `Linearizability violation! read ${item.reqId} saw counter=${observed} < committed ${item.minExpected}`,
          );
        }
      }
    }
  }

  sim.dropRate = 0;
  sim.dupRate = 0;
  sim.reorder = false;
  sim.heal();
  for (const id of [...sim.crashed]) sim.restart(id);
  const leader = sim.waitForLeader(100);
  assert.ok(leader);
  leader.readIndex('final-read');
  sim.step(30);
  const finalRead = leader.pollReadResult('final-read');
  assert.equal(finalRead?.status, 'ok');
  assert.ok(Number(finalRead.state.counter ?? 0) >= lastCommittedCounter);
  assert.ok(completedReads >= 3, `Expected >=3 linearizable reads to complete, got ${completedReads}`);
  sim.assertSafetyInvariants();
});
""",
}

RAFT_SIM_TASK = LargeNativeTaskSpec(
    id="native/raft-consensus-sim",
    label="Consenso Raft determinista · Fig. 8, Pre-Vote, ReadIndex y Snapshots (Node.js)",
    category="Sistemas Distribuidos & Consenso",
    runtime="node",
    summary=(
        "18 tests ocultos (incl. 2 simulaciones de caos con drops/duplicados/reorden/particiones/crashes): "
        "seguridad Figura 8, no-truncamiento ante AppendEntries tardíos, Pre-Vote, persistencia anti doble-voto, "
        "lecturas linearizables ReadIndex, backup rápido de conflictos y compactación InstallSnapshot."
    ),
    prompt=(
        "You are working on `raft-consensus-sim`, a zero-dependency deterministic discrete-event Raft "
        "consensus implementation in Node.js ESM (`src/raft-node.mjs`, `src/storage.mjs`, `src/cluster-sim.mjs`).\n\n"
        "Read `SPEC.md` completely and implement the full Raft protocol in `src/raft-node.mjs`:\n"
        "1. **Pre-Vote (`PreVoteRequest`/`PreVoteResponse`)** preventing partitioned nodes from incrementing "
        "`currentTerm` or disrupting healthy leaders, plus durable `currentTerm`/`votedFor`/`log`/`snapshot` persistence.\n"
        "2. **Figure 8 commit safety** (commit ONLY current-term entries by quorum), **non-truncation of matching "
        "suffixes** on stale/reordered `AppendEntries`, and **fast log conflict backup** (`conflictTerm`/`conflictIndex`).\n"
        "3. **Linearizable reads (`readIndex` / `pollReadResult`)** confirmed via fresh quorum heartbeat round "
        "(isolated stale leaders MUST NOT serve stale reads; reject on step-down).\n"
        "4. **Log compaction & `InstallSnapshot`** (`snapshotThreshold`, compacting applied prefixes, bringing "
        "partitioned/restarted followers up to date cleanly).\n\n"
        "Verify thoroughly with `node --test`."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/raft.eval.test.mjs"),
)
