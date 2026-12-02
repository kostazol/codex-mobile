import { projectContext, projectLimits } from './usage.js';
import type { SessionStatusPage } from '../../../contracts/types.js';
import { reconcileQueueDelivery } from './queue-reconciliation.js';
import { baseCapabilities, bytes, clip, HttpError, page, revision, type Adapter, type NativeQueueItem, type QueueClaimHooks } from '../domain.js';
import type { ActivitySnapshot, AnswerRequest, ComposerModel, ComposerPlugin, ComposerOptions, ComposerSpeedChange, MessageRequest, QuestionPage, QueueMutation, ResolvedAttachment, Message, SubagentPage, SubagentSummary, ThreadFilter, ThreadSummary, TimelinePage, Turn } from '../../../contracts/types.js';
import { MAX_ATTACHMENT_BYTES } from '../composer.js';
import { ReadRpc } from './rpc.js';
import { projectGoal, goalPage } from './goal.js';
import { observePermissions, permissionOverrides } from './permissions.js';
import { transcribeNative } from './dictation.js';
import type { ObservationStatus } from './session-status.js';
import { DesktopProjects } from './projects.js';
import { projectActivity, projectTurnFailure } from './activity.js';
import { participantEvents, projectParticipants, projectProgress } from './live-activity.js';
import { projectActivityDetail } from './activity-detail.js';
import { answerText, projectQuestions, validateAnswer } from './questions.js';
import { decodeSubagentCursor, isSubagent, projectSubagents, refuseSubagent } from './subagents.js';
import { decodeTimelineCursor, projectTimeline } from './timeline.js';
import { editableQueueInput, projectSharedQueue, queueSource } from './shared-queue.js';
import { projectMessage, sourceAttachments, type AttachmentContext, type HistoricalMediaSource } from './message-attachments.js';
type Native = Record<string, any>;
export function projectTurn(turn: Native, context: AttachmentContext = {}): Turn {
  const messages: Message[] = [];
  const items: Native[] = turn.items || [];
  const visible = items.filter(item => ['userMessage', 'agentMessage'].includes(item.type) || item.type === 'steeringUserMessage' && item.status === 'accepted');
  // Native UI identifies an accepted optimistic follow-up by its eventual server
  // user-message ID. Prefer that canonical item when both versions are supplied.
  const textItems = [...new Map(visible.map(item => {
    return [item.type === 'steeringUserMessage' && item.serverUserMessageId || item.id, item];
  })).values()];
  const request = textItems.find(item => item.type !== 'agentMessage');
  let selected = textItems;
  if (textItems.length > 4) {
    const latestUser = textItems.findLast(item => item.type !== 'agentMessage');
    const retained = new Set<Native>([request, latestUser].filter((item): item is Native => Boolean(item)));
    for (const item of [...textItems].reverse()) { if (retained.size >= 4) break; retained.add(item); }
    selected = textItems.filter(item => retained.has(item));
  }
  let truncated = items.length !== selected.length;
  for (const item of selected) {
    const projected = projectMessage(item, `${turn.id}-${messages.length}`, 2048, context);
    messages.push(projected); truncated ||= projected.truncated;
  }
  const activity = projectActivity(items, 2, turn.status, 1024, context);
  return { id: String(turn.id), status: String(turn.status), startedAt: typeof turn.startedAt === 'number' ? turn.startedAt * 1000 : null, messages, truncated, activity: activity.items, activityTruncated: activity.truncated };
}
export abstract class HistoryCodex<S extends ObservationStatus> implements Adapter {
  async reconcileShared(id: string, items: NativeQueueItem[], expectedEpoch: string) {
    const verify = async () => { if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The session source changed during delivery verification.'); };
    const adapter = this as Adapter;
    if (!adapter.readSharedQueue) return 'unknown' as const;
    return reconcileQueueDelivery(items, () => adapter.readSharedQueue!(id), async cursor => {
      const value = await this.rpc.request('thread/items/list', { threadId: id, limit: 50, sortDirection: 'desc', ...(cursor ? { cursor } : {}) });
      await verify();
      // A different client may reference the same managed file. Protect exact
      // observed paths before a full scan can establish identity absence.
      if (!Array.isArray(value.data) || value.data.length > 50 || bytes(value) > 32 * 1024 * 1024) throw Error('Incomplete history proof.');
      await this.retainSourceAttachments(value.data, expectedEpoch, { uploadsDirectory: this.uploadsDirectory });
      return value;
    }, verify);
  }
  protected uploadsDirectory?: string;
  configureUploads(directory: string) { this.uploadsDirectory = directory; }

  // Derived adapters choose command/queue support. The history layer only reads.
  readonly capabilities = { ...baseCapabilities, historyGroups: true, activeHistoryGroups: true, commands: true, attachments: true, composer: true, plugins: true, projects: true, activity: true, ownerModeInheritance: true, questions: true, activityDetails: true, subagents: true, liveActivity: true, dictation: true, timeline: true, sharedQueue: false, sessionStatus: true, historicalAttachments: true };
  readonly rpc: ReadRpc;
  protected ready?: Promise<void>;
  protected epoch?: string;
  private usageAccountId?: string;
  readonly projectSource: DesktopProjects;
  protected activityCache = new Map<string, { expires: number; value: ActivitySnapshot }>();
  protected questionCache = new Map<string, { expires: number; value: QuestionPage }>();
  protected questionReads = new Map<string, Promise<QuestionPage>>();
  protected subagentCache = new Map<string, { expires: number; value: SubagentPage }>();
  protected timelineCache = new Map<string, { expires: number; value: TimelinePage }>();
  protected timelineAgents = new Map<string, { expires: number; value: SubagentSummary | null }>();
  protected catalog?: { expires: number; pluginExpires: number; models: ComposerModel[]; plugins: ComposerPlugin[]; pluginsAvailable: boolean; pluginsUnavailableReason: string | null };
  protected catalogRead?: Promise<NonNullable<HistoryCodex<S>['catalog']>>;
  protected attachmentObserver?: (epoch: string, paths: string[]) => Promise<void>;
  protected attachmentContexts = new Map<string, { expires: number; value: AttachmentContext }>();
  setAttachmentObserver(observer: (epoch: string, paths: string[]) => Promise<void>) { this.attachmentObserver = observer; }
  protected async retainSourceAttachments(items: Native[], epoch = this.epoch, context: AttachmentContext = {}) {
    if (!epoch || epoch !== this.epoch || !this.attachmentObserver) return;
    const paths = [...new Set(items.flatMap(entry => sourceAttachments(entry.item || entry, context)).filter(value => value.source.type === 'file').map(value => value.source.value))];
    for (let offset = 0; offset < paths.length; offset += 256) await this.attachmentObserver(epoch, paths.slice(offset, offset + 256));
  }
  protected async attachmentContext(id: string, items: Native[]): Promise<AttachmentContext> {
    if (!items.some(entry => { const item = entry.item || entry; return item.type === 'agentMessage' && typeof item.text === 'string' && item.text.includes('](') || (item.content || item.input || []).some((part: Native) => part.type === 'text' && typeof part.text === 'string' && part.text.includes('# Files mentioned by the user:') && part.text.includes('.codex-attachments')); })) return { uploadsDirectory: this.uploadsDirectory };
    const previous = this.attachmentContexts.get(id); if (previous && previous.expires > Date.now()) return previous.value;
    const epoch = this.epoch, native = await this.metadata(id).catch(() => null), value = { uploadsDirectory: this.uploadsDirectory, ...(typeof native?.cwd === 'string' ? { cwd: native.cwd } : {}) };
    if (epoch === this.epoch) { if (this.attachmentContexts.size >= 32) this.attachmentContexts.delete(this.attachmentContexts.keys().next().value!); this.attachmentContexts.set(id, { expires: Date.now() + 30000, value }); }
    return value;
  }
  get metrics() { return { ...this.rpc.metrics, ipcBytes: this.status.bytesReceived, ipcProjectionPeakBytes: this.status.projectionPeakBytes }; }
  protected async start() {
    const ready = this.ready ??= this.rpc.start();
    try { await ready; } catch (error) { if (this.ready === ready) this.ready = undefined; throw error; }
    // IPC may close independently while the session proxy is still healthy.
    await this.status.connect();
  }
  private sourceError: string | null = null;
  sourceHealth() { return { phase: this.rpc.phase, error: this.sourceError }; }
  async identity() {
    try { const epoch = await this.readIdentity(); this.sourceError = null; return epoch; }
    catch (error) { this.sourceError = error instanceof HttpError ? error.code : 'source_unavailable'; throw error; }
  }
  private async readIdentity() {
    await this.start(); await this.rpc.synchronizeAccount(); const result = await this.rpc.request('account/read', { refreshToken: false });
    if (!result.account) throw new HttpError(503, 'codex_account_missing', 'Sign in to Codex on the PC before starting observation.');
    if (typeof result.account.id !== 'string' && typeof result.account.email !== 'string') throw new HttpError(503, 'codex_identity_unavailable', 'This account mode has no audited stable identity; observation is disabled.');
    const accountId = result.workspaceRouting?.chatgptAccountId ?? result.account.id;
    const epoch = revision({ type: result.account.type, id: accountId, email: result.account.email });
    if (this.epoch && this.epoch !== epoch) { this.catalog = undefined; this.catalogRead = undefined; this.attachmentContexts.clear(); this.projectSource.clear(); this.activityCache.clear(); this.questionCache.clear(); this.questionReads.clear(); this.subagentCache.clear(); this.timelineCache.clear(); this.timelineAgents.clear(); for (const thread of this.status.observed()) this.status.unwatch(thread.id); }
    this.usageAccountId = typeof accountId === 'string' ? accountId : undefined;
    this.epoch = epoch;
    return epoch;
  }
  async transcribe(audio: Buffer, language: string | undefined, signal: AbortSignal, expectedEpoch: string) {
    const verify = async () => {
      signal.throwIfAborted();
      if (await this.identity() !== expectedEpoch) throw new HttpError(409, 'source_changed', 'The Codex account changed. Refresh and try again.', true);
      signal.throwIfAborted();
    };
    await verify();
    return transcribeNative(audio, language, signal, () => this.rpc.dictationAuth(), verify);
  }
  async list(cursor?: string, filter?: ThreadFilter) {
    await this.start();
    const epoch = this.epoch;
    if (filter?.projectId || filter?.projectless) {
      const result = await this.projectSource.filtered(filter, cursor, this.status.observed());
      if (epoch === this.epoch) result.recent.forEach(t => this.status.track(t));
      return result;
    }
    let nativeCursor: string | undefined, excluded: string[];
    const priority = this.status.observed().filter(t => ['running', 'waiting'].includes(t.phase) || t.queued).sort((a, b) => b.updatedAt - a.updatedAt);
    if (cursor) {
      try { const value = JSON.parse(Buffer.from(cursor, 'base64url').toString()); if (typeof value.cursor !== 'string' || !Array.isArray(value.excluded) || value.excluded.length > 32 || value.excluded.some((x: unknown) => typeof x !== 'string')) throw new Error(); nativeCursor = value.cursor; excluded = value.excluded; }
      catch { throw new HttpError(400, 'invalid_cursor', 'Invalid recent-list cursor.'); }
    } else excluded = priority.map(t => t.id);
    const result = await this.rpc.request('thread/list', { limit: 10, sortKey: 'updated_at', sortDirection: 'desc', useStateDbOnly: true, archived: false, excludedThreadIds: excluded, ...(nativeCursor ? { cursor: nativeCursor } : {}) });
    const live = new Map(this.status.observed().map(t => [t.id, t]));
    let recent: ThreadSummary[] = result.data.map((t: Native) => ({ id: t.id, title: clip(t.name || t.preview || 'Untitled chat', 160).text, updatedAt: t.updatedAt * 1000, phase: live.get(t.id)?.phase || 'unknown', queued: live.get(t.id)?.queued || false, project: null }));
    // A failed project catalog must not hide otherwise readable recent chats.
    recent = await this.projectSource.decorate(recent, result.data).catch(() => recent);
    const decoratedPriority = await this.projectSource.decorate(priority).catch(() => priority);
    // Status acquisition does not block the lightweight list response.
    setImmediate(() => { if (epoch === this.epoch) recent.forEach(t => this.status.track(t)); });
    return { recent, priority: decoratedPriority, nextCursor: result.nextCursor ? Buffer.from(JSON.stringify({ cursor: result.nextCursor, excluded })).toString('base64url') : null };
  }
  async projects(cursor?: string, query?: string) { await this.start(); return this.projectSource.projects(cursor, query); }
  async subagents(id: string, cursor?: string): Promise<SubagentPage> {
    await this.start();
    const nativeCursor = decodeSubagentCursor(id, cursor), key = JSON.stringify([id, cursor || '']);
    const cached = this.subagentCache.get(key);
    if (cached && cached.expires > Date.now()) {
      const live = new Map(this.status.observed().map(thread => [thread.id, thread.phase]));
      const { revision: _revision, observedAt: _time, ...data } = cached.value;
      const result = { ...data, agents: data.agents.map(agent => ({ ...agent, phase: live.get(agent.id) || agent.phase })) };
      return { ...result, revision: revision(result), observedAt: cached.value.observedAt };
    }
    const epoch = this.epoch;
    const parent = await this.metadata(id);
    const source = await this.rpc.request('thread/list', { parentThreadId: id, sourceKinds: ['subAgentThreadSpawn'], limit: 20, sortKey: 'updated_at', sortDirection: 'desc', useStateDbOnly: true, archived: false, ...(nativeCursor ? { cursor: nativeCursor } : {}) });
    const value = projectSubagents(id, parent, source, this.status.observed());
    if (epoch === this.epoch) {
      if (this.subagentCache.size >= 32) this.subagentCache.delete(this.subagentCache.keys().next().value!);
      this.subagentCache.set(key, { value, expires: Date.now() + 5000 });
    }
    return value;
  }
  protected async metadata(id: string): Promise<Native> {
    await this.start(); const result = await this.rpc.request('thread/read', { threadId: id, includeTurns: false });
    if (result.thread?.id !== id || bytes(result.thread) > 1048576) throw new HttpError(502, 'subagent_source_invalid', 'Codex supplied unavailable or oversized thread metadata.');
    return result.thread;
  }
  async sessionStatus(id: string): Promise<SessionStatusPage> {
    const epoch = this.epoch, thread = await this.metadata(id);
    const summary = this.status.observed().find(row => row.id === id) ?? { id, title: String(thread.name || 'Chat').slice(0, 160), updatedAt: 0, phase: 'unknown' as const, queued: false, project: null };
    const [usage, rate] = await Promise.allSettled([this.status.tokenUsage?.(summary) ?? Promise.resolve(null), this.rpc.request('account/rateLimits/read', { excludeResetCreditDetails: true })]);
    if (epoch !== this.epoch) throw new HttpError(409, 'source_changed', 'The Codex account changed. Refresh the status.', true);
    const validRate = rate.status === 'fulfilled' && rate.value != null && typeof rate.value === 'object' && bytes(rate.value) <= 131072 && (!rate.value.accountId || !this.usageAccountId || rate.value.accountId === this.usageAccountId);
    const limits = validRate ? projectLimits((rate as PromiseFulfilledResult<any>).value) : { limits: [], limitsUnavailableReason: 'Usage limits could not be read from the current Codex account. Retry.', truncated: false };
    return { schemaVersion: 1, threadId: id, context: projectContext(usage.status === 'fulfilled' ? usage.value : null), ...limits, observedAt: Date.now() };
  }
  protected async writable(id: string) { const thread = await this.metadata(id); refuseSubagent(thread); return thread; }
  async goal(id: string) { await this.start(); return goalPage(id, await this.rpc.request('thread/goal/get', { threadId: id }), 'Goal controls are unavailable on this session connection.'); }
  async history(id: string, cursor?: string, options?: { summaryOnly?: boolean }) {
    await this.start();
    const epoch = this.epoch;
    const result = await this.rpc.request('thread/turns/list', { threadId: id, limit: 10, sortDirection: 'desc', itemsView: 'summary', ...(cursor ? { cursor } : {}) });
    const turns: Native[] = result.data.slice(0, 10).map((turn: Native) => ({ ...turn }));
    let supplementalIncomplete = false;
    if (!options?.summaryOnly && !cursor && turns[0]) {
      try {
        // The display summary omits inline user follow-ups. Expand only the
        // newest turn's tail, keeping the ten-turn page and four-message limits.
        const tail = await this.rpc.request('thread/items/list', { threadId: id, turnId: turns[0].id, limit: 20, sortDirection: 'desc' });
        if (bytes(tail) > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Latest turn exceeded its source budget.');
        const items = [...tail.data].reverse().map((entry: Native) => entry.item || entry);
        const present = new Set(items.map((item: Native) => item.id));
        turns[0].items = [...(turns[0].items || []).filter((item: Native) => !present.has(item.id)), ...items];
        supplementalIncomplete = Boolean(tail.nextCursor);
      } catch { supplementalIncomplete = true; } // Keep readable summary history.
    }
    const items = turns.flatMap(turn => turn.items || []), mediaContext = await this.attachmentContext(id, items);
    await this.retainSourceAttachments(items, epoch, mediaContext);
    const projected = turns.map(turn => projectTurn(turn, mediaContext));
    if (supplementalIncomplete && projected[0]) { projected[0].truncated = true; projected[0].activityTruncated = true; }
    return page(id, projected.reverse(), result.nextCursor || null);
  }
  observed() { return this.status.observed(); }
  async activity(id: string): Promise<ActivitySnapshot> {
    await this.start(); const cached = this.activityCache.get(id);
    if (cached && cached.expires > Date.now()) return cached.value;
    const epoch = this.epoch;
    const [latest, goal] = await Promise.all([
      this.rpc.request('thread/turns/list', { threadId: id, limit: 1, sortDirection: 'desc', itemsView: 'summary' }),
      this.rpc.request('thread/goal/get', { threadId: id }).then(source => projectGoal(id, source), () => ({ goalKnown: false, goal: null })),
    ]);
    const turn = latest.data?.[0];
    const source = turn ? await this.rpc.request('thread/items/list', { threadId: id, turnId: turn.id, limit: 20, sortDirection: 'desc' }) : { data: [] };
    if (bytes(latest) + bytes(source) > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Activity exceeded its source budget.');
    const phase = this.status.observed().find(t => t.id === id)?.phase || 'unknown';
    const rows: Native[] = [...source.data].reverse();
    const projected = projectActivity(rows, 20, phase === 'running' || phase === 'waiting' ? 'inProgress' : turn?.status);
    let participants = projectParticipants(rows, [], id);
    if (participantEvents(rows).events.size) {
      try {
        const children = await this.subagents(id);
        participants = projectParticipants(rows, children.agents, id);
        participants.participantsTruncated ||= children.truncated;
      } catch { participants.participantsTruncated = true; }
    }
    participants.participantsTruncated ||= Boolean(source.nextCursor);
    const failure = projectTurnFailure(turn);
    if (failure?.kind === 'capacity' && phase !== 'running' && (this as Adapter).prepareTurnRetry) failure.canRetry = true;
    const data = { schemaVersion: 1 as const, threadId: id, turnId: turn?.id || null, phase, ...(failure ? { failure } : {}), items: projected.items, truncated: projected.truncated || Boolean(source.nextCursor), progress: projectProgress(rows), ...participants, ...goal };
    // Preserve the small live footer even when escaping expands tool previews.
    // Reserve space for revision/timestamp before the final HTTP budget check.
    while (bytes(data) > 64000 && data.items.length) { data.items.shift(); data.truncated = true; }
    while (bytes(data) > 64000 && data.participants.length) { data.participants.shift(); data.participantsTruncated = true; }
    const value = { ...data, revision: revision(data), observedAt: Date.now() };
    if (epoch === this.epoch) {
      if (this.activityCache.size >= 32) this.activityCache.delete(this.activityCache.keys().next().value!);
      this.activityCache.set(id, { value, expires: Date.now() + 2000 });
    }
    return value;
  }
  async activityDetail(id: string, turnId: string, itemId: string) {
    await this.start();
    const source = await this.rpc.request('thread/items/read', { threadId: id, turnId, itemIds: [itemId] });
    if (!Array.isArray(source.data) || source.data.length > 1 || bytes(source) > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Activity detail exceeded its source budget.');
    const entry = source.data[0];
    if (entry && (entry.turnId !== turnId || entry.item?.id !== itemId)) throw new HttpError(502, 'timeline_source_invalid', 'Codex supplied detail from another source item or turn.');
    return projectActivityDetail(id, turnId, itemId, entry);
  }
  async historicalAttachment(id: string, turnId: string, itemId: string, attachmentId: string): Promise<HistoricalMediaSource> {
    await this.start();
    const epoch = this.epoch;
    const source = await this.rpc.request('thread/items/read', { threadId: id, turnId, itemIds: [itemId] });
    if (!Array.isArray(source.data) || source.data.length > 1 || bytes(source) > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Attachment source exceeded its read budget.');
    const entry = source.data[0];
    if (!entry || entry.turnId !== turnId || entry.item?.id !== itemId) throw new HttpError(404, 'attachment_unavailable', 'The source attachment is no longer available.');
    const metadata = await this.metadata(id);
    const context = { uploadsDirectory: this.uploadsDirectory, ...(typeof metadata.cwd === 'string' ? { cwd: metadata.cwd } : {}) };
    const attachment = sourceAttachments(entry.item, context).slice(0, 8).find(value => value.descriptor.id === attachmentId);
    if (!attachment) throw new HttpError(404, 'attachment_unavailable', 'The source attachment is no longer available.');
    await this.retainSourceAttachments([entry], epoch, context);
    return { attachment, ...(typeof metadata?.cwd === 'string' ? { cwd: metadata.cwd } : {}) };
  }
  async events(id: string, turnId: string, cursor?: string): Promise<TimelinePage> {
    await this.start();
    const nativeCursor = decodeTimelineCursor(id, turnId, cursor), key = JSON.stringify([id, turnId, cursor || '']);
    const cached = this.timelineCache.get(key); if (cached && cached.expires > Date.now()) return cached.value;
    const epoch = this.epoch;
    const source = await this.rpc.request('thread/items/list', { threadId: id, turnId, limit: 30, sortDirection: 'desc', ...(nativeCursor ? { cursor: nativeCursor } : {}) });
    if (!Array.isArray(source.data) || source.data.length > 30 || bytes(source) > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Turn events exceeded their source budget.');
    const rows = [...source.data].reverse(), agents: SubagentSummary[] = [];
    let metadataBytes = 0;
    // Resolve only source-linked child metadata. The recent child list may omit
    // an old participant; no child history, resume, status follow or owner read.
    for (const childId of [...participantEvents(rows).events.keys()].slice(0, 20)) {
      if (!/^[a-zA-Z0-9_-]{1,128}$/.test(childId) || childId === id) continue;
      const agentKey = JSON.stringify([id, childId]), cachedAgent = this.timelineAgents.get(agentKey);
      if (cachedAgent && cachedAgent.expires > Date.now()) { if (cachedAgent.value) agents.push(cachedAgent.value); continue; }
      let value: SubagentSummary | null = null;
      try {
        const metadata = await this.metadata(childId); metadataBytes += bytes(metadata);
        if (metadataBytes > 1048576) break;
        value = projectSubagents(id, { id }, { data: [metadata] }, this.status.observed()).agents[0] || null;
        if (value) agents.push(value);
      } catch { /* Preserve the event with its published label and no child link. */ }
      if (epoch === this.epoch) {
        if (this.timelineAgents.size >= 64) this.timelineAgents.delete(this.timelineAgents.keys().next().value!);
        this.timelineAgents.set(agentKey, { value, expires: Date.now() + (value ? 30000 : 5000) });
      }
    }
    const mediaContext = await this.attachmentContext(id, rows);
    await this.retainSourceAttachments(rows, epoch, mediaContext);
    const value = projectTimeline(id, turnId, rows, source.nextCursor, agents, mediaContext);
    if (epoch === this.epoch) {
      if (this.timelineCache.size >= 32) this.timelineCache.delete(this.timelineCache.keys().next().value!);
      this.timelineCache.set(key, { value, expires: Date.now() + 2000 });
    }
    return value;
  }
  protected async choices() {
    await this.start();
    const cached = this.catalog, now = Date.now();
    if (cached && cached.expires > now && cached.pluginExpires > now) return cached;
    if (this.catalogRead) return this.catalogRead;
    const epoch = this.epoch, modelsCurrent = cached && cached.expires > now, pluginsCurrent = cached && cached.pluginExpires > now;
    const task = (async () => {
      const [models, plugins] = await Promise.all([
        modelsCurrent ? Promise.resolve(cached.models) : this.rpc.request('model/list', { limit: 100, includeHidden: false }).then((source): ComposerModel[] =>
          (source.data || []).filter((m: Native) => !m.hidden && typeof m.model === 'string').slice(0, 100).map((m: Native): ComposerModel => ({ id: m.model, label: clip(m.displayName || m.model, 120).text, description: clip(m.description || '', 300).text, efforts: (m.supportedReasoningEfforts || []).map((e: Native) => String(e.reasoningEffort)), defaultEffort: String(m.defaultReasoningEffort || 'medium'),
            ...(Array.isArray(m.serviceTiers) ? { serviceTiers: [...new Map(m.serviceTiers.filter((t: Native) => typeof t?.id === 'string' && t.id.length > 0 && t.id.length <= 200).slice(0, 16).map((t: Native) => [t.id, { id: t.id, label: clip(typeof t.name === 'string' ? t.name : t.id, 120).text, description: clip(typeof t.description === 'string' ? t.description : '', 300).text }])).values()] } : {}),
          }))),
        pluginsCurrent ? Promise.resolve({ values: cached.plugins, available: cached.pluginsAvailable }) : this.rpc.request('plugin/installed', {}).then(source => {
          if (!source || !Array.isArray(source.marketplaces) || source.marketplaces.some((market: Native) => !market || !Array.isArray(market.plugins))) throw new Error('Invalid plugin catalog');
          if (source.marketplaceLoadErrors !== undefined && (!Array.isArray(source.marketplaceLoadErrors) || source.marketplaceLoadErrors.length)) throw new Error('Incomplete plugin catalog');
          const values: ComposerPlugin[] = source.marketplaces.flatMap((m: Native) => m.plugins).filter((p: Native) => p && p.installed && p.enabled && p.availability !== 'DISABLED_BY_ADMIN' && !p.disabledReason && typeof p.id === 'string').slice(0, 100).map((p: Native): ComposerPlugin => ({ id: p.id, label: clip(p.interface?.displayName || p.name || p.id, 120).text, description: clip(p.interface?.shortDescription || '', 300).text }));
          return { values: [...new Map(values.map(p => [p.id, p])).values()], available: true };
        }).catch(() => ({ values: [] as ComposerPlugin[], available: false })),
      ]);
      const projected = { models, plugins: plugins.values, pluginsAvailable: plugins.available,
        pluginsUnavailableReason: plugins.available ? null : 'Plugins could not be loaded. Retry, or remove selected plugins before sending.',
        expires: modelsCurrent ? cached.expires : Date.now() + 60000,
        pluginExpires: pluginsCurrent ? cached.pluginExpires : Date.now() + (plugins.available ? 60000 : 5000),
      };
      if (epoch === this.epoch) this.catalog = projected;
      return projected;
    })();
    this.catalogRead = task;
    try { return await task; } finally { if (this.catalogRead === task) this.catalogRead = undefined; }
  }
  unwatch(id: string) { this.status.unwatch(id); }
  async close() { this.status.close(); this.rpc.close(); }
 constructor(executable: string, readonly status: S, projectStateFile?: string, sharedUrl?: string, transport: 'stdio' | 'proxy' = 'stdio') {
   this.rpc = new ReadRpc(executable, sharedUrl, transport);
   this.rpc.onDisconnected = () => { this.ready = undefined; this.catalog = undefined; this.catalogRead = undefined; this.projectSource.clear(); this.attachmentContexts.clear(); this.activityCache.clear(); this.questionCache.clear(); this.questionReads.clear(); this.subagentCache.clear(); this.timelineCache.clear(); this.timelineAgents.clear(); };
   this.projectSource = new DesktopProjects((method, params) => this.rpc.request(method, params), projectStateFile);
 }
}
