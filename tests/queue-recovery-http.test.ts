import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError, type Adapter, type NativeQueueItem } from '#legacy-bff/domain';

test('HTTP recovery reports an undispatched verification refusal that version 21 can clear and later delivers exactly once', async t => {
  let now = Date.now(); t.mock.method(Date, 'now', () => now);
  const directory = await mkdtemp(path.join(os.tmpdir(), 'queue-recovery-http-'));
  const adapter = new MockCodex(true), transport: Adapter = adapter;
  const original: NativeQueueItem = { id: 'synthetic-row', clientUserMessageId: randomUUID(), input: [{ type: 'text', text: 'Keep the full original request' }] };
  let queued = true, inspect: 'unknown' | 'absent' = 'unknown', deliveries = 0;
  adapter.readSharedQueue = async id => ({ schemaVersion: 1, threadId: id, source: 'codex', revision: queued ? 'queued' : 'empty', observedAt: now, items: queued ? [{ id: original.id, message: { operationId: original.clientUserMessageId, text: 'Original request', model: null, effort: null, pluginIds: [], attachmentIds: [] }, attachments: [], state: 'queued', error: null, createdAt: now, canSendNow: true }] : [] });
  transport.sendSharedNow = async (_id, _itemId, _epoch, hooks) => { await hooks.reserve(original); queued = false; await hooks.claimed(); throw new HttpError(422, 'command_rejected', 'Synthetic known refusal before sending'); };
  transport.reconcileShared = async () => inspect;
  transport.recoverShared = async (_id, item) => { assert.deepEqual(item.input, original.input); assert.ok(item.recoveryClientId); deliveries++; };
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` }, url = '/v1/threads/chat-03/queue';
    const get = () => backend.app.inject({ url, headers });
    const post = (payload: object) => backend.app.inject({ url, method: 'POST', headers, payload });
    const first = (await get()).json();
    assert.equal((await post({ operationId: randomUUID(), expectedRevision: first.revision, itemId: original.id, action: 'send_now' })).statusCode, 422);
    const saved = (await get()).json(), itemId = saved.legacyItems[0].id;
    const waiting = await post({ operationId: randomUUID(), expectedRevision: saved.revision, itemId, action: 'send_saved_now' });
    assert.equal(waiting.statusCode, 409); assert.equal(waiting.json().error, 'queue_conflict');
    assert.match(waiting.json().message, /Nothing was sent/); assert.equal(deliveries, 0);
    assert.equal((await get()).json().legacyItems[0].canSendNow, false);
    now += 6000; inspect = 'absent';
    const ready = (await get()).json(); assert.equal(ready.legacyItems[0].canSendNow, true);
    const request = { operationId: randomUUID(), expectedRevision: ready.revision, itemId, action: 'send_saved_now' };
    assert.equal((await post(request)).statusCode, 200); assert.equal((await post(request)).statusCode, 200);
    assert.equal(deliveries, 1); assert.equal((await get()).json().legacyItems.length, 0);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'queue-recovery-http-'))); await rm(directory, { recursive: true }); }
});
