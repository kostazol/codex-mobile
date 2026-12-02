import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { MockCodex } from '#legacy-bff/mock';
import { createBff } from '#legacy-bff/server';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { decodeSubagentCursor, isSubagent, parentThreadId, projectSubagents, refuseSubagent } from '#legacy-bff/codex/subagents';
import { subagentPageSchema } from '../contracts/schemas.js';
import { Ajv } from 'ajv';

const nativeChild = (id = 'child', parent = 'parent') => ({ id, parentThreadId: parent, source: { subAgent: { thread_spawn: { parent_thread_id: parent, agent_path: `/root/${id}`, agent_nickname: 'Synthetic agent', agent_role: 'Review', depth: 1 } } }, updatedAt: 1700000000, name: null, preview: 'Private task body must not replace nickname', status: { type: 'notLoaded' } });

test('subagent navigation has authenticated direct-child lists, readable history and no child commands', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-subagents-'));
  const adapter = new MockCodex(), backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    assert.equal((await backend.app.inject('/v1/threads/chat-01/subagents')).statusCode, 401);
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const result = await backend.app.inject({ url: '/v1/threads/chat-01/subagents', headers });
    assert.equal(result.statusCode, 200); const page = result.json();
    assert.equal(new Ajv().validate(subagentPageSchema, page), true);
    assert.equal(page.parentThreadId, null); assert.deepEqual(page.agents.map((a: any) => a.id), ['agent-design', 'agent-tests', 'agent-docs']);
    assert.ok(page.agents.every((a: any) => a.readOnly && a.parentThreadId === 'chat-01'));
    assert.equal((await backend.app.inject({ url: '/v1/threads/agent-design/subagents', headers })).json().agents[0].id, 'agent-design-review');
    assert.equal((await backend.app.inject({ url: '/v1/threads/agent-design/turns', headers })).statusCode, 200);
    assert.equal((await backend.app.inject({ url: '/v1/threads/agent-design/composer', headers })).json().canSend, false);
    const send = await backend.app.inject({ method: 'POST', url: '/v1/threads/agent-design/messages', headers, payload: { operationId: randomUUID(), text: 'No write', model: null, effort: null, pluginIds: [], attachmentIds: [] } });
    assert.equal(send.statusCode, 409); assert.equal(send.json().error, 'subagent_read_only');
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads/agent-design/stop', headers, payload: { operationId: randomUUID() } })).statusCode, 409);
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
    assert.equal((await backend.app.inject({ url: '/v1/threads/chat-01/subagents', headers: { ...headers, 'if-none-match': result.headers.etag! } })).statusCode, 304);
    const original = adapter.subagents.bind(adapter);
    adapter.subagents = async (...args) => { const page = await original(...args); adapter.epoch = 'changed-account'; return page; };
    assert.equal((await backend.app.inject({ url: '/v1/threads/chat-01/subagents', headers: { ...headers, 'if-none-match': result.headers.etag! } })).statusCode, 409);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-subagents-'))); await rm(directory, { recursive: true }); }
});

test('native parent filters and cursors yield direct children without watching or reading their transcripts', async () => {
  const adapter = new RealCodex('unused'), reads: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.track = () => { throw new Error('Discovery must not subscribe to child transcript snapshots'); };
  adapter.status.ownerSettings = async () => { throw new Error('Discovery must not acquire child owner snapshots'); };
  adapter.rpc.request = async (method, params: any) => {
    reads.push({ method, params });
    if (method === 'thread/read') return { thread: { id: params.threadId, source: 'vscode', threadSource: 'user' } };
    assert.equal(method, 'thread/list'); assert.equal(params.parentThreadId, 'parent'); assert.equal(params.limit, 20); assert.equal(params.useStateDbOnly, true); assert.deepEqual(params.sourceKinds, ['subAgentThreadSpawn']);
    return { data: [nativeChild(params.cursor ? 'child-next' : 'child')], nextCursor: params.cursor ? null : 'source-next' };
  };
  try {
    const first = await adapter.subagents('parent'); assert.equal(first.agents[0]!.phase, 'unknown'); assert.equal(first.truncated, true);
    assert.equal(first.agents[0]!.title, 'Synthetic agent'); assert.ok(!JSON.stringify(first).includes('Private task body'));
    assert.equal(decodeSubagentCursor('parent', first.nextCursor!), 'source-next');
    assert.deepEqual((await adapter.subagents('parent')).agents, first.agents); assert.equal(reads.length, 2);
    const next = await adapter.subagents('parent', first.nextCursor!); assert.equal(next.agents[0]!.id, 'child-next'); assert.equal(next.nextCursor, null);
    await assert.rejects(adapter.subagents('other-parent', first.nextCursor!), (error: any) => error.code === 'invalid_cursor');
    assert.equal(reads.length, 4); assert.ok(reads.every(r => ['thread/read', 'thread/list'].includes(r.method)));
  } finally { await adapter.close(); }
});

test('subagent relations are explicit and normal app-created chats and forks remain writable', () => {
  assert.equal(isSubagent({ id: 'normal', source: 'vscode', threadSource: 'agent_created_thread', parentThreadId: null }), false);
  assert.equal(isSubagent({ id: 'fork', source: 'vscode', forkedFromId: 'parent', parentThreadId: null }), false);
  assert.doesNotThrow(() => refuseSubagent({ id: 'fork', source: 'vscode', forkedFromId: 'parent' }));
  assert.equal(parentThreadId({ ...nativeChild(), parentThreadId: null }), 'parent');
  assert.throws(() => parentThreadId({ ...nativeChild(), parentThreadId: 'different' }), (error: any) => error.code === 'subagent_source_invalid');
  assert.throws(() => projectSubagents('parent', { id: 'parent' }, { data: [nativeChild('other', 'other-parent')] }), (error: any) => error.code === 'subagent_source_invalid');
  assert.throws(() => projectSubagents('parent', { id: 'parent' }, { data: [{ ...nativeChild(), preview: 'x'.repeat(1048576) }] }), (error: any) => error.code === 'source_budget_exceeded');
  assert.throws(() => projectSubagents('parent', { id: 'parent' }, { data: Array.from({ length: 21 }, (_, i) => nativeChild(`child-${i}`)) }), (error: any) => error.code === 'source_budget_exceeded');
  const failed = projectSubagents('parent', { id: 'parent' }, { data: [{ ...nativeChild(), status: { type: 'systemError' } }] }); assert.equal(failed.agents[0]!.phase, 'unknown');
});

test('native subagent write controls fail before owner lookup while child history stays readable', async () => {
  const adapter = new RealCodex('unused'), reads: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => { throw new Error('Child writes must not reach owner discovery'); };
  adapter.status.command = async () => { assert.fail('Child writes must never dispatch'); };
  adapter.rpc.request = async (method, params: any) => {
    reads.push({ method, params });
    if (method === 'account/read') return { account: { id: 'synthetic', type: 'chatgpt' } };
    if (method === 'thread/read') return { thread: nativeChild(params.threadId) };
    if (method === 'model/list') return { data: [] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: 'completed', items: [{ id: 'a', type: 'agentMessage', text: 'Synthetic child result' }] }] };
    if (method === 'thread/items/list') return { data: [] };
    throw new Error('Unexpected method');
  };
  try {
    const options = await adapter.composer('child'); assert.equal(options.canSend, false); assert.equal(options.canStop, false); assert.match(options.unavailableReason!, /read-only/);
    const input = { operationId: randomUUID(), text: 'No write', model: null, effort: null, pluginIds: [], attachmentIds: [] };
    await assert.rejects(adapter.send('child', input, []), (error: any) => error.code === 'subagent_read_only');
    await assert.rejects(adapter.stop('child'), (error: any) => error.code === 'subagent_read_only');
    await assert.rejects(adapter.answer('child', { operationId: randomUUID(), questionId: 'q', turnId: 'turn', answer: 'No write' }), (error: any) => error.code === 'subagent_read_only');
    assert.equal((await adapter.questions('child')).canAnswer, false);
    assert.equal((await adapter.history('child')).turns[0]!.messages[0]!.text, 'Synthetic child result');
    assert.ok(reads.every(r => !['thread/resume', 'thread/start', 'thread/read-state'].includes(r.method)));
  } finally { await adapter.close(); }
});
