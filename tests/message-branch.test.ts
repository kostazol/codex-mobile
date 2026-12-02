import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import { projectTurn } from '#legacy-bff/codex/history-adapter';
import { projectTimeline } from '#legacy-bff/codex/timeline';

test('message branch is authenticated and durable replay cannot create a second chat', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-branch-'));
  const adapter = new MockCodex();
  Object.assign(adapter.capabilities, { messageBranching: true });
  let forks = 0;
  const thread = { id: 'branch-one', title: 'Branch', updatedAt: 1, phase: 'idle', queued: false, project: null };
  Object.assign(adapter, { branchThread: async (_id: string, _request: unknown, _epoch: string, hooks: any, known?: unknown) => {
    if (!known) { await hooks.dispatch(); forks++; await hooks.created(thread); }
    return thread;
  } });
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const payload = { operationId: randomUUID(), turnId: 'turn-1', messageId: 'answer-1' };
    const post = (body = payload, authenticated = true) => backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/branch', headers: authenticated ? headers : {}, payload: body });
    assert.equal((await post(payload, false)).statusCode, 401);
    const responses = await Promise.all(Array.from({ length: 3 }, () => post()));
    assert.ok(responses.every(response => response.statusCode === 201), 'An explicit branch action needs an authenticated endpoint');
    assert.ok(responses.every(response => response.json().status === 'accepted' && response.json().thread.id === thread.id));
    assert.equal(forks, 1);
    assert.equal((await post({ ...payload, turnId: 'other' })).statusCode, 409);
    assert.equal((await post({ ...payload, operationId: randomUUID(), cwd: '/phone' } as any)).statusCode, 400);
    await backend.app.close(); backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
    assert.equal((await post()).json().thread.id, thread.id); assert.equal(forks, 1);
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
  } finally { await backend.app.close(); await rm(directory, { recursive: true }); }
});

test('native message branch preserves the source and uses only the selected canonical boundary', async () => {
  const adapter = new ServerCodex('unused'), writes: string[] = [];
  const source = { id: 'source', name: 'Source', cwd: process.cwd(), projectId: 'project', status: { type: 'active' } };
  const child = { ...source, id: 'branch', forkedFromId: 'source', status: { type: 'idle' } };
  adapter.identity = async () => 'epoch'; adapter.rpc.start = async () => {};
  adapter.projectSource.decorate = async rows => rows.map(row => ({ ...row, projectId: 'project', project: 'Project' }));
  adapter.rpc.request = async (method, params: any) => {
    if (method === 'thread/read') return { thread: params.threadId === 'source' ? source : child };
    if (method === 'thread/items/list') { assert.equal(params.threadId, 'source'); assert.equal(params.turnId, 'earlier'); return { data: [{ turnId: 'earlier', item: { id: 'answer', type: 'agentMessage', text: 'Earlier answer' } }] }; }
    if (method === 'thread/turns/list') { assert.equal(params.threadId, 'branch'); return { data: [{ id: 'earlier', status: 'completed' }] }; }
    throw Error(`Unexpected read ${method}`);
  };
  adapter.rpc.forkThread = async (id, turnId) => { assert.equal(id, 'source'); assert.equal(turnId, 'earlier'); writes.push('fork'); return { thread: child, model: 'native-model', cwd: process.cwd(), reasoningEffort: 'low' }; };
  adapter.rpc.sessionCommand = async () => { throw Error('Branch creation must not resume or start a model turn'); };
  const hooks = { dispatch: async () => { writes.push('reserve'); }, created: async () => { writes.push('checkpoint'); } };
  const before = structuredClone(source);
  try {
    const request = { operationId: randomUUID(), turnId: 'earlier', messageId: 'answer' };
    const thread = await adapter.branchThread('source', request, 'epoch', hooks);
    assert.equal(thread.id, 'branch'); assert.equal(thread.projectId, 'project');
    assert.deepEqual(writes, ['reserve', 'fork', 'checkpoint']); assert.deepEqual(source, before);
    await adapter.branchThread('source', request, 'epoch', hooks, thread);
    assert.deepEqual(writes, ['reserve', 'fork', 'checkpoint']);
    await assert.rejects(adapter.branchThread('source', { ...request, messageId: 'invented' }, 'epoch', hooks), (e: any) => e.code === 'branch_boundary_unavailable');
    assert.deepEqual(writes, ['reserve', 'fork', 'checkpoint']);
    source.status.type = 'active';
  } finally { await adapter.close(); }
});

test('branch eligibility follows native message identity in summary and expanded history projections', () => {
  const source = { id: 'turn', status: 'completed', items: [{ id: 'request', type: 'userMessage', content: [] }, { id: 'answer', type: 'agentMessage', text: 'Answer' }, { type: 'agentMessage', text: 'No canonical identity' }] };
  const summary = projectTurn(source);
  assert.equal(summary.messages.find(message => message.id === 'answer')?.branchable, true);
  assert.ok(summary.messages.filter(message => message.id !== 'answer').every(message => !message.branchable));
  const timeline = projectTimeline('source', 'turn', source.items.slice(0, 2), null);
  assert.equal(timeline.events.find(event => event.kind === 'message' && event.message.id === 'answer')?.kind, 'message');
  assert.ok(timeline.events.some(event => event.kind === 'message' && event.message.branchable));
});

test('branched history retains inherited event IDs without an unavailable-turn gap', async () => {
  const adapter = new MockCodex();
  const original = await adapter.history('chat-03'); const turn = original.turns.at(-1)!;
  const source = await adapter.events('chat-03', turn.id);
  const branch = await adapter.branchThread('chat-03', { operationId: randomUUID(), turnId: turn.id, messageId: turn.messages.at(-1)!.id }, await adapter.identity(), { dispatch: async () => {}, created: async () => {} });
  const inherited = await adapter.events(branch.id, turn.id);
  assert.equal(inherited.threadId, branch.id); assert.equal(inherited.turnId, turn.id);
  assert.deepEqual(inherited.events, source.events);
});

test('branch creation retains a known destination before setup and never replays an unknown fork', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-branch-'));
  const adapter = new MockCodex(); Object.assign(adapter.capabilities, { messageBranching: true });
  let forks = 0, lost = true;
  const thread = { id: 'known-branch', title: 'Branch', updatedAt: 1, phase: 'idle', queued: false, project: null };
  Object.assign(adapter, { branchThread: async (_id: string, request: any, _epoch: string, hooks: any, known?: unknown) => {
    if (!known) { await hooks.dispatch(); forks++; if (request.messageId === 'lost') throw new HttpError(504, 'command_outcome_unknown', 'Lost fork ack'); await hooks.created(thread); }
    if (lost) throw Error('Readback unavailable');
    return thread;
  } });
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(); const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const post = (payload: object) => backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/branch', headers: { authorization: `Bearer ${session.accessToken}` }, payload });
    const payload = { operationId: randomUUID(), turnId: 'turn-1', messageId: 'answer-1' };
    const first = (await post(payload)).json(); assert.equal(first.status, 'uncertain'); assert.equal(first.thread.id, thread.id);
    lost = false;
    assert.equal((await post(payload)).json().status, 'accepted'); assert.equal(forks, 1);
    const unknown = { ...payload, operationId: randomUUID(), messageId: 'lost' };
    assert.equal((await post(unknown)).json().status, 'uncertain');
    assert.equal((await post(unknown)).json().status, 'uncertain'); assert.equal(forks, 2);
  } finally { await backend.app.close(); await rm(directory, { recursive: true }); }
});
