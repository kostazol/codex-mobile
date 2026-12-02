import test from 'node:test';
import assert from 'node:assert/strict';
import { projectTurnFailure } from '../dist/legacy/services/bff/codex/activity.js';
import { RealCodex } from '../dist/legacy/services/bff/codex/adapter.js';

const failed = { id: 'failed-turn', status: 'failed', error: { codexErrorInfo: 'serverOverloaded', message: 'private upstream detail' } };

test('terminal capacity failure is visible with bounded codes and no upstream details', () => {
  assert.deepEqual(projectTurnFailure(failed), { turnId: 'failed-turn', kind: 'capacity' });
  assert.deepEqual(projectTurnFailure({ ...failed, error: { codexErrorInfo: 'usageLimitExceeded' } }), { turnId: 'failed-turn', kind: 'usage_limit' });
  assert.equal(projectTurnFailure({ ...failed, status: 'inProgress' }), undefined);
  assert.equal(projectTurnFailure({ ...failed, id: '../invalid' }), undefined);
});

test('Desktop retries only the current capacity failure with an empty continuation', async () => {
  const adapter = new RealCodex('unused');
  let turn = failed;
  let requests = [];
  let observationCurrent = true;
  adapter.identity = async () => 'epoch';
  adapter.currentOwner = async () => ({ owner: 'owner' });
  adapter.writable = async () => ({ id: 'chat' });
  adapter.status.pendingInputs = async () => ({ owner: 'owner', phase: 'waiting', requests, isCurrent: () => observationCurrent });
  adapter.rpc.request = async () => ({ data: [turn] });
  const calls = [];
  adapter.status.command = async (...args) => { calls.push(args); };
  await assert.rejects(adapter.prepareTurnRetry('chat', 'older', 'epoch'), { code: 'turn_retry_stale' });
  requests = [{}];
  await assert.rejects(adapter.prepareTurnRetry('chat', failed.id, 'epoch'), { code: 'turn_retry_stale' });
  requests = [];
  const dispatch = await adapter.prepareTurnRetry('chat', failed.id, 'epoch');
  observationCurrent = false;
  await assert.rejects(dispatch(), { code: 'turn_retry_observation_changed' });
  assert.equal(calls.length, 0);
  observationCurrent = true;
  await dispatch();
  assert.deepEqual(calls, [['owner', 'thread-follower-start-turn', {
    conversationId: 'chat', turnStart: {
      request: { threadId: 'chat', input: [], turnTrigger: 'capacity_retry_manual' },
      context: { inheritThreadSettings: true }
    }
  }]]);
  turn = { ...failed, status: 'completed' };
  await assert.rejects(adapter.prepareTurnRetry('chat', failed.id, 'epoch'), { code: 'turn_retry_stale' });
});

test('compact failure and retry receipts are shared safely across paired devices', async t => {
  const { mkdtemp, rm } = await import('node:fs/promises');
  const { tmpdir } = await import('node:os');
  const { join } = await import('node:path');
  const { randomUUID } = await import('node:crypto');
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const directory = await mkdtemp(join(tmpdir(), 'mobile-turn-retry-'));
  const adapter = new MockCodex();
  const activity = adapter.activity.bind(adapter);
  adapter.activity = async id => ({
    ...await activity(id), turnId: failed.id, failure: { ...projectTurnFailure(failed), canRetry: true }
  });
  let dispatched = 0;
  let preparing = true;
  let interrupted = true;
  const { HttpError, RetryBeforeDispatch } = await import('../dist/legacy/services/bff/domain.js');
  adapter.prepareTurnRetry = async () => {
    if (preparing) { preparing = false; throw new HttpError(503, 'desktop_state_unavailable', 'Temporary preparation failure', true); }
    if (dispatched) throw new HttpError(409, 'turn_retry_stale', 'A newer turn is visible.');
    return async () => {
      if (interrupted) { interrupted = false; throw new RetryBeforeDispatch(503, 'desktop_state_unavailable', 'Temporary observation failure', true); }
      dispatched++;
    };
  };
  const bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  t.after(async () => { await bff.app.close(); await rm(directory, { recursive: true, force: true }); });
  async function pair(deviceName) {
    const { secret } = await bff.auth.enrollment();
    const response = await bff.app.inject({ method: 'POST', url: '/v1/auth/pair',
      payload: { secret, deviceName, operationId: randomUUID() } });
    assert.equal(response.statusCode, 200);
    return { authorization: 'Bearer ' + response.json().accessToken };
  }
  const first = await pair('First synthetic device'), second = await pair('Second synthetic device');
  const compact = await bff.app.inject({ url: '/v1/threads/chat-01/activity?view=compact', headers: first });
  assert.equal(compact.statusCode, 200);
  assert.deepEqual(compact.json().failure, { turnId: failed.id, kind: 'capacity', canRetry: true });
  assert.deepEqual(compact.json().items, []);
  const retry = headers => bff.app.inject({ method: 'POST', url: '/v1/threads/chat-01/retry-turn', headers,
    payload: { turnId: failed.id } });
  assert.equal((await retry({})).statusCode, 401);
  assert.equal((await retry(first)).statusCode, 503);
  assert.equal((await retry(second)).statusCode, 503);
  assert.equal(dispatched, 0);
  const results = await Promise.all([retry(first), retry(second)]);
  for (const result of results) assert.equal(result.statusCode, 200);
  assert.deepEqual(results[0].json(), results[1].json());
  assert.equal(results[0].json().action, 'retry_turn');
  assert.deepEqual((await retry(second)).json(), results[0].json());
  assert.equal(dispatched, 1);
  assert.deepEqual(adapter.sent, []);
  let uncertainDispatches = 0;
  adapter.prepareTurnRetry = async () => {
    if (uncertainDispatches) throw new HttpError(409, 'turn_retry_stale', 'A newer turn is visible.');
    return async () => {
      uncertainDispatches++;
      throw new HttpError(504, 'command_outcome_unknown', 'Owner acknowledgement lost');
    };
  };
  const retryUnknown = headers => bff.app.inject({ method: 'POST', url: '/v1/threads/chat-01/retry-turn', headers,
    payload: { turnId: 'another-failed-turn' } });
  assert.equal((await retryUnknown(first)).json().status, 'uncertain');
  assert.equal((await retryUnknown(second)).json().status, 'uncertain');
  assert.equal(uncertainDispatches, 1);
});
