// Antigravity can write a planner's model after its SQLite usage record.
// Keep only labels and step numbers, never user prompts or tool output.
import { closeSync, openSync, readSync, statSync } from 'node:fs';
import { StringDecoder } from 'node:string_decoder';
import { join } from 'node:path';
import { crc32 } from 'node:zlib';
import { normalizeTranscriptModelName } from './proto.mjs';

function fingerprint(path) {
  try {
    const { ino, mtimeMs, size } = statSync(path);
    return { ino, mtimeMs, size };
  } catch { return null; }
}

// A growing file can also be a log rewritten in place. Check the last indexed
// block before appending, retaining a checksum rather than conversation text.
function boundary(fd, end) {
  const size = Math.min(1024, end);
  const bytes = Buffer.allocUnsafe(size);
  return readSync(fd, bytes, 0, size, end - size) === size ? crc32(bytes) : null;
}

export function transcriptUnchanged(previous) {
  if (!previous) return true;
  const current = fingerprint(previous.path);
  return current?.ino === previous.info?.ino && current?.size === previous.info?.size
    && current?.mtimeMs === previous.info?.mtimeMs;
}

function indexLine(state, line) {
  if (!line.includes('PLANNER_RESPONSE') && !/Model Selection/i.test(line)) return;
  let obj;
  try { obj = JSON.parse(line); } catch { return; }
  if (obj?.type === 'PLANNER_RESPONSE' && Number.isSafeInteger(obj.step_index)) {
    const label = normalizeTranscriptModelName(obj.model) ?? state.selection;
    if (label) state.labels.set(obj.step_index, label);
  } else if (/^(?:SYSTEM(?:_MESSAGE|_NOTIFICATION)?|MODEL_SELECTION|CONFIGURATION_CHANGE)$/.test(obj?.type)
      && typeof obj.content === 'string') {
    const change = /Model Selection`? from .+? to (.{1,160}?)\.(?:\s|$)/i.exec(obj.content);
    if (change) state.selection = normalizeTranscriptModelName(change[1]);
  }
}

export function readModelTranscript(home, cascadeId, previous) {
  if (!home || !/^[\w-]+$/.test(cascadeId)) return null;
  const path = join(home, 'brain', cascadeId, '.system_generated', 'logs', 'transcript.jsonl');
  if (previous?.path === path && transcriptUnchanged(previous)) return previous;
  const info = fingerprint(path);
  const state = { path, info, labels: new Map(), selection: null };
  if (!info?.size) return state;
  let fd;
  try {
    fd = openSync(path, 'r');
    let offset = 0;
    if (previous?.path === path && previous.complete && info.ino === previous.info.ino
        && info.size > previous.info.size && boundary(fd, previous.info.size) === previous.checksum) {
      state.labels = new Map(previous.labels);
      state.selection = previous.selection;
      offset = previous.info.size;
    }
    const chunk = Buffer.allocUnsafe(128 * 1024);
    const decoder = new StringDecoder('utf8');
    let tail = '';
    while (offset < info.size) {
      const n = readSync(fd, chunk, 0, Math.min(chunk.length, info.size - offset), offset);
      if (!n) break;
      offset += n;
      const lines = decoder.write(chunk.subarray(0, n)).split('\n');
      for (let i = 0; i < lines.length; i++) {
        // Drop a whole outsized record, including its continuation in the next chunk.
        if (tail !== null) tail = tail.length + lines[i].length > 8 * 1024 * 1024 ? null : tail + lines[i];
        if (i < lines.length - 1) {
          if (tail) indexLine(state, tail);
          tail = '';
        }
      }
    }
    const end = decoder.end();
    if (tail) indexLine(state, tail + end);
    if (tail === '' && !end && offset === info.size) {
      state.checksum = boundary(fd, offset);
      state.complete = state.checksum !== null;
    } else if (offset < info.size) state.info = null;
  } catch {
    state.info = null; // Retry a temporarily locked log on the next refresh.
  } finally {
    if (fd !== undefined) closeSync(fd);
  }
  return state;
}
