import { mkdir, open, writeFile } from 'node:fs/promises';
import path from 'node:path';

// Execute original Desktop/session adapters, recording semantic owner/RPC writes
// and every durable claim checkpoint. All peers, data and files are synthetic.
export async function writeLegacyQueueCommandFixtures(directory) {
  const { DesktopCodex } = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const { ServerCodex } = await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const { pendingInput } = await import('../dist/legacy/services/bff/codex/desktop-context.js');
  const { desktopImage } = await import('../dist/legacy/services/bff/codex/queue-media.js');
  const { HttpError } = await import('../dist/legacy/services/bff/domain.js');
  const now = 1793836800000, savedNow = Date.now; Date.now = () => now;
  const models = { data: ['model-a', 'model-b'].map(model => ({ model, displayName: model, supportedReasoningEfforts: ['low', 'high'].map(reasoningEffort => ({ reasoningEffort })), defaultReasoningEffort: 'low' })) };
  const plugins = { marketplaces: [{ plugins: [{ id: 'plugin', installed: true, enabled: true, interface: { displayName: '[Plugin]\\🌍' } }] }] };
  const mode = { mode: 'plan', settings: { model: 'model-a', reasoning_effort: 'low', developer_instructions: 'PRIVATE_QUEUE_MODE_\ud800' } };
  const policy = { approvalPolicy: 'on-request', approvalsReviewer: 'user', activePermissionProfile: null, sandboxPolicy: { type: 'workspaceWrite', networkAccess: false } };
  const text = value => ({ type: 'text', text: value, text_elements: [] });
  const rich = [text('Original 🌍\ud800'), text('Attached file: Notes\nC:\\synthetic\\notes.txt'), { type: 'mention', name: 'Notes', path: 'C:\\synthetic\\notes.txt' }, { type: 'localImage', path: 'C:\\synthetic\\image.png' }];
  const baseRows = [{ id: 'native-0', clientUserMessageId: 'client-0', input: rich, opaque: { '\udfff': 'preserved' } }, { id: 'native-1', clientUserMessageId: 'client-1', input: [text('Second')] }];
  const context = { prompt: 'Original 🌍\ud800', addedFiles: [], fileAttachments: [{ label: 'Notes', path: 'C:\\synthetic\\notes.txt' }], imageAttachments: [{ localPath: 'C:\\synthetic\\image.png', src: 'data:image/png;base64,c3ludGhldGlj' }], ideContext: null };
  const pendingRow = { id: 'pending-0', text: context.prompt, context, createdAt: now, opaque: { '\ud800': 'private-original' }, submissionOptions: { collaborationMode: mode, serviceTier: 'priority' }, submission: { hostId: 'local', status: 'queued', queueModeOverride: 'queue-only' } };
  const media = path.join(directory, 'queue-images'); await mkdir(media);
  const imageFiles = [];
  for (const [index, mimeType] of ['image/png', 'image/jpeg', 'image/webp', 'image/gif'].entries()) {
    const file = path.join(media, 'image-' + index); await writeFile(file, Buffer.from('Synthetic image ' + index));
    imageFiles.push({ id: 'image-' + index, name: 'Image ' + index + '🌍', mimeType, size: 17, expiresAt: 0, path: file });
  }
  const attachments = [...imageFiles, { id: 'file', name: 'Notes🌍\ud800', mimeType: 'text/plain', size: 5, expiresAt: 0, path: 'C:\\synthetic\\notes.txt' }];
  const common = [{ name: 'active', active: true }, { name: 'idle', active: false }, { name: 'empty-idle', empty: true, active: false },
    { name: 'selection', input: { model: 'model-b', effort: 'high' } }, { name: 'rich', attachments }, { name: 'plugins', input: { pluginIds: ['plugin', 'plugin'] } },
    { name: 'plugin-outage', pluginOutage: true, input: { pluginIds: ['plugin'] } }, { name: 'missing-plugin', input: { pluginIds: ['missing'] } },
    { name: 'invalid-model', input: { model: '' } }, { name: 'invalid-effort', input: { effort: '' } }, { name: 'full', full: true }, { name: 'cursor', cursor: true },
    { name: 'child', child: true }, { name: 'permissions', input: { permission: 'read-only' } }, { name: 'explicit-mode', input: { mode: 'default' } }];
  const mutations = [{ name: 'edit', action: 'edit' }, { name: 'move-first', action: 'move', index: 0, itemId: 'native-1' }, { name: 'move-last', action: 'move', index: 1 },
    { name: 'remove', action: 'remove' }, { name: 'conflict', action: 'edit', conflict: true }, { name: 'missing', action: 'remove', itemId: 'missing' },
    { name: 'blank-edit', action: 'edit', text: ' ' }, { name: 'unsafe-edit', action: 'edit', unsafe: true }, { name: 'invalid-move', action: 'move', index: -1 },
    { name: 'cursor-move', action: 'move', cursor: true, index: 0 }, { name: 'invalid-action', action: 'future' },
    { name: 'lost-claim-ack', action: 'edit', lostClaim: true }, { name: 'claim-changed', action: 'edit', claimChanged: true },
    { name: 'owner-changed-after-claim', action: 'edit', changedOwner: true }, { name: 'restore-refused', action: 'edit', canRestore: false },
    { name: 'lost-staging-ack', action: 'edit', lostSet: true }, { name: 'unknown-staging', action: 'edit', pausedSet: true },
    { name: 'pending-text-edit', action: 'edit', pending: true }, { name: 'pending-image-file-edit', action: 'edit', pending: true, richPending: true },
    { name: 'pending-busy', action: 'edit', pending: true, pendingState: 'sending' }, { name: 'pending-opaque', action: 'edit', pending: true, opaqueContext: true }];
  const cases = [];
  try {
    for (const route of ['desktop', 'session']) for (const operation of ['enqueue', 'mutate', 'sendNow', 'recover']) {
      const configs = operation === 'enqueue' ? [...common, ...(route === 'desktop' ? [{ name: 'mode-unobserved', noMode: true }, { name: 'tier-omitted', noTier: true }, { name: 'staging-source-change', changeAfterSet: true }, { name: 'missing-staging-readback', missingSet: true }] : [{ name: 'invalid-queue-ack', invalidAdd: true }])] :
        operation === 'mutate' ? mutations.filter(config => route === 'desktop' || !config.pending && !config.lostClaim && !config.claimChanged && !config.changedOwner && config.canRestore !== false && !config.lostSet && !config.pausedSet) :
        operation === 'sendNow' ? [{ name: 'active', active: true }, { name: 'idle', active: false }, { name: 'missing', itemId: 'missing' }, { name: 'lost-delivery-ack', lostDelivery: true },
          ...(route === 'desktop' ? [{ name: 'pending', pending: true }, { name: 'pending-unknown', pending: true, pendingState: 'outcome-unknown' }, { name: 'claim-changed', claimChanged: true }, { name: 'restore-refused', canRestore: false }] : [{ name: 'delete-false', deleteFalse: true }, { name: 'delete-ack-missing', invalidDelete: true }, { name: 'changed-before-delete', changedBeforeDelete: true }])] :
        [{ name: 'queue', immediate: false }, { name: 'active', immediate: true, active: true }, { name: 'idle', immediate: true, active: false },
          { name: 'fresh-client-id', immediate: true, recoveryClientId: 'recovery-client' }, { name: 'pending-restore', immediate: false, pending: true },
          ...(route === 'desktop' ? [{ name: 'without-original', immediate: false, noRestore: true }, { name: 'restore-negative-index', immediate: false, pending: true, restoreIndex: -1 }] : [{ name: 'invalid-add-ack', immediate: false, invalidAdd: true }])];
      for (const config of configs) {
        const metadata = { id: 'chat', name: 'Synthetic', preview: 'existing', model: 'model-a', reasoningEffort: 'low', cwd: 'C:\\synthetic', status: { type: config.active === false ? 'idle' : 'active' }, ...(config.child ? { source: { subAgent: {} } } : {}) };
        const resume = { thread: metadata, model: 'model-a', reasoningEffort: 'low', serviceTier: 'priority', collaborationMode: mode, ...policy, sandbox: policy.sandboxPolicy };
        let native = config.empty || config.pending ? [] : structuredClone(config.full ? Array.from({ length: 20 }, (_, i) => ({ ...baseRows[0], id: 'native-' + i, clientUserMessageId: 'client-' + i })) : baseRows);
        if (config.unsafe) native[0].input[0].text_elements = [{ start: 0, end: 2 }];
        let local = config.pending ? [structuredClone(pendingRow)] : [];
        if (local.length && !config.richPending) local[0].context = { prompt: pendingRow.text };
        if (config.pendingState) local[0].submission.status = config.pendingState;
        if (config.opaqueContext) local[0].context.ideContext = { original: 'keep' };
        const initialSource = { data: structuredClone(native), ...(config.cursor ? { nextCursor: 'more' } : {}) }, initialPending = structuredClone(local);
        const source = route === 'desktop' ? new DesktopCodex('synthetic-not-started') : new ServerCodex('synthetic-not-started');
        source.start = async () => {}; source.epoch = 'epoch'; let changed = false, claimed = false, queueReads = 0;
        source.status.connect = async () => {};
        source.identity = async () => changed ? 'changed' : 'epoch';
        const owner = { owner: 'owner', mode: 'plan', activeTurnId: config.active === false ? null : 'turn', settings: { resumeState: 'resumed', model: 'model-a', reasoningEffort: 'low', ...(!config.noMode ? { collaborationModeObservation: structuredClone(mode) } : {}), ...(!config.noTier ? { serviceTier: 'priority' } : {}) } };
        const writes = [], checkpoints = [];
        const queue = () => { queueReads++; if (config.changedBeforeDelete && queueReads === 2) native[0].input[0].text += ' changed'; return { data: structuredClone(native), ...(config.cursor ? { nextCursor: 'more' } : {}) }; };
        source.rpc.request = async (method) => {
          if (method === 'thread/read') return { thread: metadata };
          if (method === 'model/list') return models;
          if (method === 'plugin/installed') { if (config.pluginOutage) throw Error('Synthetic plugin outage'); return plugins; }
          if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: config.active === false ? 'completed' : 'inProgress' }] };
          if (method === 'thread/queue/list') return queue();
          throw Error('Unexpected synthetic queue read ' + method);
        };
        source.rpc.permissionRequirements = async () => ({ requirements: null });
        source.status.observed = () => [{ id: 'chat', phase: config.active === false ? 'idle' : 'running', queued: false }];
        source.status.ownerSettings = async () => ({ ...structuredClone(owner), owner: config.changedOwner && claimed ? 'replacement' : 'owner' });
        if (route === 'desktop') source.pendingQueue.read = async () => structuredClone(local);
        source.status.updateComposerSettings = async (ownerId, id, settings, expected) => { writes.push({ method: 'composer', owner: ownerId, threadId: id, settings, expected }); owner.settings.model = settings.model; owner.settings.reasoningEffort = settings.effort; };
        source.status.updateModelSettings = async (ownerId, id, settings, expected) => { writes.push({ method: 'model', owner: ownerId, threadId: id, settings, expected }); owner.settings.model = settings.model; owner.settings.reasoningEffort = settings.effort; };
        source.status.setQueued = async (ownerId, id, messages) => {
          writes.push({ method: 'set', owner: ownerId, threadId: id, messages: structuredClone(messages) });
          local = config.missingSet ? [] : messages.map(message => ({ ...structuredClone(message), submission: { ...message.submission, status: config.pausedSet ? 'outcome-unknown' : 'queued' } }));
          if (config.changeAfterSet) changed = true;
          if (config.lostSet) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost admission acknowledgement');
        };
        function removal(itemId) {
          const at = native.findIndex(item => item.id === itemId); const index = local.findIndex(item => item.id === itemId); const old = at >= 0 ? native[at] : undefined;
          if (!old && index < 0) return null;
          const message = old ? { ...structuredClone(pendingRow), id: old.id, text: old.input[0].text, context: { ...structuredClone(context), prompt: old.input[0].text } } : structuredClone(local[index]);
          const removed = { message, ...(old ? { serverSubmission: structuredClone(old), preserveSerializedContext: true } : {}), previousMessageId: index > 0 ? local[index - 1].id : null, nextMessageId: index >= 0 && index + 1 < local.length ? local[index + 1].id : null, index: Math.max(index, 0), canRestore: config.canRestore !== false };
          if (at >= 0) native.splice(at, 1); if (index >= 0) local.splice(index, 1); claimed = true;
          if (config.claimChanged && removed.serverSubmission) removed.serverSubmission.input[0].text += ' changed';
          return removed;
        }
        source.status.claimQueued = async (ownerId, id, itemId) => { writes.push({ method: 'claim', owner: ownerId, threadId: id, itemId }); const removed = removal(itemId); if (config.lostClaim) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost claim acknowledgement'); return removed; };
        source.status.steerClaimed = async (ownerId, id, removed) => { writes.push({ method: 'steerClaimed', owner: ownerId, threadId: id, removed }); if (config.lostDelivery) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost delivery acknowledgement'); };
        source.status.command = async (ownerId, method, params) => { writes.push({ owner: ownerId, method, params }); if (config.lostDelivery) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost delivery acknowledgement'); };
        source.rpc.sessionCommand = async (method, params) => {
          writes.push({ method, params }); if (method === 'thread/resume') return structuredClone(resume);
          if (method === 'thread/settings/update') return {};
          if (config.lostDelivery) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost delivery acknowledgement');
          return method === 'turn/steer' ? { turnId: 'turn' } : { turn: { id: 'created-turn' } };
        };
        source.rpc.queueCommand = async (operation, params) => {
          writes.push({ method: 'thread/queue/' + operation, params });
          if (operation === 'delete') { if (config.deleteFalse) return { deleted: false }; native = native.filter(item => item.id !== params.queuedSubmissionId); return config.invalidDelete ? {} : { deleted: true }; }
          if (operation === 'add') return config.invalidAdd ? {} : { queuedSubmission: { id: 'added', clientUserMessageId: params.clientUserMessageId } };
          if (operation === 'update') return { queuedSubmission: { id: params.queuedSubmissionId } };
          return {};
        };
        const input = { operationId: '00000000-0000-4000-8000-000000000001', text: 'Synthetic queued 🌍\ud800', model: null, effort: null, pluginIds: [], attachmentIds: [], ...config.input };
        const mutation = { operationId: input.operationId, action: config.action || 'edit', expectedRevision: '', itemId: config.itemId || (config.pending ? 'pending-0' : 'native-0'), text: config.text ?? 'Edited 🌍\ud800', ...(config.index !== undefined ? { index: config.index } : {}) };
        const original = structuredClone(config.pending ? { ...pendingInput(pendingRow), desktopRestore: { message: pendingRow, index: config.restoreIndex ?? 0 } } : { ...baseRows[0], desktopRestore: { message: pendingRow, serverSubmission: baseRows[0], previousMessageId: null, nextMessageId: 'native-1', preserveSerializedContext: true } });
        if (config.noRestore) delete original.desktopRestore; if (config.recoveryClientId) original.recoveryClientId = config.recoveryClientId;
        const hooks = { reserve: async item => checkpoints.push({ kind: 'reserve', item: structuredClone(item) }), claimed: async item => checkpoints.push({ kind: 'claimed', ...(item !== undefined ? { item: structuredClone(item) } : {}) }), replacing: async item => checkpoints.push({ kind: 'replacing', item: structuredClone(item) }) };
        const value = { route, operation, config, metadata, resume, models, plugins, policy, mode, input, mutation, original, initialSource, initialPending, attachments: config.attachments || [], now };
        try {
          if (operation === 'mutate') { mutation.expectedRevision = config.conflict ? 'wrong' : (await source.readSharedQueue('chat')).revision; await source.mutateShared('chat', mutation, 'epoch', hooks); }
          else if (operation === 'enqueue') value.action = await source.enqueueShared('chat', input, value.attachments, 'epoch');
          else if (operation === 'sendNow') await source.sendSharedNow('chat', mutation.itemId, 'epoch', hooks);
          else await source.recoverShared('chat', original, config.immediate, 'epoch');
        } catch (error) { if (!error.code) throw error; value.error = { status: error.status, code: error.code }; }
        finally { await source.close(); }
        if (config.changeAfterSet) value.safetyDifference = 'acknowledged-admission';
        if (route === 'session' && config.invalidDelete) value.safetyDifference = 'unconfirmed-deletion';
        value.writes = writes; value.checkpoints = checkpoints; cases.push(value);
      }
    }
    await writeFile(path.join(directory, 'queue-command-cases.json'), JSON.stringify(cases));
    const emptyImage = { ...imageFiles[0], path: path.join(media, 'empty'), size: 0 }; await writeFile(emptyImage.path, '');
    const largeImage = { ...imageFiles[0], path: path.join(media, 'large'), size: 9 * 1024 * 1024 };
    const large = await open(largeImage.path, 'w'); try { await large.truncate(largeImage.size); } finally { await large.close(); }
    const imageCases = [];
    for (const [index, file] of [...imageFiles, { ...imageFiles[0], mimeType: 'image/svg+xml' }, { ...imageFiles[0], size: 1 }, emptyImage, largeImage].entries()) {
      const value = { name: 'image-' + index, file };
      try { value.result = await desktopImage(file); } catch (error) { if (!error.code) throw error; value.error = { status: error.status, code: error.code }; }
      imageCases.push(value);
    }
    await writeFile(path.join(directory, 'queue-image-cases.json'), JSON.stringify(imageCases));
  } finally { Date.now = savedNow; }
}
