import { writeFile } from 'node:fs/promises';
import path from 'node:path';

// Private synthetic oracle data from the actual legacy streaming projection.
// No real Desktop transcript, credentials or queue is opened here.
export async function writeLegacyIpcFixtures(directory) {
  const { StatusFrames } = await import('../dist/legacy/services/bff/codex/stream.js');
  const cases = [];
  async function add(name, input, claims = []) {
    const body = typeof input === 'string' ? input : JSON.stringify(input);
    const output = [], bytes = Buffer.from(body), header = Buffer.alloc(4); header.writeUInt32LE(bytes.length);
    const framed = Buffer.concat([header, bytes]);
    const decoder = new StatusFrames(value => output.push(value), id => claims.includes(id));
    try {
      for (let offset = 0; offset < framed.length; offset += 65521) await decoder.feed(framed.subarray(offset, offset + 65521));
      cases.push({ name, body, claims, expected: JSON.parse(JSON.stringify(output)), peak: decoder.projectionPeakBytes });
    } catch { cases.push({ name, body, claims, rejected: true }); }
  }
  const response = result => ({ type: 'response', requestId: 'request', method: 'fixture', resultType: 'success', result });
  const snapshot = state => ({ type: 'broadcast', method: 'thread-stream-state-changed', sourceClientId: 'owner', version: 11,
    params: { hostId: 'local', conversationId: 'fixture', change: { type: 'snapshot', revision: 7, conversationState: state } } });
  const patches = value => ({ type: 'broadcast', method: 'thread-stream-state-changed', version: 11,
    params: { hostId: 'local', conversationId: 'fixture', change: { type: 'patches', baseRevision: 7, revision: 8, patches: value } } });
  await add('response-scalar-types', response({ clientId: 'observer-🙂', ok: true, applied: false, interruptedTurnId: null,
    settings: { model: 'Ω Привет 漢字 🙂 𝄞 "quoted"\n\t\u0000', modelProvider: 'openai', reasoningEffort: 'high', resumeState: 'resumed', mode: 'default', hidden: 'discard' } }));
  await add('response-turn-ack', response({ result: { turn: { id: 'turn', status: 'inProgress', items: ['discard'] }, turnId: 'turn' } }));
  const policy = { approvalPolicy: 'on-request', approvalsReviewer: 'auto_review', sandboxPolicy: { type: 'workspaceWrite', futureUnknownPolicy: { nested: ['preserve', false, null] } }, permissions: null, activePermissionProfile: null, runtimeWorkspaceRoots: ['C:\\synthetic'] };
  await add('snapshot-selectors', snapshot({ resumeState: 'resumed', threadRuntimeStatus: { type: 'active', hidden: 'discard' }, turns: [{ turnId: 't', status: 'inProgress', items: [{ text: 'discarded-transcript'.repeat(120000) }] }], requests: [],
    turnHistory: { history: { entitiesByKey: { a: { turnId: 't', status: 'completed', body: 'discard' } } } },
    latestThreadSettings: { serviceTier: null, ...policy, discarded: 'discard' }, currentPermissions: policy,
    latestCollaborationMode: { mode: 'plan', settings: { model: 'model', reasoning_effort: null, developer_instructions: 'instructions '.repeat(2000), hidden: 'discard' } },
    latestTokenUsageInfo: { modelContextWindow: 200000, last: { totalTokens: 42, inputTokens: 34 }, total: { totalTokens: 999999 } } }));
  const pending = { id: 42, method: 'mcpServer/elicitation/request', params: { threadId: 'fixture', turnId: 'turn', serverName: 'server', mode: 'form', message: 'Confirm operation',
    requestedSchema: { type: 'object', properties: {}, required: [], additionalProperties: false },
    _meta: { codex_approval_kind: 'mcp_tool_call', connector_name: 'Connector', tool_name: 'read', tool_params_display: [{ display_name: 'Location', value: 'synthetic' }], secret: 'discard' } } };
  await add('pending-confirmation', snapshot({ requests: [pending] }));
  for (const [name, properties] of [['field-bearing', { field: { description: 'discard schema description' } }], ['prototype-field', JSON.parse('{"__proto__":{}}')], ['array-properties', []]]) {
    const value = structuredClone(pending); value.params.requestedSchema.properties = properties; await add(name, snapshot({ requests: [value] }));
  }
  await add('status-patches', patches([{ op: 'replace', value: 'discard'.repeat(4000), path: ['turns', 0, 'items', 0, 'text'] }, { op: 'replace', path: ['threadRuntimeStatus', 'type'], value: 'idle' }, { op: 'replace', path: ['turns', 0, 'status'], value: 'completed' }]));
  await add('value-before-developer-path', patches([{ op: 'replace', value: 'x'.repeat(4000), path: ['latestCollaborationMode', 'settings', 'developer_instructions'] }]));
  await add('permission-fragment', patches([{ op: 'replace', value: { sandboxPolicy: policy.sandboxPolicy }, path: ['currentPermissions'] }, { op: 'remove', path: ['latestThreadSettings', 'permissions'] }]));
  await add('queued-status-count', { type: 'broadcast', method: 'thread-queued-followups-changed', version: 2, params: { hostId: 'local', conversationId: 'fixture', messages: [{ text: 'discard' }, { text: 'discard' }] } });
  const claim = id => ({ type: 'response', requestId: id, method: 'thread-follower-remove-queued-message', resultType: 'success', result: { removed: {
    message: { id: 'client', context: { cwd: 'C:\\synthetic', restoredPromptContext: 'Context Ω 🙂', imageAttachments: [{ src: 'data:image/png;base64,' + 'YQ=='.repeat(300000), localPath: 'C:\\synthetic\\image.png' }] } },
    serverSubmission: { id: 'queued', clientUserMessageId: 'client', input: [{ type: 'text', text: 'Source Ω Привет 漢字 🙂'.repeat(200) }], settings: { model: 'model', reasoningEffort: 'high', mode: 'default' } } } } });
  await add('unsolicited-rich-claim', claim('other'), ['pending']); await add('pending-rich-claim', claim('pending'), ['pending']);
  await add('late-claim-identity', { type: 'response', result: { removed: { message: { text: 'discard' } } }, method: 'thread-follower-remove-queued-message', requestId: 'pending' }, ['pending']);
  await add('prototype-keys', '{"type":"response","__proto__":{"polluted":true},"result":{"clientId":"valid","constructor":{"prototype":{"polluted":true}}}}');
  await add('duplicate-ordinary-field', '{"type":"discard","type":"response","result":{"ok":true,"ok":false}}');
  await add('surrogate-scalars', '{"type":"response","result":{"settings":{"model":"\\ud800","reasoningEffort":"\\udfff","mode":"\\ud800\\udc00"}},"discard":"\\ud800"}');
  await add('surrogate-claim', '{"type":"response","requestId":"pending","method":"thread-follower-remove-queued-message","result":{"removed":{"\\ud800":"\\udfff","pair":"\\ud800\\udc00"}}}', ['pending']);
  for (const body of ['{"type":"response","result":', '{} trailing', '{"result":[1,}', '{"result":01}', '{"version":1.}', '{"version":-}', '{"version":1e+}', '{"type":"\\q"}', '{"discard":"bad\u0000control"}', '{"discard":[' + '['.repeat(130) + 'null' + ']'.repeat(130) + ']}', JSON.stringify({ ['k'.repeat(257)]: true }), JSON.stringify({ requestId: 'x'.repeat(2049) })]) await add('invalid-' + cases.length, body);
  // Many syntactically valid, heterogeneous discarded values still need full
  // validation. An ignored subtree is not permission to skip JSON grammar.
  let seed = 0x12345678;
  for (let index = 0; index < 128; index++) {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    await add('synthetic-structure-' + index, { type: 'response', requestId: 'sample-' + index, result: { ok: Boolean(seed & 1), settings: { model: String(seed / 1e9), resumeState: 'resumed' } },
      discarded: { values: [null, false, seed * 1e-12, [String.fromCodePoint(0x1f300 + index), { key: 'escaped "\\\n' }]] } });
  }
  await writeFile(path.join(directory, 'ipc-cases.json'), JSON.stringify(cases));
  return cases.length;
}
