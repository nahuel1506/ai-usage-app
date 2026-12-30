import { availableParallelism } from 'node:os';
import { Worker, isMainThread, parentPort, workerData } from 'node:worker_threads';
import { mapConcurrent } from '../../shared/async.mjs';
import { messageFullText, promptMessage } from '../../shared/prompt-text.mjs';

const ACTIVE_FILES = 4;
const COLD_BYTES = 32 * 1024 * 1024;

// A worker keeps no transcript or open handle between files. Long prompt text
// is packed under a private symbol, which structured clone would drop.
if (!isMainThread && workerData?.readCodexArchive) {
  parentPort.on('message', async task => {
    try {
      const { readHistoricalRollout } = await import('./rollouts.mjs');
      const result = await readHistoricalRollout(task);
      if (task.includePreviews) {
        for (const turn of result.turns.values()) {
          for (const message of turn.messages?.values() ?? []) {
            if (!message.fullText) {
              const longText = messageFullText(message);
              if (longText) message.longText = longText;
            }
          }
        }
      }
      parentPort.postMessage(result);
    } catch {
      parentPort.postMessage(null);
    }
  });
}

async function archiveLane(scan) {
  let worker, resolve;
  function disable() {
    worker = null;
    resolve?.(null);
  }
  try {
    worker = new Worker(new URL(import.meta.url), { workerData: { readCodexArchive: true } });
    worker.on('message', result => resolve(result));
    worker.on('error', disable);
    worker.on('exit', disable);
  } catch {
    // Restricted or unavailable workers fall back to the regular reader.
    return scan();
  }
  try {
    await scan(async task => {
      if (!worker) return null;
      const result = await new Promise(done => {
        resolve = done;
        worker.postMessage(task);
      });
      resolve = null;
      if (result && task.includePreviews) {
        for (const turn of result.turns.values()) {
          for (const [key, message] of turn.messages ?? []) {
            if (message.longText) turn.messages.set(key, promptMessage(message.time, message.preview, message.longText));
          }
        }
      }
      return result;
    });
  } finally {
    await worker?.terminate();
  }
}

// Reserve the most recent files for incremental reading on the collector.
// Parallelize only substantial cold backfills, and publish in discovery order.
export async function scanRolloutBatch(rows, cache, cutoff, scan) {
  const cold = rows.filter(({ file, fileIndex }) => fileIndex >= ACTIVE_FILES
    && file.mtime >= cutoff && !cache?.has(file.absolute));
  const weight = cold.reduce((sum, { file }) => sum + file.size * (file.absolute.endsWith('.zst') ? 10 : 1), 0);
  const lanes = Math.min(3, availableParallelism() - 2);
  if (!isMainThread || lanes < 1 || cold.length < 8 || weight < COLD_BYTES) {
    return mapConcurrent(rows, 8, row => scan(row));
  }

  const results = new Array(rows.length);
  const coldSet = new Set(cold);
  const local = rows.filter(row => !coldSet.has(row));
  const regular = mapConcurrent(local, 4, async row => { results[row.fileIndex] = await scan(row); });
  let cursor = 0;
  async function next(readArchive) {
    while (cursor < cold.length) {
      const row = cold[cursor++];
      results[row.fileIndex] = await scan(row, readArchive);
    }
  }
  await Promise.all([regular.then(() => next()), ...Array.from({ length: lanes }, () => archiveLane(next))]);
  return results;
}
