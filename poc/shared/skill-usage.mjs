// A transcript can quote an entire skill catalog. Persist only the identifier
// of an independently confirmed activation, never tool arguments or paths.
const ID = '[\\p{L}\\p{N}][\\p{L}\\p{N}._:-]{0,78}[\\p{L}\\p{N}_-]|[\\p{L}\\p{N}]';
const valid = new RegExp('^(?:' + ID + ')$', 'u');
const skillPath = new RegExp('(?:^|/)\\.(?:agents?|gemini|codex|claude)/(?:[^/]+/)*skills/(?:\\.system/)?(' + ID + ')/SKILL\\.md$', 'iu');
const request = /(?:^\s*\/|(?:^|[\s(\[])\$|\b(?:us[aá]|utiliz[aá]|aplic[aá]|activ[aá]|invoc[aá]|use|apply|invoke)\s+(?:(?:la|the)\s+)?skill\s+)/;
const explicit = new RegExp(request.source + '(' + ID + ')(?=$|[\\s,;.!?\\])])', 'gimu');
const origins = ['unknown', 'agent', 'manual'];
const evidenceTypes = ['read', 'invoked', 'injected'];

export function skillFromPath(path) {
  if (typeof path !== 'string' || path.length > 4096) return null;
  const normalized = path.trim().replace(/[\\/]+/g, '/');
  if (normalized.includes('/../')) return null;
  return normalized.match(skillPath)?.[1].toLowerCase() ?? null;
}

export function requestedSkills(text) {
  const names = new Set();
  if (typeof text === 'string') {
    for (const [, name] of text.matchAll(explicit)) names.add(name.toLowerCase());
  }
  return names;
}

// The same document may be re-read, replayed on refresh or loaded by a
// subagent. Prefer the strongest attribution, then its earliest timestamp.
export function mergeSkills(...groups) {
  const byName = new Map();
  for (const group of groups) {
    if (!Array.isArray(group)) continue;
    for (const item of group) {
      if (typeof item?.name !== 'string' || !valid.test(item.name)) continue;
      const { time, origin, evidence } = item;
      if (!Number.isFinite(time) || !origins.includes(origin) || !evidenceTypes.includes(evidence)) continue;
      const name = item.name.toLowerCase();
      const pool = item.pool === 'gemini' || item.pool === 'claude_gpt' ? item.pool : undefined;
      const key = name + '/' + (pool ?? '');
      const prev = byName.get(key);
      const rank = origins.indexOf(origin) - origins.indexOf(prev?.origin);
      if (!prev || rank > 0 || (rank === 0 && (time < prev.time ||
          (time === prev.time && evidenceTypes.indexOf(evidence) > evidenceTypes.indexOf(prev.evidence))))) {
        byName.set(key, { name, time, origin, evidence, ...(pool ? { pool } : {}) });
      }
    }
  }
  return [...byName.values()].sort((a, b) => a.time - b.time || a.name.localeCompare(b.name));
}

export function addSkill(turn, item) {
  const skills = mergeSkills(turn.skills, [item]);
  if (skills.length) turn.skills = skills;
}
