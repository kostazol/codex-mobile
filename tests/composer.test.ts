import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, rm, readdir } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import net from 'node:net';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { AttachmentStore, MAX_ATTACHMENT_BYTES } from '#legacy-bff/composer';
import { HttpError } from '#legacy-bff/domain';
import { DesktopStatus } from '#legacy-bff/codex/ipc';
import { RealCodex } from '#legacy-bff/codex/adapter';
import type { MessageRequest, Session } from '../contracts/types.js';
import { Ajv } from 'ajv';
import { composerSchema, attachmentSchema, commandSchema } from '../contracts/schemas.js';
const schema = new Ajv();

const message = (): MessageRequest => ({ operationId: randomUUID(), text: 'Synthetic private draft', model: 'example-fast', effort: 'high', mode: 'plan', pluginIds: ['example-tools@synthetic'], attachmentIds: [] });
async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-mobile-compose-'), directory = await mkdtemp(prefix);
  let adapter = new MockCodex(), backend = await createBff({ adapter, stateDir: directory, adminToken: 'pc-test', maintenance: false });
  const enrollment = await backend.auth.enrollment();
  const paired = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic Android', operationId: randomUUID() } });
  const session = paired.json<Session>(), headers = { authorization: `Bearer ${session.accessToken}` };
  return { directory, headers, session, get backend() { return backend; }, get adapter() { return adapter; },
    async restart() { await backend.app.close(); adapter = new MockCodex(); backend = await createBff({ adapter, stateDir: directory, adminToken: 'pc-test', maintenance: false }); },
    async close() { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); },
  };
}

test('composer routes require device auth and expose actual synthetic options', async () => {
  const f = await fixture(); try {
    for (const [method, url] of [['GET', '/v1/threads/chat-03/composer'], ['POST', '/v1/threads/chat-03/messages'], ['POST', '/v1/threads/chat-01/stop'], ['POST', '/v1/attachments']] as const) {
      const response = await f.backend.app.inject({ method, url }); assert.equal(response.statusCode, 401);
    }
    const options = await f.backend.app.inject({ url: '/v1/threads/chat-03/composer', headers: f.headers });
    assert.equal(options.statusCode, 200); assert.equal(options.json().canSend, true); assert.equal(options.json().canStop, false);
    assert.deepEqual(options.json().models[1].efforts, ['high', 'xhigh']);
    assert.equal(options.json().plugins[0].id, 'example-tools@synthetic');
    assert.equal(schema.validate(composerSchema, options.json()), true, JSON.stringify(schema.errors));
  } finally { await f.close(); }
});

test('duplicate command requests and restart preserve one owner action and reject changed payload', async () => {
  const f = await fixture(); try {
    const payload = message(), send = () => f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload });
    const replies = await Promise.all([send(), send()]);
    assert.ok(replies.every(r => r.statusCode === 200)); assert.equal(f.adapter.sent.length, 1); assert.equal(replies[0]!.json().status, 'accepted');
    assert.equal(schema.validate(commandSchema, replies[0]!.json()), true, JSON.stringify(schema.errors));
    assert.equal(f.adapter.sent[0]!.input.mode, 'plan'); assert.equal(f.adapter.sent[0]!.input.model, 'example-fast');
    await f.restart();
    assert.equal((await send()).json().status, 'accepted'); assert.equal(f.adapter.sent.length, 0);
    const changed = await f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload: { ...payload, text: 'different' } });
    assert.equal(changed.statusCode, 409); assert.equal(f.adapter.sent.length, 0);
    assert.ok(!(await readFile(path.join(f.directory, 'operations.json'), 'utf8')).includes(payload.text));
  } finally { await f.close(); }
});

test('lost owner acknowledgement stays uncertain across restart and never repeats the action', async () => {
  const f = await fixture(); try {
    let writes = 0;
    f.adapter.send = async () => { writes++; const error = new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); error.diagnostic = 'owner_transport'; throw error; };
    const payload = message(), send = () => f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload });
    assert.equal((await send()).json().status, 'uncertain'); assert.equal(writes, 1);
    assert.equal((await send()).json().status, 'uncertain'); assert.equal(writes, 1);
    await f.restart();
    assert.equal((await send()).json().status, 'uncertain'); assert.equal(f.adapter.sent.length, 0);
    assert.ok((await readFile(path.join(f.directory, 'operations.json'), 'utf8')).includes('owner_transport'));
  } finally { await f.close(); }
});

test('confirmed predispatch rejection is durable and never becomes a successful retry', async () => {
  const f = await fixture(); try {
    let attempts = 0;
    f.adapter.send = async () => { attempts++; throw new HttpError(422, 'command_rejected', 'Desktop rejected this message before sending.'); };
    const payload = message(), send = () => f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload });
    assert.equal((await send()).statusCode, 422); assert.equal((await send()).json().error, 'command_rejected'); assert.equal(attempts, 1);
    await f.restart(); assert.equal((await send()).statusCode, 422); assert.equal(f.adapter.sent.length, 0);
  } finally { await f.close(); }
});

test('stop is explicit, authenticated and deduplicated independently of message operations', async () => {
  const f = await fixture(); try {
    const payload = { operationId: randomUUID() }, request = () => f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-01/stop', headers: f.headers, payload });
    assert.equal((await request()).json().action, 'stop'); assert.equal((await request()).json().status, 'accepted');
    assert.equal(f.adapter.stopped.length, 1); assert.equal(f.adapter.threads[0]!.phase, 'idle');
    const conflict = await f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload: { ...message(), operationId: payload.operationId } });
    assert.equal(conflict.statusCode, 409); assert.equal(f.adapter.sent.length, 0);
  } finally { await f.close(); }
});

test('compact Desktop status without turns resolves the active ID read-only before offering stop', async () => {
  const adapter = new RealCodex('unused-test-executable'), reads: { method: string; params: any }[] = [], commands: any[] = [];
  let phase: 'idle' | 'running' | 'waiting' = 'idle', turnStatus = 'inProgress';
  adapter.rpc.start = async () => {};
  adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'synthetic-owner', settings: { model: 'example-fast', reasoningEffort: 'medium', resumeState: 'resumed' }, mode: 'default' });
  adapter.status.observed = () => [{ id: 'synthetic', title: 'Synthetic', phase, project: null, queued: false, updatedAt: 1 }];
  adapter.status.command = async (owner, method, params) => { commands.push({ owner, method, params }); };
  adapter.rpc.request = async (method, params: any = {}) => {
    reads.push({ method, params });
    if (method === 'account/read') return { account: { id: 'synthetic-account', type: 'chatgpt' } };
    if (method === 'model/list') return { data: [{ model: 'example-fast', displayName: 'Example', supportedReasoningEfforts: [{ reasoningEffort: 'medium' }], defaultReasoningEffort: 'medium' }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'thread/read') return { thread: { id: 'synthetic' } };
    if (method === 'thread/turns/list') return { data: [{ id: 'actual-active-turn', status: turnStatus }] };
    throw new Error('Unexpected read method');
  };
  try {
    const options = await adapter.composer('synthetic'); assert.equal(options.canStop, true);
    await adapter.stop('synthetic'); assert.equal(commands.length, 1);
    assert.equal(commands[0].params.expectedTurnId, 'actual-active-turn'); assert.equal(commands[0].owner, 'synthetic-owner');
    // An independent app-server reports externally owned active turns interrupted.
    phase = 'running'; turnStatus = 'interrupted';
    assert.equal((await adapter.composer('synthetic')).canStop, true);
    await adapter.stop('synthetic'); assert.equal(commands.length, 2);
    assert.equal(commands[1].params.expectedTurnId, 'actual-active-turn');
    phase = 'waiting';
    assert.equal((await adapter.composer('synthetic')).canStop, true);
    await adapter.stop('synthetic'); assert.equal(commands.length, 3);
    assert.equal(commands[2].params.expectedTurnId, 'actual-active-turn');
    phase = 'idle';
    assert.equal((await adapter.composer('synthetic')).canStop, false);
    await assert.rejects(adapter.stop('synthetic'), (error: any) => error.code === 'no_active_turn');
    assert.equal(commands.length, 3);
    const lookup = reads.find(r => r.method === 'thread/turns/list'); assert.equal(lookup?.params.limit, 1); assert.equal(lookup?.params.itemsView, 'summary');
    assert.ok(reads.every(r => !['thread/resume', 'thread/start', 'thread/read-state'].includes(r.method)));
  } finally { await adapter.close(); }
});

test('ordinary user chats do not force unsupported optional message admission', async () => {
  const adapter = new RealCodex('unused-test-executable'); const reads: string[] = [], dispatched: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'synthetic-owner', settings: { model: 'example-fast', reasoningEffort: 'high', resumeState: 'resumed', threadSource: 'user' }, mode: 'default' });
  adapter.rpc.request = async (method, params: any) => {
    reads.push(method);
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'account/read') return { account: { id: 'synthetic-account', type: 'chatgpt' } };
    if (method === 'model/list') return { data: [{ model: 'example-fast', supportedReasoningEfforts: [{ reasoningEffort: 'high' }], defaultReasoningEffort: 'high' }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'thread/turns/list') return { data: [] };
    throw new Error('Unexpected read');
  };
  adapter.status.command = async (_owner, _method, params) => {
    // Audited Desktop Rdn defaults the optional admission flag to false. Its
    // ordinary-user branch throws before dispatch when the extension is absent.
    if (params.turnStart.context?.useUserMessageAdmission === true) throw new Error('User-message admission is unavailable on this app-server transport');
    dispatched.push(params);
  };
  try {
    const input = { ...message(), pluginIds: [] }; delete input.mode;
    assert.equal(await adapter.send('synthetic-user-chat', input, []), 'send');
    assert.equal(dispatched.length, 1);
    assert.deepEqual(dispatched[0].turnStart.context, { inheritThreadSettings: true });
    assert.equal(dispatched[0].turnStart.request.clientUserMessageId, input.operationId);
    assert.ok(!('collaborationMode' in dispatched[0].turnStart.request));
    assert.ok(reads.every(method => !['thread/resume', 'thread/start'].includes(method)));
  } finally { await adapter.close(); }
});

test('queued older chats acquire bounded status observation after restart before idle dispatch', async () => {
  const adapter = new RealCodex('unused'), observed: any[] = [], reads: { method: string; params: any }[] = [];
  let tracks = 0;
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.observed = () => observed;
  adapter.status.track = thread => { tracks++; observed.push({ ...thread, phase: 'unknown' }); };
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', settings: { resumeState: 'resumed' } });
  adapter.rpc.request = async (method, params: any) => {
    reads.push({ method, params });
    if (method === 'thread/read') return { thread: { id: params.threadId, name: 'Older queued chat', updatedAt: 1 } };
    if (method === 'thread/turns/list') return { data: [{ id: 'finished', status: 'completed' }] };
    throw new Error('Queue readiness must not read transcripts or mutate sessions');
  };
  try {
    assert.equal(await adapter.queueReady('older-chat'), false);
    assert.equal(tracks, 1);
    observed[0].phase = 'idle';
    assert.equal(await adapter.queueReady('older-chat'), true);
    assert.equal(tracks, 1);
    assert.ok(reads.every(read => read.method === 'thread/read' && read.params.includeTurns === false || read.method === 'thread/turns/list' && read.params.limit === 1 && read.params.itemsView === 'summary'));
  } finally { await adapter.close(); }
});

test('queued send rechecks actual owner busy state after preparation before issuing any command', async () => {
  const adapter = new RealCodex('unused'); let phase: 'idle' | 'running' = 'idle', identities = 0, writes = 0;
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.identity = async () => { if (++identities === 2) phase = 'running'; return 'same-account'; };
  adapter.status.observed = () => [{ id: 'synthetic', title: 'Synthetic', phase, project: null, queued: false, updatedAt: 1 }];
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', settings: { model: 'example-fast', reasoningEffort: 'high', resumeState: 'resumed' } });
  adapter.status.command = async () => { writes++; };
  adapter.rpc.request = async (method, params: any) => {
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: 'completed' }] };
    if (method === 'model/list') return { data: [{ model: 'example-fast', supportedReasoningEfforts: [{ reasoningEffort: 'high' }], defaultReasoningEffort: 'high' }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    throw new Error('Unexpected read');
  };
  try {
    await assert.rejects(adapter.sendQueued('synthetic', { ...message(), pluginIds: [], delivery: 'queue' }, [], 'same-account'), (error: any) => error.code === 'queue_waiting');
    assert.equal(writes, 0); assert.equal(phase, 'running');
  } finally { await adapter.close(); }
});

test('selected uploads are bounded, idempotent and private to their device and account', async () => {
  const f = await fixture(); try {
    const upload = { operationId: randomUUID(), name: '../notes.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Synthetic attachment').toString('base64') };
    const response = await f.backend.app.inject({ method: 'POST', url: '/v1/attachments', headers: f.headers, payload: upload });
    assert.equal(response.statusCode, 200); const file = response.json(); assert.ok(!('path' in file)); assert.ok(!file.name.includes('/'));
    assert.equal(schema.validate(attachmentSchema, file), true, JSON.stringify(schema.errors));
    const retry = await f.backend.app.inject({ method: 'POST', url: '/v1/attachments', headers: f.headers, payload: upload }); assert.equal(retry.json().id, file.id);
    const payload = { ...message(), attachmentIds: [file.id] };
    const sent = await f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload }); assert.equal(sent.json().status, 'accepted');
    assert.equal(f.adapter.sent[0]!.attachments[0]!.id, file.id);
    const enrollment = await f.backend.auth.enrollment();
    const other = (await f.backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Other synthetic device', operationId: randomUUID() } })).json<Session>();
    const denied = await f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: { authorization: `Bearer ${other.accessToken}` }, payload: { ...payload, operationId: randomUUID() } }); assert.equal(denied.statusCode, 404);
    const oversized = await f.backend.app.inject({ method: 'POST', url: '/v1/attachments', headers: f.headers, payload: { ...upload, operationId: randomUUID(), dataBase64: Buffer.alloc(MAX_ATTACHMENT_BYTES + 1).toString('base64') } }); assert.ok([400, 413].includes(oversized.statusCode));
    const largest = await f.backend.app.inject({ method: 'POST', url: '/v1/attachments', headers: f.headers, payload: { ...upload, operationId: randomUUID(), dataBase64: Buffer.alloc(MAX_ATTACHMENT_BYTES, 37).toString('base64') } }); assert.equal(largest.statusCode, 200); assert.equal(largest.json().size, MAX_ATTACHMENT_BYTES);
    const malformed = await f.backend.app.inject({ method: 'POST', url: '/v1/attachments', headers: f.headers, payload: { ...upload, operationId: randomUUID(), dataBase64: 'a'.repeat(2796200) + '====' } }); assert.equal(malformed.statusCode, 400);
    let clock = 100; const store = new AttachmentStore(path.join(f.directory, 'expiry'), () => clock);
    const uploaded = await store.upload('old-account:device', upload); clock += 86400001;
    await store.expire(); assert.deepEqual(await readdir(path.join(f.directory, 'expiry', 'uploads')), []);
    await assert.rejects(store.resolve('old-account:device', [uploaded.id]), (e: unknown) => e instanceof HttpError && e.status === 404);
  } finally { await f.close(); }
});

test('owner forwarding targets discovered owner, pins versions and requires a real acknowledgement', async () => {
  const received: any[] = [], sockets = new Set<net.Socket>(); let acknowledge = true, pauseFailure = false, interruptedTurnId: string | null = 'synthetic-turn', ownerError: string | null = null;
  const write = (socket: net.Socket, value: unknown) => { const body = Buffer.from(JSON.stringify(value)), header = Buffer.alloc(4); header.writeUInt32LE(body.length); socket.write(Buffer.concat([header, body])); };
  const server = net.createServer(socket => {
    sockets.add(socket); socket.on('error', () => {}); let buffer = Buffer.alloc(0);
    socket.on('data', data => {
      buffer = Buffer.concat([buffer, data]);
      while (buffer.length >= 4 && buffer.length >= buffer.readUInt32LE() + 4) {
        const length = buffer.readUInt32LE(), msg = JSON.parse(buffer.subarray(4, length + 4).toString()); buffer = buffer.subarray(length + 4); received.push(msg);
        if (msg.method === 'initialize') write(socket, { type: 'response', requestId: msg.requestId, resultType: 'success', result: { clientId: 'mobile' } });
        if (msg.method === 'thread-owner-discovery') write(socket, { type: 'response', requestId: msg.requestId, resultType: 'success', handledByClientId: 'desktop-owner', result: {} });
        if (msg.method === 'thread-follower-read-model-settings') write(socket, { type: 'response', requestId: msg.requestId, resultType: 'success', result: { settings: { model: 'example-fast', reasoningEffort: 'high', resumeState: 'resumed' } } });
        if (msg.method === 'thread-follower-start-turn') write(socket, { type: 'response', requestId: msg.requestId, resultType: ownerError ? 'error' : 'success', error: ownerError, method: msg.method, result: acknowledge ? { result: { turn: { id: 'synthetic-turn', status: 'inProgress', items: [{ text: 'discard me' }] } } } : {} });
        if (msg.method === 'thread-follower-interrupt-turn') write(socket, { type: 'response', requestId: msg.requestId, resultType: 'success', method: msg.method, result: { ok: true, interruptedTurnId, ...(pauseFailure ? { goalPauseError: 'Synthetic pause failure' } : {}) } });
      }
    });
  });
  await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve));
  const status = new DesktopStatus({ host: '127.0.0.1', port: (server.address() as net.AddressInfo).port });
  try {
    await status.connect(); const owner = await status.ownerSettings('synthetic'); assert.equal(owner.owner, 'desktop-owner'); assert.equal(owner.settings.model, 'example-fast');
    await status.command(owner.owner, 'thread-follower-start-turn', { conversationId: 'synthetic', turnStart: { request: { input: [] } } });
    const command = received.find(m => m.method === 'thread-follower-start-turn'); assert.equal(command.targetClientId, 'desktop-owner'); assert.equal(command.version, 2);
    await status.command(owner.owner, 'thread-follower-interrupt-turn', { conversationId: 'synthetic', mode: 'user-stop', expectedTurnId: 'synthetic-turn' });
    const stop = received.find(m => m.method === 'thread-follower-interrupt-turn'); assert.equal(stop.version, 4); assert.equal(stop.targetClientId, 'desktop-owner'); assert.equal(stop.params.expectedTurnId, 'synthetic-turn');
    pauseFailure = true;
    await assert.rejects(status.command(owner.owner, 'thread-follower-interrupt-turn', { conversationId: 'synthetic', mode: 'user-stop', expectedTurnId: 'synthetic-turn' }), (e: unknown) => e instanceof HttpError && e.code === 'command_outcome_unknown');
    pauseFailure = false;
    for (interruptedTurnId of [null, 'another-turn']) {
      await assert.rejects(status.command(owner.owner, 'thread-follower-interrupt-turn', { conversationId: 'synthetic', mode: 'user-stop', expectedTurnId: 'synthetic-turn' }), (e: unknown) => e instanceof HttpError && e.code === 'command_outcome_unknown');
    }
    assert.ok(received.every(m => !['thread/resume', 'thread/start', 'thread-read-state-changed'].includes(m.method)));
    acknowledge = false;
    await assert.rejects(status.command(owner.owner, 'thread-follower-start-turn', { conversationId: 'synthetic' }), (e: unknown) => e instanceof HttpError && e.code === 'command_outcome_unknown');
    ownerError = 'User-message admission is unavailable on this app-server transport';
    await assert.rejects(status.command(owner.owner, 'thread-follower-start-turn', { conversationId: 'synthetic' }), (e: unknown) => e instanceof HttpError && e.status === 422 && e.code === 'command_rejected');
    ownerError = 'An earlier turn submission is not yet confirmed';
    await assert.rejects(status.command(owner.owner, 'thread-follower-start-turn', { conversationId: 'synthetic' }), (e: unknown) => e instanceof HttpError && e.code === 'command_rejected');
    ownerError = 'Private path and secret must never leave this process';
    await assert.rejects(status.command(owner.owner, 'thread-follower-start-turn', { conversationId: 'synthetic' }), (e: unknown) => e instanceof HttpError && e.code === 'command_outcome_unknown' && !e.message.includes('Private path'));
  } finally { status.close(); for (const socket of sockets) socket.destroy(); await new Promise<void>(resolve => server.close(() => resolve())); }
});
