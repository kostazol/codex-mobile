import { readFile, stat } from 'node:fs/promises';
import { homedir } from 'node:os';
import path from 'node:path';
import type { Project, ProjectPage, ThreadFilter, ThreadSummary } from '../../../contracts/types.js';
import { bytes, clip, HttpError, revision } from '../domain.js';
type Native = Record<string, any>;
type Request = (method: string, params: Native) => Promise<Native>;
type Catalog = { projects: Project[]; names: Map<string, string>; assignments: Map<string, string>; projectless: Set<string>; revision: string; expires: number };
type Snapshot = { rows: ThreadSummary[]; expires: number; filter: string };
const lifetime = 30000, snapshotLifetime = 5 * 60000;
const unavailable = () => new HttpError(503, 'projects_unavailable', 'Desktop project membership is unavailable. Refresh after checking the PC.');
const record = (value: unknown): value is Native => typeof value === 'object' && value !== null && !Array.isArray(value);
export class DesktopProjects {
  private catalog?: Catalog;
  private catalogPending?: Promise<Catalog>;
  private metadata?: { rows: Native[]; expires: number };
  private metadataPending?: Promise<Native[]>;
  private metadataFailure?: { expires: number; error: unknown };
  private snapshots = new Map<string, Snapshot>();
  private generation = 0;
  private failedUntil = 0;
  constructor(private request: Request, private file = path.join(process.env.CODEX_HOME || path.join(homedir(), '.codex'), '.codex-global-state.json'), private now = Date.now) {}
  clear() { this.generation++; this.failedUntil = 0; this.catalog = undefined; this.metadata = undefined; this.metadataFailure = undefined; this.catalogPending = undefined; this.metadataPending = undefined; this.snapshots.clear(); }
  private async load(): Promise<Catalog> {
    if (this.catalog && this.catalog.expires > this.now()) return this.catalog;
    if (this.failedUntil > this.now()) throw unavailable();
    if (this.catalogPending) return this.catalogPending;
    const generation = this.generation;
    const task = (async () => {
      let saved: Native;
      try {
        if ((await stat(this.file)).size > 8 * 1024 * 1024) throw unavailable();
        const raw = await readFile(this.file); if (raw.length > 8 * 1024 * 1024) throw unavailable();
        saved = JSON.parse(raw.toString('utf8'));
        if (!record(saved) || !record(saved['local-projects']) || !record(saved['thread-project-assignments'])) throw unavailable();
      } catch { throw unavailable(); }
      const native: Native[] = [], cursors = new Set<string>(); let cursor: string | undefined, pages = 0;
      do {
        pages++;
        const page = await this.request('project/list', { limit: 100, ...(cursor ? { cursor } : {}) });
        if (!Array.isArray(page.data)) throw unavailable();
        native.push(...page.data); cursor = page.nextCursor || undefined;
        if (native.length > 400 || cursor && (cursors.has(cursor) || native.length >= 400 || pages >= 4)) throw new HttpError(503, 'project_budget_exceeded', 'Project catalog exceeds the audited bound. No partial catalog is shown.');
        if (cursor) cursors.add(cursor);
      } while (cursor);
      const projects: Project[] = [], names = new Map<string, string>(), legacy = new Map<string, string>();
      for (const entry of native) {
        if (typeof entry.id !== 'string' || !/^[a-zA-Z0-9_-]{1,128}$/.test(entry.id) || typeof entry.name !== 'string') throw unavailable();
        const project = { id: entry.id, name: clip(entry.name, 160).text };
        projects.push(project); names.set(project.id, project.name); legacy.set(project.id, project.id);
        const savedId = entry.metadata?.['codex.localProjectId'];
        if (typeof savedId === 'string') legacy.set(savedId, project.id);
      }
      // Desktop's migration keeps legacy thread assignments after project/list
      // has switched to native IDs. The authoritative bridge is host scoped;
      // matching names or cwd would mix unrelated projects and remote hosts.
      const hostMaps = saved['app-server-project-id-by-legacy-project-id-by-host'];
      if (hostMaps !== undefined && !record(hostMaps)) throw unavailable();
      const normalizeHost = (value: string) => process.platform === 'win32' ? value.replaceAll('\\', '/').toLowerCase() : value;
      const host = normalizeHost(`local:${path.dirname(this.file)}`);
      for (const [key, mappings] of Object.entries(hostMaps || {})) {
        if (normalizeHost(key) !== host) continue;
        if (!record(mappings) || Object.keys(mappings).length > 10000) throw unavailable();
        for (const [oldId, newId] of Object.entries(mappings)) {
          if (typeof newId !== 'string') throw unavailable();
          if (!names.has(newId)) continue; // Deleted projects are not resurrected.
          if (legacy.has(oldId) && legacy.get(oldId) !== newId) throw unavailable();
          legacy.set(oldId, newId);
        }
      }
      const records = Object.entries(saved['thread-project-assignments']);
      const explicitProjectless = saved['projectless-thread-ids'] || [];
      if (records.length > 10000 || !Array.isArray(explicitProjectless) || explicitProjectless.length > 10000 || explicitProjectless.some((id: unknown) => typeof id !== 'string' || !id)) throw unavailable();
      const assignments = new Map<string, string>(), projectless = new Set<string>(explicitProjectless);
      for (const [threadId, assignment] of records) {
        if (!record(assignment) || typeof assignment.projectKind !== 'string' || typeof assignment.projectId !== 'string' || !assignment.projectId) throw unavailable();
        const value = assignment;
        if (value?.projectKind !== 'local' || projectless.has(threadId)) continue;
        const id = legacy.get(value.projectId); if (id) assignments.set(threadId, id);
      }
      const result = { projects, names, assignments, projectless, revision: revision({ projects, assignments: [...assignments], projectless: [...projectless] }), expires: this.now() + lifetime };
      if (generation !== this.generation) throw unavailable();
      this.catalog = result; return result;
    })();
    this.catalogPending = task;
    try { return await task; } catch (error) { if (generation === this.generation) this.failedUntil = this.now() + lifetime; throw error; } finally { if (this.catalogPending === task) this.catalogPending = undefined; }
  }
  async projects(cursor?: string, query = ''): Promise<ProjectPage> {
    const catalog = await this.load(); let offset = 0;
    const term = query.trim().toLowerCase(), kind = term ? `projects:${term}` : 'projects';
    if (cursor) {
      const parsed = this.cursor(cursor);
      if (parsed.kind !== kind || parsed.revision !== catalog.revision) throw new HttpError(409, 'project_snapshot_expired', 'The project list or search changed. Refresh it before loading more.');
      offset = parsed.offset;
    }
    const matches = catalog.projects.filter(project => project.name.toLowerCase().includes(term));
    const projects = matches.slice(offset, offset + 20), next = offset + projects.length;
    return { schemaVersion: 1, projects, nextCursor: next < matches.length ? this.encode({ kind, revision: catalog.revision, offset: next }) : null, revision: revision({ source: catalog.revision, kind, offset, projects }), observedAt: this.now() };
  }
  /** Explicit creation context only; never take a path supplied by the phone. */
  async creationProject(id: string): Promise<{ project: Project; roots: string[] }> {
    this.clear();
    const catalog = await this.load();
    if (!catalog.names.has(id)) throw new HttpError(404, 'project_unavailable', 'This project is no longer available. Refresh the project list.');
    const result = await this.request('project/read', { projectId: id }), project = result.project;
    if (bytes(result) > 1048576 || !record(project) || project.id !== id || typeof project.name !== 'string' || !Array.isArray(project.roots) || !project.roots.length || project.roots.length > 128 || project.roots.some((root: Native) => !record(root) || typeof root.path !== 'string' || root.path.length > 4096 || !path.isAbsolute(root.path))) throw new HttpError(503, 'project_roots_unavailable', 'This project has no supported local folders. No chat was created.');
    return { project: { id, name: clip(project.name, 160).text }, roots: [...new Set<string>(project.roots.map((root: Native) => root.path))] };
  }
  async decorate(rows: ThreadSummary[], native?: Native[]): Promise<ThreadSummary[]> {
    const catalog = await this.load();
    const original = new Map((native || []).map(t => [t.id, t]));
    return rows.map(row => {
      const projectId = catalog.projectless.has(row.id) ? null : catalog.assignments.get(row.id) || (catalog.names.has(original.get(row.id)?.projectId) ? original.get(row.id)?.projectId as string : null);
      return { ...row, projectId, project: projectId ? catalog.names.get(projectId)! : null };
    });
  }
  private async metadataRows() {
    if (this.metadata && this.metadata.expires > this.now()) return this.metadata.rows;
    if (this.metadataFailure && this.metadataFailure.expires > this.now()) throw this.metadataFailure.error;
    if (this.metadataPending) return this.metadataPending;
    const generation = this.generation;
    const task = (async () => {
      const rows: Native[] = [], cursors = new Set<string>(); let cursor: string | undefined, pages = 0;
      do {
        pages++;
        const page = await this.request('thread/list', { limit: 100, sortKey: 'updated_at', sortDirection: 'desc', useStateDbOnly: true, archived: false, ...(cursor ? { cursor } : {}) });
        if (!Array.isArray(page.data)) throw unavailable();
        rows.push(...page.data); cursor = page.nextCursor || undefined;
        if (rows.length > 1000 || bytes(rows) > 8 * 1024 * 1024 || cursor && (cursors.has(cursor) || rows.length >= 1000 || pages >= 10)) throw new HttpError(503, 'project_metadata_incomplete', 'The project chat catalog exceeds its read budget. No partial project result is shown.');
        if (cursor) cursors.add(cursor);
      } while (cursor);
      if (generation !== this.generation) throw unavailable();
      this.metadata = { rows, expires: this.now() + lifetime }; return rows;
    })();
    this.metadataPending = task;
    try { return await task; } catch (error) { if (generation === this.generation) this.metadataFailure = { expires: this.now() + lifetime, error }; throw error; } finally { if (this.metadataPending === task) this.metadataPending = undefined; }
  }
  async filtered(filter: ThreadFilter, cursor: string | undefined, observed: ThreadSummary[]) {
    const key = filter.projectless ? 'projectless' : `project:${filter.projectId}`;
    let snapshot: Snapshot, snapshotId: string, offset = 0;
    for (const [id, value] of this.snapshots) if (value.expires <= this.now()) this.snapshots.delete(id);
    if (cursor) {
      const value = this.cursor(cursor); offset = value.offset; snapshotId = value.revision;
      const old = this.snapshots.get(snapshotId);
      if (value.kind !== key || !old || old.filter !== key) throw new HttpError(409, 'project_snapshot_expired', 'This project page expired. Refresh the project list.');
      snapshot = old;
    } else {
      const catalog = await this.load();
      if (!filter.projectless && !catalog.names.has(filter.projectId!)) throw new HttpError(404, 'project_unavailable', 'This project is unavailable.');
      const source = await this.metadataRows();
      const rows = source.filter(t => filter.projectless ? catalog.projectless.has(t.id) : !catalog.projectless.has(t.id) && (catalog.assignments.get(t.id) || t.projectId) === filter.projectId)
        .map((t): ThreadSummary => ({ id: t.id, title: clip(t.name || t.preview || 'Untitled chat', 160).text, updatedAt: t.updatedAt * 1000, phase: 'unknown', queued: false, projectId: filter.projectId || null, project: filter.projectId ? catalog.names.get(filter.projectId)! : null }))
        .sort((a, b) => b.updatedAt - a.updatedAt || a.id.localeCompare(b.id));
      snapshotId = revision({ key, catalog: catalog.revision, rows });
      snapshot = { rows, expires: this.now() + snapshotLifetime, filter: key };
      if (!this.snapshots.has(snapshotId) && this.snapshots.size >= 16) this.snapshots.delete(this.snapshots.keys().next().value!);
      this.snapshots.set(snapshotId, snapshot);
    }
    const live = new Map(observed.map(t => [t.id, t]));
    const recent = snapshot.rows.slice(offset, offset + 10).map(row => ({ ...row, phase: live.get(row.id)?.phase || 'unknown', queued: live.get(row.id)?.queued || false }));
    const next = offset + recent.length;
    return { priority: [], recent, nextCursor: next < snapshot.rows.length ? this.encode({ kind: key, revision: snapshotId, offset: next }) : null };
  }
  private encode(value: { kind: string; revision: string; offset: number }) { return Buffer.from(JSON.stringify(value)).toString('base64url'); }
  private cursor(value: string): { kind: string; revision: string; offset: number } {
    try { const data = JSON.parse(Buffer.from(value, 'base64url').toString()); if (typeof data.kind !== 'string' || typeof data.revision !== 'string' || !Number.isInteger(data.offset) || data.offset < 0 || data.offset > 1000) throw new Error(); return data; }
    catch { throw new HttpError(400, 'invalid_cursor', 'Invalid project cursor.'); }
  }
}
