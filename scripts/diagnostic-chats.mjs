import { randomUUID } from 'node:crypto';
import { lstat, open } from 'node:fs/promises';
import path from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { assertReleasePath } from './release-paths.mjs';

const uuid = value => typeof value === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value);
const requireThat = (value, code) => { if (!value) throw Object.assign(Error(code), { code }); };
const copy = value => structuredClone(value);
const codeOf = error => typeof error?.code === 'string' && /^[a-z][a-z0-9_]{0,79}$/.test(error.code)
  ? error.code : 'diagnostic_check_failed';
const identity = info => `${info.dev}:${info.ino}`;

export function diagnosticChatTitle({ runId, purpose, createdAt = new Date().toISOString() }) {
  requireThat(uuid(runId), 'diagnostic_run_id_invalid');
  requireThat(typeof purpose === 'string' && purpose.length >= 1 && purpose.length <= 80
    && purpose.trim() === purpose && !/[\p{C}\r\n]/u.test(purpose), 'diagnostic_purpose_invalid');
  requireThat(typeof createdAt === 'string' && /^\d{4}-\d{2}-\d{2}T/.test(createdAt)
    && Number.isFinite(Date.parse(createdAt)) && new Date(createdAt).toISOString() === createdAt,
  'diagnostic_time_invalid');
  const title = `TEST ${createdAt.slice(0, 10)} — ${purpose} — ${runId.slice(0, 8).toLowerCase()}`;
  requireThat(Buffer.byteLength(title, 'utf8') <= 160, 'diagnostic_title_oversized');
  return title;
}

export function diagnosticDesktopComposerGreeting(runId) {
  requireThat(uuid(runId), 'diagnostic_run_id_invalid');
  const label = 'SHARED_DIRECT_' + runId.replaceAll('-', '').toUpperCase() + '_DESKTOP';
  return "Hello from the Desktop compatibility test. This chat's test label is " + label + '.';
}

export function countDiagnosticComposerInputs(items, { text, origin, operationId }) {
  requireThat(Array.isArray(items) && typeof text === 'string' && text.length > 0
    && ['desktop-app-tool', 'native-user', 'mobile'].includes(origin)
    && (origin !== 'mobile' || uuid(operationId)), 'diagnostic_composer_input_invalid');
  return items.filter(item => {
    if (item?.type === 'userMessage' && Array.isArray(item.content)) {
      const parts = item.content.filter(part => part?.type === 'text');
      if (!parts.every(part => typeof part.text === 'string') || parts.map(part => part.text).join('') !== text) return false;
      requireThat(origin !== 'mobile' || item.clientId === operationId, 'diagnostic_mobile_input_identity_changed');
      return true;
    }
    return origin === 'desktop-app-tool' && item?.type === 'functionCallOutput' && item.name === 'send_message_to_thread'
      && typeof item.output === 'string' && item.output.includes(`<input>${text}</input>`);
  }).length;
}

export function assertDiagnosticComposerFollowup({
  threadId, firstTurnId, nextTurnId, firstSelection, selection, observedSelection, turns, queue,
}) {
  for (const key of ['model', 'effort']) {
    requireThat(typeof firstSelection?.[key] === 'string' && firstSelection[key].length > 0
      && typeof selection?.[key] === 'string' && selection[key].length > 0
      && firstSelection[key] !== selection[key], 'diagnostic_composer_selection_not_changed');
    requireThat(observedSelection?.[key] === selection[key], 'native_model_or_effort_mismatch');
  }
  requireThat(uuid(threadId) && uuid(firstTurnId) && uuid(nextTurnId) && firstTurnId.toLowerCase() !== nextTurnId.toLowerCase()
    && turns?.nextCursor === null && Array.isArray(turns.data) && turns.data.length === 2
    && turns.data[0]?.id === nextTurnId && turns.data[1]?.id === firstTurnId
    && turns.data.every(turn => turn.status === 'completed')
    && queue?.threadId === threadId && queue.source === 'codex' && queue.truncated === false
    && queue.orderComplete !== false && queue.isRecoveryPreview !== true && typeof queue.revision === 'string'
    && Array.isArray(queue.items) && queue.items.length === 0
    && (queue.legacyItems === undefined || (Array.isArray(queue.legacyItems) && queue.legacyItems.length === 0)),
  'mobile_followup_not_exact_next_turn');
}

/** Exclusive, append-only metadata journal. Existing runs are reconciled, never recreated. */
export async function createDiagnosticChatJournal(file) {
  requireThat(typeof file === 'string' && path.isAbsolute(file), 'diagnostic_journal_path_invalid');
  await assertReleasePath(file);
  const handle = await open(file, 'wx', 0o600);
  const owner = identity(await handle.stat({ bigint: true }));
  let binding, sequence = 0, closed = false, writes = Promise.resolve();
  async function assertOwner() {
    await assertReleasePath(file);
    const current = await lstat(file, { bigint: true });
    requireThat(!closed && current.isFile() && current.nlink === 1n && identity(current) === owner,
      'diagnostic_journal_owner_changed');
  }
  return {
    async begin(receipt) {
      requireThat(!binding, 'diagnostic_journal_already_started');
      binding = { runId: receipt.runId, ownerId: receipt.ownerId };
      await this.record(receipt);
    },
    record(receipt) {
      const snapshot = copy(receipt);
      writes = writes.then(async () => {
        await assertOwner();
        requireThat(binding?.runId === snapshot.runId && binding.ownerId === snapshot.ownerId,
          'diagnostic_journal_binding_changed');
        const line = JSON.stringify({ sequence: ++sequence, ...snapshot }) + '\n';
        requireThat(Buffer.byteLength(line) <= 16384, 'diagnostic_journal_record_oversized');
        await handle.writeFile(line); await handle.sync();
      });
      return writes;
    },
    async close() {
      if (!closed) {
        try { await writes; } finally { closed = true; await handle.close(); }
      }
    },
  };
}

/**
 * Own one empty test chat. Adapters hold credentials; the journal never receives them.
 * createIdle must verify an empty creation acknowledgement for the supplied operation ID.
 * registerQuiet must acknowledge the production exact-ID registration before any turn.
 */
export async function withDiagnosticChat(options, check) {
  const { runId, purpose, ownerThreadId, adapters, journal, protectedThreadIds = [],
    mode = 'quiet', isolatedPush, createdAt = new Date().toISOString() } = options;
  const title = diagnosticChatTitle({ runId, purpose, createdAt });
  requireThat(uuid(ownerThreadId) && Array.isArray(protectedThreadIds) && protectedThreadIds.every(uuid),
    'diagnostic_owner_invalid');
  requireThat(['quiet', 'isolated-push'].includes(mode), 'diagnostic_mode_invalid');
  requireThat(typeof check === 'function' && journal && ['begin', 'record', 'close'].every(key => typeof journal[key] === 'function'),
    'diagnostic_journal_required');
  for (const method of ['createIdle', 'registerQuiet', 'rename', 'readTitle', 'readState', 'archive', 'isArchived'])
    requireThat(typeof adapters?.[method] === 'function', 'diagnostic_adapter_required');
  if (mode === 'isolated-push') {
    requireThat(uuid(isolatedPush?.deviceId) && uuid(isolatedPush?.serverId)
      && typeof adapters.admitIsolatedPush === 'function', 'diagnostic_isolated_push_required');
  }
  const protectedIds = new Set([ownerThreadId, ...protectedThreadIds].map(id => id.toLowerCase()));
  const receipt = { schema: 1, kind: 'diagnostic-chat-run', runId, ownerId: randomUUID(), ownerThreadId,
    title, createdAt, mode, threadId: null, phase: 'intent', quietRegistered: false,
    titleVerified: false, deliveryUncertain: false, starts: [], cleanup: { state: 'not-created' } };
  let ownedThreadId, journalReady = false, failure, value, admissionClosed = false;
  const pendingStarts = new Set();
  const save = async phase => { receipt.phase = phase; await journal.record(copy(receipt)); };
  const owned = () => requireThat(uuid(ownedThreadId) && receipt.threadId === ownedThreadId
    && !protectedIds.has(ownedThreadId.toLowerCase()), 'diagnostic_thread_not_owned');
  async function cleanup() {
    if (!ownedThreadId) {
      receipt.cleanup = { state: receipt.create?.attempted ? 'deferred' : 'not-created',
        ...(receipt.create?.attempted ? { code: 'creation_not_confirmed' } : {}) };
      await save('cleanup'); return;
    }
    owned();
    if (receipt.deliveryUncertain) {
      receipt.cleanup = { state: 'deferred', code: 'delivery_uncertain' }; await save('cleanup'); return;
    }
    let state;
    try { state = await adapters.readState({ threadId: ownedThreadId }); }
    catch { receipt.cleanup = { state: 'deferred', code: 'state_unavailable' }; await save('cleanup'); return; }
    if (state?.idle !== true || state.queueComplete !== true || state.queueCount !== 0) {
      receipt.cleanup = { state: 'deferred', code: 'active_or_incomplete_queue' }; await save('cleanup'); return;
    }
    receipt.cleanup = { state: 'archive-attempted', operationId: randomUUID() };
    await save('cleanup');
    try { await adapters.archive({ threadId: ownedThreadId, operationId: receipt.cleanup.operationId }); }
    catch { /* Never replay an archive with a lost acknowledgement. Read its actual effect. */ }
    let archived = false;
    try { archived = await adapters.isArchived({ threadId: ownedThreadId }) === true; } catch { /* Unverified. */ }
    receipt.cleanup = { ...receipt.cleanup, state: archived ? 'archived' : 'deferred',
      ...(!archived ? { code: 'archive_outcome_unknown' } : {}) };
    await save('cleanup');
  }
  try {
    await journal.begin(copy(receipt)); journalReady = true;
    receipt.create = { operationId: randomUUID(), attempted: true };
    await save('create-attempted');
    const created = await adapters.createIdle({ operationId: receipt.create.operationId, runId, title });
    requireThat(uuid(created?.threadId) && created.operationId === receipt.create.operationId
      && created.created === true && created.idle === true && created.empty === true
      && !protectedIds.has(created.threadId.toLowerCase()), 'diagnostic_creation_not_confirmed');
    ownedThreadId = created.threadId; receipt.threadId = ownedThreadId; receipt.cleanup = { state: 'pending' };
    await save('created');
    const registration = await adapters.registerQuiet({ threadId: ownedThreadId, runId, title });
    requireThat(registration?.registered === true && registration.threadId === ownedThreadId
      && registration.runId === runId, 'diagnostic_quiet_not_confirmed');
    receipt.quietRegistered = true; await save('quiet');
    receipt.rename = { operationId: randomUUID(), attempted: true }; await save('rename-attempted');
    await adapters.rename({ threadId: ownedThreadId, title, operationId: receipt.rename.operationId });
    requireThat(await adapters.readTitle({ threadId: ownedThreadId }) === title, 'diagnostic_title_not_confirmed');
    receipt.titleVerified = true; await save('ready');
    if (mode === 'isolated-push') {
      const admitted = await adapters.admitIsolatedPush({ threadId: ownedThreadId, runId,
        deviceId: isolatedPush.deviceId, serverId: isolatedPush.serverId });
      requireThat(admitted?.isolated === true && admitted.productionPairing === false
        && admitted.threadId === ownedThreadId && admitted.deviceId === isolatedPush.deviceId
        && admitted.serverId === isolatedPush.serverId && Array.isArray(admitted.pairedDeviceIds)
        && admitted.pairedDeviceIds.length === 1 && admitted.pairedDeviceIds[0] === isolatedPush.deviceId
        && admitted.registeredThreadId === ownedThreadId, 'diagnostic_isolated_push_not_confirmed');
      receipt.isolatedPush = { deviceId: isolatedPush.deviceId, serverId: isolatedPush.serverId };
      await save('isolated-push-admitted');
    }
    function start(payload, executor) {
        owned();
        const adapter = executor === 'native' ? adapters.startTurn : adapters.startDesktop;
        if (admissionClosed || !receipt.quietRegistered || !receipt.titleVerified || receipt.deliveryUncertain
          || pendingStarts.size !== 0 || receipt.starts.length >= 8 || typeof adapter !== 'function')
          return Promise.reject(Object.assign(Error('diagnostic_start_not_admitted'), { code: 'diagnostic_start_not_admitted' }));
        const pending = (async () => {
          const attempt = { operationId: randomUUID(), executor, acknowledged: false };
          receipt.starts.push(attempt); await save(executor + '-start-attempted');
          try {
            const result = await adapter({ threadId: ownedThreadId, operationId: attempt.operationId, payload });
            requireThat(result?.acknowledged === true, 'diagnostic_start_not_confirmed');
            attempt.acknowledged = true; await save(executor + '-start-acknowledged'); return result;
          } catch (error) { receipt.deliveryUncertain = true; await save(executor + '-start-unknown'); throw error; }
        })();
        pendingStarts.add(pending);
        pending.finally(() => pendingStarts.delete(pending)).catch(() => {});
        return pending;
    }
    // A cold catalog can lag native execution. Reconcile only the owned ID,
    // and accept evidence only from a new unfiltered read on the same turn.
    async function readRunningCatalog({ mobile, readActiveTurn, turnId }) {
      const confirm = async () => {
        owned();
        requireThat(!admissionClosed && !receipt.deliveryUncertain && !pendingStarts.size &&
          receipt.starts.some(item => item.acknowledged) && uuid(turnId), 'diagnostic_catalog_not_admitted');
        requireThat(await readActiveTurn(ownedThreadId) === turnId, 'diagnostic_active_turn_changed');
      };
      await confirm();
      for (let attempt = 0; attempt < 6; attempt++) {
        const reply = await mobile('/v1/threads');
        requireThat(reply.status === 200 && Array.isArray(reply.value?.priority) && Array.isArray(reply.value.recent)
          && typeof reply.etag === 'string' && reply.etag.trim(), 'diagnostic_catalog_invalid');
        const priority = reply.value.priority.filter(row => row.id === ownedThreadId);
        const recent = reply.value.recent.filter(row => row.id === ownedThreadId);
        requireThat(priority.length + recent.length <= 1, 'duplicate_active_row');
        await confirm();
        if (priority[0]?.phase === 'running') return reply;
        if (attempt === 0) {
          const hint = await mobile('/v1/threads/lookup?ids=' + encodeURIComponent(ownedThreadId));
          requireThat(hint.status === 200, 'diagnostic_lookup_unavailable');
        }
        if (attempt < 5) await delay(1500);
      }
      requireThat(false, 'active_chat_not_visible_after_refresh');
    }
    const context = Object.freeze({ threadId: ownedThreadId, runId, title, readRunningCatalog,
      startDesktop: payload => start(payload, 'desktop'), startTurn: payload => start(payload, 'native') });
    value = await check(context); receipt.checkPassed = true; await save('checked');
  } catch (error) {
    failure = codeOf(error); receipt.failure = { code: failure, phase: receipt.phase };
  } finally {
    admissionClosed = true;
    await Promise.allSettled([...pendingStarts]);
    if (journalReady) {
      try { await cleanup(); }
      catch { failure ??= 'diagnostic_cleanup_unrecorded'; }
    }
    try { await journal.close(); } catch { failure ??= 'diagnostic_journal_close_failed'; }
  }
  if (receipt.cleanup.state === 'deferred') failure ??= 'diagnostic_cleanup_deferred';
  if (failure) {
    const error = Object.assign(Error(failure), { code: failure, diagnosticReceipt: copy(receipt) });
    throw error;
  }
  return { value, receipt: copy(receipt) };
}
