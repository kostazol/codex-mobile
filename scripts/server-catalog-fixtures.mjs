import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { setImmediate as immediate } from 'node:timers/promises';

// The unchanged DesktopProjects/HistoryCodex paths do all membership, paging,
// cursor and revision work. Only their native request/observation seams are fake.
export async function writeLegacyCatalogFixtures(directory) {
  const { catalogCaseData } = await import('./catalog-case-data.mjs');
  const data = catalogCaseData();
  const contexts = ['ΟΣ', 'Σ', 'AΣA', 'AΣ', 'A\u0301Σ\u0301', 'AΣ\u0301B', 'A\u0345Σ', '\u0345Σ', 'Σ\u0345B', '𐐀Σ', 'AΣ\ud800', '\ud800Σ', 'İDO'];
  const units = value => Array.from({length:value.length}, (_, index) => value.charCodeAt(index));
  await writeFile(path.join(directory, 'catalog-text-cases.json'), JSON.stringify([...data.changes, ...contexts.map(input => ({ input, expected: input.toLowerCase() }))].map(row => ({ input: units(row.input), expected: units(row.expected) }))));
  const { DesktopCodex } = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const { DesktopProjects } = await import('../dist/legacy/services/bff/codex/projects.js');
  const { revision } = await import('../dist/legacy/services/bff/domain.js');
  const cases = [], savedNow = Date.now;
  const thread = (id, projectId, updatedAt = 100) => ({ id, name: `Chat ${id} Ω🙂`, updatedAt, ...(projectId ? { projectId } : {}) });
  async function add(name, options = {}) {
    const home = path.join(directory, 'catalog-' + name), file = path.join(home, '.codex-global-state.json'); await mkdir(home, { recursive: true });
    let now = 1767225600000, projects = options.projects ?? [{ id: 'p1', name: 'Искра Ω🙂' }, { id: 'p2', name: 'Same name' }];
    let threads = options.threads ?? [thread('legacy', null), thread('native', 'p2'), thread('none', 'p1'), thread('unknown', null), thread('remote', null)];
    let observed = options.observed ?? [{ id: 'legacy', title: 'Active', updatedAt: 500000, phase: 'running', queued: false, project: null }];
    const saved = options.saved ?? { 'local-projects': {}, 'thread-project-assignments': { legacy: { projectKind: 'local', projectId: 'legacy-p1' }, remote: { projectKind: 'remote', projectId: 'p2' } },
      'projectless-thread-ids': ['none'], 'app-server-project-id-by-legacy-project-id-by-host': { [`local:${home}`]: { 'legacy-p1': 'p1', deleted: 'gone' }, [`local:${home}-other`]: { remote: 'p2' }, [`remote:${home}`]: { 'legacy-p1': 'p2' } } };
    if (!options.missingState) await writeFile(file, JSON.stringify(options.oversizeState ? { ...saved, padding: 'x'.repeat(8 * 1024 * 1024) } : saved));
    const source = new DesktopCodex('synthetic-not-started', file), calls = [], tracked = [], cache = new Map(); source.epoch = 'synthetic'; source.start = async () => {};
    const request = async (method, params) => {
      calls.push({ method, params: structuredClone(params) });
      if (method === 'project/list') {
        if (options.projectLoop) return { data: [], nextCursor: 'again' };
        const offset = params.cursor ? Number(params.cursor.split(':')[1]) : 0, data = projects.slice(offset, offset + 100), next = offset + data.length;
        return { data, nextCursor: next < projects.length ? `p:${next}` : null };
      }
      if (method === 'project/read') return { project: { id: params.projectId, name: 'Selected Ω🙂', roots: options.roots ?? [{ path: path.join(home, 'root') }, { path: path.join(home, 'root') }] } };
      if (method === 'thread/list') {
        if (params.limit === 100 && options.metadataLoop) return { data: [], nextCursor: 'again' };
        const all = threads.filter(row => !(params.excludedThreadIds ?? []).includes(row.id)), offset = params.cursor ? Number(params.cursor.split(':')[1]) : 0;
        const data = all.slice(offset, offset + params.limit), next = offset + data.length;
        return { data, nextCursor: next < all.length ? `t:${next}` : null };
      }
      throw Error('Unexpected synthetic catalog operation');
    };
    source.rpc.request = request; source.projectSource = new DesktopProjects(request, file, () => now);
    source.status.observed = () => structuredClone(observed); source.status.track = value => tracked.push(structuredClone(value));
    const steps = [];
    const actions = options.actions ?? [{ kind: 'projects' }, { kind: 'threads', filter: { projectId: 'p1' } }, { kind: 'threads', filter: { projectless: true } }, { kind: 'threads' }, { kind: 'creation', id: 'p1' }];
    Date.now = () => now;
    try {
      for (const input of actions) {
        const action = structuredClone(input); if (action.advanceMs) now += action.advanceMs;
        if (action.projects) projects = action.projects; if (action.observed) observed = action.observed;
        if (action.nextFrom !== undefined) action.cursor = steps[action.nextFrom].expected?.nextCursor;
        try {
          let expected;
          if (action.kind === 'projects') expected = await source.projects(action.cursor, action.query ?? '');
          else if (action.kind === 'creation') expected = await source.projectSource.creationProject(action.id);
          else if (action.kind === 'clear') { source.projectSource.clear(); cache.clear(); expected = { cleared: true }; }
          else {
            const filter = action.filter ?? {}, key = JSON.stringify([filter, action.cursor || '']); const old = cache.get(key);
            if (old && now - old.at < 2000) expected = old.value;
            else {
              const value = await source.list(action.cursor, filter), ids = new Set(value.priority.map(row => row.id));
              const data = { priority: value.priority, recent: value.recent.filter(row => !ids.has(row.id)), nextCursor: value.nextCursor, activityCoverage: 'observed' };
              expected = { schemaVersion: 1, ...data, revision: revision(data), observedAt: now };
              if (cache.size >= 8) cache.delete(cache.keys().next().value); cache.set(key, { value: expected, at: now });
            }
          }
          await immediate(); steps.push({ action, expected: structuredClone(expected) });
        } catch (error) { steps.push({ action, error: { code: error.code, status: error.status } }); }
      }
      cases.push({ name, home, saved, missingState: !!options.missingState, projectLoop: !!options.projectLoop, metadataLoop: !!options.metadataLoop,
        projects: options.projects ?? [{ id: 'p1', name: 'Искра Ω🙂' }, { id: 'p2', name: 'Same name' }], threads: options.threads ?? [thread('legacy', null), thread('native', 'p2'), thread('none', 'p1'), thread('unknown', null), thread('remote', null)],
        observed: options.observed ?? [{ id: 'legacy', title: 'Active', updatedAt: 500000, phase: 'running', queued: false, project: null }], roots: options.roots, steps, calls });
    } finally { await immediate(); await source.close(); await source.sessions.close(); Date.now = savedNow; }
  }
  await add('membership');
  await add('project-paging-search', { projects: Array.from({ length: 45 }, (_, i) => ({ id: `p${i}`, name: i % 2 ? `Find ${i}` : `Искра ${i}` })), actions: [
    { kind: 'projects' }, { kind: 'projects', nextFrom: 0 }, { kind: 'projects', nextFrom: 1 }, { kind: 'projects', query: ' FIND ' }, { kind: 'projects', query: 'find', nextFrom: 3 },
    { kind: 'projects', query: 'ИСКРА' }, { kind: 'projects', query: 'changed', nextFrom: 0 }, { kind: 'projects', query: '' }] });
  await add('unicode-search', { projects: [{ id: 'p1', name: 'İDO' }, { id: 'p2', name: 'ΟΣ' }, { id: 'p3', name: 'x'.repeat(159) + '🙂 tail' }], actions: [
    { kind: 'projects', query: 'i\u0307do' }, { kind: 'projects', query: 'ος' }, { kind: 'projects', query: '\ufeffΟΣ\ufeff' }, { kind: 'projects', query: '' }] });
  await add('filtered-paging', { threads: Array.from({ length: 26 }, (_, i) => thread(`t${String(i).padStart(2, '0')}`, 'p1', 100 - i)), actions: [
    { kind: 'threads', filter: { projectId: 'p1' } }, { kind: 'threads', filter: { projectId: 'p1' }, nextFrom: 0 }, { kind: 'threads', filter: { projectId: 'p1' }, nextFrom: 1 },
    { kind: 'threads', filter: { projectId: 'p2' }, nextFrom: 0 }, { kind: 'threads', filter: { projectId: 'p1' }, nextFrom: 0, advanceMs: 300001 }] });
  await add('recent-paging', { threads: [thread('legacy', null), ...Array.from({ length: 24 }, (_, i) => thread(`r${i}`, 'p2', 200 - i))], actions: [
    { kind: 'threads' }, { kind: 'threads', nextFrom: 0 }, { kind: 'threads', nextFrom: 1 }, { kind: 'threads', cursor: 'invalid' }] });
  await add('equal-time-collation', { threads: ['a', 'A', 'a_b', 'a-b', '_x', 't2', 't10'].map(id => thread(id, 'p1')), actions: [{ kind: 'threads', filter: { projectId: 'p1' } }] });
  await add('absent-state', { missingState: true, actions: [{ kind: 'projects' }, { kind: 'threads' }, { kind: 'threads', filter: { projectId: 'p1' } }] });
  await add('bad-state', { saved: {}, actions: [{ kind: 'projects' }, { kind: 'threads' }] });
  await add('large-state', { oversizeState: true, actions: [{ kind: 'projects' }] });
  await add('project-loop', { projectLoop: true, actions: [{ kind: 'projects' }] });
  await add('project-budget', { projects: Array.from({ length: 401 }, (_, i) => ({ id: `p${i}`, name: 'Project' })), actions: [{ kind: 'projects' }] });
  await add('metadata-loop', { metadataLoop: true, actions: [{ kind: 'threads', filter: { projectId: 'p1' } }] });
  await add('metadata-budget', { threads: Array.from({ length: 1001 }, (_, i) => thread(`t${i}`, 'p1')), actions: [{ kind: 'threads', filter: { projectId: 'p1' } }] });
  await add('unsupported-roots', { roots: [{ path: 'relative' }], actions: [{ kind: 'creation', id: 'p1' }] });
  await add('missing-project', { actions: [{ kind: 'threads', filter: { projectId: 'gone' } }, { kind: 'creation', id: 'gone' }] });
  await add('creation-invalidates', { actions: [{ kind: 'projects' }, { kind: 'threads', filter: { projectId: 'p1' } }, { kind: 'creation', id: 'p1' }, { kind: 'projects' }] });
  await add('bad-cursor', { actions: [{ kind: 'projects', cursor: 'invalid' }, { kind: 'threads', filter: { projectless: true }, cursor: 'invalid' }] });
  await writeFile(path.join(directory, 'catalog-cases.json'), JSON.stringify(cases));
}
