import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import test from 'node:test';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { PushObserver } from '../dist/legacy/services/bff/push-observer.js';

test('BFF shutdown waits for a dispatched fallback queue item to settle', { timeout: 10000 }, async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-mobile-shutdown-'));
  const adapter = new MockCodex(false);
  let entered, acknowledge;
  const dispatch = new Promise(resolve => { entered = resolve; });
  const ownerAck = new Promise(resolve => { acknowledge = resolve; });
  adapter.queueReady = async () => true;
  adapter.sendQueued = async () => { entered(); await ownerAck; return 'send'; };
  const { app, auth, queue } = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic' });
  let closing;
  try {
    const { secret } = await auth.enrollment();
    const pair = await app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic', operationId: randomUUID() } });
    assert.equal(pair.statusCode, 200);
    const scope = `${auth.identity.accountEpoch}:${pair.json().deviceId}`;
    await queue.enqueue(scope, 'chat-01', { operationId: randomUUID(), text: 'Synthetic queued work', model: null, effort: null, pluginIds: [], attachmentIds: [] });
    await Promise.race([dispatch, delay(5000).then(() => { throw Error('Fixture never dispatched'); })]);
    assert.equal((await queue.page(scope, 'chat-01')).items[0].state, 'dispatching');
    closing = app.close();
    assert.equal(await Promise.race([closing.then(() => 'closed'), delay(150, 'draining')]), 'draining');
    acknowledge();
    await closing;
    assert.deepEqual((await queue.page(scope, 'chat-01')).items, []);
  } finally {
    acknowledge();
    await (closing ?? app.close());
    await rm(directory, { recursive: true, force: true });
  }
});

test('push observer shutdown drains IPC notification persistence and refuses later callbacks', async () => {
  let finish;
  const pending = new Promise(resolve => { finish = resolve; });
  let writes = 0, completed = false;
  const observer = new PushObserver(new MockCodex(), {
    hasTargets: () => true,
    enqueue: async () => { writes++; await pending; completed = true; },
    clearSource: async () => {},
    tick: async () => {},
  }, Date.now, () => {}, 'mock-account-v1');
  const notify = () => observer.status.onPushState(
    { id: 'synthetic-chat', title: 'Synthetic' },
    { resumeState: 'resumed', requests: [] },
    { resumeState: 'resumed', requests: [{}] },
  );
  notify();
  assert.equal(writes, 1);
  const closing = observer.close();
  try {
    assert.equal(await Promise.race([closing.then(() => 'closed'), delay(25, 'draining')]), 'draining');
    notify();
    assert.equal(writes, 1);
  } finally {
    finish();
    await closing;
  }
  assert.equal(completed, true);
});
