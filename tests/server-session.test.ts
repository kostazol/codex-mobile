import test from 'node:test';
import assert from 'node:assert/strict';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import { HttpError } from '#legacy-bff/domain';

function fixture() {
  const adapter = new ServerCodex('unused'), writes: { method: string; params: any }[] = [];
  let active = false, tier: string | null = null;
  const thread = () => ({ id: 'test', status: { type: active ? 'active' : 'idle' }, model: 'test-model', reasoningEffort: 'low' });
  adapter.rpc.start = async () => {};
  adapter.rpc.permissionRequirements = async () => ({ requirements: null });
  adapter.rpc.request = async method => {
    if (method === 'account/read') return { account: { type: 'chatgpt', id: 'synthetic' } };
    if (method === 'model/list') return { data: [{ model: 'test-model', supportedReasoningEfforts: [{ reasoningEffort: 'low' }], defaultReasoningEffort: 'low', serviceTiers: [{ id: 'priority', name: 'Fast' }] }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'thread/read') return { thread: thread() };
    if (method === 'thread/turns/list') return { data: active ? [{ id: 'active-turn', status: 'inProgress' }] : [] };
    throw Error(`Unexpected read ${method}`);
  };
  adapter.rpc.sessionCommand = async (method, params: any) => {
    writes.push({ method, params });
    if (method === 'thread/resume') return { thread: thread(), model: 'test-model', reasoningEffort: 'low', serviceTier: tier ?? 'default', approvalPolicy: 'on-request', approvalsReviewer: 'user', sandbox: { type: 'workspaceWrite' }, activePermissionProfile: null, collaborationMode: { mode: 'plan', settings: { model: 'test-model', reasoning_effort: 'low', developer_instructions: 'Retain custom instructions' } } };
    if (method === 'thread/settings/update') { tier = params.serviceTier; return {}; }
    if (method === 'turn/start') { active = true; return { turn: { id: 'active-turn' } }; }
    if (method === 'turn/steer') { assert.equal(params.expectedTurnId, 'active-turn'); return { turnId: 'active-turn' }; }
    if (method === 'turn/interrupt') { assert.equal(params.turnId, 'active-turn'); active = false; return {}; }
    throw Error(`Unexpected command ${method}`);
  };
  return { adapter, writes, active: (value: boolean) => { active = value; } };
}

test('server normal speed accepts canonical default readback and preserves other settings', async () => {
  const { adapter, writes } = fixture();
  try {
    await adapter.connectSession('test');
    assert.deepEqual((await adapter.composer('test')).speed, { known: true, selectedTier: null });
    const input = { operationId: 'test', model: 'test-model', effort: 'low', tier: 'priority', expected: { model: 'test-model', effort: 'low', tier: null } };
    await adapter.changeSpeed('test', input);
    await adapter.changeSpeed('test', { ...input, tier: null as any, expected: { ...input.expected, tier: 'priority' as any } });
    assert.deepEqual(writes.filter(x => x.method === 'thread/settings/update').map(x => x.params), [{ threadId: 'test', serviceTier: 'priority' }, { threadId: 'test', serviceTier: null }]);
    assert.equal((await adapter.composer('test')).selectedMode, 'plan');
  } finally { await adapter.close(); }
});

test('idle send, active steer and stop use native session IDs without a Desktop client', async () => {
  const { adapter, writes } = fixture();
  const message = { operationId: 'message-1', text: 'Synthetic', model: 'test-model', effort: 'low', pluginIds: [], attachmentIds: [] };
  try {
    assert.equal(await adapter.send('test', message, []), 'send');
    assert.equal(await adapter.send('test', { ...message, operationId: 'message-2' }, []), 'steer');
    await adapter.stop('test');
    const start = writes.find(x => x.method === 'turn/start')!;
    assert.equal(start.params.collaborationMode.settings.developer_instructions, 'Retain custom instructions');
    assert.deepEqual(writes.filter(x => x.method.startsWith('turn/')).map(x => x.method), ['turn/start', 'turn/steer', 'turn/interrupt']);
  } finally { await adapter.close(); }
});

test('a server writer conflict or uncertain resume never falls back or starts another turn', async () => {
  for (const code of ['session_in_use', 'command_outcome_unknown']) {
    const { adapter, writes } = fixture();
    adapter.rpc.sessionCommand = async method => { assert.equal(method, 'thread/resume'); throw new HttpError(409, code, 'Synthetic refusal'); };
    try {
      await assert.rejects(adapter.send('test', { operationId: 'message', text: 'Synthetic', model: 'test-model', effort: 'low', pluginIds: [], attachmentIds: [] }, []), (e: any) => e.code === code);
      assert.equal(writes.length, 0);
    } finally { await adapter.close(); }
  }
});

test('active steering persists selected next-turn reasoning without losing mode instructions', async () => {
  const { adapter, writes, active } = fixture(); active(true);
  const originalRead = adapter.rpc.request.bind(adapter.rpc);
  adapter.rpc.request = async (method, params) => {
    const value = await originalRead(method, params);
    if (method === 'model/list') value.data[0].supportedReasoningEfforts.push({ reasoningEffort: 'medium' });
    return value;
  };
  try {
    const action = await adapter.send('test', { operationId: 'changed-effort', text: 'Synthetic', model: 'test-model', effort: 'medium', pluginIds: [], attachmentIds: [] }, []);
    assert.equal(action, 'steer');
    const update = writes.find(row => row.method === 'thread/settings/update')!;
    assert.equal(update.params.effort, 'medium');
    assert.equal(update.params.collaborationMode.settings.reasoning_effort, 'medium');
    assert.equal(update.params.collaborationMode.settings.developer_instructions, 'Retain custom instructions');
    assert.ok(writes.indexOf(update) < writes.findIndex(row => row.method === 'turn/steer'));
    assert.ok(writes.every(row => row.method !== 'turn/start'));
  } finally { await adapter.close(); }
});

test('server session composer does not discover or require a Desktop owner', async () => {
  const adapter = new ServerCodex('unused');
  adapter.rpc.start = async () => {};
  adapter.status.connect = async () => {};
  const calls: string[] = [];
  adapter.rpc.request = async (method: string) => {
    calls.push(method);
    if (method === 'model/list') return { data: [{ model: 'test-model', supportedReasoningEfforts: [{ reasoningEffort: 'low' }], defaultReasoningEffort: 'low' }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    if (method === 'thread/read') return { thread: { id: 'test', status: { type: 'idle' }, model: 'test-model', reasoningEffort: 'low' } };
    if (method === 'thread/turns/list') return { data: [] };
    throw Error(`Unexpected read: ${method}`);
  };
  try {
    const options = await adapter.composer('test');
    assert.equal(options.canSend, true);
    assert.equal(options.selectedModel, 'test-model');
    assert.equal(options.unavailableReason, null);
    assert.ok(calls.every(method => !['thread/resume', 'turn/start'].includes(method)));
  } finally { await adapter.close(); }
});

test('queue maintenance reads never load a session or acquire its writer', async () => {
  const { adapter, writes } = fixture();
  try { assert.equal(await adapter.queueReady('test'), true); assert.deepEqual(writes, []); }
  finally { await adapter.close(); }
});

test('empty idle native queue delivers immediately instead of reporting a queued row', async () => {
  const { adapter, writes } = fixture();
  const originalRead = adapter.rpc.request.bind(adapter.rpc);
  adapter.rpc.request = async (method, params) => method === 'thread/queue/list' ? { data: [] } : originalRead(method, params);
  adapter.rpc.queueCommand = async () => { throw Error('An immediate message must not enter a queue'); };
  try {
    assert.equal(await adapter.enqueueShared('test', { operationId: 'idle-message', text: 'Synthetic', model: 'test-model', effort: 'low', pluginIds: [], attachmentIds: [] }, [], await adapter.identity()), 'send');
    assert.equal(writes.filter(x => x.method === 'turn/start').length, 1);
  } finally { await adapter.close(); }
});

test('malformed setting notifications are ignored without dropping valid settings', async () => {
  const { adapter } = fixture();
  try {
    await adapter.connectSession('test');
    adapter.rpc.onNotification!('thread/settings/updated', { threadId: 'test' });
    assert.equal((await adapter.composer('test')).selectedModel, 'test-model');
  } finally { await adapter.close(); }
});

test('native queue records explicit permissions as subsequent-turn session settings', async () => {
  const { adapter, writes, active } = fixture(); active(true);
  const originalRead = adapter.rpc.request.bind(adapter.rpc);
  adapter.rpc.request = async (method, params) => method === 'thread/queue/list' ? { data: [] } : originalRead(method, params);
  let queued = 0;
  adapter.rpc.queueCommand = async (operation, params: any) => { assert.equal(operation, 'add'); queued++; return { queuedSubmission: { id: 'native-item', clientUserMessageId: params.clientUserMessageId } }; };
  try {
    const action = await adapter.enqueueShared('test', { operationId: 'permission-message', text: 'Synthetic', model: 'test-model', effort: 'low', pluginIds: [], attachmentIds: [], permission: 'read-only' }, [], await adapter.identity());
    assert.equal(action, 'queue'); assert.equal(queued, 1);
    assert.deepEqual(writes.find(row => row.method === 'thread/settings/update')?.params.sandboxPolicy, { type: 'readOnly' });
    assert.ok(writes.every(row => !row.method.startsWith('turn/')));
  } finally { await adapter.close(); }
});
