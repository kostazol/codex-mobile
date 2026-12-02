import test from 'node:test';
import assert from 'node:assert/strict';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { randomUUID } from 'node:crypto';
import { pendingConfirmation } from '#legacy-bff/codex/pending-inputs';
import { StatusFrames } from '#legacy-bff/codex/stream';
import { patchStatus } from '#legacy-bff/codex/ipc';
import { DesktopStatus } from '#legacy-bff/codex/ipc';
import net from 'node:net';
import { mkdtemp, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { createBff } from '#legacy-bff/server';

function fixture() {
  const adapter = new RealCodex('unused'), commands: unknown[] = [];
  const request = { id: 37, method: 'mcpServer/elicitation/request', params: { threadId: 'chat', turnId: 'active', serverName: 'node_repl', mode: 'form', message: 'Allow access to Example Browser?', requestedSchema: { type: 'object', properties: {} }, _meta: { codex_approval_kind: 'mcp_tool_call', connector_name: 'Computer use', tool_params_display: [{ display_name: 'App', name: 'app', value: 'Example Browser' }] } } };
  const pending = { owner: 'owner', revision: 1, requests: [request] };
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.identity = async () => 'epoch';
  (adapter as any).epoch = 'epoch';
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', activeTurnId: 'active', settings: { resumeState: 'resumed' } });
  (adapter.status as any).pendingInputs = async () => pending;
  (adapter.status as any).replyMcpElicitation = async (...args: unknown[]) => { commands.push(args); pending.requests = []; };
  adapter.rpc.request = async (method: string) => {
    if (method === 'thread/read') return { thread: { id: 'chat' } };
    if (method === 'thread/turns/list') return { data: [{ id: 'active', status: 'interrupted', items: [] }] };
    if (method === 'thread/items/list') return { data: [] };
    throw Error('No other source read is expected');
  };
  adapter.send = async () => { throw Error('An approval must never be sent as a chat message'); };
  return { adapter, pending, request, commands };
}

test('a live MCP confirmation is visible even when persisted history contains no question', async () => {
  const { adapter, commands } = fixture();
  try {
    const page = await adapter.questions('chat');
    assert.equal(page.questions.length, 1, 'Waiting MCP input must reach the existing native form');
    assert.match(page.questions[0]!.question, /Allow access to Example Browser/);
    assert.deepEqual(page.questions[0]!.options, ['Allow once', 'Decline']);
    assert.equal(page.canAnswer, true); assert.equal(commands.length, 0);
  } finally { await adapter.close(); }
});

test('blocking live consent is answerable before a persisted turn exists', async () => {
  const { adapter } = fixture();
  adapter.rpc.request = async method => {
    if (method === 'thread/read') return { thread: { id: 'chat' } };
    if (method === 'thread/turns/list') return { data: [] };
    throw Error('A blocking confirmation must not need transcript pages');
  };
  try { const page = await adapter.questions('chat'); assert.equal(page.questions.length, 1); assert.equal(page.canAnswer, true); }
  finally { await adapter.close(); }
});

for (const choice of ['Allow once', 'Decline']) test(`explicit ${choice} uses only the exact owner elicitation response`, async () => {
  const { adapter, commands, pending } = fixture();
  try {
    const q = (await adapter.questions('chat')).questions[0]!;
    await adapter.answer('chat', { operationId: randomUUID(), questionId: q.id, turnId: q.turnId, answer: choice });
    assert.deepEqual(commands, [['owner', 'chat', 37, { action: choice === 'Allow once' ? 'accept' : 'decline', content: choice === 'Allow once' ? {} : null, _meta: null }]]);
    assert.equal(pending.requests.length, 0);
    assert.equal((await adapter.questions('chat')).questions.length, 0);
  } finally { await adapter.close(); }
});

test('changed request, source, owner, turn and arbitrary text cannot approve anything', async () => {
  for (const change of ['removed', 'message', 'owner', 'turn', 'text', 'source']) {
    const { adapter, pending, request, commands } = fixture();
    try {
      const q = (await adapter.questions('chat')).questions[0]!;
      if (change === 'removed') pending.requests = [];
      if (change === 'message') request.params.message = 'A changed request';
      if (change === 'owner') pending.owner = 'other';
      let identities = 0;
      if (change === 'source') adapter.identity = async () => ++identities === 1 ? 'epoch' : 'other';
      await assert.rejects(adapter.answer('chat', { operationId: randomUUID(), questionId: q.id, turnId: change === 'turn' ? 'other' : q.turnId, answer: change === 'text' ? 'yes' : 'Allow once' }));
      assert.equal(commands.length, 0, change);
    } finally { await adapter.close(); }
  }
});

test('nonempty schemas, verification, unknown metadata and shortened display never become simple consent', () => {
  const { request } = fixture();
  assert.ok(pendingConfirmation('chat', 'epoch', 'owner', request));
  for (const modify of [
    (r: any) => { r.params.requestedSchema.properties = { password: {} }; },
    (r: any) => { r.params.requestedSchema.oneOf = []; },
    (r: any) => { r.params.mode = 'openai/userVerification'; },
    (r: any) => { r.params._meta.codex_approval_kind = 'browser_auth'; },
    (r: any) => { r.params._meta.tool_params_display[0].value = 'x'.repeat(513); },
    (r: any) => { r.params.threadId = 'other'; },
  ]) { const r = structuredClone(request); modify(r); assert.equal(pendingConfirmation('chat', 'epoch', 'owner', r), null); }
});

test('stream retains only confirmation display fields and request patches invalidate those fields', async () => {
  const { request } = fixture();
  const raw: any = structuredClone(request); raw.params._meta.tool_params = { token: 'PRIVATE TOOL ARGUMENT' }; raw.params._meta.ambient = { instructions: 'PRIVATE INSTRUCTIONS' };
  let received: any;
  const frames = new StatusFrames(value => { received = value; });
  const message = { type: 'broadcast', method: 'thread-stream-state-changed', version: 11, params: { conversationId: 'chat', hostId: 'local', change: { type: 'snapshot', revision: 1, conversationState: { resumeState: 'resumed', requests: [raw], turns: [{ turnId: 'active', status: 'inProgress', items: [{ text: 'PRIVATE TRANSCRIPT'.repeat(100000) }] }] } } } };
  const bytes = Buffer.from(JSON.stringify(message)), header = Buffer.alloc(4); header.writeUInt32LE(bytes.length);
  await frames.feed(Buffer.concat([header, bytes]));
  const encoded = JSON.stringify(received); assert.ok(encoded.length < 10000); assert.ok(!encoded.includes('PRIVATE'));
  assert.equal(received.params.change.conversationState.requests[0].method, request.method);
  const updated = patchStatus({ requests: [request] }, [{ op: 'replace', path: ['requests', 0, 'params', 'message'], value: 'changed' }]);
  assert.deepEqual(updated.requests, [{}]);
  raw.params.requestedSchema.properties.password = { description: 'SECRET' };
  const next = { ...message, params: { ...message.params, change: { ...message.params.change, conversationState: { requests: [raw] } } } };
  const nextBytes = Buffer.from(JSON.stringify(next)), nextHeader = Buffer.alloc(4); nextHeader.writeUInt32LE(nextBytes.length);
  await frames.feed(Buffer.concat([nextHeader, nextBytes]));
  assert.equal(pendingConfirmation('chat', 'epoch', 'owner', received.params.change.conversationState.requests[0]), null);
  raw.params.requestedSchema.properties = JSON.parse('{"__proto__":{}}');
  const unsafeBytes = Buffer.from(JSON.stringify(next)), unsafeHeader = Buffer.alloc(4); unsafeHeader.writeUInt32LE(unsafeBytes.length);
  await frames.feed(Buffer.concat([unsafeHeader, unsafeBytes]));
  assert.equal(pendingConfirmation('chat', 'epoch', 'owner', received.params.change.conversationState.requests[0]), null, 'Rejected field names must not turn a nonempty form into empty consent');
});

async function peerFixture() {
  const { adapter, request } = fixture();
  let requests = [request], revision = 0; const replies: any[] = [], sockets = new Set<net.Socket>();
  const send = (socket: net.Socket, message: unknown) => { const data = Buffer.from(JSON.stringify(message)), header = Buffer.alloc(4); header.writeUInt32LE(data.length); socket.write(Buffer.concat([header, data])); };
  const server = net.createServer(socket => {
    sockets.add(socket); socket.on('error', () => {}); socket.on('close', () => sockets.delete(socket)); let buffer = Buffer.alloc(0);
    socket.on('data', chunk => {
      buffer = Buffer.concat([buffer, chunk]);
      while (buffer.length >= 4 && buffer.length >= buffer.readUInt32LE(0) + 4) {
        const size = buffer.readUInt32LE(0), message = JSON.parse(buffer.subarray(4, 4 + size).toString()); buffer = buffer.subarray(4 + size);
        const ok = (result: unknown) => send(socket, { type: 'response', requestId: message.requestId, method: message.method, resultType: 'success', result });
        if (message.method === 'initialize') ok({ clientId: 'observer' });
        else if (message.method === 'thread-owner-discovery') send(socket, { type: 'response', requestId: message.requestId, resultType: 'success', handledByClientId: 'owner', result: {} });
        else if (message.method === 'thread-follower-read-model-settings') ok({ settings: { resumeState: 'resumed', model: 'synthetic', reasoningEffort: 'low' } });
        else if (message.method === 'thread-stream-following-changed' && message.params.following) send(socket, { type: 'broadcast', sourceClientId: 'owner', method: 'thread-stream-state-changed', version: 11, params: { hostId: 'local', conversationId: 'chat', change: { type: 'snapshot', revision: ++revision, conversationState: { resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, requests, turns: [{ turnId: 'active', status: 'inProgress' }] } } } });
        else if (message.method === 'thread-follower-submit-mcp-server-elicitation-response') {
          replies.push(message); requests = []; ok({ ok: true });
        }
      }
    });
  });
  await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve));
  const status = new DesktopStatus({ host: '127.0.0.1', port: (server.address() as net.AddressInfo).port });
  (adapter as any).status = status;
  await status.connect(); status.track({ id: 'chat', title: 'Synthetic', phase: 'waiting', updatedAt: 1, project: null, queued: false });
  return { adapter, status, replies, close: async () => { await adapter.close(); for (const socket of sockets) socket.destroy(); await new Promise<void>(resolve => server.close(() => resolve())); } };
}

test('authenticated HTTP and real synthetic IPC forward once with the original request ID and method version', async () => {
  const peer = await peerFixture(), directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-confirmation-'));
  const backend = await createBff({ adapter: peer.adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: 'Bearer ' + session.accessToken };
    const page = await backend.app.inject({ url: '/v1/threads/chat/questions', headers }); assert.equal(page.statusCode, 200);
    const question = page.json().questions[0]; assert.ok(question); assert.equal(peer.replies.length, 0);
    const payload = { operationId: randomUUID(), questionId: question.id, turnId: question.turnId, answer: 'Allow once' };
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads/chat/questions/respond', payload })).statusCode, 401);
    const reply = await backend.app.inject({ method: 'POST', url: '/v1/threads/chat/questions/respond', payload, headers });
    assert.equal(reply.statusCode, 200, reply.body); assert.equal(reply.json().status, 'accepted');
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads/chat/questions/respond', payload, headers })).statusCode, 200);
    assert.equal(peer.replies.length, 1);
    assert.equal(peer.replies[0].version, 1); assert.equal(peer.replies[0].targetClientId, 'owner');
    assert.deepEqual(peer.replies[0].params, { conversationId: 'chat', requestId: 37, response: { action: 'accept', content: {}, _meta: null } });
    assert.equal((await backend.app.inject({ url: '/v1/threads/chat/questions', headers })).json().questions.length, 0);
  } finally { await backend.app.close(); await peer.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-confirmation-'))); await rm(directory, { recursive: true }); }
});

test('revocation during fresh confirmation validation blocks dispatch', async () => {
  const peer = await peerFixture(), directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-confirmation-'));
  const backend = await createBff({ adapter: peer.adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  let release: (() => void) | undefined;
  try {
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: 'Bearer ' + session.accessToken };
    const question = (await backend.app.inject({ url: '/v1/threads/chat/questions', headers })).json().questions[0];
    const read = peer.status.pendingInputs.bind(peer.status); let entered: (() => void) | undefined;
    const started = new Promise<void>(resolve => { entered = resolve; });
    peer.status.pendingInputs = async (id, fresh) => { const result = await read(id, fresh); if (fresh) await new Promise<void>(resolve => { release = resolve; entered!(); }); return result; };
    const response = backend.app.inject({ method: 'POST', url: '/v1/threads/chat/questions/respond', headers, payload: { operationId: randomUUID(), questionId: question.id, turnId: question.turnId, answer: 'Allow once' } });
    await started; await backend.auth.revoke(session.deviceId); release!();
    assert.equal((await response).statusCode, 401); assert.equal(peer.replies.length, 0);
  } finally { release?.(); await backend.app.close(); await peer.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-confirmation-'))); await rm(directory, { recursive: true }); }
});
