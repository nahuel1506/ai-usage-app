// Official Antigravity CLI (`agy`) quota reader.
// Runs `agy -p "/usage" --output-format json` (0 model turns, 0 tokens).

import { execFile } from 'node:child_process';
import { access } from 'node:fs/promises';
import { promisify } from 'node:util';
import { expandEnvPath, loadAppConfig } from '../../shared/config.mjs';

const execFileAsync = promisify(execFile);

export async function findAgyExecutable(explicitPath) {
  const toolCfg = loadAppConfig().tools;
  const envVarName = toolCfg.agyEnvVar || 'AIUSAGE_AGY_BIN';
  const configured = (toolCfg.agyCandidates ?? []).map(expandEnvPath).filter(Boolean);
  const candidates = [
    explicitPath,
    process.env[envVarName],
    process.env.AGY_BIN,
    ...configured,
  ].filter(Boolean);

  for (const candidate of candidates) {
    try {
      await access(candidate);
      return candidate;
    } catch { /* try next */ }
  }
  return toolCfg.agyFallback || (process.platform === 'win32' ? 'agy.exe' : 'agy');
}

function mapPool(groupName, bucketId) {
  const id = (bucketId || '').toLowerCase();
  const group = (groupName || '').toLowerCase();
  if (id.startsWith('gemini') || group.includes('gemini')) return 'gemini';
  if (id.startsWith('3p') || group.includes('claude') || group.includes('gpt')) return 'claude_gpt';
  return id || 'antigravity';
}

function mapMinutes(windowName, bucketId) {
  const w = (windowName || '').toLowerCase();
  const id = (bucketId || '').toLowerCase();
  if (w === '5h' || id.endsWith('-5h')) return 300;
  if (w === 'weekly' || id.endsWith('-weekly')) return 10080;
  return null;
}

export async function readAgyModels(executable) {
  const timeoutMs = loadAppConfig().tools.agyModelsTimeoutMs || 15000;
  const { stdout } = await execFileAsync(executable, ['models'], {
    timeout: timeoutMs, windowsHide: true, maxBuffer: 1024 * 1024,
  });
  return parseAgyModels(stdout);
}

export function parseAgyModels(stdout) {
  const models = new Map();
  for (const line of stdout.split(/\r?\n/)) {
    const match = line.trim().match(/^([a-z0-9][a-z0-9._-]*)\t+(.+)$/i);
    if (!match) continue;
    const [, variant, display] = match;
    const suffix = variant.match(/-(minimal|low|medium|high|xhigh|max)$/i);
    const id = suffix ? variant.slice(0, -suffix[0].length) : variant;
    const label = suffix ? display.replace(/\s+\((?:minimal|low|medium|high|xhigh|max)\)$/i, '') : display;
    const pool = /^(claude|gpt)-/i.test(id) ? 'claude_gpt'
      : /^gemini-/i.test(id) && !id.includes('orchestrator') ? 'gemini' : null;
    if (!models.has(id)) models.set(id, { id, label, efforts: [], pool });
    models.get(id).efforts.push({ id: suffix?.[1]?.toLowerCase() ?? 'default', variant });
  }
  return [...models.values()];
}

export function parseAgyUsageJson(payload, observedAtIso = new Date().toISOString(), readMs = 0) {
  if (!payload || payload.status !== 'SUCCESS') return null;
  const groups = payload.command?.data?.groups;
  if (!Array.isArray(groups)) return null;

  const windows = [];
  for (const group of groups) {
    for (const bucket of group?.buckets ?? []) {
      const rem = bucket?.remaining_fraction;
      if (typeof rem !== 'number' || !Number.isFinite(rem) || rem < 0 || rem > 1) continue;
      const minutes = mapMinutes(bucket.window, bucket.id);
      if (!minutes) continue;
      const pool = mapPool(group.name, bucket.id);
      const usedPercent = Number(((1 - rem) * 100).toFixed(4));
      const resetsAt = typeof bucket.reset_time === 'string' && Number.isFinite(Date.parse(bucket.reset_time))
        ? new Date(Date.parse(bucket.reset_time)).toISOString()
        : null;
      windows.push({
        pool,
        slot: minutes === 10080 ? 'secondary' : 'primary',
        minutes,
        usedPercent,
        resetsAt,
      });
    }
  }

  return {
    source: 'agy-cli',
    observedAt: observedAtIso,
    readMs,
    plan: 'Antigravity',
    windows,
  };
}

export async function readAgyUsage(executable, timeoutMs = loadAppConfig().tools.agyUsageTimeoutMs) {
  const printTimeout = loadAppConfig().tools.agyPrintTimeout || '12s';
  const started = Date.now();
  const { stdout } = await execFileAsync(
    executable,
    ['-p', '/usage', '--output-format', 'json', '--print-timeout', printTimeout],
    { timeout: timeoutMs, windowsHide: true, maxBuffer: 1024 * 1024 },
  );
  const readMs = Date.now() - started;
  const line = stdout.trim().split(/\r?\n/).findLast(l => l.trim().startsWith('{'));
  if (!line) throw new Error('agy /usage no devolvió JSON válido.');
  const payload = JSON.parse(line);
  const sample = parseAgyUsageJson(payload, new Date().toISOString(), readMs);
  if (!sample) throw new Error('agy /usage no reportó estado SUCCESS.');
  return sample;
}
