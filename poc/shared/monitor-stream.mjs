import { interactionDetail } from '../analytics/report.mjs';
import { setTimeout as wait } from 'node:timers/promises';

const CHUNK_BYTES = 96 * 1024;
const MAX_REPORT_BYTES = 64 * 1024 * 1024;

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

  constructor(write = line => console.log(line)) {
    this.#write = write;
  }

  begin(frame) {
    const scope = Object.hasOwn(frame, 'accountScope') ? frame.accountScope ?? null : this.#scope;
    if (scope !== this.#scope) this.#chats = null;
    this.#scope = scope;
    this.#revision++;
    this.#write(JSON.stringify({ ...frame, revision: this.#revision }));
  }

  report(kind, payload, revision = this.#revision) {
    const json = JSON.stringify(payload);
    if (json.length * 4 <= CHUNK_BYTES) {
      this.#write(JSON.stringify({ type: kind, revision, payload }));
      return;
    }
    const buffer = Buffer.from(json, 'utf8');
    const bytes = buffer.length;
    if (bytes <= CHUNK_BYTES) {
      this.#write(JSON.stringify({ type: kind, revision, payload }));
      return;
    }
    if (bytes > MAX_REPORT_BYTES) {
      this.#write(JSON.stringify({ type: 'report-error', kind, revision, reason: 'report-too-large' }));
      return;
    }
    for (let offset = 0; offset < bytes; offset += CHUNK_BYTES) {
      this.#write(JSON.stringify({
        type: 'report-part', kind, revision, offset, bytes,
        data: buffer.subarray(offset, offset + CHUNK_BYTES).toString('base64'),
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
