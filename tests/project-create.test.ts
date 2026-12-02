import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import { DesktopCodex } from '#legacy-bff/codex/desktop-adapter';
import { StorageRecoverySource } from '../scripts/storage-recovery-source.js';

test('synthetic acceptance source creates projectless chats without changing the frozen project oracle', async () => {
  const source = new StorageRecoverySource(); const epoch = await source.identity(); let dispatches = 0;
  try {
    const original = source.threads.find(row => row.projectId !== null)!;
    const before = structuredClone(original);
    const first = await source.createThread({ operationId: randomUUID(), projectless: true }, epoch, async () => { dispatches++; });
    assert.equal(first.projectId, null); assert.equal(first.project, null);
    assert.deepEqual((await source.history(first.id)).turns, []);
    const second = await source.createThread({ operationId: randomUUID(), projectless: true, fromThreadId: first.id }, epoch, async () => { dispatches++; });
    assert.notEqual(first.id, second.id); assert.equal(second.projectId, null); assert.equal(second.project, null);
    const filtered = await source.list(undefined, { projectless: true });
    assert.ok(filtered.recent.some(row => row.id === first.id)); assert.ok(filtered.recent.some(row => row.id === second.id));
    await assert.rejects(source.createThread({ operationId: randomUUID(), projectless: true, fromThreadId: original.id }, epoch, async () => { dispatches++; }), { code: 'project_changed' });
    assert.equal(dispatches, 2); assert.deepEqual(original, before);
    const projectChat = await source.createThread({ operationId: randomUUID(), projectId: original.projectId! }, epoch, async () => { dispatches++; });
    assert.equal(projectChat.projectId, original.projectId); assert.equal(dispatches, 3);
  } finally { await source.close(); }
});

test('project chat creation is authenticated, idempotent and retains its project after replay/restart', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-project-create-'));
  const adapter = new MockCodex();
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` }, payload = { operationId: randomUUID(), projectId: 'project-alpha' };
    const created = await backend.app.inject({ method: 'POST', url: '/v1/threads', headers, payload });
    assert.equal(created.statusCode, 201, 'The project browser needs an explicit create-chat endpoint');
    const result = created.json(); assert.equal(result.status, 'accepted'); assert.equal(result.action, 'create');
    assert.equal(result.thread.projectId, 'project-alpha'); assert.ok(result.thread.id);
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads', payload: { ...payload, operationId: randomUUID() } })).statusCode, 401);
    const repeated = await Promise.all(Array.from({ length: 4 }, () => backend.app.inject({ method: 'POST', url: '/v1/threads', headers, payload })));
    assert.ok(repeated.every(response => response.statusCode === 201 && response.json().thread.id === result.thread.id));
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads', headers, payload: { ...payload, projectId: 'project-beta' } })).statusCode, 409);
    const folder = await backend.app.inject({ url: '/v1/threads?projectId=project-alpha', headers });
    assert.ok([...folder.json().recent, ...folder.json().priority].some(row => row.id === result.thread.id));
    const empty = await backend.app.inject({ url: `/v1/threads/${result.thread.id}/turns`, headers });
    assert.equal(empty.json().turns.length, 0);
    await backend.app.close(); backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
    const recovered = await backend.app.inject({ method: 'POST', url: '/v1/threads', headers, payload });
    assert.equal(recovered.statusCode, 201); assert.equal(recovered.json().thread.id, result.thread.id);
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
    assert.equal(adapter.createdThreads.size, 1);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-project-create-'))); await rm(directory, { recursive: true }); }
});

test('creation checks project context and retains uncertain native outcomes without dispatching again', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-project-create-'));
  const adapter = new MockCodex(); let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const post = (payload: object) => backend.app.inject({ method: 'POST', url: '/v1/threads', headers, payload });
    assert.equal((await post({ operationId: randomUUID(), projectId: 'project-alpha', cwd: '/phone-supplied' })).statusCode, 400);
    assert.equal((await post({ operationId: randomUUID(), projectId: 'project-beta', fromThreadId: 'chat-03' })).statusCode, 409);
    assert.equal((await post({ operationId: randomUUID(), projectId: 'absent' })).statusCode, 404);
    assert.equal(adapter.createdThreads.size, 0);
    let dispatched = 0;
    adapter.createThread = async (_input, _epoch, check) => { await check(); dispatched++; throw new HttpError(504, 'command_outcome_unknown', 'Lost native acknowledgement'); };
    const payload = { operationId: randomUUID(), projectId: 'project-alpha' };
    assert.equal((await post(payload)).json().status, 'uncertain');
    assert.equal((await post(payload)).json().status, 'uncertain'); assert.equal(dispatched, 1);
    await backend.app.close(); backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
    assert.equal((await post(payload)).json().status, 'uncertain'); assert.equal(dispatched, 1);
    assert.equal((await post({ ...payload, projectId: 'project-beta' })).statusCode, 409);
  } finally { await backend.app.close(); await rm(directory, { recursive: true }); }
});

test('native creation uses trusted roots, materializes its empty rollout and sends the first input', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-project-create-'));
  const file = path.join(directory, 'projects.json');
  await writeFile(file, JSON.stringify({ 'local-projects': {}, 'thread-project-assignments': {} }));
  const adapter = new ServerCodex('unused', file), writes: string[] = [];
  adapter.rpc.start = async () => {};
  const thread = { id: 'created', name: 'New chat', preview: '', projectId: 'project', cwd: directory, model: 'test-model', reasoningEffort: 'low', status: { type: 'idle' } };
  adapter.rpc.request = async (method, params: any) => {
    if (method === 'account/read') return { account: { type: 'chatgpt', id: 'synthetic' } };
    if (method === 'project/list') return { data: [{ id: 'project', name: 'Project' }] };
    if (method === 'project/read') return { project: { id: 'project', name: 'Project', roots: [{ path: directory }] } };
    if (method === 'thread/read') return { thread: params.threadId === 'old' ? { ...thread, id: 'old', projectId: 'another' } : thread };
    if (method === 'thread/loaded/list') return { data: ['created'] };
    if (method === 'model/list') return { data: [{ model: 'test-model', supportedReasoningEfforts: [{ reasoningEffort: 'low' }], defaultReasoningEffort: 'low' }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    throw Error(`Unexpected read: ${method}`);
  };
  adapter.rpc.createThread = async params => {
    writes.push('thread/start'); assert.equal(params.projectId, 'project'); assert.equal(path.resolve(params.cwd).toLowerCase(), path.resolve(directory).toLowerCase());
    assert.deepEqual(params.runtimeWorkspaceRoots, [directory]); assert.deepEqual(Object.keys(params).sort(), ['cwd', 'projectId', 'runtimeWorkspaceRoots']);
    return { thread, model: 'test-model', reasoningEffort: 'low', cwd: directory, approvalPolicy: 'on-request', sandbox: { type: 'workspaceWrite' } };
  };
  adapter.rpc.sessionCommand = async method => { writes.push(method); if (method === 'thread/resume') return { thread, model: 'test-model', reasoningEffort: 'low', cwd: directory }; assert.equal(method, 'turn/start'); return { turn: { id: 'first-turn' } }; };
  adapter.rpc.setThreadName = async (id, name) => { assert.equal(id, 'created'); writes.push('thread/name/set'); thread.name = name; return {}; };
  try {
    const epoch = await adapter.identity(), input = { operationId: randomUUID(), projectId: 'project' }; let checked = 0;
    await assert.rejects(adapter.createThread({ ...input, fromThreadId: 'old' }, epoch, async () => {}), (e: any) => e.code === 'project_changed');
    await assert.rejects(adapter.createThread(input, epoch, async () => { throw new HttpError(401, 'revoked', 'Revoked'); })); assert.deepEqual(writes, []);
    const created = await adapter.createThread(input, epoch, async () => { checked++; });
    assert.equal(created.projectId, 'project'); assert.equal(checked, 2); assert.deepEqual(writes, ['thread/start', 'thread/name/set']);
    assert.equal(await adapter.send(created.id, { operationId: randomUUID(), text: 'First message', model: 'test-model', effort: 'low', pluginIds: [], attachmentIds: [] }, [], epoch), 'send');
    assert.deepEqual(writes, ['thread/start', 'thread/name/set', 'thread/resume', 'turn/start', 'thread/name/set']); assert.equal(thread.name, 'First message');
  } finally { await adapter.close(); await rm(directory, { recursive: true }); }
});

test('creating from a previously opened project immediately invalidates the Desktop project list snapshot', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-project-create-')), file = path.join(directory, 'projects.json');
  await writeFile(file, JSON.stringify({ 'local-projects': {}, 'thread-project-assignments': {} }));
  const adapter = new DesktopCodex('unused', file), rows = [{ id: 'old', name: 'Old', updatedAt: 1, projectId: 'project' }];
  adapter.identity = async () => 'epoch'; adapter.rpc.start = async () => {};
  adapter.rpc.request = async method => method === 'project/list' ? { data: [{ id: 'project', name: 'Project' }] } : { data: rows.map(row => ({ ...row })) };
  const created = { id: 'new', title: 'New chat', projectId: 'project', project: 'Project', updatedAt: 2000, phase: 'idle' as const, queued: false };
  adapter.sessions.createThread = async () => { rows.unshift({ id: 'new', name: 'New chat', updatedAt: 2, projectId: 'project' }); return created; };
  try {
    assert.deepEqual((await adapter.projectSource.filtered({ projectId: 'project' }, undefined, [])).recent.map(row => row.id), ['old']);
    await adapter.createThread({ operationId: randomUUID(), projectId: 'project' }, 'epoch', async () => {});
    assert.deepEqual((await adapter.projectSource.filtered({ projectId: 'project' }, undefined, [])).recent.map(row => row.id), ['new', 'old']);
  } finally { await adapter.close(); await rm(directory, { recursive: true }); }
});
