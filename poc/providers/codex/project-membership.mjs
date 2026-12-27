import { join } from 'node:path';
import { projectPath } from '../../shared/projects.mjs';

// Desktop stores local project IDs separately from the app-server catalog.
// Only enrich threads already returned by currentAccountOnly.
export async function withDesktopMembership(home, catalog) {
  let db;
  try {
    const { DatabaseSync } = await import('node:sqlite');
    db = new DatabaseSync(join(home, '.codex-global-state.sqlite'), { readOnly: true });
    const rows = db.prepare(`SELECT key, value FROM settings WHERE scope = 'global'
      AND key IN ('thread-project-assignments', 'thread-project-membership-host-ids',
        'projectless-thread-ids', 'app-server-project-id-by-legacy-project-id-by-host',
        'local-projects')`).all();
    const settings = new Map(rows.map(({ key, value }) => [key, JSON.parse(value)]));
    const assignments = settings.get('thread-project-assignments');
    const hosts = settings.get('thread-project-membership-host-ids');
    const unassigned = new Set(settings.get('projectless-thread-ids') ?? []);
    const mappings = settings.get('app-server-project-id-by-legacy-project-id-by-host');
    const ids = Object.entries(mappings ?? {}).find(([host]) =>
      host.startsWith('local:') && projectPath(host.slice(6)) === projectPath(home))?.[1];
    const local = settings.get('local-projects');
    const active = new Set(catalog.projects.map(p => p.id));
    const roots = new Map();
    for (const project of catalog.projects) {
      for (const root of project.roots ?? []) {
        const path = projectPath(root.path);
        if (!path) continue;
        if (!roots.has(path)) roots.set(path, new Set());
        roots.get(path).add(project.id);
      }
    }
    const threads = catalog.threads.map(thread => {
      const host = hosts?.[thread.id];
      if (thread.projectId || (host && host !== 'local')) return thread;
      if (unassigned.has(thread.id)) return { ...thread, projectless: true };
      const assignment = assignments?.[thread.id];
      if (assignment?.projectKind !== 'local') return thread;
      const id = assignment.projectId;
      const mapped = ids?.[id] ?? id;
      if (active.has(mapped)) return { ...thread, projectId: mapped };
      // Older Desktop versions may only expose the project's current roots.
      const matches = new Set();
      for (const path of local?.[id]?.rootPaths ?? []) {
        for (const candidate of roots.get(projectPath(path)) ?? []) matches.add(candidate);
      }
      // If the assigned project disappeared, the rollout's original cwd can
      // point at an unrelated project the user moved this chat out of.
      return matches.size === 1
        ? { ...thread, projectId: matches.values().next().value }
        : { ...thread, projectless: true };
    });
    return { ...catalog, threads };
  } catch {
    // Optional Desktop state can be absent, busy or from another schema version.
    return catalog;
  } finally {
    db?.close();
  }
}
