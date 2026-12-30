// Passive, read-only SQLite history collector for Google Antigravity local conversations.
// Reads ~/.gemini/antigravity/conversations/*.db with mtime+size+WAL caching.

import { createHmac } from 'node:crypto';
import { promptMessage } from '../../shared/prompt-text.mjs';
import { readModelTranscript, transcriptUnchanged } from './transcript.mjs';
import { readdir, stat } from 'node:fs/promises';
import { basename, join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import {
  continuationLink,
  isKnownModelEnum,
  modelLabelFromEnum,
  parseGenerationModel,
  parseStepMetadata,
  parseSubagentId,
  parseTrajectoryMeta,
  parseUserText,
  splitModelAndEffort,
  workspaceDisplayName,
} from './proto.mjs';
import { mapConcurrent } from '../../shared/async.mjs';
import { resolveAntigravityHome } from '../../shared/config.mjs';
import { projectPath, refreshProjectFolders, trackProjectRoot } from '../../shared/projects.mjs';
import { addSkill, requestedSkills } from '../../shared/skill-usage.mjs';
import { antigravityRequestPool } from '../../shared/quota-pool.mjs';
import { QUOTA_HISTORY_MS, recentFileCount } from '../../shared/quota-recordings.mjs';

const INITIAL_DBS = 256;
const EMPTY_CATALOG = new Map();
const STAT_CONCURRENCY = 16;
const STEP_USER_INPUT = 14;
const STEP_PLANNER_RESPONSE = 15;
const STEP_SUMMARY_CALL = 23;
const STEP_NOTIFICATION = 101;
const STEP_TOOL = 132;

function reference(salt, value) {
  return createHmac('sha256', salt).update(value).digest('hex').slice(0, 16);
}

function attachContinuations(turns, parents, cascade, salt) {
  const get = id => turns.get(reference(salt, `${cascade}/${id}`));
  for (const [child, parent] of parents) {
    const turn = get(child);
    if (!turn || turn.composer) continue;
    const seen = new Set([child]);
    let id = parent;
    while (id && !seen.has(id) && !get(id)?.composer) {
      seen.add(id);
      id = parents.get(id);
    }
    const root = id && get(id);
    if (!root?.composer || !(root.started <= turn.started)) continue;
    root.family ??= reference(salt, `ag-root/${cascade}/${id}`);
    turn.family = root.family;
    turn.continuation = true;
  }
}

function defaultAntigravityHome() {
  return resolveAntigravityHome();
}

function catalogTime(value) {
  if (typeof value !== 'string') return null;
  const time = Date.parse(value.replace(' ', 'T'));
  return Number.isFinite(time) ? new Date(time).toISOString() : null;
}

function workspaceKey(uri) {
  if (typeof uri !== 'string' || !uri.trim()) return null;
  try {
    const url = new URL(uri.trim());
    if (url.protocol === 'file:') {
      const path = decodeURIComponent(url.pathname);
      if (url.hostname) return projectPath(`//${url.hostname}${path}`);
      if (/^\/[a-z]:\//i.test(path)) return projectPath(path.slice(1));
      return path.replace(/\/+$/, '') || '/';
    }
  } catch { /* A workspace can also be stored as a path. */ }
  return projectPath(uri.trim()) ?? uri.trim().replace(/\/+$/, '');
}

async function readConversationCatalogCached(home, salt, includePreviews, workspace) {
  const dbPath = join(home, 'conversation_summaries.db');
  let fp = null;
  try {
    fp = await dbFingerprint(dbPath);
  } catch {
    return EMPTY_CATALOG;
  }
  const cached = workspace?.catalogCache;
  if (cached && cached.mainMtime === fp.mainMtime && cached.size === fp.size && cached.ino === fp.ino &&
      cached.walMtime === fp.walMtime && cached.walSize === fp.walSize &&
      cached.includePreviews === includePreviews && cached.salt === salt) {
    return cached.catalog;
  }
  const catalog = readConversationCatalog(home, salt, includePreviews);
  if (workspace) workspace.catalogCache = { ...fp, includePreviews, salt, catalog };
  return catalog;
}

function readConversationCatalog(home, salt, includePreviews) {
  const catalog = new Map();
  let db;
  try {
    db = new DatabaseSync(join(home, 'conversation_summaries.db'), { readOnly: true });
    const cols = new Set(db.prepare('PRAGMA table_info(conversation_summaries)').all().map(c => c.name));
    const title = includePreviews ? 'title' : 'NULL AS title';
    const parentCol = cols.has('parent_conversation_id') ? 'parent_conversation_id' : 'NULL AS parent_conversation_id';
    const depthCol = cols.has('nesting_depth') ? 'nesting_depth' : '0 AS nesting_depth';
    for (const row of db.prepare(`SELECT conversation_id, project_id, workspace_uris,
      last_modified_time, last_user_input_time, ${title}, ${parentCol}, ${depthCol} FROM conversation_summaries`).iterate()) {
      if (!row.conversation_id) continue;
      let workspaceUris = [];
      let detached = false;
      try {
        const uris = JSON.parse(row.workspace_uris);
        detached = !row.project_id && Array.isArray(uris) && uris.length === 0;
        if (Array.isArray(uris)) workspaceUris = uris.filter(uri => typeof uri === 'string' && uri.trim());
      } catch { /* Use the conversation's workspace when available. */ }
      const parentRawId = typeof row.parent_conversation_id === 'string' && row.parent_conversation_id.trim()
        ? row.parent_conversation_id.trim() : null;
      const nestingDepth = Number.isSafeInteger(row.nesting_depth) && row.nesting_depth > 0 ? row.nesting_depth : 0;
      catalog.set(reference(salt, 'ag-session/' + row.conversation_id), {
        rawId: row.conversation_id,
        parentRawId,
        isSubagent: Boolean(parentRawId) || nestingDepth > 0,
        projectReference: row.project_id ? reference(salt, 'ag-native-project/' + row.project_id) : null,
        detached,
        workspaceUri: workspaceUris[0],
        workspaceUris,
        updatedAt: catalogTime(row.last_modified_time) ?? catalogTime(row.last_user_input_time),
        title: typeof row.title === 'string' ? row.title.trim().slice(0, 120) || undefined : undefined,
      });
    }
  } catch { /* Older installations can be read directly from their conversation databases. */ }
  finally { db?.close(); }
  return catalog;
}

async function dbFingerprint(dbPath) {
  const main = await stat(dbPath);
  let walMtime = 0;
  let walSize = 0;
  try {
    const wal = await stat(dbPath + '-wal');
    walMtime = wal.mtimeMs;
    walSize = wal.size;
  } catch { /* No active WAL file. */ }
  return {
    path: dbPath,
    mtime: Math.max(main.mtimeMs, walMtime),
    mainMtime: main.mtimeMs,
    size: main.size,
    ino: main.ino,
    walMtime,
    walSize,
  };
}

function attachRequestModels(turns, steps, labels) {
  // Cross-step inference requires consistent transcript labels. A verified
  // generation belongs to its own message, even if another code matches.
  const byCode = new Map();
  if (labels) {
    for (const { index, code, generationModel } of steps) {
      const name = labels.get(index);
      if (generationModel && generationModel !== name) {
        byCode.set(code, null);
        continue;
      }
      if (!name || !code || isKnownModelEnum(code)) continue;
      byCode.set(code, byCode.has(code) && byCode.get(code) !== name ? null : name);
    }
  }
  for (const { index, code, request, generationModel } of steps) {
    const label = isKnownModelEnum(code) ? modelLabelFromEnum(code)
      : generationModel ?? labels?.get(index) ?? byCode.get(code) ?? modelLabelFromEnum(code);
    const { model, effort } = splitModelAndEffort(label);
    request.model = model;
    request.effort = effort;
    const turn = turns.get(request.turn);
    if (model && !turn.models.includes(model)) turn.models.push(model);
    if (effort && !turn.efforts.includes(effort)) turn.efforts.push(effort);
  }
}

export function readConversationDb(dbPath, salt, includePreviews = false, home = null, previousTranscript = null) {
  const db = new DatabaseSync(dbPath, { readOnly: true });
  try {
    const fallbackId = basename(dbPath, '.db');
    let meta = {};
    try {
      const row = db.prepare('SELECT data FROM trajectory_metadata_blob LIMIT 1').get();
      if (row?.data) meta = parseTrajectoryMeta(row.data);
    } catch { /* Table may be absent in older/partial DBs. */ }

    let cascadeId = meta.cascadeId || fallbackId;
    let trajectoryId;
    try {
      const tmeta = db.prepare('SELECT * FROM trajectory_meta LIMIT 1').get();
      if (tmeta?.cascade_id) cascadeId = tmeta.cascade_id;
      trajectoryId = tmeta?.trajectory_id;
    } catch { /* Optional table. */ }

    const parentRawId = meta.parentConversationId && meta.parentConversationId !== cascadeId
      ? meta.parentConversationId
      : (meta.cascadeId && meta.cascadeId !== cascadeId && meta.nestingDepth > 0 ? meta.cascadeId : null);
    const isSubagent = Boolean(parentRawId) || (meta.nestingDepth ?? 0) > 0;

    const sessionRef = reference(salt, 'ag-session/' + cascadeId);
    const projectKey = workspaceKey(meta.workspaceUri);
    const projectRef = projectKey ? reference(salt, 'ag-project/' + projectKey) : '';
    const projectName = meta.workspaceName || 'Proyecto local';

    const turns = new Map();
    const turnRawIds = new Map();
    const requests = new Map();
    const modelSteps = [];
    let generationQuery;
    function linkedModel(index, parsed) {
      const link = parsed.generation;
      if (!link || link.step !== index || link.cascade !== cascadeId) return null;
      // Only read generation blobs on demand for unfamiliar model codes.
      if (generationQuery === undefined) {
        try {
          generationQuery = db.prepare(`SELECT g.data FROM gen_metadata g
            JOIN trajectory_meta t ON t.trajectory_id = ? AND t.cascade_id = ?
            WHERE g.idx = ?`);
        } catch { generationQuery = null; } // Older DBs may have no generation table.
      }
      const row = generationQuery?.get(link.trajectory, cascadeId, link.index);
      return row?.data ? parseGenerationModel(row.data, parsed) : null;
    }
    const subagentLinks = new Map();
    const continuations = new Map();
    let toolQuery;
    const toolAt = index => {
      toolQuery ??= db.prepare('SELECT metadata FROM steps WHERE idx = ? AND step_type = ?');
      return toolQuery.get(index, STEP_TOOL)?.metadata;
    };
    const requestedByTurn = new Map();
    let malformed = 0;
    let firstTs = meta.startedAtMs ?? Infinity;
    let lastTs = meta.startedAtMs ?? -Infinity;
    let lastUserTurnKey = null;
    let latestTitle = null;

    // User input is inspected transiently for explicit invocations even when
    // previews are off. Field 4 already identifies file reads. Avoid loading
    // their potentially large file contents or treating embedded UUIDs as links.
    const fileRead = "instr(metadata, 'read_file') > 0";
    const link = "(instr(metadata, 'invoke_subagent') > 0 OR length(step_payload) <= 64)";
    const linkPayload = isSubagent ? '' : `OR (step_type = ${STEP_TOOL} AND ${link})`;
    const sql = `SELECT idx, step_type, status, metadata,
      CASE WHEN step_type = ${STEP_USER_INPUT} ${linkPayload} THEN step_payload END AS payload
      FROM steps WHERE step_type IN (${STEP_USER_INPUT}, ${STEP_PLANNER_RESPONSE}, ${STEP_SUMMARY_CALL}, ${STEP_NOTIFICATION})
      OR (step_type = ${STEP_TOOL} AND (${fileRead} ${isSubagent ? '' : 'OR ' + link})) ORDER BY idx ASC`;

    let rows = [];
    try {
      rows = db.prepare(sql).all();
    } catch {
      return null;
    }

    for (const row of rows) {
      if (!row.metadata) continue;
      if (row.step_type === STEP_NOTIFICATION) {
        if (!isSubagent && trajectoryId) {
          const link = continuationLink(row.metadata, row.idx, cascadeId, trajectoryId, toolAt);
          if (link && !turns.has(reference(salt, `${cascadeId}/${link.child}`))) {
            const conflict = continuations.has(link.child) && continuations.get(link.child) !== link.parent;
            continuations.set(link.child, conflict ? null : link.parent);
          }
        }
        continue;
      }
      if (row.step_type === STEP_TOOL) {
        const metaParsed = parseStepMetadata(row.metadata, row.status === 3);
        const parentTurnId = metaParsed?.turnId;
        if (!parentTurnId) continue;
        if (metaParsed.skill) {
          const key = reference(salt, `${cascadeId}/${parentTurnId}`);
          const turn = turns.get(key);
          const requested = requestedByTurn.get(key);
          const time = metaParsed.createdAtMs ?? metaParsed.completedAtMs;
          if (turn && Number.isFinite(time)) {
            const origin = isSubagent ? 'agent' : !requested ? 'unknown' : requested.has(metaParsed.skill) ? 'manual' : 'agent';
            addSkill(turn, { name: metaParsed.skill, time, origin, evidence: 'read', pool: antigravityRequestPool(metaParsed) });
          }
          continue;
        }
        const childId = parseSubagentId(row.metadata, row.payload);
        if (childId && childId !== cascadeId.toLowerCase() && !subagentLinks.has(childId)) {
          subagentLinks.set(childId, parentTurnId);
        }
        continue;
      }
      const parsed = parseStepMetadata(row.metadata);
      if (!parsed) {
        malformed++;
        continue;
      }

      const stepTime = parsed.createdAtMs ?? parsed.completedAtMs;
      if (Number.isFinite(stepTime)) {
        if (stepTime < firstTs) firstTs = stepTime;
        if (stepTime > lastTs) lastTs = stepTime;
      }
      if (Number.isFinite(parsed.completedAtMs) && parsed.completedAtMs > lastTs) {
        lastTs = parsed.completedAtMs;
      }

      if (row.step_type === STEP_USER_INPUT) {
        const rawTurnId = parsed.turnId || `user-${row.idx}`;
        const turnKey = reference(salt, `${cascadeId}/${rawTurnId}`);
        const sentAt = stepTime ?? meta.startedAtMs ?? (Number.isFinite(lastTs) ? lastTs : 0);
        const input = row.payload ? parseUserText(row.payload) : undefined;
        if (input && !isSubagent) {
          const requested = requestedByTurn.get(turnKey) ?? new Set();
          for (const name of requestedSkills(input)) requested.add(name);
          requestedByTurn.set(turnKey, requested);
        }
        const fullText = includePreviews ? input : undefined;
        const preview = fullText
          ? (() => {
            const norm = fullText.slice(0, 240).replace(/\s+/g, ' ').trim();
            return norm.length > 96 ? norm.slice(0, 96).trimEnd() + '…' : norm;
          })()
          : undefined;
        if (preview) latestTitle = preview;

        const turn = turns.get(turnKey) ?? {
          key: turnKey,
          session: sessionRef,
          scope: 'same',
          started: sentAt,
          ended: null,
          first: Infinity,
          last: -Infinity,
          composer: true,
          messages: new Map(),
          models: [],
          efforts: [],
        };
        turn.started = Math.min(turn.started ?? Infinity, sentAt);
        turn.composer = true;
        turn.messages ??= new Map();
        const msgKey = reference(salt, `ag-msg/${cascadeId}/${row.idx}`);
        turn.messages.set(msgKey, promptMessage(sentAt, preview, fullText));
        turns.set(turnKey, turn);
        turnRawIds.set(turnKey, rawTurnId);
        lastUserTurnKey = turnKey;
        continue;
      }

      // PLANNER_RESPONSE (15) or SUMMARY_CALL (23)
      if (!parsed.usage) continue;
      const rawTurnId = parsed.turnId;
      const turnKey = rawTurnId
        ? reference(salt, `${cascadeId}/${rawTurnId}`)
        : lastUserTurnKey ?? reference(salt, `${cascadeId}/orphan-${row.idx}`);

      const reqTime = parsed.completedAtMs ?? parsed.createdAtMs ?? lastTs;
      if (!Number.isFinite(reqTime)) continue;

      const turn = turns.get(turnKey) ?? {
        key: turnKey,
        session: sessionRef,
        scope: 'same',
        started: parsed.createdAtMs ?? reqTime,
        ended: null,
        first: Infinity,
        last: -Infinity,
        composer: false,
        messages: new Map(),
        models: [],
        efforts: [],
      };

      const startStamp = parsed.createdAtMs ?? reqTime;
      turn.first = Math.min(turn.first, startStamp);
      turn.last = Math.max(turn.last, reqTime);
      if (parsed.completedAtMs !== null && (turn.ended === null || parsed.completedAtMs >= turn.ended)) {
        turn.ended = parsed.completedAtMs;
        turn.outcome = row.status === 3 ? 'completed' : 'ended';
        if (turn.started !== null && turn.ended >= turn.started) {
          turn.durationMs = turn.ended - turn.started;
        }
      }
      turns.set(turnKey, turn);
      if (rawTurnId && !turnRawIds.has(turnKey)) turnRawIds.set(turnKey, rawTurnId);

      const reqId = reference(salt, `${cascadeId}/${parsed.usage.messageId || 'step-' + row.idx}`);
      if (!requests.has(reqId)) {
        const request = { turn: turnKey, time: reqTime, usage: parsed.usage.counts, scope: 'same' };
        requests.set(reqId, request);
        const generationModel = row.step_type === STEP_PLANNER_RESPONSE ? linkedModel(row.idx, parsed) : null;
        modelSteps.push({ index: row.idx, code: parsed.usage.modelEnum ?? parsed.modelEnum, request, generationModel });
      }
    }

    const transcript = modelSteps.some(step => !step.generationModel && !isKnownModelEnum(step.code))
      ? readModelTranscript(home, cascadeId, previousTranscript) : null;
    attachRequestModels(turns, modelSteps, transcript?.labels);
    attachContinuations(turns, continuations, cascadeId, salt);

    return {
      rawId: cascadeId,
      transcript,
      parentRawId,
      isSubagent,
      firstTs,
      lastTs,
      subagentLinks,
      turnRawIds,
      session: {
        reference: sessionRef,
        startedAt: Number.isFinite(firstTs) ? new Date(firstTs).toISOString() : null,
        updatedAt: Number.isFinite(lastTs) ? new Date(lastTs).toISOString() : null,
        partial: false,
        nativeTitle: latestTitle || undefined,
        projectReference: projectRef,
        projectSource: projectRef ? 'antigravity' : undefined,
      },
      project: projectRef ? { reference: projectRef, name: projectName } : null,
      workspaceUri: meta.workspaceUri,
      turns,
      requests,
      malformed,
    };
  } finally {
    db.close();
  }
}

export async function recentAntigravityHistory(home = defaultAntigravityHome(), salt, includePreviews = false, workspace) {
  const selected = workspace?.selected;
  const convDir = join(home, 'conversations');
  const files = [];
  let unavailableRoots = 0;
  let skipped = 0;

  try {
    const entries = await readdir(convDir, { withFileTypes: true });
    const dbPaths = entries.filter(e => e.isFile() && e.name.endsWith('.db')).map(e => join(convDir, e.name));
    const fpResults = await mapConcurrent(dbPaths, STAT_CONCURRENCY, async fullPath => {
      try {
        return await dbFingerprint(fullPath);
      } catch {
        skipped++;
        return null;
      }
    });
    for (const fp of fpResults) if (fp) files.push(fp);
  } catch {
    unavailableRoots++;
  }

  files.sort((a, b) => b.mtime - a.mtime);
  const catalog = await readConversationCatalogCached(home, salt, includePreviews, workspace);
  const cache = workspace?.dbCache;
  const count = recentFileCount(files, INITIAL_DBS, Date.now() - QUOTA_HISTORY_MS,
    cache && (file => cache.has(file.path) ? null : file.size + file.walSize), workspace?.allRecent);
  const topFiles = files.slice(0, count);
  const wanted = selected ?? [...catalog].sort((a, b) => (b[1].updatedAt ?? '').localeCompare(a[1].updatedAt ?? ''))[0]?.[0];
  const selectedFile = wanted && files.slice(count).find(file =>
    reference(salt, 'ag-session/' + basename(file.path, '.db')) === wanted);
  if (selectedFile) topFiles.push(selectedFile);

  const mergedKey = workspace
    ? `${files.length}|${skipped}|${unavailableRoots}|${includePreviews ? 1 : 0}|`
      + topFiles.map(f => `${f.path}:${f.mainMtime}:${f.size}:${f.ino}:${f.walMtime}:${f.walSize}`).join('\n')
    : null;
  if (workspace?.mergedCache && workspace.mergedCache.key === mergedKey
      && workspace.mergedCache.catalog === catalog && workspace.mergedCache.salt === salt
      && workspace.mergedCache.transcripts.every(transcriptUnchanged)) {
    const cachedResult = workspace.mergedCache.result;
    const selectedSession = cachedResult.sessionCatalog.some(s => s.reference === selected)
      ? selected
      : cachedResult.sessionCatalog[0]?.reference ?? null;
    return refreshProjectFolders({ ...cachedResult, selectedSession }, workspace.mergedCache.projectRoots);
  }

  if (cache) {
    const known = new Set(topFiles.map(f => f.path));
    for (const key of cache.keys()) if (!known.has(key)) cache.delete(key);
  }

  const coverage = {
    discoveredFiles: files.length,
    scannedFiles: 0,
    truncatedFiles: 0,
    skippedFiles: skipped,
    unavailableRoots,
    sameAccountFiles: 0,
    localProfileFiles: 0,
    unverifiedFiles: 0,
    otherAccountFiles: 0,
    malformedLines: 0,
    requestsWithoutIdentity: 0,
  };

  const turns = new Map();
  const requests = new Map();
  const sessions = new Map();
  const parsedEntries = [];
  const parsedByRawId = new Map();

  for (const file of topFiles) {
    let parsed = null;
    const cached = cache?.get(file.path);
    if (cached && cached.mainMtime === file.mainMtime && cached.size === file.size
        && cached.ino === file.ino && cached.walMtime === file.walMtime && cached.walSize === file.walSize
        && cached.includePreviews === includePreviews && cached.salt === salt
        && transcriptUnchanged(cached.parsed.transcript)) {
      parsed = cached.parsed;
    } else {
      try {
        parsed = readConversationDb(file.path, salt, includePreviews, home, cached?.parsed.transcript);
        if (parsed) {
          cache?.set(file.path, { ...file, includePreviews, salt, parsed });
        }
      } catch {
        coverage.skippedFiles++;
        continue;
      }
    }

    if (!parsed) {
      coverage.skippedFiles++;
      continue;
    }

    coverage.scannedFiles++;
    coverage.localProfileFiles++;
    coverage.malformedLines += parsed.malformed;
    parsedEntries.push({ file, parsed });
    if (parsed.rawId) parsedByRawId.set(parsed.rawId.toLowerCase(), parsed);
  }
  const completePaths = new Set(parsedEntries.filter(({ parsed }) => !parsed.malformed).map(({ file }) => file.path));
  coverage.quotaGapUnknown = skipped > 0 || unavailableRoots > 0;
  coverage.quotaGapThrough = files.find(file => !completePaths.has(file.path))?.mtime ?? null;

  // Build parent map across both DB metadata and conversation_summaries catalog
  const parentByRawId = new Map();
  const isSubagentRawId = new Set();
  for (const entry of catalog.values()) {
    if (!entry.rawId) continue;
    const idLower = entry.rawId.toLowerCase();
    if (entry.parentRawId) parentByRawId.set(idLower, entry.parentRawId.toLowerCase());
    if (entry.isSubagent) isSubagentRawId.add(idLower);
  }
  for (const { parsed } of parsedEntries) {
    if (!parsed.rawId) continue;
    const idLower = parsed.rawId.toLowerCase();
    if (parsed.parentRawId) parentByRawId.set(idLower, parsed.parentRawId.toLowerCase());
    if (parsed.isSubagent) isSubagentRawId.add(idLower);
  }

  function resolveRootRawId(rawId) {
    let cur = rawId.toLowerCase();
    const visited = new Set([cur]);
    while (parentByRawId.has(cur)) {
      const next = parentByRawId.get(cur);
      if (!next || visited.has(next)) break;
      visited.add(next);
      cur = next;
    }
    return cur;
  }

  const cloneTurn = (turn, overrides = null) => ({
    ...turn,
    messages: turn.messages ? new Map(turn.messages) : new Map(),
    models: [...(turn.models ?? [])],
    efforts: [...(turn.efforts ?? [])],
    ...(overrides ?? {}),
  });

  // Pass 1: Add all top-level (non-subagent) conversations and index their turns
  const parentUserTurns = new Map();
  for (const { file, parsed } of parsedEntries) {
    const idLower = parsed.rawId?.toLowerCase() ?? '';
    if (isSubagentRawId.has(idLower)) continue;

    sessions.set(parsed.session.reference, {
      ...parsed.session,
      startedAt: parsed.session.startedAt ?? new Date(file.mtime).toISOString(),
      updatedAt: parsed.session.updatedAt ?? new Date(file.mtime).toISOString(),
      workspaceUri: parsed.workspaceUri,
      projectName: parsed.project?.name,
    });

    const userTurns = [];
    for (const [key, turn] of parsed.turns) {
      const cloned = cloneTurn(turn);
      turns.set(key, cloned);
      if (cloned.composer) {
        const rawTurnId = parsed.turnRawIds?.get(key);
        if (rawTurnId) {
          userTurns.push({
            key,
            rawTurnId,
            start: cloned.started ?? cloned.first,
            end: cloned.ended ?? cloned.last,
          });
        }
      }
    }
    userTurns.sort((a, b) => a.start - b.start);
    if (idLower) parentUserTurns.set(idLower, userTurns);

    for (const [key, req] of parsed.requests) {
      if (!requests.has(key)) requests.set(key, req);
    }
  }

  // Pass 2: Fold every subagent DB into its root parent chat and exact parent turn
  for (const { parsed } of parsedEntries) {
    const idLower = parsed.rawId?.toLowerCase() ?? '';
    if (!isSubagentRawId.has(idLower)) continue;

    const rootLower = resolveRootRawId(idLower);
    const parentParsed = parsedByRawId.get(rootLower);
    const rootRawId = parentParsed?.rawId ?? rootLower;
    const rootSessionRef = reference(salt, 'ag-session/' + rootRawId);

    // Find exact parent turn_id via step_type=132 link (checking direct and root parent)
    let parentTurnRawId = parentParsed?.subagentLinks?.get(idLower) ?? null;
    if (!parentTurnRawId) {
      let cur = idLower;
      const seen = new Set([cur]);
      while (!parentTurnRawId && parentByRawId.has(cur)) {
        const pId = parentByRawId.get(cur);
        if (!pId || seen.has(pId)) break;
        seen.add(pId);
        parentTurnRawId = parsedByRawId.get(pId)?.subagentLinks?.get(cur) ?? null;
        cur = pId;
      }
    }

    // Without a launch record, only one enclosing turn is a usable candidate.
    // The most recent earlier prompt can be hours or days away.
    if (!parentTurnRawId && Number.isFinite(parsed.firstTs)) {
      const candidates = parentUserTurns.get(rootLower) ?? [];
      const enclosing = candidates.filter(t => t.start - 5000 <= parsed.firstTs && t.end + 5000 >= parsed.firstTs);
      if (enclosing.length === 1) parentTurnRawId = enclosing[0].rawTurnId;
    }

    let familyKey = parentTurnRawId ? reference(salt, `ag-root/${rootRawId}/${parentTurnRawId}`) : null;
    if (familyKey && parentTurnRawId) {
      const parentTurnKey = reference(salt, `${rootRawId}/${parentTurnRawId}`);
      const parentTurn = turns.get(parentTurnKey);
      if (parentTurn) {
        parentTurn.family ??= familyKey;
        familyKey = parentTurn.family;
      }
    }

    for (const [key, turn] of parsed.turns) {
      turns.set(key, cloneTurn(turn, {
        session: rootSessionRef,
        child: true,
        agentReference: reference(salt, "ag-agent/" + idLower),
        composer: false,
        messages: new Map(),
        ended: turn.ended ?? (Number.isFinite(turn.last) ? turn.last : null),
        ...(familyKey ? { family: familyKey } : {}),
      }));
    }
    for (const [key, req] of parsed.requests) {
      if (!requests.has(key)) requests.set(key, req);
    }

    // Keep parent session updatedAt fresh if subagent ran later
    const parentSess = sessions.get(rootSessionRef);
    if (parentSess && parsed.session.updatedAt && (!parentSess.updatedAt || parsed.session.updatedAt > parentSess.updatedAt)) {
      parentSess.updatedAt = parsed.session.updatedAt;
    }
  }

  for (const [ref, entry] of catalog) {
    if (entry.isSubagent) continue;
    if (!sessions.has(ref)) sessions.set(ref, { reference: ref, partial: true });
  }
  const projectsMap = new Map();
  const projectRoots = new Map();
  const nativeByFolder = new Map();
  const latestNames = new Map();
  for (const session of sessions.values()) {
    const summary = catalog.get(session.reference);
    if (!summary?.projectReference) continue;
    const name = workspaceDisplayName(summary.workspaceUri);
    const previous = latestNames.get(summary.projectReference);
    if (name && (!previous || (summary.updatedAt ?? '') > previous.at)) {
      latestNames.set(summary.projectReference, { name, at: summary.updatedAt ?? '' });
    }
    for (const uri of [...summary.workspaceUris, session.workspaceUri]) {
      const folder = workspaceKey(uri);
      if (!folder) continue;
      if (!nativeByFolder.has(folder)) nativeByFolder.set(folder, new Set());
      nativeByFolder.get(folder).add(summary.projectReference);
    }
  }
  const sessionCatalog = [...sessions.values()].map(({ workspaceUri, projectName, ...session }) => {
    const summary = catalog.get(session.reference);
    // A current empty assignment wins over the trajectory's original workspace.
    const folder = summary?.detached ? null : summary?.workspaceUri ?? workspaceUri;
    const folderKey = workspaceKey(folder);
    const compatible = nativeByFolder.get(folderKey);
    const projectReference = summary?.projectReference ??
      (compatible?.size === 1 ? [...compatible][0] : folderKey ? reference(salt, 'ag-project/' + folderKey) : '');
    if (projectReference && folder) {
      for (const uri of summary?.workspaceUris.length ? summary.workspaceUris : [folder])
        trackProjectRoot(projectRoots, projectReference, uri);
    }
    return {
      ...session,
      nativeTitle: summary?.title ?? session.nativeTitle,
      updatedAt: [summary?.updatedAt, session.updatedAt].filter(Boolean).sort().at(-1),
      projectReference,
      projectSource: projectReference ? 'antigravity' : undefined,
      projectName: latestNames.get(projectReference)?.name ?? projectName ?? workspaceDisplayName(folder),
    };
  }).sort((a, b) => (b.updatedAt ?? '').localeCompare(a.updatedAt ?? ''))
    .map(({ projectName, ...session }) => {
      const previous = projectsMap.get(session.projectReference)?.name;
      if (session.projectReference && !previous)
        projectsMap.set(session.projectReference, { reference: session.projectReference, name: projectName });
      return session;
    });
  const selectedSession = workspace && sessionCatalog.some(s => s.reference === selected)
    ? selected
    : sessionCatalog[0]?.reference ?? null;

  const projects = [...projectsMap.values()].map(project => ({ ...project, name: project.name ?? 'Proyecto de Antigravity' }))
    .sort((a, b) => a.name.localeCompare(b.name, 'es'));

  const result = {
    coverage,
    turns,
    requests,
    snapshots: [],
    sessionCatalog,
    selectedSession,
    projects,
  };
  if (workspace && mergedKey !== null) {
    const transcripts = parsedEntries.map(({ parsed }) => parsed.transcript).filter(Boolean);
    workspace.mergedCache = { key: mergedKey, catalog, salt, result, transcripts, projectRoots };
  }
  return refreshProjectFolders(result, projectRoots);
}
