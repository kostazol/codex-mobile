import test from 'node:test';
import assert from 'node:assert/strict';
import { StatusFrames } from '#legacy-bff/codex/stream';
import { DesktopStatus, patchStatus } from '#legacy-bff/codex/ipc';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { randomUUID } from 'node:crypto';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';

async function project(value: unknown) {
  const output: any[] = [], frames = new StatusFrames(value => output.push(value));
  const body = Buffer.from(JSON.stringify(value)), header = Buffer.alloc(4); header.writeUInt32LE(body.length);
  await frames.feed(Buffer.concat([header, body]));
  return output[0];
}

test('speed observation keeps null distinct from missing and discards private non-policy settings', async () => {
  const source = { serviceTier: null, model: 'private-model', developerInstructions: 'private-instructions', sandboxPolicy: { type: 'dangerFullAccess' }, cwd: 'private-path' };
  const snapshot = await project({ type: 'broadcast', params: { change: { type: 'snapshot', conversationState: { latestThreadSettings: source } } } });
  assert.deepEqual(JSON.parse(JSON.stringify(snapshot.params.change.conversationState.latestThreadSettings)), { serviceTier: null, sandboxPolicy: { type: 'dangerFullAccess' } });
  for (const value of ['priority', null]) {
    const projected = await project({ type: 'broadcast', params: { change: { type: 'patches', patches: [
      { op: 'replace', path: ['latestThreadSettings'], value: { ...source, serviceTier: value } },
      { op: 'replace', path: ['latestThreadSettings', 'developerInstructions'], value: 'private-new' },
    ] } } });
    const state = patchStatus({}, projected.params.change.patches);
    assert.deepEqual(JSON.parse(JSON.stringify(state.latestThreadSettings)), { serviceTier: value, sandboxPolicy: { type: 'dangerFullAccess' } });
    const removed = patchStatus(state, [{ op: 'remove', path: ['latestThreadSettings', 'serviceTier'] }]);
    assert.equal(Object.hasOwn(removed.latestThreadSettings, 'serviceTier'), false);
  }
});

test('speed route authenticates, journals one action across retries and retains uncertainty without duplicate writes', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-mobile-speed-'), directory = await mkdtemp(prefix);
  const adapter = new MockCodex(), writes: any[] = [];
  let uncertain = false;
  (adapter as any).changeSpeed = async (...args: any[]) => { writes.push(args); if (uncertain) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic unconfirmed setting'); };
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const paired = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic', operationId: randomUUID() } });
    const headers = { authorization: `Bearer ${paired.json().accessToken}` }, url = '/v1/threads/chat-03/composer/speed';
    const payload = { operationId: randomUUID(), model: 'example-fast', effort: 'low', tier: null, expected: { model: 'example-fast', effort: 'low', tier: 'priority' } };
    assert.equal((await backend.app.inject({ method: 'POST', url, payload })).statusCode, 401);
    const first = await backend.app.inject({ method: 'POST', url, payload, headers });
    assert.equal(first.statusCode, 200); assert.equal(first.json().action, 'settings'); assert.equal(first.json().status, 'accepted');
    await backend.app.close();
    backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
    assert.equal((await backend.app.inject({ method: 'POST', url, payload, headers })).json().status, 'accepted');
    assert.equal(writes.length, 1);
    assert.equal((await backend.app.inject({ method: 'POST', url, payload: { ...payload, tier: 'priority' }, headers })).statusCode, 409);
    uncertain = true;
    const second = { ...payload, operationId: randomUUID() };
    for (let i = 0; i < 2; i++) assert.equal((await backend.app.inject({ method: 'POST', url, payload: second, headers })).json().status, 'uncertain');
    assert.equal(writes.length, 2);
    const invalid = await backend.app.inject({ method: 'POST', url, payload: { ...payload, operationId: randomUUID(), permissions: 'danger-full-access' }, headers });
    assert.equal(invalid.statusCode, 400); assert.equal(writes.length, 2);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(prefix)); await rm(directory, { recursive: true }); }
});

test('speed change updates only chosen next-turn settings and never starts a turn or resets permissions', async () => {
  const adapter = new RealCodex('unused-test-executable'), writes: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  let settings: any = { model: 'model', reasoningEffort: 'low', resumeState: 'resumed', serviceTier: null };
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'plan', settings: { ...settings }, activeTurnId: 'active' });
  adapter.rpc.request = async (method: string) => {
    if (method === 'account/read') return { account: { id: 'synthetic', type: 'chatgpt' } };
    if (method === 'thread/read') return { thread: { id: 'synthetic' } };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'model/list') return { data: [{ model: 'model', supportedReasoningEfforts: [{ reasoningEffort: 'low' }], serviceTiers: [{ id: 'priority', name: 'Fast' }] }] };
    throw Error('Unexpected operation ' + method);
  };
  (adapter.status as any).updateComposerSettings = async (...args: any[]) => {
    writes.push(args); settings = { ...settings, model: args[2].model, reasoningEffort: args[2].effort, serviceTier: args[2].serviceTier };
  };
  const input = { operationId: randomUUID(), model: 'model', effort: 'low', tier: 'priority', expected: { model: 'model', effort: 'low', tier: null } };
  try {
    await (adapter as any).changeSpeed('synthetic', input);
    assert.deepEqual(writes, [['owner', 'synthetic', { model: 'model', effort: 'low', serviceTier: 'priority' }, { model: 'model', effort: 'low' }]]);
    await assert.rejects((adapter as any).changeSpeed('synthetic', input), (e: any) => e.code === 'composer_settings_conflict');
    assert.equal(writes.length, 1);
    await assert.rejects((adapter as any).changeSpeed('synthetic', { ...input, tier: 'invented', expected: { ...input.expected, tier: 'priority' } }), (e: any) => e.code === 'invalid_service_tier');
    assert.equal(writes.length, 1);
    await (adapter as any).changeSpeed('synthetic', { ...input, tier: null, expected: { ...input.expected, tier: 'priority' } });
    assert.equal((writes as any[]).at(-1)[2].serviceTier, null, 'Normal speed is an explicit clear, not an omitted field');
  } finally { await adapter.close(); }
});

test('speed IPC preserves a clear value, condition and unknown acknowledgement', async () => {
  const status = new DesktopStatus(), calls: any[] = [];
  (status as any).request = async (...args: any[]) => { calls.push(args); return { resultType: 'success', method: 'thread-follower-update-thread-settings', result: { applied: true } }; };
  await (status as any).updateComposerSettings('owner', 'synthetic', { model: 'model', effort: 'low', serviceTier: null }, { model: 'old', effort: 'high' });
  assert.deepEqual(calls[0], ['thread-follower-update-thread-settings', { conversationId: 'synthetic', threadSettings: { model: 'model', effort: 'low', serviceTier: null }, condition: { ifModelEquals: 'old', ifEffortEquals: 'high' } }, 2, 'owner', 10000]);
  (status as any).request = async () => ({ resultType: 'success', method: 'thread-follower-update-thread-settings', result: {} });
  await assert.rejects((status as any).updateComposerSettings('owner', 'synthetic', { model: 'model', effort: 'low', serviceTier: 'priority' }, { model: 'model', effort: 'low' }), (e: any) => e.code === 'command_outcome_unknown');
});

test('owner speed is available only from its matching current stream, never a previous owner or a reset stream', async () => {
  const status = new DesktopStatus(); status.available = true;
  (status as any).interests.set('synthetic', { owner: 'owner-a', summary: { latestThreadSettings: { serviceTier: null } }, thread: {} });
  let owner = 'owner-a';
  (status as any).request = async (method: string) => method === 'thread-owner-discovery'
    ? { resultType: 'success', handledByClientId: owner }
    : { resultType: 'success', result: { settings: { model: 'model', reasoningEffort: 'low', resumeState: 'resumed' } } };
  assert.equal((await status.ownerSettings('synthetic') as any).settings.serviceTier, null);
  owner = 'owner-b';
  assert.equal(Object.hasOwn((await status.ownerSettings('synthetic')).settings, 'serviceTier'), false);
  owner = 'owner-a'; (status as any).interests.get('synthetic').summary = undefined;
  assert.equal(Object.hasOwn((await status.ownerSettings('synthetic')).settings, 'serviceTier'), false);
});

test('composer exposes bounded source service tiers without inventing speed when the owner did not publish it', async () => {
  const adapter = new RealCodex('unused-test-executable');
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  let known = true;
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', settings: { model: 'model', reasoningEffort: 'low', resumeState: 'resumed', ...(known ? { serviceTier: null } : {}) } });
  adapter.rpc.request = async (method: string) => {
    if (method === 'thread/read') return { thread: { id: 'synthetic' } };
    if (method === 'thread/turns/list') return { data: [] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'model/list') return { data: [{ model: 'model', serviceTiers: [
      { id: 'priority', name: 'Fast', description: 'Synthetic fast tier' },
      { id: 'ultrafast', name: 'Ultra fast', description: 'Synthetic ultra tier' },
    ] }] };
    throw Error('Unexpected read ' + method);
  };
  try {
    const first: any = await adapter.composer('synthetic');
    assert.deepEqual(first.models[0].serviceTiers, [{ id: 'priority', label: 'Fast', description: 'Synthetic fast tier' }, { id: 'ultrafast', label: 'Ultra fast', description: 'Synthetic ultra tier' }]);
    assert.deepEqual(first.speed, { known: true, selectedTier: null });
    known = false;
    assert.deepEqual((await adapter.composer('synthetic') as any).speed, { known: false, selectedTier: null });
  } finally { await adapter.close(); }
});
