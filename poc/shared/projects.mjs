
import { createHmac } from 'node:crypto';
import { readFile, stat } from 'node:fs/promises';
import { normalize, parse, win32 } from 'node:path';
import { fileURLToPath } from 'node:url';
import { mapConcurrent } from './async.mjs';

// A comparison key (projectPath) is not a filesystem path. Keep native paths
// private to the collector and never probe UNC shares or foreign workspaces.
function localFolder(value) {
  if (typeof value !== 'string') return null;
  if (/^file:/i.test(value)) {
    try { value = fileURLToPath(value); } catch { return null; }
  }
  if (process.platform === 'win32') {
    if (value.startsWith('\\\\?\\')) value = value.slice(4);
    if (!/^[a-z]:[\\/]/i.test(value)) return null;
  } else if (!value.startsWith('/') || /^\/(?:\/|[a-z]:\/)/i.test(value)) return null;
  return normalize(value);
}

export function trackProjectRoot(roots, reference, value) {
  if (!roots.has(reference)) roots.set(reference, new Set());
  // An unknown root prevents declaring an entire multi-root project missing.
  roots.get(reference).add(localFolder(value));
}

// Membership and usage survive a missing folder. Refresh even for a warm
// session cache, without mutating the catalog or rereading conversation logs.
export async function refreshProjectFolders(history, roots) {
  if (!roots?.size) return history;
  const paths = new Set();
  for (const folders of roots.values()) {
    if (!folders.has(null)) for (const path of folders) paths.add(path);
  }
  const missing = new Set();
  const volumes = new Map();
  await mapConcurrent([...paths], 8, async path => {
    try {
      if (!(await stat(path)).isDirectory()) missing.add(path);
    } catch (error) {
      if (error.code !== 'ENOENT' && error.code !== 'ENOTDIR') return;
      const volume = parse(path).root;
      if (!volumes.has(volume)) volumes.set(volume, stat(volume).then(s => s.isDirectory(), () => false));
      if (await volumes.get(volume)) missing.add(path);
    }
  });
  if (!missing.size) return history;
  const occupied = new Set(history.sessionCatalog.map(s => s.projectReference));
  const projects = [];
  for (const project of history.projects) {
    const folders = roots.get(project.reference);
    if (!folders?.size || ![...folders].every(path => missing.has(path))) projects.push(project);
    else if (occupied.has(project.reference)) projects.push({ ...project, folderMissing: true });
  }
  return { ...history, projects };
}

export function projectPath(value) {
  if (typeof value !== 'string') return null;
  let path = value.replace(/\//g, '\\');
  if (/^\\\\\?\\UNC\\/i.test(path)) path = '\\\\' + path.slice(8);
  else if (path.startsWith('\\\\?\\')) path = path.slice(4);
  if (!win32.isAbsolute(path)) return null;
  return win32.normalize(path).replace(/\\+$/, '').toLowerCase();
}

export async function readProjectFolders(file) {
  try {
    const content = await readFile(file, 'utf8');
    if (content.length > 64 * 1024) return {};
    const data = JSON.parse(content);
    return data && typeof data === 'object' ? data : {};
  } catch {
    return {};
  }
}

function entries(value) {
  return Array.isArray(value) ? value.slice(0, 100).filter(item => item && typeof item === 'object') : [];
}

export function prepareProjectIndex(raw, salt, folders = {}, previous = null) {
  const projects = new Map();
  const roots = [];
  const projectRoots = new Map();
  for (const item of raw.projects) {
    if (typeof item.id !== 'string' || typeof item.name !== 'string' || !item.name.trim()) continue;
    const reference = createHmac('sha256', salt).update('project/' + item.id).digest('hex').slice(0, 16);
    projects.set(item.id, { reference, name: item.name.trim().slice(0, 120) });
    for (const root of item.roots ?? []) {
      trackProjectRoot(projectRoots, reference, root.path);
      const path = projectPath(root.path);
      if (path) roots.push({ path, reference });
    }
  }
  // A partial thread page must not freeze a complete project/list. Keep
  // verified chats of this account, but resolve them against today's IDs.
  const threads = new Map(raw.partial ? previous?.threads : undefined);
  const files = new Set(raw.partial ? previous?.files : undefined);
  for (const item of raw.threads) {
    if (typeof item.id !== 'string') continue;
    const updatedAt = Number.isFinite(item.updatedAt) && item.updatedAt > 0 && item.updatedAt < 253402300800
      ? new Date(item.updatedAt * 1000).toISOString() : undefined;
    threads.set(item.id, { cwd: item.cwd, projectId: item.projectId, projectless: item.projectless, name: item.name, updatedAt });
    const path = projectPath(item.path);
    if (path) files.add(path.replace(/\.zst$/, ''));
  }
  const projectList = [...projects.values()];
  const aliases = [];
  for (const alias of entries(folders.aliases)) {
    const path = projectPath(alias.from);
    const target = projectPath(alias.to);
    const references = new Set(roots.filter(root => root.path === target).map(root => root.reference));
    if (path && references.size === 1) aliases.push({ path, reference: references.values().next().value });
  }
  const groups = new Map();
  for (const group of entries(folders.groups)) {
    const path = projectPath(group.root);
    if (!path || groups.has(path) || typeof group.name !== 'string' || !group.name.trim()) continue;
    const reference = createHmac('sha256', salt).update('local-project/' + path).digest('hex').slice(0, 16);
    groups.set(path, { path, reference });
    trackProjectRoot(projectRoots, reference, group.root);
    projectList.push({ reference, name: group.name.trim().slice(0, 120), local: true });
  }
  return { projects, projectList, projectRoots, roots, aliases, groups: [...groups.values()], threads, files };
}

export function sessionProject(index, thread, recordedCwd) {
  if (!index) return {};
  const meta = index.threads.get(thread);
  const nativeTitle = typeof meta?.name === 'string' && meta.name.trim() ? meta.name.trim().slice(0, 120) : undefined;
  if (meta?.projectId) {
    const projectReference = index.projects.get(meta.projectId)?.reference;
    return { nativeTitle, projectReference, projectSource: projectReference ? 'codex' : undefined };
  }

  const path = projectPath(meta?.cwd) ?? projectPath(recordedCwd);
  const candidates = [
    [meta?.projectless ? [] : index.roots, 'folder'],
    [index.aliases, 'folder-alias'],
    [index.groups, 'local-folder'],
  ];
  for (const [roots, projectSource] of candidates) {
    const matches = roots.filter(root => path === root.path || path?.startsWith(root.path + '\\'))
      .sort((left, right) => right.path.length - left.path.length);
    const best = matches[0];
    if (!best) continue;
    if (matches.some(root => root.path.length === best.path.length && root.reference !== best.reference))
      return { nativeTitle };
    return { nativeTitle, projectReference: best.reference, projectSource };
  }
  return { nativeTitle };
}
