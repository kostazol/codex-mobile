import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';

for (const outcome of ['accepted', 'became-busy', 'uncertain'] as const) test(`idle composer submission: ${outcome}`, async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-delivery-'));
  const adapter = new MockCodex(false);
  adapter.queueReady = async () => true;
  let enter!: () => void, release!: () => void, calls = 0;
  const entered = new Promise<void>(r => { enter = r; }), held = new Promise<void>(r => { release = r; });
  adapter.sendQueued = async () => {
    calls++; enter(); await held;
    if (outcome !== 'accepted') throw new HttpError(outcome === 'uncertain' ? 504 : 409,
      outcome === 'uncertain' ? 'command_outcome_unknown' : 'queue_waiting', 'Synthetic delivery outcome');
  };
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic', operationId: randomUUID() } })).json();
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const request = { method: 'POST' as const, url: '/v1/threads/chat-02/messages', headers,
      payload: { operationId: randomUUID(), text: 'One reply', model: 'example-fast', effort: 'low', pluginIds: [], attachmentIds: [], delivery: 'queue' } };
    const pending = backend.app.inject(request);
    // The old enqueue-only implementation returns before entering the transport.
    await Promise.race([entered, pending]);
    assert.equal(calls, 1, 'An idle submission must begin dispatch without first creating a waiting row');
    assert.deepEqual((await backend.app.inject({ url: '/v1/threads/chat-02/queue', headers })).json().items, []);
    release(); const response = await pending;
    const items = (await backend.app.inject({ url: '/v1/threads/chat-02/queue', headers })).json().items;
    if (outcome === 'became-busy') { assert.equal(response.json().action, 'queue'); assert.equal(items[0].state, 'queued'); }
    else { assert.equal(items.length, 0); assert.equal(response.json().status, outcome === 'accepted' ? 'accepted' : 'uncertain'); }
    await backend.app.inject(request); assert.equal(calls, 1, 'Receipt replay must not dispatch or enqueue again');
  } finally { release(); await backend.app.close(); await rm(directory, { recursive: true }); }
});
