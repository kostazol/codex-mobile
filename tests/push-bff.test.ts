import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { createDecipheriv, randomBytes } from 'node:crypto';
import { PushBridge, sealPush, type PushEvent } from '#legacy-bff/push';
import { PushObserver, pushTransition } from '#legacy-bff/push-observer';
import { verifyEnvelope } from '../services/push-relay/protocol.js';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { randomUUID } from 'node:crypto';
import { Ajv } from 'ajv';
import { capabilitiesSchema } from '../contracts/schemas.js';
import { DesktopStatus } from '#legacy-bff/codex/ipc';
import { StatusFrames } from '#legacy-bff/codex/stream';
import { setImmediate } from 'node:timers/promises';

function latch() {
  let resolve!: () => void;
  const promise = new Promise<void>(done => { resolve = done; });
  return { promise, resolve };
}

test('MCP confirmation polling does not duplicate the existing request-transition push', async () => {
  const adapter = new MockCodex(); const notifications: PushEvent[] = []; let pending = false;
  const thread = { id: 'chat', title: 'Synthetic', phase: 'waiting' as const, queued: false, updatedAt: 1, project: null };
  adapter.list = async () => ({ priority: [thread], recent: [], nextCursor: null });
  adapter.questions = async () => ({ schemaVersion: 1, threadId: 'chat', questions: pending ? [{ id: 'mcp-confirmation:synthetic', turnId: 'turn', question: 'Allow?', options: ['Allow once', 'Decline'], answer: null }] : [], canAnswer: true, unavailableReason: null, truncated: false, revision: String(pending), observedAt: 1 });
  const observer = new PushObserver(adapter, { hasTargets: () => true, enqueue: async event => { notifications.push(event); }, clearSource: async () => {}, tick: async () => {} });
  const status = (observer as any).status;
  status.connect = async () => {}; status.track = () => {}; status.refreshPushSubscriptions = () => {}; status.observed = () => [thread];
  try {
    await observer.tick(); pending = true;
    status.onPushState(thread, { resumeState: 'resumed', requests: [] }, { resumeState: 'resumed', requests: [{}] });
    await observer.tick(); await observer.tick();
    assert.equal(notifications.length, 1); assert.equal(notifications[0]!.kind, 'input');
  } finally { observer.close(); }
});

test('duplicate FCM registration preserves an accepted pending challenge across BFF restart', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-enrollment-'));
  let now = 1000, registrations = 0, fail = false;
  const http = (async (_url, init) => {
    const { action } = JSON.parse(String(init?.body));
    if (action === 'register') { registrations++; if (fail) return Response.json({ error: 'delivery_retry' }, { status: 503 }); }
    return Response.json({ active: false });
  }) as typeof fetch;
  const key = randomBytes(32).toString('base64url'), token = 'a'.repeat(100);
  const create = () => new PushBridge(directory, 'https://push.example', 'server', () => true, http, () => now);
  try {
    const first = create(); await first.initialize();
    await Promise.all([first.register('phone', token, key), first.register('phone', token, key)]);
    assert.equal(registrations, 1, 'onNewToken and manual enable must share the delivered proof');
    const resumed = create(); await resumed.initialize(); await resumed.register('phone', token, key);
    assert.equal(registrations, 1, 'Pending challenge survives BFF restart');
    now += 600001; fail = true;
    await assert.rejects(resumed.register('phone', token, key)); fail = false;
    await resumed.register('phone', token, key);
    assert.equal(registrations, 3, 'Expired and explicitly failed registration can retry');
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('a fresh push key replaces a pending challenge without requiring a relay revoke', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-key-change-'));
  const actions: string[] = [];
  const http = (async (_url, init) => {
    actions.push(JSON.parse(String(init?.body)).action);
    return Response.json({});
  }) as typeof fetch;
  try {
    const bridge = new PushBridge(directory, 'https://push.example', 'server', () => true, http);
    await bridge.initialize();
    const token = 'a'.repeat(100);
    const original = await bridge.register('phone', token, randomBytes(32).toString('base64url'));
    const fresh = await bridge.register('phone', token, randomBytes(32).toString('base64url'));
    assert.equal(fresh.bindingId, original.bindingId);
    assert.deepEqual(actions, ['register', 'register']);
    assert.equal((await bridge.confirm('phone', fresh.bindingId, 'a'.repeat(43))).active, true);
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('push re-enrollment waits for the previous relay revocation', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-revoke-order-'));
  const revokeStarted = latch();
  const revokeRelease = latch();
  const http = (async (_url, init) => {
    const { action } = JSON.parse(String(init?.body));
    if (action === 'revoke') {
      revokeStarted.resolve();
      await revokeRelease.promise;
    }
    return Response.json({});
  }) as typeof fetch;
  const key = randomBytes(32).toString('base64url');
  try {
    const bridge = new PushBridge(directory, 'https://push.example', 'server', () => true, http);
    await bridge.initialize();
    await bridge.register('phone', 'a'.repeat(100), key);
    const disabling = bridge.disable('phone');
    await revokeStarted.promise;
    const registering = bridge.register('phone', 'b'.repeat(100), key);
    try {
      // Admission changes the in-memory registration before the first I/O.
      await setImmediate();
      assert.equal((await bridge.status('phone')).registeredAt, null);
    } finally {
      revokeRelease.resolve();
      await Promise.all([disabling, registering]);
    }
    assert.notEqual((await bridge.status('phone')).registeredAt, null);
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('push HTTP registration waiting behind revoke rejects a changed account before writing', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-source-'));
  const adapter = new MockCodex();
  const revokeStarted = latch(), revokeRelease = latch(), handlerReady = latch();
  const actions: string[] = [];
  const http = (async (_url, init) => {
    const { action } = JSON.parse(String(init?.body));
    actions.push(action);
    if (action === 'revoke') {
      revokeStarted.resolve();
      await revokeRelease.promise;
    }
    return Response.json({});
  }) as typeof fetch;
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-only', maintenance: false, pushRelay: 'https://push.example', pushFetch: http });
  try {
    const firstToken = 'a'.repeat(100), nextToken = 'b'.repeat(100);
    backend.app.addHook('preHandler', async request => {
      if (request.url === '/v1/push/register' && (request.body as { token: string }).token === nextToken) handlerReady.resolve();
    });
    const enrollment = await backend.auth.enrollment();
    const pair = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'synthetic phone', operationId: randomUUID() } });
    assert.equal(pair.statusCode, 200);
    const headers = { authorization: 'Bearer ' + pair.json().accessToken };
    const call = (action: string, payload: object) => backend.app.inject({ method: 'POST', url: '/v1/push/' + action, headers, payload });
    const key = randomBytes(32).toString('base64url');
    assert.equal((await call('register', { token: firstToken, key })).statusCode, 200);
    const disabling = call('disable', {});
    await revokeStarted.promise;
    const stale = call('register', { token: nextToken, key });
    await handlerReady.promise;
    await setImmediate();
    adapter.epoch = 'other-account';
    revokeRelease.resolve();
    const rejected = await stale;
    assert.equal(rejected.statusCode, 409);
    assert.equal(rejected.json().error, 'source_changed');
    assert.equal((await disabling).statusCode, 409);
    assert.deepEqual(actions, ['register', 'revoke']);
    const status = await backend.app.inject({ url: '/v1/push', headers });
    assert.equal(status.statusCode, 200);
    assert.equal(status.json().registeredAt, null);
    assert.equal((await call('register', { token: nextToken, key })).statusCode, 200);
  } finally {
    revokeRelease.resolve();
    await backend.app.close();
    await rm(directory, { recursive: true, force: true });
  }
});

test('revoking a device during source verification prevents relay dispatch', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-revoked-dispatch-'));
  const entered = latch(), release = latch();
  let authorized = true, sends = 0;
  const http = (async (_url, init) => {
    if (JSON.parse(String(init?.body)).action === 'send') sends++;
    return Response.json({ delivery: 'accepted' });
  }) as typeof fetch;
  try {
    const bridge = new PushBridge(directory, 'https://push.example', 'server', () => authorized, http);
    await bridge.initialize();
    const registration = await bridge.register('phone', 'a'.repeat(100), randomBytes(32).toString('base64url'));
    await bridge.confirm('phone', registration.bindingId, 'a'.repeat(43));
    await bridge.enqueue({ kind: 'test', threadId: null, eventId: 'revoked-send' });
    const ticking = bridge.tick(async () => { entered.resolve(); await release.promise; return true; });
    await entered.promise;
    authorized = false;
    release.resolve();
    await ticking;
    assert.equal(sends, 0);
  } finally { release.resolve(); await rm(directory, { recursive: true, force: true }); }
});

test('late invalid-token receipt cannot deactivate a replacement push registration', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-late-token-'));
  const sendStarted = latch(), sendRelease = latch();
  let invalid = true;
  const http = (async (_url, init) => {
    const { action } = JSON.parse(String(init?.body));
    if (action === 'send' && invalid) {
      sendStarted.resolve();
      await sendRelease.promise;
      return Response.json({ error: 'token_invalid' }, { status: 410 });
    }
    return Response.json({ delivery: 'accepted' });
  }) as typeof fetch;
  try {
    const bridge = new PushBridge(directory, 'https://push.example', 'server', () => true, http);
    await bridge.initialize();
    const key = randomBytes(32).toString('base64url');
    const old = await bridge.register('phone', 'a'.repeat(100), key);
    await bridge.confirm('phone', old.bindingId, 'a'.repeat(43));
    await bridge.enqueue({ kind: 'test', threadId: null, eventId: 'old-send' });
    const sending = bridge.tick();
    await sendStarted.promise;
    try {
      await bridge.disable('phone');
      const fresh = await bridge.register('phone', 'b'.repeat(100), key);
      assert.equal(fresh.bindingId, old.bindingId);
      await bridge.confirm('phone', fresh.bindingId, 'b'.repeat(43));
    } finally {
      sendRelease.resolve();
      await sending;
    }
    const current = await bridge.status('phone');
    assert.equal(current.active, true);
    assert.equal(current.lastError, null);
    invalid = false;
    assert.deepEqual(await bridge.test('phone'), { queued: true });
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('late question and IPC observations cannot refill the push outbox after a source switch', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-observer-source-'));
  const readStarted = latch(), readRelease = latch();
  const adapter = new MockCodex();
  const thread = { id: 'chat', title: 'Synthetic old title', phase: 'waiting' as const, queued: false, updatedAt: 1, project: null };
  let questionId = '', hold = false, sends = 0;
  adapter.list = async () => ({ priority: [thread], recent: [], nextCursor: null });
  adapter.questions = async () => {
    const id = questionId;
    if (hold) { readStarted.resolve(); await readRelease.promise; }
    return { schemaVersion: 1, threadId: 'chat', questions: id ? [{ id, turnId: 'turn', question: 'Synthetic?', options: [], answer: null }] : [],
      canAnswer: true, unavailableReason: null, truncated: false, revision: id, observedAt: 1 };
  };
  const http = (async (_url, init) => {
    if (JSON.parse(String(init?.body)).action === 'send') sends++;
    return Response.json({ delivery: 'accepted' });
  }) as typeof fetch;
  const bridge = new PushBridge(directory, 'https://push.example', 'server', () => true, http);
  const observer = new PushObserver(adapter, bridge);
  const status = (observer as any).status;
  status.connect = async () => {}; status.track = () => {}; status.refreshPushSubscriptions = () => {}; status.observed = () => [thread];
  try {
    await bridge.initialize();
    const registered = await bridge.register('phone', 'a'.repeat(100), randomBytes(32).toString('base64url'));
    await bridge.confirm('phone', registered.bindingId, 'a'.repeat(43));
    await observer.tick();
    questionId = 'old-question'; hold = true;
    const reading = observer.tick();
    await readStarted.promise;
    adapter.epoch = 'new-source';
    await bridge.clearSource();
    status.onPushState(thread, { resumeState: 'resumed', requests: [] }, { resumeState: 'resumed', requests: [{}] });
    readRelease.resolve(); await reading;
    await bridge.tick();
    assert.equal(sends, 0);
    hold = false; questionId = '';
    await observer.tick();
    questionId = 'new-question';
    await observer.tick();
    assert.equal(sends, 1);
  } finally {
    readRelease.resolve();
    await observer.close();
    await rm(directory, { recursive: true, force: true });
  }
});

test('late replaced challenge stays inactive and does not block a later valid confirmation', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-confirm-'));
  const http = (async (_url, init) => {
    const { action, payload } = JSON.parse(String(init?.body));
    if (action === 'confirm' && payload.challenge === 'a'.repeat(43)) return Response.json({ error: 'challenge_invalid' }, { status: 403 });
    return Response.json({ active: true });
  }) as typeof fetch;
  try {
    const bridge = new PushBridge(directory, 'https://push.example', 'server', () => true, http); await bridge.initialize();
    const registration = await bridge.register('phone', 'a'.repeat(100), randomBytes(32).toString('base64url'));
    assert.equal((await bridge.confirm('phone', registration.bindingId, 'a'.repeat(43))).active, false);
    assert.equal((await bridge.confirm('phone', registration.bindingId, 'b'.repeat(43))).active, true);
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('paginated Desktop history emits completion and input without retaining transcript bodies', async () => {
  const status = new DesktopStatus() as any;
  const events: string[] = [];
  status.request = async () => ({ resultType: 'success', handledByClientId: 'owner' });
  status.send = () => {};
  status.available = true;
  status.track({ id: 'chat', title: 'Synthetic', phase: 'idle', queued: false, project: null, updatedAt: 1 });
  await Promise.resolve();
  status.onPushState = (thread: any, before: any, after: any) => {
    assert.ok(!JSON.stringify(after).includes('PRIVATE_TRANSCRIPT'));
    assert.equal(status.isCurrentPushState(thread.id, after), thread.phase === 'idle');
    const event = pushTransition(thread.id, thread.queued, before, after); if (event) events.push(event.kind);
  };
  const frames = new StatusFrames(value => status.receive(value));
  const send = async (change: any) => {
    const body = Buffer.from(JSON.stringify({ type: 'broadcast', sourceClientId: 'owner', method: 'thread-stream-state-changed', version: 11, params: { hostId: 'local', conversationId: 'chat', change } }));
    const header = Buffer.alloc(4); header.writeUInt32LE(body.length); await frames.feed(Buffer.concat([header, body]));
  };
  const native = (state: string) => ({ resumeState: 'resumed', turns: [], requests: [], threadRuntimeStatus: { type: state === 'inProgress' ? 'active' : 'idle' }, turnHistory: { kind: 'paginated', history: { entitiesByKey: { synthetic: { turnId: 'turn', status: state, items: [{ text: 'PRIVATE_TRANSCRIPT' }], params: { input: 'PRIVATE_TRANSCRIPT' } } } } } });
  await send({ type: 'snapshot', revision: 1, conversationState: native('completed') });
  assert.deepEqual(events, [], 'Initial completed snapshot is a baseline');
  await send({ type: 'snapshot', revision: 2, conversationState: native('inProgress') });
  await send({ type: 'patches', baseRevision: 2, revision: 3, patches: [{ op: 'replace', path: ['turnHistory', 'history', 'entitiesByKey', 'synthetic', 'status'], value: 'completed' }] });
  assert.deepEqual(events, ['completed']);
  await send({ type: 'snapshot', revision: 4, conversationState: native('inProgress') });
  await send({ type: 'patches', baseRevision: 4, revision: 5, patches: [{ op: 'add', path: ['requests', 0], value: { text: 'PRIVATE_TRANSCRIPT' } }] });
  assert.deepEqual(events, ['completed', 'input']);
  await send({ type: 'snapshot', revision: 6, conversationState: native('interrupted') });
  assert.deepEqual(events, ['completed', 'input']);
  status.close();
});

test('push ciphertext carries the bounded chat title and observation time without clear metadata', () => {
  const key = randomBytes(32).toString('base64url');
  const event = { kind: 'completed' as const, threadId: 'private-chat', eventId: 'event-1', threadTitle: '  Important\nproject\u202e  ' + 'я'.repeat(200) };
  const bytes = Buffer.from(sealPush(key, 'binding', event, 'server', 1000), 'base64url');
  assert.equal(bytes.includes(Buffer.from('private-chat')), false);
  const decode = (id: string) => { const cipher = createDecipheriv('aes-256-gcm', Buffer.from(key, 'base64url'), bytes.subarray(0, 12)); cipher.setAAD(Buffer.from(`codex-mobile-push-v1:binding:${id}`)); cipher.setAuthTag(bytes.subarray(-16)); return JSON.parse(Buffer.concat([cipher.update(bytes.subarray(12, -16)), cipher.final()]).toString()); };
  const payload = decode('event-1');
  assert.equal(payload.threadId, 'private-chat');
  assert.equal(payload.occurredAt, 1000);
  assert.ok(payload.threadTitle.startsWith('Important project '));
  assert.ok(Buffer.byteLength(payload.threadTitle) <= 240);
  assert.ok(!/[\n\u202e\uFFFD]/.test(payload.threadTitle));
  assert.equal(bytes.includes(Buffer.from('Important')), false);
  assert.throws(() => decode('other-event'));
});

test('completion, native input and async question notifications identify the source chat', async () => {
  const events: PushEvent[] = [];
  const thread = { id: 'chat', title: 'Synthetic important project', phase: 'running' as const, queued: false, project: null, updatedAt: 1 };
  let question = false, now = 1000;
  const observer = new PushObserver({ identity: async () => 'source', list: async () => ({ priority: [thread], recent: [], nextCursor: null }),
    questions: async () => ({ questions: question ? [{ id: 'question', answer: null }] : [] }) as any,
    readSharedQueue: async () => ({ schemaVersion: 1, threadId: 'chat', source: 'codex', items: [], truncated: false, revision: 'q', observedAt: now }) },
  { hasTargets: () => true, enqueue: async event => { events.push(event); }, clearSource: async () => {}, tick: async () => {} }, () => now);
  const status = (observer as any).status;
  status.connect = async () => { status.available = true; }; status.track = () => {}; status.observed = () => [thread]; status.refreshPushSubscriptions = () => {};
  status.isCurrentPushState = () => true;
  try {
    await observer.tick();
    const running = { resumeState: 'resumed', requests: [], turns: [{ turnId: 'turn', status: 'inProgress' }] };
    status.onPushState(thread, running, { ...running, turns: [{ turnId: 'turn', status: 'completed' }] });
    now += 5001; await observer.tick();
    status.onPushState(thread, running, { ...running, requests: [{}] });
    question = true; await observer.tick();
    assert.deepEqual(events.map(event => [event.kind, (event as any).threadTitle]), [
      ['completed', thread.title], ['input', thread.title], ['input', thread.title],
    ]);
  } finally { observer.close(); }
});

test('completion requires an observed successful same turn, never interruption, failed read or restart baseline', () => {
  const running = { resumeState: 'resumed', turns: [{ turnId: 'turn', status: 'inProgress' }] };
  const complete = { ...running, turns: [{ turnId: 'turn', status: 'completed' }] };
  assert.equal(pushTransition('chat', false, running, complete)?.kind, 'completed');
  assert.equal(pushTransition('chat', false, undefined, complete), null);
  assert.equal(pushTransition('chat', false, running, undefined), null);
  assert.equal(pushTransition('chat', true, running, complete), null);
  assert.equal(pushTransition('chat', false, running, { ...complete, turns: [{ turnId: 'turn', status: 'interrupted' }] }), null);
  assert.equal(pushTransition('chat', false, running, { ...complete, turns: [{ turnId: 'other', status: 'completed' }] }), null);
  assert.equal(pushTransition('chat', false, running, { ...running, requests: [{}] })?.kind, 'input');
});

test('push observation re-follows after a connection loss without replaying completed snapshots', async () => {
  const status = new DesktopStatus() as any;
  const events: string[] = [], subscriptions: any[] = [];
  status.request = async () => ({ resultType: 'success', handledByClientId: 'owner' });
  status.send = (message: any) => subscriptions.push(message);
  status.onPushState = (thread: any, before: any, after: any) => { const event = pushTransition(thread.id, false, before, after); if (event) events.push(event.kind); };
  status.available = true;
  status.track({ id: 'chat', title: 'Synthetic', phase: 'running', queued: false, project: null, updatedAt: 1 });
  await Promise.resolve();
  const snapshot = (state: string) => status.receive({ type: 'broadcast', sourceClientId: 'owner', method: 'thread-stream-state-changed', version: 11, params: { hostId: 'local', conversationId: 'chat', change: { type: 'snapshot', revision: 1, conversationState: { resumeState: 'resumed', turns: [{ turnId: 'turn', status: state }] } } } });
  snapshot('inProgress'); snapshot('completed'); assert.deepEqual(events, ['completed']);
  status.disconnected(); status.available = true; status.refreshPushSubscriptions(); await Promise.resolve();
  assert.equal(subscriptions.filter((m: any) => m.params.following).length, 2);
  snapshot('completed'); assert.deepEqual(events, ['completed']);
  status.close();
});

test('BFF persists signing identity, encrypted outbox and dedupe across restart without Firebase credentials', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-'));
  const observedAt = Date.now(); let now = observedAt;
  const key = randomBytes(32).toString('base64url');
  let active = true; const requests: any[] = [];
  const http = (async (_url, init) => { const request = JSON.parse(String(init?.body)); assert.ok(await verifyEnvelope(request, Date.now())); requests.push(request); return Response.json({ active: true, delivery: 'accepted' }); }) as typeof fetch;
  try {
    const bridge = new PushBridge(directory, 'https://push.example', 'server', () => active, http, () => now); await bridge.initialize();
    const before = await bridge.status('phone');
    await bridge.register('phone', 'x'.repeat(100), key);
    await bridge.confirm('phone', before.bindingId, randomBytes(32).toString('base64url'));
    await bridge.enqueue({ kind: 'completed', threadId: 'chat', threadTitle: 'Original project title', eventId: 'test-event' });
    now += 60000;
    const restarted = new PushBridge(directory, 'https://push.example', 'server', () => active, http, () => now); await restarted.initialize();
    assert.equal((await restarted.status('phone')).hostId, before.hostId);
    await restarted.enqueue({ kind: 'completed', threadId: 'chat', threadTitle: 'Renamed later', eventId: 'test-event' });
    await restarted.tick(); await restarted.tick();
    assert.equal(requests.filter(row => row.action === 'send').length, 1);
    const bytes = Buffer.from(requests.find(row => row.action === 'send').payload.sealed, 'base64url');
    const cipher = createDecipheriv('aes-256-gcm', Buffer.from(key, 'base64url'), bytes.subarray(0, 12));
    cipher.setAAD(Buffer.from(`codex-mobile-push-v1:${before.bindingId}:test-event`)); cipher.setAuthTag(bytes.subarray(-16));
    const delivered = JSON.parse(Buffer.concat([cipher.update(bytes.subarray(12, -16)), cipher.final()]).toString());
    assert.equal(delivered.threadTitle, 'Original project title');
    assert.equal(delivered.occurredAt, observedAt, 'Delayed delivery must retain event time, not restart time');
    active = false; await restarted.enqueue({ kind: 'input', threadId: 'chat', eventId: 'revoked' }); await restarted.tick();
    assert.equal(requests.filter(row => row.action === 'send').length, 1);
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('authenticated push routes validate capability, isolate phones and require confirmation before a test push', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-push-api-'));
  const calls: any[] = [];
  const http = (async (_url, init) => { const value = JSON.parse(String(init?.body)); calls.push(value); return Response.json({ active: true, delivery: 'accepted' }); }) as typeof fetch;
  const backend = await createBff({ adapter: new MockCodex(), stateDir: directory, adminToken: 'synthetic-only', maintenance: false, pushRelay: 'https://push.example', pushFetch: http });
  try {
    async function pair(name: string) {
      const enrollment = await backend.auth.enrollment();
      const response = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: name, operationId: randomUUID() } });
      assert.equal(response.statusCode, 200); const session = response.json();
      assert.equal(session.capabilities.push, true);
      assert.equal(new Ajv().compile(capabilitiesSchema)(session.capabilities), true);
      return { authorization: 'Bearer ' + session.accessToken };
    }
    const headers = await pair('first'), otherHeaders = await pair('second');
    for (const [method, url] of [['GET', '/v1/push'], ['POST', '/v1/push/register'], ['POST', '/v1/push/test'], ['POST', '/v1/push/confirm'], ['POST', '/v1/push/disable']] as const)
      assert.equal((await backend.app.inject({ method, url })).statusCode, 401);
    const call = (action: string, payload: Record<string, unknown>, auth = headers) => backend.app.inject({ method: 'POST', url: '/v1/push/' + action, headers: auth, payload });
    assert.equal((await call('test', {})).statusCode, 409);
    const status = (await backend.app.inject({ url: '/v1/push', headers })).json();
    const registration = { token: 'a'.repeat(100), key: randomBytes(32).toString('base64url') };
    assert.equal((await call('register', { ...registration, deviceId: 'another' })).statusCode, 400);
    assert.equal((await call('register', registration)).statusCode, 200);
    assert.equal((await call('confirm', { bindingId: status.bindingId, challenge: 'a'.repeat(43) }, otherHeaders)).statusCode, 403);
    assert.equal((await call('confirm', { bindingId: status.bindingId, challenge: 'a'.repeat(43) })).statusCode, 200);
    assert.equal((await call('test', {})).statusCode, 200);
    assert.equal(calls.filter(value => value.action === 'send').length, 1);
    assert.equal((await call('disable', {})).statusCode, 200);
    assert.equal((await backend.app.inject({ url: '/v1/push', headers })).json().active, false);
    assert.equal((await backend.app.inject({ url: '/v1/push', headers: otherHeaders })).json().active, false);
    assert.equal(calls.at(-1).action, 'revoke');
  } finally { await backend.app.close(); await rm(directory, { recursive: true, force: true }); }
});
