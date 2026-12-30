import { createReadStream } from 'node:fs';
import { createHmac, hash } from 'node:crypto';
import { open, readdir, stat } from 'node:fs/promises';
import { join } from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import { createZstdDecompress } from 'node:zlib';
import { promptMessage } from '../../shared/prompt-text.mjs';
import { windowsFromLog } from './app-server.mjs';
import { scanRolloutBatch } from './rollout-batch.mjs';
import { mapConcurrent } from '../../shared/async.mjs';
import { QUOTA_HISTORY_MS, recentFileCount } from '../../shared/quota-recordings.mjs';
import { projectPath, refreshProjectFolders, sessionProject } from '../../shared/projects.mjs';
import { addSkill, mergeSkills, requestedSkills, skillFromPath } from '../../shared/skill-usage.mjs';

const INITIAL_FILES = 128;
const STAT_CONCURRENCY = 16;
const ALWAYS_SCAN_COUNT = 24;
const HEADER_BYTES = 64 * 1024;
const MAX_SESSION_LINE = 64 * 1024 * 1024;
const STREAM_CHUNK_BYTES = 1024 * 1024;
const FAST_SKIP_THRESHOLD = 512;
const HEAD_SCAN_BYTES = 512;
// Only skip large records when the serialized envelope proves their kind.
// Legacy orderings, missing discriminators and long prefixes go to JSON.parse.
const EVENT_HEADER = /^\{\s*(?:"timestamp"\s*:\s*"[^"\\]*"\s*,\s*)?(?:"ordinal"\s*:\s*\d+\s*,\s*)?"type"\s*:\s*"(event_msg|response_item|compacted)"\s*,\s*"payload"\s*:\s*\{\s*(?:"type"\s*:\s*"([a-z_]+)")?/;
const MESSAGE_ROLE = /^\s*,\s*(?:(?:"id"|"status")\s*:\s*(?:null|"[^"\\]*")\s*,\s*){0,2}"role"\s*:\s*"([a-z]+)"/;

const usageKeys = [
  'input_tokens', 'cached_input_tokens', 'cache_write_input_tokens',
  'output_tokens', 'reasoning_output_tokens', 'total_tokens',
];
const TOOL_CALL_TYPES = new Set(['function_call', 'custom_tool_call', 'web_search_call', 'mcp_call']);
const END_EVENT_TYPES = new Set(['task_complete', 'turn_aborted']);
const VALID_EFFORTS = new Set(['minimal', 'low', 'medium', 'high', 'xhigh', 'max', 'ultra', 'persistent', 'none']);

function usageFields(usage) {
  const fields = {};
  for (const field of usageKeys) {
    const value = usage[field];
    if (Number.isSafeInteger(value) && value >= 0) fields[field] = value;
  }
  return fields;
}

// Older rollouts only carry token_count. Its last value can be a replay,
// a context fill or a reset. Require an additive increment for every field.
function counterIncrement(previous, total, last) {
  if (!last || !total || !(last.total_tokens > 0)
      || last.input_tokens + last.output_tokens !== last.total_tokens
      || last.cached_input_tokens > last.input_tokens || last.reasoning_output_tokens > last.output_tokens) return null;
  for (const field of usageKeys) {
    if (last[field] === undefined && total[field] === undefined) continue;
    const before = previous ? previous[field] : 0;
    if (![before, total[field], last[field]].every(n => Number.isSafeInteger(n) && n >= 0)
        || total[field] - before !== last[field]) return null;
  }
  return usageFields(last);
}

// A turn can reappear in another copy of the rollout, or acquire native
// response IDs on the next read. In either case use only the native records.
function preferNative(requests, counters, turn) {
  const pending = counters.get(turn);
  if (pending === null) return;
  if (pending) for (const key of pending) requests.delete(key);
  counters.set(turn, null);
}

function addRequest(requests, counters, id, record) {
  if (record.source === 'token_count') {
    const pending = counters.get(record.turn);
    if (pending === null) return;
    if (!pending) counters.set(record.turn, new Set([id]));
    else pending.add(id);
  } else {
    preferNative(requests, counters, record.turn);
  }
  const prior = requests.get(id);
  if (!prior || (prior.scope !== 'same' && record.scope === 'same')
      || (prior.scope === record.scope && record.time < prior.time)) requests.set(id, record);
}

function effortIdentifier(value) {
  const name = typeof value === 'string' ? value.trim().toLowerCase() : null;
  return VALID_EFFORTS.has(name) ? name : null;
}

function modelIdentifier(value) {
  return typeof value === 'string' && /^[a-z0-9][a-z0-9._:-]{0,79}$/i.test(value) ? value : null;
}

function bufferMightBeRelevant(buf, waitingForSkills) {
  if (buf.length <= FAST_SKIP_THRESHOLD || buf[0] !== 123) return true;
  const head = buf.toString('latin1', 0, HEAD_SCAN_BYTES);
  const event = EVENT_HEADER.exec(head);
  if (!event) return true;
  // A compaction embeds copies of earlier turns, never a new call or reading.
  if (event[1] === 'compacted') return false;
  const kind = event[2];
  if (!kind) return true;
  if (event[1] === 'event_msg') {
    return kind === 'token_count' || kind === 'task_started' || END_EVENT_TYPES.has(kind) || kind === 'user_message';
  }
  if (kind === 'message') {
    const role = MESSAGE_ROLE.exec(head.slice(event[0].length))?.[1];
    return !role || role === 'user';
  }
  if (kind === 'function_call_output' || kind === 'custom_tool_call_output') return waitingForSkills;
  // Unknown events can carry injected skills under a late role field.
  return kind !== 'reasoning';
}

function parseLine(line) {
  try { return JSON.parse(line.charCodeAt(0) === 0xfeff ? line.slice(1) : line); } catch { return null; }
}

function* headerLines(buffer, completeEnd) {
  let start = 0;
  for (let end = buffer.indexOf(10); end !== -1; end = buffer.indexOf(10, start)) {
    yield buffer.toString('utf8', start, end);
    start = end + 1;
  }
  if (completeEnd && start < buffer.length) yield buffer.toString('utf8', start);
}

async function readPart(file, bytes, start) {
  const target = Buffer.alloc(bytes);
  let offset = 0;
  while (offset < bytes) {
    const { bytesRead } = await file.read(target, offset, bytes - offset, start + offset);
    if (!bytesRead) break;
    offset += bytesRead;
  }
  return target.subarray(0, offset);
}

function sessionMetadata(head) {
  for (const line of head) {
    const event = parseLine(line);
    if (event?.type !== 'session_meta') continue;
    // Keep identifiers and ownership only. Instructions and the remaining
    // header lines can be large and may contain private prompt text.
    const { id, session_id, creator_account_id, cwd, timestamp, source, parent_thread_id,
      subagent_history_start_ordinal, agent_nickname } = event.payload ?? {};
    return { id, session_id, creator_account_id, cwd, timestamp, source, parent_thread_id,
      subagent_history_start_ordinal, agent_nickname };
  }
}

function sessionReference(salt, thread) {
  return typeof thread === 'string'
    ? createHmac('sha256', salt).update('session/' + thread).digest('hex').slice(0, 16) : null;
}

function parentThreadOf(meta) {
  if (!meta || typeof meta !== 'object') return null;
  if (typeof meta.parent_thread_id === 'string' && meta.parent_thread_id.trim()) return meta.parent_thread_id.trim();
  const spawnParent = typeof meta.source === 'object' ? meta.source?.subagent?.thread_spawn?.parent_thread_id : null;
  if (typeof spawnParent === 'string' && spawnParent.trim()) return spawnParent.trim();
  return null;
}

function isSubagentMeta(meta) {
  if (!meta || typeof meta !== 'object') return false;
  return Boolean((typeof meta.source === 'object' && meta.source?.subagent) || parentThreadOf(meta));
}

const AMBIENT_BLOCK_RE = /^\s*<(?:in-app-browser-context|environment_context|instructions|turn_aborted|system[_-]instruction)\b/i;

function isAmbientUserText(text) {
  return typeof text === 'string' && AMBIENT_BLOCK_RE.test(text);
}

function addLabels(previous, next) {
  return [...new Set([...(previous ?? []), ...(next ?? [])].filter(Boolean))];
}

// Codex may wrap several shell reads in a single exec tool call. Paths are
// candidates only. Require the matching skill's front matter in the result.
function skillReads(payload) {
  const raw = payload.arguments ?? payload.input;
  if (typeof raw !== 'string' || !/SKILL\.md/i.test(raw)) return [];
  const command = raw.replace(/[\\/]+/g, '/');
  if (!/\b(?:get-content|cat|readFile(?:Sync)?|read_file|head|sed|gc|type)\b/i.test(command)
      && payload.name !== 'read_file') return [];
  const candidates = new Set();
  for (const [path] of command.matchAll(/(?<![\w.-])\.(?:agents?|codex|claude|gemini)\/[^'"<>\r\n;|]{0,512}?skills\/(?:\.system\/)?[\p{L}\p{N}_.:-]+(?=\/SKILL\.md\b|["'])/giu)) {
    const name = skillFromPath(path + '/SKILL.md');
    if (name) candidates.add(name);
  }
  // Also handle "$skills/name/SKILL.md" when $skills is set to the
  // installed directory in this very call, without evaluating the command.
  if (/(?<![\w.-])\.(?:agents?|codex|claude|gemini)\/skills\/?["']/i.test(command)) {
    for (const [, name] of command.matchAll(/\$[\w]+\/([\p{L}\p{N}_.:-]+)\/SKILL\.md\b/giu)) {
      candidates.add(name.toLowerCase());
    }
  }
  return [...candidates];
}

function confirmedSkillReads(payload, names) {
  let output = Array.isArray(payload.output)
    ? payload.output.map(item => item?.text).join('\n') : payload.output;
  if (typeof output === 'string' && output.startsWith('{')) {
    const legacy = parseLine(output);
    if (typeof legacy?.output === 'string') {
      if (legacy.metadata?.exit_code !== 0) return [];
      output = legacy.output;
    }
  }
  if (typeof output !== 'string' || /^(?:script (?:failed|error)|process exited with code (?!0\b)|exit code:\s*(?!0\b)\d)/im.test(output)) return [];
  const text = output.replace(/(?:\\r)?\\n/g, '\n');
  const loaded = new Set();
  for (const [, name] of text.matchAll(/^[\uFEFF \t]*---[ \t]*\r?\nname:[ \t]*["']?([\p{L}\p{N}_.:-]+)["']?[ \t]*\r?$/gimu)) {
    loaded.add(name.toLowerCase());
  }
  return names.filter(name => loaded.has(name));
}

function injectedSkills(payload, kinds) {
  const names = [];
  for (const [i, kind] of kinds.entries()) {
    if (kind !== 'skills.selected_skill_instructions') continue;
    const text = payload.content?.[i]?.text;
    const path = typeof text === 'string' && text.match(/<path>([^<]+)<\/path>/i)?.[1];
    const name = skillFromPath(path);
    if (name) names.push(name);
  }
  return names;
}

function sessionScope(meta, accountId, verifiedThreads) {
  const owner = meta?.creator_account_id;
  if (owner) return !accountId ? 'unverified' : owner === accountId ? 'same' : 'different';
  const thread = meta?.id ?? meta?.session_id;
  const parentThread = parentThreadOf(meta);
  return accountId && ((thread && verifiedThreads?.has(thread)) || (parentThread && verifiedThreads?.has(parentThread)))
    ? 'same' : 'unverified';
}

function createRolloutReader(meta, scope, salt, includePreviews, scopedSnapshots = false) {
  const thread = meta?.id ?? meta?.session_id;
  const parentThread = parentThreadOf(meta);
  const isSubagent = isSubagentMeta(meta);
  const spawn = meta?.source?.subagent?.thread_spawn;
  const nickname = spawn?.agent_nickname ?? meta?.agent_nickname;
  const agentName = typeof nickname === 'string' ? nickname.trim().slice(0, 80) : undefined;
  const turns = new Map();
  const requests = new Map();
  const counters = new Map();
  let previousTotal;
  let counterSegment = 0;
  const snapshots = [];
  const reference = id => createHmac('sha256', salt).update(id).digest('hex').slice(0, 16);
  // A turn usually spans many consecutive tools and requests. Only retain the
  // last pair, not every transcript identifier.
  let lastThread, lastTurn, lastTurnRef, lastRoot, lastRootRef;
  function turnReference(threadId, turnId) {
    if (threadId !== lastThread || turnId !== lastTurn) {
      lastThread = threadId;
      lastTurn = turnId;
      lastTurnRef = reference(threadId + '/' + turnId);
    }
    return lastTurnRef;
  }
  const sessionRefCache = new Map();
  const cachedSessionRef = id => {
    if (typeof id !== 'string') return null;
    let ref = sessionRefCache.get(id);
    if (ref === undefined) {
      ref = sessionReference(salt, id);
      sessionRefCache.set(id, ref);
    }
    return ref;
  };
  let revision = 0;
  // Only the live reader publishes multiple snapshots. Historical workers
  // and single-file summaries never need a copy of the changed turns.
  let changed;
  let malformed = 0;
  let omittedRequests = 0;
  let activeTurnId = null;
  let startedExplicitly = false;
  const skillContext = new WeakMap();
  const modelContext = new WeakMap();
  const pendingSkills = new Map();

  // A fork replays its parent's history at spawn time. The ordinal counts all
  // JSONL records, including metadata and large items skipped by the fast path.
  let inherited = isSubagent && Number.isSafeInteger(meta?.subagent_history_start_ordinal)
    ? meta.subagent_history_start_ordinal : 0;
  function add(input, preceding) {
    if (inherited > 0) { inherited--; return; }
    if (!input) return;
    // Decide from the first chunk before joining multi-megabyte history
    // copies. A short or ambiguous prefix still takes the full parser.
    if (Buffer.isBuffer(input)) {
      const head = preceding?.[0] ?? input;
      if ((input.at(-1) === 125 || input.at(-1) === 13 && input.at(-2) === 125)
          && !bufferMightBeRelevant(head, pendingSkills.size > 0)) return;
      if (preceding?.length) input = Buffer.concat([...preceding, input]);
    }
    const line = typeof input === 'string' ? input : input.toString('utf8');
    if (!line.trim()) return;
    const event = parseLine(line);
    if (!event) {
      malformed++;
      revision++;
      return;
    }
    const payload = event.payload;
    const time = Date.parse(event.timestamp);
    if (!payload || !Number.isFinite(time)) return;
    if (event.type === 'response_item' && (payload.type === 'function_call_output' || payload.type === 'custom_tool_call_output')) {
      const candidate = pendingSkills.get(payload.call_id);
      if (!candidate) return;
      pendingSkills.delete(payload.call_id);
      for (const name of confirmedSkillReads(payload, candidate.names)) {
        const origin = candidate.requested?.has(name) ? 'manual' : candidate.requested ? 'agent' : 'unknown';
        revision++;
        changed?.add(candidate.turn);
        addSkill(candidate.turn, { name, time: candidate.time, origin, evidence: 'read' });
      }
      return;
    }

    if (event.type === 'event_msg' && payload.type === 'token_count') {
      for (const quota of payload.rate_limits ? windowsFromLog(payload.rate_limits) : []) {
        if (!quota.pool) continue;
        const sample = { ...quota, time, source: 'rollout', plan: payload.rate_limits.plan_type ?? null };
        if (scopedSnapshots) sample.scope = scope;
        snapshots.push(sample);
      }
      const total = payload.info?.total_token_usage;
      if (!total) return;
      const before = previousTotal;
      previousTotal = total;
      if (total.total_tokens < before?.total_tokens) counterSegment++;
      if (!thread || !activeTurnId || (payload.turn_id && payload.turn_id !== activeTurnId)
          || (payload.thread_id && payload.thread_id !== thread)) return;
      const key = turnReference(thread, activeTurnId);
      const turn = turns.get(key);
      if (!turn || counters.get(key) === null) return;
      const usage = counterIncrement(before, total, payload.info.last_token_usage);
      if (!usage) return;
      revision++;
      changed?.add(turn);
      const context = modelContext.get(turn);
      const id = reference('counter/' + key + '/' + counterSegment + '/' + total.total_tokens);
      addRequest(requests, counters, id, {
        turn: key, time, scope, usage, source: 'token_count',
        ...(context?.model ? { model: context.model } : {}),
        ...(context?.effort ? { effort: context.effort } : {}),
      });
      turn.first = Math.min(turn.first, time);
      turn.last = Math.max(turn.last, time);
      return;
    }

    const isRequest = event.type === 'token_usage_record';
    const isToolCall = event.type === 'response_item' && TOOL_CALL_TYPES.has(payload.type);
    const isStart = event.type === 'event_msg' && payload.type === 'task_started';
    const isEnd = event.type === 'event_msg' && END_EVENT_TYPES.has(payload.type);
    const isContext = event.type === 'turn_context';
    const isEventUser = event.type === 'event_msg' && payload.type === 'user_message';
    const chat = payload.internal_chat_message_metadata_passthrough;
    const userItems = event.type === 'response_item' && payload.type === 'message' && payload.role === 'user'
      && Array.isArray(chat?.content_item_kinds)
      ? chat.content_item_kinds.flatMap((kind, index) => {
        if (typeof kind !== 'string' || !kind.startsWith('user.')) return [];
        const provenance = chat.content_item_metadata?.[index]?.provenance?.type;
        return provenance === undefined || provenance === 'user' ? [index] : [];
      })
      : [];
    const isUser = userItems.length > 0 || isEventUser;
    const injected = scope === 'same' && event.type === 'response_item' && payload.role === 'user'
      && Array.isArray(chat?.content_item_kinds) ? injectedSkills(payload, chat.content_item_kinds) : [];
    if (!isToolCall && !isRequest && !isStart && !isEnd && !isContext && !isUser && !injected.length) return;

    revision++;
    if (isStart && typeof payload.turn_id === 'string') {
      activeTurnId = payload.turn_id;
      startedExplicitly = true;
    } else if (isContext && typeof payload.turn_id === 'string' && !startedExplicitly) {
      activeTurnId = payload.turn_id;
    }

    const turnId = isToolCall ? payload.turn_id ?? activeTurnId : isEventUser
      ? (typeof payload.turn_id === 'string' ? payload.turn_id : activeTurnId)
      : isUser || injected.length
        ? (typeof chat?.turn_id === 'string' ? chat.turn_id : activeTurnId)
        : payload.turn_id;
    const threadId = payload.thread_id ?? thread;
    if (typeof turnId !== 'string' || typeof threadId !== 'string') {
      if (isRequest) {
        omittedRequests++;
        if (activeTurnId && threadId === thread) preferNative(requests, counters, turnReference(thread, activeTurnId));
      }
      return;
    }
    if (isEnd && activeTurnId === turnId) {
      activeTurnId = null;
      startedExplicitly = false;
    }

    const key = turnReference(threadId, turnId);
    const effectiveSession = cachedSessionRef(parentThread ?? threadId);
    const turn = turns.get(key) ?? {
      key, session: effectiveSession, scope, started: null, ended: null, first: Infinity, last: -Infinity,
      ...(isSubagent ? { child: true, agentReference: reference("agent/" + threadId), agentName } : {}),
    };
    for (const name of injected) addSkill(turn, { name, time, origin: 'manual', evidence: 'injected' });
    if (!isContext && !isUser && !injected.length) {
      turn.first = Math.min(turn.first, time);
      turn.last = Math.max(turn.last, time);
    }
    const attribution = payload.turn_attribution;
    const rawRoot = payload.root_turn_id ?? attribution?.root_turn_id;
    if (typeof rawRoot === 'string' && rawRoot.length > 0) {
      if (rawRoot !== lastRoot) {
        lastRoot = rawRoot;
        lastRootRef = reference('root/' + rawRoot);
      }
      const root = lastRootRef;
      if (turn.family && turn.family !== root) turn.familyConflict = true;
      turn.family = root;
      if (rawRoot !== turnId) turn.child = true;
    }
    if (attribution?.parent_turn_id) turn.child = true;
    if (isStart) {
      turn.started = time;
      turn.composer = attribution?.turn_trigger === 'composer';
    }
    if (isUser) {
      const userTexts = isEventUser
        ? [typeof payload.message === 'string' ? payload.message : typeof payload.text === 'string' ? payload.text : '']
        : userItems.flatMap(index => {
          const item = payload.content?.[index];
          return item?.type === 'input_text' && typeof item.text === 'string' ? [item.text] : [];
        });
      const nonAmbient = userTexts.filter(t => t && !isAmbientUserText(t));
      if (scope === 'same' && !turn.child && nonAmbient.length) {
        const requested = new Set(skillContext.get(turn));
        for (const text of nonAmbient) for (const name of requestedSkills(text)) requested.add(name);
        skillContext.set(turn, requested);
      }
      const allAmbient = userTexts.length > 0 && nonAmbient.length === 0;
      if (!allAmbient) {
        const msgKey = reference('message/' + (payload.id ?? turnId + '/' + time));
        turn.messages ??= new Map();
        let preview;
        let fullText;
        if (includePreviews && scope === 'same') {
          fullText = nonAmbient.join('\n\n').trim();
          const text = nonAmbient.map(t => t.slice(0, 180)).join(' ').replace(/\s+/g, ' ').trim();
          preview = text.length > 96 ? text.slice(0, 96).trimEnd() + '…' : text || undefined;
        }
        if (!turn.messages.has(msgKey) || preview) turn.messages.set(msgKey, promptMessage(time, preview, fullText));
      }
    }
    if (isEnd && (turn.ended === null || time >= turn.ended)) {
      turn.ended = time;
      turn.outcome = payload.type === 'turn_aborted' ? 'aborted' : payload.error ? 'error' : 'completed';
      if (Number.isSafeInteger(payload.duration_ms) && payload.duration_ms >= 0) turn.durationMs = payload.duration_ms;
    }
    if (isToolCall && scope === 'same') {
      const id = payload.call_id ?? payload.id;
      const name = typeof payload.name === 'string' && /^[a-z0-9_.:-]{1,100}$/i.test(payload.name)
        ? payload.name : payload.type;
      const callRef = reference('tool/' + threadId + '/' + (id ?? time + '/' + name));
      turn.tools ??= new Map();
      if (!turn.tools.has(callRef)) turn.tools.set(callRef, { time, name });
      if (typeof id === 'string' && id) {
        const names = skillReads(payload);
        if (names.length) {
          if (pendingSkills.size >= 64) pendingSkills.delete(pendingSkills.keys().next().value);
          pendingSkills.set(id, { turn, time, names, requested: skillContext.get(turn) });
        }
      }
    }
    if (isContext) {
      // Only retain machine identifiers, not free-text settings from the context record.
      const settings = payload.collaboration_mode?.settings;
      const model = modelIdentifier(payload.model) ?? modelIdentifier(settings?.model);
      const effort = effortIdentifier(payload.effort ?? payload.reasoning_effort ?? settings?.reasoning_effort);
      // A → B → A leaves the distinct labels [A, B]. Keep the active pair separately.
      modelContext.set(turn, { model, effort });
      turn.models = addLabels(turn.models, [model]);
      turn.efforts = addLabels(turn.efforts, [effort]);
    }
    changed?.add(turn);
    turns.set(key, turn);

    if (!isRequest) return;
    if (typeof payload.response_id !== 'string' || !payload.response_id || !payload.usage) {
      preferNative(requests, counters, key);
      omittedRequests++;
      return;
    }
    const usage = usageFields(payload.usage);
    const requestId = reference(threadId + '/' + payload.response_id);
    const context = modelContext.get(turn);
    const model = modelIdentifier(payload.model) ?? context?.model;
    const effort = effortIdentifier(payload.effort ?? payload.reasoning_effort) ?? context?.effort;
    const record = {
      turn: key,
      time,
      usage,
      scope,
      ...(model ? { model } : {}),
      ...(effort ? { effort } : {}),
    };
    addRequest(requests, counters, requestId, record);
  }
  return {
    add,
    get revision() { return revision; },
    publishTurns(previous) {
      const next = new Map(previous);
      for (const turn of changed ?? turns.values()) next.set(turn.key, copyTurn(turn));
      changed = new Set();
      return next;
    },
    result: () => ({
      scope, turns, requests, snapshots, malformed, omittedRequests,
    }),
  };
}

export function summarizeRollout(head, lines, accountId, salt, includePreviews = false, verifiedThreads = null) {
  const meta = sessionMetadata(head);
  const reader = createRolloutReader(meta, sessionScope(meta, accountId, verifiedThreads), salt, includePreviews);
  for (const line of lines) reader.add(line);
  return reader.result();
}

// At most one unfinished line survives a yield. Once a newline has been
// processed in the current block, all older buffers are safe to refill.
async function* plainChunks(path, size, start, chunkSize) {
  const file = await open(path, 'r');
  let previous, spare;
  try {
    while (start < size) {
      const length = Math.min(chunkSize, size - start);
      const buffer = spare ?? Buffer.allocUnsafeSlow(length);
      const { bytesRead } = await file.read(buffer, 0, length, start);
      if (!bytesRead) break;
      start += bytesRead;
      const chunk = buffer.subarray(0, bytesRead);
      yield chunk;
      spare = chunk.includes(10) ? previous : undefined;
      previous = buffer;
    }
  } finally {
    await file.close();
  }
}

// On Node 24 a Zstandard decoder can stop at a frame boundary inside a
// chunk. Resume at the bytes actually consumed, not at the read-ahead offset.
async function* sessionChunks(path, size, cursor = 0, chunkSize = STREAM_CHUNK_BYTES) {
  if (!path.endsWith('.zst')) {
    yield* plainChunks(path, size, cursor, chunkSize);
    return;
  }
  let start = 0;
  while (start < size) {
    const source = createReadStream(path, { start, end: size - 1, highWaterMark: chunkSize });
    const decoder = createZstdDecompress({ chunkSize });
    source.once('error', error => decoder.destroy(error));
    try {
      yield* source.pipe(decoder);
      if (!decoder.bytesWritten) throw new Error('Archivo comprimido incompleto.');
      start += decoder.bytesWritten;
    } finally {
      source.destroy();
      decoder.destroy();
    }
  }
}

async function appendSession(state, path, size) {
  let parts = [];
  let length = 0;
  let cursor = state.cursor;
  let offset = cursor;
  const compressed = path.endsWith('.zst');
  for await (const chunk of sessionChunks(path, size, cursor)) {
    if (!compressed) {
      if (!offset) {
        state.prefixBytes = Math.min(chunk.length, HEADER_BYTES);
        state.prefix = hash('sha256', chunk.subarray(0, state.prefixBytes));
      }
      offset += chunk.length;
      if (offset === size) {
        state.tailBytes = Math.min(chunk.length, 4096);
        state.tail = hash('sha256', chunk.subarray(-state.tailBytes));
      }
    }
    let start = 0;
    for (let end = chunk.indexOf(10, start); end !== -1; end = chunk.indexOf(10, start)) {
      const piece = chunk.subarray(start, end);
      const totalLen = length + piece.length;
      if (totalLen <= MAX_SESSION_LINE) {
        state.reader.add(piece, parts);
      } else {
        state.reader.add(null);
        state.skippedLines++;
      }
      cursor += totalLen + 1;
      state.cursor = cursor;
      parts = [];
      length = 0;
      start = end + 1;
    }
    if (start < chunk.length) {
      const rest = chunk.subarray(start);
      length += rest.length;
      if (length <= MAX_SESSION_LINE) parts.push(rest);
      else parts = [];
    }
  }
  if (!compressed && offset !== size) throw new Error('La sesión cambió durante la lectura.');
  if (compressed && length) {
    if (length <= MAX_SESSION_LINE) state.reader.add(parts.pop(), parts);
    else state.skippedLines++;
  }
}

function sameFileVersion(a, b) {
  return a && a.ino === b.ino && a.birth === b.birth && a.mtime === b.mtime && a.ctime === b.ctime && a.size === b.size;
}

// A file can be truncated and regrown between samples without changing its
// inode. Validate both boundaries, keeping digests instead of raw messages.
async function canResume(state, file) {
  if (!state.tail || file.size <= state.size || file.ino !== state.ino || file.birth !== state.birth) return false;
  const handle = await open(file.absolute, 'r');
  try {
    const prefix = await readPart(handle, state.prefixBytes, 0);
    if (hash('sha256', prefix) !== state.prefix) return false;
    if (state.prefixBytes === state.size) return true;
    const tail = await readPart(handle, state.tailBytes, state.size - state.tailBytes);
    return hash('sha256', tail) === state.tail;
  } finally {
    await handle.close();
  }
}

export async function readHistoricalRollout({ file, scope, includePreviews }) {
  const reader = createRolloutReader(file.meta, scope, file.salt, includePreviews, true);
  const state = { reader, cursor: 0, skippedLines: 0 };
  await appendSession(state, file.absolute, file.size);
  const result = reader.result();
  for (const turn of result.turns.values()) turn.messages ??= undefined;
  return { ...result, skippedLines: state.skippedLines };
}

async function scanSession(file, accountId, salt, includePreviews, cache, verifiedThreads, readArchive) {
  const { absolute, meta, size } = file;
  const scope = sessionScope(meta, accountId, verifiedThreads);
  let state = cache?.get(absolute);
  if (state && state.accountId === accountId && state.includePreviews === includePreviews
      && state.result.scope === scope && state.salt.equals(salt)) {
    if (sameFileVersion(state, file)) return state.result;
    if (!isDeepStrictEqual(meta, state.meta) || !await canResume(state, file)) state = undefined;
  } else state = undefined;

  if (!state && readArchive) {
    const result = await readArchive({ file, scope, includePreviews });
    if (result) {
      cache?.set(absolute, { ...file, result, accountId, includePreviews });
      return result;
    }
  }

  if (!state) {
    state = {
      cursor: 0, skippedLines: 0, accountId, salt, includePreviews,
      reader: createRolloutReader(meta, scope, salt, includePreviews, true),
    };
  }
  try {
    await appendSession(state, absolute, size);
  } catch (error) {
    // A partially consumed stream has already advanced its private reader.
    cache?.delete(absolute);
    throw error;
  }
  Object.assign(state, file);
  const raw = state.reader.result();
  let turns = state.result?.turns;
  if (state.revision !== state.reader.revision) {
    state.revision = state.reader.revision;
    turns = state.reader.publishTurns(turns);
  } else if (state.skippedLines === state.result.skippedLines && state.snapshotCount === raw.snapshots.length) {
    return state.result;
  }
  state.snapshotCount = raw.snapshots.length;
  state.result = { ...raw, turns, skippedLines: state.skippedLines };
  cache?.set(absolute, state);
  return state.result;
}

function mtimeIso(mtime) {
  return new Date(mtime).toISOString();
}

async function readSessionHeader(path, size) {
  if (!path.endsWith('.zst')) {
    const file = await open(path, 'r');
    try {
      return headerLines(await readPart(file, Math.min(HEADER_BYTES, size), 0), size < HEADER_BYTES);
    } finally {
      await file.close();
    }
  }
  const parts = [];
  let bytes = 0;
  for await (const part of sessionChunks(path, size, 0, HEADER_BYTES)) {
    parts.push(part.subarray(0, HEADER_BYTES - bytes));
    bytes += parts.at(-1).length;
    if (bytes >= HEADER_BYTES) break;
  }
  return headerLines(Buffer.concat(parts), bytes < HEADER_BYTES);
}

// Keep previous frames immutable even as the reader continues an open turn.
function copyTurn(turn) {
  const copy = { ...turn, messages: turn.messages && new Map(turn.messages) };
  if (turn.tools) copy.tools = new Map(turn.tools);
  return copy;
}

// The caller passes a new workspace wrapper on every sample. Cache only the
// usage index by the underlying file cache, never the catalog or coverage.
const usageByCache = new WeakMap();

function mergeUsage(results, cache, accountId, salt, includePreviews) {
  const previous = cache && usageByCache.get(cache);
  if (previous && previous.accountId === accountId && previous.salt.equals(salt)
      && previous.includePreviews === includePreviews && previous.results.length === results.length) {
    if (results.every((r, i) => previous.results[i] === r)) return previous;
    if (results.every((r, i) => previous.results[i].turns === r.turns)) {
      const snapshots = [];
      for (const result of results) for (const sample of result.snapshots) snapshots.push(sample);
      const usage = { ...previous, results, snapshots };
      usageByCache.set(cache, usage);
      return usage;
    }
  }
  const turns = new Map();
  const requests = new Map();
  const snapshots = [];
  const merged = new Set();
  let requestCount = 0;
  for (const result of results) {
    for (const [key, turn] of result.turns) {
      let prior = turns.get(key);
      if (!prior) {
        turns.set(key, turn);
        continue;
      }
      if (!merged.has(key)) {
        prior = copyTurn(prior);
        merged.add(key);
        turns.set(key, prior);
      }
      prior.first = Math.min(prior.first, turn.first);
      prior.last = Math.max(prior.last, turn.last);
      prior.started = Math.min(prior.started ?? Infinity, turn.started ?? Infinity);
      if (prior.started === Infinity) prior.started = null;
      if (turn.ended !== null && (prior.ended === null || turn.ended >= prior.ended)) {
        prior.ended = turn.ended;
        prior.outcome = turn.outcome;
        prior.durationMs = turn.durationMs ?? prior.durationMs;
      }
      if (prior.family && turn.family && prior.family !== turn.family) prior.familyConflict = true;
      prior.family ??= turn.family;
      prior.familyConflict ||= turn.familyConflict;
      prior.child ||= turn.child;
      prior.agentReference ??= turn.agentReference;
      prior.agentName ??= turn.agentName;
      prior.composer ||= turn.composer;
      if (turn.skills) prior.skills = mergeSkills(prior.skills, turn.skills);
      if (turn.tools) {
        prior.tools ??= new Map();
        for (const [key, tool] of turn.tools) if (!prior.tools.has(key)) prior.tools.set(key, tool);
      }
      if (turn.messages) {
        prior.messages ??= new Map();
        for (const [msgKey, message] of turn.messages)
          if (!prior.messages.has(msgKey) || message.preview) prior.messages.set(msgKey, message);
      }
      prior.models = addLabels(prior.models, turn.models);
      prior.efforts = addLabels(prior.efforts, turn.efforts);
      if (turn.scope === 'same') prior.scope = 'same';
    }
    // Each reader already reconciled its native responses and legacy counters.
    // Only re-run that reconciliation across files if their IDs actually overlap.
    if (!merged.size) {
      for (const [key, record] of result.requests) requests.set(key, record);
      requestCount += result.requests.size;
    }
    for (const row of result.snapshots) snapshots.push(row);
  }
  if (merged.size || requests.size !== requestCount) {
    requests.clear();
    const counters = new Map();
    for (const result of results) {
      for (const [key, record] of result.requests) addRequest(requests, counters, key, record);
    }
  }
  const usage = { results, turns, requests, snapshots, accountId, salt, includePreviews };
  if (cache) usageByCache.set(cache, usage);
  return usage;
}

export async function recentHistory(home, accountId, salt, includePreviews = false, workspace) {
  salt = Buffer.from(salt);
  const files = [];
  let unavailableRoots = 0;
  let skipped = 0;
  let quotaGapUnknown = false;
  const candidatePaths = [];
  for (const root of ['sessions', 'archived_sessions']) {
    const path = join(home, root);
    try {
      for (const entry of await readdir(path, { recursive: true, withFileTypes: true })) {
        if (!entry.isFile() || !/^rollout-.*\.jsonl(?:\.zst)?$/.test(entry.name)) continue;
        candidatePaths.push(join(entry.parentPath, entry.name));
      }
    } catch (error) {
      unavailableRoots++;
      quotaGapUnknown ||= error.code !== 'ENOENT';
    }
  }
  const statResults = await mapConcurrent(candidatePaths, STAT_CONCURRENCY, async absolute => {
    try {
      const info = await stat(absolute);
      return { absolute, mtime: info.mtimeMs, ctime: info.ctimeMs, birth: info.birthtimeMs, size: info.size, ino: info.ino };
    } catch {
      skipped++;
      return null;
    }
  });
  for (const item of statResults) if (item) files.push(item);

  files.sort((a, b) => b.mtime - a.mtime);
  const relevant = [];
  const coverage = {
    discoveredFiles: files.length, scannedFiles: 0, truncatedFiles: 0, skippedFiles: skipped,
    unavailableRoots, sameAccountFiles: 0, unverifiedFiles: 0, otherAccountFiles: 0,
    malformedLines: 0, requestsWithoutIdentity: 0,
  };
  const collected = [];
  const sessionFiles = new Map();
  const verifiedThreads = workspace?.projectIndex?.threads ?? null;
  function register(file, partial) {
    const { absolute, mtime, meta, reference } = file;
    if (isSubagentMeta(meta)) return;
    const thread = meta?.id ?? meta?.session_id;
    const owner = meta?.creator_account_id;
    const owned = owner
      ? Boolean(accountId && owner === accountId)
      : Boolean(accountId && thread && verifiedThreads?.has(thread));
    if (reference && owned) {
      sessionFiles.set(absolute, {
        path: absolute, file, thread, cwd: meta.cwd, reference, mtime,
        startedAt: meta.timestamp, partial,
      });
    }
  }
  const recentCache = workspace?.recentCache;
  const headerCache = workspace?.headerCache;
  const recentCutoff = Date.now() - QUOTA_HISTORY_MS;
  if (recentCache || headerCache) {
    const known = new Map(files.map((file, index) => [file.absolute, index]));
    for (const path of recentCache?.keys() ?? []) {
      const index = known.get(path);
      if (index === undefined || (index >= ALWAYS_SCAN_COUNT && files[index].mtime < recentCutoff))
        recentCache.delete(path);
    }
    if (headerCache) for (const path of headerCache.keys()) if (!known.has(path)) headerCache.delete(path);
  }

  async function cachedHeader(file) {
    const cached = headerCache?.get(file.absolute);
    const reuse = sameFileVersion(cached, file);
    if (reuse && cached.salt.equals(salt)) return cached;
    const meta = reuse ? cached.meta : sessionMetadata(await readSessionHeader(file.absolute, file.size));
    const reference = sessionReference(salt, meta?.id ?? meta?.session_id);
    const entry = { ...file, meta, reference, salt };
    headerCache?.set(file.absolute, entry);
    return entry;
  }

  const skippedInLoop = new Set();
  const count = recentFileCount(files, INITIAL_FILES, recentCutoff,
    recentCache && (file => recentCache.has(file.absolute) ? null : file.size), workspace?.allRecent);
  const topSlice = files.slice(0, count).map((file, fileIndex) => ({ file, fileIndex }));
  const scannedTop = await scanRolloutBatch(topSlice, recentCache, recentCutoff, async ({ file, fileIndex }, readArchive) => {
    const { absolute, mtime } = file;
    try {
      const header = await cachedHeader(file);
      if (fileIndex >= ALWAYS_SCAN_COUNT && mtime < recentCutoff && workspace) {
        return { kind: 'header', header };
      }
      const archive = header.reference === workspace?.selected ? undefined : readArchive;
      const result = await scanSession(header, accountId, salt, includePreviews, recentCache, verifiedThreads, archive);
      return { kind: 'scanned', absolute, result, truncated: Boolean(result.skippedLines), header };
    } catch {
      return { kind: 'error', absolute };
    }
  });

  for (const item of scannedTop) {
    if (item.kind === 'header') {
      register(item.header, true);
    } else if (item.kind === 'scanned') {
      collected.push({ path: item.absolute, result: item.result, truncated: item.truncated, full: true });
      if (workspace && item.result.scope === 'same') register(item.header, item.truncated);
    } else {
      coverage.skippedFiles++;
      skippedInLoop.add(item.absolute);
    }
  }

  if (workspace?.projectIndex && accountId) {
    const beyondSample = files.slice(topSlice.length).filter(file =>
      workspace.projectIndex.files.has(projectPath(file.absolute)?.replace(/\.zst$/, '')));
    // Index these session headers only. Opening a session streams its body on demand.
    const beyondHeaders = await mapConcurrent(beyondSample, 8, async file => {
      try {
        return await cachedHeader(file);
      } catch {
        return null; /* The indexed file may have moved while Codex was writing. */
      }
    });
    for (const entry of beyondHeaders) {
      if (entry) register(entry, true);
    }
  }

  const catalog = new Map();
  let sessionCatalog = [];
  let selectedSession = null;
  if (workspace) {
    for (const file of sessionFiles.values()) {
      const entry = catalog.get(file.reference) ?? {
        reference: file.reference, startedAt: file.startedAt || mtimeIso(file.mtime),
        updatedAt: workspace.projectIndex?.threads.get(file.thread)?.updatedAt ?? mtimeIso(file.mtime), partial: false,
        ...sessionProject(workspace.projectIndex, file.thread, file.cwd),
      };
      entry.partial ||= file.partial;
      catalog.set(file.reference, entry);
    }
    sessionCatalog = [...catalog.values()].sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
    selectedSession = catalog.has(workspace.selected) ? workspace.selected : sessionCatalog[0]?.reference ?? null;
    const selectedPaths = [...sessionFiles.values()].filter(file => file.reference === selectedSession);
    const paths = new Set(selectedPaths.map(file => file.path));
    for (const path of workspace.cache.keys()) if (!paths.has(path)) workspace.cache.delete(path);
    if (selectedSession) {
      let partial = false;
      for (const entry of selectedPaths) {
        const existingIndex = collected.findIndex(item => item.path === entry.path);
        if (existingIndex !== -1 && collected[existingIndex].full) {
          const existing = collected[existingIndex];
          partial ||= Boolean(existing.truncated || existing.result.malformed);
          continue;
        }
        try {
          const full = await scanSession(entry.file, accountId, salt, includePreviews, workspace.cache, verifiedThreads);
          partial ||= Boolean(full.skippedLines || full.malformed);
          const item = { path: entry.path, result: full, truncated: Boolean(full.skippedLines), full: true };
          if (existingIndex === -1) {
            collected.push(item);
            if (skippedInLoop.has(entry.path)) coverage.skippedFiles--;
          } else collected[existingIndex] = item;
        } catch {
          partial = true;
        }
      }
      catalog.get(selectedSession).partial = partial;
    }
  }

  // Ownership is separate from coverage. Fully parsed turns from an unknown
  // account still block overlapping intervals in the turn index. They never
  // contribute readings or weights, nor invalidate days before they started.
  const completePaths = new Set(collected.filter(({ result, truncated, full }) => {
    if (!full || result.scope === 'different') return full;
    if (truncated || result.malformed || result.omittedRequests) return false;
    if (result.scope === 'same') return true;
    if (!result.turns.size) return false;
    for (const turn of result.turns.values()) {
      if (!Number.isFinite(turn.started ?? turn.first) || !Number.isFinite(turn.ended ?? turn.last)) return false;
    }
    return true;
  }).map(item => item.path));
  coverage.quotaGapUnknown = quotaGapUnknown || skipped > 0;
  coverage.quotaGapThrough = files.find(file => !completePaths.has(file.absolute))?.mtime ?? null;
  for (const { result, truncated } of collected) {
    coverage.scannedFiles++;
    if (truncated) coverage.truncatedFiles++;
    if (result.scope === 'same') coverage.sameAccountFiles++;
    if (result.scope === 'unverified') coverage.unverifiedFiles++;
    if (result.scope === 'different') {
      coverage.otherAccountFiles++;
      continue;
    }
    coverage.malformedLines += result.malformed;
    coverage.requestsWithoutIdentity += result.omittedRequests;
    relevant.push(result);
  }
  const { turns, requests, snapshots } = mergeUsage(relevant, recentCache, accountId, salt, includePreviews);
  return refreshProjectFolders({
    coverage, turns, requests, snapshots, sessionCatalog, selectedSession,
    projects: workspace?.projectIndex?.projectList ?? null,
  }, workspace?.projectIndex?.projectRoots);
}
