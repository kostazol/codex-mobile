import { mkdir, writeFile, realpath, symlink } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

export async function writeLegacyLifecycleFixtures(directory) {
  const { ServerCodex } = await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const { DesktopCodex } = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const { HttpError, revision } = await import('../dist/legacy/services/bff/domain.js');
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const now = 1793900000000, op = '00000000-0000-4000-8000-000000000001';
  const workspace = path.join(directory, 'lifecycle-workspace'); await mkdir(path.join(workspace, 'deep'), { recursive: true });
  const alias = path.join(directory, 'lifecycle-alias');
  try { await symlink(workspace, alias, process.platform === 'win32' ? 'junction' : 'dir'); } catch (e) { if (e.code !== 'EEXIST' || await realpath(alias) !== await realpath(workspace)) throw e; }
  const summary = { id: 'destination', title: 'Branch 🌍\ud800', updatedAt: 1000000, phase: 'idle', queued: false, project: 'Synthetic project', projectId: 'p1' };
  const native = [], savedNow = Date.now;
  const cases = {
    rename: [{ name: 'normal' }, { name: 'child', child: true }, { name: 'archived', archived: true }, { name: 'ephemeral', ephemeral: true }, { name: 'lost-ack', lostAck: true }, { name: 'no-readback', noReadback: true }, { name: 'rejected', rejected: true }],
    create: [{ name: 'normal' }, { name: 'from-chat', from: true }, { name: 'linked-parent', linked: true }, { name: 'changed-project', from: true, changedProject: true }, { name: 'missing-folder', missingFolder: true }, { name: 'missing-project', missingProject: true }, { name: 'no-model', noModel: true }, { name: 'wrong-cwd', wrongCwd: true }, { name: 'wrong-project', wrongProject: true }, { name: 'not-persisted', noReadback: true }, { name: 'rejected', rejected: true }, { name: 'lost-ack', lostAck: true }],
    branch: [{ name: 'normal' }, { name: 'projectless', projectless: true }, { name: 'unknown-project', unknownProject: true }, { name: 'source-active', active: true }, { name: 'two-pages', twoPages: true }, { name: 'known-destination', known: true }, { name: 'child', child: true }, { name: 'archived', archived: true }, { name: 'ephemeral', ephemeral: true }, { name: 'wrong-turn', wrongTurn: true }, { name: 'user-item', userItem: true }, { name: 'missing-item', missingItem: true }, { name: 'cursor-loop', loop: true }, { name: 'large-page', largePage: true }, { name: 'bad-cursor', badCursor: true }, { name: 'wrong-ancestor', wrongAncestor: true }, { name: 'wrong-project', wrongProject: true }, { name: 'wrong-cwd', wrongCwd: true }, { name: 'target-child', targetChild: true }, { name: 'target-ephemeral', targetEphemeral: true }, { name: 'wrong-tail', wrongTail: true }, { name: 'active-tail', activeTail: true }, { name: 'bad-identity', badIdentity: true }, { name: 'same-identity', sameIdentity: true }, { name: 'lost-ack', lostAck: true }, { name: 'rejected', rejected: true }]
  };
  try {
    Date.now = () => now;
    for (const route of ['session', 'desktop']) for (const [kind, configs] of Object.entries(cases)) for (const config of configs) {
      const root = config.missingFolder ? path.join(workspace, 'absent') : config.linked ? path.join(alias, 'deep') : workspace;
      const projectId = config.changedProject ? 'p2' : config.unknownProject ? 'unknown' : 'p1';
      const metadata = { id: 'chat', name: 'Original 🌍\ud800', cwd: root, projectId, status: { type: config.active ? 'active' : 'idle' }, ...(config.archived ? { archived: true } : {}), ...(config.ephemeral ? { ephemeral: true } : {}), ...(config.child ? { parentThreadId: 'parent' } : {}) };
      let target = { id: 'destination', name: summary.title, updatedAt: 1000, projectId, cwd: config.wrongCwd ? path.join(workspace, 'deep') : root, forkedFromId: config.wrongAncestor ? 'other' : 'chat', status: { type: 'idle' }, ...(config.targetChild ? { parentThreadId: 'parent' } : {}), ...(config.targetEphemeral ? { ephemeral: true } : {}) };
      if (config.wrongProject) target.projectId = 'p2';
      const result = { thread: { ...target, ...(config.badIdentity ? { id: 'bad.id' } : config.sameIdentity ? { id: 'chat' } : {}) }, model: 'm', cwd: config.wrongCwd ? path.join(workspace, 'deep') : await realpath(config.missingFolder ? workspace : root), reasoningEffort: 'low', collaborationMode: { mode: 'plan', settings: { model: 'm', developer_instructions: 'PRIVATE_CONTEXT_\ud800' } } };
      if (config.noModel) delete result.model;
      const input = kind === 'rename' ? { operationId: op, name: 'Renamed 🌍\ud800' } : kind === 'create' ? { operationId: op, projectId: 'p1', ...(config.from ? { fromThreadId: 'chat' } : {}) } : { operationId: op, turnId: 'turn', messageId: 'message\ud800' };
      const known = config.known ? { ...summary, project: config.projectless || config.unknownProject ? null : summary.project, projectId: config.projectless || config.unknownProject ? null : summary.projectId } : undefined;
      const writes = [], checkpoints = []; let itemReads = 0;
      const session = new ServerCodex('synthetic-not-started'), source = route === 'desktop' ? new DesktopCodex('synthetic-not-started') : session;
      if (route === 'desktop') source.sessions = session;
      for (const instance of [source, session]) { instance.start = async () => {}; instance.identity = async () => 'epoch'; instance.epoch = 'epoch'; instance.projectSource.clear = () => {}; }
      session.projectSource.creationProject = async () => { if (config.missingProject) throw new HttpError(404, 'project_unavailable', 'This project is no longer available. Refresh the project list.'); return { project: { id: 'p1', name: 'Synthetic project' }, roots: [root] }; };
      session.projectSource.decorate = async rows => rows.map(row => ({ ...row, project: config.projectless || config.unknownProject ? null : config.changedProject ? 'Other project' : 'Synthetic project', projectId: config.projectless || config.unknownProject ? null : projectId }));
      session.rpc.request = async (method, params) => {
        if (method === 'thread/read') return { thread: params.threadId === 'chat' ? metadata : target };
        if (method === 'thread/turns/list') return { data: [{ id: config.wrongTail ? 'later' : 'turn', status: config.activeTail ? 'inProgress' : 'completed' }] };
        if (method !== 'thread/items/list') throw Error('Unexpected lifecycle read ' + method);
        itemReads++;
        if (config.loop || config.badCursor || config.twoPages && !params.cursor) return { data: [], nextCursor: config.badCursor ? { invalid: true } : 'page2' };
        if (config.largePage) return { data: Array.from({ length: 51 }, () => ({ id: 'other' })), nextCursor: null };
        return { data: [{ turnId: config.wrongTurn ? 'other' : 'turn', item: { id: config.missingItem ? 'absent' : input.messageId, type: config.userItem ? 'userMessage' : 'agentMessage' } }], nextCursor: null };
      };
      const refusal = () => { if (config.rejected) throw new HttpError(409, 'command_rejected', 'Synthetic refusal'); };
      session.rpc.createThread = async params => { writes.push({ method: 'thread/start', params }); refusal(); if (config.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); return structuredClone(result); };
      session.rpc.forkThread = async (threadId, lastTurnId) => { writes.push({ method: 'thread/fork', params: { threadId, lastTurnId, excludeTurns: true } }); refusal(); if (config.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); return structuredClone(result); };
      session.rpc.setThreadName = async (threadId, name) => { writes.push({ method: 'thread/name/set', params: { threadId, name } }); refusal(); if (!config.noReadback) (threadId === 'chat' ? metadata : target).name = name; if (config.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); };
      let expected, error;
      try { if (kind === 'rename') await source.renameThread('chat', input, 'epoch', async () => {}); else if (kind === 'create') expected = await source.createThread(input, 'epoch', async () => {}); else expected = await source.branchThread('chat', input, 'epoch', { dispatch: async () => { checkpoints.push({ kind: 'dispatch' }); }, created: async thread => { checkpoints.push({ kind: 'created', thread: structuredClone(thread) }); } }, known); }
      catch (e) { error = { status: e.status ?? 500, code: e.code ?? 'unexpected_error' }; }
      native.push({ route, kind, config, now, root, metadata: { ...metadata, name: 'Original 🌍\ud800' }, target, result, input, known, writes, checkpoints, itemReads, expected, error });
    }
  } finally { Date.now = savedNow; }
  const http = [];
  for (const kind of ['create', 'rename', 'branch']) {
    const base = kind === 'create' ? { operationId: op, projectId: 'p1' } : kind === 'rename' ? { operationId: op, name: 'Name 🌍\ud800' } : { operationId: op, turnId: 'turn', messageId: 'message\ud800' };
    const field = kind === 'create' ? 'projectId' : kind === 'rename' ? 'name' : 'messageId';
    const bodies = [base, Object.fromEntries(Object.entries(base).reverse()), { ...base, operationId: [op] }, { ...base, operationId: 'URN:UUID:' + op }, { ...base, extra: true }, {}, [], [base], null, 'text', { ...base, [field]: 42 }, { ...base, [field]: ['id'] }, { ...base, [field]: null }, { ...base, operationId: 'not-an-id' },
      ...(kind === 'rename' ? [' leading', 'trailing ', '\ufeffName', 'a\nb', 'a\u0085b', '🌍'.repeat(40), '🌍'.repeat(41), 'a'.repeat(160), 'a'.repeat(161)].map(name => ({ ...base, name })) : kind === 'create' ? [{ ...base, fromThreadId: 'chat' }, { ...base, fromThreadId: ['chat'] }, { ...base, fromThreadId: null }, { ...base, projectId: 'a'.repeat(129) }] : [{ ...base, turnId: 'bad.turn' }, { ...base, messageId: '🌍'.repeat(512) }, { ...base, messageId: '🌍'.repeat(513) }])];
    const configs = [...bodies.map(body => ({ body })), ...[8192, 8193].map(pad => ({ body: base, pad })), ...['known', 'unknown', 'generic', 'disabled', ...(kind === 'rename' ? ['confirmed', 'confirm-later'] : kind === 'branch' ? ['created-unknown', 'created-repair'] : [])].map(error => ({ body: base, error }))];
    for (const config of configs) {
      const home = path.join(directory, 'lifecycle-http-' + http.length); await mkdir(home, { recursive: true }); const calls = []; let name = 'Original';
      const adapter = new MockCodex(false); adapter.identity = async () => 'epoch'; for (const capability of ['createThreads', 'renameThreads', 'messageBranching']) adapter.capabilities[capability] = config.error !== 'disabled';
      const fail = () => { if (config.error === 'known') throw new HttpError(409, 'command_rejected', 'Synthetic refusal'); if (['unknown', 'confirmed', 'confirm-later'].includes(config.error)) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic missing acknowledgement'); if (config.error === 'generic') throw Error('Synthetic failure'); };
      adapter.createThread = async input => { calls.push({ method: 'create', input }); fail(); return { ...summary, title: 'New chat' }; };
      adapter.renameThread = async (id, input) => { calls.push({ method: 'rename', id, input }); if (config.error === 'confirmed') name = input.name; fail(); name = input.name; };
      adapter.threadName = async id => { calls.push({ method: 'name', id }); return name; };
      adapter.branchThread = async (id, input, epoch, hooks, known) => {
        calls.push({ method: 'branch', id, input, known: known ?? null }); fail();
        if (!known) { await hooks.dispatch(); if (config.error === 'created-unknown' || config.error === 'created-repair') { await hooks.created(summary); throw new HttpError(504, 'command_outcome_unknown', 'Synthetic setup failure'); } }
        if (config.error === 'created-unknown') throw new HttpError(504, 'command_outcome_unknown', 'Synthetic setup failure'); return summary;
      };
      const bff = await createBff({ adapter, stateDir: home, adminToken: 'synthetic-local-admin', maintenance: false });
      try {
        const enroll = await bff.auth.enrollment(), phone = await bff.auth.pair(enroll.secret, 'Synthetic phone', randomUUID(), bff.identity()); const url = kind === 'create' ? '/v1/threads' : '/v1/threads/chat/' + (kind === 'rename' ? 'name' : 'branch');
        const raw = JSON.stringify(config.body) + (config.pad ? ' '.repeat(config.pad - Buffer.byteLength(JSON.stringify(config.body))) : '');
        const post = () => bff.app.inject({ method: 'POST', url, headers: { authorization: 'Bearer ' + phone.accessToken, 'content-type': 'application/json' }, payload: raw });
        const first = await post(); if (config.error === 'confirm-later') name = base.name; const replay = await post();
        const valid = calls.find(call => call.input)?.input; const payload = valid ? kind === 'create' ? { kind: 'create', epoch: 'epoch', ...valid } : kind === 'rename' ? { kind: 'rename', epoch: 'epoch', thread: 'chat', ...valid } : { epoch: 'epoch', sourceId: 'chat', request: valid } : undefined;
        http.push({ kind, config: { error: config.error, pad: config.pad }, raw, status: first.statusCode, response: JSON.parse(first.body), replayStatus: replay.statusCode, replay: JSON.parse(replay.body), calls, ...(payload ? { payloadHash: revision(payload) } : {}) });
      } finally { await bff.app.close(); }
    }
  }
  await writeFile(path.join(directory, 'lifecycle-cases.json'), JSON.stringify({ native, http }));
}
