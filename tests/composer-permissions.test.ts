import test from 'node:test';
import assert from 'node:assert/strict';
import { StatusFrames } from '#legacy-bff/codex/stream';
import { patchStatus } from '#legacy-bff/codex/ipc';
import { DesktopStatus } from '#legacy-bff/codex/ipc';
import { observePermissions, permissionFields } from '#legacy-bff/codex/permissions';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { randomUUID } from 'node:crypto';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { permissionOverrides } from '#legacy-bff/codex/permissions';

async function project(value: unknown) {
  const output: any[] = [], frames = new StatusFrames(value => output.push(value));
  const body = Buffer.from(JSON.stringify(value)), header = Buffer.alloc(4); header.writeUInt32LE(body.length);
  await frames.feed(Buffer.concat([header, body]));
  return output[0];
}

test('permission observation retains the owner policy separately from private transcript and instructions', async () => {
  const policy = { approvalPolicy: 'on-request', approvalsReviewer: 'auto_review', activePermissionProfile: null,
    sandboxPolicy: { type: 'workspaceWrite', writableRoots: ['/synthetic/project'], networkAccess: false, excludeSlashTmp: true }, runtimeWorkspaceRoots: ['/synthetic/extra'] };
  const projected = await project({ type: 'broadcast', params: { change: { type: 'snapshot', conversationState: {
    currentPermissions: policy,
    latestThreadSettings: { approvalsReviewer: 'user', developerInstructions: 'DO_NOT_RETAIN', cwd: 'DO_NOT_RETAIN' },
    turns: [{ turnId: 'turn', status: 'completed', items: [{ text: 'DO_NOT_RETAIN'.repeat(10000) }] }],
  } } } });
  const state = projected.params.change.conversationState;
  assert.ok(state.currentPermissions, 'The existing owner policy must survive projection');
  assert.deepEqual(JSON.parse(JSON.stringify(state.currentPermissions)), policy);
  assert.deepEqual({ ...state.latestThreadSettings }, { approvalsReviewer: 'user' });
  assert.ok(!JSON.stringify(projected).includes('DO_NOT_RETAIN'));
  const patched = await project({ type: 'broadcast', params: { change: { type: 'patches', patches: [
    { op: 'replace', path: ['currentPermissions', 'sandboxPolicy', 'networkAccess'], value: true },
    { op: 'replace', path: ['latestThreadSettings', 'approvalsReviewer'], value: 'auto_review' },
    { op: 'replace', path: ['latestThreadSettings', 'developerInstructions'], value: 'DO_NOT_RETAIN' },
  ] } } });
  const updated = patchStatus(state, patched.params.change.patches);
  assert.equal(updated.currentPermissions.sandboxPolicy.networkAccess, true);
  assert.equal(updated.latestThreadSettings.approvalsReviewer, 'auto_review');
  assert.ok(!JSON.stringify(updated).includes('DO_NOT_RETAIN'));
});

const standard = { approvalPolicy: 'on-request', approvalsReviewer: 'auto_review', activePermissionProfile: null,
  sandboxPolicy: { type: 'workspaceWrite', writableRoots: ['/synthetic/project'], networkAccess: false } };
const all = ['default', 'auto-review', 'read-only', 'full-access'];

function sendingFixture() {
  const adapter = new RealCodex('unused-test-executable'), writes: any[] = [];
  const owner: any = { owner: 'owner', mode: 'default', settings: { resumeState: 'resumed', model: 'test-model', reasoningEffort: 'low', permissionObservation: { current: standard, latest: {} } } };
  (adapter as any).identity = async () => 'source';
  (adapter as any).writable = async () => ({ cwd: '/synthetic/project' });
  (adapter as any).choices = async () => ({ models: [{ id: 'test-model', efforts: ['low'], defaultEffort: 'low' }], plugins: [], pluginsAvailable: true });
  (adapter as any).currentOwner = async () => owner;
  adapter.rpc.permissionRequirements = async () => ({ requirements: null });
  adapter.status.command = async (...args) => { writes.push(args); };
  return { adapter, writes, owner, message: { operationId: randomUUID(), text: 'Synthetic', model: 'test-model', effort: 'low', pluginIds: [], attachmentIds: [] } };
}

test('an explicit permission choice travels with the next message while an inherited choice sends no overrides', async () => {
  const { adapter, writes, message } = sendingFixture();
  try {
    await adapter.send('synthetic', { ...message, permission: 'read-only' } as any, [], 'source');
    const submitted = writes[0][2].turnStart;
    assert.equal(submitted.request.approvalPolicy, 'on-request');
    assert.equal(submitted.request.approvalsReviewer, 'user');
    assert.deepEqual(submitted.request.sandboxPolicy, { type: 'readOnly' });
    assert.equal(submitted.request.permissions, null);
    assert.deepEqual(submitted.context, { inheritThreadSettings: true });
    await adapter.send('synthetic', { ...message, operationId: randomUUID() }, [], 'source');
    for (const field of ['approvalPolicy', 'approvalsReviewer', 'sandboxPolicy', 'permissions']) assert.equal(Object.hasOwn(writes[1][2].turnStart.request, field), false);
  } finally { await adapter.close(); }
});

test('permission presets preserve inheritance and validate host limits before changing model or sending', async () => {
  assert.deepEqual(permissionOverrides('auto-review', '/synthetic/project', standard, undefined, { requirements: null }), {});
  assert.deepEqual(permissionOverrides('default', '/synthetic/project', standard, undefined, { requirements: null }), {
    approvalPolicy: 'on-request', approvalsReviewer: 'user', permissions: null,
    sandboxPolicy: { type: 'workspaceWrite', writableRoots: ['/synthetic/project'], networkAccess: false, excludeTmpdirEnvVar: false, excludeSlashTmp: false },
  });
  assert.deepEqual(permissionOverrides('full-access', null, standard, undefined, { requirements: null }), {
    approvalPolicy: 'never', approvalsReviewer: 'user', permissions: null, sandboxPolicy: { type: 'dangerFullAccess' },
  });
  const { adapter, owner, writes, message } = sendingFixture();
  owner.settings.model = 'previous-model';
  adapter.status.updateModelSettings = async () => { throw new Error('No model side effect before permission validation'); };
  try {
    for (const requirements of [undefined, { requirements: { allowedSandboxModes: [] } }, { requirements: { allowedPermissionProfiles: { managed: true } } }]) {
      adapter.rpc.permissionRequirements = async () => requirements;
      await assert.rejects(adapter.send('synthetic', { ...message, permission: 'read-only' }, [], 'source'), (error: any) => error.code === 'permission_unavailable');
    }
    adapter.rpc.permissionRequirements = async () => { throw new Error('Read failed'); };
    await assert.rejects(adapter.send('synthetic', { ...message, permission: 'read-only' }, [], 'source'), (error: any) => error.code === 'permission_unavailable');
    assert.equal(writes.length, 0);
  } finally { await adapter.close(); }
});

test('new permission intent waits for idle and is rechecked immediately before dispatch', async () => {
  const { adapter, owner, writes, message } = sendingFixture();
  try {
    owner.activeTurnId = 'active';
    await assert.rejects(adapter.send('synthetic', { ...message, permission: 'read-only' }, [], 'source'), (error: any) => error.code === 'permission_requires_idle');
    await assert.rejects(adapter.send('synthetic', { ...message, permission: 'read-only' }, [], 'source', true), (error: any) => error.code === 'queue_waiting');
    assert.equal(writes.length, 0);
    assert.equal(await adapter.send('synthetic', { ...message, permission: 'auto-review' }, [], 'source'), 'steer', 'Unchanged permissions preserve the existing steering behavior');
    assert.equal(Object.hasOwn(writes[0][2].turnStart.request, 'sandboxPolicy'), false);
    writes.length = 0; delete owner.activeTurnId;
    let reads = 0;
    (adapter as any).currentOwner = async () => { if (++reads === 2) owner.activeTurnId = 'racing-turn'; return owner; };
    await assert.rejects(adapter.send('synthetic', { ...message, permission: 'read-only' }, [], 'source'), (error: any) => error.code === 'permission_requires_idle');
    assert.equal(writes.length, 0);
  } finally { await adapter.close(); }
});

test('HTTP accepts only preset IDs and durable queued edits/retries preserve the original permission choice', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-mobile-permission-'));
  const adapter = new MockCodex(false), delivered: any[] = [];
  let ready = false;
  adapter.queueReady = async () => ready;
  adapter.sendQueued = async (_id, message) => { delivered.push(message); };
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const paired = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic', operationId: randomUUID() } });
    const headers = { authorization: 'Bearer ' + paired.json().accessToken }, url = '/v1/threads/chat-01/messages', queueUrl = '/v1/threads/chat-01/queue';
    const payload = { operationId: randomUUID(), text: 'Queued permission', model: 'example-fast', effort: 'low', pluginIds: [], attachmentIds: [], delivery: 'queue', permission: 'read-only' };
    assert.equal((await backend.app.inject({ method: 'POST', url, payload })).statusCode, 401);
    for (const permission of ['invented', { sandboxPolicy: 'dangerFullAccess' }, null]) assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: { ...payload, permission } })).statusCode, 400);
    for (let repeat = 0; repeat < 2; repeat++) assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload })).statusCode, 200);
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: { ...payload, permission: 'full-access' } })).statusCode, 409);
    let page = (await backend.app.inject({ url: queueUrl, headers })).json();
    assert.equal(page.items.length, 1); assert.equal(page.items[0].message.permission, 'read-only');
    assert.equal((await backend.app.inject({ method: 'POST', url: queueUrl, headers, payload: { operationId: randomUUID(), expectedRevision: page.revision, action: 'edit', itemId: page.items[0].id, text: 'Edited text' } })).statusCode, 200);
    await backend.app.close();
    backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
    page = (await backend.app.inject({ url: queueUrl, headers })).json();
    assert.equal(page.items[0].message.permission, 'read-only'); assert.equal(page.items[0].message.text, 'Edited text');
    assert.equal(delivered.length, 0); ready = true; await backend.queue.tick(); await backend.queue.tick();
    assert.equal(delivered.length, 1); assert.equal(delivered[0].permission, 'read-only'); assert.equal(delivered[0].text, 'Edited text');
  } finally {
    await backend.app.close();
    assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep));
    await rm(directory, { recursive: true });
  }
});

test('permission classification preserves presets, next-turn overrides and explicit profile precedence', () => {
  const first = observePermissions(standard, undefined, { requirements: null });
  assert.equal(first.known, true); assert.equal(first.current, 'auto-review'); assert.deepEqual(first.available, all);
  assert.equal(first.canSelect, false, 'Observation is not permission to enable an unaudited command');
  assert.equal(observePermissions(standard, { approvalsReviewer: 'user' }, { requirements: null }).current, 'default');
  assert.equal(observePermissions({ ...standard, approvalsReviewer: 'guardian_subagent' }, undefined, { requirements: null }).current, 'auto-review');
  assert.equal(observePermissions(standard, { approvalsReviewer: 'user', sandboxPolicy: { type: 'readOnly' } }, { requirements: null }).current, 'read-only');
  assert.equal(observePermissions(standard, { approvalPolicy: 'never', approvalsReviewer: 'user', sandboxPolicy: { type: 'dangerFullAccess' } }, { requirements: null }).current, 'full-access');
  const named = { ...standard, activePermissionProfile: { id: 'private-profile', label: 'Private label' } };
  assert.equal(observePermissions(named, undefined, { requirements: null }).current, 'custom');
  assert.equal(observePermissions(named, { permissions: null }, { requirements: null }).current, 'auto-review');
  assert.equal(observePermissions(standard, { permissions: 'private-profile', activePermissionProfile: null }, { requirements: null }).current, 'auto-review');
  assert.ok(!JSON.stringify(observePermissions(named, undefined, { requirements: null })).includes('private-profile'));
});

test('unknown permission fields and custom rules are never advertised as a default preset', () => {
  for (const sandboxPolicy of [
    { ...standard.sandboxPolicy, networkAccess: true },
    { ...standard.sandboxPolicy, excludeSlashTmp: true },
    { ...standard.sandboxPolicy, newNativeRestriction: { value: 'private' } },
    { ...standard.sandboxPolicy, readOnlyAccess: { type: 'restricted', roots: ['/synthetic/private'] } },
    { type: 'externalSandbox', networkAccess: 'enabled' },
  ]) assert.equal(observePermissions({ ...standard, sandboxPolicy }, undefined, { requirements: null }).current, 'custom');
  assert.equal(observePermissions({ ...standard, approvalPolicy: { reject: { sandbox_approval: true } } }, undefined, { requirements: null }).current, 'custom');
  for (const source of [undefined, {}, { ...standard, activePermissionProfile: undefined, permissions: undefined }, { ...standard, sandboxPolicy: null },
    { ...standard, sandboxPolicy: {} }, { ...standard, approvalPolicy: false }, { ...standard, activePermissionProfile: {} },
    { ...standard, approvalsReviewer: '' }, { ...standard, runtimeWorkspaceRoots: ['x'.repeat(2049)] }]) {
    // Truly absent profile fields (rather than JS-only undefined) are unknown.
    const parsed = source && JSON.parse(JSON.stringify(source));
    assert.equal(observePermissions(parsed, undefined, { requirements: null }).known, false);
  }
  const overBudget = permissionFields({ ...standard, sandboxPolicy: { type: 'workspaceWrite', writableRoots: ['x'.repeat(17000)] } });
  assert.equal(observePermissions(overBudget, undefined, { requirements: null }).known, false);
  assert.equal(permissionFields(overBudget).permissionObservationInvalid, true, 'Reprojection must not clear invalid-source evidence');
});

test('permission requirements distinguish absent reads, unrestricted null, empty denials and named-profile restrictions', () => {
  for (const failed of [undefined, null, {}, { requirements: [] }, { requirements: { allowedSandboxModes: 'workspace-write' } }]) {
    const result = observePermissions(standard, undefined, failed);
    assert.equal(result.known, false); assert.deepEqual(result.available, []);
  }
  assert.deepEqual(observePermissions(standard, undefined, { requirements: null }).available, all);
  assert.deepEqual(observePermissions(standard, undefined, { requirements: { allowedSandboxModes: [] } }).available, []);
  assert.deepEqual(observePermissions(standard, undefined, { requirements: { allowedApprovalPolicies: ['on-request'], allowedApprovalsReviewers: ['guardian_subagent'] } }).available, ['auto-review']);
  assert.deepEqual(observePermissions(standard, undefined, { requirements: { allowedPermissionProfiles: { managed: true } } }).available, []);
  assert.deepEqual(observePermissions(standard, undefined, { requirements: { autoReview: { enabled: false } } }).available, ['default', 'read-only', 'full-access']);
});

test('policy object fragments require a new complete snapshot and unknown whole-policy members are preserved', async () => {
  const source = { type: 'broadcast', params: { change: { type: 'patches', patches: [
    // The native JSON serializer is allowed to write value before path.
    { op: 'replace', value: { ...standard.sandboxPolicy, futureRestriction: true }, path: ['currentPermissions', 'sandboxPolicy'] },
  ] } } };
  const projected = await project(source);
  assert.throws(() => patchStatus({ currentPermissions: standard }, projected.params.change.patches), /fresh snapshot/);
  source.params.change.patches = [{ op: 'replace', value: { ...standard, sandboxPolicy: { ...standard.sandboxPolicy, futureRestriction: true } } as any, path: ['currentPermissions'] }];
  const complete = await project(source), state = patchStatus({}, complete.params.change.patches);
  assert.equal(state.currentPermissions.sandboxPolicy.futureRestriction, true);
  assert.equal(observePermissions(state.currentPermissions, undefined, { requirements: null }).current, 'custom');
});

test('permission observations are discarded when the matching owner or its current stream is unavailable', async () => {
  const status = new DesktopStatus(); status.available = true;
  (status as any).follow = async () => {};
  const entry = { owner: 'owner-a', summary: { currentPermissions: standard, latestThreadSettings: {} } as any, thread: {} };
  (status as any).interests.set('synthetic', entry);
  let owner = 'owner-a';
  (status as any).request = async (method: string) => method === 'thread-owner-discovery' ? { resultType: 'success', handledByClientId: owner }
    : { resultType: 'success', result: { settings: { model: 'synthetic', reasoningEffort: 'low', resumeState: 'resumed' } } };
  assert.deepEqual((await status.ownerSettings('synthetic')).settings.permissionObservation.current, standard);
  owner = 'owner-b'; assert.equal((await status.ownerSettings('synthetic')).settings.permissionObservation, undefined);
  owner = 'owner-a'; entry.summary = undefined;
  assert.equal((await status.ownerSettings('synthetic')).settings.permissionObservation, undefined);
});

test('composer permission read exposes only bounded enums and cannot issue writes or weaken requirements failures', async () => {
  const adapter = new RealCodex('unused-test-executable'), calls: string[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', settings: { resumeState: 'resumed', model: 'synthetic', permissionObservation: { current: standard, latest: {} } } });
  adapter.rpc.request = async method => {
    calls.push(method);
    if (method === 'thread/read') return { thread: { id: 'synthetic' } };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'model/list' || method === 'thread/turns/list') return { data: [] };
    throw new Error('Unexpected method ' + method);
  };
  let fail = false;
  adapter.rpc.permissionRequirements = async () => { calls.push('configRequirements/read'); if (fail) throw new Error('Unavailable'); return { requirements: null }; };
  adapter.status.command = async () => { throw new Error('Reading must never write'); };
  try {
    const options = await adapter.composer('synthetic');
    assert.equal(options.permissions?.current, 'auto-review'); assert.equal(options.permissions?.canSelect, true);
    assert.ok(!JSON.stringify(options).includes('/synthetic/project'));
    fail = true; assert.equal((await adapter.composer('synthetic')).permissions?.known, false);
    assert.ok(calls.every(method => ['thread/read', 'model/list', 'plugin/installed', 'thread/turns/list', 'configRequirements/read'].includes(method)));
  } finally { await adapter.close(); }
});
