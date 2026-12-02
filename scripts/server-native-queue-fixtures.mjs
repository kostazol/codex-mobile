import { mkdir, symlink, writeFile } from 'node:fs/promises';
import path from 'node:path';

// Project the frozen oracle's native queue response onto the current wire.
// Stored PC queue and recovery records keep their original shape.
export function currentNativeQueuePage(page) {
  const { canPause, paused, ...current } = page;
  return current;
}

// Execute the unchanged production helpers. Only synthetic queue/history data;
// no native owner, user profile, uploaded file or message submission is involved.
export async function writeLegacyNativeQueueFixtures(directory) {
  const queue = await import('../dist/legacy/services/bff/codex/shared-queue.js');
  const pending = await import('../dist/legacy/services/bff/codex/desktop-context.js');
  const { DesktopCodex } = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const { DesktopPending } = await import('../dist/legacy/services/bff/codex/desktop-pending.js');
  const { reconcileQueueDelivery } = await import('../dist/legacy/services/bff/codex/queue-reconciliation.js');
  const now = 1793836800000, originalNow = Date.now;
  const text = (value, extra = {}) => ({ type: 'text', text: value, text_elements: [], ...extra });
  const row = (input, id = 'native') => ({ id, clientUserMessageId: 'client-' + id, input });
  const context = { cwd: 'C:\\synthetic', uploadsDir: 'C:\\synthetic\\uploads', uploadsDirectory: 'C:\\synthetic\\uploads' };
  const file = [text('Attached file: Notes\nC:\\synthetic\\notes.txt'), { type: 'mention', name: 'Notes', path: 'C:\\synthetic\\notes.txt' }];
  const inputs = [[], [text('Plain')], [text('🌍\ud800\udfff')], [text('')], [text('Original', { opaque: { '\ud800': 'retained' } }), ...file],
    [text('Original'), { type: 'localImage', path: 'C:\\synthetic\\picture.png', private: true }],
    [text('Original'), { type: 'image', url: 'data:image/png;base64,c3ludGhldGlj' }], [text('Original'), ...file],
    [text('Original'), ...file, { type: 'localImage', path: 'C:\\synthetic\\picture.png' }],
    [text('Plugin'), { type: 'mention', name: 'Plugin', path: 'plugin://example' }],
    [text('IDE', { text_elements: [{ start: 0, end: 3 }] })], [text('Opaque'), { type: 'future', context: 'kept' }],
    [text('Multiple'), text('segments')], [text('First'), ...Array.from({ length: 9 }, (_, i) => ({ type: 'localImage', path: `C:\\synthetic\\${i}.png` }))],
    [text('x'.repeat(4097))], [text('界'.repeat(3000))], [text('a'), { type: 'text', text: 0 }],
    [text('a'), ...[true, ['x', false, 0], { x: 1 }].map(value => ({ type: 'text', text: value }))],
    [text('Allowed', { text_elements: { length: 0 } })], [text('Not allowed', { text_elements: { length: 1 } })]];
  const projections = [];
  function projection(name, source, canSendNow = true, reason = null) {
    const input = { name, source, canSendNow, reason, context, now };
    try { input.page = currentNativeQueuePage(queue.projectSharedQueue('chat', source, canSendNow, reason, context)); }
    catch (error) { input.error = { status: error.status, code: error.code }; }
    projections.push(input);
  }
  let clock = now;
  Date.now = () => clock;
  try {
    for (const [index, input] of inputs.entries()) for (const available of [true, false]) projection(`input-${index}-${available}`, { data: [row(input)] }, available, available ? null : 'Temporarily unavailable.');
    projection('empty', { data: [] }); projection('cursor', { data: [], nextCursor: 'more' });
    projection('numeric-key-order', { '2': 'second', '1': 'first', data: [row([text('Private')])], extra: { '\ud800': '\udfff' } });
    projection('page-clipping', { data: Array.from({ length: 20 }, (_, i) => row([text('界'.repeat(1400))], 'item-' + i)) });
    for (const data of [{}, { data: {} }, { data: [row([], '')] }, { data: [row([], 'x'.repeat(129))] }, { data: [{ id: 'id', clientUserMessageId: 1, input: [] }] }, { data: [{ id: 'id', clientUserMessageId: '', input: 'wrong' }] }, { data: Array.from({ length: 21 }, (_, i) => row([], 'row-' + i)) }]) projection('invalid-' + projections.length, data);
    const edits = inputs.map((input, index) => {
      const value = { name: 'edit-' + index, input, context, text: 'Edited 🌍\ud800', editable: queue.editableQueueInput(input) };
      try { value.result = queue.editQueueInput(input, value.text, context); } catch (error) { value.error = { status: error.status, code: error.code }; }
      return value;
    });
    const pendingCases = [
      { prompt: 'Plain' }, { prompt: '🌍\ud800', addedFiles: [], ideContext: null, future: null },
      { prompt: 'File', fileAttachments: [{ label: 'Notes', path: 'old', fsPath: 'C:\\synthetic\\notes.txt' }] },
      { prompt: 'File fallback', fileAttachments: [{ label: '', path: 'C:\\synthetic\\notes.txt', fsPath: null }] },
      { prompt: 'Image', imageAttachments: [{ localPath: 'C:\\synthetic\\image.png', src: 'data:image/png;base64,c3ludGhldGlj' }] },
      { prompt: 'Combined', fileAttachments: [{ label: 'Notes', path: 'C:\\synthetic\\notes.txt' }], imageAttachments: [{ localPath: 'C:\\synthetic\\image.png' }] },
      { prompt: 'Opaque IDE', ideContext: {} }, { prompt: 'Added', addedFiles: ['private'] }, { prompt: 'Future', future: {} },
      { prompt: 'Missing image path', imageAttachments: [{ src: 'data:image/png;base64,c3ludGhldGlj' }] },
      { prompt: 'Missing file path', fileAttachments: [{ label: 'Notes' }] }, { prompt: 'No label', fileAttachments: [{ path: 'C:\\synthetic\\notes.txt' }] },
      { prompt: 'Wrong path', fileAttachments: [{ label: 'Notes', fsPath: 1, path: 'fallback-is-not-allowed' }] },
      { prompt: 'a'.repeat(262144) }, { prompt: 1 }, {}, null,
      { prompt: 'Empty legacy file list', fileAttachments: '' }, { prompt: 'Empty legacy image list', imageAttachments: '' },
      { prompt: 'Invalid file list', fileAttachments: 'nonempty' }, { prompt: 'Invalid image list', imageAttachments: 'nonempty' }];
    const pendingRows = pendingCases.map((context, index) => {
      const message = { id: 'pending-' + index, context, text: 'Displayed original', opaque: 'retained by coordinator' };
      const value = { message, sendable: pending.pendingSendable(message) };
      try { value.result = pending.pendingInput(message); } catch (error) { value.error = { status: error.status, code: error.code }; }
      return value;
    });
    const desktop = [];
    const pendingRow = (id, prompt, extra = {}) => ({ id, text: prompt, context: { prompt, addedFiles: [], fileAttachments: [], imageAttachments: [], ideContext: null }, createdAt: now, ...extra });
    async function desktopCase(name, source, pending, canSend = true) {
      const value = { name, source, pending, canSend, context, now };
      try {
        const snapshot = await DesktopCodex.prototype.snapshot.call({ nativeQueue: async () => source, pendingQueue: { read: async () => pending } }, 'chat');
        value.page = currentNativeQueuePage(DesktopCodex.prototype.project.call({ uploadsDirectory: context.uploadsDirectory }, 'chat', snapshot, canSend, context.cwd));
      } catch (error) { value.error = { status: error.status, code: error.code }; }
      desktop.push(value);
    }
    const original = pendingRow('pending', 'Original', { submissionOptions: { collaborationMode: { mode: 'plan', settings: { model: 'model', reasoning_effort: 'high', developer_instructions: 'PRIVATE_NOT_PROJECTED' } }, serviceTier: 'priority' } });
    for (const status of [undefined, 'queued', 'pending', 'sending', 'outcome-unknown', 'future']) for (const canSend of [true, false])
      await desktopCase('state-' + status + '-' + canSend, { data: [row([text('Native')])] }, [{ ...original, submission: { status } }], canSend);
    await desktopCase('deduplicated-native', { data: [row([text('Native')])] }, [{ ...original, id: 'client-native' }]);
    for (const [index, value] of pendingRows.entries()) if (value.message.context) await desktopCase('pending-' + index, { data: [] }, [{ ...value.message, submission: { status: 'queued' } }]);
    await desktopCase('display-prompt-different', { data: [] }, [pendingRow('pending', 'Display', { context: { prompt: 'Plugin plus display' } })]);
    await desktopCase('fractional-created', { data: [] }, [{ ...original, createdAt: 123.5 }]);
    await desktopCase('non-numeric-created', { data: [] }, [{ ...original, createdAt: 'not-a-number' }]);
    await desktopCase('long-paused-reason', { data: [] }, [{ ...original, pausedReason: '界'.repeat(300) }]);
    await desktopCase('long-preview', { data: [] }, [pendingRow('pending', '界'.repeat(3000))]);
    await desktopCase('full-combined', { data: Array.from({ length: 11 }, (_, i) => row([text('Native')], 'native-' + i)) }, Array.from({ length: 10 }, (_, i) => pendingRow('pending-' + i, 'Pending')));
    await desktopCase('response-budget', { data: [] }, Array.from({ length: 20 }, (_, i) => pendingRow('pending-' + i, '界'.repeat(3000))));
    const pendingFiles = [], pendingDirectory = path.join(directory, 'desktop-pending'); await mkdir(pendingDirectory, { recursive: true });
    const states = [{}, { 'queued-follow-ups': { chat: null } }, { 'queued-follow-ups': { chat: [] } },
      { 'queued-follow-ups': { chat: [original], other: [pendingRow('other', 'PRIVATE_OTHER_CHAT')] }, private: 'PRIVATE_PROFILE_VALUE' },
      { 'queued-follow-ups': { chat: [pendingRow('', 'Empty id is retained')] } },
      { 'queued-follow-ups': { chat: [{ ...original, context: [] }] } }, { 'queued-follow-ups': { chat: [{}] } },
      { 'queued-follow-ups': { chat: [null] } }, { 'queued-follow-ups': { chat: {} } },
      { 'queued-follow-ups': { chat: [pendingRow('x'.repeat(129), 'Too long')] } },
      { 'queued-follow-ups': { chat: Array.from({ length: 21 }, (_, i) => pendingRow('id-' + i, 'Text')) } },
      { 'queued-follow-ups': { chat: [{ ...original, context: null }] } }];
    for (const [index, state] of [...states, '{invalid', 'null', null].entries()) {
      const file = path.join(pendingDirectory, index + '.json'); if (state !== null) await writeFile(file, typeof state === 'string' ? state : JSON.stringify(state));
      const value = { file };
      try { value.result = await new DesktopPending(file).read('chat'); } catch (error) { value.error = { status: error.status, code: error.code, retryable: error.retryable }; }
      pendingFiles.push(value);
    }
    const canonical = path.join(pendingDirectory, 'canonical'), linked = path.join(pendingDirectory, 'redirect');
    await mkdir(canonical); await writeFile(path.join(canonical, 'state.json'), JSON.stringify({ 'queued-follow-ups': { chat: [original] } }));
    await symlink(canonical, linked, process.platform === 'win32' ? 'junction' : 'dir');
    const page = (items = [], extra = {}) => ({ schemaVersion: 1, threadId: 'chat', source: 'codex', canPause: false, paused: false, items, truncated: false, revision: 'stable', observedAt: now, ...extra });
    const queued = (id, operationId = id, state = 'queued') => ({ id, message: { operationId, text: 'Private', model: null, effort: null, pluginIds: [], attachmentIds: [] }, attachments: [], state, error: null, createdAt: 0 });
    const event = (id, type = 'agentMessage', extra = {}, turnId = 'turn') => ({ turnId, item: { id, type, ...extra } });
    const history = (data, nextCursor = null, extra = {}) => ({ data, nextCursor, ...extra });
    const a = event('a'), b = event('b', 'commandExecution', { output: 'original' });
    const native = { id: 'native', clientUserMessageId: 'client' };
    const recovery = [];
    const add = (name, options = {}) => recovery.push({ name, items: [native], queues: [page(), page(), page()], histories: [history([a, b]), history([a, b])], ...options });
    add('absent-stable'); add('no-identities', { items: [{}] });
    add('non-string-identities', { items: [{ id: 0, clientUserMessageId: false, recoveryClientId: null }] });
    add('unpaired-utf16-identity', { items: [{ id: '\ud800' }], histories: [history([event('other', 'userMessage', { clientId: '\ud800' })])] });
    for (const [name, item, found] of [
      ['native-id', native, 'native'], ['native-client', native, 'client'], ['recovery-client', { ...native, recoveryClientId: 'recovery' }, 'recovery'],
      ['restored-id', { ...native, desktopRestore: { message: { id: 'restore' } } }, 'restore'],
      ['restored-client', { ...native, desktopRestore: { message: { clientUserMessageId: 'restore-client' } } }, 'restore-client'],
      ['restored-server', { ...native, desktopRestore: { serverSubmission: { clientUserMessageId: 'server-client' } } }, 'server-client']]) {
      add('queued-' + name, { items: [item], queues: [page([queued('different', found)])], histories: [] });
      for (const key of ['id', 'clientId', 'clientUserMessageId']) add('delivered-' + name + '-' + key, { items: [item], histories: [history([event('different', 'userMessage', { [key]: found })])] });
    }
    add('identical-text-is-not-proof', { histories: [history([event('other', 'userMessage', { text: 'same content' })]), history([event('other', 'userMessage', { text: 'same content' })])] });
    add('tool-id-not-user-delivery', { histories: [history([event('native')]), history([event('native')])] });
    add('queued-after-scan', { queues: [page(), page([queued('native')])] });
    add('queued-at-final-fence', { queues: [page(), page(), page([queued('native')])] });
    add('changed-queue-revision', { queues: [page(), page([], { revision: 'changed' })] });
    add('changed-final-queue-revision', { queues: [page(), page(), page([], { revision: 'changed' })] });
    for (const stage of ['before', 'after', 'final']) for (const flag of ['truncated', 'uncertain', 'dispatching']) {
      const queues = [page(), page(), page()]; queues[['before', 'after', 'final'].indexOf(stage)] = flag === 'truncated' ? page([], { truncated: true }) : page([queued('other', 'other', flag)]);
      add(`${stage}-${flag}`, { queues });
    }
    add('growing-prefix-mutable-tool', { histories: [history([a, b]), history([event('new'), a], 'more'), history([{ ...b, item: { ...b.item, output: 'updated' } }])] });
    add('delivery-in-new-prefix', { histories: [history([a, b]), history([event('native', 'userMessage'), a, b])] });
    add('missing-boundary', { histories: [history([a, b]), history([a])] });
    add('reordered-boundary', { histories: [history([a, b]), history([b, a])] });
    add('repeated-boundary', { histories: [history([a, b]), history([a, a, b])] });
    add('initially-empty', { histories: [history([]), history([event('new')])] });
    add('empty-head-prefix-paginated', { histories: [history([], 'old'), history([a]), history([event('new')], 'new'), history([a])] });
    add('full-scan-pagination', { histories: [history([a], 'older'), history([b]), history([a])] });
    add('full-scan-cursor-loop', { histories: [history([a], 'older'), history([b], 'older')] });
    add('prefix-cursor-loop', { histories: [history([a, b]), history([a], 'more'), history([event('new')], 'more')] });
    for (const invalid of [{ data: {} }, history([{ item: { id: 'id' } }]), history(Array.from({ length: 51 }, (_, i) => event('id-' + i))), history([], ''), history([], 1)]) add('invalid-history-' + recovery.length, { histories: [invalid] });
    add('read-failure', { failAt: 'history:1' }); add('queue-failure', { failAt: 'queue:2' });
    for (const call of [1, 2, 3, 4, 5, 6]) add('authority-lost-' + call, { failAt: 'authorize:' + call });
    add('history-deadline', { advances: { 'history:1': 10000 } });
    add('total-read-budget', { histories: Array.from({ length: 201 }, (_, i) => history(i === 0 ? [a] : [], 'cursor-' + i)) });
    for (const value of recovery) {
      clock = now; const trace = []; const counts = { queue: 0, history: 0, authorize: 0 };
      function call(kind, cursor) { const at = ++counts[kind]; const key = kind + ':' + at; trace.push(kind === 'history' ? [kind, cursor ?? null] : [kind]); clock += value.advances?.[key] ?? 0; if (value.failAt === key) throw Error('Synthetic source refusal'); return at - 1; }
      value.evidence = await reconcileQueueDelivery(value.items,
        async () => { const index = call('queue'); if (!value.queues[index]) throw Error('Unexpected queue read'); return value.queues[index]; },
        async cursor => { const index = call('history', cursor); if (!value.histories[index]) throw Error('Unexpected history read'); return value.histories[index]; },
        async () => { call('authorize'); });
      value.trace = trace;
    }
    await writeFile(path.join(directory, 'native-queue-cases.json'), JSON.stringify({ projections, edits, pending: pendingRows, desktop, pendingFiles, pendingPaths: { canonical: path.join(canonical, 'state.json'), linked: path.join(linked, 'state.json') }, recovery }));
  } finally { Date.now = originalNow; }
}
