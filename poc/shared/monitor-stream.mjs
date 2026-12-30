import { interactionDetail } from '../analytics/report.mjs';
import { setTimeout as wait } from 'node:timers/promises';
import { brotliCompressSync, constants } from 'node:zlib';

const CHUNK_BYTES = 96 * 1024;
const MAX_REPORT_BYTES = 64 * 1024 * 1024;
const MAX_REUSABLE_CHARS = 4 * 1024 * 1024;

export class MonitorCadence {
  #paused = false;
  #requested = false;
  #sleep;

  wake() { this.#sleep?.abort(); }

  refresh() {
    this.#requested = true;
    this.wake();
  }

  pause(paused) {
    this.#paused = paused;
    if (!paused) this.#requested = true;
    this.wake();
  }

  async next(delayMs, signal) {
    while (!signal.aborted && !this.#requested && (this.#paused || delayMs > 0)) {
      this.#sleep = new AbortController();
      const elapsed = await wait(this.#paused ? 2_147_483_647 : delayMs, true, { signal: this.#sleep.signal })
        .catch(error => {
          if (error.name !== 'AbortError') throw error;
          return false;
        });
      this.#sleep = undefined;
      if (elapsed && !this.#paused) break;
    }
    this.#requested = false;
    return !signal.aborted;
  }
}

// The quota frame is available before catalog scans or analytics. Reports use
// bounded physical lines and turn details are computed for one selected row.
export class MonitorStream {
  #write;
  #revision = 0;
  #scope = null;
  #chats = null;
  #previous;

  constructor(write = line => console.log(line), { reuseReports = false } = {}) {
    this.#write = write;
    if (reuseReports) this.#previous = new Map();
  }

  begin(frame) {
    const scope = Object.hasOwn(frame, 'accountScope') ? frame.accountScope ?? null : this.#scope;
    if (scope !== this.#scope) {
      this.#chats = null;
      this.#previous?.clear();
    }
    this.#scope = scope;
    this.#revision++;
    this.#write(JSON.stringify({ ...frame, revision: this.#revision }));
  }

  // Compare the entire stable part, including session selection and ordering.
  // The desktop still receives fresh evidence and the exact time boundary.
  #serializeReport(kind, payload, revision) {
    // A rolling plan includes the current cutoff. Avoid a second serialization
    // and retaining the whole report when it changes on every poll.
    if (kind === 'analytics' && payload.analytics?.plan?.through) {
      this.#previous.delete(kind);
      return JSON.stringify(payload);
    }
    const { analytics, ...evidence } = kind === 'analytics' ? payload : {};
    const { through, ...index } = kind === 'interaction-index' ? payload : {};
    const stable = kind === 'analytics' ? { analytics } : index;
    const content = JSON.stringify(stable);
    const updates = kind === 'analytics' ? evidence : { through };
    if (content.length < 4096 || content.length > MAX_REUSABLE_CHARS) {
      this.#previous.delete(kind);
    } else {
      const previous = this.#previous.get(kind);
      if (previous && previous.revision < revision && previous.content === content) {
        const line = JSON.stringify({ type: 'report-unchanged', kind, revision, base: previous.revision, payload: updates });
        if (Buffer.byteLength(line) <= CHUNK_BYTES) {
          this.#write(line);
          return null;
        }
      }
      this.#previous.set(kind, { revision, content });
    }
    // Both parts are JSON objects with disjoint fields. Join their encoded
    // members without serializing a multi-megabyte history a second time.
    const live = JSON.stringify(updates);
    if (live === '{}') return content;
    if (content === '{}') return live;
    return content.slice(0, -1) + ',' + live.slice(1);
  }

  report(kind, payload, revision = this.#revision) {
    const json = this.#previous && (kind === 'analytics' || kind === 'interaction-index')
      ? this.#serializeReport(kind, payload, revision) : JSON.stringify(payload);
    if (json === null) return;
    if (json.length * 4 <= CHUNK_BYTES || Buffer.byteLength(json) <= CHUNK_BYTES) {
      this.#write(`{"type":${JSON.stringify(kind)},"revision":${JSON.stringify(revision)},"payload":${json}}`);
      return;
    }
    const buffer = Buffer.from(json, 'utf8');
    const bytes = buffer.length;
    if (bytes > MAX_REPORT_BYTES) {
      this.#previous?.delete(kind);
      this.#write(JSON.stringify({ type: 'report-error', kind, revision, reason: 'report-too-large' }));
      return;
    }
    // Only a negotiated desktop stream understands compressed chunks. The
    // receiver checks both the encoded and decoded lengths before parsing.
    const packed = this.#previous && brotliCompressSync(buffer, { params: { [constants.BROTLI_PARAM_QUALITY]: 1 } });
    const data = packed && packed.length < bytes ? packed : buffer;
    const brotliBytes = data === buffer ? undefined : bytes;
    for (let offset = 0; offset < data.length; offset += CHUNK_BYTES) {
      this.#write(JSON.stringify({
        type: 'report-part', kind, revision, offset, bytes: data.length, brotliBytes,
        data: data.subarray(offset, offset + CHUNK_BYTES).toString('base64'),
      }));
    }
  }

  publishChats(details, context) {
    this.#chats = { ...context, revision: this.#revision };
    this.report('interaction-index', details);
  }

  handle(line) {
    const match = /^turn ([a-f0-9]{1,64}) ([0-9]{1,16}) ([0-9]{1,16})$/.exec(line);
    if (!match) return false;
    const [, reference, requestId, revisionText] = match;
    const revision = Number(revisionText);
    const context = this.#chats;
    const turn = context && revision <= context.revision
      ? interactionDetail(context.history, context.prepared, context.provider, reference)
      : null;
    this.report('turn-detail', { requestId, reference, turn }, revision);
    return true;
  }
}
