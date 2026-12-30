import { isAbsolute, join } from 'node:path';
import { parseArgs } from 'node:util';
import { resolveDataFolder } from './config.mjs';

function numberInRange(value, name, min, max) {
  if (!/^\d+$/.test(value ?? '')) throw new Error(name + ' requiere un número entero.');
  const number = Number(value);
  if (number < min || number > max) throw new Error(name + ' admite de ' + min + ' a ' + max + '.');
  return number;
}

export function collectorOptions(provider, {
  executableFlag = provider, defaultInterval = 30, minInterval = 5, samplesRequireWatch = false,
} = {}) {
  const { values } = parseArgs({ options: {
    help: { type: 'boolean' },
    watch: { type: 'boolean' },
    json: { type: 'boolean' },
    'quota-only': { type: 'boolean' },
    'audit-quota': { type: 'boolean' },
    'benchmark-models': { type: 'boolean' },
    details: { type: 'boolean' },
    'question-previews': { type: 'boolean' },
    'session-view': { type: 'boolean' },
    'desktop-stream': { type: 'boolean' },
    'reuse-reports': { type: 'boolean' },
    'stop-on-stdin-close': { type: 'boolean' },
    interval: { type: 'string', default: String(defaultInterval) },
    samples: { type: 'string' },
    hours: { type: 'string', default: '24' },
    home: { type: 'string' },
    [executableFlag]: { type: 'string' },
  } });
  if (values.help) {
    const command = `node poc/${provider}-poc.mjs`;
    console.log(`${command}
${command} --watch --interval ${defaultInterval} [--samples 10]
${command} --audit-quota (métricas agregadas del historial disponible)
Opciones adicionales: --hours 24, --home RUTA_ABSOLUTA, --${executableFlag} RUTA_ABSOLUTA, --help`);
    return null;
  }

  const auditQuota = Boolean(values['audit-quota']);
  if (auditQuota && ['watch', 'desktop-stream', 'quota-only', 'benchmark-models', 'question-previews', 'session-view']
      .some(flag => values[flag])) throw new Error('Usá --audit-quota por separado.');
  if (samplesRequireWatch && values.samples && !values.watch) throw new Error('--samples requiere --watch.');
  const interval = numberInRange(values.interval, '--interval', minInterval, 3600);
  const samples = values.samples ? numberInRange(values.samples, '--samples', 1, 10000) : Infinity;
  const hours = numberInRange(values.hours, '--hours', 1, 168);
  for (const key of ['home', executableFlag]) {
    if (values[key] && !isAbsolute(values[key])) throw new Error(`--${key} requiere una ruta absoluta.`);
  }
  const dataFolder = resolveDataFolder();
  return {
    provider, home: values.home, executable: values[executableFlag], dataFolder,
    recordingsFolder: join(dataFolder, 'poc'),
    benchmarkModels: values['benchmark-models'], quotaOnly: values['quota-only'],
    watch: Boolean(values.watch), intervalMs: interval * 1000, samples: values.watch ? samples : 1, hours,
    auditQuota, details: auditQuota || Boolean(values.details), previews: Boolean(values.details && values['question-previews']),
    sessionView: Boolean(values['session-view']), desktopStream: Boolean(values['desktop-stream']),
    reuseReports: Boolean(values['reuse-reports']),
    json: Boolean(values.json), stopOnStdinClose: Boolean(values['stop-on-stdin-close']),
  };
}
