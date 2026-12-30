import { randomBytes } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { findAgyExecutable, readAgyModels, readAgyUsage } from './providers/antigravity/cli.mjs';
import { recentAntigravityHistory } from './providers/antigravity/db.mjs';
import { runCollector, reportCollectorError } from './shared/collector.mjs';
import { collectorOptions } from './shared/collector-options.mjs';
import { resolveAntigravityHome } from './shared/config.mjs';
import { quotaBuckets } from './shared/quota-pool.mjs';
import { antigravityQuotaPoints, quotaReadingFrame, readAntigravityRecordings, recordingScope } from './shared/quota-recordings.mjs';

async function readAntigravityProfileScope(home, dataFolder) {
  let profileId;
  try {
    const raw = (await readFile(join(home, 'installation_id'), 'utf8')).trim();
    if (raw) profileId = `antigravity-installation:${raw}`;
  } catch { /* Use the profile directory if there is no installation ID. */ }
  return recordingScope(dataFolder, profileId ?? `antigravity-home:${resolve(home).toLowerCase()}`);
}

async function main() {
  const options = collectorOptions('antigravity', { executableFlag: 'agy' });
  if (!options) return;
  const home = resolveAntigravityHome(options.home);
  const scope = await readAntigravityProfileScope(home, options.dataFolder);
  if (options.benchmarkModels) {
    console.log(JSON.stringify({ models: await readAgyModels(await findAgyExecutable(options.executable)) }));
    return;
  }
  async function readQuota() {
    try {
      const quota = await readAgyUsage(await findAgyExecutable(options.executable));
      return quotaReadingFrame('antigravity', quota, scope);
    } catch (error) {
      const frame = quotaReadingFrame('antigravity', null, scope);
      return { ...frame, reason: error.reason ?? frame.reason };
    }
  }
  if (options.quotaOnly) {
    console.log(JSON.stringify(await readQuota()));
    return;
  }

  const salt = randomBytes(32);
  const workspace = { selected: null, dbCache: new Map(), catalogCache: null, allRecent: options.auditQuota };
  let recorded;
  await runCollector(options, {
    workspace,
    quotaOptions: quotaBuckets('antigravity', ['gemini', 'claude_gpt']),
    recordedPoints: () => recorded,
    readHistory: () => recentAntigravityHistory(home, salt, options.previews, workspace),
    async collect({ begin, readHistory }) {
      // Wait for both readers even on failure so a late quota cannot start the next revision.
      const [reading, sample, captures] = await Promise.allSettled([
        readQuota().then(frame => {
          const points = antigravityQuotaPoints([{ quota: frame.quota, recorded: options.watch }]);
          return begin(frame, points);
        }),
        readHistory(),
        recorded ?? readAntigravityRecordings(options.recordingsFolder, scope).then(antigravityQuotaPoints),
      ]);
      if (captures.status === 'rejected') throw captures.reason;
      recorded = captures.value;
      if (reading.status === 'rejected') throw reading.reason;
      if (sample.status === 'rejected') throw sample.reason;
      return sample.value;
    },
    failureFrame: () => quotaReadingFrame('antigravity', null, scope),
  });
}

main().catch(reportCollectorError);
