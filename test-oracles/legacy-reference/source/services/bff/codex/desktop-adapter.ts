import { RealCodex } from './adapter.js';
import { ServerCodex, sessionCapabilities } from './session-adapter.js';
import { DesktopPending } from './desktop-pending.js';
import { projectSharedQueue, queueSource, queuePreview, editQueueInput } from './shared-queue.js';
import { isSubagent } from './subagents.js';
import { collaborationFields } from './collaboration-settings.js';
import { pendingInput, pendingSendable } from './desktop-context.js';
import { desktopImage, QUEUE_CONTEXT_BYTES } from './queue-media.js';
import { bytes, clip, HttpError, revision, type NativeQueueItem, type QueueClaimHooks, type BranchHooks } from '../domain.js';
import type { BranchRequest, CreateThreadRequest, RenameThreadRequest, ThreadSummary, GoalMutation } from '../../../contracts/types.js';
import type { QueueMutation, QueuePage, MessageRequest, ResolvedAttachment, ComposerSpeedChange, AnswerRequest } from '../../../contracts/types.js';
type Native = Record<string, any>;
type Snapshot = { source: Native; pending: Native[] };
const sleep = (ms: number) => new Promise(resolve => setTimeout(resolve, ms));
const unavailable = (error: unknown) => error instanceof HttpError && ['desktop_owner_unavailable', 'desktop_unavailable'].includes(error.code);
/** Original host coordinator, without window control or an independent dispatcher. */
export class DesktopCodex extends RealCodex {
  async threadName(id: string) { return this.sessions.threadName(id); }
  async renameThread(id: string, input: RenameThreadRequest, epoch: string, beforeDispatch: () => Promise<void>) {
    await this.check(epoch);
    await this.sessions.renameThread(id, input, epoch, beforeDispatch);
    this.projectSource.clear();
  }
  async branchThread(id: string, input: BranchRequest, epoch: string, hooks: BranchHooks, known?: ThreadSummary) {
    await this.check(epoch);
    const thread = await this.sessions.branchThread(id, input, epoch, hooks, known);
    this.projectSource.clear(); return thread;
  }
  async createThread(input: CreateThreadRequest, expectedEpoch: string, beforeDispatch: () => Promise<void>) {
    await this.check(expectedEpoch);
    const thread = await this.sessions.createThread(input, expectedEpoch, beforeDispatch);
    this.projectSource.clear();
    return thread;
  }
  override readonly capabilities = sessionCapabilities;
  readonly pendingQueue: DesktopPending;
  readonly sessions: ServerCodex;
  constructor(executable: string, projectStateFile?: string, sharedUrl?: string) {
    super(executable, projectStateFile, sharedUrl, 'proxy');
    this.pendingQueue = new DesktopPending(projectStateFile);
    this.sessions = new ServerCodex(executable, projectStateFile, sharedUrl);
  }
  override setAttachmentObserver(observer: (epoch: string, paths: string[]) => Promise<void>) { super.setAttachmentObserver(observer); this.sessions.setAttachmentObserver(observer); }
  override observed() {
    const result = new Map(this.sessions.observed().map(row => [row.id, row]));
    for (const row of super.observed()) if (row.phase !== 'unknown' || !result.has(row.id)) result.set(row.id, row);
    return [...result.values()];
  }
  override unwatch(id: string) { super.unwatch(id); this.sessions.unwatch(id); }
  protected override async currentOwner(id: string) {
    await this.start();
    if (!this.status.available) await this.status.connect();
    // Subscription is not a metadata update. Reusing a placeholder here erased
    // list titles/timestamps on every command or activity refresh.
    if (!this.status.observed().some(thread => thread.id === id)) {
      const thread = await this.metadata(id);
      // A concurrent list read may have registered fresher metadata meanwhile.
      if (!this.status.observed().some(observed => observed.id === id))
        this.status.track({ id, title: clip(thread.name || thread.preview || 'Untitled chat', 160).text, updatedAt: (thread.updatedAt || 0) * 1000, phase: 'unknown', queued: false, project: null });
    }
    // Read-only subscription; saved reader status cannot decide start vs steer.
    let owner = await super.currentOwner(id);
    for (let n = 0; n < 4 && this.status.observed().find(t => t.id === id)?.phase === 'unknown'; n++) { await sleep(80); owner = await super.currentOwner(id); }
    return owner;
  }
  override configureUploads(directory: string) { super.configureUploads(directory); this.sessions.configureUploads(directory); }
  private async route(id: string) { try { await this.currentOwner(id); return 'desktop' as const; } catch (error) { if (!unavailable(error)) throw error; return 'session' as const; } }
  private async check(epoch: string) { if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The session source changed. Refresh before continuing.'); }
  async connectSession(id: string, expectedEpoch?: string) { if (await this.route(id) === 'session') await this.sessions.connectSession(id, expectedEpoch); }
  override async goal(id: string) { return await this.route(id) === 'desktop' ? super.goal(id) : this.sessions.goal(id); }
  async mutateGoal(id: string, input: GoalMutation, epoch: string) {
    if (await this.route(id) === 'desktop') throw new HttpError(409, 'goal_controls_unavailable', 'Goal controls are unavailable on this session connection. The installed host protocol does not expose them.');
    await this.sessions.mutateGoal(id, input, epoch);
  }
  override async composer(id: string) { return await this.route(id) === 'desktop' ? super.composer(id) : this.sessions.composer(id); }
  override async changeSpeed(id: string, input: ComposerSpeedChange, epoch?: string) { return await this.route(id) === 'desktop' ? super.changeSpeed(id, input, epoch) : this.sessions.changeSpeed(id, input, epoch); }
  override async send(id: string, input: MessageRequest, files: ResolvedAttachment[], epoch?: string, idleOnly = false) { return await this.route(id) === 'desktop' ? super.send(id, input, files, epoch, idleOnly) : this.sessions.send(id, input, files, epoch, idleOnly); }
  override async stop(id: string, expectedEpoch?: string) { return await this.route(id) === 'desktop' ? super.stop(id, expectedEpoch) : this.sessions.stop(id, expectedEpoch); }
  override async questions(id: string) { return await this.route(id) === 'desktop' ? super.questions(id) : this.sessions.questions(id); }
  override async answer(id: string, input: AnswerRequest, beforeDispatch?: () => Promise<void>, expectedEpoch?: string) {
    if (await this.route(id) === 'desktop') return super.answer(id, input, beforeDispatch, expectedEpoch);
    return this.sessions.answer(id, input, beforeDispatch, expectedEpoch);
  }
  override async activity(id: string) { return await this.route(id) === 'desktop' ? super.activity(id) : this.sessions.activity(id); }
  override async queueReady(id: string) {
    if (await this.route(id) === 'session') return this.sessions.queueReady(id);
    const owner = await this.currentOwner(id), snapshot = await this.snapshot(id);
    return !owner.activeTurnId && this.status.observed().find(t => t.id === id)?.phase === 'idle' && !snapshot.pending.length && !snapshot.source.data.length && !snapshot.source.nextCursor;
  }
  private async snapshot(id: string): Promise<Snapshot> {
    const [source, pending] = await Promise.all([this.nativeQueue(id), this.pendingQueue.read(id)]);
    if (source.data.length + pending.length > 20) throw new HttpError(409, 'queue_full', 'The complete queue exceeds twenty messages. Review it before changing it.');
    return { source, pending };
  }
  private project(id: string, snapshot: Snapshot, canSend: boolean, cwd?: string): QueuePage {
    const value = projectSharedQueue(id, snapshot.source, canSend, canSend ? null : 'Session commands are temporarily unavailable.', { cwd, uploadsDirectory: this.uploadsDirectory });
    const nativeIds = new Set(snapshot.source.data.map((row: Native) => row.clientUserMessageId));
    for (const entry of snapshot.pending.filter(row => !nativeIds.has(row.id))) {
      const status = entry.submission?.status;
      const state = status === 'outcome-unknown' ? 'uncertain' : status === 'pending' || status === 'sending' ? 'dispatching' : 'queued';
      const supported = pendingSendable(entry);
      const text = supported ? queuePreview(entry.id, pendingInput(entry).input, { cwd, uploadsDirectory: this.uploadsDirectory }) : { ...clip(entry.text, 4096), previewAttachments: [] };
      const editable = state === 'queued' && supported && !text.truncated && text.text === entry.context.prompt && entry.text === entry.context.prompt;
      value.items.push({ id: entry.id, message: { operationId: entry.id, text: text.text, model: entry.submissionOptions?.collaborationMode?.settings?.model ?? null, effort: entry.submissionOptions?.collaborationMode?.settings?.reasoning_effort ?? null, pluginIds: [], attachmentIds: [], delivery: 'queue' }, attachments: [], previewAttachments: text.previewAttachments, state, error: typeof entry.pausedReason === 'string' ? clip(entry.pausedReason, 240).text : null, createdAt: Number.isFinite(entry.createdAt) ? entry.createdAt : 0, editable, canSendNow: canSend && state === 'queued' && supported, sendNowUnavailableReason: state !== 'queued' ? 'This message is already being submitted. Wait for its result.' : supported ? null : 'This message contains original client context. Keep it queued or use that client to send it now.' });
      value.truncated ||= text.truncated;
    }
    if (bytes(value) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'The complete queue exceeded its response budget.');
    value.revision = revision({ snapshot, canSend }); return value;
  }
  override async readSharedQueue(id: string) {
    if (await this.route(id) === 'session') return this.sessions.readSharedQueue(id);
    const thread = await this.metadata(id), snapshot = await this.snapshot(id), owner = await this.currentOwner(id);
    return this.project(id, snapshot, !isSubagent(thread) && owner.settings.resumeState === 'resumed', thread.cwd);
  }
  private options(owner: Awaited<ReturnType<DesktopCodex['currentOwner']>>, model = owner.settings.model, effort = owner.settings.reasoningEffort) {
    // Explicit options make the original coordinator inherit its collaboration
    // settings. An omitted options object resets reasoning to null on this host.
    const current = collaborationFields(owner.settings.collaborationModeObservation);
    if (!current) throw new HttpError(409, 'composer_settings_unavailable', 'Current session settings are not fully available. Refresh before queueing.');
    return { collaborationMode: { ...current, settings: { ...current.settings, model, reasoning_effort: effort } }, ...(Object.hasOwn(owner.settings, 'serviceTier') ? { serviceTier: owner.settings.serviceTier } : {}) };
  }
  private async stage(id: string, owner: string, row: Native, epoch: string, restore?: Native) {
    const before = await this.pendingQueue.read(id);
    if (before.length >= 20 || before.some(item => ['pending', 'sending'].includes(item.submission?.status))) throw new HttpError(409, 'queue_operation_pending', 'Another queue submission is in progress. Wait before changing the queue.');
    await this.check(epoch);
    if (revision(before) !== revision(await this.pendingQueue.read(id))) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh before trying again.');
    if ((await this.currentOwner(id)).owner !== owner) throw new HttpError(409, 'queue_conflict', 'The session connection changed. Refresh before trying again.');
    const next = [...before];
    const following = restore?.nextMessageId ? next.findIndex(x => x.id === restore.nextMessageId) : -1;
    const preceding = restore?.previousMessageId ? next.findIndex(x => x.id === restore.previousMessageId) : -1;
    const index = following >= 0 ? following : preceding >= 0 ? preceding + 1 : Number.isInteger(restore?.index) ? Math.min(restore!.index, next.length) : next.length;
    next.splice(index, 0, row);
    if (bytes(next) > QUEUE_CONTEXT_BYTES) throw new HttpError(409, 'queue_full', 'The queue attachment budget is full. Wait for a message to finish before adding more.');
    await this.check(epoch); await this.status.setQueued(owner, id, next);
    // Coordinator ACK is admission, not server storage. Never retry an unknown write.
    for (let n = 0; n < 30; n++) {
      await this.check(epoch); const source = await this.nativeQueue(id);
      const stored = source.data.find((entry: Native) => entry.clientUserMessageId === row.id);
      if (stored) return stored as NativeQueueItem;
      const entry = (await this.pendingQueue.read(id)).find(item => item.id === row.id);
      if (entry?.submission?.status === 'queued' && !entry.pausedReason) return;
      if (entry?.submission?.status === 'outcome-unknown' || entry?.pausedReason) break;
      await sleep(100);
    }
    throw new HttpError(504, 'command_outcome_unknown', 'Queue admission was acknowledged but storage could not be confirmed. Refresh queue and history before another attempt.');
  }
  override async enqueueShared(id: string, input: MessageRequest, files: ResolvedAttachment[], epoch: string): Promise<'send' | 'steer' | 'queue'> {
    if (await this.route(id) === 'session') return this.sessions.enqueueShared(id, input, files, epoch);
    await this.check(epoch); const thread = await this.writable(id), owner = await this.currentOwner(id), snapshot = await this.snapshot(id);
    if (!owner.activeTurnId && this.status.observed().find(t => t.id === id)?.phase === 'idle' && snapshot.pending.length === 0 && snapshot.source.data.length === 0 && !snapshot.source.nextCursor) return super.send(id, input, files, epoch, true);
    if (snapshot.source.nextCursor || snapshot.source.data.length + snapshot.pending.length >= 20) throw new HttpError(409, 'queue_full', 'The shared queue already holds twenty messages.');
    if (input.permission !== undefined) throw new HttpError(409, 'permission_requires_idle', 'Send after the current turn to change permissions. Nothing was queued.');
    if (input.mode !== undefined && input.mode !== owner.mode) throw new HttpError(409, 'queue_mode_unavailable', 'A waiting message inherits the current chat mode.');
    const catalog = await this.choices(), model = input.model ?? owner.settings.model, choice = catalog.models.find(item => item.id === model);
    if (!choice) throw new HttpError(400, 'model_unavailable', 'Choose an available model.');
    const effort = input.effort ?? owner.settings.reasoningEffort ?? choice.defaultEffort;
    if (!choice.efforts.includes(effort)) throw new HttpError(400, 'effort_unavailable', 'Choose a supported reasoning level.');
    if (input.pluginIds.length && !catalog.pluginsAvailable) throw new HttpError(503, 'plugin_catalog_unavailable', 'Refresh plugins before queueing.');
    const plugins = input.pluginIds.map(id => { const plugin = catalog.plugins.find(p => p.id === id); if (!plugin) throw new HttpError(400, 'plugin_unavailable', 'A selected plugin is unavailable.'); return plugin; });
    if (model !== owner.settings.model || effort !== owner.settings.reasoningEffort) {
      await this.status.updateComposerSettings(owner.owner, id, { model, effort }, { model: owner.settings.model, effort: owner.settings.reasoningEffort ?? null });
      const next = await this.currentOwner(id);
      if (next.owner !== owner.owner || next.settings.model !== model || next.settings.reasoningEffort !== effort) throw new HttpError(409, 'composer_settings_conflict', 'The chat settings changed before queueing.');
    }
    const prompt = [...plugins.map(p => `[@${p.label.replace(/[\[\]\\]/g, '')}](plugin://${p.id})`), input.text].filter(Boolean).join('\n');
    const row = { id: input.operationId, text: input.text, cwd: thread.cwd, createdAt: Date.now(), context: { prompt, addedFiles: [], fileAttachments: files.filter(f => !/^image\/(png|jpeg|webp|gif)$/.test(f.mimeType)).map(f => ({ label: f.name, path: f.path, fsPath: f.path })), imageAttachments: await Promise.all(files.filter(f => /^image\/(png|jpeg|webp|gif)$/.test(f.mimeType)).map(desktopImage)), ideContext: null }, submissionOptions: this.options(owner, model, effort), submission: { hostId: 'local', status: 'pending', queueModeOverride: 'queue-only' } };
    await this.stage(id, owner.owner, row, epoch); return 'queue';
  }
  private async claim(id: string, itemId: string, epoch: string, hooks: QueueClaimHooks, snapshot: Snapshot, owner: string) {
    const item = queueSource(snapshot.source).find(row => row.id === itemId) as NativeQueueItem | undefined;
    const pending = snapshot.pending.find(row => row.id === itemId);
    if (!item && (!pending || ['pending', 'sending', 'outcome-unknown'].includes(pending.submission?.status))) throw new HttpError(409, 'queue_item_unavailable', 'This message was consumed or is being submitted.');
    const original: NativeQueueItem = item ?? { ...pendingInput(pending!), desktopRestore: { message: pending } };
    await hooks.reserve(original); await this.check(epoch);
    const removed = await this.status.claimQueued(owner, id, itemId);
    if (!removed) throw new HttpError(409, 'queue_item_unavailable', 'The message was already removed or consumed.');
    if (!removed.message || removed.canRestore === false) throw new HttpError(504, 'command_outcome_unknown', 'The queue claim could not be validated. Review the saved message.');
    await hooks.claimed({ ...(removed.serverSubmission ?? original), desktopRestore: removed });
    if (item && revision(removed.serverSubmission) !== revision(item) || pending && revision(removed.message) !== revision(pending)) throw new HttpError(504, 'command_outcome_unknown', 'The message changed during the claim. Review the saved copy.');
    await this.check(epoch); if ((await this.currentOwner(id)).owner !== owner) throw new HttpError(409, 'queue_conflict', 'The session connection changed after removal. The message is saved for recovery.');
    return { original, removed };
  }
  override async sendSharedNow(id: string, itemId: string, epoch: string, hooks: QueueClaimHooks) {
    if (await this.route(id) === 'session') return this.sessions.sendSharedNow(id, itemId, epoch, hooks);
    await this.check(epoch); await this.writable(id); const owner = await this.currentOwner(id), snapshot = await this.snapshot(id);
    const { removed } = await this.claim(id, itemId, epoch, hooks, snapshot, owner.owner);
    if (!removed.serverSubmission) removed.serverSubmission = pendingInput(removed.message);
    await this.check(epoch); const current = await this.currentOwner(id); await this.check(epoch);
    if (current.activeTurnId) await this.status.steerClaimed(current.owner, id, removed);
    else await this.status.command(current.owner, 'thread-follower-start-turn', { conversationId: id, turnStart: { request: { threadId: id, input: removed.serverSubmission.input, clientUserMessageId: removed.serverSubmission.clientUserMessageId }, context: { inheritThreadSettings: true } } });
  }
  override async mutateShared(id: string, input: QueueMutation, epoch: string, hooks?: QueueClaimHooks) {
    if (await this.route(id) === 'session') return this.sessions.mutateShared(id, input, epoch);
    await this.check(epoch); const thread = await this.writable(id); const owner = await this.currentOwner(id), snapshot = await this.snapshot(id), page = this.project(id, snapshot, owner.settings.resumeState === 'resumed', thread.cwd);
    if (page.revision !== input.expectedRevision) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh before editing.');
    const itemId = input.itemId;
    if (typeof itemId !== 'string') throw new HttpError(400, 'invalid_request', 'A queued message identity is required.');
    const shown = page.items.find(row => row.id === itemId);
    if (!shown || shown.state !== 'queued') throw new HttpError(409, 'queue_item_unavailable', 'This message is no longer waiting.');
    if (input.action === 'remove') { await this.check(epoch); if (!await this.status.claimQueued(owner.owner, id, input.itemId)) throw new HttpError(409, 'queue_item_unavailable', 'The message was already removed.'); return; }
    if (!['edit', 'move', 'send_now'].includes(input.action) || !hooks) throw new HttpError(400, 'invalid_request', 'Unsupported queue action.');
    if (input.action === 'send_now') return this.sendSharedNow(id, input.itemId, epoch, hooks);
    if (input.action === 'edit' && (!shown.editable || typeof input.text !== 'string' || !input.text.trim())) throw new HttpError(409, 'queue_edit_unavailable', 'Only complete plain text can be edited here.');
    if (input.action === 'move' && (snapshot.source.nextCursor || snapshot.pending.length || !Number.isInteger(input.index) || input.index! < 0 || input.index! >= page.items.length)) throw new HttpError(409, 'queue_conflict', 'Wait for pending submissions before reordering the complete queue.');
    const { original, removed } = await this.claim(id, itemId, epoch, hooks, snapshot, owner.owner);
    const ids = snapshot.source.data.map((row: Native) => row.id) as string[];
    if (input.action === 'move') { ids.splice(ids.indexOf(itemId), 1); ids.splice(input.index!, 0, itemId); }
    const position = ids.indexOf(itemId);
    const restored = { ...removed.message, id: input.operationId, clientUserMessageId: input.operationId, submissionOptions: removed.message.submissionOptions ?? this.options(owner), submission: { hostId: 'local', status: 'pending', queueModeOverride: 'queue-only', ...(removed.serverSubmission ? { editPosition: { messageId: original.id, previousMessageId: ids[position - 1] ?? null, nextMessageId: ids[position + 1] ?? null, serverSubmission: removed.serverSubmission, preserveSerializedContext: removed.preserveSerializedContext } } : {}) } };
    if (input.action === 'edit') {
      restored.text = input.text; restored.context = { ...restored.context, prompt: input.text };
      if (removed.serverSubmission) restored.submission.editPosition!.serverSubmission = { ...removed.serverSubmission, input: editQueueInput(removed.serverSubmission.input, input.text!, { cwd: thread.cwd, uploadsDirectory: this.uploadsDirectory }) };
    }
    await hooks.replacing?.({ id: input.operationId, clientUserMessageId: input.operationId, input: input.action === 'edit' ? editQueueInput(original.input, input.text!) : original.input });
    await this.stage(id, owner.owner, restored, epoch, removed.serverSubmission ? undefined : removed);
  }
  override async recoverShared(id: string, item: NativeQueueItem, immediate: boolean, epoch: string) {
    if (await this.route(id) === 'session') return this.sessions.recoverShared(id, item, immediate, epoch);
    await this.check(epoch); await this.writable(id); const owner = await this.currentOwner(id);
    if (immediate) {
      const input = item.desktopRestore?.message && !item.desktopRestore.serverSubmission ? pendingInput(item.desktopRestore.message) : item;
      const original = { ...input, clientUserMessageId: item.recoveryClientId ?? input.clientUserMessageId };
      if (owner.activeTurnId) await this.status.steerClaimed(owner.owner, id, { ...item.desktopRestore, serverSubmission: original });
      else await this.status.command(owner.owner, 'thread-follower-start-turn', { conversationId: id, turnStart: { request: { threadId: id, input: original.input, clientUserMessageId: original.clientUserMessageId }, context: { inheritThreadSettings: true } } }); return;
    }
    if (!item.desktopRestore?.message) throw new HttpError(409, 'queue_recovery_unavailable', 'This saved item lacks original context. Review it before sending.');
    const restore = item.desktopRestore;
    await this.stage(id, owner.owner, { ...restore.message, id: item.recoveryClientId ?? item.clientUserMessageId, submissionOptions: restore.message.submissionOptions ?? this.options(owner), submission: { hostId: 'local', status: 'pending', queueModeOverride: 'queue-only', ...(restore.serverSubmission ? { editPosition: { messageId: item.id, previousMessageId: restore.previousMessageId, nextMessageId: restore.nextMessageId, serverSubmission: restore.serverSubmission, preserveSerializedContext: restore.preserveSerializedContext } } : {}) } }, epoch, restore.serverSubmission ? undefined : restore);
  }
  override async close() { await super.close(); await this.sessions.close(); }
}
