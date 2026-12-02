import { mkdir, writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

// Compare unchanged goal projection, native adapters, and complete Fastify admission.
export async function writeLegacyGoalFixtures(directory) {
  const { goalPage } = await import('../dist/legacy/services/bff/codex/goal.js');
  const { ServerCodex } = await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const { DesktopCodex } = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const { HttpError, revision } = await import('../dist/legacy/services/bff/domain.js');
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const base = { threadId: 'chat', objective: 'Synthetic goal 🌍\ud800', status: 'active', tokensUsed: 20, timeUsedSeconds: 10, tokenBudget: null, createdAt: 1 };
  let deep = 'opaque'; for (let level = 0; level < 70; level++) deep = { value: deep };
  const project = raw => { try { return { expected: goalPage('chat', raw) }; } catch (e) { return { error: { status: e.status, code: e.code } }; } };
  const sources = [{ goal: null }, {}, ...['active', 'paused', 'blocked', 'usageLimited', 'budgetLimited', 'complete'].map(status => ({ goal: { ...base, status } })),
    ...[{ threadId: 'other' }, { status: 'future' }, { tokensUsed: -1 }, { tokensUsed: 1.5 }, { timeUsedSeconds: null }, { tokenBudget: -1 }, { objective: 'Read the Codex goal objective file at C:/synthetic' }, { objective: 'g'.repeat(16001) }, { objective: '🌍'.repeat(4001) }, { createdAt: undefined }, { timeUsedSeconds: 999, tokensUsed: 999 }].map(fields => ({ goal: { ...base, ...fields } }))];
  sources.push({ goal: { ...base, createdAt: deep } });
  const projections = sources.map(source => ({ source, ...project(source) }));
  const native = [];
  const configs = [{ name: 'read', read: true }, ...['create', 'edit', 'pause', 'resume', 'remove'].map(action => ({ name: action, action, initial: action === 'create' ? null : { ...base, status: action === 'resume' ? 'blocked' : 'active' } })),
    { name: 'stale', action: 'edit', stale: true }, { name: 'race', action: 'edit', race: true }, { name: 'usage', action: 'edit', usage: true },
    { name: 'file-edit', action: 'edit', initial: { ...base, objective: 'Read the Codex goal objective file at C:/synthetic' } },
    { name: 'budget-resume', action: 'resume', initial: { ...base, status: 'budgetLimited' } }, { name: 'complete-pause', action: 'pause', initial: { ...base, status: 'complete' } },
    { name: 'existing-create', action: 'create' }, { name: 'empty-edit', action: 'edit', initial: null }, { name: 'lost-readback', action: 'pause', lostReadback: true },
    { name: 'reject', action: 'pause', reject: true }, { name: 'resume-in-use', action: 'pause', inUse: true }, { name: 'clear-unconfirmed', action: 'remove', noClear: true },
    { name: 'bom-trim', action: 'edit', objective: '\ufeff  Revised 🌍\ud800 \ufeff' }, { name: 'next-line-kept', action: 'edit', objective: '\u0085Revised\u0085' },
    { name: 'read-outage', action: 'pause', readFailure: true }, { name: 'read-invalid', action: 'pause', readInvalid: true }, { name: 'deep-control', action: 'pause', initial: { ...base, createdAt: deep } }];
  for (const route of ['session', 'desktop']) for (const config of configs) {
    const initial = Object.hasOwn(config, 'initial') ? config.initial : base; let current = structuredClone(initial), reads = 0;
    const session = new ServerCodex('synthetic-not-started'), source = route === 'desktop' ? new DesktopCodex('synthetic-not-started') : session;
    if (route === 'desktop') { source.sessions = session; source.route = async () => 'desktop'; }
    const metadata = { id: 'chat', name: 'Synthetic', cwd: directory, status: { type: 'idle' } }, writes = [];
    for (const instance of [source, session]) {
      instance.start = async () => {}; instance.identity = async () => 'epoch'; instance.epoch = 'epoch';
      instance.rpc.request = async method => { if (method === 'thread/read') return { thread: metadata }; if (method !== 'thread/goal/get') throw Error('Unexpected goal read'); reads++; if (config.readFailure) throw new HttpError(503, 'codex_read_failed', 'Synthetic read failure'); if (config.readInvalid) return {}; if (config.lostReadback && reads > 2) throw Error('Synthetic missing readback'); return { goal: structuredClone(current) }; };
    }
    session.rpc.sessionCommand = async (method, params) => { writes.push({ method, params }); if (config.inUse) throw new HttpError(409, 'session_in_use', 'Synthetic writer'); if (config.race) current = { ...current, objective: 'Concurrent edit' }; if (config.usage) current = { ...current, tokensUsed: 1000, timeUsedSeconds: 40 }; return { thread: metadata, model: 'm' }; };
    session.rpc.goalCommand = async (kind, params) => { writes.push({ method: 'thread/goal/' + kind, params }); if (config.reject) throw new HttpError(409, 'command_rejected', 'Synthetic refusal'); if (kind === 'clear') { if (!config.noClear) current = null; return { cleared: !config.noClear }; } current = { ...(current ?? base), ...params }; return { goal: structuredClone(current) }; };
    const input = { operationId: '00000000-0000-4000-8000-000000000001', expectedRevision: config.stale ? 'stale' : goalPage('chat', { goal: initial }).revision, action: config.action ?? 'pause', ...(config.action === 'edit' || config.action === 'create' ? { objective: config.objective ?? '  Revised 🌍\ud800  ' } : {}) };
    let expected, error;
    try { if (config.read) expected = await source.goal('chat'); else await source.mutateGoal('chat', input, 'epoch'); }
    catch (e) { error = { status: e.status ?? 500, code: e.code ?? 'unexpected_error' }; }
    native.push({ route, config, initial, input, metadata, expected, error, writes, final: current, goalReads: reads });
  }
  const http = [], op = '00000000-0000-4000-8000-000000000001';
  const request = { operationId: op, expectedRevision: 'revision', action: 'edit', objective: ' Revised 🌍\ud800 ' };
  const bodies = [request, { objective: request.objective, action: 'edit', expectedRevision: 'revision', operationId: op }, ...['create', 'pause', 'resume', 'remove'].map(action => ({ operationId: op, expectedRevision: 'revision', action, ...(action === 'create' ? { objective: 'New goal' } : {}) })),
    { ...request, extra: true }, { ...request, action: 'pause' }, { ...request, objective: null }, { ...request, objective: ['a'] }, { ...request, objective: 42 }, { ...request, objective: '' }, { ...request, objective: '\ufeff ' }, { ...request, objective: '\u0085' }, { ...request, objective: '🌍'.repeat(4000) }, { ...request, objective: '🌍'.repeat(4001) }, { ...request, expectedRevision: ['rev'] }, { ...request, expectedRevision: 42 }, { ...request, expectedRevision: '🌍'.repeat(128) }, { ...request, expectedRevision: '🌍'.repeat(129) }, { ...request, operationId: [op] }, { ...request, operationId: 'URN:UUID:' + op }, { ...request, action: ['edit'] }, { ...request, action: 'future' }, {}, [], [request]];
  const cases = [...bodies.map(body => ({ body })), { body: request, error: 'known' }, { body: request, error: 'unknown' }, { body: request, error: 'generic' }];
  for (const config of cases) {
    const stateDir = path.join(directory, 'goal-http-' + http.length); await mkdir(stateDir, { recursive: true }); const delivered = [];
    const adapter = new MockCodex(false); adapter.identity = async () => 'epoch';
    adapter.mutateGoal = async (id, input) => { delivered.push({ id, input: structuredClone(input) }); if (config.error === 'known') throw new HttpError(409, 'goal_conflict', 'Synthetic conflict'); if (config.error === 'unknown') throw new HttpError(504, 'command_outcome_unknown', 'Synthetic missing acknowledgement'); if (config.error) throw Error('Synthetic failure'); };
    const bff = await createBff({ adapter, stateDir, adminToken: 'synthetic-local-admin', maintenance: false });
    try {
      const enroll = await bff.auth.enrollment(), phone = await bff.auth.pair(enroll.secret, 'Synthetic phone', randomUUID(), bff.identity());
      const inject = () => bff.app.inject({ method: 'POST', url: '/v1/threads/chat/goal', headers: { authorization: 'Bearer ' + phone.accessToken }, payload: config.body });
      const first = await inject(), replay = await inject();
      http.push({ raw: JSON.stringify(config.body), config: { error: config.error }, status: first.statusCode, response: JSON.parse(first.body), replayStatus: replay.statusCode, replay: JSON.parse(replay.body), delivered, ...(delivered.length ? { payloadHash: revision({ thread: 'chat', kind: 'goal', ...delivered[0].input }) } : {}) });
    } finally { await bff.app.close(); }
  }
  await writeFile(path.join(directory, 'goal-cases.json'), JSON.stringify({ projections, native, http }));
}
