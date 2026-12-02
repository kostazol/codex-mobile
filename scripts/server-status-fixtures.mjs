import { writeFile } from 'node:fs/promises';
import path from 'node:path';

export async function writeLegacyStatusFixtures(directory) {
  const { StatusFrames } = await import('../dist/legacy/services/bff/codex/stream.js');
  const { DesktopStatus } = await import('../dist/legacy/services/bff/codex/ipc.js');
  const project = async value => {
    const body = Buffer.from(JSON.stringify(value)), header = Buffer.alloc(4); header.writeUInt32LE(body.length);
    let result; const frames = new StatusFrames(value => { result = value; }); await frames.feed(Buffer.concat([header, body])); return result;
  };
  const native = () => {
    const status = new DesktopStatus(); status.available = true;
    status.interests.set('fixture', { thread: { id: 'fixture', title: 'Synthetic', updatedAt: 1, phase: 'unknown', queued: false, project: null }, owner: 'owner', attempts: 0, retryAt: 0 });
    status.follow = async () => {}; return status;
  };
  const snapshot = state => ({ type: 'broadcast', method: 'thread-stream-state-changed', sourceClientId: 'owner', version: 11, params: { hostId: 'local', conversationId: 'fixture', change: { type: 'snapshot', revision: 1, conversationState: state } } });
  const base = { resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, turns: [{ turnId: 'turn', status: 'inProgress' }], requests: [],
    turnHistory: { history: { entitiesByKey: { first: { turnId: 'old', status: 'completed' } } } },
    latestThreadSettings: { serviceTier: 'priority' }, currentPermissions: { approvalPolicy: 'on-request', approvalsReviewer: 'user', sandboxPolicy: { type: 'workspaceWrite', futureField: false }, activePermissionProfile: null, permissions: null },
    latestCollaborationMode: { mode: 'plan', settings: { model: 'model', reasoning_effort: null, developer_instructions: 'Preserve instructions Ω🙂' } }, latestTokenUsageInfo: { modelContextWindow: 200000, last: { totalTokens: 42 } } };
  const rows = [];
  async function add(name, state, patches) {
    const status = native();
    try {
      const projected = await project(snapshot(state)); status.receive(projected);
      const initial = structuredClone(status.interests.get('fixture').summary ?? null);
      let change;
      if (patches) { const packet = await project({ type: 'broadcast', method: 'thread-stream-state-changed', sourceClientId: 'owner', version: 11, params: { hostId: 'local', conversationId: 'fixture', change: { type: 'patches', baseRevision: 1, revision: 2, patches } } }); change = packet.params.change; status.receive(packet); }
      rows.push({ name, source: projected.params.change.conversationState, initial, change, expected: status.interests.get('fixture').summary ?? null, phase: status.observed()[0].phase });
    } finally { status.close(); }
  }
  await add('normal', base); await add('empty', {});
  await add('idle', { ...base, threadRuntimeStatus: { type: 'idle' }, turns: [{ turnId: 'turn', status: 'completed' }] });
  await add('waiting-over-active', { ...base, threadRuntimeStatus: { type: 'systemError' } });
  await add('failed-over-active', { ...base, turns: [{ turnId: 'turn', status: 'failed' }] });
  await add('not-resumed', { ...base, resumeState: 'loading' });
  await add('default-speed', { ...base, latestThreadSettings: { serviceTier: 'default' } });
  await add('unknown-speed', { ...base, latestThreadSettings: { serviceTier: false } });
  await add('cleared-speed', { ...base, latestThreadSettings: { serviceTier: null } });
  await add('unknown-permission', { ...base, currentPermissions: { ...base.currentPermissions, sandboxPolicy: { type: 'futureMode', futurePolicy: { preserve: ['a', false, null] } } } });
  await add('oversize-permission', { ...base, currentPermissions: { ...base.currentPermissions, runtimeWorkspaceRoots: Array(64).fill('C:\\synthetic\\' + 'x'.repeat(300)) } });
  await add('missing-collaboration-fields', { ...base, latestCollaborationMode: { mode: 'plan', settings: { model: 'model' } } });
  await add('null-collaboration', { ...base, latestCollaborationMode: null });
  await add('invalid-counters', { ...base, latestTokenUsageInfo: { modelContextWindow: -1, last: { totalTokens: '42' } } });
  const confirmation = { id: 42, method: 'mcpServer/elicitation/request', params: { threadId: 'fixture', turnId: 'turn', mode: 'form', message: 'Confirm', requestedSchema: { type: 'object', properties: {}, required: [], additionalProperties: false }, _meta: { codex_approval_kind: 'mcp_tool_call', tool_params_display: [{ name: 'Location', value: 'synthetic' }] } } };
  await add('confirmation', { ...base, requests: [confirmation] });
  await add('unsupported-form', { ...base, requests: [{ ...confirmation, params: { ...confirmation.params, requestedSchema: { type: 'object', properties: { field: { type: 'string', description: 'not retained' } }, required: ['field'] } } }] });
  await add('unsupported-method-and-id', { ...base, requests: [{ id: 'first', method: 'future/method', params: { secret: 'discard' } }, { id: {}, method: 'invalid' }] });
  const changes = [
    ['idle-patch', [{ op: 'replace', path: ['threadRuntimeStatus', 'type'], value: 'idle' }, { op: 'replace', path: ['turns', 0, 'status'], value: 'completed' }]],
    ['turn-splice', [{ op: 'add', path: ['turns', 1], value: { turnId: 'next', status: 'inProgress', body: 'discard' } }, { op: 'remove', path: ['turns', 0] }]],
    ['usage-patch', [{ op: 'replace', path: ['latestTokenUsageInfo', 'last', 'totalTokens'], value: 123 }]],
    ['history-entry', [{ op: 'replace', path: ['turnHistory', 'history', 'entitiesByKey', 'first'], value: { turnId: 'old', status: 'failed', text: 'discard' } }]],
    ['history-map-refused', [{ op: 'replace', path: ['turnHistory', 'history', 'entitiesByKey'], value: {} }]],
    ['permission-whole', [{ op: 'replace', path: ['currentPermissions'], value: { ...base.currentPermissions, sandboxPolicy: { type: 'readOnly' } } }]],
    ['permission-fragment', [{ op: 'replace', path: ['currentPermissions', 'sandboxPolicy'], value: { type: 'readOnly' } }]],
    ['permission-scalar', [{ op: 'replace', path: ['currentPermissions', 'approvalsReviewer'], value: 'auto_review' }]],
    ['instructions-scalar', [{ op: 'replace', path: ['latestCollaborationMode', 'settings', 'developer_instructions'], value: 'Updated Ω🙂' }]],
    ['collaboration-whole', [{ op: 'replace', path: ['latestCollaborationMode'], value: { mode: 'default', settings: { model: 'next', reasoning_effort: 'low', developer_instructions: null } } }]],
    ['collaboration-fragment', [{ op: 'replace', path: ['latestCollaborationMode', 'settings'], value: { model: 'next' } }]],
    ['speed-normal', [{ op: 'replace', path: ['latestThreadSettings', 'serviceTier'], value: 'default' }]],
    ['speed-remove', [{ op: 'remove', path: ['latestThreadSettings', 'serviceTier'] }]],
    ['bad-speed', [{ op: 'replace', path: ['latestThreadSettings', 'serviceTier'], value: false }]],
    ['new-requests', [{ op: 'replace', path: ['requests'], value: [confirmation] }]],
    ['unknown-op', [{ op: 'move', path: ['resumeState'], value: 'resumed' }]],
    ['prototype-path', [{ op: 'replace', path: ['currentPermissions', '__proto__'], value: null }]],
  ];
  for (const [name, patches] of changes) await add(name, base, patches);
  await add('question-detail-invalidates', { ...base, requests: [confirmation] }, [{ op: 'replace', path: ['requests', 0, 'params', 'message'], value: 'Changed' }]);
  await add('question-remove', { ...base, requests: [confirmation] }, [{ op: 'remove', path: ['requests', 0] }]);
  await writeFile(path.join(directory, 'status-cases.json'), JSON.stringify(rows));
  return rows.length;
}
