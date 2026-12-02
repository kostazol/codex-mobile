import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
async function fixture() {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-mobile-send-queued-')), adapter = new MockCodex(false);
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  const enrollment = await backend.auth.enrollment(), session = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic', operationId: randomUUID() } })).json();
  const headers = { authorization: `Bearer ${session.accessToken}` }, url = '/v1/threads/chat-01/queue', scope = `${backend.identity().accountEpoch}:${session.deviceId}`;
  const input = (text: string) => ({ operationId: randomUUID(), text, model: 'example-fast', effort: 'high', pluginIds: [], attachmentIds: [], delivery: 'queue' as const });
  const a = input('First saved message'), b = input('Second saved message'); await backend.queue.enqueue(scope, 'chat-01', a, []); await backend.queue.enqueue(scope, 'chat-01', b, []); await backend.queue.pauseThread(scope, 'chat-01');
  return { adapter, a, b, scope, get backend() { return backend; },
    async page() { return (await backend.app.inject({ url, headers })).json(); },
    async send(request: object) { return backend.app.inject({ method: 'POST', url, headers, payload: request }); },
    async restart() { await backend.app.close(); backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false }); },
    async close() { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep)); await rm(directory, { recursive: true }); },
  };
}
test('Send now steers exactly the selected mobile queued message and preserves other paused rows', async () => {
  const f = await fixture(); try {
    const page = await f.page(); assert.equal(page.source, 'mobile-pc'); assert.equal(page.items[1].canSendNow, true);
    const request = { operationId: randomUUID(), action: 'send_now', itemId: f.b.operationId, expectedRevision: page.revision };
    const first = await f.send(request), replay = await f.send(request); assert.equal(first.statusCode, 200, first.body); assert.equal(replay.statusCode, 200);
    assert.equal(f.adapter.sent.length, 1); assert.equal(f.adapter.sent[0]!.input.operationId, f.b.operationId); assert.equal(f.adapter.sent[0]!.input.text, f.b.text);
    const after = await f.page(); assert.equal(after.paused, true); assert.deepEqual(after.items.map((item: any) => item.id), [f.a.operationId]);
  } finally { await f.close(); }
});
test('Send now rejects stale revisions before an owner call and unknown delivery never replays after restart', async () => {
  const f = await fixture(); try {
    const old = await f.page(); await f.backend.queue.mutate(f.scope, 'chat-01', { operationId: randomUUID(), action: 'edit', itemId: f.a.operationId, expectedRevision: old.revision, text: 'Concurrent edit' });
    assert.equal((await f.send({ operationId: randomUUID(), action: 'send_now', itemId: f.a.operationId, expectedRevision: old.revision })).statusCode, 409); assert.equal(f.adapter.sent.length, 0);
    let calls = 0; f.adapter.send = async () => { calls++; throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); };
    const request = { operationId: randomUUID(), action: 'send_now', itemId: f.a.operationId, expectedRevision: (await f.page()).revision };
    assert.equal((await f.send(request)).statusCode, 504); await f.restart(); assert.equal((await f.send(request)).statusCode, 504); assert.equal(calls, 1);
    const after = await f.page(); assert.equal(after.items[0].state, 'uncertain'); assert.equal(after.items[0].canSendNow, false); assert.equal(after.items[1].id, f.b.operationId); assert.equal(after.paused, true);
  } finally { await f.close(); }
});
test('a claimed queued row cannot be sent twice while its first owner call is in flight', async () => {
  const f = await fixture(); let release!: () => void; const held = new Promise<void>(resolve => { release = resolve; });
  let entered!: () => void; const started = new Promise<void>(resolve => { entered = resolve; });
  try {
    let calls = 0; f.adapter.send = async () => { calls++; entered(); await held; return 'steer'; };
    const request = { operationId: randomUUID(), action: 'send_now', itemId: f.a.operationId, expectedRevision: (await f.page()).revision };
    const first = f.send(request); await Promise.race([started, new Promise((_, reject) => setTimeout(() => reject(Error('No owner dispatch')), 1000))]);
    const current = await f.page(); assert.equal(current.items[0].state, 'dispatching'); assert.equal(current.items[0].canSendNow, false);
    const duplicate = await f.send({ ...request, operationId: randomUUID(), expectedRevision: current.revision }); assert.equal(duplicate.statusCode, 409); assert.equal(calls, 1);
    release(); assert.equal((await first).statusCode, 200);
  } finally { release(); await f.close(); }
});

test('Send now and the automatic worker cannot claim the same row after concurrent idle lookup', async () => {
  const f = await fixture(); let release!: () => void; const held = new Promise<void>(resolve => { release = resolve; });
  let entered!: () => void; const lookup = new Promise<void>(resolve => { entered = resolve; });
  try {
    await f.backend.queue.mutate(f.scope, 'chat-01', { operationId: randomUUID(), action: 'resume', itemId: f.a.operationId, expectedRevision: (await f.page()).revision });
    f.adapter.queueReady = async () => { entered(); await held; return true; };
    const worker = f.backend.queue.tick(); await lookup;
    const response = await f.send({ operationId: randomUUID(), action: 'send_now', itemId: f.a.operationId, expectedRevision: (await f.page()).revision });
    assert.equal(response.statusCode, 200, response.body); release(); await worker;
    assert.equal(f.adapter.sent.length, 1); assert.equal(f.adapter.sent[0]!.input.operationId, f.a.operationId);
    assert.deepEqual((await f.page()).items.map((item: any) => item.id), [f.b.operationId]);
  } finally { release(); await f.close(); }
});

test('Send now pins the dispatch account and revalidates it before returning private queued rows', async () => {
  const f = await fixture(); let release!: () => void; const held = new Promise<void>(resolve => { release = resolve; });
  let entered!: () => void; const started = new Promise<void>(resolve => { entered = resolve; });
  let pending: ReturnType<typeof f.send> | undefined;
  try {
    let calls = 0;
    f.adapter.send = async (_id, _input, _attachments, expectedEpoch?: string) => {
      assert.equal(expectedEpoch, f.adapter.epoch);
      calls++; entered(); await held; return 'steer';
    };
    pending = f.send({ operationId: randomUUID(), action: 'send_now', itemId: f.b.operationId, expectedRevision: (await f.page()).revision });
    await started; f.adapter.epoch = 'other-synthetic-account'; release();
    const response = await pending;
    assert.equal(response.statusCode, 409, response.body); assert.equal(response.json().error, 'source_changed'); assert.equal(calls, 1);
    assert.ok(!response.body.includes(f.a.text)); assert.ok(!response.body.includes(f.b.text));
  } finally { release(); await pending; await f.close(); }
});
