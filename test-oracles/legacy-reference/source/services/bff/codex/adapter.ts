import { baseCapabilities, bytes, clip, HttpError, RetryBeforeDispatch, page, revision, type Adapter, type NativeQueueItem, type QueueClaimHooks } from '../domain.js';
import type { ActivitySnapshot, AnswerRequest, ComposerModel, ComposerPlugin, ComposerOptions, ComposerSpeedChange, MessageRequest, QuestionPage, QueueMutation, ResolvedAttachment, Message, SubagentPage, SubagentSummary, ThreadFilter, ThreadSummary, TimelinePage, Turn } from '../../../contracts/types.js';
import { MAX_ATTACHMENT_BYTES } from '../composer.js';
import { ReadRpc } from './rpc.js';
import { projectGoal } from './goal.js';
import { observePermissions, permissionOverrides } from './permissions.js';
import { transcribeNative } from './dictation.js';
import { DesktopStatus } from './ipc.js';
import { DesktopProjects } from './projects.js';
import { projectActivity, projectTurnFailure } from './activity.js';
import { participantEvents, projectParticipants, projectProgress } from './live-activity.js';
import { projectActivityDetail } from './activity-detail.js';
import { answerText, projectQuestions, validateAnswer } from './questions.js';
import { decodeSubagentCursor, isSubagent, projectSubagents, refuseSubagent } from './subagents.js';
import { decodeTimelineCursor, projectTimeline } from './timeline.js';
import { editableQueueInput, projectSharedQueue, queueSource } from './shared-queue.js';
import { projectMessage, sourceAttachments, type AttachmentContext, type HistoricalMediaSource } from './message-attachments.js';
import { HistoryCodex } from './history-adapter.js';
import { confirmationPrefix, pendingConfirmation } from './pending-inputs.js';
export { projectTurn } from './history-adapter.js';
type Native = Record<string, any>;
/** Audited follower commands; DesktopCodex supplies current queue integration. */
export class RealCodex extends HistoryCodex<DesktopStatus> {
 constructor(executable: string, projectStateFile?: string, sharedUrl?: string, transport: 'stdio' | 'proxy' = 'stdio') { super(executable, new DesktopStatus(), projectStateFile, sharedUrl, transport); }

  async questions(id: string) {
    await this.start();
    const cached = this.questionCache.get(id); if (cached && cached.expires > Date.now()) return cached.value;
    const existing = this.questionReads.get(id); if (existing) return existing;
    if (this.questionReads.size >= 4) throw new HttpError(503, 'source_busy', 'Too many question reads are pending.', true);
    const epoch = this.epoch;
    const work = this.readQuestions(id).then(value => {
      if (epoch === this.epoch && this.questionReads.get(id) === work) {
        if (this.questionCache.size >= 32) this.questionCache.delete(this.questionCache.keys().next().value!);
        this.questionCache.set(id, { value, expires: Date.now() + 5000 });
      }
      return value;
    }).finally(() => { if (this.questionReads.get(id) === work) this.questionReads.delete(id); });
    this.questionReads.set(id, work); return work;
  }
  protected async readQuestions(id: string) {
    const child = isSubagent(await this.metadata(id));
    const questionEpoch = this.epoch;
    if (!child && questionEpoch) {
      const pending = await this.status.pendingInputs(id).catch(() => null);
      const confirmations = pending?.requests.map(request => pendingConfirmation(id, questionEpoch, pending.owner, request)).filter((q): q is NonNullable<typeof q> => q != null) ?? [];
      if (confirmations.length) {
        // Blocking live input has priority and does not depend on transcript
        // persistence, historical gaps or large tool-output pages.
        const overflow = confirmations.length > 12;
        const data = { schemaVersion: 1 as const, threadId: id, questions: confirmations.slice(-12), truncated: overflow, canAnswer: !overflow, unavailableReason: overflow ? 'Too many pending requests. Review them before answering.' : null };
        return { ...data, revision: revision(data), observedAt: Date.now() };
      }
    }
    const source = await this.rpc.request('thread/turns/list', { threadId: id, limit: 10, sortDirection: 'desc', itemsView: 'summary' });
    let acquired = bytes(source), incomplete = false;
    if (acquired > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Question discovery exceeded its source budget.');
    let canAnswer = false, reason: string | null = null, ownerTurnId: string | undefined;
    try { if (!child) { const owner = await this.status.ownerSettings(id); canAnswer = owner.settings.resumeState === 'resumed'; ownerTurnId = owner.activeTurnId; } else reason = 'Subagent chats are read-only in Mobile.'; }
    catch { reason = 'Open this chat in Codex Desktop before answering.'; }
    const phase = this.status.observed().find(thread => thread.id === id)?.phase;
    // Independent read RPC can describe an externally owned active turn as
    // interrupted. Only actual owner activity overrides that saved status.
    const active = ownerTurnId ? source.data.find((turn: Native) => turn.id === ownerTurnId) : phase === 'idle' ? undefined : phase === 'running' || phase === 'waiting' ? source.data[0] : source.data.find((turn: Native) => turn.status === 'inProgress');
    const turns: Native[] = active ? [{ ...active, status: 'inProgress', items: [...(active.items || [])] }] : [];
    if (active) {
      // Read only this active turn, not ten historical question-bearing turns.
      const leading = await this.rpc.request('thread/items/list', { threadId: id, turnId: active.id, limit: 30, sortDirection: 'asc' });
      acquired += bytes(leading);
      if (acquired > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Question discovery exceeded its source budget.');
      incomplete = Boolean(leading.nextCursor);
      const pages = [leading];
      let safeQuestionItems: Set<string> | undefined;
      if (leading.nextCursor) {
        const tail = await this.rpc.request('thread/items/list', { threadId: id, turnId: active.id, limit: 20, sortDirection: 'desc' });
        acquired += bytes(tail);
        if (acquired > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Question discovery exceeded its source budget.');
        pages.push({ ...tail, data: [...tail.data].reverse() });
        const headIds = new Set(leading.data.map((entry: Native) => (entry.item || entry).id));
        // Overlapping ends cover the entire item sequence. Otherwise a reply in
        // the unseen middle could have answered a leading form; only tail forms
        // have contiguous later-receipt coverage and may be presented as pending.
        incomplete = !tail.data.some((entry: Native) => headIds.has((entry.item || entry).id));
        if (incomplete) safeQuestionItems = new Set(tail.data.map((entry: Native) => (entry.item || entry).id));
      }
      const relevant = pages.flatMap(page => page.data.map((entry: Native) => entry.item || entry)).filter((item: Native) => item.type === 'userMessage' || item.type === 'steeringUserMessage' && item.status === 'accepted' || item.type === 'agentMessage' && item.questions?.length);
      const sourceIds = new Set(relevant.map((item: Native) => item.id));
      turns[0]!.items = [...new Map([...(active.items || []).filter((item: Native) => !sourceIds.has(item.id)), ...relevant].map((item: Native) => [item.id, item])).values()].filter((item: Native) => item.type !== 'agentMessage' || !item.questions?.length || !safeQuestionItems || safeQuestionItems.has(item.id));
    }
    canAnswer &&= Boolean(active);
    if (!canAnswer) reason ||= active ? 'Open this chat in Codex Desktop before answering.' : 'There is no current active question turn.';
    return projectQuestions(id, turns, canAnswer, reason, incomplete);
  }
  async answer(id: string, input: AnswerRequest, beforeDispatch?: () => Promise<void>, expectedEpoch?: string) {
    const epoch = await this.identity(); this.questionCache.delete(id); this.questionReads.delete(id);
    if (expectedEpoch !== undefined && epoch !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
    await this.writable(id);
    if (input.questionId.startsWith(confirmationPrefix)) {
      const pending = await this.status.pendingInputs(id, true);
      const request = pending.requests.find(request => pendingConfirmation(id, epoch, pending.owner, request)?.id === input.questionId);
      const question = request && pendingConfirmation(id, epoch, pending.owner, request);
      if (!question) throw new HttpError(409, 'question_changed', 'This confirmation was answered or changed. Refresh before responding.');
      if (question.turnId !== input.turnId) throw new HttpError(409, 'question_changed', 'This confirmation belongs to another turn. Refresh before responding.');
      if (!question.options.includes(input.answer)) throw new HttpError(400, 'invalid_answer', 'Choose Allow once or Decline for this confirmation.');
      if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The source changed before the confirmation response.');
      await beforeDispatch?.();
      const action = input.answer === 'Allow once' ? 'accept' as const : 'decline' as const;
      await this.status.replyMcpElicitation(pending.owner, id, request!.id, { action, content: action === 'accept' ? {} : null, _meta: null });
      const after = await this.status.pendingInputs(id, true);
      if (after.owner !== pending.owner || after.requests.some(value => value.id === request!.id)) throw new HttpError(504, 'command_outcome_unknown', 'The confirmation response has not been confirmed. Refresh the session before retrying.');
      this.questionCache.delete(id); this.questionReads.delete(id); return;
    }
    const question = validateAnswer(await this.questions(id), input);
    if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
    await beforeDispatch?.();
    await this.send(id, { operationId: input.operationId, text: answerText(question, input.answer), model: null, effort: null, pluginIds: [], attachmentIds: [] }, [], epoch);
  }
  protected async currentOwner(id: string) {
    const owner = await this.status.ownerSettings(id);
    // Current Desktop can publish compact runtime snapshots without any turns.
    // Resolve only the newest turn when the stream cannot supply its ID; no resume.
    // The independent reader may mark an externally owned active turn interrupted;
    // the owner's runtime phase is authoritative and expectedTurnId guards races.
    if (!owner.activeTurnId && owner.settings.resumeState === 'resumed') {
      const latest = await this.rpc.request('thread/turns/list', { threadId: id, limit: 1, sortDirection: 'desc', itemsView: 'summary' });
      const turn = latest.data?.[0];
      const phase = this.status.observed().find(thread => thread.id === id)?.phase;
      const active = phase === 'running' || phase === 'waiting';
      if (typeof turn?.id === 'string' && (turn.status === 'inProgress' || active && turn.status !== 'failed')) owner.activeTurnId = turn.id;
    }
    return owner;
  }
  async composer(id: string): Promise<ComposerOptions> {
    const catalog = await this.choices();
    // Metadata read proves the ID exists; it never resumes or loads the thread.
    const thread = await this.metadata(id);
    let settings: Native = {}, mode = 'default', canSend = false, canStop = false, unavailableReason: string | null = null;
    try {
      refuseSubagent(thread);
      const owner = await this.currentOwner(id); settings = owner.settings; mode = owner.mode;
      canSend = settings.resumeState === 'resumed'; canStop = canSend && Boolean(owner.activeTurnId);
      if (!canSend) unavailableReason = 'The session connection is not ready. Refresh before sending.';
    } catch (error) { unavailableReason = error instanceof HttpError ? error.message : 'The Desktop owner is unavailable.'; }
    const permissionSource = settings.permissionObservation;
    const requirements = permissionSource ? await this.rpc.permissionRequirements().catch(() => undefined) : undefined;
    const permissions = observePermissions(permissionSource?.current, permissionSource?.latest, requirements);
    if (canSend && permissions.known && permissions.available.length > 0) { permissions.canSelect = true; permissions.unavailableReason = null; }
    return { models: catalog.models, plugins: catalog.plugins, pluginsAvailable: catalog.pluginsAvailable, pluginsUnavailableReason: catalog.pluginsUnavailableReason, speed: { known: Object.hasOwn(settings, 'serviceTier'), selectedTier: settings.serviceTier ?? null }, permissions, modes: [{ id: 'default', label: 'Default' }, { id: 'plan', label: 'Plan' }], selectedModel: settings.model || null, selectedEffort: settings.reasoningEffort || null, selectedMode: mode === 'plan' ? 'plan' : 'default', canSend, canStop, unavailableReason, maxAttachmentBytes: MAX_ATTACHMENT_BYTES };
  }
  async changeSpeed(id: string, input: ComposerSpeedChange, expectedEpoch?: string): Promise<void> {
    const epoch = await this.identity();
    if (expectedEpoch !== undefined && expectedEpoch !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed. Refresh settings.');
    await this.writable(id);
    const catalog = await this.choices(), owner = await this.status.ownerSettings(id);
    const observed = owner.settings;
    if (observed.resumeState !== 'resumed' || !Object.hasOwn(observed, 'serviceTier')) throw new HttpError(409, 'composer_settings_unavailable', 'Current speed is unavailable. Refresh this chat before changing it.');
    if (observed.model !== input.expected.model || (observed.reasoningEffort ?? null) !== input.expected.effort || observed.serviceTier !== input.expected.tier) throw new HttpError(409, 'composer_settings_conflict', 'The chat settings changed. Refresh before choosing a speed.');
    // The original disables speed changes for a flex session, even if the model
    // advertises faster tiers. Never silently convert that special session mode.
    if (observed.serviceTier === 'flex') throw new HttpError(409, 'composer_settings_unavailable', 'Speed changes are unavailable for this session mode.');
    const model = catalog.models.find(m => m.id === input.model);
    if (!model || (model.efforts.length ? input.effort === null || !model.efforts.includes(input.effort) : input.effort !== null)) throw new HttpError(400, 'invalid_model_selection', 'Choose an available model and reasoning level.');
    if (input.tier !== null && !model.serviceTiers?.some(t => t.id === input.tier)) throw new HttpError(400, 'invalid_service_tier', 'This speed is unavailable for the selected model.');
    if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed. Refresh settings.');
    await this.status.updateComposerSettings(owner.owner, id, { model: input.model, effort: input.effort, serviceTier: input.tier }, { model: input.expected.model, effort: input.expected.effort });
    // ACK proves the partial update was accepted. A matching source observation
    // is also required before reporting success; never repeat an uncertain write.
    try {
      for (let attempt = 0; attempt < 3; attempt++) {
        const updated = await this.status.ownerSettings(id);
        if (updated.owner !== owner.owner || await this.identity() !== epoch) break;
        if (updated.settings.model === input.model && (updated.settings.reasoningEffort ?? null) === input.effort && Object.hasOwn(updated.settings, 'serviceTier') && (updated.settings.serviceTier === input.tier || input.tier === null && updated.settings.serviceTier === 'default')) return;
        if (attempt < 2) await new Promise(resolve => setTimeout(resolve, 100));
      }
    } catch { /* An applied change with an unavailable readback is uncertain. */ }
    throw new HttpError(504, 'command_outcome_unknown', 'The speed change could not be confirmed. Refresh the chat settings before trying again.');
  }
  async queueReady(id: string) {
    const thread = await this.metadata(id); refuseSubagent(thread);
    if (!this.status.observed().some(t => t.id === id)) {
      this.status.track({ id, title: clip(thread.name || thread.preview || 'Untitled chat', 160).text, updatedAt: (thread.updatedAt || 0) * 1000, phase: 'unknown', queued: false, project: null });
    }
    try {
      const owner = await this.currentOwner(id), observed = this.status.observed().find(t => t.id === id);
      return owner.settings.resumeState === 'resumed' && !owner.activeTurnId && observed?.phase === 'idle' && !observed.queued;
    } catch (error) { if (error instanceof HttpError && ['desktop_unavailable', 'desktop_owner_unavailable'].includes(error.code)) return false; throw error; }
  }
  async sendQueued(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch: string) {
    await this.send(id, input, attachments, expectedEpoch, true);
  }
  protected async nativeQueue(id: string) {
    await this.start(); const source = await this.rpc.request('thread/queue/list', { threadId: id, limit: 20 }); queueSource(source); return source;
  }
  async readSharedQueue(id: string) {
    const metadata = await this.metadata(id), source = await this.nativeQueue(id);
    let canSendNow = false, reason: string | null = 'Open this chat in Codex Desktop before sending.';
    if (!isSubagent(metadata)) {
      try { const owner = await this.currentOwner(id); canSendNow = owner.settings.resumeState === 'resumed' && !owner.activeTurnId && this.status.observed().find(t => t.id === id)?.phase === 'idle'; reason = canSendNow ? null : 'Send now is unavailable while the current Desktop turn is active.'; } catch { /* A readable native queue does not require a writable owner. */ }
    } else reason = 'Subagent chats are read-only in Mobile.';
    return projectSharedQueue(id, source, canSendNow, reason);
  }
  async enqueueShared(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch: string): Promise<void | 'send' | 'steer' | 'queue'> {
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before queueing.', true);
    await this.writable(id); const catalog = await this.choices(); let owner = await this.currentOwner(id);
    if (owner.settings.resumeState !== 'resumed') throw new HttpError(409, 'desktop_owner_unavailable', 'Open this chat in Codex Desktop before queueing.');
    const model = input.model || owner.settings.model, choice = catalog.models.find(m => m.id === model);
    if (!choice) throw new HttpError(400, 'model_unavailable', 'Choose a model from the current catalog.');
    const effort = input.effort || owner.settings.reasoningEffort || choice.defaultEffort;
    if (!choice.efforts.includes(effort)) throw new HttpError(400, 'effort_unavailable', 'Choose a supported reasoning effort.');
    if (input.mode !== undefined && input.mode !== owner.mode) throw new HttpError(409, 'queue_mode_unavailable', 'The shared queue uses the current chat mode. Review this saved message before sending it immediately.');
    if (input.pluginIds.length && !catalog.pluginsAvailable) throw new HttpError(503, 'plugin_catalog_unavailable', 'Plugins could not be verified. Retry after refreshing, or remove selected plugins. No message was sent.', true);
    const selected = input.pluginIds.map(id => { const plugin = catalog.plugins.find(p => p.id === id); if (!plugin) throw new HttpError(400, 'plugin_unavailable', 'A selected plugin is no longer available.'); return plugin; });
    const mentions = selected.map(p => `[@${p.label.replace(/[\[\]\\]/g, '')}](plugin://${p.id})`);
    const nativeInput: Native[] = [{ type: 'text', text: [...mentions, input.text].filter(Boolean).join('\n'), text_elements: [] }, ...selected.map(p => ({ type: 'mention', name: p.label, path: `plugin://${p.id}` }))];
    for (const attachment of attachments) {
      if (['image/png', 'image/jpeg', 'image/webp', 'image/gif'].includes(attachment.mimeType)) nativeInput.push({ type: 'localImage', path: attachment.path });
      else { nativeInput.push({ type: 'text', text: `Attached file: ${attachment.name}\n${attachment.path}`, text_elements: [] }); nativeInput.push({ type: 'mention', name: attachment.name, path: attachment.path }); }
    }
    const source = await this.nativeQueue(id);
    if (source.data.length >= 20 || source.nextCursor) throw new HttpError(409, 'queue_full', 'The shared queue already holds twenty messages.');
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before queueing.', true);
    if (model !== owner.settings.model || effort !== owner.settings.reasoningEffort) {
      await this.status.updateQueueSettings(owner.owner, id, { model, effort }, owner.settings.reasoningEffort ?? null);
      owner = await this.currentOwner(id);
      if (owner.settings.model !== model || owner.settings.reasoningEffort !== effort) throw new HttpError(409, 'queue_conflict', 'The current chat model changed. Review it before queueing.');
    }
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before queueing.', true);
    const result = await this.rpc.queueCommand('add', { threadId: id, input: nativeInput, clientUserMessageId: input.operationId });
    if (typeof result.queuedSubmission?.id !== 'string' || result.queuedSubmission.clientUserMessageId !== input.operationId) throw new HttpError(504, 'command_outcome_unknown', 'The native queue did not confirm this message. Refresh before another attempt.');
  }
  async sendSharedNow(id: string, itemId: string, expectedEpoch: string, hooks: QueueClaimHooks) {
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed.', true);
    await this.writable(id); const owner = await this.currentOwner(id);
    if (owner.settings.resumeState !== 'resumed') throw new HttpError(409, 'desktop_owner_unavailable', 'Open this chat in Desktop before sending.');
    const source = await this.nativeQueue(id), item = queueSource(source).find(row => row.id === itemId) as NativeQueueItem | undefined;
    if (!item) throw new HttpError(409, 'queue_item_unavailable', 'The queued message was already removed or consumed.');
    await hooks.reserve(item);
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before claiming this message.', true);
    const removed = await this.status.claimQueued(owner.owner, id, itemId);
    if (removed === null) throw new HttpError(409, 'queue_item_unavailable', 'The queued message was already removed or consumed.');
    if (removed?.canRestore === false || !removed?.message || revision(removed.serverSubmission) !== revision(item)) throw new HttpError(504, 'command_outcome_unknown', 'Desktop supplied a changed or unresolved queued message. Review its delivery before continuing.');
    await hooks.claimed();
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before sending the claimed message.', true);
    const current = await this.currentOwner(id);
    if (current.owner !== owner.owner || current.settings.resumeState !== 'resumed') throw new HttpError(409, 'desktop_owner_unavailable', 'The execution owner changed after the queue claim. Review the saved message.');
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before sending the claimed message.', true);
    if (current.activeTurnId) await this.status.steerClaimed(owner.owner, id, removed);
    else await this.status.command(owner.owner, 'thread-follower-start-turn', { conversationId: id, turnStart: { request: { threadId: id, input: item.input, clientUserMessageId: item.clientUserMessageId }, context: { inheritThreadSettings: true } } });
    this.activityCache.delete(id); this.questionCache.delete(id); this.questionReads.delete(id);
  }
  async recoverShared(id: string, item: NativeQueueItem, immediate: boolean, expectedEpoch: string) {
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed.', true);
    await this.writable(id); const owner = await this.currentOwner(id);
    if (owner.settings.resumeState !== 'resumed') throw new HttpError(409, 'desktop_owner_unavailable', 'Open this chat in Desktop before recovering the message.');
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before recovering the message.', true);
    if (immediate) await this.status.command(owner.owner, 'thread-follower-start-turn', { conversationId: id, turnStart: { request: { threadId: id, input: item.input, clientUserMessageId: item.clientUserMessageId }, context: { inheritThreadSettings: true } } });
    else { const result = await this.rpc.queueCommand('add', { threadId: id, input: item.input, clientUserMessageId: item.clientUserMessageId }); if (result.queuedSubmission?.clientUserMessageId !== item.clientUserMessageId) throw new HttpError(504, 'command_outcome_unknown', 'Recovery was not confirmed.'); }
  }
  async mutateShared(id: string, input: QueueMutation, expectedEpoch: string) {
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed.', true);
    await this.writable(id);
    const page = await this.readSharedQueue(id);
    if (page.revision !== input.expectedRevision) throw new HttpError(409, 'queue_conflict', 'The shared queue changed. Refresh before editing.');
    const source = await this.nativeQueue(id), rows = queueSource(source), item = rows.find(row => row.id === input.itemId);
    if (!item) throw new HttpError(409, 'queue_item_unavailable', 'This queued message was already removed or consumed.');
    // Compare the actual rows again after owner discovery, not just the phone's projection.
    if (projectSharedQueue(id, source, page.items[0]?.canSendNow ?? false, page.items[0]?.sendNowUnavailableReason ?? null).revision !== page.revision) throw new HttpError(409, 'queue_conflict', 'The shared queue changed. Refresh before editing.');
    if (input.action === 'edit' && (!editableQueueInput(item.input) || !page.items.find(row => row.id === item.id)?.editable || typeof input.text !== 'string' || !input.text.trim())) throw new HttpError(409, 'queue_edit_unavailable', 'Only a complete plain-text queued message can be edited here.');
    if (input.action === 'move' && (source.nextCursor || !Number.isInteger(input.index) || input.index! < 0 || input.index! >= rows.length)) throw new HttpError(409, 'queue_conflict', 'Refresh the complete queue before reordering.');
    if (input.action === 'send_now' && !page.items.find(row => row.id === item.id)?.canSendNow) throw new HttpError(409, 'queue_send_unavailable', page.items.find(row => row.id === item.id)?.sendNowUnavailableReason || 'Send now is unavailable.');
    if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before editing the queue.', true);
    if (input.action === 'remove') {
      const result = await this.rpc.queueCommand('delete', { threadId: id, queuedSubmissionId: item.id });
      if (typeof result.deleted !== 'boolean') throw new HttpError(504, 'command_outcome_unknown', 'Queue removal was not confirmed.');
      if (!result.deleted) throw new HttpError(409, 'queue_item_unavailable', 'The queued message was already removed or consumed.');
    } else if (input.action === 'edit') {
      const result = await this.rpc.queueCommand('update', { threadId: id, queuedSubmissionId: item.id, input: [{ ...item.input[0], text: input.text }] });
      if (result.queuedSubmission?.id !== item.id) throw new HttpError(504, 'command_outcome_unknown', 'Queue editing was not confirmed.');
    } else if (input.action === 'move') {
      const ids = rows.map(row => row.id); ids.splice(ids.indexOf(item.id), 1); ids.splice(input.index!, 0, item.id);
      await this.rpc.queueCommand('reorder', { threadId: id, queuedSubmissionIds: ids });
    } else if (input.action === 'send_now') {
      const owner = await this.currentOwner(id);
      if (owner.activeTurnId || owner.settings.resumeState !== 'resumed') throw new HttpError(409, 'queue_send_unavailable', 'The Desktop owner is no longer idle.');
      const result = await this.rpc.queueCommand('start', { threadId: id, queuedSubmissionId: item.id });
      if (typeof result.turn?.id !== 'string') throw new HttpError(504, 'command_outcome_unknown', 'Queued delivery was not confirmed.');
    } else throw new HttpError(400, 'invalid_request', 'Unsupported native queue action.');
  }
  async send(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch = this.epoch, idleOnly = false): Promise<'send' | 'steer'> {
    const epoch = await this.identity();
    if (expectedEpoch !== undefined && expectedEpoch !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
    const thread = await this.writable(id);
    const catalog = await this.choices();
    let owner = await this.currentOwner(id);
    if (owner.settings.resumeState !== 'resumed') throw new HttpError(409, 'session_unavailable', 'The session connection is not ready. Refresh before sending.');
    const resolvePermission = async (current: typeof owner): Promise<Native> => {
      if (input.permission === undefined) return {};
      const observation = current.settings.permissionObservation;
      const requirements = await this.rpc.permissionRequirements().catch(() => undefined);
      const overrides = permissionOverrides(input.permission, thread?.cwd, observation?.current, observation?.latest, requirements);
      if (Object.keys(overrides).length && current.activeTurnId) throw new HttpError(409, idleOnly ? 'queue_waiting' : 'permission_requires_idle', 'Queue this message to apply the selected permissions after the current turn. No message was sent.');
      return overrides;
    };
    let overrides = await resolvePermission(owner);
    const model = input.model || owner.settings.model;
    const choice = catalog.models.find(m => m.id === model);
    if (!choice) throw new HttpError(400, 'model_unavailable', 'Choose a model from the current catalog.');
    const effort = input.effort || owner.settings.reasoningEffort || choice.defaultEffort;
    if (!choice.efforts.includes(effort)) throw new HttpError(400, 'effort_unavailable', 'Choose a supported reasoning effort for this model.');
    if (input.pluginIds.length && !catalog.pluginsAvailable) throw new HttpError(503, 'plugin_catalog_unavailable', 'Plugins could not be verified. Retry after refreshing, or remove selected plugins. No message was sent.', true);
    const selected = input.pluginIds.map(id => { const plugin = catalog.plugins.find(p => p.id === id); if (!plugin) throw new HttpError(400, 'plugin_unavailable', 'A selected plugin is no longer installed or enabled.'); return plugin; });
    const mentions = selected.map(p => `[@${p.label.replace(/[\[\]\\]/g, '')}](plugin://${p.id})`);
    const nativeInput: Native[] = [{ type: 'text', text: [...mentions, input.text].filter(Boolean).join('\n'), text_elements: [] }, ...selected.map(p => ({ type: 'mention', name: p.label, path: `plugin://${p.id}` }))];
    for (const attachment of attachments) {
      if (['image/png', 'image/jpeg', 'image/webp', 'image/gif'].includes(attachment.mimeType)) nativeInput.push({ type: 'localImage', path: attachment.path });
      else { nativeInput.push({ type: 'text', text: `Attached file: ${attachment.name}\n${attachment.path}`, text_elements: [] }); nativeInput.push({ type: 'mention', name: attachment.name, path: attachment.path }); }
    }
    if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
    // The legacy owner protocol has no atomic idle precondition. Check again
    // after preparation, never overwrite its native queue, and document the
    // final remote check-to-dispatch race rather than claiming atomicity.
    if (idleOnly && !await this.queueReady(id)) throw new HttpError(409, 'queue_waiting', 'Waiting for the Desktop owner to become idle.');
    if (input.mode === undefined && (model !== owner.settings.model || effort !== owner.settings.reasoningEffort)) {
      // Native collaborationMode takes precedence over top-level model/effort.
      // Let the existing owner merge the selection into its own mode so custom
      // instructions and permissions never need to be copied or reconstructed.
      if (typeof owner.settings.model !== 'string') throw new HttpError(409, 'composer_settings_conflict', 'The current chat model is unavailable. Refresh before sending. No message was sent.');
      await this.status.updateModelSettings(owner.owner, id, { model, effort }, { model: owner.settings.model, effort: owner.settings.reasoningEffort ?? null });
      if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
      const updated = await this.currentOwner(id);
      if (updated.owner !== owner.owner || updated.settings.resumeState !== 'resumed' || updated.settings.model !== model || updated.settings.reasoningEffort !== effort) throw new HttpError(409, 'composer_settings_conflict', 'The chat owner or model settings changed. Refresh before sending. No message was sent.');
      owner = updated;
      if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
      if (idleOnly && !await this.queueReady(id)) throw new HttpError(409, 'queue_waiting', 'Waiting for the Desktop owner to become idle.');
    }
    // Desktop defaults optional admission to false. Its UI additionally gates
    // that extension by host/feature availability; forcing it breaks user chats
    // on transports without sendAppServerExtensionRequest before any dispatch.
    if (input.permission !== undefined) {
      const latest = await this.currentOwner(id);
      if (latest.owner !== owner.owner || latest.settings.resumeState !== 'resumed') throw new HttpError(409, 'permission_unavailable', 'The execution owner changed. Refresh before sending. No message was sent.');
      overrides = await resolvePermission(latest);
      if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
      owner = latest;
    }
    if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
    await this.status.command(owner.owner, 'thread-follower-start-turn', { conversationId: id, turnStart: { request: { threadId: id, input: nativeInput, model, effort, ...overrides, clientUserMessageId: input.operationId, ...(input.mode === undefined ? {} : { collaborationMode: { mode: input.mode, settings: { model, reasoning_effort: effort, developer_instructions: null } } }) }, context: { inheritThreadSettings: true } } });
    this.activityCache.delete(id);
    this.questionCache.delete(id); this.questionReads.delete(id);
    return owner.activeTurnId ? 'steer' : 'send';
  }
  async prepareTurnRetry(id: string, turnId: string, epoch: string): Promise<() => Promise<void>> {
    await this.writable(id);
    const owner = await this.currentOwner(id);
    const requireCurrentFailure = async () => {
      const current = await this.status.pendingInputs(id, true);
      const latest = await this.rpc.request('thread/turns/list', { threadId: id, limit: 1, sortDirection: 'desc', itemsView: 'summary' });
      const failure = projectTurnFailure(latest.data?.[0]);
      if (current.owner !== owner.owner || current.requests.length || current.turnActive || current.phase === 'running' || current.phase === 'unknown' ||
          failure?.turnId !== turnId || failure.kind !== 'capacity')
        throw new HttpError(409, 'turn_retry_stale', 'This is no longer the current retryable failure. Refresh the chat.');
      if (!current.isCurrent()) throw new HttpError(409, 'turn_retry_observation_changed', 'The Desktop chat changed during retry preparation. Try again.', true);
      return current;
    };
    await requireCurrentFailure();
    return async () => {
      let current;
      try {
        if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The session source changed before retry.');
        current = await requireCurrentFailure();
        if (!current.isCurrent()) throw new HttpError(409, 'turn_retry_observation_changed', 'The Desktop chat changed during retry preparation. Try again.', true);
      } catch (error) {
        throw RetryBeforeDispatch.from(error);
      }
      this.activityCache.delete(id);
      await this.status.command(owner.owner, 'thread-follower-start-turn', {
        conversationId: id, turnStart: {
          request: { threadId: id, input: [], turnTrigger: 'capacity_retry_manual' },
          context: { inheritThreadSettings: true }
        }
      });
      this.activityCache.delete(id);
    };
  }
  async stop(id: string, expectedEpoch?: string) {
    const epoch = await this.identity();
    if (expectedEpoch !== undefined && epoch !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
    await this.writable(id);
    const owner = await this.currentOwner(id);
    if (!owner.activeTurnId) throw new HttpError(409, 'no_active_turn', 'There is no observed active turn to stop. Refresh the chat.');
    if (await this.identity() !== epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed before dispatch.', true);
    await this.status.command(owner.owner, 'thread-follower-interrupt-turn', { conversationId: id, mode: 'user-stop', expectedTurnId: owner.activeTurnId });
  }
}
