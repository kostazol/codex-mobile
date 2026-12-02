import { writeFile } from 'node:fs/promises';
import path from 'node:path';

export async function writeLegacyMessageFixtures(directory) {
  const { RealCodex } = await import('../dist/legacy/services/bff/codex/adapter.js');
  const { ServerCodex } = await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const { HttpError } = await import('../dist/legacy/services/bff/domain.js');
  const models = { data: ['model-a', 'model-b'].map(model => ({ model, displayName: model, supportedReasoningEfforts: ['low', 'high'].map(reasoningEffort => ({ reasoningEffort })), defaultReasoningEffort: 'low' })) };
  const plugins = { marketplaces: [{ plugins: [{ id: 'plugin', installed: true, enabled: true, interface: { displayName: '[Plugin]\\🌍', shortDescription: 'Synthetic' } }] }] };
  const policy = { approvalPolicy: 'on-request', approvalsReviewer: 'user', activePermissionProfile: null, sandboxPolicy: { type: 'workspaceWrite', networkAccess: false } };
  const mode = { mode: 'plan', settings: { model: 'model-a', reasoning_effort: 'low', developer_instructions: 'PRIVATE_MODE_\ud800', unknown: { '\udfff': 'preserved' } }, future: 42 };
  const rich = ['image/png', 'image/jpeg', 'image/webp', 'image/gif', 'text/plain', 'image/svg+xml'].map((mimeType, n) => ({ id: 'file' + n, name: 'file-' + n + '🌍\ud800', mimeType, size: 5, expiresAt: 0, path: 'C:\\synthetic\\file-' + n + '\udfff' }));
  const common = [{ name: 'idle' }, { name: 'active', active: true }, { name: 'explicit-plan', input: { mode: 'plan' } }, { name: 'explicit-default', input: { mode: 'default' } },
    { name: 'changed-model', input: { model: 'model-b', effort: 'high' } }, { name: 'active-changed-model', active: true, input: { model: 'model-b', effort: 'high' } },
    { name: 'plugin-and-rich-files', input: { pluginIds: ['plugin'] }, attachments: rich }, { name: 'plugin-only', input: { text: '', pluginIds: ['plugin', 'plugin'] } },
    { name: 'unicode-text', input: { text: 'Русский\n\ud800 <>&' } }, { name: 'invalid-model', input: { model: 'gone' } }, { name: 'invalid-effort', input: { effort: 'gone' } },
    { name: 'missing-plugin', input: { pluginIds: ['gone'] } }, { name: 'plugin-outage', pluginOutage: true, input: { pluginIds: ['plugin'] } }, { name: 'child', child: true },
    { name: 'unchanged-permissions', input: { permission: 'default' } }, { name: 'readonly-permissions', input: { permission: 'read-only' } },
    { name: 'full-permissions', input: { permission: 'full-access' } }, { name: 'active-permissions', active: true, input: { permission: 'read-only' } },
    { name: 'active-inherited-permissions', active: true, input: { permission: 'default' } }, { name: 'requirements-outage', requirementsOutage: true, input: { permission: 'read-only' } },
    { name: 'idle-only-active', idleOnly: true, active: true }, { name: 'lost-ack', lostAck: true }, { name: 'known-rejection', rejected: true }];
  const desktop = [{ name: 'owner-not-ready', resumeState: 'paused' }, { name: 'model-readback-conflict', readbackConflict: true, input: { model: 'model-b', effort: 'high' } },
    { name: 'owner-changed-before-permission', ownerChanged: true, input: { permission: 'read-only' } }, { name: 'source-changed-after-model', changeAccount: true, input: { model: 'model-b', effort: 'high' } },
    { name: 'stream-omits-active-id', active: true, omitOwnerTurn: true, latestStatus: 'interrupted' }, { name: 'explicit-mode-changed-model', input: { mode: 'plan', model: 'model-b', effort: 'high' } },
    { name: 'idle-only-permission-active', idleOnly: true, active: true, input: { permission: 'read-only' } }];
  const session = [{ name: 'invalid-resume', invalidResume: true }, { name: 'invalid-ack', invalidAck: true },
    { name: 'first-title', newChat: true, input: { text: '  First\r\nSecond' } }, { name: 'title-failure-after-delivery', newChat: true, titleFailure: true },
    { name: 'concurrent-title-preserved', newChat: true, otherTitle: true }, { name: 'fresh-settings-notification', notification: true },
    { name: 'source-changed-after-settings', active: true, changeAccount: true, input: { model: 'model-b', effort: 'high' } },
    { name: 'active-explicit-mode', active: true, input: { mode: 'default' } }];
  const rows = [];
  for (const route of ['desktop', 'session']) for (const config of [...common, ...(route === 'desktop' ? desktop : session)]) {
    const input = { operationId: '00000000-0000-4000-8000-000000000001', text: 'Synthetic message', model: null, effort: null, pluginIds: [], attachmentIds: [], ...config.input };
    const metadata = { id: 'chat', name: config.newChat ? 'New chat' : 'Synthetic', preview: config.newChat ? '' : 'existing', cwd: 'C:\\synthetic', status: { type: config.active ? 'active' : 'idle' }, ...(config.child ? { source: { subAgent: {} } } : {}) };
    const resume = { thread: config.invalidResume ? { ...metadata, id: 'wrong' } : metadata, model: 'model-a', reasoningEffort: 'low', serviceTier: 'default', collaborationMode: mode, ...policy, sandbox: policy.sandboxPolicy };
    const writes = []; let accountChanged = false, resumed = false, notified = false, sent = false, ownerReads = 0;
    const source = route === 'desktop' ? new RealCodex('synthetic-not-started') : new ServerCodex('synthetic-not-started'); source.start = async () => {}; source.epoch = 'epoch';
    source.identity = async () => accountChanged ? 'changed' : 'epoch';
    source.rpc.request = async (method, params) => {
      if (method === 'model/list') return models;
      if (method === 'plugin/installed') { if (config.pluginOutage) throw Error('Synthetic plugin failure'); return plugins; }
      if (method === 'thread/read') {
        if (route === 'session' && config.notification && resumed && !notified) { notified = true; source.rpc.onNotification?.('thread/settings/updated', { threadId: 'chat', threadSettings: { model: 'model-b', effort: 'high', serviceTier: 'priority', collaborationMode: mode, ...policy } }); }
        return { thread: sent && config.otherTitle ? { ...metadata, name: 'Changed elsewhere' } : metadata };
      }
      if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: config.latestStatus || (config.active ? 'inProgress' : 'completed') }] };
      throw Error('Unexpected message read: ' + method);
    };
    source.rpc.permissionRequirements = async () => { if (config.requirementsOutage) throw Error('Synthetic requirement outage'); return { requirements: null }; };
    const owner = { owner: 'owner', mode: 'plan', activeTurnId: config.active && !config.omitOwnerTurn ? 'turn' : null, settings: { resumeState: config.resumeState || 'resumed', model: 'model-a', reasoningEffort: 'low', permissionObservation: { current: policy, latest: {} } } };
    source.status.ownerSettings = async () => { ownerReads++; return { ...structuredClone(owner), owner: config.ownerChanged && ownerReads > 1 ? 'replacement' : 'owner' }; };
    source.status.observed = () => [{ id: 'chat', phase: config.active ? 'running' : 'idle', queued: false }];
    source.status.updateModelSettings = async (ownerId, id, settings, expected) => { writes.push({ method: 'model', owner: ownerId, threadId: id, settings, expected }); if (!config.readbackConflict) { owner.settings.model = settings.model; owner.settings.reasoningEffort = settings.effort; } if (config.changeAccount) accountChanged = true; };
    const delivery = () => { if (config.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic missing acknowledgement'); if (config.rejected) throw new HttpError(route === 'desktop' ? 422 : 409, 'command_rejected', 'Synthetic rejection'); sent = true; };
    source.status.command = async (owner, method, params) => { writes.push({ owner, method, params }); delivery(); };
    source.rpc.sessionCommand = async (method, params) => {
      writes.push({ method, params });
      if (method === 'thread/resume') { resumed = true; return resume; }
      if (method === 'thread/settings/update') { if (config.changeAccount) accountChanged = true; return {}; }
      delivery(); return config.invalidAck ? {} : method === 'turn/steer' ? { turnId: 'turn' } : { turn: { id: 'created-turn' } };
    };
    source.rpc.setThreadName = async (threadId, name) => { writes.push({ method: 'thread/name/set', params: { threadId, name } }); if (config.titleFailure) throw Error('Synthetic naming failure'); };
    try {
      try { const action = await source.send('chat', input, config.attachments || [], 'epoch', !!config.idleOnly); rows.push({ route, config, input, metadata, resume, models, plugins, policy, writes, action }); }
      catch (error) { if (!error.code) throw error; rows.push({ route, config, input, metadata, resume, models, plugins, policy, writes, error: { code: error.code, status: error.status, retryable: error.retryable === true } }); }
    } finally { await source.close(); }
  }
  await writeFile(path.join(directory, 'native-message-cases.json'), JSON.stringify(rows));
}
