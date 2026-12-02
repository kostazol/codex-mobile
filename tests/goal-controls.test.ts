import test from 'node:test';
import assert from 'node:assert/strict';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import { DesktopCodex } from '#legacy-bff/codex/desktop-adapter';
import { goalPage } from '#legacy-bff/codex/goal';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { Ajv } from 'ajv';
import { goalPageSchema } from '../contracts/schemas.js';
import { adapterGoalCases } from '../scripts/goal-compatibility.js';

function fixture() {
  const a = new ServerCodex('unused') as any;
  let goal: any = { threadId: 'synthetic', objective: 'Synthetic objective', status: 'paused', tokensUsed: 10, tokenBudget: 1000, timeUsedSeconds: 1, createdAt: 1, updatedAt: 2 };
  const writes: any[] = [];
  a.start = async () => {}; a.identity = async () => 'epoch'; a.writable = async () => ({}); a.connectSession = async () => {};
  a.rpc.request = async (method: string) => { assert.equal(method, 'thread/goal/get'); return { goal }; };
  a.rpc.goalCommand = async (action: string, params: any) => { writes.push({ action, params }); if (action === 'clear') { goal = null; return { cleared: true }; } goal = { tokensUsed: 0, timeUsedSeconds: 0, createdAt: 1, ...goal, ...params }; return { goal }; };
  return { a, writes, set: (value: any) => { goal = value; }, get: () => goal };
}

test('production goal adapters export the complete create and control journey for native clients', async () => {
  const cases = await adapterGoalCases(), validate = new Ajv().compile(goalPageSchema);
  for (const page of Object.values(cases)) assert.equal(validate(page), true, JSON.stringify(validate.errors));
  assert.equal(cases.create!.goal?.objective, 'New synthetic objective');
  assert.equal(cases.edit!.goal?.objective, 'Revised synthetic objective');
  assert.equal(cases.pause!.goal?.status, 'paused');
  assert.equal(cases.resume!.goal?.status, 'active');
  assert.equal(cases.remove!.goal, null);
});

test('goal creation requires a known empty writable session and cannot overwrite a concurrent goal', async () => {
  const f = fixture(); f.set(null);
  const empty = await f.a.goal('synthetic');
  assert.equal(empty.canCreate, true);
  assert.deepEqual(empty.actions, [], 'Old v1 clients must not receive an unknown action');
  assert.equal((goalPage('synthetic', { goal: null }, 'Unsupported connection') as any).canCreate, false);
  await f.a.mutateGoal('synthetic', { action: 'create', expectedRevision: empty.revision, objective: '  New synthetic objective  ' }, 'epoch');
  assert.deepEqual(f.writes, [{ action: 'set', params: { threadId: 'synthetic', origin: 'user', objective: 'New synthetic objective', status: 'active' } }]);
  const created = await f.a.goal('synthetic');
  assert.equal(created.goal.objective, 'New synthetic objective');
  assert.equal(created.canCreate, false);
  assert.deepEqual(created.actions, ['remove', 'edit', 'pause']);
  await assert.rejects(f.a.mutateGoal('synthetic', { action: 'create', expectedRevision: empty.revision, objective: 'Do not replace' }, 'epoch'), { code: 'goal_conflict' });
  assert.equal(f.writes.length, 1);
  await f.a.mutateGoal('synthetic', { action: 'remove', expectedRevision: created.revision }, 'epoch');
  assert.equal((await f.a.goal('synthetic')).canCreate, true);
});
test('goal controls preserve budget and usage; edit activates like Desktop, pause does not interrupt a turn', async () => {
  const { a, writes } = fixture();
  for (const [action, objective] of [['resume', undefined], ['pause', undefined], ['edit', 'Revised synthetic objective'], ['remove', undefined]]) {
    const p = await a.goal('synthetic');
    await a.mutateGoal('synthetic', { operationId: action, expectedRevision: p.revision, action, ...(objective ? { objective } : {}) }, 'epoch');
  }
  assert.deepEqual(writes, [
    { action: 'set', params: { threadId: 'synthetic', origin: 'user', status: 'active' } },
    { action: 'set', params: { threadId: 'synthetic', origin: 'user', status: 'paused' } },
    { action: 'set', params: { threadId: 'synthetic', origin: 'user', objective: 'Revised synthetic objective', status: 'active' } },
    { action: 'clear', params: { threadId: 'synthetic', origin: 'user' } },
  ]);
  assert.equal((await a.goal('synthetic')).goal, null);
});
test('goal writes reject stale objective/status, missing goal and a changed source; usage alone does not invalidate controls', async () => {
  const f = fixture(), p = await f.a.goal('synthetic');
  f.set({ ...f.get(), tokensUsed: 20, timeUsedSeconds: 2, updatedAt: 3 });
  assert.equal((await f.a.goal('synthetic')).revision, p.revision);
  f.set({ ...f.get(), objective: 'Changed on PC' });
  await assert.rejects(f.a.mutateGoal('synthetic', { action: 'remove', expectedRevision: p.revision }, 'epoch'), { code: 'goal_conflict' });
  await assert.rejects(f.a.mutateGoal('synthetic', { action: 'remove', expectedRevision: p.revision }, 'another'), { code: 'source_changed' });
  f.set(null);
  await assert.rejects(f.a.mutateGoal('synthetic', { action: 'resume', expectedRevision: (await f.a.goal('synthetic')).revision }, 'epoch'), { code: 'goal_unavailable' });
  assert.equal(f.writes.length, 0);
});
test('ordinary Desktop session exposes the protocol limitation and never falls back to a different writer', async () => {
  const a = new DesktopCodex('unused') as any, f = fixture();
  a.route = async () => 'desktop'; a.start = f.a.start; a.rpc.request = f.a.rpc.request;
  const page = await a.goal('synthetic');
  assert.deepEqual(page.actions, []); assert.match(page.unavailableReason, /session connection/i);
  a.sessions.mutateGoal = async () => { throw Error('Must not take over'); };
  await assert.rejects(a.mutateGoal('synthetic', { action: 'remove', expectedRevision: page.revision }, 'epoch'), { code: 'goal_controls_unavailable' });
});

test('goal actions follow Desktop states; file objectives and clipped text cannot be overwritten in the inline editor', () => {
  const f = fixture(), validate = new Ajv().compile(goalPageSchema);
  for (const status of ['active', 'paused', 'blocked', 'usageLimited', 'budgetLimited', 'complete']) {
    const p = goalPage('synthetic', { goal: { ...f.get(), status } });
    assert.equal(validate(p), true, JSON.stringify(validate.errors));
    assert.equal(p.actions.includes('pause'), status === 'active');
    assert.equal(p.actions.includes('resume'), ['paused', 'blocked', 'usageLimited'].includes(status));
  }
  for (const objective of ['x'.repeat(16001), 'Read the Codex goal objective file at /synthetic/goal-objective.md before continuing.']) {
    const p = goalPage('synthetic', { goal: { ...f.get(), objective } });
    assert.ok(!p.actions.includes('edit')); assert.ok(p.actions.includes('remove')); assert.ok(p.editUnavailableReason);
  }
  assert.throws(() => goalPage('synthetic', {}), { code: 'goal_unavailable' });
});

test('goal route enforces authentication, bounded fields, durable idempotency and unknown-outcome recovery', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-goals-'), directory = await mkdtemp(prefix);
  const f = fixture(); let writes = 0, unknown = false;
  const adapter = new MockCodex() as any;
  adapter.goal = async (id: string) => goalPage(id, { goal: { ...f.get(), threadId: id } });
  adapter.mutateGoal = async () => { writes++; if (unknown) throw new HttpError(504, 'command_outcome_unknown', 'Unknown outcome'); };
  const configuration = { adapter, stateDir: directory, adminToken: 'synthetic-pc-test', maintenance: false };
  let backend = await createBff(configuration);
  try {
    const enrollment = await backend.auth.enrollment();
    const session = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic', operationId: randomUUID() } })).json();
    const headers = { authorization: 'Bearer ' + session.accessToken }, url = '/v1/threads/chat-01/goal';
    for (const method of ['GET', 'POST'] as const) assert.equal((await backend.app.inject({ method, url })).statusCode, 401);
    assert.equal((await backend.app.inject({ url, headers })).statusCode, 200);
    const payload = { operationId: randomUUID(), expectedRevision: 'v1', action: 'pause' };
    const send = (body: any) => backend.app.inject({ method: 'POST', url, headers, payload: body });
    for (const extra of [{ objective: 'Unexpected' }, { tokenBudget: 5 }, { action: 'complete' }, { expectedRevision: '' }]) assert.equal((await send({ ...payload, ...extra })).statusCode, 400);
    assert.equal((await send({ ...payload, action: 'edit', objective: 'x'.repeat(16001) })).statusCode, 400);
    assert.equal(writes, 0);
    const first = await send(payload); assert.equal(first.statusCode, 200); assert.equal(first.json().status, 'accepted');
    assert.deepEqual((await send(payload)).json(), first.json()); assert.equal(writes, 1);
    await backend.app.close(); backend = await createBff(configuration);
    assert.deepEqual((await send(payload)).json(), first.json()); assert.equal(writes, 1);
    assert.equal((await send({ ...payload, action: 'remove' })).statusCode, 409);
    unknown = true; const second = { ...payload, operationId: randomUUID() };
    assert.equal((await send(second)).json().status, 'uncertain'); assert.equal(writes, 2);
    await backend.app.close(); backend = await createBff(configuration);
    assert.equal((await send(second)).json().status, 'uncertain'); assert.equal(writes, 2);
  } finally {
    await backend.app.close();
    assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true });
  }
});

test('authenticated create crosses the real adapter and survives lost-response retry without replacing a goal', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-goal-create-'), directory = await mkdtemp(prefix);
  const f = fixture(); f.set(null);
  const adapter = new MockCodex() as MockCodex & { goal: ServerCodex['goal']; mutateGoal: ServerCodex['mutateGoal'] };
  f.a.identity = adapter.identity.bind(adapter);
  adapter.goal = f.a.goal.bind(f.a); adapter.mutateGoal = f.a.mutateGoal.bind(f.a);
  const configuration = { adapter, stateDir: directory, adminToken: 'synthetic-pc-test', maintenance: false };
  let backend = await createBff(configuration);
  try {
    const enrollment = await backend.auth.enrollment();
    const session = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic', operationId: randomUUID() } })).json();
    const headers = { authorization: 'Bearer ' + session.accessToken }, url = '/v1/threads/synthetic/goal';
    const page = (await backend.app.inject({ url, headers })).json();
    assert.equal(page.canCreate, true);
    const payload = { operationId: randomUUID(), expectedRevision: page.revision, action: 'create', objective: 'New synthetic objective' };
    const send = (value: any, authorized = true) => backend.app.inject({ method: 'POST', url, ...(authorized ? { headers } : {}), payload: value });
    assert.equal((await send(payload, false)).statusCode, 401);
    for (const objective of [undefined, '', '   ', 'я'.repeat(8001)]) assert.equal((await send({ ...payload, objective })).statusCode, 400);
    assert.equal(f.writes.length, 0);
    const receipt = await send(payload); assert.equal(receipt.statusCode, 200); assert.equal(receipt.json().status, 'accepted');
    assert.equal((await backend.app.inject({ url, headers })).json().goal.objective, payload.objective);
    await backend.app.close(); backend = await createBff(configuration);
    assert.deepEqual((await send(payload)).json(), receipt.json()); assert.equal(f.writes.length, 1);
    assert.equal((await send({ ...payload, operationId: randomUUID(), objective: 'Do not replace' })).statusCode, 409);
    assert.equal(f.writes.length, 1); assert.equal(f.get().objective, payload.objective);
  } finally {
    await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true });
  }
});
