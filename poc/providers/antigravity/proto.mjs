// Zero-dependency Protobuf wire decoder for Antigravity local SQLite conversation blobs.
// Pure, read-only parser independent of UI and attribution rules.

import { loadAppConfig } from '../../shared/config.mjs';
import { MAX_PROMPT_CHARS } from '../../shared/prompt-text.mjs';
import { skillFromPath } from '../../shared/skill-usage.mjs';

function readVarint(buf, pos) {
  let value = 0n;
  let shift = 0n;
  while (pos < buf.length) {
    const byte = buf[pos++];
    value |= BigInt(byte & 0x7f) << shift;
    if ((byte & 0x80) === 0) return [value, pos];
    shift += 7n;
    if (shift > 70n) return null;
  }
  return null;
}

export function decodeFields(buf) {
  if (!buf || !buf.length) return [];
  const bytes = Buffer.isBuffer(buf) ? buf : Buffer.from(buf);
  const fields = [];
  let pos = 0;
  while (pos < bytes.length) {
    const tagRes = readVarint(bytes, pos);
    if (!tagRes) return null;
    const [tag, afterTag] = tagRes;
    pos = afterTag;
    const field = Number(tag >> 3n);
    const wire = Number(tag & 7n);
    if (field <= 0 || field > 100_000) return null;

    if (wire === 0) {
      const valRes = readVarint(bytes, pos);
      if (!valRes) return null;
      const [raw, next] = valRes;
      pos = next;
      fields.push({ field, wire, value: raw <= BigInt(Number.MAX_SAFE_INTEGER) ? Number(raw) : Number(raw & 0x1fffffffffffffn) });
    } else if (wire === 1) {
      if (pos + 8 > bytes.length) return null;
      fields.push({ field, wire, value: bytes.readDoubleLE(pos) });
      pos += 8;
    } else if (wire === 2) {
      const lenRes = readVarint(bytes, pos);
      if (!lenRes) return null;
      const [lenBig, afterLen] = lenRes;
      const len = Number(lenBig);
      pos = afterLen;
      if (len < 0 || pos + len > bytes.length) return null;
      fields.push({ field, wire, buf: bytes.subarray(pos, pos + len) });
      pos += len;
    } else if (wire === 5) {
      if (pos + 4 > bytes.length) return null;
      fields.push({ field, wire, value: bytes.readFloatLE(pos) });
      pos += 4;
    } else {
      return null;
    }
  }
  return fields;
}

function decodeTimestampMs(buf) {
  const fields = decodeFields(buf);
  if (!fields) return null;
  const seconds = fields.find(item => item.field === 1 && item.wire === 0)?.value;
  if (!Number.isSafeInteger(seconds) || seconds <= 0 || seconds > 4_102_444_800) return null;
  const nanos = fields.find(item => item.field === 2 && item.wire === 0)?.value ?? 0;
  return seconds * 1000 + Math.floor(nanos / 1_000_000);
}

function decodeUtf8(buf, maxBytes = 512) {
  if (!buf || !buf.length) return null;
  const slice = buf.length > maxBytes ? buf.subarray(0, maxBytes) : buf;
  return slice.toString('utf8');
}

// Antigravity model_enum -> display label table loaded from config/app-config.json (with built-in defaults).
const DEFAULT_KNOWN_MODELS = {
  1401: 'Claude Opus 5.5 (Medium)',
  1417: 'Gemini 4 Argon (High)',
  1418: 'Gemini 4 Argon (Medium)',
  1526: 'Gemini 4 Hydrogen (Medium)',
  1530: 'Gemini 4 Hydrogen (High)',
  1532: 'Gemini 4 Neon (High)',
  1533: 'Gemini 4 Neon (Medium)',
  1534: 'Gemini 4 Neon (Low)',
  1535: 'Gemini 4 Neon (XHigh)',
};

function buildKnownModelsMap() {
  const map = new Map(Object.entries(DEFAULT_KNOWN_MODELS).map(([k, v]) => [Number(k), v]));
  const configured = loadAppConfig().tools?.antigravityModelEnums;
  if (configured && typeof configured === 'object') {
    for (const [k, v] of Object.entries(configured)) {
      const id = Number(k);
      if (Number.isSafeInteger(id) && id > 0 && typeof v === 'string' && v.trim()) {
        map.set(id, v.trim());
      }
    }
  }
  return map;
}

const KNOWN_MODELS = buildKnownModelsMap();

const EFFORT_TITLE = new Map([
  ['none', 'None'], ['minimal', 'Minimal'], ['low', 'Low'],
  ['medium', 'Medium'], ['high', 'High'], ['xhigh', 'XHigh'],
  ['max', 'Max'], ['ultra', 'Ultra'],
]);

export function splitModelVariant(variant) {
  const separator = variant.lastIndexOf('-');
  const suffix = variant.slice(separator + 1).toLowerCase();
  return separator > 0 && EFFORT_TITLE.has(suffix)
    ? { id: variant.slice(0, separator), effort: suffix }
    : { id: variant, effort: null };
}

export function normalizeTranscriptModelName(rawModel) {
  if (typeof rawModel !== 'string' || rawModel.length > 160 || !rawModel.trim()
      || /[\u0000-\u001f\u007f<>]/.test(rawModel) || /^MODEL_M?\d+$/i.test(rawModel.trim())) return null;
  const trimmed = rawModel.trim();
  if (/\s/.test(trimmed)) return trimmed; // Already human-readable display label
  const { id, effort } = splitModelVariant(trimmed.toLowerCase().replace(/-tiered$/, ''));
  const formatted = id.replace(/-tiered$/, '')
    .replace(/^claude-(opus|sonnet|haiku)-(\d+)-(\d+)$/, (_, fam, maj, min) =>
      `Claude ${fam[0].toUpperCase()}${fam.slice(1)} ${maj}.${min}`)
    .replace(/^gemini-(\d+(?:\.\d+)?)-([a-z]+)$/, (_, ver, name) =>
      `Gemini ${ver} ${name[0].toUpperCase()}${name.slice(1)}`)
    .replace(/^gemini-pro-orchestrator(?:-(.+))?$/, (_, kind) =>
      kind ? `Orchestrator (${kind[0].toUpperCase()}${kind.slice(1)})` : 'Orchestrator (Carbon)');
  return effort ? `${formatted} (${EFFORT_TITLE.get(effort)})` : formatted;
}

export function splitModelAndEffort(displayLabel, variantEffort = null) {
  if (typeof displayLabel !== 'string' || !displayLabel.trim()) return { model: null, effort: null };
  const trimmed = displayLabel.trim();
  const match = /^(.+?)(?:\s*\(([a-z]+)\)|\s+([a-z]+))$/i.exec(trimmed);
  const suffix = (match?.[2] ?? match?.[3])?.toLowerCase();
  // Bare "Max" and "Ultra" can be part of the model name. Require confirmation
  // from the executable id, or the explicit parenthesized form in the log.
  if (!EFFORT_TITLE.has(suffix) || (match[3] && suffix !== variantEffort && !/^(minimal|low|medium|high|xhigh)$/.test(suffix)))
    return { model: trimmed, effort: null };
  return { model: match[1].trim(), effort: suffix };
}

export function modelLabelFromEnum(enumNumber) {
  if (!Number.isSafeInteger(enumNumber) || enumNumber <= 0) return null;
  const known = KNOWN_MODELS.get(enumNumber);
  if (known) return known;
  if (enumNumber >= 1000 && enumNumber < 2000) return `MODEL_M${enumNumber - 1000}`;
  return `MODEL_${enumNumber}`;
}

export function isKnownModelEnum(enumNumber) {
  return KNOWN_MODELS.has(enumNumber);
}

export function workspaceDisplayName(uri, repoName) {
  if (typeof repoName === 'string' && repoName.trim()) {
    const clean = repoName.trim().split('/').pop();
    if (clean) return clean.slice(0, 120);
  }
  if (typeof uri !== 'string' || !uri.trim()) return null;
  let cleaned = uri.trim();
  try { cleaned = decodeURIComponent(cleaned); } catch { /* keep raw */ }
  cleaned = cleaned.replace(/^file:\/\/\/+/i, '').replace(/\/+$/, '');
  const parts = cleaned.split(/[\\/]/).filter(Boolean);
  return parts.length ? parts[parts.length - 1].slice(0, 120) : null;
}

export function parseTrajectoryMeta(blob) {
  const top = decodeFields(blob);
  if (!top) return {};
  let workspaceUri = null;
  let repoName = null;
  let branch = null;

  const f1 = top.find(item => item.field === 1 && item.wire === 2);
  if (f1) {
    const ws = decodeFields(f1.buf);
    if (ws) {
      const uriBuf = ws.find(item => item.field === 1 && item.wire === 2)?.buf
        ?? ws.find(item => item.field === 2 && item.wire === 2)?.buf;
      if (uriBuf) workspaceUri = decodeUtf8(uriBuf, 512);
      const gitBuf = ws.find(item => item.field === 3 && item.wire === 2)?.buf;
      if (gitBuf) {
        const git = decodeFields(gitBuf);
        const nameBuf = git?.find(item => item.field === 1 && item.wire === 2)?.buf;
        if (nameBuf) repoName = decodeUtf8(nameBuf, 200);
      }
      const branchBuf = ws.find(item => item.field === 4 && item.wire === 2)?.buf;
      if (branchBuf) branch = decodeUtf8(branchBuf, 120);
    }
  }
  if (!workspaceUri) {
    const f7 = top.find(item => item.field === 7 && item.wire === 2);
    if (f7) workspaceUri = decodeUtf8(f7.buf, 512);
  }

  const startedAt = top.find(item => item.field === 2 && item.wire === 2)?.buf;
  const parentBuf = top.find(item => item.field === 5 && item.wire === 2)?.buf;
  const cascadeBuf = top.find(item => item.field === 6 && item.wire === 2)?.buf;
  const nestingDepth = top.find(item => item.field === 17 && item.wire === 0)?.value ?? 0;

  return {
    workspaceUri: workspaceUri?.trim() || null,
    workspaceName: workspaceDisplayName(workspaceUri, repoName),
    repoName: repoName?.trim() || null,
    branch: branch?.trim() || null,
    startedAtMs: startedAt ? decodeTimestampMs(startedAt) : null,
    parentConversationId: parentBuf ? decodeUtf8(parentBuf, 128)?.trim() || null : null,
    cascadeId: cascadeBuf ? decodeUtf8(cascadeBuf, 128)?.trim() || null : null,
    nestingDepth: Number.isSafeInteger(nestingDepth) && nestingDepth > 0 ? nestingDepth : 0,
  };
}

// Field 4 holds the tool invocation. Never search the response payload for
// skill names: file lists, code samples and edits also contain those paths.
function readFileSkill(fields) {
  const raw = fields.find(item => item.field === 4 && item.wire === 2)?.buf;
  if (!raw || raw.length > 16384 || !raw.includes('read_file')) return null;
  const tool = decodeFields(raw);
  if (tool?.find(item => item.field === 2 && item.wire === 2)?.buf.toString('utf8') !== 'read_file') return null;
  const args = tool.find(item => item.field === 3 && item.wire === 2)?.buf;
  if (!args) return null;
  try { return skillFromPath(JSON.parse(args.toString('utf8'))?.Path); }
  catch { return null; }
}

// An invocation can also echo unrelated IDs in arguments, messages and
// summaries. The child ID is the same structured field in both stored forms.
export function parseSubagentId(metadata, payload) {
  if (!payload?.length) return null;
  const tool = decodeFields(metadata)?.find(f => f.field === 4 && f.wire === 2)?.buf;
  let child;
  if (!tool && payload.length <= 64) {
    const legacy = Buffer.from(payload).toString('utf8');
    if (legacy.startsWith('invoke_subagent:')) child = legacy.slice('invoke_subagent:'.length);
  } else {
    const name = decodeFields(tool)?.find(f => f.field === 2 && f.wire === 2)?.buf;
    if (name?.toString('utf8') !== 'invoke_subagent') return null;
    let node = payload;
    for (const field of [140, 2, 3, 9, 5, 1]) {
      node = decodeFields(node)?.find(f => f.field === field && f.wire === 2)?.buf;
      if (!node) return null;
    }
    if (node.length === 36) child = node.toString('utf8');
  }
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(child)
    ? child.toLowerCase() : null;
}

// Planner metadata field 20 links a step to gen_metadata. Protobuf omits
// zero-valued indices, including the first generation of each trajectory.
function generationLink(fields) {
  const link = decodeFields(fields.find(f => f.field === 20 && f.wire === 2)?.buf);
  if (!link?.length) return null;
  const trajectory = decodeUtf8(link.find(f => f.field === 1 && f.wire === 2)?.buf, 128);
  const cascade = decodeUtf8(link.find(f => f.field === 4 && f.wire === 2)?.buf, 128);
  const step = link.find(f => f.field === 2 && f.wire === 0)?.value ?? 0;
  const index = link.find(f => f.field === 3 && f.wire === 0)?.value ?? 0;
  return trajectory && cascade ? { trajectory, cascade, step, index } : null;
}

// A background tool can wake the planner in a new turn. Its notification
// (step 101) names the original conversation and tool step in field 40.
export function continuationLink(blob, index, cascade, trajectory, toolAt) {
  const fields = decodeFields(blob);
  if (!fields?.some(f => f.field === 3 && f.wire === 0 && f.value === 5)) return null;
  const origin = decodeFields(fields.find(f => f.field === 40 && f.wire === 2)?.buf);
  const step = origin?.find(f => f.field === 2 && f.wire === 0)?.value;
  if (!(step >= 0 && step < index) || !origin.find(f => f.field === 1 && f.wire === 2)?.buf.equals(Buffer.from(cascade))) return null;
  const matches = (link, idx) => link?.step === idx && link.trajectory === trajectory && link.cascade === cascade;
  if (!matches(generationLink(fields), index)) return null;
  const tool = decodeFields(toolAt(step));
  if (!tool?.length || !matches(generationLink(tool), step)) return null;
  const turn = rows => decodeUtf8(rows.find(f => f.field === 12 && f.wire === 2)?.buf, 128)?.trim();
  const child = turn(fields), parent = turn(tool);
  return child && parent && child !== parent ? { child, parent } : null;
}

// Generation fields 1.4 and 1.17 can repeat the step's counters. Use only
// its verified display label, never a second charge or the prompt in 1.1.
export function parseGenerationModel(blob, { turnId, usage }) {
  const top = decodeFields(blob);
  if (!turnId || !usage?.messageId || !top?.length) return null;
  if (!top.find(f => f.field === 4 && f.wire === 2)?.buf.equals(Buffer.from(turnId))) return null;
  const generation = decodeFields(top.find(f => f.field === 1 && f.wire === 2)?.buf);
  if (!generation?.length) return null;
  const counters = decodeFields(generation.find(f => f.field === 4 && f.wire === 2)?.buf);
  if (counters?.find(f => f.field === 1 && f.wire === 0)?.value !== usage.modelEnum ||
      !counters?.find(f => f.field === 7 && f.wire === 2)?.buf.equals(Buffer.from(usage.messageId))) return null;
  const label = generation.find(f => f.field === 21 && f.wire === 2)?.buf;
  if (!label?.length || label.length > 160) return null;
  const name = label.toString('utf8');
  return /^(?:Gemini|Claude|GPT)[ .-][a-z0-9 .-]+(?: \([a-z]+\))?$/i.test(name) ? name : null;
}

export function parseStepMetadata(blob, checkSkill = false) {
  const fields = decodeFields(blob);
  if (!fields) return null;

  const createdAtBuf = fields.find(item => item.field === 1 && item.wire === 2)?.buf;
  const completedAtBuf = fields.find(item => item.field === 8 && item.wire === 2)?.buf
    ?? fields.find(item => item.field === 32 && item.wire === 2)?.buf;
  const createdAtMs = createdAtBuf ? decodeTimestampMs(createdAtBuf) : null;
  const completedAtMs = completedAtBuf ? decodeTimestampMs(completedAtBuf) : null;
  const modelEnum = fields.find(item => item.field === 11 && item.wire === 0)?.value ?? null;
  const turnIdBuf = fields.find(item => item.field === 12 && item.wire === 2)?.buf;
  const turnId = turnIdBuf ? decodeUtf8(turnIdBuf, 128)?.trim() || null : null;

  let usage = null;
  const usageBuf = fields.find(item => item.field === 9 && item.wire === 2)?.buf;
  if (usageBuf) {
    const uf = decodeFields(usageBuf);
    if (uf) {
      const usageModelEnum = uf.find(item => item.field === 1 && item.wire === 0)?.value ?? modelEnum;
      const input = uf.find(item => item.field === 2 && item.wire === 0)?.value;
      const output = uf.find(item => item.field === 3 && item.wire === 0)?.value;
      const cacheRead = uf.find(item => item.field === 5 && item.wire === 0)?.value;
      const messageIdBuf = uf.find(item => item.field === 7 && item.wire === 2)?.buf;
      const reasoning = uf.find(item => item.field === 9 && item.wire === 0)?.value;
      const visibleOutput = uf.find(item => item.field === 10 && item.wire === 0)?.value;

      const counts = {};
      if (Number.isSafeInteger(input) && input >= 0) counts.input_tokens = input;
      if (Number.isSafeInteger(cacheRead) && cacheRead >= 0) counts.cached_input_tokens = cacheRead;
      if (Number.isSafeInteger(output) && output >= 0) counts.output_tokens = output;
      if (Number.isSafeInteger(reasoning) && reasoning >= 0) counts.reasoning_output_tokens = reasoning;
      if (Number.isSafeInteger(visibleOutput) && visibleOutput >= 0) counts.visible_output_tokens = visibleOutput;

      if (Object.keys(counts).length > 0) {
        usage = {
          modelEnum: usageModelEnum,
          model: modelLabelFromEnum(usageModelEnum),
          messageId: messageIdBuf ? decodeUtf8(messageIdBuf, 128)?.trim() || null : null,
          counts,
        };
      }
    }
  }

  const skill = checkSkill ? readFileSkill(fields) : null;
  const generation = usage?.messageId && !isKnownModelEnum(usage.modelEnum) ? generationLink(fields) : null;
  return {
    ...(skill ? { skill } : {}),
    ...(generation ? { generation } : {}),
    createdAtMs,
    completedAtMs,
    modelEnum,
    model: modelLabelFromEnum(modelEnum),
    turnId,
    usage,
  };
}

// UTF-8 takes at most three bytes per UTF-16 code unit. Keep one extra
// unit so the shared message builder can flag a truncated prompt.
export function parseUserText(stepPayloadBlob, maxBytes = (MAX_PROMPT_CHARS + 1) * 3) {
  const top = decodeFields(stepPayloadBlob);
  if (!top) return undefined;
  const f19 = top.find(item => item.field === 19 && item.wire === 2);
  if (!f19) return undefined;
  const inner = decodeFields(f19.buf);
  if (!inner) return undefined;
  const textBuf = inner.find(item => item.field === 2 && item.wire === 2)?.buf;
  if (!textBuf) return undefined;
  const raw = decodeUtf8(textBuf, maxBytes);
  if (!raw) return undefined;
  return textBuf.length > maxBytes ? raw : raw.trim() || undefined;
}

export function parseUserPreview(stepPayloadBlob) {
  const raw = parseUserText(stepPayloadBlob, 360);
  if (!raw) return undefined;
  const normalized = raw.replace(/\s+/g, ' ').trim();
  if (!normalized) return undefined;
  return normalized.length > 96 ? normalized.slice(0, 96).trimEnd() + '…' : normalized;
}
