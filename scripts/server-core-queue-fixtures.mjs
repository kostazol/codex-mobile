import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { currentNativeQueuePage } from './server-native-queue-fixtures.mjs';
import { LegacyFixtureGenerationError, legacyFixtureErrorDiagnostic } from './server-fixtures.mjs';

export function observeLegacyQueueStorage(queue, home) {
  const commit = queue.commit.bind(queue);
  const file = path.join(home, 'mobile-queue.json');
  let failure;
  queue.commit = async data => {
    try { return await commit(data); }
    catch (error) {
      if (typeof error?.syscall === 'string' || typeof error?.errno === 'number') failure ??= error;
      throw error;
    }
  };
  return (scenario, index) => {
    if (!failure) return;
    const diagnostic = { family: 'core-queue', scenario, index, storageError: legacyFixtureErrorDiagnostic(failure) };
    const message = `Unexpected queue storage failure while collecting ${scenario}[${index}].`;
    // The frozen journal may convert failed settlement into an unknown outcome.
    // Require the actual atomic replacement error before retrying a corpus.
    if (failure.syscall === 'rename' && failure.path === file + '.tmp' && failure.dest === file &&
        ['EACCES', 'EBUSY', 'EPERM'].includes(failure.code))
      throw new LegacyFixtureGenerationError(message, diagnostic);
    throw Object.assign(Error(message, { cause: failure }), { diagnostic });
  };
}

// Execute the unchanged old storage/coordinator; these are synthetic journals,
// not independently invented expectations for the new Core implementation.
export async function writeLegacyCoreQueueFixtures(directory) {
  const { MobileQueue } = await import('../dist/legacy/services/bff/queue.js');
  const { SharedQueue } = await import('../dist/legacy/services/bff/shared-queue.js');
  const { QueueClaims } = await import('../dist/legacy/services/bff/queue-claims.js');
  const { CommandJournal } = await import('../dist/legacy/services/bff/composer.js');
  const { HttpError, revision } = await import('../dist/legacy/services/bff/domain.js');
  const baseTime = 1793836800000, scope = 'fixture-host:phone', threadId = 'chat', epoch = 'fixture-account';
  const message = (id, text = 'Original 🌍\ud800', attachments = []) => ({ text, attachmentIds: attachments, operationId: id, model: 'model', reasoningEffort: 'low', pluginIds: ['plugin'], delivery: 'queue', opaque: { '\udfff': 'preserve' } });
  const attachment = { id: 'file', name: 'Notes 🌍', mimeType: 'text/plain', size: 12, expiresAt: baseTime + 86400000, extra: 'preserve' };
  const item = (id, state = 'queued') => ({ id, message: message(id), attachments: [], state, error: null, createdAt: baseTime - 1000, editable: true, opaque: { retained: true } });
  const state = (rows = [], extra = {}) => ({ schema: 1, rows, receipts: {}, ...extra });
  const row = (id, value = item(id), owner = scope, chat = threadId) => ({ scope: owner, threadId: chat, item: value });
  const remove = (itemId = 'first', extra = {}) => ({ kind: 'remove', itemId, ...extra });
  const recover = (error, extra = {}) => ({ kind: 'recover', itemId: 'first', ...(error ? { error } : {}), ...extra });
  const savedFirst = () => state([row('first')]);
  const configs = [
    { name: 'remove-and-duplicate', initial: state([row('first'), row('second')]), actions: [remove(), { kind: 'replay', step: 0 }, { kind: 'reopen' }] },
    { name: 'scope-and-thread-isolation', initial: state([row('first'), row('other', item('other'), 'other-phone'), row('other-chat', item('other-chat'), scope, 'other-chat')]), actions: [remove('other'), remove('other-chat'), { kind: 'pauseAll' }, { kind: 'reopen' }] },
    { name: 'removal-identity-conflict', initial: state([row('first'), row('second')]), actions: [remove('first', { operationId: 'same' }), remove('second', { operationId: 'same' }), { kind: 'replay', step: 0 }] },
    { name: 'attachment-only-recovery-preserves-raw-context', initial: state([row('first', { ...item('first'), message: message('first', '', ['file']), attachments: [attachment] })]), actions: [recover(), { kind: 'reopen' }] },
    { name: 'removal-revision-and-missing', initial: savedFirst(), actions: [remove('first', { expectedRevision: 'stale', operationId: 'removal' }), remove('missing'), remove('first', { operationId: 'removal' })] },
    { name: 'reopen-quarantines-only-dispatching', initial: state([row('first', item('first', 'dispatching')), row('failed', item('failed', 'failed')), row('uncertain', item('uncertain', 'uncertain'))], { unknownRoot: { '\ud800': 'keep' } }), actions: [{ kind: 'reopen' }, remove('first'), remove('failed'), remove('uncertain')] },
    { name: 'explicit-success', initial: savedFirst(), actions: [recover(), { kind: 'reopen' }] },
    { name: 'explicit-known-refusal-is-recoverable', initial: savedFirst(), actions: [recover('known'), recover(), { kind: 'reopen' }] },
    { name: 'explicit-unknown-is-not-replayed', initial: savedFirst(), actions: [recover('unknown'), recover(), { kind: 'reopen' }, remove()] },
    { name: 'explicit-generic-is-not-replayed', initial: savedFirst(), actions: [recover('generic'), recover()] },
    { name: 'recover-revision-and-missing', initial: savedFirst(), actions: [recover(null, { expectedRevision: 'stale' }), recover(null, { itemId: 'missing' })] },
    { name: 'pause-all-deduplicates-preserving-existing-key-order', initial: state([row('first')], { paused: ['keep-second', 'keep-first', 'keep-second'] }), actions: [{ kind: 'pauseAll' }, { kind: 'reopen' }] }
  ];
  const errorValue = error => error.code ? { status: error.status, code: error.code, message: error.message, retryable: !!error.retryable } : { generic: true };
  const fail = kind => { if (!kind) return; if (kind === 'generic') throw Error('Synthetic delivery failure'); throw new HttpError(kind === 'unknown' ? 504 : kind === 'waiting' ? 409 : 422, kind === 'unknown' ? 'command_outcome_unknown' : kind === 'waiting' ? 'queue_waiting' : 'command_rejected', 'Synthetic delivery refusal'); };
  const disk = async (home, name) => { try { return JSON.parse(await readFile(path.join(home, name), 'utf8')); } catch (error) { if (error.code === 'ENOENT') return null; throw error; } };
  const results = [];
  for (const config of configs) {
    const home = path.join(directory, 'core-queue-' + results.length); await mkdir(home, { recursive: true });
    if (config.initial) await writeFile(path.join(home, 'mobile-queue.json'), JSON.stringify(config.initial));
    const lanes = [[scope, threadId], ['other-phone', threadId], [scope, 'other-chat']];
    let calls = [], verifyStorage;
    const open = () => {
      const instance = new MobileQueue(home, {}, () => baseTime);
      verifyStorage = observeLegacyQueueStorage(instance, home);
      return instance;
    };
    let queue = open(); const trace = [];
    for (const [index, original] of config.actions.entries()) {
      const action = structuredClone(original); calls = []; let error;
      const owner = action.scope || scope, chat = action.threadId || threadId;
      try {
        if (action.kind === 'remove') { action.request = { operationId: action.operationId ?? 'removal-' + index, action: 'remove', expectedRevision: action.expectedRevision ?? (await queue.page(owner, chat)).revision, itemId: action.itemId }; await queue.mutate(owner, chat, action.request); }
        else if (action.kind === 'replay') await queue.mutate(owner, chat, trace[action.step].action.request);
        else if (action.kind === 'reopen') queue = open();
        else if (action.kind === 'pauseAll') await queue.pauseAll();
        else if (action.kind === 'recover') await queue.recover(owner, chat, action.itemId, async value => { calls.push({ kind: 'recover', item: value }); fail(action.error); }, action.expectedRevision);
        else throw Error('Unexpected core queue fixture action');
      } catch (failure) { error = errorValue(failure); }
      verifyStorage(config.name, index);
      const pages = [];
      try { for (const [owner, chat] of lanes) pages.push(await queue.page(owner, chat)); }
      finally { verifyStorage(config.name, index); }
      trace.push({ action, error, calls, pages, state: await disk(home, 'mobile-queue.json') });
    }
    results.push({ name: config.name, baseTime, scope, threadId, lanes, initial: config.initial ?? null, trace });
  }
  await writeFile(path.join(directory, 'core-queue-cases.json'), JSON.stringify(results));

  const native = { id: 'native', clientUserMessageId: 'client', input: [{ type: 'text', text: 'Original' }], opaque: { '\ud800': 'keep' } };
  const nativePage = () => ({ schemaVersion: 1, threadId, source: 'codex', canPause: false, paused: false, items: [{ ...item('native'), editable: true, canSendNow: true }], truncated: false, revision: 'native-revision', observedAt: baseTime });
  const sharedConfigs = [
    { name: 'edit-receipt-native-and-saved-view', saved: true, actions: [{ kind: 'mutate', action: 'edit', text: 'Edited' }, { kind: 'replay', step: 0 }, { kind: 'reopen' }] },
    { name: 'move-remove-and-claim', actions: [{ kind: 'mutate', action: 'move', index: 0 }, { kind: 'mutate', action: 'remove' }, { kind: 'mutate', action: 'send_now', claim: true }] },
    { name: 'missing-saved-and-stale-refused', actions: [{ kind: 'mutate', action: 'remove_saved', itemId: 'missing' }, { kind: 'mutate', action: 'migrate', itemId: 'missing' }, { kind: 'mutate', action: 'edit', text: 'No', stale: true }] },
    { name: 'saved-remove', saved: true, actions: [{ kind: 'mutate', action: 'remove_saved', itemId: 'saved' }, { kind: 'reopen' }] },
    ...['migrate', 'send_saved_now'].flatMap(action => [
      { name: 'saved-' + action + '-success', saved: true, actions: [{ kind: 'mutate', action, itemId: 'saved' }, { kind: 'reopen' }] },
      { name: 'saved-' + action + '-known', saved: true, actions: [{ kind: 'mutate', action, itemId: 'saved', error: 'known' }, { kind: 'mutate', action, itemId: 'saved' }] },
      { name: 'saved-' + action + '-unknown', saved: true, actions: [{ kind: 'mutate', action, itemId: 'saved', error: 'unknown' }, { kind: 'replay', step: 0 }] }
    ]),
    { name: 'claimed-known-recovery', actions: [{ kind: 'mutate', action: 'send_now', claim: true, error: 'known' }, { kind: 'mutate', action: 'send_saved_now', itemId: 'claimed-shared-0', evidence: 'absent' }, { kind: 'reopen' }] },
    { name: 'claimed-unknown-delivery-reconciliation', actions: [{ kind: 'mutate', action: 'send_now', claim: true, error: 'unknown' }, { kind: 'advance', milliseconds: 60000 }, { kind: 'page', evidence: 'delivered' }, { kind: 'replay', step: 0 }] },
    { name: 'claimed-unknown-absence-and-explicit-recovery', actions: [{ kind: 'mutate', action: 'send_now', claim: true, error: 'unknown' }, { kind: 'advance', milliseconds: 60000 }, { kind: 'page', evidence: 'absent' }, { kind: 'mutate', action: 'migrate', itemId: 'claimed-shared-0', evidence: 'absent' }] },
    { name: 'claimed-explicit-remove', actions: [{ kind: 'mutate', action: 'send_now', claim: true, error: 'unknown' }, { kind: 'mutate', action: 'remove_saved', itemId: 'claimed-shared-0' }] },
    { name: 'claim-full-does-not-remove-native', savedCount: 20, actions: [{ kind: 'mutate', action: 'send_now', claim: true }] },
    { name: 'owner-known-refusal-without-claim', actions: [{ kind: 'mutate', action: 'edit', text: 'No', error: 'known' }, { kind: 'replay', step: 0 }] }
  ];
  const sharedResults = [], savedNow = Date.now;
  try {
    for (const config of sharedConfigs) {
      let now = baseTime, current = {}, calls = [], page = nativePage(); Date.now = () => now;
      const home = path.join(directory, 'shared-core-' + sharedResults.length); await mkdir(home, { recursive: true });
      const initial = state(config.savedCount ? Array.from({ length: config.savedCount }, (_, i) => row('saved-' + i)) : config.saved ? [row('saved')] : []);
      if (initial.rows.length) await writeFile(path.join(home, 'mobile-queue.json'), JSON.stringify(initial));
      const legacy = new MobileQueue(home, { authorized: async () => true, idle: async () => { throw Error('Native shared queue must not schedule the legacy dispatcher'); }, send: async () => { throw Error('Native shared queue must not dispatch saved messages automatically'); } }, () => now);
      const verifyStorage = observeLegacyQueueStorage(legacy, home);
      let journal, claims, shared;
      const open = () => { journal = new CommandJournal(home); claims = new QueueClaims(home); shared = new SharedQueue(legacy, journal, claims); }; open();
      const host = () => ({ sourceEpoch: epoch, read: async () => structuredClone(page), authorize: async () => {}, assertCurrent: async () => {},
        mutate: async (chat, request) => { calls.push({ kind: 'mutate', threadId: chat, request }); fail(current.error); page.revision = revision({ request }); },
        recover: async (chat, value, immediate) => { calls.push({ kind: 'recover', threadId: chat, item: value, immediate }); fail(current.error); },
        ...(current.claim ? { claim: async (chat, id, hooks) => { await hooks.reserve(native); calls.push({ kind: 'claim', threadId: chat, itemId: id }); await hooks.claimed(); fail(current.error); page.revision = 'after-claim'; } } : {}),
        recoverClaim: async (chat, value, immediate) => { calls.push({ kind: 'recoverClaim', threadId: chat, item: value, immediate }); fail(current.error); },
        ...(current.evidence ? { reconcile: async (_chat, values) => { calls.push({ kind: 'inspect', items: values }); return current.evidence; } } : {}) });
      const trace = [];
      try {
        for (const [index, original] of config.actions.entries()) {
          const action = structuredClone(original); current = action; calls = []; let error;
          try {
            if (action.kind === 'mutate') { action.request = { operationId: 'shared-' + index, action: action.action, expectedRevision: action.stale ? 'stale' : (await shared.page(scope, threadId, host())).revision, itemId: action.itemId || 'native', ...(Object.hasOwn(action, 'text') ? { text: action.text } : {}), ...(Object.hasOwn(action, 'index') ? { index: action.index } : {}) }; await shared.mutate(scope, threadId, action.request, host()); }
            else if (action.kind === 'replay') await shared.mutate(scope, threadId, trace[action.step].action.request, host());
            else if (action.kind === 'advance') now += action.milliseconds;
            else if (action.kind === 'reopen') { await journal.close(); open(); }
            else if (action.kind !== 'page') throw Error('Unexpected shared fixture action');
          } catch (failure) { error = errorValue(failure); }
          verifyStorage(config.name, index);
          let value;
          try { value = await shared.page(scope, threadId, host()); }
          finally { verifyStorage(config.name, index); }
          trace.push({ action, now, error, calls, page: currentNativeQueuePage(value), nativePage: currentNativeQueuePage(structuredClone(page)), states: { mobile: await disk(home, 'mobile-queue.json'), claims: await disk(home, 'queue-claims.json') } });
        }
      } finally { await journal.close(); }
      sharedResults.push({ name: config.name, baseTime, scope, threadId, epoch, native, initial: initial.rows.length ? initial : null, initialNativePage: currentNativeQueuePage(nativePage()), trace });
    }
  } finally { Date.now = savedNow; }
  await writeFile(path.join(directory, 'shared-core-queue-cases.json'), JSON.stringify(sharedResults));
  return { legacy: results.length, shared: sharedResults.length };
}

export async function verifyCSharpCoreQueueFixtures(directory) {
  const { MobileQueue } = await import('../dist/legacy/services/bff/queue.js');
  const { SharedQueue } = await import('../dist/legacy/services/bff/shared-queue.js');
  const { CommandJournal } = await import('../dist/legacy/services/bff/composer.js');
  const { QueueClaims } = await import('../dist/legacy/services/bff/queue-claims.js');
  const values = JSON.parse(await readFile(path.join(directory, 'core-queue-from-csharp.json'), 'utf8'));
  assert.equal(values.length, 34, 'Missing C# saved queue state/readback evidence');
  let dispatches = 0, pages = 0;
  for (const [index, value] of values.entries()) {
    const home = path.join(directory, 'core-queue-reader-' + index); await mkdir(home, { recursive: true });
    if (value.state) await writeFile(path.join(home, 'mobile-queue.json'), JSON.stringify(value.state));
    const queue = new MobileQueue(home, { authorized: async () => { dispatches++; return true; }, idle: async () => { dispatches++; return true; }, send: async () => { dispatches++; } }, () => value.now);
    for (const [at, lane] of value.lanes.entries()) { assert.deepEqual(await queue.page(...lane), value.pages[at]); pages++; }
  }
  const shared = JSON.parse(await readFile(path.join(directory, 'shared-core-queue-from-csharp.json'), 'utf8')); assert.ok(shared.length >= 30, 'Missing C# shared queue reverse evidence');
  let replays = 0; const savedNow = Date.now;
  try {
    for (const [index, value] of shared.entries()) {
      Date.now = () => value.now;
      const home = path.join(directory, 'shared-core-reader-' + index); await mkdir(home, { recursive: true });
      for (const [file, state] of Object.entries(value.states)) if (state) await writeFile(path.join(home, file), JSON.stringify(state));
      const unexpected = async () => { dispatches++; throw Error('An existing shared receipt must never redispatch'); };
      const legacy = new MobileQueue(home, { authorized: unexpected, idle: unexpected, send: unexpected }, () => value.now);
      const journal = new CommandJournal(home), queue = new SharedQueue(legacy, journal, new QueueClaims(home));
      const host = { sourceEpoch: value.epoch, read: async () => structuredClone(value.nativePage), mutate: unexpected, recover: unexpected, claim: unexpected, recoverClaim: unexpected, authorize: async () => {}, assertCurrent: async () => {} };
      try {
        assert.deepEqual(currentNativeQueuePage(await queue.page(value.scope, value.threadId, host)), value.page); pages++;
        if (value.request) {
          let actual, error; try { actual = await queue.mutate(value.scope, value.threadId, value.request, host); } catch (failure) { error = { status: failure.status, code: failure.code, message: failure.message, retryable: !!failure.retryable }; }
          assert.deepEqual(error, value.error ?? undefined); if (!error) assert.deepEqual(currentNativeQueuePage(actual), value.page); replays++;
        }
      } finally { await journal.close(); }
    }
  } finally { Date.now = savedNow; }
  assert.ok(replays >= 15); assert.equal(dispatches, 0); return { states: values.length, sharedStates: shared.length, pages, replays, dispatches };
}
