import test from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import type { Socket } from 'node:net';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import type { MessageRequest, Session } from '../contracts/types.js';

const message = (): MessageRequest => ({ operationId: randomUUID(), text: 'Synthetic delayed owner request', model: 'example-fast', effort: 'high', pluginIds: [], attachmentIds: [], delivery: 'now' });
async function fixture() {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-command-timeout-'));
  const adapter = new MockCodex(false), backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin', maintenance: false });
  const agent = new http.Agent({ keepAlive: true, maxSockets: 1 });
  const before: number[] = [], after: number[] = [];
  let socket: Socket | undefined;
  backend.app.addHook('onRequest', async request => { socket = request.raw.socket; before.push(socket.timeout || 0); });
  backend.app.addHook('onResponse', async request => { after.push(request.raw.socket.timeout || 0); });
  const address = await backend.app.listen({ host: '127.0.0.1', port: 0 });
  async function request(route: string, payload?: object, token?: string) {
    const body = payload === undefined ? undefined : JSON.stringify(payload);
    return new Promise<{ status: number; value: any }>((resolve, reject) => {
      const req = http.request(address + route, { agent, method: body === undefined ? 'GET' : 'POST', headers: { ...(token ? { authorization: `Bearer ${token}` } : {}), ...(body === undefined ? {} : { 'content-type': 'application/json', 'content-length': Buffer.byteLength(body) }) } }, res => {
        let text = ''; res.setEncoding('utf8'); res.on('data', chunk => { text += chunk; });
        res.on('end', () => { try { resolve({ status: res.statusCode!, value: text ? JSON.parse(text) : null }); } catch (error) { reject(error); } });
        res.on('error', reject);
      });
      req.on('error', reject); req.end(body);
    });
  }
  const enrollment = await backend.auth.enrollment();
  const paired = await request('/v1/auth/pair', { secret: enrollment.secret, operationId: randomUUID(), deviceName: 'Synthetic timeout test' });
  assert.equal(paired.status, 200);
  const session = paired.value as Session;
  return { adapter, backend, request, session, before, after, timeout: () => socket?.timeout,
    async close() { agent.destroy(); await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep)); await rm(directory, { recursive: true }); },
  };
}

test('actual HTTP keeps a sixteen-second owner acknowledgement and reuses its receipt without dispatching again', { timeout: 45000 }, async () => {
  const f = await fixture(); let ownerDone: Promise<void> = Promise.resolve();
  try {
    let calls = 0, during: number | undefined;
    f.adapter.send = async () => {
      calls++; during = f.timeout();
      ownerDone = new Promise(resolve => setTimeout(resolve, 16000)); await ownerDone;
      return 'send';
    };
    const input = message(), start = performance.now();
    const response = await f.request('/v1/threads/chat-03/messages', input, f.session.accessToken);
    assert.equal(response.status, 200); assert.equal(response.value.status, 'accepted');
    assert.ok(performance.now() - start >= 15000, 'The actual socket must survive the old inactivity deadline');
    assert.equal(during, 55000); assert.equal(f.after.at(-1), 15000);
    const replay = await f.request('/v1/threads/chat-03/messages', input, f.session.accessToken);
    assert.equal(replay.status, 200); assert.equal(replay.value.status, 'accepted'); assert.equal(calls, 1);
    const health = await f.request('/healthz'); assert.equal(health.status, 200); assert.equal(f.before.at(-1), 15000);
  } finally { await ownerDone; await f.close(); }
});

test('only validated authenticated command routes receive the long socket budget and restore it on errors', async () => {
  const f = await fixture();
  try {
    const commandTimeouts: number[] = [];
    f.adapter.send = async () => { commandTimeouts.push(f.timeout()!); return 'send'; };
    f.adapter.answer = async () => { commandTimeouts.push(f.timeout()!); };
    f.adapter.stop = async () => { commandTimeouts.push(f.timeout()!); };
    const token = f.session.accessToken, scope = `${f.backend.identity().accountEpoch}:${f.session.deviceId}`;
    const input = message();
    await f.backend.queue.enqueue(scope, 'chat-03', { ...input, delivery: 'queue' }, []);
    const page = await f.backend.queue.page(scope, 'chat-03');
    const requests = [
      ['/v1/threads/chat-03/messages', message()],
      ['/v1/threads/chat-03/questions/respond', { operationId: randomUUID(), questionId: 'synthetic-question', turnId: 'synthetic-turn', answer: 'Synthetic answer' }],
      ['/v1/threads/chat-03/queue', { operationId: randomUUID(), action: 'send_now', itemId: input.operationId, expectedRevision: page.revision }],
      ['/v1/threads/chat-03/stop', { operationId: randomUUID() }],
    ] as const;
    for (const [route, payload] of requests) {
      const response = await f.request(route, payload, token);
      assert.equal(response.status, 200, `${route}: ${JSON.stringify(response.value)}`); assert.equal(f.after.at(-1), 15000);
    }
    assert.deepEqual(commandTimeouts, [55000, 55000, 55000, 55000]);
    const writes = commandTimeouts.length;
    assert.equal((await f.request('/v1/threads/chat-03/messages', message())).status, 401);
    assert.equal(f.before.at(-1), 15000);
    assert.equal((await f.request('/v1/threads/chat-03/messages', { operationId: randomUUID() }, token)).status, 400);
    assert.equal(f.before.at(-1), 15000);
    assert.equal((await f.request('/v1/threads/chat-03/messages', { ...message(), text: 'x'.repeat(140000) }, token)).status, 413);
    assert.equal(f.before.at(-1), 15000); assert.equal(commandTimeouts.length, writes);
    assert.equal((await f.request('/v1/threads/chat-03/messages', { ...message(), text: '' }, token)).status, 400);
    assert.equal(f.after.at(-1), 15000);
    const read = await f.request('/v1/threads/chat-03/composer', undefined, token);
    assert.equal(read.status, 200); assert.equal(f.before.at(-1), 15000);
  } finally { await f.close(); }
});
