import test from 'node:test';
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { DesktopStatus } from '#legacy-bff/codex/ipc';
import { HttpError } from '#legacy-bff/domain';
import type { MessageRequest } from '../contracts/types.js';

function fixture() {
  const adapter = new RealCodex('unused-test-executable');
  const mode = { mode: 'plan', settings: { model: 'previous-model', reasoning_effort: 'low', developer_instructions: 'Synthetic custom owner instructions' } };
  const permissions = { approvalPolicy: 'never', sandboxPolicy: { type: 'readOnly' } };
  const writes: any[] = [], resolved: any[] = [];
  let account = 'account-a', owner = 'owner-a', active = false;
  let beforeUpdate = async () => {}, afterUpdate = async () => {};
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner, mode: mode.mode, settings: { model: mode.settings.model, reasoningEffort: mode.settings.reasoning_effort, resumeState: 'resumed' }, ...(active ? { activeTurnId: 'active-turn' } : {}) });
  adapter.status.observed = () => [{ id: 'synthetic', title: 'Synthetic', project: null, phase: active ? 'running' : 'idle', queued: false, updatedAt: 0 }];
  adapter.rpc.request = async (method, params: any = {}) => {
    if (method === 'account/read') return { account: { id: account, type: 'chatgpt' } };
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'thread/turns/list') return { data: [] };
    if (method === 'model/list') return { data: ['previous-model', 'selected-model'].map(model => ({ model, supportedReasoningEfforts: [{ reasoningEffort: 'low' }, { reasoningEffort: 'high' }], defaultReasoningEffort: 'low' })) };
    if (method === 'plugin/installed') return { marketplaces: [] };
    throw Error('Unexpected synthetic read');
  };
  (adapter.status as any).updateModelSettings = async (target: string, id: string, settings: any, expected: any) => {
    await beforeUpdate();
    writes.push({ target, id, settings, expected });
    if (expected.model !== mode.settings.model || expected.effort !== mode.settings.reasoning_effort) throw new HttpError(409, 'composer_settings_conflict', 'Synthetic settings conflict before dispatch');
    // Audited Desktop px/jCe merge only model and effort; they preserve the mode,
    // custom developer instructions and unrelated permission settings.
    mode.settings = { ...mode.settings, model: settings.model, reasoning_effort: settings.effort };
    await afterUpdate();
  };
  adapter.status.command = async (_owner, _method, params) => {
    const request = params.turnStart.request;
    // Audited pDe inherits the owner's mode, and native TurnStartParams gives
    // its settings precedence over the request's top-level model and effort.
    const effective = request.collaborationMode ?? mode;
    resolved.push({ request, context: params.turnStart.context, mode: structuredClone(effective), model: effective.settings.model, effort: effective.settings.reasoning_effort });
  };
  const message = (overrides: Partial<MessageRequest> = {}): MessageRequest => ({ operationId: randomUUID(), text: 'Synthetic request', model: 'selected-model', effort: 'high', pluginIds: [], attachmentIds: [], ...overrides });
  return { adapter, mode, permissions, writes, resolved, message, active() { active = true; }, beforeUpdate(value: typeof beforeUpdate) { beforeUpdate = value; }, afterUpdate(value: typeof afterUpdate) { afterUpdate = value; }, changeAccount() { account = 'account-b'; }, changeOwner() { owner = 'owner-b'; } };
}

test('owner-resolved model and effort match the selection while the inherited mode and custom instructions survive', async () => {
  const f = fixture();
  try {
    await f.adapter.send('synthetic', f.message(), []);
    assert.equal(f.resolved[0].model, 'selected-model'); assert.equal(f.resolved[0].effort, 'high');
    assert.equal(f.resolved[0].mode.mode, 'plan'); assert.equal(f.resolved[0].mode.settings.developer_instructions, 'Synthetic custom owner instructions');
    assert.equal('collaborationMode' in f.resolved[0].request, false);
    assert.deepEqual(f.resolved[0].context, { inheritThreadSettings: true });
    assert.deepEqual(f.writes[0], { target: 'owner-a', id: 'synthetic', settings: { model: 'selected-model', effort: 'high' }, expected: { model: 'previous-model', effort: 'low' } });
    assert.deepEqual(f.permissions, { approvalPolicy: 'never', sandboxPolicy: { type: 'readOnly' } });
  } finally { await f.adapter.close(); }
});

test('effort-only selection updates inherited settings but unchanged and legacy explicit-mode requests do not rewrite them', async () => {
  const f = fixture();
  try {
    await f.adapter.send('synthetic', f.message({ model: 'previous-model' }), []);
    assert.equal(f.resolved[0].model, 'previous-model'); assert.equal(f.resolved[0].effort, 'high'); assert.equal(f.writes.length, 1);
    await f.adapter.send('synthetic', f.message({ model: 'previous-model' }), []); assert.equal(f.writes.length, 1);
    await f.adapter.send('synthetic', f.message({ mode: 'default' }), []);
    assert.equal(f.writes.length, 1); assert.equal(f.resolved[2].model, 'selected-model'); assert.equal(f.resolved[2].mode.mode, 'default');
  } finally { await f.adapter.close(); }
});

test('known settings conflict, unknown update acknowledgement, changed owner and changed account never reach turn dispatch', async () => {
  for (const outcome of ['conflict', 'unknown', 'owner', 'account'] as const) {
    const f = fixture();
    try {
      if (outcome === 'conflict') f.beforeUpdate(async () => { f.mode.settings.model = 'concurrent-model'; });
      if (outcome === 'unknown') f.afterUpdate(async () => { throw new HttpError(504, 'command_outcome_unknown', 'Synthetic unknown settings outcome'); });
      if (outcome === 'owner') f.afterUpdate(async () => { f.changeOwner(); });
      if (outcome === 'account') f.afterUpdate(async () => { f.changeAccount(); });
      await assert.rejects(f.adapter.send('synthetic', f.message(), []), (error: any) => error.code === ({ conflict: 'composer_settings_conflict', unknown: 'command_outcome_unknown', owner: 'composer_settings_conflict', account: 'source_changed' })[outcome]);
      assert.equal(f.resolved.length, 0, outcome);
    } finally { await f.adapter.close(); }
  }
});

test('a queued request that becomes active after settings preparation stays queued without turn dispatch', async () => {
  const f = fixture(); f.afterUpdate(async () => { f.active(); });
  try {
    const epoch = await f.adapter.identity();
    await assert.rejects(f.adapter.sendQueued('synthetic', f.message(), [], epoch), (error: any) => error.code === 'queue_waiting');
    assert.equal(f.writes.length, 1); assert.equal(f.resolved.length, 0);
  } finally { await f.adapter.close(); }
});

test('conditional model-settings IPC keeps both previous values and never sends custom instructions or permissions', async () => {
  const status = new DesktopStatus(), calls: any[] = [];
  (status as any).request = async (...args: any[]) => { calls.push(args); return { resultType: 'success', method: 'thread-follower-update-thread-settings', result: { applied: true } }; };
  await (status as any).updateModelSettings('owner-a', 'synthetic', { model: 'selected-model', effort: 'high' }, { model: 'previous-model', effort: 'low' });
  assert.deepEqual(calls[0], ['thread-follower-update-thread-settings', { conversationId: 'synthetic', threadSettings: { model: 'selected-model', effort: 'high' }, condition: { ifModelEquals: 'previous-model', ifEffortEquals: 'low' } }, 2, 'owner-a', 10000]);
  (status as any).request = async () => ({ resultType: 'success', method: 'thread-follower-update-thread-settings', result: { applied: false } });
  await assert.rejects((status as any).updateModelSettings('owner-a', 'synthetic', { model: 'selected-model', effort: 'high' }, { model: 'previous-model', effort: 'low' }), (error: any) => error.code === 'composer_settings_conflict');
  (status as any).request = async () => ({ resultType: 'success', method: 'thread-follower-update-thread-settings', result: {} });
  await assert.rejects((status as any).updateModelSettings('owner-a', 'synthetic', { model: 'selected-model', effort: 'high' }, { model: 'previous-model', effort: 'low' }), (error: any) => error.code === 'command_outcome_unknown', 'A missing applied acknowledgement is not a confirmed refusal');
});
