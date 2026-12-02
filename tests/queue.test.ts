import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import type { MessageRequest, Session } from '../contracts/types.js';

test('an empty paused fallback queue can resume without a fabricated item identity', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-mobile-empty-queue-'));
  const backend = await createBff({ adapter: new MockCodex(false), stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic empty queue', operationId: randomUUID() } })).json<Session>();
    const headers = { authorization: `Bearer ${session.accessToken}` }, url = '/v1/threads/chat-01/queue';
    const read = async () => (await backend.app.inject({ url, headers })).json();
    const change = async (payload: unknown) => backend.app.inject({ method: 'POST', url, headers, payload: payload as any });
    let page = await read();
    assert.equal((await change({ operationId: randomUUID(), expectedRevision: page.revision, action: 'pause', itemId: null })).statusCode, 200);
    page = await read(); assert.equal(page.paused, true); assert.deepEqual(page.items, []);
    const resume = { operationId: randomUUID(), expectedRevision: page.revision, action: 'resume' };
    assert.equal((await change(resume)).statusCode, 200);
    assert.equal((await change(resume)).statusCode, 200);
    assert.equal((await change({ ...resume, operationId: randomUUID() })).statusCode, 409);
    page = await read(); assert.equal(page.paused, false); assert.deepEqual(page.items, []);
    for (const action of ['edit', 'remove', 'send_now']) assert.equal((await change({ operationId: randomUUID(), expectedRevision: page.revision, action, text: 'Synthetic' })).statusCode, 400);
  } finally { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep)); await rm(directory, { recursive: true }); }
});

test('active messages remain in a durable FIFO and concurrent edits use revisions', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-mobile-queue-'));
  const adapter = new MockCodex(false);
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic queue', operationId: randomUUID() } })).json<Session>();
    const headers = { authorization: `Bearer ${session.accessToken}` }, url = '/v1/threads/chat-01/queue';
    assert.equal((await backend.app.inject({ url })).statusCode, 401);
    const payload = (text: string): MessageRequest => ({ operationId: randomUUID(), text, model: 'example-fast', effort: 'high', pluginIds: [], attachmentIds: [], delivery: 'queue' });
    const a = payload('Queue A'), b = payload('Queue B');
    for (const body of [a, b, a]) {
      const result = await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload: body });
      assert.equal(result.statusCode, 200); assert.equal(result.json().action, 'queue');
    }
    assert.equal(adapter.sent.length, 0);
    const changedDelivery = await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload: { ...a, delivery: 'now' } });
    assert.equal(changedDelivery.statusCode, 409, 'A delivery change must not bypass the original message receipt');
    assert.equal(adapter.sent.length, 0);
    let page = (await backend.app.inject({ url, headers })).json();
    assert.deepEqual(page.items.map((x: any) => x.message.text), ['Queue A', 'Queue B']);
    const edit = { operationId: randomUUID(), expectedRevision: page.revision, itemId: b.operationId, action: 'move', index: 0 };
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: edit })).statusCode, 200);
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: { ...edit, operationId: randomUUID() } })).statusCode, 409);
    await backend.app.close();
    backend = await createBff({ adapter: new MockCodex(false), stateDir: directory, adminToken: 'test', maintenance: false });
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: edit })).statusCode, 200);
    page = (await backend.app.inject({ url, headers })).json();
    assert.deepEqual(page.items.map((x: any) => x.message.text), ['Queue B', 'Queue A']);
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: { ...edit, index: 1 } })).statusCode, 409);
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-01/stop', headers, payload: { operationId: randomUUID() } })).statusCode, 200);
    await backend.queue.tick();
    page = (await backend.app.inject({ url, headers })).json();
    assert.equal(page.items.length, 2, 'Stop must not let the remaining queue restart work');
    assert.equal(page.paused, true);
  } finally { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep)); await rm(directory, { recursive: true }); }
});

test('Mobile Stop pauses only the authenticated device queue in a shared chat', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-mobile-queue-scope-'));
  const adapter = new MockCodex(false);
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const headers: { authorization: string }[] = [];
    for (const deviceName of ['Synthetic device A', 'Synthetic device B']) {
      const enrollment = await backend.auth.enrollment();
      const session = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName, operationId: randomUUID() } })).json<Session>();
      headers.push({ authorization: `Bearer ${session.accessToken}` });
      const queued = await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers: headers.at(-1)!, payload: { operationId: randomUUID(), text: deviceName, model: 'example-fast', effort: 'high', pluginIds: [], attachmentIds: [], delivery: 'queue' } });
      assert.equal(queued.statusCode, 200); assert.equal(queued.json().action, 'queue');
    }
    const url = '/v1/threads/chat-01/queue';
    const beforeB = (await backend.app.inject({ url, headers: headers[1]! })).json();
    assert.equal(beforeB.paused, false);
    const stop = { method: 'POST' as const, url: '/v1/threads/chat-01/stop', headers: headers[0]!, payload: { operationId: randomUUID() } };
    assert.equal((await backend.app.inject(stop)).statusCode, 200);
    assert.equal((await backend.app.inject(stop)).statusCode, 200); assert.equal(adapter.stopped.length, 1);
    assert.equal((await backend.app.inject({ url, headers: headers[0]! })).json().paused, true);
    const afterB = (await backend.app.inject({ url, headers: headers[1]! })).json();
    assert.equal(afterB.paused, false, 'Device A Stop must not pause device B');
    assert.equal(afterB.revision, beforeB.revision); assert.deepEqual(afterB.items, beforeB.items);
    await backend.app.close();
    backend = await createBff({ adapter: new MockCodex(false), stateDir: directory, adminToken: 'test', maintenance: false });
    assert.equal((await backend.app.inject({ url, headers: headers[0]! })).json().paused, true);
    assert.equal((await backend.app.inject({ url, headers: headers[1]! })).json().paused, false);
  } finally { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep)); await rm(directory, { recursive: true }); }
});
