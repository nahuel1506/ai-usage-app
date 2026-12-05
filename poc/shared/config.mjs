// Shared runtime configuration loader for Node.js collectors and pricing sync.
// Reads the same config/app-config.json used by the WPF desktop app and Python runner,
// plus optional user overrides in %LOCALAPPDATA%/AIUsageIntelligence/config/app-config.json
// and AIUSAGE_* environment variables.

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
    agyEnvVar: 'AIUSAGE_AGY_BIN',
    agyCandidates: [
      '%LOCALAPPDATA%\\agy\\bin\\agy.exe',
      '%USERPROFILE%\\.local\\bin\\agy.exe',
      '%USERPROFILE%\\.local\\bin\\agy',
    ],
    agyFallback: process.platform === 'win32' ? 'agy.exe' : 'agy',
    agyUsageTimeoutMs: 15000,
    agyModelsTimeoutMs: 15000,
    agyPrintTimeout: '12s',
  },
};

export function expandEnvPath(template) {
  if (!template || typeof template !== 'string') return '';
  return template.replace(/%([^%]+)%/g, (_, key) => {
    if (key.toUpperCase() === 'USERPROFILE') return process.env.USERPROFILE || homedir();
    if (key.toUpperCase() === 'LOCALAPPDATA') return process.env.LOCALAPPDATA || join(homedir(), 'AppData', 'Local');
    return process.env[key] ?? '';
  });
}

export function resolveDataFolder() {
  if (process.env.AIUSAGE_DATA_DIR?.trim()) {
    return resolve(expandEnvPath(process.env.AIUSAGE_DATA_DIR.trim()));
  }
  return join(process.env.LOCALAPPDATA || join(homedir(), '.local', 'state'), 'AIUsageIntelligence');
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

let cachedConfig = null;

export function loadAppConfig() {
  if (cachedConfig) return cachedConfig;

  const sharedDir = dirname(fileURLToPath(import.meta.url));
  const bundledPath = join(sharedDir, '..', '..', 'config', 'app-config.json');
  const userPath = join(resolveDataFolder(), 'config', 'app-config.json');
  const envPath = process.env.AIUSAGE_CONFIG_DIR?.trim()
    ? join(expandEnvPath(process.env.AIUSAGE_CONFIG_DIR.trim()), 'app-config.json')
    : null;

  let pricing = { ...DEFAULTS.pricing };
  let tools = { ...DEFAULTS.tools };

  for (const filePath of [bundledPath, userPath, envPath]) {
    if (!filePath) continue;
    const raw = readJsonSafe(filePath);
    if (!raw) continue;
    pricing = mergeSection(pricing, raw.pricing);
    tools = mergeSection(tools, raw.tools);
  }

  if (process.env.AIUSAGE_PRICING_URL?.trim()) {
    pricing.catalogUrl = process.env.AIUSAGE_PRICING_URL.trim();
  }
  const envHours = Number(process.env.AIUSAGE_PRICING_SYNC_HOURS);
  if (Number.isFinite(envHours) && envHours >= 1 && envHours <= 168) {
    pricing.syncIntervalHours = envHours;
  }

  cachedConfig = { pricing, tools };
  return cachedConfig;
}
