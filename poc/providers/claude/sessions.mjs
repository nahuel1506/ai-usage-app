// Passive, read-only incremental JSONL session history collector for Anthropic Claude Code.
// Scans ~/.claude/projects/**/*.jsonl (or CLAUDE_CONFIG_DIR) with byte-offset tailing,
// mtime+size+ino caching, HMAC memoization, and deleted-file cache eviction.
// Strictly credential-free: never reads .credentials.json or OAuth tokens.

import { createHmac } from 'node:crypto';
import { promptMessage } from '../../shared/prompt-text.mjs';
import { createReadStream } from 'node:fs';
import { readdir, stat } from 'node:fs/promises';
import { basename, join, win32 } from 'node:path';
import { mapConcurrent } from '../../shared/async.mjs';
import { QUOTA_HISTORY_MS, recentFileCount } from '../../shared/quota-recordings.mjs';
import { projectPath, refreshProjectFolders, trackProjectRoot } from '../../shared/projects.mjs';
import { addSkill, requestedSkills, skillFromPath } from '../../shared/skill-usage.mjs';
import { claudeTimestamp, parseClaudeRateLimits } from './cli.mjs';
import { linkSubagents, subagentFiles, subagentMetaVersion, subagentToolId } from './subagents.mjs';

const INITIAL_FILES = 256;
const STAT_CONCURRENCY = 16;
const MAX_FILE_BYTES = 128 * 1024 * 1024;
const VALID_EFFORTS = new Set(['minimal', 'low', 'medium', 'high', 'xhigh', 'max']);

function reference(salt, value) {
  return createHmac('sha256', salt).update(value).digest('hex').slice(0, 16);
}

function addLabels(previous, next) {
  return [...new Set([...(previous ?? []), ...(next ?? [])].filter(Boolean))];
}

function decodeProjectDirName(dirName) {
  if (!dirName || typeof dirName !== 'string') return 'Proyecto Claude Code';
  const cleaned = dirName.replace(/^-+/, '').replace(/--+/g, '/');
  const parts = cleaned.split(/[-/\\]+/).filter(Boolean);
  return parts.at(-1) || 'Proyecto Claude Code';
}

function projectNameFromCwd(cwd, fallbackDirName) {
  const norm = projectPath(cwd);
  if (norm) {
    const seg = norm.split(/[\\/]+/).filter(Boolean).at(-1);
    if (seg) return seg;
  }
  return decodeProjectDirName(fallbackDirName);
}

// A resumed session can start inside a subdirectory of its Claude project.
// Match complete path components, never just the last folder's name.
function claudeRoot(cwd, dirName) {
  const path = projectPath(cwd);
  if (!path) return null;
  const directory = dirName.toLowerCase();
  for (let folder = cwd; ; folder = win32.dirname(folder)) {
    if (projectPath(folder)?.replace(/[^a-z0-9]/g, '-') === directory) return folder;
    if (win32.dirname(folder) === folder) break;
  }
  return cwd;
}

// Claude also writes notifications with the user role, sometimes in the same
// block as a real prompt. Only consume leading envelopes, never inline examples.
const CLAUDE_NOTICE = /^\s*<(task-notification|system-reminder|local-command-[\w-]+)(?:\s[^>]*)?>[\s\S]*?<\/\1>/i;

function promptText(content) {
  const parts = [];
  for (const item of Array.isArray(content) ? content : [content]) {
    let text = typeof item === 'string' ? item : item?.type === 'text' ? item.text : null;
    if (typeof text !== 'string') continue;
    let notice;
    while ((notice = CLAUDE_NOTICE.exec(text))) {
      text = text.slice(notice[0].length);
      if (notice[1].toLowerCase() === 'task-notification') {
        text = text.replace(/^\s*Read the output file to retrieve the result:[^\r\n]+/i, '');
      }
    }
    if (!text.trim() || /^\s*\[Request interrupted by user(?: for tool use)?\]\s*$/i.test(text)) continue;
    parts.push(text);
  }
  return parts.join('\n\n').trim();
}

// Claude's JSONL may split tool_use and tool_result across append cycles.
// Keep only the pseudonymous key and the candidate skill, never the arguments.
function trackSkillTool(state, block, toolKey, turnKey, time) {
  if (!block.id || !Number.isFinite(time)) return;
  const native = block.name === 'Skill';
  const name = native ? block.input?.skill : block.name === 'Read' ? skillFromPath(block.input?.file_path) : null;
  if (typeof name !== 'string' || !/^[\p{L}\p{N}][\p{L}\p{N}._:-]{0,79}$/u.test(name)) return;
  const requested = state.requested;
  const origin = !requested ? 'unknown' : requested.has(name.toLowerCase()) ? 'manual' : 'agent';
  state.pendingSkills.set(toolKey, { turnKey, item: { name, time, origin, evidence: native ? 'invoked' : 'read' } });
}

function confirmSkillTools(state, content, salt, writableTurn) {
  if (!state.pendingSkills.size || !Array.isArray(content)) return;
  for (const result of content) {
    if (result?.type !== 'tool_result' || !result.tool_use_id) continue;
    const key = reference(salt, 'tool/' + state.sessionId + '/' + result.tool_use_id);
    const pending = state.pendingSkills.get(key);
    if (!pending) continue;
    state.pendingSkills.delete(key);
    if (!result.is_error && result.content?.length) addSkill(writableTurn(pending.turnKey), pending.item);
  }
}

function detectEffort(record, message) {
  const explicit = (record.effort ?? record.effortLevel ?? message?.effort ?? '').toString().trim().toLowerCase();
  if (VALID_EFFORTS.has(explicit)) return explicit;
  if (Array.isArray(message?.content) && message.content.some(c => c?.type === 'thinking')) {
    return 'high';
  }
  return null;
}

function agentKey(salt, sessionId, agentId) {
  return reference(salt, `claude-agent/${sessionId}/${agentId}`);
}

function createInitialFileState({ path, dirName, sessionId, agentId }, salt) {
  return {
    sessionId: sessionId ?? basename(path, '.jsonl'),
    agentId,
    agentReference: agentId && agentKey(salt, sessionId, agentId),
    agentLinks: [],
    sessionRefId: null,
    sessionRef: null,
    dirName,
    cwd: null,
    firstTs: Infinity,
    lastTs: -Infinity,
    latestTitle: null,
    malformed: 0,
    activeTurnKey: null,
    requested: null,
    pendingSkills: new Map(),
    slashSkill: null,
    turnSeq: 0,
    cursor: 0,
    turns: new Map(),
    requests: new Map(),
    snapshots: [],
  };
}

function finalizeFileState(state, salt) {
  if (state.sessionRefId !== state.sessionId || !state.sessionRef) {
    state.sessionRefId = state.sessionId;
    state.sessionRef = reference(salt, 'claude-session/' + state.sessionId);
  }
  const root = claudeRoot(state.cwd, state.dirName);
  const projKey = projectPath(root) ?? `claude-dir/${state.dirName}`;
  const projectReference = reference(salt, 'claude-project/' + projKey);
  const projectName = projectNameFromCwd(root, state.dirName);
  const updatedAt = Number.isFinite(state.lastTs) ? new Date(state.lastTs).toISOString() : undefined;

  return {
    agentLinks: state.agentLinks,
    malformed: state.malformed,
    turns: state.turns,
    requests: state.requests,
    snapshots: state.snapshots,
    session: {
      reference: state.sessionRef,
      updatedAt,
      nativeTitle: state.latestTitle ?? undefined,
      projectReference,
      projectSource: 'claude',
      projectName,
      projectRoot: root,
      partial: false,
    },
  };
}

async function ingestClaudeSessionBytes(filePath, state, salt, includePreviews, startByte, endByte) {
  if (endByte <= startByte) return;
  const input = createReadStream(filePath, { start: startByte, end: endByte - 1 });
  let remainder = Buffer.alloc(0);
  let consumedBytes = startByte;

  // Published turns can still be in the desktop index. Copy a turn only
  // on its first edit in this append, including late tool confirmations.
  const edited = startByte ? new Set() : null;
  function writableTurn(key) {
    const turn = state.turns.get(key);
    if (!edited || edited.has(key)) return turn;
    edited.add(key);
    if (!turn) return;
    const copy = { ...turn, messages: new Map(turn.messages) };
    if (turn.tools) copy.tools = new Map(turn.tools);
    state.turns.set(key, copy);
    return copy;
  }

  const processLine = (rawLine, preParsed = undefined) => {
    let rec = preParsed;
    if (rec === undefined) {
      const line = rawLine.trim();
      if (!line) return;
      try {
        rec = JSON.parse(line);
      } catch {
        state.malformed++;
        return;
      }
    }
    if (!rec || typeof rec !== 'object') return;
    // A fork can replay its parent's transcript. Only accept messages belonging
    // to this sidechain, and never follow a replay into a different session.
    if (state.agentId && (rec.isSidechain === false || rec.sessionId && rec.sessionId !== state.sessionId
        || rec.agentId && rec.agentId !== state.agentId || !rec.agentId && !rec.isSidechain)) return;
    if (typeof rec.sessionId === 'string' && rec.sessionId.trim()) state.sessionId = rec.sessionId.trim();
    if (!state.cwd && typeof rec.cwd === 'string' && rec.cwd.trim()) state.cwd = rec.cwd.trim();

    if (state.sessionRefId !== state.sessionId || !state.sessionRef) {
      state.sessionRefId = state.sessionId;
      state.sessionRef = reference(salt, 'claude-session/' + state.sessionId);
    }
    const sessionRef = state.sessionRef;

    const hasLimits = rec.rate_limits || rec.rateLimits || rec.type === 'rate_limit_event';
    const ts = claudeTimestamp(rec.timestamp ?? rec.createdAt ?? rec.observedAt);
    if (hasLimits && ts > Date.now()) return;
    const time = Number.isFinite(ts) ? ts : (Number.isFinite(state.lastTs) ? state.lastTs : Date.now());
    if (Number.isFinite(ts)) {
      if (ts < state.firstTs) state.firstTs = ts;
      if (ts > state.lastTs) state.lastTs = ts;
    }

    if (hasLimits) {
      const parsedRate = parseClaudeRateLimits(rec, 'Claude', ts);
      if (parsedRate?.windows?.length) {
        for (const w of parsedRate.windows) {
          state.snapshots.push({ ...w, time: ts, source: 'claude-jsonl', plan: parsedRate.plan });
        }
      }
    }

    const isUser = rec.type === 'user' || rec.message?.role === 'user';
    const isAssistant = rec.type === 'assistant' || rec.message?.role === 'assistant';

    if (isUser) {
      const content = rec.message?.content ?? rec.content;
      confirmSkillTools(state, content, salt, writableTurn);
      const agentId = rec.toolUseResult?.agentId;
      if (typeof agentId === 'string' && agentId && Array.isArray(content)) {
        const results = content.filter(b => b?.type === 'tool_result' && b.tool_use_id && !b.is_error);
        if (results.length === 1) state.agentLinks.push([agentKey(salt, state.sessionId, agentId),
          reference(salt, `tool/${state.sessionId}/${results[0].tool_use_id}`)]);
      }
      // Agent instructions are never questions by the human.
      if (state.agentId) return;
      // A slash command can be a built-in. Require the matching provider-injected skill body.
      if (rec.isMeta && state.slashSkill && Number.isFinite(ts)) {
        const body = Array.isArray(content) ? content.find(item => item?.type === 'text')?.text : content;
        const directory = typeof body === 'string' && /^Base directory for this skill:[ \t]*([^\r\n]+)/i.exec(body)?.[1];
        if (directory && skillFromPath(directory.trim() + '/SKILL.md') === state.slashSkill.split(':').at(-1)) {
          addSkill(writableTurn(state.activeTurnKey), { name: state.slashSkill, time: ts, origin: 'manual', evidence: 'injected' });
          state.slashSkill = null;
        }
      }
      // Keep the current turn for subsequent assistant calls and tool results.
      if (rec.isMeta || rec.isCompactSummary) return;
      const text = promptText(content);
      if (!text || /^<local-command-|^<command-name>\/clear</i.test(text)) return;
      // A resumed chat can retain its original cwd in the first records.
      // Ignore tool working directories and older turns replayed during a resume.
      if (projectPath(rec.cwd) && Number.isFinite(ts) && ts >= (state.cwdAt ?? -Infinity)) {
        state.cwd = rec.cwd;
        state.cwdAt = ts;
      }

      const turnId = rec.uuid || `u-${++state.turnSeq}`;
      const turnKey = reference(salt, `${state.sessionId}/${turnId}`);
      state.activeTurnKey = turnKey;
      state.slashSkill = /^(?:<command-message>[^<]*<\/command-message>\s*)?<command-name>\/([^<\s]{1,80})<\/command-name>/i.exec(text)?.[1]?.toLowerCase();
      state.requested = requestedSkills(text);
      if (state.slashSkill) state.requested.add(state.slashSkill);

      let preview;
      if (includePreviews) {
        const compact = text.slice(0, 180).replace(/\s+/g, ' ').trim();
        preview = compact.length > 96 ? compact.slice(0, 96).trimEnd() + '…' : compact || undefined;
        if (preview && !state.latestTitle) state.latestTitle = preview;
      }

      const turn = writableTurn(turnKey) ?? {
        key: turnKey,
        session: sessionRef,
        scope: 'same',
        started: time,
        ended: null,
        first: time,
        last: time,
        composer: true,
        messages: new Map(),
        models: [],
        efforts: [],
      };
      turn.started = Math.min(turn.started ?? time, time);
      turn.first = Math.min(turn.first, time);
      turn.last = Math.max(turn.last, time);
      const msgKey = reference(salt, `msg/${state.sessionId}/${turnId}`);
      turn.messages.set(msgKey, promptMessage(time, preview, includePreviews ? text : undefined));
      state.turns.set(turnKey, turn);
      return;
    }

    if (isAssistant) {
      const msg = rec.message ?? rec;
      const turnKey = state.agentReference ?? state.activeTurnKey ?? reference(salt, `${state.sessionId}/orphan-${rec.uuid ?? ++state.turnSeq}`);
      state.activeTurnKey = turnKey;
      const turn = writableTurn(turnKey) ?? {
        key: turnKey,
        session: sessionRef,
        scope: 'same',
        started: time,
        ended: null,
        first: time,
        last: time,
        composer: false,
        ...(state.agentReference && { child: true, agentReference: state.agentReference }),
        messages: new Map(),
        models: [],
        efforts: [],
      };
      turn.first = Math.min(turn.first, time);
      turn.last = Math.max(turn.last, time);
      turn.ended = Math.max(turn.ended ?? time, time);
      turn.outcome = 'completed';
      if (turn.started !== null && turn.ended >= turn.started) {
        turn.durationMs = turn.ended - turn.started;
      }

      // Local status messages must not make a single-model turn ambiguous.
      const modelId = typeof msg.model === 'string' ? msg.model.trim() : '';
      const model = modelId && modelId !== '<synthetic>' ? modelId : null;
      const effort = detectEffort(rec, msg);
      turn.models = addLabels(turn.models, [model]);
      turn.efforts = addLabels(turn.efforts, [effort]);

      if (Array.isArray(msg.content)) {
        for (const block of msg.content) {
          if (block?.type === 'tool_use' && typeof block.name === 'string') {
            turn.tools ??= new Map();
            const toolKey = reference(salt, `tool/${state.sessionId}/${block.id ?? `${time}/${block.name}`}`);
            if (!turn.tools.has(toolKey)) {
              turn.tools.set(toolKey, { time, name: block.name.slice(0, 80) });
              trackSkillTool(state, block, toolKey, turnKey, ts);
            }
          }
        }
      }
      state.turns.set(turnKey, turn);

      const usage = msg.usage;
      if (usage && typeof usage === 'object') {
        const inputTokens = Number.isFinite(usage.input_tokens) ? Math.max(0, usage.input_tokens) : 0;
        const cacheRead = Number.isFinite(usage.cache_read_input_tokens) ? Math.max(0, usage.cache_read_input_tokens) : 0;
        const hour = usage.cache_creation?.ephemeral_1h_input_tokens ?? 0;
        const short = usage.cache_creation?.ephemeral_5m_input_tokens ?? 0;
        const cacheWrite = usage.cache_creation_input_tokens ?? (hour + short);
        const validWrites = [hour, short, cacheWrite].every(n => Number.isSafeInteger(n) && n >= 0) && hour + short <= cacheWrite;
        const outputTokens = Number.isFinite(usage.output_tokens) ? Math.max(0, usage.output_tokens) : 0;
        const totalTokens = inputTokens + cacheRead + (validWrites ? cacheWrite : 0) + outputTokens;

        if (totalTokens > 0) {
          const dedupId = msg.id || rec.requestId || rec.uuid || `${turnKey}/${time}`;
          const reqKey = reference(salt, `req/${state.sessionId}/${dedupId}`);
          const prev = state.requests.get(reqKey);
          if (!prev || totalTokens >= (prev.usage.total_tokens ?? 0)) {
            state.requests.set(reqKey, {
              turn: turnKey,
              time,
              scope: 'same',
              model,
              effort,
              usage: {
                input_tokens: inputTokens,
                cached_input_tokens: cacheRead,
                cache_write_input_tokens: validWrites ? cacheWrite : undefined,
                ...(validWrites && hour ? { cache_write_1h_input_tokens: hour } : {}),
                ...(!validWrites ? { incomplete_usage: true } : {}),
                output_tokens: outputTokens,
                reasoning_output_tokens: 0,
                total_tokens: totalTokens,
              },
            });
          }
        }
      }
    }
  };

  const shouldDecodeSlice = slice => {
    if (!state.cwd) return true;
    // Fast skip for non-conversation records (progress, file-history-snapshot, system)
    // while letting malformed/non-JSON fragments pass through to malformed-line counting.
    let start = 0;
    let end = slice.length;
    while (start < end && (slice[start] <= 0x20)) start++;
    while (end > start && (slice[end - 1] <= 0x20)) end--;
    if (end <= start) return false;
    if (slice[start] !== 0x7b || slice[end - 1] !== 0x7d) return true;
    return !slice.includes('"type"') || slice.includes('"user"') || slice.includes('"assistant"')
      || slice.includes('rate_limit') || slice.includes('rateLimits');
  };

  try {
    for await (const chunk of input) {
      const buf = remainder.length ? Buffer.concat([remainder, chunk]) : chunk;
      let offset = 0;
      while (offset < buf.length) {
        const nl = buf.indexOf(0x0a, offset);
        if (nl === -1) break;
        const slice = buf.subarray(offset, nl);
        if (shouldDecodeSlice(slice)) {
          processLine(slice.toString('utf8'));
        }
        consumedBytes += (nl - offset) + 1;
        offset = nl + 1;
      }
      remainder = offset < buf.length ? Buffer.from(buf.subarray(offset)) : Buffer.alloc(0);
    }
    // Only process a trailing non-newline-terminated line if valid JSON (avoids partial write corruption)
    if (remainder.length > 0) {
      const tail = remainder.toString('utf8').trim();
      if (tail.startsWith('{') && tail.endsWith('}')) {
        try {
          const parsedTail = JSON.parse(tail);
          processLine(tail, parsedTail);
          consumedBytes += remainder.length;
        } catch {
          /* Leave cursor before incomplete trailing line so next tick retries cleanly */
        }
      }
    }
    state.cursor = consumedBytes;
  } finally {
    input.destroy();
  }
}

async function discoverClaudeJsonlFiles(projectsDir) {
  let quotaGapUnknown = false;
  let dirs;
  try {
    dirs = await readdir(projectsDir, { withFileTypes: true });
  } catch (error) {
    return { files: [], quotaGapUnknown: error.code !== 'ENOENT' };
  }

  const subDirs = dirs.filter(d => d.isDirectory());
  const sessionDirs = [];
  const perDir = await mapConcurrent(subDirs, 8, async dirEntry => {
    const subPath = join(projectsDir, dirEntry.name);
    try {
      const entries = await readdir(subPath, { withFileTypes: true });
      for (const entry of entries) {
        if (entry.isDirectory()) sessionDirs.push({ path: join(subPath, entry.name),
          sessionId: entry.name, dirName: dirEntry.name });
      }
      return entries
        .filter(e => e.isFile() && e.name.endsWith('.jsonl'))
        .map(e => ({ path: join(subPath, e.name), dirName: dirEntry.name }));
    } catch {
      quotaGapUnknown = true;
      return [];
    }
  });
  const candidates = perDir.flat();
  const nested = await mapConcurrent(sessionDirs, STAT_CONCURRENCY, async dir => {
    try { return await subagentFiles(dir); }
    catch { quotaGapUnknown = true; return []; }
  });
  for (const entries of nested) candidates.push(...entries);

  const stats = await mapConcurrent(candidates, STAT_CONCURRENCY, async item => {
    try {
      const info = await stat(item.path);
      if (info.size === 0) return null;
      return {
        ...item,
        metaVersion: await subagentMetaVersion(item.metaPath),
        mtime: info.mtimeMs,
        size: info.size,
        ino: info.ino,
      };
    } catch {
      quotaGapUnknown = true;
      return null;
    }
  });

  return { files: stats.filter(Boolean).sort((a, b) => b.mtime - a.mtime), quotaGapUnknown };
}

export async function recentClaudeHistory(claudeHome, salt, includePreviews = false, workspace = null) {
  const projectsDir = join(claudeHome, 'projects');
  const { files: discovered, quotaGapUnknown } = await discoverClaudeJsonlFiles(projectsDir);
  const cache = workspace?.fileCache ?? new Map();
  const count = recentFileCount(discovered, INITIAL_FILES, Date.now() - QUOTA_HISTORY_MS,
    workspace?.fileCache && (f => cache.has(f.path) || f.size > MAX_FILE_BYTES ? null : f.size), workspace?.allRecent);
  const toScan = discovered.slice(0, count);
  let quotaGapThrough = discovered[count]?.mtime ?? null;
  const mergedKey = workspace
    ? `${discovered.length}|${includePreviews ? 1 : 0}|${quotaGapUnknown}|${quotaGapThrough}|`
      + toScan.map(f => `${f.path}:${f.mtime}:${f.size}:${f.ino}:${f.metaVersion}`).join('\n')
    : null;
  if (workspace?.mergedCache && workspace.mergedCache.key === mergedKey && workspace.mergedCache.salt === salt) {
    const cachedResult = workspace.mergedCache.result;
    const selected = workspace.selected;
    const selectedSession = cachedResult.sessionCatalog.some(s => s.reference === selected)
      ? selected
      : cachedResult.sessionCatalog[0]?.reference ?? null;
    return refreshProjectFolders({ ...cachedResult, selectedSession }, workspace.mergedCache.projectRoots);
  }

  const activePaths = new Set(toScan.map(f => f.path));
  for (const key of cache.keys()) {
    if (!activePaths.has(key)) cache.delete(key);
  }

  const parsedEntries = await mapConcurrent(toScan, 8, async file => {
    if (file.size > MAX_FILE_BYTES) return null;
    const cached = cache.get(file.path);
    if (cached && cached.mtimeMs === file.mtime && cached.size === file.size && cached.metaVersion === file.metaVersion &&
        cached.ino === file.ino && cached.includePreviews === includePreviews && cached.salt === salt) {
      return cached.parsed;
    }
    try {
      // Incremental append fast path: reuse state & only read bytes appended after previous cursor
      const canAppend = cached && cached.state && cached.ino === file.ino &&
        cached.includePreviews === includePreviews && cached.salt === salt &&
        file.size > cached.size && file.size >= cached.state.cursor;
      const state = canAppend ? cached.state : createInitialFileState(file, salt);
      const startByte = canAppend ? state.cursor : 0;
      await ingestClaudeSessionBytes(file.path, state, salt, includePreviews, startByte, file.size);
      const parsed = finalizeFileState(state, salt);
      const toolId = await subagentToolId(file);
      if (toolId) parsed.agentLinks = [...state.agentLinks, [state.agentReference,
        reference(salt, `tool/${state.sessionId}/${toolId}`)]];
      parsed.session.partial = state.cursor < file.size || state.malformed > 0;
      cache.set(file.path, {
        mtimeMs: file.mtime,
        metaVersion: file.metaVersion,
        size: file.size,
        ino: file.ino,
        includePreviews,
        salt,
        state,
        parsed,
      });
      return parsed;
    } catch {
      cache.delete(file.path);
      return null;
    }
  });

  const turns = new Map();
  const requests = new Map();
  const snapshots = [];
  const agentLinks = [];
  const sessionsMap = new Map();
  const projectsMap = new Map();
  let malformedLines = 0;
  let scannedFiles = 0;

  for (const [index, parsed] of parsedEntries.entries()) {
    if (!parsed || parsed.session.partial)
      quotaGapThrough = Math.max(quotaGapThrough ?? 0, toScan[index].mtime);
    if (!parsed) continue;
    scannedFiles++;
    malformedLines += parsed.malformed;
    for (const [k, t] of parsed.turns) turns.set(k, t);
    for (const [k, r] of parsed.requests) {
      const prior = requests.get(k);
      if (!prior || r.usage.total_tokens > prior.usage.total_tokens) requests.set(k, r);
    }
    for (const s of parsed.snapshots) snapshots.push(s);
    for (const link of parsed.agentLinks) agentLinks.push(link);
    if (toScan[index].agentId) continue;

    const session = parsed.session;
    const prev = sessionsMap.get(session.reference);
    if (!prev || (session.updatedAt ?? '') > (prev.updatedAt ?? '')) {
      sessionsMap.set(session.reference, session);
    }
  }

  linkSubagents(turns, agentLinks);
  const projectRoots = new Map();
  const sessionCatalog = [...sessionsMap.values()]
    .sort((a, b) => (b.updatedAt ?? '').localeCompare(a.updatedAt ?? ''))
    .map(({ projectName, projectRoot, ...session }) => {
      if (projectRoot) trackProjectRoot(projectRoots, session.projectReference, projectRoot);
      if (!projectsMap.has(session.projectReference)) {
        projectsMap.set(session.projectReference, { reference: session.projectReference, name: projectName });
      }
      return session;
    });
  const selected = workspace?.selected;
  const selectedSession = workspace && sessionCatalog.some(s => s.reference === selected)
    ? selected
    : sessionCatalog[0]?.reference ?? null;
  const projects = [...projectsMap.values()]
    .sort((a, b) => a.name.localeCompare(b.name, 'es'));

  const result = {
    coverage: {
      discoveredFiles: discovered.length,
      scannedFiles,
      quotaGapThrough,
      quotaGapUnknown,
      malformedLines,
    },
    turns,
    requests,
    snapshots,
    sessionCatalog,
    selectedSession,
    projects,
  };
  if (workspace && mergedKey !== null && scannedFiles === count) {
    workspace.mergedCache = { key: mergedKey, salt, result, projectRoots };
  }
  return refreshProjectFolders(result, projectRoots);
}
