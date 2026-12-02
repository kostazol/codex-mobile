import { writeFile } from 'node:fs/promises';
import path from 'node:path';

// Synthetic inputs only. Expected policy/catalog output comes from the unchanged
// production implementation, never from a parallel test-side reimplementation.
export async function writeLegacyComposerFixtures(directory) {
  const { observePermissions, permissionOverrides } = await import('../dist/legacy/services/bff/codex/permissions.js');
  const { RealCodex } = await import('../dist/legacy/services/bff/codex/adapter.js');
  const base = { approvalPolicy: 'on-request', approvalsReviewer: 'user', activePermissionProfile: null,
    sandboxPolicy: { type: 'workspaceWrite', writableRoots: ['/synthetic'], networkAccess: false } };
  const currents = [undefined, null, {}, base, { ...base, approvalsReviewer: 'auto_review' }, { ...base, approvalsReviewer: 'guardian_subagent' },
    { ...base, sandboxPolicy: { type: 'readOnly' } }, { ...base, approvalPolicy: 'never', sandboxPolicy: { type: 'dangerFullAccess' } },
    { ...base, activePermissionProfile: { id: 'named' } }, { ...base, permissions: 'named' }, { ...base, permissions: '' },
    { ...base, activePermissionProfile: {} }, { ...base, activePermissionProfile: { id: 'x'.repeat(201) } },
    { ...base, approvalPolicy: {} }, { ...base, approvalPolicy: { untrusted: 'future' } },
    { ...base, runtimeWorkspaceRoots: null }, { ...base, runtimeWorkspaceRoots: ['/synthetic'] }, { ...base, runtimeWorkspaceRoots: Array(65).fill('') },
    ...['networkAccess', 'excludeTmpdirEnvVar', 'excludeSlashTmp'].flatMap(key => [null, true, false, 0, 'false'].map(value => ({ ...base, sandboxPolicy: { ...base.sandboxPolicy, [key]: value } }))),
    ...[null, [], ['root'], [null], ['x'.repeat(2049)]].map(writableRoots => ({ ...base, sandboxPolicy: { type: 'workspaceWrite', writableRoots } })),
    ...[null, { type: 'fullAccess' }, { type: 'fullAccess', future: false }, { type: 'restricted' }].map(readOnlyAccess => ({ ...base, sandboxPolicy: { type: 'workspaceWrite', readOnlyAccess } })),
    { ...base, sandboxPolicy: { type: 'workspaceWrite', futurePolicy: false } }, { ...base, permissionObservationInvalid: true },
    { ...base, approvalPolicy: '', permissions: null }, { ...base, approvalsReviewer: 'unknown' }];
  const requirements = [undefined, null, {}, { requirements: null }, { requirements: {} },
    { requirements: { allowedApprovalPolicies: ['on-request'], allowedApprovalsReviewers: ['guardian_subagent'], allowedSandboxModes: ['workspace-write'] } },
    { requirements: { allowedSandboxModes: [] } }, { requirements: { allowedApprovalPolicies: null } },
    { requirements: { allowedApprovalsReviewers: [null] } }, { requirements: { allowedApprovalPolicies: Array(65).fill('on-request') } },
    { requirements: { allowedPermissionProfiles: {} } }, { requirements: { autoReview: {} } }];
  const latest = [undefined, {}, { permissions: null }, { activePermissionProfile: null }, { approvalsReviewer: 'auto_review' },
    { permissionObservationInvalid: true }, { sandboxPolicy: { type: 'workspaceWrite', unknown: false } },
    { approvalPolicy: { unknown: 'x'.repeat(17000) } }, { developerInstructions: 'PRIVATE_NOT_PROJECTED' }, { runtimeWorkspaceRoots: ['x'.repeat(2049)] }];
  const cwds = [undefined, null, '', '/synthetic', 'x'.repeat(2049), 42, '\ud800'];
  const policies = []; let index = 0;
  for (const current of currents) for (const response of requirements) {
    const update = latest[index % latest.length], cwd = cwds[index++ % cwds.length];
    const overrides = ['default', 'auto-review', 'read-only', 'full-access'].map(preset => {
      try { return { preset, value: permissionOverrides(preset, cwd, current, update, response) }; }
      catch (error) { if (!error.code) throw error; return { preset, error: { code: error.code, status: error.status, message: error.message } }; }
    });
    policies.push({ current, latest: update, requirements: response, cwd, oversizedLatest: update === latest[7], expected: observePermissions(current, update, response), overrides });
  }
  // Named clearing order is validated before precedence, matching the native owner.
  for (const current of [{ ...base, permissions: 'named' }, { ...base, activePermissionProfile: { id: 'named' } }]) for (const update of [{ activePermissionProfile: null }, { permissions: null }, { permissions: null, activePermissionProfile: { id: 'other' } }])
    policies.push({ current, latest: update, requirements: { requirements: null }, expected: observePermissions(current, update, { requirements: null }), overrides: [] });
  await writeFile(path.join(directory, 'composer-permission-cases.json'), JSON.stringify(policies));
  const model = { model: 'synthetic-model', displayName: 'Synthetic', supportedReasoningEfforts: [{ reasoningEffort: 'low' }], defaultReasoningEffort: 'low', privateInstructions: 'PRIVATE_NOT_PROJECTED' };
  const plugin = { id: 'plugin', name: 'Plugin', installed: true, enabled: true, interface: { displayName: 'Display', shortDescription: 'Description', private: 'PRIVATE_NOT_PROJECTED' } };
  const pluginInputs = [{ marketplaces: [] }, { marketplaces: [{ plugins: [plugin, { ...plugin, name: 'last', interface: {} }] }] },
    { marketplaces: [{ plugins: [null, { ...plugin, installed: false }, { ...plugin, enabled: false }, { ...plugin, availability: 'DISABLED_BY_ADMIN' }, { ...plugin, disabledReason: 'host' }, { ...plugin, id: 42 }, plugin] }] },
    {}, null, { marketplaces: [null] }, { marketplaces: [{ plugins: {} }] }, { marketplaces: [], marketplaceLoadErrors: null }, { marketplaces: [], marketplaceLoadErrors: ['failed'] },
    { marketplaces: [{ plugins: [plugin] }], marketplaceLoadErrors: [] },
    { marketplaces: [{ plugins: Array.from({ length: 102 }, (_, n) => ({ ...plugin, id: String(n), name: 'name' + n })) }] }];
  const modelInputs = [{ data: [] }, {}, { data: null }, { data: [model] },
    { data: [{}, { ...model, hidden: true }, { ...model, model: 42 }, { model: '' }, model] },
    { data: [{ ...model, displayName: 'Я🌍'.repeat(100), description: '🌍'.repeat(100), supportedReasoningEfforts: [{}, { reasoningEffort: null }, { reasoningEffort: ['x', 'y'] }, { reasoningEffort: true }, { reasoningEffort: {} }], defaultReasoningEffort: false }] },
    { data: [{ ...model, displayName: '\ud800', description: '\udfff', serviceTiers: [] }] },
    { data: [{ ...model, serviceTiers: [null, {}, { id: '' }, { id: 'x'.repeat(201) }, { id: 'one', name: 'first' }, { id: 'two', name: '' }, { id: 'one', name: 'last', description: '👋'.repeat(100) }] }] },
    { data: [{ ...model, serviceTiers: Array.from({ length: 20 }, (_, n) => ({ id: 'tier' + n, name: 'Tier ' + n })) }] },
    { data: Array.from({ length: 105 }, (_, n) => ({ ...model, model: 'model' + n })) }];
  const negativeModels = [null, { data: [null, model] }, { data: {} }, { data: [{ ...model, supportedReasoningEfforts: [null] }] }];
  const catalogs = [];
  for (let index = 0; index < modelInputs.length + pluginInputs.length + negativeModels.length; index++) {
    const negativeIndex = index - modelInputs.length - pluginInputs.length;
    const models = negativeIndex >= 0 ? negativeModels[negativeIndex] : modelInputs[index % modelInputs.length], plugins = pluginInputs[index % pluginInputs.length];
    const adapter = new RealCodex('synthetic-not-started'); adapter.start = async () => {}; const calls = [];
    adapter.rpc.request = async (method, params) => { calls.push({ method, params }); if (method === 'model/list') return models; if (method === 'plugin/installed') return plugins; throw Error('Unexpected composer read'); };
    try {
      try {
        const { models: output, plugins: selected, pluginsAvailable, pluginsUnavailableReason } = await adapter.choices();
        if (negativeIndex >= 0) throw Error('Legacy malformed model response unexpectedly succeeded');
        catalogs.push({ models, plugins, calls, expected: { models: output, plugins: selected, pluginsAvailable, pluginsUnavailableReason } });
      } catch (error) {
        if (negativeIndex < 0 || error.name !== 'TypeError') throw error;
        catalogs.push({ models, plugins, calls, error: error.name });
      }
    } finally { await adapter.close(); }
  }
  await writeFile(path.join(directory, 'composer-catalog-cases.json'), JSON.stringify(catalogs));
}
