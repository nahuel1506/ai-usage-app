// Shared runtime configuration loader for Node.js collectors and pricing sync.
// Reads the same config/app-config.json used by the WPF desktop app and Python runner,
// plus optional user overrides in %LOCALAPPDATA%/QuotaLab/config/app-config.json
// and QUOTALAB_* (legacy AIUSAGE_*) environment variables.

import { readFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const DEFAULTS = {
  pricing: {
    catalogUrl: 'https://raw.githubusercontent.com/BerriAI/litellm/main/model_prices_and_context_window.json',
    syncIntervalHours: 24,
    fetchTimeoutMs: 8000,
    maxResponseBytes: 15 * 1024 * 1024,
  },
  tools: {
    codexHomeEnvVar: 'CODEX_HOME',
    codexDefaultHomeDir: '.codex',
    codexRpcTimeoutMs: 15000,
    codexCloseTimeoutMs: 1500,
    antigravityHomeEnvVar: 'ANTIGRAVITY_HOME',
    antigravityDefaultHomeDir: '.gemini/antigravity',
    agyEnvVar: 'QUOTALAB_AGY_BIN',
    agyCandidates: [
      '%LOCALAPPDATA%\\agy\\bin\\agy.exe',
      '%USERPROFILE%\\.local\\bin\\agy.exe',
      '%USERPROFILE%\\.local\\bin\\agy',
    ],
    agyFallback: process.platform === 'win32' ? 'agy.exe' : 'agy',
    agyUsageTimeoutMs: 15000,
    agyModelsTimeoutMs: 15000,
    agyPrintTimeout: '12s',
    claudeEnvVar: 'QUOTALAB_CLAUDE_BIN',
    claudeHomeEnvVar: 'CLAUDE_CONFIG_DIR',
    claudeDefaultHomeDir: '.claude',
    claudeCandidates: [
      '%USERPROFILE%\\.local\\bin\\claude.exe',
      '%LOCALAPPDATA%\\Programs\\claude-code\\claude.exe',
      '%APPDATA%\\npm\\claude.cmd',
      '%USERPROFILE%\\.local\\bin\\claude',
    ],
    claudeFallback: process.platform === 'win32' ? 'claude.exe' : 'claude',
    claudeTimeoutMs: 15000,
  },
};

export function expandEnvPath(template) {
  if (!template || typeof template !== 'string') return '';
  return template.replace(/%([^%]+)%/g, (_, key) => {
    const upper = key.toUpperCase();
    if (upper === 'USERPROFILE') return process.env.USERPROFILE || homedir();
    if (upper === 'LOCALAPPDATA') return process.env.LOCALAPPDATA || join(homedir(), 'AppData', 'Local');
    if (upper === 'APPDATA') return process.env.APPDATA || join(homedir(), 'AppData', 'Roaming');
    return process.env[key] ?? '';
  });
}

export function resolveDataFolder() {
  const envDir = process.env.QUOTALAB_DATA_DIR?.trim() || process.env.AIUSAGE_DATA_DIR?.trim();
  if (envDir) {
    return resolve(expandEnvPath(envDir));
  }
  const base = process.env.LOCALAPPDATA || join(homedir(), '.local', 'state');
  const canonical = join(base, 'QuotaLab');
  try {
    const pointer = readFileSync(join(canonical, 'data-location.txt'), 'utf8').trim();
    if (pointer) return resolve(expandEnvPath(pointer));
  } catch { /* no custom data dir pointer */ }
  return canonical;
}

export function resolveCodexHome(explicitPath) {
  if (explicitPath?.trim()) return expandEnvPath(explicitPath.trim());
  const tools = loadAppConfig().tools;
  const envName = tools.codexHomeEnvVar || 'CODEX_HOME';
  if (process.env[envName]?.trim()) return expandEnvPath(process.env[envName].trim());
  const relParts = (tools.codexDefaultHomeDir || '.codex').split(/[\\/]+/).filter(Boolean);
  return join(homedir(), ...relParts);
}

export function resolveAntigravityHome(explicitPath) {
  if (explicitPath?.trim()) return expandEnvPath(explicitPath.trim());
  const tools = loadAppConfig().tools;
  const envName = tools.antigravityHomeEnvVar || 'ANTIGRAVITY_HOME';
  if (process.env[envName]?.trim()) return expandEnvPath(process.env[envName].trim());
  const relParts = (tools.antigravityDefaultHomeDir || '.gemini/antigravity').split(/[\\/]+/).filter(Boolean);
  return join(homedir(), ...relParts);
}

export function resolveClaudeHome(explicitPath) {
  if (explicitPath?.trim()) return expandEnvPath(explicitPath.trim());
  const tools = loadAppConfig().tools;
  const envName = tools.claudeHomeEnvVar || 'CLAUDE_CONFIG_DIR';
  if (process.env[envName]?.trim()) return expandEnvPath(process.env[envName].trim());
  const relParts = (tools.claudeDefaultHomeDir || '.claude').split(/[\\/]+/).filter(Boolean);
  return join(homedir(), ...relParts);
}

function readJsonSafe(filePath) {
  try {
    const parsed = JSON.parse(readFileSync(filePath, 'utf8').replace(/^\uFEFF/, ''));
    return parsed && typeof parsed === 'object' ? parsed : null;
  } catch {
    return null;
  }
}

function mergeSection(base, incoming) {
  if (!incoming || typeof incoming !== 'object') return base;
  return { ...base, ...incoming };
}

function resolveConfigFiles(fileName) {
  const sharedDir = dirname(fileURLToPath(import.meta.url));
  const bundledPath = join(sharedDir, '..', '..', 'config', fileName);
  const userPath = join(resolveDataFolder(), 'config', fileName);
  const envCfgDir = process.env.QUOTALAB_CONFIG_DIR?.trim() || process.env.AIUSAGE_CONFIG_DIR?.trim();
  const envPath = envCfgDir ? join(expandEnvPath(envCfgDir), fileName) : null;
  return [bundledPath, userPath, envPath].filter(Boolean);
}

let cachedConfig = null;
let cachedPricingConfig = null;

export function loadPricingConfig() {
  if (cachedPricingConfig) return cachedPricingConfig;
  let merged = null;
  for (const filePath of resolveConfigFiles('pricing.json')) {
    const raw = readJsonSafe(filePath);
    if (!raw || !Array.isArray(raw.tariffs)) continue;
    merged = raw;
  }
  cachedPricingConfig = merged;
  return cachedPricingConfig;
}

export function loadAppConfig() {
  if (cachedConfig) return cachedConfig;

  let pricing = { ...DEFAULTS.pricing };
  let tools = { ...DEFAULTS.tools };

  for (const filePath of resolveConfigFiles('app-config.json')) {
    const raw = readJsonSafe(filePath);
    if (!raw) continue;
    const nextPricing = mergeSection(pricing, raw.pricing);
    for (const [key, min, max] of [
      ['syncIntervalHours', 1, 168],
      ['fetchTimeoutMs', 1000, 60000],
      ['maxResponseBytes', 64 * 1024, 64 * 1024 * 1024],
    ]) {
      const value = nextPricing[key];
      if (!Number.isInteger(value) || value < min || value > max) nextPricing[key] = pricing[key];
    }
    pricing = nextPricing;
    tools = mergeSection(tools, raw.tools);
  }

  const envPricingUrl = process.env.QUOTALAB_PRICING_URL?.trim() || process.env.AIUSAGE_PRICING_URL?.trim();
  if (envPricingUrl) {
    pricing.catalogUrl = envPricingUrl;
  }
  const envHours = Number(process.env.QUOTALAB_PRICING_SYNC_HOURS || process.env.AIUSAGE_PRICING_SYNC_HOURS);
  if (Number.isFinite(envHours) && envHours >= 1 && envHours <= 168) {
    pricing.syncIntervalHours = envHours;
  }

  cachedConfig = { pricing, tools };
  return cachedConfig;
}
