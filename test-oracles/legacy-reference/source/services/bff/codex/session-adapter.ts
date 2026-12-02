import { HistoryCodex } from './history-adapter.js';
import { SessionStatus, serverPhase } from './session-status.js';
import { bytes, clip, revision, HttpError, type QueueClaimHooks, type NativeQueueItem, type BranchHooks } from '../domain.js';
import type { BranchRequest } from '../../../contracts/types.js';
import type { ComposerOptions, ComposerSpeedChange, MessageRequest, ResolvedAttachment, AnswerRequest, QueueMutation } from '../../../contracts/types.js';
import { MAX_ATTACHMENT_BYTES } from '../composer.js';
import { observePermissions, permissionOverrides } from './permissions.js';
import { isSubagent, refuseSubagent } from './subagents.js';
import { projectQuestions, validateAnswer, answerText } from './questions.js';
import { editableQueueInput, editQueueInput, projectSharedQueue, queueSource } from './shared-queue.js';
import { goalPage } from './goal.js';
import type { GoalMutation } from '../../../contracts/types.js';
import type { CreateThreadRequest, RenameThreadRequest, ThreadSummary } from '../../../contracts/types.js';
import { stat, realpath } from 'node:fs/promises';
import path from 'node:path';
import { validateBranchMessage } from './branch.js';
type Native = Record<string, any>;
export const sessionCapabilities = { renameThreads: true, createThreads: true, messageBranching: true, historyGroups: true, activeHistoryGroups: true, historyPaging: true, activityCoverage: 'observed' as const, commands: true, queueEditing: true, voice: false as const, push: false as const, passkeys: false as const, events: false as const, attachments: true, composer: true, plugins: true, projects: true, activity: true, ownerModeInheritance: true, questions: true, activityDetails: true, subagents: true, liveActivity: true, dictation: true, timeline: true, historicalAttachments: true, sessionConnect: true, sharedQueue: true, sessionStatus: true };

/** A client of one persistent session server. No Desktop IPC or chat owners. */
export class ServerCodex extends HistoryCodex<SessionStatus> {
  async threadName(id: string) { return (await this.metadata(id)).name ?? ''; }
  async renameThread(id: string, input: RenameThreadRequest, expectedEpoch: string, beforeDispatch: () => Promise<void>) {
    await this.epochCheck(expectedEpoch);
    const thread = await this.metadata(id);
    if (thread.archived || thread.ephemeral) throw new HttpError(409, 'rename_unavailable', 'This chat cannot be renamed.');
    await this.epochCheck(expectedEpoch);
    await beforeDispatch();
    try {
      await this.rpc.setThreadName(id, input.name);
      const renamed = await this.metadata(id);
      await this.epochCheck(expectedEpoch);
      if (renamed.name !== input.name) throw Error('Name readback differs');
    } catch (error) {
      if (error instanceof HttpError && ['command_rejected', 'session_in_use'].includes(error.code)) throw error;
      throw new HttpError(504, 'command_outcome_unknown', 'The chat name could not be confirmed. Refresh the chat list.');
    }
    this.projectSource.clear();
  }
  async branchThread(id: string, input: BranchRequest, expectedEpoch: string, hooks: BranchHooks, known?: ThreadSummary): Promise<ThreadSummary> {
    await this.epochCheck(expectedEpoch);
    const source = await this.writable(id);
    if (source.ephemeral || source.archived || typeof source.cwd !== 'string' || !source.cwd) throw new HttpError(409, 'branch_unavailable', 'This conversation does not support a persistent branch.');
    const [summary] = await this.projectSource.decorate([{ id, title: '', updatedAt: 0, phase: 'unknown', queued: false, project: null }], [source]);
    let destination = known;
    if (!destination) {
      await validateBranchMessage((method, params) => this.rpc.request(method as any, params), id, input);
      await this.epochCheck(expectedEpoch); await hooks.dispatch();
      const result = await this.rpc.forkThread(id, input.turnId);
      const created = result?.thread;
      if (bytes(result) > 1048576 || !created || typeof created.id !== 'string' || !/^[a-zA-Z0-9_-]{1,128}$/.test(created.id) || created.id === id) throw new HttpError(504, 'command_outcome_unknown', 'The server did not confirm the branch identity.');
      destination = { id: created.id, title: clip(created.name || source.name || source.preview || 'Branch', 160).text, updatedAt: (created.updatedAt || Date.now() / 1000) * 1000, phase: 'idle', queued: false, project: summary?.project ?? null, projectId: summary?.projectId ?? null };
      // Persist the created identity before any further read or optional setup.
      await hooks.created(destination);
      this.rememberSession(created.id, result);
    }
    await this.epochCheck(expectedEpoch);
    const target = await this.metadata(destination.id);
    const latest = await this.rpc.request('thread/turns/list', { threadId: destination.id, limit: 1, sortDirection: 'desc', itemsView: 'summary' });
    const samePath = (a: string, b: string) => process.platform === 'win32' ? path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase() : path.resolve(a) === path.resolve(b);
    if (target.forkedFromId !== id || target.ephemeral || isSubagent(target) || typeof target.cwd !== 'string' || !samePath(target.cwd, source.cwd) || (target.projectId ?? null) !== (source.projectId ?? null) || latest.data?.[0]?.id !== input.turnId || latest.data?.[0]?.status === 'inProgress') throw new HttpError(504, 'command_outcome_unknown', 'The created branch is retained, but its context could not yet be confirmed. Retry this operation.');
    await this.epochCheck(expectedEpoch); this.status.update(target); this.projectSource.clear();
    return destination;
  }
  async createThread(input: CreateThreadRequest, expectedEpoch: string, beforeDispatch: () => Promise<void>): Promise<ThreadSummary> {
    await this.epochCheck(expectedEpoch);
    const { project, roots } = await this.projectSource.creationProject(input.projectId);
    if (input.fromThreadId) {
      const thread = await this.metadata(input.fromThreadId);
      const [context] = await this.projectSource.decorate([{ id: thread.id, title: '', updatedAt: 0, phase: 'unknown', queued: false, project: null }], [thread]);
      if (context?.projectId !== project.id) throw new HttpError(409, 'project_changed', 'This chat is no longer in the selected project. Refresh before creating a chat.');
    }
    let cwd: string;
    try { if (!(await stat(roots[0]!)).isDirectory()) throw Error(); cwd = await realpath(roots[0]!); }
    catch { throw new HttpError(409, 'project_folder_unavailable', 'The project folder is unavailable on this PC. No chat was created.'); }
    await this.epochCheck(expectedEpoch); await beforeDispatch();
    // Only the explicit create action reaches thread/start. Defaults stay under
    // the server's configured model and permission policy; no turn is started.
    try {
      const result = await this.rpc.createThread({ projectId: project.id, cwd, runtimeWorkspaceRoots: roots });
      const thread = result.thread;
      if (bytes(result) > 1048576 || !thread || typeof thread.id !== 'string' || !/^[a-zA-Z0-9_-]{1,128}$/.test(thread.id) || thread.projectId !== project.id || typeof result.model !== 'string' || !result.model || typeof result.cwd !== 'string') throw Error('Invalid creation acknowledgement');
      const normalize = (value: string) => process.platform === 'win32' ? path.resolve(value).toLowerCase() : path.resolve(value);
      if (normalize(await realpath(result.cwd)) !== normalize(cwd)) throw Error('Unexpected creation folder');
      await this.epochCheck(expectedEpoch);
      // Naming materializes the durable empty rollout. Without it the native
      // server discards a never-messaged thread when this connection closes.
      await beforeDispatch(); await this.rpc.setThreadName(thread.id, 'New chat');
      const persisted = await this.metadata(thread.id);
      if (persisted.projectId !== project.id || persisted.name !== 'New chat') throw Error('Creation was not persisted');
      await this.epochCheck(expectedEpoch);
      this.rememberSession(thread.id, result); this.status.update(thread); this.projectSource.clear();
      return { id: thread.id, title: 'New chat', updatedAt: (typeof thread.updatedAt === 'number' ? thread.updatedAt * 1000 : Date.now()), phase: 'idle', queued: false, project: project.name, projectId: project.id };
    } catch { throw new HttpError(504, 'command_outcome_unknown', 'Chat creation could not be confirmed. Check the project list before starting another creation request.'); }
  }
  private goalGates = new Map<string, Promise<unknown>>();
  override async goal(id: string) {
    await this.start(); await this.writable(id);
    return goalPage(id, await this.rpc.request('thread/goal/get', { threadId: id }));
  }
  async mutateGoal(id: string, input: GoalMutation, expectedEpoch: string) {
    if (this.goalGates.size >= 32 && !this.goalGates.has(id)) throw new HttpError(503, 'source_busy', 'Too many goal changes are pending.');
    const work = (this.goalGates.get(id) ?? Promise.resolve()).catch(() => {}).then(async () => {
      await this.epochCheck(expectedEpoch);
      const before = await this.goal(id);
      if (before.revision !== input.expectedRevision) throw new HttpError(409, 'goal_conflict', 'The goal changed. Refresh it before applying your change.');
      if (input.action === 'create' ? !before.canCreate : !before.goal || !before.actions.includes(input.action)) throw new HttpError(409, 'goal_unavailable', 'This action is unavailable for the current goal.');
      const writesObjective = input.action === 'edit' || input.action === 'create';
      if (writesObjective && (!input.objective?.trim() || Buffer.byteLength(input.objective) > 16000)) throw new HttpError(400, 'invalid_goal', 'Enter a goal of at most 16000 UTF-8 bytes.');
      // Explicit mutation may load a free session. Never acquire another writer.
      await this.prepare(id, expectedEpoch);
      if ((await this.goal(id)).revision !== before.revision) throw new HttpError(409, 'goal_conflict', 'The goal changed. Refresh it.');
      const params = { threadId: id, origin: 'user', ...(input.action === 'remove' ? {} : { status: input.action === 'pause' ? 'paused' : 'active', ...(writesObjective ? { objective: input.objective!.trim() } : {}) }) };
      const result = await this.rpc.goalCommand(input.action === 'remove' ? 'clear' : 'set', params);
      this.activityCache.delete(id);
      // Once dispatched, failed or racing confirmation is uncertain, never replay.
      try {
        await this.epochCheck(expectedEpoch);
        const after = await this.goal(id);
        if (input.action === 'remove' ? result?.cleared === true && after.goal === null : after.goal?.status === params.status && (!writesObjective || after.goal?.objective === params.objective)) return;
      } catch { /* acknowledged write without reliable confirmation */ }
      throw new HttpError(504, 'command_outcome_unknown', 'The goal change could not be confirmed. Refresh before another action.');
    });
    this.goalGates.set(id, work);
    try { await work; } finally { if (this.goalGates.get(id) === work) this.goalGates.delete(id); }
  }
  override readonly capabilities = sessionCapabilities;
  private settings = new Map<string, Native>();
  constructor(executable: string, projectStateFile?: string, sharedUrl?: string) {
    super(executable, new SessionStatus(), projectStateFile, sharedUrl, 'proxy');
    this.status.bind(this.rpc);
    this.rpc.onNotification = (method, params) => {
      if (!params || typeof params.threadId !== 'string') return;
      if (method === 'thread/tokenUsage/updated') this.status.updateTokenUsage(params.threadId, params.tokenUsage);
      if (method === 'thread/settings/updated' && this.settings.has(params.threadId) && params.threadSettings && typeof params.threadSettings === 'object' && typeof params.threadSettings.model === 'string' && bytes(params.threadSettings) < 65536) this.settings.set(params.threadId, { ...params.threadSettings, serviceTier: params.threadSettings.serviceTier === 'default' ? null : params.threadSettings.serviceTier });
      this.activityCache.delete(params.threadId); this.questionCache.delete(params.threadId);
    };
  }
  override async identity() { const previous = this.epoch, value = await super.identity(); if (previous && previous !== value) this.settings.clear(); return value; }
  /** Explicit session open/command preparation, never from a history/option GET. */
  async connectSession(id: string, expectedEpoch?: string) {
    const epoch = await this.epochCheck(expectedEpoch);
    await this.start(); await this.writable(id);
    await this.epochCheck(epoch);
    const result = await this.rpc.sessionCommand('thread/resume', { threadId: id, excludeTurns: true });
    await this.epochCheck(epoch);
    if (result.thread?.id !== id || bytes(result) > 1048576 || typeof result.model !== 'string') throw new HttpError(502, 'session_invalid', 'The server returned an invalid session.');
    this.rememberSession(id, result);
    this.status.update(result.thread);
  }
  private rememberSession(id: string, result: Native) {
    if (this.settings.size >= 32) this.settings.delete(this.settings.keys().next().value!);
    this.settings.set(id, { model: result.model, effort: result.reasoningEffort ?? null, serviceTier: result.serviceTier === 'default' ? null : result.serviceTier ?? null, collaborationMode: result.collaborationMode, approvalPolicy: result.approvalPolicy, approvalsReviewer: result.approvalsReviewer, sandboxPolicy: result.sandbox, activePermissionProfile: result.activePermissionProfile, runtimeWorkspaceRoots: result.runtimeWorkspaceRoots });
  }
  private async session(id: string) {
    const thread = await this.metadata(id); this.status.update(thread); let turnId: string | undefined;
    if (['running', 'waiting'].includes(serverPhase(thread))) {
      const latest = await this.rpc.request('thread/turns/list', { threadId: id, limit: 1, sortDirection: 'desc', itemsView: 'summary' });
      if (latest.data?.[0]?.status === 'inProgress') turnId = latest.data[0].id;
      if (!turnId) throw new HttpError(409, 'session_state_changed', 'The running turn changed. Refresh the session.');
    }
    return { thread, turnId, settings: this.settings.get(id) ?? { model: thread.model, effort: thread.reasoningEffort } };
  }
  async composer(id: string): Promise<ComposerOptions> {
    await this.start(); const catalog = await this.choices(), { thread, turnId, settings } = await this.session(id), child = isSubagent(thread);
    const permissions = observePermissions(settings, {}, await this.rpc.permissionRequirements().catch(() => undefined));
    if (!child && permissions.known && permissions.available.length) { permissions.canSelect = true; permissions.unavailableReason = null; }
    return { models: catalog.models, plugins: catalog.plugins, pluginsAvailable: catalog.pluginsAvailable, pluginsUnavailableReason: catalog.pluginsUnavailableReason, speed: { known: Object.hasOwn(settings, 'serviceTier'), selectedTier: settings.serviceTier ?? null }, permissions, modes: [{ id: 'default', label: 'Default' }, { id: 'plan', label: 'Plan' }], selectedModel: settings.model ?? null, selectedEffort: settings.effort ?? null, selectedMode: settings.collaborationMode?.mode === 'plan' ? 'plan' : 'default', canSend: !child, canStop: !child && Boolean(turnId), unavailableReason: child ? 'Subagent chats are read-only.' : null, maxAttachmentBytes: MAX_ATTACHMENT_BYTES };
  }
  private async epochCheck(expected?: string) { const current = await this.identity(); if (expected !== undefined && expected !== current) throw new HttpError(409, 'source_changed', 'The source changed. Refresh the session.', true); return current; }
  private async prepare(id: string, expected?: string) { const epoch = await this.epochCheck(expected); await this.connectSession(id, epoch); return epoch; }
  async changeSpeed(id: string, input: ComposerSpeedChange, expectedEpoch?: string) {
    const epoch = await this.prepare(id, expectedEpoch), { settings } = await this.session(id), catalog = await this.choices();
    if (settings.model !== input.expected.model || settings.effort !== input.expected.effort || settings.serviceTier !== input.expected.tier) throw new HttpError(409, 'composer_settings_conflict', 'The session settings changed. Refresh before choosing a speed.');
    if (settings.serviceTier === 'flex') throw new HttpError(409, 'composer_settings_unavailable', 'Speed changes are unavailable for this session mode.');
    const model = catalog.models.find(m => m.id === input.model);
    if (!model || input.effort !== null && !model.efforts.includes(input.effort)) throw new HttpError(400, 'invalid_model_selection', 'Choose an available model and reasoning level.');
    if (input.tier !== null && !model.serviceTiers?.some(t => t.id === input.tier)) throw new HttpError(400, 'invalid_service_tier', 'This speed is unavailable for the selected model.');
    await this.epochCheck(epoch);
    // Partial update, not a server CAS. Omitted mode and permission fields survive.
    const changed = settings.model !== input.model || settings.effort !== input.effort;
    const selection = changed ? { model: input.model, effort: input.effort,
      ...(settings.collaborationMode ? { collaborationMode: { ...settings.collaborationMode, settings: { ...settings.collaborationMode.settings, model: input.model, reasoning_effort: input.effort } } } : {}) } : {};
    await this.rpc.sessionCommand('thread/settings/update', { threadId: id, serviceTier: input.tier, ...selection });
    try { await this.connectSession(id, epoch); const updated = this.settings.get(id); if (updated?.serviceTier === input.tier && updated.model === input.model && updated.effort === input.effort) return; } catch { /* applied but no reliable readback */ }
    throw new HttpError(504, 'command_outcome_unknown', 'The speed change could not be confirmed. Refresh before retrying.');
  }
  private async submission(id: string, input: MessageRequest, attachments: ResolvedAttachment[], forQueue = false) {
    const { settings, thread, turnId } = await this.session(id), catalog = await this.choices(); refuseSubagent(thread);
    const model = input.model ?? settings.model, choice = catalog.models.find(m => m.id === model);
    if (!choice) throw new HttpError(400, 'model_unavailable', 'Choose an available model.');
    const effort = input.effort ?? (choice.efforts.includes(settings.effort) ? settings.effort : choice.defaultEffort) ?? null;
    if (effort !== null && !choice.efforts.includes(effort) || effort === null && choice.efforts.length) throw new HttpError(400, 'effort_unavailable', 'Choose a supported reasoning level.');
    if (input.pluginIds.length && !catalog.pluginsAvailable) throw new HttpError(503, 'plugin_catalog_unavailable', 'Refresh plugins or remove the selected plugins.');
    const selected = input.pluginIds.map(id => { const value = catalog.plugins.find(p => p.id === id); if (!value) throw new HttpError(400, 'plugin_unavailable', 'A selected plugin is unavailable.'); return value; });
    const native: Native[] = [{ type: 'text', text: [...selected.map(p => `[@${p.label.replace(/[\[\]\\]/g, '')}](plugin://${p.id})`), input.text].filter(Boolean).join('\n'), text_elements: [] }, ...selected.map(p => ({ type: 'mention', name: p.label, path: `plugin://${p.id}` }))];
    for (const attachment of attachments) {
      if (/^image\/(png|jpeg|webp|gif)$/.test(attachment.mimeType)) native.push({ type: 'localImage', path: attachment.path });
      else native.push({ type: 'text', text: `Attached file: ${attachment.name}\n${attachment.path}`, text_elements: [] }, { type: 'mention', name: attachment.name, path: attachment.path });
    }
    const overrides = input.permission === undefined ? {} : permissionOverrides(input.permission, thread.cwd, settings, {}, await this.rpc.permissionRequirements().catch(() => undefined));
    if (!forQueue && turnId && Object.keys(overrides).length) throw new HttpError(409, 'permission_requires_idle', 'Queue this message to apply the selected permissions after the current turn.');
    const mode = settings.collaborationMode;
    const collaborationMode = input.mode !== undefined ? { mode: input.mode, settings: { model, reasoning_effort: effort, developer_instructions: null } } : mode ? { ...mode, settings: { ...mode.settings, model, reasoning_effort: effort } } : undefined;
    return { threadId: id, input: native, model, effort, ...overrides, clientUserMessageId: input.operationId, ...(collaborationMode ? { collaborationMode } : {}) };
  }
  async send(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch?: string, idleOnly = false): Promise<'send' | 'steer'> {
    const epoch = await this.prepare(id, expectedEpoch), params = await this.submission(id, input, attachments);
    await this.epochCheck(epoch); const { turnId, settings, thread } = await this.session(id);
    await this.epochCheck(epoch);
    if (idleOnly && turnId) throw new HttpError(409, 'queue_waiting', 'Waiting for the current turn to finish.');
    if (turnId && (params.model !== settings.model || params.effort !== settings.effort || input.mode !== undefined)) {
      await this.rpc.sessionCommand('thread/settings/update', { threadId: id, model: params.model, effort: params.effort, ...(params.collaborationMode ? { collaborationMode: params.collaborationMode } : {}) });
      await this.epochCheck(epoch);
    }
    const firstTitle = !turnId && thread.name === 'New chat' && thread.preview === '' ? input.text.trim().split(/\r?\n/)[0]?.slice(0, 160) : undefined;
    const result = turnId ? await this.rpc.sessionCommand('turn/steer', { threadId: id, expectedTurnId: turnId, input: params.input, clientUserMessageId: input.operationId }) : await this.rpc.sessionCommand('turn/start', params);
    if (turnId ? result.turnId !== turnId : typeof result.turn?.id !== 'string') throw new HttpError(504, 'command_outcome_unknown', 'The server did not confirm delivery. Check the session before retrying.');
    if (firstTitle) {
      try {
        const fresh = await this.metadata(id);
        await this.epochCheck(epoch);
        if (fresh.name === 'New chat') await this.rpc.setThreadName(id, firstTitle);
      } catch { /* A title failure must never turn acknowledged input into a retry. */ }
    }
    this.activityCache.delete(id); this.questionCache.delete(id); return turnId ? 'steer' : 'send';
  }
  async queueReady(id: string) { await this.start(); return serverPhase((await this.session(id)).thread) === 'idle'; }
  async sendQueued(id: string, input: MessageRequest, attachments: ResolvedAttachment[], epoch: string) { await this.send(id, input, attachments, epoch, true); }
  async stop(id: string, expectedEpoch?: string) { const epoch = await this.prepare(id, expectedEpoch), { turnId } = await this.session(id); if (!turnId) throw new HttpError(409, 'no_active_turn', 'There is no active turn to stop.'); await this.epochCheck(epoch); await this.rpc.sessionCommand('turn/interrupt', { threadId: id, turnId }); }
  async questions(id: string) {
    await this.start(); const { thread, turnId } = await this.session(id);
    if (!turnId) return projectQuestions(id, [], false, null, false);
    const source = await this.rpc.request('thread/items/list', { threadId: id, turnId, limit: 30, sortDirection: 'desc' });
    if (bytes(source) > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Question source exceeded its budget.');
    return projectQuestions(id, [{ id: turnId, status: 'inProgress', items: [...source.data].reverse().map((entry: Native) => entry.item ?? entry) }], !isSubagent(thread), null, Boolean(source.nextCursor));
  }
  async answer(id: string, input: AnswerRequest, beforeDispatch?: () => Promise<void>, expectedEpoch?: string) {
    const epoch = await this.epochCheck(expectedEpoch);
    const question = validateAnswer(await this.questions(id), input);
    await beforeDispatch?.();
    await this.send(id, { operationId: input.operationId, text: answerText(question, input.answer), model: null, effort: null, pluginIds: [], attachmentIds: [] }, [], epoch);
  }
  override async activity(id: string) { const thread = await this.metadata(id); this.status.update(thread); return super.activity(id); }
  private async nativeQueue(id: string) { await this.start(); const result = await this.rpc.request('thread/queue/list', { threadId: id, limit: 20 }); queueSource(result); return result; }
  async readSharedQueue(id: string) { const thread = await this.metadata(id); return projectSharedQueue(id, await this.nativeQueue(id), !isSubagent(thread), isSubagent(thread) ? 'Subagent chats are read-only.' : null, { cwd: thread.cwd, uploadsDirectory: this.uploadsDirectory }); }
  async enqueueShared(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch: string) {
    const epoch = await this.prepare(id, expectedEpoch), params = await this.submission(id, input, attachments, true), source = await this.nativeQueue(id);
    if (source.data.length >= 20 || source.nextCursor) throw new HttpError(409, 'queue_full', 'The queue is full.');
    if (!source.data.length && !source.nextCursor && await this.queueReady(id)) {
      try { return await this.send(id, input, attachments, epoch, true); }
      catch (error) { if (!(error instanceof HttpError && error.code === 'queue_waiting')) throw error; }
    }
    await this.epochCheck(epoch); const { input: nativeInput, clientUserMessageId, ...settings } = params;
    await this.rpc.sessionCommand('thread/settings/update', settings); await this.epochCheck(epoch);
    const result = await this.rpc.queueCommand('add', { threadId: id, input: nativeInput, clientUserMessageId });
    if (typeof result.queuedSubmission?.id !== 'string' || result.queuedSubmission.clientUserMessageId !== clientUserMessageId) throw new HttpError(504, 'command_outcome_unknown', 'Queue acceptance could not be confirmed.');
    return 'queue' as const;
  }
  async mutateShared(id: string, input: QueueMutation, expectedEpoch: string) {
    await this.prepare(id, expectedEpoch); const snapshot = await this.readSharedQueue(id);
    if (snapshot.revision !== input.expectedRevision) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh it.');
    const source = await this.nativeQueue(id), rows = queueSource(source), item = rows.find(row => row.id === input.itemId);
    if (projectSharedQueue(id, source, true, null).revision !== snapshot.revision) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh it.');
    if (!item) throw new HttpError(409, 'queue_item_unavailable', 'The queued message was already removed or consumed.');
    await this.epochCheck(expectedEpoch);
    if (input.action === 'remove') { const result = await this.rpc.queueCommand('delete', { threadId: id, queuedSubmissionId: item.id }); if (typeof result.deleted !== 'boolean') throw new HttpError(504, 'command_outcome_unknown', 'Queue removal was not confirmed.'); if (!result.deleted) throw new HttpError(409, 'queue_item_unavailable', 'The message was already consumed.'); }
    else if (input.action === 'edit' && snapshot.items.find(row => row.id === item.id)?.editable && editableQueueInput(item.input) && typeof input.text === 'string' && input.text.trim()) {
      const thread = await this.metadata(id);
      const result = await this.rpc.queueCommand('update', { threadId: id, queuedSubmissionId: item.id, input: editQueueInput(item.input, input.text, { cwd: thread.cwd, uploadsDirectory: this.uploadsDirectory }) });
      if (result.queuedSubmission?.id !== item.id) throw new HttpError(504, 'command_outcome_unknown', 'Queue editing was not confirmed.');
    }
    else if (input.action === 'move' && !source.nextCursor && Number.isInteger(input.index) && input.index! >= 0 && input.index! < rows.length) { const ids = rows.map(row => row.id); ids.splice(ids.indexOf(item.id), 1); ids.splice(input.index!, 0, item.id); await this.rpc.queueCommand('reorder', { threadId: id, queuedSubmissionIds: ids }); }
    else throw new HttpError(400, 'invalid_request', 'Unsupported queue action.');
  }
  async sendSharedNow(id: string, itemId: string, epoch: string, hooks: QueueClaimHooks) {
    await this.prepare(id, epoch); const item = queueSource(await this.nativeQueue(id)).find(row => row.id === itemId) as NativeQueueItem | undefined;
    if (!item) throw new HttpError(409, 'queue_item_unavailable', 'The queued message was already consumed.');
    await hooks.reserve(item); await this.epochCheck(epoch);
    const current = queueSource(await this.nativeQueue(id)).find(row => row.id === itemId);
    if (!current || revision(current) !== revision(item)) throw new HttpError(409, 'queue_conflict', 'The message changed before delivery. Refresh the queue.');
    const result = await this.rpc.queueCommand('delete', { threadId: id, queuedSubmissionId: itemId });
    if (result.deleted !== true) throw new HttpError(409, 'queue_item_unavailable', 'The queued message was already consumed.');
    await hooks.claimed(); await this.recoverShared(id, item, true, epoch);
  }
  async recoverShared(id: string, item: NativeQueueItem, immediate: boolean, epoch: string) {
    await this.prepare(id, epoch); const { turnId } = await this.session(id); await this.epochCheck(epoch);
    const params = { threadId: id, input: item.input, clientUserMessageId: item.recoveryClientId ?? item.clientUserMessageId };
    if (!immediate) { const result = await this.rpc.queueCommand('add', params); if (result.queuedSubmission?.clientUserMessageId !== params.clientUserMessageId) throw new HttpError(504, 'command_outcome_unknown', 'Recovery was not confirmed.'); }
    else if (turnId) { const result = await this.rpc.sessionCommand('turn/steer', { ...params, expectedTurnId: turnId }); if (result.turnId !== turnId) throw new HttpError(504, 'command_outcome_unknown', 'Delivery was not confirmed.'); }
    else { const result = await this.rpc.sessionCommand('turn/start', params); if (typeof result.turn?.id !== 'string') throw new HttpError(504, 'command_outcome_unknown', 'Delivery was not confirmed.'); }
  }
}
