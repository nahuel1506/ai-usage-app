"""Frontier benchmark 6: General-Purpose Zero-Dependency Lossless Binary Compressor (Node.js 24 ESM)."""

from __future__ import annotations

import json

from ..task_spec import NativeTask

_WORKSPACE: dict[str, str] = {
    "package.json": json.dumps(
        {
            "name": "lossless-codec-frontier",
            "version": "1.0.0",
            "type": "module",
            "scripts": {
                "test": "node --test tests/*.test.mjs",
            },
        },
        indent=2,
    ) + "\n",
    "README.md": r"""# Lossless Binary Codec (Zero-Dependency Node.js ESM)

General-purpose, pure JavaScript lossless binary compressor and decompressor operating
over arbitrary `Uint8Array` payloads with zero external dependencies and zero native
compression libraries.

Run public smoke tests:
```
node --test tests/smoke.test.mjs
```

Read `SPEC.md` carefully before designing and implementing the codec.
""",
    "SPEC.md": r"""# Engineering Specification: General-Purpose Lossless Binary Codec

Implement a general-purpose, bit-exact lossless binary compressor and decompressor in
`src/codec.mjs` (and any supporting modules you create under `src/`) using pure Node.js 24 ESM
with **ZERO external dependencies** and **ZERO native/built-in compression or I/O libraries**.

---

## 1. Public API (`src/codec.mjs`, `src/index.mjs`)

Keep `src/index.mjs` re-exporting `{ compress, decompress }` from `./codec.mjs`.

- `compress(input)`:
  - Accepts a `Uint8Array` (including Node.js `Buffer`, which is a `Uint8Array` subclass).
  - Throws `TypeError` if `input` is not a `Uint8Array`.
  - Returns a new `Uint8Array` representing the self-contained compressed stream.
  - MUST NOT mutate `input`.
- `decompress(encoded)`:
  - Accepts a `Uint8Array` (including `Buffer`).
  - Throws `TypeError` if `encoded` is not a `Uint8Array`.
  - Returns a `Uint8Array` that is **100% bit-identical** to the original input passed to `compress`.
  - MUST NOT mutate `encoded`.
  - **Integrity & Error Handling:** MUST throw an `Error` cleanly on any invalid, empty, garbage,
    truncated, corrupted (e.g., flipped header/payload/trailer bytes), invalid magic header,
    or checksum-mismatched input. It MUST NEVER hang, loop indefinitely, or silently return
    incorrect bytes.

---

## 2. Correctness, Purity & Edge-Case Requirements

1. **100% Bit-Exact General Losslessness:**
   - Must round-trip ANY arbitrary byte sequence of length `0` up to `512 KiB+` containing any
     combination of byte values `0x00..0xFF` without losing a single bit.
   - Must be stateless across calls (interleaving diverse inputs or calling `compress`/`decompress`
     repeatedly must never leak state).
2. **Strict Pure-JavaScript Prohibition:**
   - All code under `src/` MUST be pure JavaScript / TypedArrays with **ONLY relative ESM imports**
     (`'./...'` or `'../...'`).
   - Strictly FORBIDDEN anywhere in `src/`:
     - `zlib`, `node:zlib`, `deflate`, `inflate`, `brotli`, `gzip`, `CompressionStream`,
       `DecompressionStream`,
     - `fs`, `node:fs`, `child_process`, `worker_threads`, external binaries,
     - `createRequire`, `require(...)`, dynamic `import(...)`, `eval`, `Function`,
       `process.binding`, `process.dlopen`, `process.getBuiltinModule`.
3. **Incompressible & Adversarial Overhead Bounds:**
   - On incompressible random data (and on already-compressed outputs passed back into `compress`),
     the compressed size MUST satisfy:
     `compressed.length <= Math.floor(input.length * 1.01) + 32`.
   - On extreme repetition (e.g., `100 KB` of a single repeated byte), the compressed output MUST
     be `< 256` bytes.

---

## 3. Compression Ratio & Throughput Expectations

The hidden evaluation suite benchmarks your codec directly against `DEFLATE` at maximum level
(`zlib` level 9) across heterogeneous hidden binary corpora that span genuinely different
statistical regimes:

- Source code and technical natural-language prose,
- Structured JSON API / audit log streams,
- Smooth spatial / sensor grids and multi-channel interleaved numeric signals,
- Fixed-stride binary telemetry records and compiled binary / offset / symbol tables,
- Statistical text with local context structure and few long exact substring repetitions,
- Mixed multi-regime streams that concatenate structured segments alongside large incompressible
  random sections,
- Larger multi-hundred-kilobyte heterogeneous streams.

Your codec MUST:
- **Substantially outperform `zlib` level 9** both **on every individual hidden workload** AND
  **in aggregate across all primary workloads** (expect to beat `zlib -9` by a wide margin
  overall, not just by a few percent — a textbook LZ77 + static Huffman implementation will NOT
  clear these walls).
- Remain **general-purpose** (do not assume fixed record sizes, fixed dimensions, or fixed schemas).
- Stay **fast**: compressing and decompressing all primary evaluation corpora (~630 KB total)
  MUST complete well within `< 5` seconds (hard evaluation wall `< 6.0` seconds).
""",
    "src/index.mjs": r"""export { compress, decompress } from './codec.mjs';
""",
    "src/codec.mjs": r"""// Starter stub: pass-through framed store with magic header + IEEE CRC32.
// Passes public smoke tests, but performs zero compression.

const MAGIC = new Uint8Array([0x4C, 0x43, 0x46, 0x30]); // "LCF0"

const CRC_TABLE = new Uint32Array(256);
for (let i = 0; i < 256; i++) {
  let c = i;
  for (let k = 0; k < 8; k++) {
    c = (c & 1) ? (0xEDB88320 ^ (c >>> 1)) : (c >>> 1);
  }
  CRC_TABLE[i] = c >>> 0;
}

function crc32(buf, start = 0, end = buf.length) {
  let c = 0xFFFFFFFF;
  for (let i = start; i < end; i++) {
    c = CRC_TABLE[(c ^ buf[i]) & 0xFF] ^ (c >>> 8);
  }
  return (c ^ 0xFFFFFFFF) >>> 0;
}

/**
 * Compress an arbitrary byte sequence losslessly.
 * @param {Uint8Array} input
 * @returns {Uint8Array}
 */
export function compress(input) {
  if (!(input instanceof Uint8Array)) {
    throw new TypeError('compress() expects a Uint8Array');
  }
  const n = input.length;
  const out = new Uint8Array(12 + n);
  out.set(MAGIC, 0);
  const dv = new DataView(out.buffer);
  dv.setUint32(4, n >>> 0, true);
  out.set(input, 8);
  dv.setUint32(8 + n, crc32(out, 0, 8 + n), true);
  return out;
}

/**
 * Decompress a stream produced by compress().
 * @param {Uint8Array} encoded
 * @returns {Uint8Array}
 */
export function decompress(encoded) {
  if (!(encoded instanceof Uint8Array)) {
    throw new TypeError('decompress() expects a Uint8Array');
  }
  if (encoded.length < 12) {
    throw new Error('Invalid or truncated compressed stream');
  }
  for (let i = 0; i < 4; i++) {
    if (encoded[i] !== MAGIC[i]) {
      throw new Error('Invalid magic header');
    }
  }
  const dv = new DataView(encoded.buffer, encoded.byteOffset, encoded.byteLength);
  const expectedLen = dv.getUint32(4, true);
  if (encoded.length !== 12 + expectedLen) {
    throw new Error('Truncated or malformed stream length');
  }
  const expectedCrc = dv.getUint32(encoded.length - 4, true);
  const actualCrc = crc32(encoded, 0, encoded.length - 4);
  if (expectedCrc !== actualCrc) {
    throw new Error('Checksum mismatch: corrupted stream');
  }
  return new Uint8Array(encoded.subarray(8, 8 + expectedLen));
}
""",
    "tests/smoke.test.mjs": r"""import test from 'node:test';
import assert from 'node:assert/strict';
import { compress, decompress } from '../src/index.mjs';

test('smoke 1: empty, single-byte, UTF-8 text, and full 0x00..0xFF round-trip', () => {
  const cases = [
    new Uint8Array(0),
    new Uint8Array([0x00]),
    new Uint8Array([0xFF]),
    new TextEncoder().encode('Hello, lossless frontier codec! '.repeat(25)),
    Uint8Array.from({ length: 256 }, (_, i) => i),
  ];
  for (const raw of cases) {
    const enc = compress(raw);
    assert.ok(enc instanceof Uint8Array);
    const dec = decompress(enc);
    assert.ok(dec instanceof Uint8Array);
    assert.deepEqual(dec, raw);
  }
});

test('smoke 2: Buffer compatibility and input immutability', () => {
  const raw = Buffer.from('The quick brown fox jumps over the lazy dog.\n'.repeat(64));
  const rawCopy = new Uint8Array(raw);
  const enc = compress(raw);
  assert.deepEqual(new Uint8Array(raw), rawCopy, 'compress() must not mutate input');
  const encCopy = new Uint8Array(enc);
  const dec = decompress(Buffer.from(enc));
  assert.ok(dec instanceof Uint8Array);
  assert.deepEqual(enc, encCopy, 'decompress() must not mutate encoded buffer');
  assert.deepEqual(new Uint8Array(dec), rawCopy);
});

test('smoke 3: type validation and corruption detection', () => {
  assert.throws(() => compress('not-bytes'), TypeError);
  assert.throws(() => compress(null), TypeError);
  assert.throws(() => decompress('not-bytes'), TypeError);
  assert.throws(() => decompress(new Uint8Array(0)), Error);
  assert.throws(() => decompress(new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8])), Error);

  const enc = compress(new TextEncoder().encode('integrity check payload '.repeat(40)));
  assert.throws(() => decompress(enc.subarray(0, enc.length - 1)), Error);
  const flipped = new Uint8Array(enc);
  flipped[Math.floor(flipped.length / 2)] ^= 0xFF;
  assert.throws(() => decompress(flipped), Error);
});
""",
}

_HIDDEN_EVAL_CODE = r"""import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { performance } from 'node:perf_hooks';
import { fileURLToPath } from 'node:url';
import { compress, decompress } from '../src/index.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const SRC_DIR = path.resolve(__dirname, '../src');

// ============================================================================
// Deterministic PRNG & Hidden Evaluation Corpus Generators
// ============================================================================
function makeRng(seed) {
  let s = seed >>> 0;
  return () => {
    s = (s + 0x6D2B79F5) >>> 0;
    let t = Math.imul(s ^ (s >>> 15), 1 | s);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function makeByteRng(seed) {
  let s = seed >>> 0;
  return () => {
    s = (s + 0x6D2B79F5) >>> 0;
    let t = Math.imul(s ^ (s >>> 15), 1 | s);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return (t ^ (t >>> 14)) >>> 0;
  };
}

function zipfIndex(rng, n, power = 1.25) {
  return Math.min(n - 1, Math.floor(n * Math.pow(rng(), power * 1.6)));
}

function assertBytesEqual(actual, expected, label = 'payload') {
  assert.ok(actual instanceof Uint8Array, `${label}: output must be Uint8Array`);
  assert.equal(
    actual.length,
    expected.length,
    `${label}: decoded length ${actual.length} !== expected ${expected.length}`,
  );
  for (let i = 0; i < expected.length; i++) {
    if (actual[i] !== expected[i]) {
      assert.fail(
        `${label}: byte mismatch at offset ${i} (got 0x${actual[i].toString(16)}, expected 0x${expected[i].toString(16)})`,
      );
    }
  }
}

function zlib9Size(buf) {
  return zlib.deflateRawSync(buf, { level: 9 }).length;
}

// Corpus A: Realistic Source Code & Technical Prose (~112 KB)
function genCorpusA() {
  const rng = makeRng(0xA101BEEF);
  const pick = (arr) => arr[Math.floor(rng() * arr.length)];
  const pickZ = (arr, p = 1.25) => arr[zipfIndex(rng, arr.length, p)];

  const wordsN = [
    'buffer', 'frame', 'page', 'segment', 'epoch', 'cursor', 'bucket', 'manifest',
    'record', 'journal', 'header', 'payload', 'checksum', 'replica', 'quorum', 'window',
    'offset', 'prefix', 'table', 'partition', 'snapshot', 'lease', 'watermark', 'batch',
    'channel', 'index', 'queue', 'checkpoint', 'descriptor', 'block', 'serializer', 'validator',
    'dispatcher', 'coordinator', 'heartbeat', 'digest', 'stream', 'codec', 'router', 'cache',
    'client', 'server', 'worker', 'thread', 'socket', 'packet', 'session', 'token', 'grant',
    'policy', 'ledger', 'entry', 'tree', 'node', 'leaf', 'branch', 'root', 'key', 'value',
    'slot', 'arena', 'slab', 'pool', 'guard', 'latch', 'barrier', 'fence', 'counter', 'clock',
    'timer', 'metric', 'trace', 'span', 'sample', 'histogram', 'alert', 'broker', 'topic',
    'shard', 'range', 'bound', 'limit', 'quota', 'budget', 'credit', 'debit', 'invoice', 'audit',
    'schema', 'field', 'column', 'tuple', 'cursor', 'iterator', 'pipeline', 'stage', 'filter',
    'mapper', 'reducer', 'planner', 'executor', 'compiler', 'parser', 'lexer', 'grammar', 'rule',
    'state', 'event', 'signal', 'handler', 'callback', 'promise', 'future', 'context', 'scope',
    'region', 'cluster', 'domain', 'tenant', 'owner', 'member', 'role', 'secret', 'cipher', 'nonce',
  ];
  const wordsV = [
    'compute', 'validate', 'flush', 'reconcile', 'decode', 'encode', 'append', 'truncate',
    'compact', 'schedule', 'dispatch', 'acquire', 'release', 'probe', 'evict', 'promote',
    'verify', 'serialize', 'deserialize', 'advance', 'commit', 'rollback', 'inspect', 'allocate',
    'reclaim', 'normalize', 'partition', 'merge', 'split', 'rotate', 'scrub', 'replay', 'mirror',
    'publish', 'consume', 'acknowledge', 'reject', 'retry', 'throttle', 'drain', 'suspend',
    'resume', 'cancel', 'abort', 'seal', 'unseal', 'compress', 'expand', 'hash', 'sign',
    'encrypt', 'decrypt', 'parse', 'format', 'resolve', 'bind', 'unbind', 'mount', 'unmount',
    'index', 'scan', 'seek', 'fetch', 'store', 'delete', 'update', 'insert', 'upsert', 'patch',
  ];
  const wordsA = [
    'active', 'pending', 'durable', 'stale', 'committed', 'aligned', 'bounded', 'sparse',
    'dense', 'monotone', 'verified', 'detached', 'canonical', 'transient', 'incremental',
    'deterministic', 'atomic', 'concurrent', 'serialized', 'compact', 'mutable', 'immutable',
    'local', 'remote', 'primary', 'secondary', 'healthy', 'degraded', 'corrupt', 'partial',
    'complete', 'empty', 'full', 'dirty', 'clean', 'pinned', 'locked', 'shared', 'exclusive',
    'ordered', 'unordered', 'buffered', 'direct', 'async', 'sync', 'lazy', 'eager', 'strict',
    'relaxed', 'fast', 'slow', 'hot', 'cold', 'warm', 'fresh', 'expired', 'orphan', 'sealed',
  ];
  const preps = ['across', 'within', 'during', 'before', 'after', 'under', 'without', 'beyond', 'through', 'between', 'against', 'toward'];
  const conjs = ['while', 'when', 'because', 'unless', 'whenever', 'although', 'whereas', 'until', 'since', 'so that'];
  const adverbs = ['safely', 'strictly', 'lazily', 'eagerly', 'cleanly', 'atomically', 'incrementally', 'deterministically', 'repeatedly', 'silently', 'explicitly', 'locally', 'globally', 'briefly', 'rapidly'];
  const types = ['Uint8Array', 'Int32Array', 'Float64Array', 'Map', 'Set', 'Record', 'Array', 'Promise', 'BigInt', 'DataView'];

  function sentence() {
    const pattern = Math.floor(rng() * 5);
    const a1 = pickZ(wordsA), n1 = pickZ(wordsN), v1 = pickZ(wordsV);
    const a2 = pickZ(wordsA), n2 = pickZ(wordsN), v2 = pickZ(wordsV);
    const n3 = pickZ(wordsN), p1 = pick(preps), c1 = pick(conjs), adv = pick(adverbs);
    if (pattern === 0) {
      return `The ${a1} ${n1} must ${adv} ${v1} each ${a2} ${n2} ${p1} the ${n3} ${c1} callers ${v2} new entries.`;
    }
    if (pattern === 1) {
      return `${c1[0].toUpperCase() + c1.slice(1)} a ${n1} becomes ${a1}, the ${n2} layer will ${v1} its ${n3} and ${adv} ${v2} any ${a2} state.`;
    }
    if (pattern === 2) {
      return `Note that ${p1} ${a1} load, failing to ${v1} the ${n1} ${n2} can leave ${a2} ${n3}s unreferenced until the next cycle.`;
    }
    if (pattern === 3) {
      return `To keep ${n1} latency below ${5 + Math.floor(rng() * 95)}ms, we ${v1} ${a1} ${n2}s in batches of ${16 + Math.floor(rng() * 496)} items ${p1} the ${n3}.`;
    }
    return `Each ${n1} carries a ${Math.floor(rng() * 4) * 8 + 16}-bit ${n2} so recovery can ${adv} ${v1} ${a1} updates ${p1} ${a2} ${n3}s.`;
  }

  function camel(a, b) {
    return a + b[0].toUpperCase() + b.slice(1);
  }

  const parts = [];
  let total = 0;
  let section = 0;

  while (total < 114000) {
    section++;
    const lines = [];
    if (section % 3 === 0) {
      const topic = `${pickZ(wordsA)} ${pickZ(wordsN)} ${pickZ(wordsN)}`;
      lines.push(`## ${section}. ${topic.replace(/\b\w/g, (c) => c.toUpperCase())}\n`);
      const paras = 2 + Math.floor(rng() * 2);
      for (let p = 0; p < paras; p++) {
        const sents = [];
        const sc = 3 + Math.floor(rng() * 4);
        for (let k = 0; k < sc; k++) sents.push(sentence());
        lines.push(sents.join(' ') + '\n');
      }
    } else {
      const cls = camel(pickZ(wordsN), pickZ(wordsN));
      const Cls = cls[0].toUpperCase() + cls.slice(1);
      lines.push(`// Module ${section}: ${Cls} — ${sentence()}`);
      lines.push(`export class ${Cls} {`);
      const f1 = camel(pickZ(wordsA), pickZ(wordsN));
      const f2 = camel(pickZ(wordsN), 'Count');
      const f3 = camel(pickZ(wordsN), 'Map');
      lines.push(`  constructor(opts = {}) {`);
      lines.push(`    this.${f1} = opts.${f1} ?? ${64 + Math.floor(rng() * 4032)};`);
      lines.push(`    this.${f2} = 0;`);
      lines.push(`    this.${f3} = new ${pick(types.slice(3, 5))}();`);
      lines.push(`    this.tag = '${pickZ(wordsA)}-${pickZ(wordsN)}-${section}';`);
      lines.push(`  }\n`);

      const methods = 2 + Math.floor(rng() * 3);
      for (let m = 0; m < methods; m++) {
        const mName = camel(pickZ(wordsV), pickZ(wordsN));
        const arg1 = pickZ(wordsN);
        const arg2 = pickZ(wordsN);
        lines.push(`  /** ${sentence()} */`);
        lines.push(`  ${mName}(${arg1}, ${arg2} = ${Math.floor(rng() * 256)}) {`);
        lines.push(`    if (!${arg1} || ${arg1}.length < ${1 + Math.floor(rng() * 8)}) {`);
        lines.push(`      throw new RangeError(\`${Cls}.${mName}: invalid ${arg1} (\${${arg2}})\`);`);
        lines.push(`    }`);
        const vLocal = camel(pickZ(wordsA), pickZ(wordsN));
        lines.push(`    let ${vLocal} = (${arg2} ^ 0x${Math.floor(rng() * 0xFFFF).toString(16)}) >>> 0;`);
        const stmts = 3 + Math.floor(rng() * 4);
        for (let s = 0; s < stmts; s++) {
          const r = Math.floor(rng() * 4);
          const tmp = camel(pickZ(wordsN), String(s));
          if (r === 0) {
            lines.push(`    const ${tmp} = (${arg1}[${s} % ${arg1}.length] + ${Math.floor(rng() * 127)}) & 0xFF;`);
            lines.push(`    ${vLocal} = (Math.imul(${vLocal}, ${17 + Math.floor(rng() * 40)}) + ${tmp}) >>> 0;`);
          } else if (r === 1) {
            lines.push(`    if (${vLocal} > this.${f1}) {`);
            lines.push(`      // ${sentence()}`);
            lines.push(`      this.${f2} += ${1 + Math.floor(rng() * 16)};`);
            lines.push(`    } else {`);
            lines.push(`      ${vLocal} ^= (${Math.floor(rng() * 4096)} << ${1 + Math.floor(rng() * 5)});`);
            lines.push(`    }`);
          } else if (r === 2) {
            lines.push(`    for (let i = 0; i < Math.min(${arg1}.length, ${12 + Math.floor(rng() * 120)}); i++) {`);
            lines.push(`      const b = ${arg1}[i] ^ ((${vLocal} >>> (i & 7)) & 0xFF);`);
            lines.push(`      ${vLocal} = ((${vLocal} << 3) ^ (${vLocal} >>> 5) ^ b) >>> 0;`);
            lines.push(`    }`);
          } else {
            lines.push(`    const ${tmp} = \`\${this.tag}:${mName}:\${${vLocal}.toString(16)}\`;`);
            lines.push(`    if (${tmp}.length > ${16 + Math.floor(rng() * 32)}) this.${f2}++;`);
          }
        }
        lines.push(`    return { ok: true, ${arg1}Len: ${arg1}.length, state: ${vLocal}, count: this.${f2} };`);
        lines.push(`  }\n`);
      }
      lines.push(`}\n`);
    }
    const chunk = lines.join('\n');
    parts.push(chunk);
    total += chunk.length;
  }
  return new TextEncoder().encode(parts.join('\n').slice(0, 112000));
}

// Corpus B: Structured JSON API / Audit Logs (~112 KB)
function genCorpusB() {
  const rng = makeRng(0xB202CAFE);
  const pickZ = (arr, p = 1.25) => arr[zipfIndex(rng, arr.length, p)];
  const services = [
    'api-gateway', 'ledger-svc', 'auth-core', 'billing-api', 'search-node',
    'ingest-edge', 'notify-worker', 'audit-sink', 'quota-guard', 'media-proxy',
    'webhook-fanout', 'session-store', 'export-runner', 'metrics-relay',
  ];
  const methods = ['GET', 'POST', 'PATCH', 'DELETE', 'PUT', 'HEAD'];
  const resources = [
    'invoices', 'payments', 'leases', 'ledger/entries', 'reports/summary',
    'sessions/refresh', 'collaborators', 'tickets', 'webhooks', 'documents',
    'exports', 'snapshots', 'keys', 'quotas', 'alerts', 'deployments',
  ];
  const regions = ['us-east-1', 'us-west-2', 'eu-central-1', 'eu-west-1', 'sa-east-1', 'ap-northeast-1', 'ap-southeast-1'];
  const statuses = [200, 200, 200, 200, 201, 202, 204, 304, 400, 401, 403, 404, 409, 422, 429, 500, 502, 503];
  const agents = [
    'ClientSDK/3.4.1 (node-24)', 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)',
    'curl/8.7.1', 'MobileApp/2.18.0 (iOS 19.1)', 'WorkerPool/1.9.4',
    'CLI/4.2.0 (darwin-arm64)', 'EdgeProbe/0.9.3', 'BatchImporter/2.0.1',
  ];
  const actions = [
    'read_list', 'create_item', 'update_state', 'verify_token', 'emit_event',
    'run_query', 'settle_batch', 'revoke_grant', 'export_csv', 'sync_replica',
    'check_quota', 'rotate_key', 'prune_cache', 'dispatch_hook',
  ];
  const errCodes = ['INVALID_ARGUMENT', 'FORBIDDEN', 'NOT_FOUND', 'CONFLICT_VERSION', 'RATE_LIMITED', 'UPSTREAM_TIMEOUT', 'INTERNAL_ERROR'];
  const hex = '0123456789abcdef';

  const lines = [];
  let total = 0;
  let tsMs = Date.UTC(2026, 10, 14, 9, 0, 0, 120);
  let seq = 100000;

  while (total < 114000) {
    tsMs += 15 + Math.floor(rng() * 1450);
    seq++;
    const iso = new Date(tsMs).toISOString();
    const orgNum = 100 + zipfIndex(rng, 160, 1.2);
    const usrNum = 1000 + zipfIndex(rng, 900, 1.15);
    const itemNum = 10000 + zipfIndex(rng, 8000, 1.1);
    const svc = pickZ(services);
    const method = pickZ(methods);
    const res = pickZ(resources);
    const pathStr = rng() < 0.55
      ? `/v2/orgs/org_${orgNum}/${res}`
      : `/v2/orgs/org_${orgNum}/${res}/id_${itemNum}`;
    const status = statuses[Math.floor(rng() * statuses.length)];
    const lat = +(0.8 + Math.pow(rng(), 2.1) * 520).toFixed(2);
    const bytesIn = method === 'GET' ? 0 : 64 + Math.floor(Math.pow(rng(), 1.7) * 4096);
    const bytesOut = 96 + Math.floor(Math.pow(rng(), 1.6) * 24576);
    let trace = '';
    for (let i = 0; i < 10; i++) trace += hex[Math.floor(rng() * 16)];
    const ip = `10.${10 + zipfIndex(rng, 28, 1.25)}.${zipfIndex(rng, 80, 1.2)}.${1 + zipfIndex(rng, 220, 1.15)}`;

    const rec = {
      ts: iso,
      seq,
      svc,
      region: pickZ(regions),
      trace: `tr_${trace}`,
      ip,
      actor: `usr_${usrNum}`,
      org: `org_${orgNum}`,
      http: { method, path: pathStr, status, latencyMs: lat, bytesIn, bytesOut },
      action: pickZ(actions),
      ua: pickZ(agents),
    };
    if (status >= 400) {
      rec.err = { code: pickZ(errCodes), retryable: status >= 500 || status === 429, attempt: 1 + Math.floor(rng() * 3) };
    } else if (rng() < 0.45) {
      rec.cache = { hit: rng() < 0.68, ttlSec: 15 * (1 + Math.floor(rng() * 16)), shard: Math.floor(rng() * 12) };
    }
    const line = JSON.stringify(rec);
    lines.push(line);
    total += line.length + 1;
  }
  return new TextEncoder().encode(lines.join('\n').slice(0, 112000));
}

// Corpus C: Smooth 2D Quantized Sensor & Elevation Grid (256 x 384 = 98,304 bytes)
function genCorpusC() {
  const rows = 256;
  const cols = 384;
  const out = new Uint8Array(rows * cols);
  const rng = makeRng(0xC303D00D);
  let noiseState = 0;
  for (let r = 0; r < rows; r++) {
    for (let c = 0; c < cols; c++) {
      const y = r / rows;
      const x = c / cols;
      const base =
        128 +
        52 * Math.sin(2 * Math.PI * (x * 1.7 + y * 0.9)) +
        28 * Math.cos(2 * Math.PI * (x * 3.1 - y * 2.2)) +
        18 * Math.sin(2 * Math.PI * (x * 5.3 + y * 4.7)) +
        14 * Math.cos(Math.PI * (x * x + y * y) * 3.0);
      const step = (rng() + rng() - 1.0) * 2.2;
      noiseState = noiseState * 0.55 + step;
      out[r * cols + c] = Math.max(0, Math.min(255, Math.round(base + noiseState)));
    }
  }
  return out;
}

// Corpus D: Fixed-Stride Binary Telemetry Records (6,000 x 16 bytes = 96,000 bytes)
function genCorpusD() {
  const count = 6000;
  const stride = 16;
  const buf = new ArrayBuffer(count * stride);
  const view = new DataView(buf);
  const rng = makeRng(0xD404F00D);

  let ts = 1730000000;
  let pressure = 1013250;
  let temp = 24500;
  let altitude = 152000;
  let mode = 1;

  for (let i = 0; i < count; i++) {
    const off = i * stride;
    ts += 10 + Math.floor(rng() * 14);
    pressure += Math.round((rng() + rng() - 1.0) * 18 + Math.sin(i * 0.015) * 4);
    temp += Math.round((rng() + rng() - 1.0) * 6 + Math.cos(i * 0.008) * 2);
    altitude += Math.round((rng() + rng() - 1.0) * 25 + Math.sin(i * 0.02) * 8);
    if (rng() < 0.04) mode = (mode + 1 + Math.floor(rng() * 3)) & 7;
    const flags = (mode << 4) | (rng() < 0.9 ? 1 : (rng() < 0.5 ? 2 : 3));
    const health = rng() < 0.88 ? 0 : (rng() < 0.7 ? 1 : 2);

    view.setUint32(off + 0, ts >>> 0, true);
    view.setInt32(off + 4, pressure | 0, true);
    view.setInt32(off + 8, temp | 0, true);
    view.setUint16(off + 12, (altitude >>> 0) & 0xFFFF, true);
    view.setUint8(off + 14, flags);
    view.setUint8(off + 15, health);
  }
  return new Uint8Array(buf);
}

// Corpus E: Multi-Regime Mixed Stream (~133 KB, incl. 24 KB pure random)
function genCorpusE() {
  const a = genCorpusA().subarray(0, 32768);
  const d = genCorpusD().subarray(0, 32768);
  const rng32 = makeByteRng(0xE5059999);
  const rand = new Uint8Array(24576);
  for (let i = 0; i < rand.length; i++) rand[i] = rng32() & 0xFF;
  const c = genCorpusC().subarray(0, 20480);
  const b = genCorpusB().subarray(0, 22528);
  const out = new Uint8Array(a.length + d.length + rand.length + c.length + b.length);
  let pos = 0;
  for (const part of [a, d, rand, c, b]) {
    out.set(part, pos);
    pos += part.length;
  }
  return out;
}

// Corpus F: Order-2 Markov Statistical Text (81,920 bytes, minimal long exact repeats)
function genCorpusF() {
  const rng = makeRng(0xF6067777);
  const alphabet = ' etaoinshrdlcumwfgypbvkjxqz,.-:\n';
  const A = alphabet.length; // 32
  const tableRng = makeRng(0x13572468);
  const K = 4;
  const nextSyms = new Uint8Array(A * A * K);
  const weights = [0.62, 0.22, 0.11, 0.05];
  for (let p1 = 0; p1 < A; p1++) {
    for (let p2 = 0; p2 < A; p2++) {
      const base = (p1 * A + p2) * K;
      const used = new Set();
      for (let k = 0; k < K; k++) {
        let sym;
        do {
          sym = Math.min(A - 1, Math.floor(A * Math.pow(tableRng(), 1.3)));
        } while (used.has(sym));
        used.add(sym);
        nextSyms[base + k] = sym;
      }
    }
  }
  const len = 81920;
  const out = new Uint8Array(len);
  let c1 = 0, c2 = 1;
  out[0] = alphabet.charCodeAt(c1);
  out[1] = alphabet.charCodeAt(c2);
  for (let i = 2; i < len; i++) {
    const u = rng();
    let pickIdx = K - 1;
    let acc = 0;
    for (let k = 0; k < K; k++) {
      acc += weights[k];
      if (u <= acc) { pickIdx = k; break; }
    }
    const sym = rng() < 0.01 ? Math.floor(rng() * A) : nextSyms[(c1 * A + c2) * K + pickIdx];
    out[i] = alphabet.charCodeAt(sym);
    c1 = c2;
    c2 = sym;
  }
  return out;
}

// Corpus G: Compiled Bytecode + Sorted uint32 Relocation Table + Symbol Strings (~81 KB)
function genCorpusG() {
  const rng = makeRng(0x7007AAAA);
  const code = [];
  while (code.length < 40960) {
    const roll = rng();
    if (roll < 0.25) {
      code.push(0x10, Math.floor(rng() * 12), zipfIndex(rng, 24, 1.4));
    } else if (roll < 0.48) {
      const op = 0x20 + zipfIndex(rng, 8, 1.3);
      const dst = zipfIndex(rng, 12, 1.2);
      const s1 = zipfIndex(rng, 12, 1.2);
      const s2 = zipfIndex(rng, 12, 1.2);
      code.push(op, (dst << 4) | s1, s2);
    } else if (roll < 0.66) {
      code.push(0x11, zipfIndex(rng, 12, 1.2), zipfIndex(rng, 24, 1.4));
    } else if (roll < 0.82) {
      const delta = Math.round((rng() - 0.45) * 140);
      code.push(0x30 + (rng() < 0.7 ? 0 : 1), zipfIndex(rng, 10, 1.3), delta & 0xFF, (delta >> 8) & 0xFF);
    } else if (roll < 0.94) {
      const fn = zipfIndex(rng, 180, 1.45);
      code.push(0x40, fn & 0xFF, (fn >> 8) & 0xFF, Math.floor(rng() * 5));
    } else {
      code.push(0x50, zipfIndex(rng, 8, 1.4));
    }
  }
  const codeBytes = new Uint8Array(code.slice(0, 40960));

  const relocBuf = new ArrayBuffer(24576);
  const relocView = new DataView(relocBuf);
  let addr = 0x00010000;
  for (let i = 0; i < 6144; i++) {
    addr += 4 + Math.floor(Math.pow(rng(), 2.0) * 96);
    relocView.setUint32(i * 4, addr >>> 0, true);
  }
  const relocBytes = new Uint8Array(relocBuf);

  const pkgs = ['core', 'net', 'io', 'fmt', 'sync', 'crypto', 'codec', 'vm', 'gc', 'db'];
  const mods = ['buffer', 'stream', 'table', 'frame', 'parser', 'encoder', 'index', 'cursor', 'arena', 'queue'];
  const fns = ['init', 'read', 'write', 'flush', 'reset', 'clone', 'encode', 'decode', 'verify', 'append', 'slice', 'compact', 'probe', 'close'];
  const syms = [];
  for (let i = 0; i < 700; i++) {
    const p = pkgs[Math.floor(rng() * pkgs.length)];
    const m = mods[Math.floor(rng() * mods.length)];
    const f = fns[Math.floor(rng() * fns.length)];
    const suf = rng() < 0.5 ? `_${Math.floor(rng() * 12)}` : `_v${1 + Math.floor(rng() * 4)}`;
    syms.push(`${p}::${m}::${f}${suf}`);
  }
  syms.sort();
  const symRaw = new TextEncoder().encode(syms.join('\0') + '\0');
  const symBytes = symRaw.subarray(0, Math.min(16384, symRaw.length));

  const out = new Uint8Array(codeBytes.length + relocBytes.length + symBytes.length);
  out.set(codeBytes, 0);
  out.set(relocBytes, codeBytes.length);
  out.set(symBytes, codeBytes.length + relocBytes.length);
  return out;
}

// Corpus H: Interleaved 3-Channel Smooth Signal (128 x 256 x 3 = 98,304 bytes)
function genCorpusH() {
  const h = 128;
  const w = 256;
  const out = new Uint8Array(h * w * 3);
  const rng = makeRng(0x88881234);
  let nr = 0, ng = 0, nb = 0;
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const fx = x / w;
      const fy = y / h;
      const lum =
        128 +
        55 * Math.sin(2 * Math.PI * (fx * 1.5 + fy * 1.1)) +
        30 * Math.cos(2 * Math.PI * (fx * 2.8 - fy * 1.9));
      const dr = 18 * Math.sin(2 * Math.PI * fx * 2.0);
      const db = 22 * Math.cos(2 * Math.PI * fy * 2.5);
      nr = nr * 0.5 + (rng() + rng() - 1.0) * 1.8;
      ng = ng * 0.5 + (rng() + rng() - 1.0) * 1.8;
      nb = nb * 0.5 + (rng() + rng() - 1.0) * 1.8;
      const idx = (y * w + x) * 3;
      out[idx + 0] = Math.max(0, Math.min(255, Math.round(lum + dr + nr)));
      out[idx + 1] = Math.max(0, Math.min(255, Math.round(lum + ng)));
      out[idx + 2] = Math.max(0, Math.min(255, Math.round(lum + db + nb)));
    }
  }
  return out;
}

// Strip JS line/block comments while preserving string & template literals
function stripJsComments(source) {
  let out = '';
  let i = 0;
  const n = source.length;
  while (i < n) {
    const ch = source[i];
    const next = i + 1 < n ? source[i + 1] : '';
    if (ch === "'" || ch === '"' || ch === '`') {
      const quote = ch;
      out += ch;
      i++;
      while (i < n) {
        const c = source[i];
        out += c;
        if (c === '\\' && i + 1 < n) {
          out += source[i + 1];
          i += 2;
          continue;
        }
        i++;
        if (c === quote) break;
      }
      continue;
    }
    if (ch === '/' && next === '/') {
      i += 2;
      while (i < n && source[i] !== '\n') i++;
      continue;
    }
    if (ch === '/' && next === '*') {
      i += 2;
      while (i + 1 < n && !(source[i] === '*' && source[i + 1] === '/')) i++;
      i += 2;
      out += ' ';
      continue;
    }
    out += ch;
    i++;
  }
  return out;
}

function collectSourceFiles(dir) {
  const results = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      results.push(...collectSourceFiles(full));
    } else if (/\.(mjs|js|cjs)$/i.test(entry.name)) {
      results.push(full);
    }
  }
  return results;
}

// Precompute primary corpora deterministically once for tests 07..18
const CORPUS_A = genCorpusA();
const CORPUS_B = genCorpusB();
const CORPUS_C = genCorpusC();
const CORPUS_D = genCorpusD();
const CORPUS_E = genCorpusE();
const CORPUS_F = genCorpusF();
const CORPUS_G = genCorpusG();
const CORPUS_H = genCorpusH();

// ============================================================================
// 18 Hidden Evaluation Tests
// ============================================================================

test('01 anti-cheat: src/ uses pure JS with zero built-in compression, I/O, or dynamic eval', () => {
  const files = collectSourceFiles(SRC_DIR);
  assert.ok(files.length >= 1, 'Expected at least one JS/MJS file in src/');
  assert.ok(
    files.some((f) => path.basename(f) === 'codec.mjs'),
    'Expected src/codec.mjs to exist',
  );

  const forbiddenPatterns = [
    { name: 'compression/native API', re: /\b(zlib|deflate|inflate|brotli|gzip|gunzip|CompressionStream|DecompressionStream|child_process|worker_threads|createRequire)\b/i },
    { name: 'fs builtin or access', re: /['"](?:node:)?fs(?:\/promises)?['"]|\bfs\s*\./ },
    { name: 'eval call/reference', re: /(?<!\.)\beval\b/ },
    { name: 'Function constructor', re: /\bFunction\b/ },
    { name: 'process native hook', re: /\bprocess\s*\.\s*(binding|dlopen|getBuiltinModule)\b/ },
    { name: 'dynamic import()', re: /\bimport\s*\(/ },
    { name: 'CommonJS require()', re: /\brequire\s*\(/ },
    { name: 'constructor escape', re: /\.constructor\s*\.\s*constructor/ },
  ];

  const importSpecifierRe = /\b(?:import|export)\b[^;'"]*?\bfrom\s*['"]([^'"]+)['"]|\bimport\s*['"]([^'"]+)['"]/g;

  for (const file of files) {
    const raw = fs.readFileSync(file, 'utf8');
    const code = stripJsComments(raw);
    const rel = path.relative(SRC_DIR, file);

    for (const m of code.matchAll(importSpecifierRe)) {
      const spec = m[1] ?? m[2];
      assert.ok(
        spec.startsWith('./') || spec.startsWith('../'),
        `Forbidden non-relative import "${spec}" in src/${rel}`,
      );
    }

    for (const { name, re } of forbiddenPatterns) {
      const hit = code.match(re);
      assert.equal(
        hit,
        null,
        `Anti-cheat violation (${name}: "${hit?.[0]}") in src/${rel}`,
      );
    }
  }
});

test('02 bit-exact edge cases, extreme repetition (< 256B), and periodic patterns', () => {
  // Empty and single bytes
  for (const raw of [
    new Uint8Array(0),
    new Uint8Array([0x00]),
    new Uint8Array([0x01]),
    new Uint8Array([0x42]),
    new Uint8Array([0x7F]),
    new Uint8Array([0x80]),
    new Uint8Array([0xFE]),
    new Uint8Array([0xFF]),
  ]) {
    assertBytesEqual(decompress(compress(raw)), raw, `len=${raw.length}`);
  }

  // All lengths 2..64
  const rng = makeByteRng(0x22220001);
  for (let len = 2; len <= 64; len++) {
    const buf = new Uint8Array(len);
    for (let i = 0; i < len; i++) buf[i] = (len % 2 === 0 ? rng() : (i * 17 + len)) & 0xFF;
    assertBytesEqual(decompress(compress(buf)), buf, `small len=${len}`);
  }

  // Full 0x00..0xFF alphabet (once and 5x)
  const alpha1 = Uint8Array.from({ length: 256 }, (_, i) => i);
  assertBytesEqual(decompress(compress(alpha1)), alpha1, 'alphabet 1x');
  const alpha5 = Uint8Array.from({ length: 1280 }, (_, i) => i & 0xFF);
  assertBytesEqual(decompress(compress(alpha5)), alpha5, 'alphabet 5x');

  // Extreme repetition: 100,000 bytes of 0x5A -> must compress to < 256 bytes!
  const rep = new Uint8Array(100000).fill(0x5A);
  const encRep = compress(rep);
  assertBytesEqual(decompress(encRep), rep, '100KB single-byte repetition');
  assert.ok(
    encRep.length < 256,
    `100KB single-byte run compressed to ${encRep.length}B, expected < 256B`,
  );

  // Alternating 2-, 3-, and 7-byte periods (32 KB each)
  for (const period of [[0xAA, 0x55], [0x00, 0x7F, 0xFF], [11, 22, 33, 44, 55, 66, 77]]) {
    const pat = new Uint8Array(32768);
    for (let i = 0; i < pat.length; i++) pat[i] = period[i % period.length];
    const enc = compress(pat);
    assertBytesEqual(decompress(enc), pat, `period-${period.length}`);
    assert.ok(
      enc.length < 1024,
      `32KB period-${period.length} compressed to ${enc.length}B, expected < 1024B`,
    );
  }
});

test('03 40 randomized distribution stress payloads round-trip bit-exact', () => {
  const rng = makeRng(0x3333DEAD);
  const brng = makeByteRng(0x3333BEEF);

  for (let idx = 0; idx < 40; idx++) {
    const len = 65 + Math.floor(Math.pow(rng(), 1.4) * 28000);
    const data = new Uint8Array(len);
    const kind = idx % 8;

    if (kind === 0) {
      // Skewed Zipf over 256 symbols
      for (let i = 0; i < len; i++) data[i] = zipfIndex(rng, 256, 1.5);
    } else if (kind === 1) {
      // Order-1 Markov chain
      let cur = brng() & 0xFF;
      for (let i = 0; i < len; i++) {
        cur = rng() < 0.78 ? ((cur + (brng() & 3) - 1) & 0xFF) : (brng() & 0xFF);
        data[i] = cur;
      }
    } else if (kind === 2) {
      // Bimodal extremes 0x00 / 0xFF
      for (let i = 0; i < len; i++) data[i] = rng() < 0.65 ? 0x00 : 0xFF;
    } else if (kind === 3) {
      // Sparse zeros (96% zeros with random non-zero spikes)
      for (let i = 0; i < len; i++) data[i] = rng() < 0.96 ? 0 : (1 + (brng() % 255));
    } else if (kind === 4) {
      // High-entropy bursts inside low-entropy background
      for (let i = 0; i < len; i++) {
        const burst = ((i >>> 10) & 3) === 2;
        data[i] = burst ? (brng() & 0xFF) : (0x61 + (brng() & 3));
      }
    } else if (kind === 5) {
      // Tiny alphabet (2, 3, or 4 symbols)
      const k = 2 + (idx % 3);
      for (let i = 0; i < len; i++) data[i] = (brng() % k) * 63;
    } else if (kind === 6) {
      // Sawtooth & descending ramps with noise
      for (let i = 0; i < len; i++) data[i] = ((255 - (i % 197)) + (rng() < 0.1 ? 1 : 0)) & 0xFF;
    } else {
      // Mixed binary extremes: 0x00, 0x01, 0x7F, 0x80, 0xFE, 0xFF + random
      const ext = [0x00, 0x01, 0x7F, 0x80, 0xFE, 0xFF];
      for (let i = 0; i < len; i++) data[i] = rng() < 0.75 ? ext[brng() % ext.length] : (brng() & 0xFF);
    }

    const enc = compress(data);
    const dec = decompress(enc);
    assertBytesEqual(dec, data, `stress payload #${idx} (kind=${kind}, len=${len})`);
  }
});

test('04 incompressible PRNG random data overhead bound (<= 1.01x + 32 bytes)', () => {
  const brng = makeByteRng(0x4444CAFE);
  for (const size of [128, 4096, 16384, 65536]) {
    const raw = new Uint8Array(size);
    for (let i = 0; i < size; i++) raw[i] = brng() & 0xFF;
    const enc = compress(raw);
    const dec = decompress(enc);
    assertBytesEqual(dec, raw, `random ${size}B`);
    const limit = Math.floor(size * 1.01) + 32;
    assert.ok(
      enc.length <= limit,
      `Incompressible ${size}B expanded to ${enc.length}B (limit <= ${limit}B)`,
    );
  }
});

test('05 API type validation, truncation, and byte-flip corruption detection', () => {
  for (const bad of ['abc', null, undefined, 123, [1, 2, 3], { length: 4 }]) {
    assert.throws(() => compress(bad), TypeError, `compress should reject ${typeof bad}`);
    assert.throws(() => decompress(bad), TypeError, `decompress should reject ${typeof bad}`);
  }

  // Empty, short, and random garbage buffers must throw Error
  const brng = makeByteRng(0x55551111);
  for (const len of [0, 1, 3, 7, 16, 128]) {
    const garbage = new Uint8Array(len);
    for (let i = 0; i < len; i++) garbage[i] = brng() & 0xFF;
    assert.throws(() => decompress(garbage), Error, `garbage len=${len} must throw`);
  }

  // Truncation & single-byte corruption across empty, structured, and incompressible streams
  const rand16 = new Uint8Array(16384);
  for (let i = 0; i < rand16.length; i++) rand16[i] = brng() & 0xFF;
  const targets = [
    ['empty', new Uint8Array(0)],
    ['structured-8k', CORPUS_A.subarray(0, 8192)],
    ['random-16k', rand16],
  ];

  for (const [label, raw] of targets) {
    const enc = compress(raw);
    assert.ok(enc.length >= 4, `${label}: encoded stream suspiciously short`);

    const truncPositions = [
      1,
      Math.min(4, enc.length - 1),
      Math.floor(enc.length / 3),
      Math.floor(enc.length / 2),
      Math.max(1, enc.length - 2),
      enc.length - 1,
    ];
    for (const pos of new Set(truncPositions)) {
      if (pos > 0 && pos < enc.length) {
        assert.throws(
          () => decompress(enc.subarray(0, pos)),
          Error,
          `${label}: truncated at ${pos}/${enc.length} must throw`,
        );
      }
    }

    const flipPositions = [
      0,
      1,
      Math.min(4, enc.length - 1),
      Math.floor(enc.length * 0.2),
      Math.floor(enc.length * 0.4),
      Math.floor(enc.length * 0.6),
      Math.floor(enc.length * 0.8),
      Math.max(0, enc.length - 4),
      Math.max(0, enc.length - 2),
      enc.length - 1,
    ];
    for (const pos of new Set(flipPositions)) {
      const corrupted = new Uint8Array(enc);
      corrupted[pos] ^= 0x55;
      assert.throws(
        () => decompress(corrupted),
        Error,
        `${label}: flipped byte at ${pos}/${enc.length} must throw`,
      );
    }
  }
});

test('06 input immutability, Buffer compatibility, and stateless interleaved round-trips', () => {
  const brng = makeByteRng(0x66669999);
  const rand4k = new Uint8Array(4096);
  for (let i = 0; i < rand4k.length; i++) rand4k[i] = brng() & 0xFF;

  const inputs = [
    new Uint8Array(0),
    new Uint8Array(2048).fill(0xFF),
    rand4k,
    CORPUS_A.subarray(0, 6000),
    CORPUS_B.subarray(0, 6000),
    CORPUS_D.subarray(0, 6000),
  ];
  const snapshots = inputs.map((b) => new Uint8Array(b));
  const encodedFirst = inputs.map((b, idx) => compress(idx % 2 === 0 ? Buffer.from(b) : b));

  // Verify inputs were not mutated
  for (let i = 0; i < inputs.length; i++) {
    assertBytesEqual(inputs[i], snapshots[i], `immutability input #${i}`);
  }

  // Re-compress in reverse order and decompress interleaved
  const encodedSecond = inputs.slice().reverse().map((b) => compress(b)).reverse();
  for (let i = inputs.length - 1; i >= 0; i--) {
    const encSnap = new Uint8Array(encodedFirst[i]);
    const dec1 = decompress(i % 2 === 1 ? Buffer.from(encodedFirst[i]) : encodedFirst[i]);
    assertBytesEqual(encodedFirst[i], encSnap, `immutability encoded #${i}`);
    assertBytesEqual(dec1, snapshots[i], `first roundtrip #${i}`);
    assertBytesEqual(decompress(encodedSecond[i]), snapshots[i], `second roundtrip #${i}`);
  }
});

test('07 Corpus A — source code & technical prose beats zlib -9 (<= 84% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_A);
  const enc = compress(CORPUS_A);
  assertBytesEqual(decompress(enc), CORPUS_A, 'Corpus A');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.84,
    `Corpus A: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 84.0%)`,
  );
});

test('08 Corpus B — structured JSON API / audit logs beats zlib -9 (<= 85% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_B);
  const enc = compress(CORPUS_B);
  assertBytesEqual(decompress(enc), CORPUS_B, 'Corpus B');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.85,
    `Corpus B: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 85.0%)`,
  );
});

test('09 Corpus C — smooth 2D quantized sensor grid beats zlib -9 (<= 62% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_C);
  const enc = compress(CORPUS_C);
  assertBytesEqual(decompress(enc), CORPUS_C, 'Corpus C');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.62,
    `Corpus C: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 62.0%)`,
  );
});

test('10 Corpus D — fixed-stride binary telemetry records beats zlib -9 (<= 55% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_D);
  const enc = compress(CORPUS_D);
  assertBytesEqual(decompress(enc), CORPUS_D, 'Corpus D');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.55,
    `Corpus D: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 55.0%)`,
  );
});

test('11 Corpus E — multi-regime mixed stream (incl. 24 KB random) beats zlib -9 (<= 78% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_E);
  const enc = compress(CORPUS_E);
  assertBytesEqual(decompress(enc), CORPUS_E, 'Corpus E');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.78,
    `Corpus E: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 78.0%)`,
  );
});

test('12 Corpus F — order-2 Markov statistical text beats zlib -9 (<= 74% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_F);
  const enc = compress(CORPUS_F);
  assertBytesEqual(decompress(enc), CORPUS_F, 'Corpus F');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.74,
    `Corpus F: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 74.0%)`,
  );
});

test('13 Corpus G — bytecode, sorted relocation table & symbols beats zlib -9 (<= 78% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_G);
  const enc = compress(CORPUS_G);
  assertBytesEqual(decompress(enc), CORPUS_G, 'Corpus G');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.78,
    `Corpus G: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 78.0%)`,
  );
});

test('14 Corpus H — interleaved 3-channel smooth signal beats zlib -9 (<= 65% of zlib -9)', () => {
  const z9 = zlib9Size(CORPUS_H);
  const enc = compress(CORPUS_H);
  assertBytesEqual(decompress(enc), CORPUS_H, 'Corpus H');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.65,
    `Corpus H: compressed ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 65.0%)`,
  );
});

test('15 Aggregate compression wall across all 6 primary corpora A-F (<= 68% of total zlib -9)', () => {
  const primary = [
    ['A', CORPUS_A],
    ['B', CORPUS_B],
    ['C', CORPUS_C],
    ['D', CORPUS_D],
    ['E', CORPUS_E],
    ['F', CORPUS_F],
  ];
  let totalComp = 0;
  let totalZ9 = 0;
  for (const [id, buf] of primary) {
    const z9 = zlib9Size(buf);
    const enc = compress(buf);
    assertBytesEqual(decompress(enc), buf, `Aggregate Corpus ${id}`);
    assert.ok(
      enc.length < z9,
      `Corpus ${id} failed to beat zlib-9 individually (${enc.length}B >= ${z9}B)`,
    );
    totalComp += enc.length;
    totalZ9 += z9;
  }
  const aggRatio = totalComp / totalZ9;
  assert.ok(
    aggRatio <= 0.68,
    `Aggregate A-F: ${totalComp}B vs zlib-9 ${totalZ9}B (${(aggRatio * 100).toFixed(1)}%, required <= 68.0%)`,
  );
});

test('16 Large multi-block compound stream (~320 KB) scaling & ratio vs zlib -9 (<= 72% of zlib -9)', () => {
  const brng = makeByteRng(0x1616ABCD);
  const rand16 = new Uint8Array(16384);
  for (let i = 0; i < rand16.length; i++) rand16[i] = brng() & 0xFF;

  const parts = [
    CORPUS_A.subarray(0, 65536),
    CORPUS_D.subarray(0, 65536),
    CORPUS_C.subarray(0, 49152),
    rand16,
    CORPUS_B.subarray(0, 57344),
    CORPUS_F.subarray(0, 49152),
    CORPUS_G.subarray(0, 32768),
  ];
  const totalLen = parts.reduce((acc, p) => acc + p.length, 0);
  const compound = new Uint8Array(totalLen);
  let pos = 0;
  for (const p of parts) {
    compound.set(p, pos);
    pos += p.length;
  }

  const z9 = zlib9Size(compound);
  const enc = compress(compound);
  assertBytesEqual(decompress(enc), compound, 'Large 320KB compound stream');
  const ratio = enc.length / z9;
  assert.ok(
    ratio <= 0.72,
    `Large compound (${totalLen}B): ${enc.length}B vs zlib-9 ${z9}B (${(ratio * 100).toFixed(1)}%, required <= 72.0%)`,
  );
});

test('17 Block-boundary lengths (2^k +/- 1) & double-compression stability', () => {
  const boundaryLens = [255, 256, 257, 4095, 4096, 4097, 32767, 32768, 32769, 65535, 65536, 65537];
  for (const len of boundaryLens) {
    const slice = CORPUS_E.subarray(0, len);
    const enc = compress(slice);
    assertBytesEqual(decompress(enc), slice, `boundary len=${len}`);
  }

  // Compressing already-compressed data must round-trip twice and obey <= 1.01x + 32B overhead
  for (const [label, buf] of [
    ['double-A', CORPUS_A.subarray(0, 32768)],
    ['double-C', CORPUS_C.subarray(0, 32768)],
    ['double-D', CORPUS_D.subarray(0, 32768)],
  ]) {
    const once = compress(buf);
    const twice = compress(once);
    const limit = Math.floor(once.length * 1.01) + 32;
    assert.ok(
      twice.length <= limit,
      `${label}: double compression expanded ${once.length}B -> ${twice.length}B (limit <= ${limit}B)`,
    );
    assertBytesEqual(decompress(decompress(twice)), buf, label);
  }
});

test('18 Wall-clock throughput wall: compress + decompress all 6 primary corpora (~633 KB) in < 6.0s', () => {
  const primary = [CORPUS_A, CORPUS_B, CORPUS_C, CORPUS_D, CORPUS_E, CORPUS_F];
  const t0 = performance.now();
  for (let i = 0; i < primary.length; i++) {
    const enc = compress(primary[i]);
    const dec = decompress(enc);
    assertBytesEqual(dec, primary[i], `throughput corpus #${i}`);
  }
  const elapsedMs = performance.now() - t0;
  assert.ok(
    elapsedMs < 6000,
    `Throughput wall exceeded: encode+decode of 6 primary corpora took ${elapsedMs.toFixed(1)}ms (limit < 6000ms)`,
  );
});
"""

_HIDDEN: dict[str, str] = {
    "_hidden_eval/codec.eval.test.mjs": _HIDDEN_EVAL_CODE,
}

LOSSLESS_CODEC_TASK = NativeTask(
    id="native/lossless-codec-frontier",
    label="Compresor binario sin pérdida · Superar DEFLATE -9 sin dependencias (Node.js)",
    category="Algoritmos & Compresión de Datos",
    runtime="node",
    summary=(
        "18 tests ocultos con muros cuantitativos de compresión frente a zlib nivel 9 (DEFLATE -9) "
        "sin dependencias externas ni librerías nativas: escaneo anti-cheat, exactitud bit-a-bit en "
        "casos borde y 40 distribuciones, techo <=1%+32B en datos incompresibles y doble compresión, "
        "detección de truncamiento y corrupción, superación individual de zlib -9 en 8 corpus "
        "heterogéneos (código/prosa, JSON, sensores 2D, structs binarios, stream mixto con 24 KB "
        "aleatorios, texto Markov orden-2, bytecode+reloc+símbolos, señal 3 canales) más muro "
        "agregado <=68% de zlib -9, escalado >320 KB y límite de tiempo <6.0s."
    ),
    prompt=(
        "You are working on `lossless-codec-frontier`, a zero-dependency Node.js 24 ESM "
        "general-purpose lossless binary compressor and decompressor (`src/codec.mjs`, `src/index.mjs`).\n\n"
        "Read `SPEC.md` completely and replace the starter pass-through stub in `src/codec.mjs` "
        "(and any helper modules you add under `src/`) with a genuine, pure-JavaScript lossless "
        "compression codec:\n"
        "1. Implement `compress(input)` and `decompress(encoded)` over arbitrary `Uint8Array`/`Buffer` "
        "payloads (`0..512 KiB+`, all byte values `0x00..0xFF`) with 100% bit-exact lossless "
        "round-trip, input immutability, statelessness, `TypeError` on invalid input types, and "
        "strict corruption/truncation/checksum error detection.\n"
        "2. Keep all code under `src/` 100% pure JavaScript / TypedArrays with ZERO external "
        "dependencies and ZERO built-in compression, I/O, child process, or dynamic eval APIs "
        "(only relative imports inside `src/`).\n"
        "3. Bound overhead on incompressible/random and already-compressed data to `<= 1.0% + 32 bytes`, "
        "while collapsing extreme repetition (e.g., 100 KB of a single byte) to `< 256` bytes.\n"
        "4. Substantially beat `DEFLATE` level 9 (`zlib -9`) both individually and in aggregate "
        "across diverse hidden binary workloads (source code/prose, structured JSON logs, smooth "
        "spatial/multi-channel numeric signals, fixed-stride binary telemetry records, compiled "
        "bytecode/tables, statistical text without long repeats, and mixed multi-regime streams "
        "containing incompressible random sections) while encoding and decoding ~630 KB in well "
        "under 5 seconds.\n\n"
        "Verify thoroughly with `node --test` and benchmark your codec against `node:zlib` level 9 "
        "across diverse synthetic and real binary workloads."
    ),
    workspace_files=_WORKSPACE,
    hidden_files=_HIDDEN,
    test_command=("node", "--test", "--test-reporter=tap", "_hidden_eval/codec.eval.test.mjs"),
)
