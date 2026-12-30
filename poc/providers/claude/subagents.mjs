import { lstat, readFile, readdir } from 'node:fs/promises';
import { join } from 'node:path';

// Claude stores nested agents next to one another under the root session.
// Read only regular files in that directory, never tool outputs or symlinks.
export async function subagentFiles({ path, dirName, sessionId }) {
  const folder = join(path, 'subagents');
  try {
    if (!(await lstat(folder)).isDirectory()) return [];
    const entries = await readdir(folder, { withFileTypes: true });
    const regular = new Set(entries.filter(entry => entry.isFile()).map(entry => entry.name));
    const files = [];
    for (const name of regular) {
      const agentId = /^agent-([\w-]+)\.jsonl$/.exec(name)?.[1];
      if (!agentId) continue;
      const meta = `agent-${agentId}.meta.json`;
      files.push({ path: join(folder, name), dirName, sessionId, agentId,
        metaPath: regular.has(meta) ? join(folder, meta) : null });
    }
    return files;
  } catch (error) {
    if (error.code === 'ENOENT') return [];
    throw error;
  }
}

export async function subagentMetaVersion(path) {
  if (!path) return null;
  try {
    const info = await lstat(path);
    if (info.isFile() && info.size <= 64 * 1024) return `${info.ino}:${info.size}:${info.mtimeMs}`;
  } catch { /* Metadata may appear after the transcript. */ }
  return null;
}

export async function subagentToolId(file) {
  if (!file.metaVersion) return null;
  try {
    const { toolUseId } = JSON.parse(await readFile(file.metaPath, 'utf8'));
    return typeof toolUseId === 'string' && toolUseId ? toolUseId : null;
  } catch { return null; }
}

function uniqueLink(index, key, value) {
  if (!index.has(key)) index.set(key, value);
  else if (index.get(key) !== value) index.set(key, null);
}

// Resolve only unambiguous edges. Keep orphan and conflicting calls as
// non-human activity so they still block attribution to unrelated prompts.
export function linkSubagents(turns, links) {
  if (!links.length) return;
  const owners = new Map(), launches = new Map();
  for (const turn of turns.values()) {
    if (!turn.tools) continue;
    for (const [id, tool] of turn.tools) {
      if (tool.name === 'Agent' || tool.name === 'Task' || tool.name === 'Skill')
        uniqueLink(owners, id, turn.key);
    }
  }
  for (const [agent, tool] of links) uniqueLink(launches, agent, tool);
  for (const key of launches.keys()) {
    const agent = turns.get(key);
    if (!agent?.child) continue;
    const seen = new Set();
    let root = agent;
    while (root?.child && !seen.has(root.key)) {
      seen.add(root.key);
      root = turns.get(owners.get(launches.get(root.key)));
    }
    if (!root?.composer || root.session !== agent.session) continue;
    // Never persist a resolved family in the per-file cache. A sidecar or
    // the parent session can disappear independently at the next refresh.
    turns.set(root.key, { ...root, family: root.key });
    turns.set(key, { ...agent, family: root.key });
  }
}
