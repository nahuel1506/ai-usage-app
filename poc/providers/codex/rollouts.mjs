import { createReadStream } from 'node:fs';
import { createHmac } from 'node:crypto';
import { open, readdir, stat } from 'node:fs/promises';
import { join } from 'node:path';
import { createZstdDecompress } from 'node:zlib';
import { promptMessage } from '../../shared/prompt-text.mjs';
import { windowsFromLog } from './app-server.mjs';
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
const HEAD_MARKERS = [
  'token_usage_record',
  'token_count',
  'task_started',
  'task_complete',
  'turn_aborted',
  'turn_context',
  'session_meta',
  'user_message',
  '"function_call"',
  '"custom_tool_call"',
  '"web_search_call"',
  '"mcp_call"',
].map(s => Buffer.from(s, 'utf8'));
const MARKER_MESSAGE = Buffer.from('"message"', 'utf8');
const MARKER_ROLE_USER = Buffer.from('"user"', 'utf8');
const MARKER_USER_KIND = Buffer.from('"user.', 'utf8');
const MARKER_TOOL_OUTPUT = Buffer.from('_call_output"', 'utf8');

const usageKeys = [
  'input_tokens', 'cached_input_tokens', 'cache_write_input_tokens',
  'output_tokens', 'reasoning_output_tokens', 'total_tokens',
];
const TOOL_CALL_TYPES = new Set(['function_call', 'custom_tool_call', 'web_search_call', 'mcp_call']);
const END_EVENT_TYPES = new Set(['task_complete', 'turn_aborted']);
const VALID_EFFORTS = new Set(['minimal', 'low', 'medium', 'high', 'xhigh', 'max', 'ultra', 'persistent', 'none']);

function usageFields(usage) {
  return Object.fromEntries(usageKeys.flatMap(field => {
    const value = usage[field];
    return Number.isSafeInteger(value) && value >= 0 ? [[field, value]] : [];
  }));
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
  const head = buf.subarray(0, HEAD_SCAN_BYTES);
  if (waitingForSkills && head.includes(MARKER_TOOL_OUTPUT)) return true;
  for (let i = 0; i < HEAD_MARKERS.length; i++) {
    if (head.includes(HEAD_MARKERS[i])) return true;
  }
  if (head.includes(MARKER_MESSAGE) && (head.includes(MARKER_ROLE_USER) || buf.includes(MARKER_USER_KIND))) {
    return true;
  }
  return false;
}

function parseLine(line) {
  try { return JSON.parse(line.replace(/^\uFEFF/, '')); } catch { return null; }
}

function plainRange(buffer, completeEnd) {
  const text = buffer.toString('utf8');
  const lines = text.split('\n');
  if (!completeEnd || lines.at(-1) === '') lines.pop();
  return lines;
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
  return head.map(parseLine).find(event => event?.type === 'session_meta')?.payload;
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

function createRolloutReader(head, accountId, salt, includePreviews, verifiedThreads = null, preParsedMeta = undefined) {
  const meta = preParsedMeta !== undefined ? preParsedMeta : sessionMetadata(head);
  const owner = meta?.creator_account_id;
  const thread = meta?.id ?? meta?.session_id;
  const parentThread = parentThreadOf(meta);
  const isSubagent = isSubagentMeta(meta);
  const spawn = meta?.source?.subagent?.thread_spawn;
  const nickname = spawn?.agent_nickname ?? meta?.agent_nickname;
  const agentName = typeof nickname === 'string' ? nickname.trim().slice(0, 80) : undefined;
  const verifiedByCatalog = Boolean(
    accountId && verifiedThreads && ((thread && verifiedThreads.has(thread)) || (parentThread && verifiedThreads.has(parentThread))),
  );
  const scope = owner
    ? (!accountId ? 'unverified' : owner === accountId ? 'same' : 'different')
    : verifiedByCatalog ? 'same' : 'unverified';
  const turns = new Map();
  const requests = new Map();
  const counters = new Map();
  let previousTotal;
  let counterSegment = 0;
  const snapshots = [];
  const reference = id => createHmac('sha256', salt).update(id).digest('hex').slice(0, 16);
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
  function add(input) {
    if (inherited > 0) { inherited--; return; }
    if (!input || (Buffer.isBuffer(input) && !bufferMightBeRelevant(input, pendingSkills.size > 0))) return;
    const line = typeof input === 'string' ? input : input.toString('utf8');
    if (!line.trim()) return;
    const event = parseLine(line);
    if (!event) {
      malformed++;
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
        addSkill(candidate.turn, { name, time: candidate.time, origin, evidence: 'read' });
      }
      return;
    }

    if (event.type === 'event_msg' && payload.type === 'token_count') {
      for (const quota of payload.rate_limits ? windowsFromLog(payload.rate_limits) : []) {
        if (!quota.pool) continue;
        snapshots.push({ ...quota, time, source: 'rollout', plan: payload.rate_limits.plan_type ?? null });
      }
      const total = payload.info?.total_token_usage;
      if (!total) return;
      const before = previousTotal;
      previousTotal = total;
      if (total.total_tokens < before?.total_tokens) counterSegment++;
      if (!thread || !activeTurnId || (payload.turn_id && payload.turn_id !== activeTurnId)
          || (payload.thread_id && payload.thread_id !== thread)) return;
      const key = reference(thread + '/' + activeTurnId);
      const turn = turns.get(key);
      if (!turn || counters.get(key) === null) return;
      const usage = counterIncrement(before, total, payload.info.last_token_usage);
      if (!usage) return;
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
        if (activeTurnId && threadId === thread) preferNative(requests, counters, reference(thread + '/' + activeTurnId));
      }
      return;
    }
    if (isEnd && activeTurnId === turnId) {
      activeTurnId = null;
      startedExplicitly = false;
    }

    const key = reference(threadId + '/' + turnId);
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
      const root = reference('root/' + rawRoot);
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
    result: () => ({
      scope, turns, requests, snapshots, malformed, omittedRequests,
    }),
  };
}

export function summarizeRollout(head, lines, accountId, salt, includePreviews = false, verifiedThreads = null) {
  const reader = createRolloutReader(head, accountId, salt, includePreviews, verifiedThreads);
  for (const line of lines) reader.add(line);
  return reader.result();
}

// On Node 24 a Zstandard decoder can stop at a frame boundary inside a
// chunk. Resume at the bytes actually consumed, not at the read-ahead offset.
async function* sessionChunks(path, size, cursor = 0) {
  const compressed = path.endsWith('.zst');
  let start = compressed ? 0 : cursor;
  while (start < size) {
    const source = createReadStream(path, { start, end: size - 1, highWaterMark: STREAM_CHUNK_BYTES });
    if (!compressed) {
      yield* source;
      return;
    }
    const decoder = createZstdDecompress({ chunkSize: STREAM_CHUNK_BYTES });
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
  for await (const chunk of sessionChunks(path, size, cursor)) {
    let start = 0;
    for (let end = chunk.indexOf(10, start); end !== -1; end = chunk.indexOf(10, start)) {
      const piece = chunk.subarray(start, end);
      const totalLen = length + piece.length;
      if (totalLen <= MAX_SESSION_LINE) {
        state.reader.add(parts.length ? Buffer.concat([...parts, piece]) : piece);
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
  if (path.endsWith('.zst') && length) {
    if (length <= MAX_SESSION_LINE) state.reader.add(Buffer.concat(parts));
    else state.skippedLines++;
  }
}

async function readSelectedRollout(entry, accountId, salt, includePreviews, cache, verifiedThreads = null) {
  const info = await stat(entry.path);
  const compressed = entry.path.endsWith('.zst');
  const verified = Boolean(accountId && verifiedThreads && entry.thread && verifiedThreads.has(entry.thread));
  let state = cache.get(entry.path);
  if (!state || state.accountId !== accountId || state.includePreviews !== includePreviews
      || state.verified !== verified
      || state.ino !== info.ino || (!compressed && info.size < state.cursor)
      || (compressed && (state.mtime !== info.mtimeMs || state.size !== info.size))) {
    state = {
      cursor: 0, skippedLines: 0, accountId, includePreviews, verified, ino: info.ino, mtime: -1, size: 0,
      reader: createRolloutReader(entry.head, accountId, salt, includePreviews, verifiedThreads),
    };
    cache.set(entry.path, state);
  }
  const needsRead = compressed
    ? (state.mtime !== info.mtimeMs || state.size !== info.size)
    : (state.mtime !== info.mtimeMs || state.cursor !== info.size);
  if (needsRead) {
    await appendSession(state, entry.path, info.size);
    state.mtime = info.mtimeMs;
    state.size = info.size;
  }
  return { ...state.reader.result(), skippedLines: state.skippedLines };
}

function mtimeIso(mtime) {
  return new Date(mtime).toISOString();
}

async function readSessionHeader(path, size) {
  if (!path.endsWith('.zst')) {
    const file = await open(path, 'r');
    try {
      const { size } = await file.stat();
      return plainRange(await readPart(file, Math.min(HEADER_BYTES, size), 0), size < HEADER_BYTES);
    } finally {
      await file.close();
    }
  }
  const parts = [];
  let bytes = 0;
  for await (const part of sessionChunks(path, size)) {
    parts.push(part.subarray(0, HEADER_BYTES - bytes));
    bytes += parts.at(-1).length;
    if (bytes >= HEADER_BYTES) break;
  }
  return plainRange(Buffer.concat(parts), bytes < HEADER_BYTES);
}

export async function recentHistory(home, accountId, salt, includePreviews = false, workspace) {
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
      return { absolute, mtime: info.mtimeMs, size: info.size, ino: info.ino };
    } catch {
      skipped++;
      return null;
    }
  });
  for (const item of statResults) if (item) files.push(item);

  files.sort((a, b) => b.mtime - a.mtime);
  const turns = new Map();
  const requests = new Map();
  const counters = new Map();
  const snapshots = [];
  const coverage = {
    discoveredFiles: files.length, scannedFiles: 0, truncatedFiles: 0, skippedFiles: skipped,
    unavailableRoots, sameAccountFiles: 0, unverifiedFiles: 0, otherAccountFiles: 0,
    malformedLines: 0, requestsWithoutIdentity: 0,
  };
  const collected = [];
  const sessionFiles = new Map();
  const verifiedThreads = workspace?.projectIndex?.threads ?? null;
  function register(absolute, mtime, head, partial, preParsedMeta) {
    const meta = preParsedMeta !== undefined ? preParsedMeta : sessionMetadata(head);
    if (isSubagentMeta(meta)) return;
    const thread = meta?.id ?? meta?.session_id;
    const reference = sessionReference(salt, thread);
    const owner = meta?.creator_account_id;
    const owned = owner
      ? Boolean(accountId && owner === accountId)
      : Boolean(accountId && thread && verifiedThreads?.has(thread));
    if (reference && owned) {
      sessionFiles.set(absolute, {
        path: absolute, head, meta, thread, cwd: meta.cwd, reference, mtime,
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
    if (cached && cached.mtime === file.mtime && cached.size === file.size && cached.ino === file.ino) {
      return cached;
    }
    const head = await readSessionHeader(file.absolute, file.size);
    const meta = sessionMetadata(head);
    const entry = { mtime: file.mtime, size: file.size, ino: file.ino, head, meta };
    headerCache?.set(file.absolute, entry);
    return entry;
  }

  const skippedInLoop = new Set();
  const count = recentFileCount(files, INITIAL_FILES, recentCutoff,
    recentCache && (file => recentCache.has(file.absolute) ? null : file.size));
  const topSlice = files.slice(0, count).map((file, fileIndex) => ({ file, fileIndex }));
  const scannedTop = await mapConcurrent(topSlice, 8, async ({ file, fileIndex }) => {
    const { absolute, mtime, size, ino } = file;
    const compressed = absolute.endsWith('.zst');
    try {
      if (fileIndex >= ALWAYS_SCAN_COUNT && mtime < recentCutoff && workspace) {
        const hdr = await cachedHeader(file);
        return { kind: 'header', absolute, mtime, head: hdr.head, meta: hdr.meta };
      }
      const { head, meta: headMeta } = await cachedHeader(file);
      const headThread = headMeta?.id ?? headMeta?.session_id;
      const headParent = parentThreadOf(headMeta);
      const verified = Boolean(accountId && verifiedThreads && (
        (headThread && verifiedThreads.has(headThread)) || (headParent && verifiedThreads.has(headParent))
      ));

      let state = recentCache?.get(absolute);
      const needsReset = !state || state.accountId !== accountId || state.includePreviews !== includePreviews
        || state.verified !== verified
        || state.ino !== ino || (!compressed && size < state.cursor)
        || (compressed && (state.mtime !== mtime || state.size !== size));

      if (needsReset) {
        state = {
          cursor: 0, skippedLines: 0, accountId, includePreviews, verified, ino, mtime: -1, size: 0, head, headMeta,
          reader: createRolloutReader(head, accountId, salt, includePreviews, verifiedThreads, headMeta),
        };
        recentCache?.set(absolute, state);
      }

      const needsRead = compressed
        ? (state.mtime !== mtime || state.size !== size)
        : (state.mtime !== mtime || state.cursor !== size);

      if (needsRead) {
        await appendSession(state, absolute, size);
        state.mtime = mtime;
        state.size = size;
      }

      const result = state.reader.result();
      const truncated = Boolean(state.skippedLines);
      return { kind: 'scanned', absolute, mtime, result, truncated, head: state.head, headMeta: state.headMeta };
    } catch {
      return { kind: 'error', absolute };
    }
  });

  for (const item of scannedTop) {
    if (item.kind === 'header') {
      if (item.head) register(item.absolute, item.mtime, item.head, true, item.meta);
    } else if (item.kind === 'scanned') {
      collected.push({ path: item.absolute, result: item.result, truncated: item.truncated, full: true });
      if (workspace && item.result.scope === 'same') register(item.absolute, item.mtime, item.head, item.truncated, item.headMeta);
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
        const hdr = await cachedHeader(file);
        return { file, hdr };
      } catch {
        return null; /* The indexed file may have moved while Codex was writing. */
      }
    });
    for (const entry of beyondHeaders) {
      if (entry) register(entry.file.absolute, entry.file.mtime, entry.hdr.head, true, entry.hdr.meta);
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
          const full = await readSelectedRollout(entry, accountId, salt, includePreviews, workspace.cache, verifiedThreads);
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
    for (const [key, turn] of result.turns) {
      const prior = turns.get(key);
      if (!prior) {
        turns.set(key, { ...turn, messages: turn.messages && new Map(turn.messages) });
        continue;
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
    for (const [key, record] of result.requests) addRequest(requests, counters, key, record);
    snapshots.push(...result.snapshots.map(row => ({ ...row, scope: result.scope })));
  }
  return refreshProjectFolders({
    coverage, turns, requests, snapshots, sessionCatalog, selectedSession,
    projects: workspace?.projectIndex?.projectList ?? null,
  }, workspace?.projectIndex?.projectRoots);
}
