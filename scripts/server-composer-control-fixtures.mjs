import { mkdir, writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

// Expected values and writes come only from unchanged production adapters/routes.
export async function writeLegacyComposerControlFixtures(directory) {
  const { RealCodex } = await import('../dist/legacy/services/bff/codex/adapter.js');
  const { ServerCodex } = await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const { DesktopCodex } = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const { HttpError, revision } = await import('../dist/legacy/services/bff/domain.js');
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const models = { data: ['model-a', 'model-b', 'no-effort'].map(model => ({ model, displayName: model, supportedReasoningEfforts: model === 'no-effort' ? [] : ['low', 'high'].map(reasoningEffort => ({ reasoningEffort })), defaultReasoningEffort: 'low', serviceTiers: [{ id: 'priority', name: 'Fast', description: 'Synthetic' }] })) };
  const plugins = { marketplaces: [{ plugins: [{ id: 'plugin', installed: true, enabled: true, interface: { displayName: 'Synthetic plugin' } }] }] };
  const policy = { approvalPolicy: 'on-request', approvalsReviewer: 'user', activePermissionProfile: null, sandboxPolicy: { type: 'workspaceWrite', networkAccess: false } };
  const mode = { mode: 'plan', settings: { model: 'model-a', reasoning_effort: 'low', developer_instructions: 'PRIVATE_NOT_PROJECTED_\ud800', future: { '\udfff': 42 } }, future: true };
  const rows = [];
  for (const route of ['desktop', 'session']) for (const operation of ['options', 'speed', 'connect']) {
    const cases = operation === 'options' ? [{ name: 'idle' }, { name: 'active', active: true }, { name: 'child', child: true }, { name: 'paused', resumeState: 'paused' }, { name: 'speed-unknown', noTier: true }, { name: 'no-policy', noPolicy: true }, { name: 'plugin-outage', pluginOutage: true }, { name: 'requirements-outage', requirementsOutage: true }, { name: 'connected', connectFirst: true }, { name: 'empty-model', model: '' }, { name: 'null-effort', effort: null }] :
      operation === 'connect' ? [{ name: 'idle' }, { name: 'active', active: true }, { name: 'child', child: true }, { name: 'invalid-resume', invalidResume: true }] :
      [{ name: 'fast' }, { name: 'standard', initialTier: 'priority', input: { tier: null, expected: { model: 'model-a', effort: 'low', tier: 'priority' } } },
        { name: 'selection', input: { model: 'model-b', effort: 'high' } }, { name: 'active-selection', active: true, input: { model: 'model-b', effort: 'high' } },
        { name: 'child', child: true }, { name: 'paused', resumeState: 'paused' }, { name: 'unknown-speed', noTier: true },
        { name: 'conflict', input: { expected: { model: 'model-b', effort: 'low', tier: null } } }, { name: 'flex', initialTier: 'flex', input: { expected: { model: 'model-a', effort: 'low', tier: 'flex' } } },
        { name: 'unavailable-model', input: { model: 'gone' } }, { name: 'unavailable-effort', input: { effort: 'gone' } }, { name: 'null-effort', input: { effort: null } }, { name: 'empty-effort', input: { effort: '' } },
        { name: 'model-without-effort', input: { model: 'no-effort', effort: null } }, { name: 'invalid-tier', input: { tier: 'gone' } },
        { name: 'missing-readback', noReadback: true }, { name: 'wrong-owner-readback', wrongOwner: true }, { name: 'lost-ack', lostAck: true }, { name: 'rejected', rejected: true }, { name: 'default-readback', defaultReadback: true, input: { tier: null } }];
    for (const config of cases) {
      const metadata = { id: 'chat', cwd: 'C:\\synthetic', model: config.model ?? 'model-a', reasoningEffort: Object.hasOwn(config, 'effort') ? config.effort : 'low', status: { type: config.active ? 'active' : 'idle' }, ...(config.child ? { source: { subAgent: {} } } : {}) };
      const resume = { thread: config.invalidResume ? { ...metadata, id: 'wrong' } : metadata, model: metadata.model, reasoningEffort: metadata.reasoningEffort, serviceTier: config.initialTier ?? null, collaborationMode: mode, ...policy, sandbox: policy.sandboxPolicy };
      const settings = { resumeState: config.resumeState || 'resumed', model: metadata.model, reasoningEffort: metadata.reasoningEffort, ...(config.noTier ? {} : { serviceTier: config.initialTier ?? null }), ...(config.noPolicy ? {} : { permissionObservation: { current: policy, latest: {} } }) };
      const input = { operationId: '00000000-0000-4000-8000-000000000001', model: 'model-a', effort: 'low', tier: 'priority', expected: { model: 'model-a', effort: 'low', tier: null }, ...config.input };
      const source = operation === 'connect' && route === 'desktop' ? new DesktopCodex('synthetic-not-started') : route === 'desktop' ? new RealCodex('synthetic-not-started') : new ServerCodex('synthetic-not-started');
      source.start = async () => {}; source.epoch = 'epoch'; source.identity = async () => 'epoch'; const writes = []; let ownerReads = 0;
      source.rpc.request = async method => { if (method === 'thread/read') return { thread: metadata }; if (method === 'model/list') return models; if (method === 'plugin/installed') { if (config.pluginOutage) throw Error('Synthetic outage'); return plugins; } if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: config.active ? 'inProgress' : 'completed' }] }; throw Error('Unexpected control read ' + method); };
      source.rpc.permissionRequirements = async () => { if (config.requirementsOutage) throw Error('Synthetic outage'); return { requirements: null }; };
      source.status.observed = () => [{ id: 'chat', phase: config.active ? 'running' : 'idle', queued: false }];
      source.status.ownerSettings = async () => ({ owner: config.wrongOwner && ++ownerReads > 1 ? 'other' : 'owner', settings: structuredClone(settings), mode: 'plan', activeTurnId: config.active ? 'turn' : null });
      source.status.updateComposerSettings = async (owner, threadId, selected, expected) => { writes.push({ method: 'composer', owner, threadId, settings: selected, expected }); if (config.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic missing acknowledgement'); if (config.rejected) throw new HttpError(409, 'composer_settings_conflict', 'Synthetic conflict'); if (!config.noReadback) { settings.model = selected.model; settings.reasoningEffort = selected.effort; settings.serviceTier = config.defaultReadback && selected.serviceTier === null ? 'default' : selected.serviceTier; } };
      source.rpc.sessionCommand = async (method, params) => {
        writes.push({ method, params }); if (method === 'thread/resume') return structuredClone(resume);
        if (method !== 'thread/settings/update') throw Error('Unexpected control write ' + method);
        if (config.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic missing acknowledgement'); if (config.rejected) throw new HttpError(409, 'command_rejected', 'Synthetic conflict');
        if (!config.noReadback) { resume.model = params.model ?? resume.model; if (Object.hasOwn(params, 'effort')) resume.reasoningEffort = params.effort; resume.serviceTier = config.defaultReadback && params.serviceTier === null ? 'default' : params.serviceTier; }
        return {};
      };
      if (operation === 'connect' && route === 'desktop') source.currentOwner = () => source.status.ownerSettings('chat');
      let expected, error;
      try { if (config.connectFirst && route === 'session') await source.connectSession('chat', 'epoch'); if (operation === 'options') expected = await source.composer('chat'); else if (operation === 'speed') await source.changeSpeed('chat', input, 'epoch'); else await source.connectSession('chat', 'epoch'); }
      catch (failure) { if (!failure.code) throw failure; error = { code: failure.code, status: failure.status }; }
      finally { await source.close(); }
      rows.push({ route, operation, config, metadata, resume: { ...resume, model: metadata.model, reasoningEffort: metadata.reasoningEffort, serviceTier: config.initialTier ?? null }, settings: { ...settings, model: metadata.model, reasoningEffort: metadata.reasoningEffort, ...(config.noTier ? {} : { serviceTier: config.initialTier ?? null }) }, input, models, plugins, expected, error, writes });
    }
  }
  await writeFile(path.join(directory, 'composer-control-cases.json'), JSON.stringify(rows));
  const http = [], base = { operationId: '00000000-0000-4000-8000-000000000001', model: 'm', effort: null, tier: null, expected: { model: 'm', effort: null, tier: null } };
  const bodies = [base, { expected: base.expected, tier: 'priority', effort: 'low', model: 'm', operationId: base.operationId },
    { ...base, operationId: 'URN:UUID:00000000-0000-4000-8000-000000000001' }, { ...base, model: 42, effort: false, tier: [null], expected: { tier: 1, effort: [true], model: [42] } },
    { ...base, model: '\ud800', effort: '', tier: '' }, { ...base, model: '🌍'.repeat(200) }, { ...base, model: '🌍'.repeat(201) },
    { ...base, model: null }, { ...base, model: [] }, { ...base, effort: {} }, { ...base, tier: [1, 2] }, { ...base, expected: null }, { ...base, expected: [base.expected] },
    { ...base, expected: { ...base.expected, private: true } }, { ...base, private: true }, { ...base, operationId: ' ' + base.operationId }, { ...base, operationId: 'not-an-id' }, {}, [], [base],
    Object.fromEntries(Object.entries(base).filter(([key]) => key !== 'tier')), { ...base, expected: { model: 'm', effort: null } }];
  for (const value of bodies) {
    const stateDir = path.join(directory, 'composer-control-http-' + http.length); await mkdir(stateDir, { recursive: true });
    const adapter = new MockCodex(false); adapter.identity = async () => 'epoch'; const delivered = []; adapter.changeSpeed = async (id, request) => { delivered.push({ id, request }); };
    const bff = await createBff({ adapter, stateDir, adminToken: 'synthetic-local-admin', maintenance: false });
    try { const enroll = await bff.auth.enrollment(); const session = await bff.auth.pair(enroll.secret, 'Synthetic phone', randomUUID(), bff.identity()); const response = await bff.app.inject({ method: 'POST', url: '/v1/threads/chat/composer/speed', headers: { authorization: 'Bearer ' + session.accessToken }, payload: value }); http.push({ raw: JSON.stringify(value), status: response.statusCode, response: JSON.parse(response.body), delivered, ...(delivered.length ? { payloadHash: revision({ thread: 'chat', kind: 'speed', ...delivered[0].request }) } : {}) }); }
    finally { await bff.app.close(); }
  }
  await writeFile(path.join(directory, 'composer-control-http-cases.json'), JSON.stringify(http));
}
