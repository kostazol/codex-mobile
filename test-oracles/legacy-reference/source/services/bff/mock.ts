import { baseCapabilities, clip, HttpError, page, revision, type Adapter, type BranchHooks } from './domain.js';
import type { BranchRequest, CreateThreadRequest, RenameThreadRequest, TimelinePage, SessionStatusPage } from '../../contracts/types.js';
import type { ActivityItem, ActivitySnapshot, AnswerRequest, ComposerOptions, MessageRequest, ProjectPage, QueueItem, QueueMutation, QueuePage, ResolvedAttachment, SubagentPage, SubagentSummary, ThreadFilter, ThreadSummary, Turn } from '../../contracts/types.js';
import { MAX_ATTACHMENT_BYTES } from './composer.js';
import { answerText, projectQuestions, validateAnswer } from './codex/questions.js';
import { confirmationPrefix, pendingConfirmation } from './codex/pending-inputs.js';
import { projectActivityDetail } from './codex/activity-detail.js';
import { decodeTimelineCursor, projectTimeline } from './codex/timeline.js';
import { projectMessage, sourceAttachments, type HistoricalMediaSource } from './codex/message-attachments.js';

// Genuine 32x24 blue/gold checkerboard; visible in native preview evidence.
const historyPng = 'iVBORw0KGgoAAAANSUhEUgAAACAAAAAYCAIAAAAUMWhjAAAANElEQVR4nGNQnvgaK/q1yQgrIlU9w6gFoxYMAQuoZRAu9aMWjFowFCygeUYbtWDUgsFvAQB97jvMlnfRBwAAAABJRU5ErkJggg==';
const historyFile = 'C:\\Synthetic\\mobile-history.txt';
const viewedImage = { id: 'chat-05-viewed-image', type: 'imageView', path: 'C:/Synthetic/workspace/screenshot.png' };
const missingViewedImage = { id: 'chat-05-missing-image', type: 'imageView', path: 'C:/Synthetic/workspace/missing-view.png' };
const historyAttachmentItem = { id: 'chat-04:attachments:user', type: 'userMessage', content: [
  { type: 'text', text: 'Please inspect these attachments.' },
  { type: 'image', url: 'data:image/png;base64,' + historyPng },
  { type: 'text', text: `Attached file: mobile-history.txt\n${historyFile}` },
  { type: 'mention', name: 'mobile-history.txt', path: historyFile },
  { type: 'localImage', path: 'C:\\Synthetic\\missing-history.png' },
  { type: 'image', url: 'https://synthetic.invalid/unavailable.png' },
] };
const historyAttachmentOnly = { id: 'chat-04:attachments:only', type: 'userMessage', content: [{ type: 'image', url: 'data:image/png;base64,' + historyPng }] };
const historyQuestion = { type: 'agentMessage', id: 'chat-01-question', text: '', questions: [{ title: 'Which verification should run next?', options: ['Smoke test', 'Full tests', 'Review only'] }] };

/** Synthetic, deterministic account. Never reads the filesystem or Codex home. */
export class MockCodex implements Adapter {
  private branches = new Map<string, Turn[]>();
  private branchSources = new Map<string, string>();
  async branchThread(id: string, input: BranchRequest, epoch: string, hooks: BranchHooks, known?: ThreadSummary) {
    if (epoch !== this.epoch) throw new HttpError(409, 'source_changed', 'The source changed.');
    if (known) return this.thread(known.id);
    this.writable(id); const source = this.thread(id), turns: Turn[] = []; let cursor: string | undefined;
    do { const value = await this.history(id, cursor); turns.unshift(...value.turns); cursor = value.nextCursor ?? undefined; } while (cursor);
    const index = turns.findIndex(turn => turn.id === input.turnId);
    if (index < 0 || turns[index]!.status === 'inProgress' || !turns[index]!.messages.some(message => message.id === input.messageId && message.role === 'assistant')) throw new HttpError(409, 'branch_boundary_unavailable', 'Choose a completed assistant response.');
    await hooks.dispatch();
    const thread = { ...source, id: `chat-branch-${this.branches.size + 1}`, phase: 'idle' as const, queued: false, updatedAt: Date.now() };
    this.branches.set(thread.id, structuredClone(turns.slice(0, index + 1))); this.branchSources.set(thread.id, id); this.createdThreads.add(thread.id); this.threads.unshift(thread);
    await hooks.created(thread); return thread;
  }
  async threadName(id: string) { return this.thread(id).title; }
  async renameThread(id: string, input: RenameThreadRequest, epoch: string, beforeDispatch: () => Promise<void>) {
    const thread = this.thread(id);
    await beforeDispatch();
    if (epoch !== this.epoch) throw new HttpError(409, 'source_changed', 'The source changed.');
    thread.title = input.name;
  }
  readonly createdThreads = new Set<string>();
  async createThread(input: CreateThreadRequest, expectedEpoch: string, beforeDispatch: () => Promise<void>) {
    if (expectedEpoch !== this.epoch) throw new HttpError(409, 'source_changed', 'The source changed.');
    const project = (await this.projects()).projects.find(project => project.id === input.projectId);
    if (!project) throw new HttpError(404, 'project_unavailable', 'This project is unavailable.');
    if (input.fromThreadId && this.thread(input.fromThreadId).projectId !== project.id) throw new HttpError(409, 'project_changed', 'The chat project changed.');
    await beforeDispatch();
    const thread: ThreadSummary = { id: `chat-created-${this.createdThreads.size + 1}`, title: 'New chat', project: project.name, projectId: project.id, phase: 'idle', updatedAt: Date.now(), queued: false };
    this.createdThreads.add(thread.id); this.threads.unshift(thread); return thread;
  }
  readonly capabilities = { ...baseCapabilities, renameThreads: true, createThreads: true, messageBranching: true, activityCoverage: 'complete' as const, commands: true, attachments: true, composer: true, plugins: true, projects: true, activity: true, ownerModeInheritance: true, questions: true, activityDetails: true, subagents: true, liveActivity: true, dictation: true, timeline: true, sharedQueue: true, historicalAttachments: true, sessionStatus: true };
  constructor(sharedQueue = true, private readonly historyGroups = false, private readonly confirmationFixture = false) {
    this.capabilities.sharedQueue = sharedQueue; Object.assign(this.capabilities, { historyGroups, activeHistoryGroups: historyGroups });
    if (historyGroups) this.threads.find(thread => thread.id === 'chat-07')!.phase = 'running';
  }
  protected sharedRows = new Map<string, QueueItem[]>();
  readonly metrics = { rpcBytes: 0, ipcBytes: 0, reads: 0, rpcMs: 0 };
  historyCalls: { id: string; cursor?: string }[] = [];
  listCalls = 0;
  delayMs = 0;
  failHistory = false;
  epoch = 'mock-account-v1';
  readonly sent: { id: string; input: MessageRequest; attachments: ResolvedAttachment[] }[] = [];
  readonly stopped: string[] = [];
  private extra = new Map<string, Turn[]>();
  private extraUserItems = new Map<string, Record<string, any>>();
  private questionAnswers = new Map<string, string>();
  readonly childThreads: SubagentSummary[] = [
    { id: 'agent-design', parentThreadId: 'chat-01', title: 'Design review', agentPath: '/root/design', nickname: 'Designer', role: 'Design', phase: 'running', updatedAt: 1790000001000, readOnly: true },
    { id: 'agent-tests', parentThreadId: 'chat-01', title: 'Test verification', agentPath: '/root/tests', nickname: 'Tester', role: 'Testing', phase: 'idle', updatedAt: 1790000000900, readOnly: true },
    { id: 'agent-docs', parentThreadId: 'chat-01', title: 'Documentation', agentPath: '/root/docs', nickname: null, role: null, phase: 'unknown', updatedAt: 1790000000800, readOnly: true },
    { id: 'agent-design-review', parentThreadId: 'agent-design', title: 'Nested design review', agentPath: '/root/design/review', nickname: 'Reviewer', role: null, phase: 'idle', updatedAt: 1790000000700, readOnly: true },
  ];
  readonly threads: ThreadSummary[] = Array.from({ length: 25 }, (_, i) => ({
    id: `chat-${String(i + 1).padStart(2, '0')}`, title: i === 0 ? 'Build the mobile companion' : i === 1 ? 'Review needs attention' : `Example chat ${i + 1}`,
    updatedAt: 1_790_000_000_000 - i * 60000, phase: i === 0 ? 'running' : i === 1 ? 'waiting' : 'idle', queued: false,
    projectId: i === 24 ? null : i === 1 || i >= 18 ? 'project-beta' : 'project-alpha',
    project: i === 24 ? null : i === 1 || i >= 18 ? 'Project Beta' : 'Project Alpha',
  }));
  async identity() { return this.epoch; }
  async transcribe(_audio: Buffer, _language: string | undefined, signal: AbortSignal, _expectedEpoch: string) { signal.throwIfAborted(); return 'Synthetic dictated text.'; }
  private thread(id: string): ThreadSummary {
    const thread = this.threads.find(t => t.id === id); if (thread) return thread;
    const child = this.childThreads.find(t => t.id === id); if (child) return { ...child, project: null, queued: false };
    throw new HttpError(404, 'thread_unavailable', 'This chat is unavailable.');
  }
  private writable(id: string) { this.thread(id); if (this.childThreads.some(t => t.id === id)) throw new HttpError(409, 'subagent_read_only', 'Subagent chats are read-only in Mobile. Send instructions in their parent chat.'); }
  async subagents(id: string, cursor?: string): Promise<SubagentPage> {
    this.thread(id); if (cursor) throw new HttpError(400, 'invalid_cursor', 'Invalid subagent cursor.');
    const data = { schemaVersion: 1 as const, threadId: id, parentThreadId: this.childThreads.find(t => t.id === id)?.parentThreadId ?? null, agents: this.childThreads.filter(t => t.parentThreadId === id), nextCursor: null, truncated: false };
    return { ...data, revision: revision(data), observedAt: Date.now() };
  }
  async questions(id: string) {
    this.thread(id); const child = this.childThreads.some(t => t.id === id);
    if (this.confirmationFixture && id === 'chat-03') {
      const q = pendingConfirmation(id, this.epoch, 'mock-owner', { id: 37, method: 'mcpServer/elicitation/request', params: { threadId: id, turnId: 'chat-03-turn-35', mode: 'form', serverName: 'node_repl', message: 'Allow access to Example Browser?', requestedSchema: { type: 'object', properties: {} }, _meta: { codex_approval_kind: 'mcp_tool_call', connector_name: 'Computer use', tool_params_display: [{ name: 'app', display_name: 'App', value: 'Example Browser' }] } } })!;
      const data = { schemaVersion: 1 as const, threadId: id, questions: this.questionAnswers.has(q.id) ? [] : [q], canAnswer: true, truncated: false, unavailableReason: null };
      return { ...data, revision: revision(data), observedAt: Date.now() };
    }
    const page = projectQuestions(id, id === 'chat-01' ? [{ id: 'chat-01-turn-35', status: this.thread(id).phase === 'running' ? 'inProgress' : 'completed', items: [{ type: 'agentMessage', id: 'chat-01-question', questions: [{ title: 'Which verification should run next?', options: ['Smoke test', 'Full tests', 'Review only'] }] }] }] : [], !child, child ? 'Subagent chats are read-only in Mobile.' : null);
    page.questions.forEach(question => { question.answer = this.questionAnswers.get(question.id) ?? null; });
    page.revision = revision({ questions: page.questions, canAnswer: page.canAnswer }); return page;
  }
  async answer(id: string, input: AnswerRequest, beforeDispatch?: () => Promise<void>) {
    this.writable(id);
    const question = validateAnswer(await this.questions(id), input);
    if (this.confirmationFixture && input.questionId.startsWith(confirmationPrefix)) {
      if (!question.options.includes(input.answer)) throw new HttpError(400, 'invalid_answer', 'Choose an offered confirmation action.');
      await beforeDispatch?.(); this.questionAnswers.set(question.id, input.answer); return;
    }
    await this.send(id, { operationId: input.operationId, text: answerText(question, input.answer), model: null, effort: null, pluginIds: [], attachmentIds: [] }, []);
    this.questionAnswers.set(question.id, input.answer);
  }
  async list(cursor?: string, filter?: ThreadFilter) {
    this.listCalls++;
    if (filter?.projectId || filter?.projectless) {
      if (filter.projectId && !['project-alpha', 'project-beta'].includes(filter.projectId)) throw new HttpError(404, 'project_unavailable', 'This project is unavailable.');
      const prefix = `${filter.projectId || 'projectless'}:`, offset = cursor ? this.cursor(cursor, prefix) : 0;
      const rows = this.threads.filter(t => filter.projectless ? t.projectId === null : t.projectId === filter.projectId).sort((a, b) => b.updatedAt - a.updatedAt);
      return { priority: [], recent: rows.slice(offset, offset + 10), nextCursor: offset + 10 < rows.length ? prefix + (offset + 10) : null };
    }
    const offset = cursor ? this.cursor(cursor, 'list:') : 0;
    const priority = this.threads.filter(t => t.phase === 'running' || t.phase === 'waiting' || t.queued);
    const ids = new Set(priority.map(t => t.id));
    const chronological = this.threads.filter(t => !ids.has(t.id));
    const recent = chronological.slice(offset, offset + 10);
    return { recent, priority, nextCursor: offset + 10 < chronological.length ? `list:${offset + 10}` : null };
  }
  async projects(cursor?: string, query = ''): Promise<ProjectPage> {
    if (cursor) throw new HttpError(400, 'invalid_cursor', 'Invalid project cursor.');
    const projects = [{ id: 'project-alpha', name: 'Project Alpha' }, { id: 'project-beta', name: 'Project Beta' }].filter(p => p.name.toLowerCase().includes(query.trim().toLowerCase()));
    return { schemaVersion: 1, projects, nextCursor: null, revision: revision(projects), observedAt: Date.now() };
  }
  private activityItems(id: string): ActivityItem[] {
    if (!['chat-01', 'chat-03'].includes(id)) return [];
    const running = this.threads.find(t => t.id === id)?.phase === 'running';
    return [
      { id: `${id}-reasoning`, kind: 'reasoning', title: 'Reasoning summary', text: 'Checking the synthetic workspace before applying the change.', status: running ? 'running' : 'completed', truncated: false },
      { id: `${id}-terminal`, kind: 'tool', title: 'Terminal', text: 'Inspecting synthetic source files', status: running ? 'running' : 'completed', truncated: false },
      ...(id === 'chat-03' ? [{ id: 'chat-03-failed-tool', kind: 'tool' as const, title: 'Synthetic check', text: 'The synthetic check reported a failure.', status: 'failed' as const, truncated: false }] : []),
    ];
  }
  async activity(id: string): Promise<ActivitySnapshot> {
    const thread = this.thread(id);
    const extra = this.extra.get(id)?.at(-1);
    const data = { schemaVersion: 1 as const, threadId: id, turnId: extra?.id || (this.createdThreads.has(id) ? null : `${id}-turn-35`), phase: thread.phase, items: extra ? [] : this.activityItems(id), truncated: false,
      progress: !extra && id === 'chat-01' ? { itemId: 'chat-01-reasoning', text: 'Reading table contract', truncated: false } : null,
      participants: !extra && id === 'chat-01' ? this.childThreads.filter(t => t.parentThreadId === id).map(agent => ({ agent, eventId: `${agent.id}-event`, event: agent.id === 'agent-tests' ? 'completed' as const : 'started' as const })) : [], participantsTruncated: false };
    return { ...data, revision: revision(data), observedAt: Date.now() };
  }
  async activityDetail(id: string, turnId: string, itemId: string) {
    this.thread(id);
    if (this.historyGroups && id === 'chat-07' && turnId === 'chat-07-turn-35' && itemId === 'live-error') return projectActivityDetail(id, turnId, itemId, { id: itemId, type: 'commandExecution', command: 'synthetic-failed-check', aggregatedOutput: 'Exact active synthetic failure output.', status: 'failed', exitCode: 1 });
    if (this.historyGroups && id === 'chat-07' && turnId === 'chat-07-turn-35' && itemId === 'live-single') return projectActivityDetail(id, turnId, itemId, { id: itemId, type: 'commandExecution', command: 'synthetic-single-check', aggregatedOutput: 'Single synthetic check complete.', status: 'completed', exitCode: 0 });
    if (id === 'chat-06' && turnId === 'chat-06-turn-35' && itemId.startsWith('desktop-command-')) return projectActivityDetail(id, turnId, itemId, { id: itemId, type: 'commandExecution', command: `synthetic-desktop-check ${itemId}`, aggregatedOutput: Array.from({ length: 120 }, (_, i) => `Synthetic output line ${i + 1}`).join('\n'), status: 'completed', exitCode: 0 });
    if (id === 'chat-01' && turnId === 'chat-01-turn-35' && itemId === 'chat-01-older-terminal') return projectActivityDetail(id, turnId, itemId, { id: itemId, type: 'commandExecution', command: 'synthetic-older-check', aggregatedOutput: 'Older synthetic command completed.', status: 'completed', exitCode: 0 });
    const fixture = turnId === `${id}-turn-35` && this.activityItems(id).some(item => item.id === itemId && item.kind === 'tool');
    const failed = itemId === 'chat-03-failed-tool';
    return projectActivityDetail(id, turnId, itemId, fixture ? { id: itemId, type: 'commandExecution', command: failed ? 'synthetic-check --fail' : 'synthetic-check --inspect', aggregatedOutput: failed ? 'Synthetic check failed: expected example mismatch.' : 'Synthetic files: README.md\nChecks passed.', status: failed ? 'failed' : 'completed', exitCode: failed ? 1 : 0 } : undefined);
  }
  async events(id: string, turnId: string, cursor?: string): Promise<TimelinePage> {
    const thread = this.thread(id), nativeCursor = decodeTimelineCursor(id, turnId, cursor);
    const origin = this.branchSources.get(id);
    if (origin && this.branches.get(id)?.some(turn => turn.id === turnId)) {
      const original = await this.events(origin, turnId, nativeCursor ? Buffer.from(JSON.stringify({ threadId: origin, turnId, cursor: nativeCursor })).toString('base64url') : undefined);
      const next = decodeTimelineCursor(origin, turnId, original.olderCursor ?? undefined);
      const data = { ...original, threadId: id, olderCursor: next ? Buffer.from(JSON.stringify({ threadId: id, turnId, cursor: next })).toString('base64url') : null };
      return { ...data, revision: revision(data) };
    }
    const suffix = turnId.startsWith(`${id}-turn-`) ? Number(turnId.slice(`${id}-turn-`.length)) : NaN;
    const saved = this.extra.get(id)?.find(turn => turn.id === turnId);
    if (!saved && (!Number.isInteger(suffix) || suffix < 1 || suffix > 35)) throw new HttpError(404, 'turn_unavailable', 'This turn is unavailable.');
    const turn = saved || (await this.history(id, suffix < 26 ? `${id}:${suffix}` : undefined)).turns.find(turn => turn.id === turnId)!;
    const rows: any[] = turn.messages.map(message => message.role === 'user' ? this.extraUserItems.get(JSON.stringify([id, turnId])) || (id === 'chat-04' && suffix === 35 ? historyAttachmentItem : id === 'chat-04' && suffix === 34 ? historyAttachmentOnly : { id: message.id, type: 'userMessage', content: [{ type: 'text', text: message.text }] }) : message.id === historyQuestion.id ? historyQuestion : { id: message.id, type: 'agentMessage', text: message.text });
    if (id === 'chat-01' && suffix === 35) {
      rows.splice(1, 0,
        { id: 'chat-01-older-terminal', type: 'commandExecution', command: 'synthetic-older-check', aggregatedOutput: 'Older synthetic command completed.', status: 'completed', exitCode: 0 },
        ...Array.from({ length: 30 }, (_, index) => ({ id: `chat-01-timeline-older-${index}`, type: 'agentMessage', text: `Earlier timeline comment ${index + 1}.` })),
        { id: 'chat-01-timeline-before', type: 'agentMessage', text: 'Timeline comment before agent' },
        { id: 'chat-01-reasoning', type: 'reasoning', summary: ['Checking the synthetic workspace before applying the change.'] },
        { id: 'agent-design-started', type: 'subAgentActivity', agentThreadId: 'agent-design', agentPath: '/root/design', kind: 'started' },
        { id: 'chat-01-terminal', type: 'commandExecution', command: 'Inspecting synthetic source files', status: thread.phase === 'running' ? 'inProgress' : 'completed' },
        { id: 'agent-tests-completed', type: 'subAgentActivity', agentThreadId: 'agent-tests', agentPath: '/root/tests', kind: 'completed' },
        { id: 'chat-01-timeline-after', type: 'agentMessage', text: 'Timeline comment after agent' });
    } else if (suffix === 35) {
      rows.splice(1, 0, ...this.activityItems(id).map(item => item.kind === 'reasoning' ? { id: item.id, type: 'reasoning', summary: [item.text] } : { id: item.id, type: 'commandExecution', command: item.text, status: item.status === 'running' ? 'inProgress' : item.status }));
    }
    if (id === 'chat-06' && suffix === 35) rows.splice(1, rows.length - 2,
      { id: 'desktop-intro', type: 'agentMessage', text: 'Inspecting the synthetic candidate.' },
      ...Array.from({ length: 12 }, (_, i) => ({ id: `desktop-command-${i + 1}`, type: 'commandExecution', command: `synthetic-desktop-check ${i + 1}`, status: 'completed' })),
      { id: 'desktop-edit', type: 'fileChange', changes: [{ path: 'synthetic.kt' }], status: 'completed' },
      { id: 'desktop-search', type: 'webSearch', query: 'synthetic documentation', status: 'completed' },
      { id: 'desktop-followup', type: 'userMessage', content: [{ type: 'text', text: 'Also check the synthetic output.' }] },
      { id: 'desktop-commentary', type: 'agentMessage', text: 'Checking the resulting candidate.' },
      ...Array.from({ length: 3 }, (_, i) => ({ id: `desktop-command-${i + 13}`, type: 'commandExecution', command: `synthetic-desktop-check ${i + 13}`, status: 'completed' })));
    if (id === 'chat-05' && suffix === 35) rows.splice(rows.length - 1, 0, { item: viewedImage, completedAtMs: 1000 }, { item: missingViewedImage, completedAtMs: 1001 });
    if (this.historyGroups && id === 'chat-07' && suffix === 35) rows.splice(1, rows.length - 1,
      { id: 'live-intro', type: 'agentMessage', text: 'Checking the active synthetic candidate.' },
      ...Array.from({ length: 40 }, (_, index) => [
        { id: `live-thought-${index}`, type: 'reasoning', summary: [`Intermediate synthetic heading ${index}`] },
        { id: `live-command-${index}`, type: 'commandExecution', command: `synthetic-active-check ${index}`, status: 'completed' },
      ]).flat(),
      { id: 'live-comment', type: 'agentMessage', text: 'The first checks passed. Continuing with tools.' },
      { id: 'live-call-1', type: 'dynamicToolCall', namespace: 'synthetic', tool: 'inspect', status: 'completed' },
      { id: 'live-call-2', type: 'mcpToolCall', server: 'synthetic', tool: 'verify', status: 'inProgress' },
      { id: 'live-error', type: 'commandExecution', command: 'synthetic-failed-check', status: 'failed' },
      { id: 'live-single-comment', type: 'agentMessage', text: 'Checking one isolated action.' },
      { id: 'live-single', type: 'commandExecution', command: 'synthetic-single-check', status: 'completed' });
    const end = nativeCursor ? this.cursor(nativeCursor, 'event:') : rows.length;
    if (end > rows.length) throw new HttpError(400, 'invalid_cursor', 'Invalid timeline cursor.');
    const start = Math.max(0, end - 30);
    return projectTimeline(id, turnId, rows.slice(start, end), start ? `event:${start}` : null, this.childThreads.filter(agent => agent.parentThreadId === id));
  }
  async history(id: string, cursor?: string) {
    const thread = this.thread(id), child = this.childThreads.some(t => t.id === id);
    if (this.branches.has(id)) {
      const all = [...this.branches.get(id)!, ...(this.extra.get(id) ?? [])], end = cursor ? this.cursor(cursor, `${id}:`) : all.length;
      return page(id, all.slice(Math.max(0, end - 10), end), end > 10 ? `${id}:${end - 10}` : null);
    }
    if (this.createdThreads.has(id)) return page(id, this.extra.get(id) || [], null);
    this.historyCalls.push({ id, cursor }); this.metrics.reads++;
    if (this.delayMs) await new Promise(r => setTimeout(r, this.delayMs));
    if (this.failHistory) throw new HttpError(503, 'source_unavailable', 'History is temporarily unavailable.', true);
    const end = cursor ? this.cursor(cursor, `${id}:`) : 35;
    if (end > 35) throw new HttpError(400, 'invalid_cursor', 'Invalid history cursor.');
    const turns: Turn[] = Array.from({ length: Math.min(end, 10) }, (_, i) => {
      const n = Math.max(0, end - 10) + i + 1;
      return { id: `${id}-turn-${n}`, status: n === 35 && thread.phase === 'running' ? 'inProgress' : 'completed', startedAt: 1_790_000_000_000 + n * 1000, truncated: false, activity: n === 35 ? this.activityItems(id) : [], activityTruncated: false, messages: [
        id === 'chat-04' && n === 35 ? projectMessage(historyAttachmentItem, historyAttachmentItem.id) : id === 'chat-04' && n === 34 ? projectMessage(historyAttachmentOnly, historyAttachmentOnly.id) : { id: `${id}-${n}-u`, role: 'user', text: child ? `Subagent ${thread.title} request ${n}` : `Request ${n}: explain the example change.`, truncated: false },
        ...(id === 'chat-01' && n === 35 ? [projectMessage(historyQuestion, historyQuestion.id)] : []),
        { id: `${id}-${n}-a`, role: 'assistant', branchable: true, text: child ? `Subagent ${thread.title} result ${n}` : `Result ${n}: the example change is ready for review.`, truncated: false },
      ] };
    });
    const extras = cursor ? [] : this.extra.get(id) || [];
    const result = page(id, [...turns, ...extras].slice(-10), end > 10 ? `${id}:${end - 10}` : null);
    this.metrics.rpcBytes += Buffer.byteLength(JSON.stringify(result)); return result;
  }
  private cursor(value: string, prefix: string) {
    if (!value.startsWith(prefix) || !/^\d+$/.test(value.slice(prefix.length))) throw new HttpError(400, 'invalid_cursor', 'Invalid cursor.');
    const n = Number(value.slice(prefix.length));
    if (!Number.isSafeInteger(n) || n < 0 || n > 10000) throw new HttpError(400, 'invalid_cursor', 'Invalid cursor.');
    return n;
  }
  observed() { return this.threads; }
  async historicalAttachment(id: string, turnId: string, itemId: string, attachmentId: string): Promise<HistoricalMediaSource> {
    this.thread(id);
    if (id === 'chat-05' && turnId === 'chat-05-turn-35' && [viewedImage.id, missingViewedImage.id].includes(itemId)) {
      const source = itemId === viewedImage.id ? viewedImage : missingViewedImage;
      const attachment = sourceAttachments(source).find(value => value.descriptor.id === attachmentId);
      if (!attachment || source === missingViewedImage) throw new HttpError(404, 'attachment_unavailable', 'The original synthetic viewed image is missing.');
      return { attachment: { ...attachment, source: { type: 'data', value: 'data:image/png;base64,' + historyPng } } };
    }
    const item = id === 'chat-04' && turnId === 'chat-04-turn-35' ? historyAttachmentItem : id === 'chat-04' && turnId === 'chat-04-turn-34' ? historyAttachmentOnly : this.extraUserItems.get(JSON.stringify([id, turnId]));
    const attachment = item?.id === itemId ? sourceAttachments(item).find(value => value.descriptor.id === attachmentId) : undefined;
    if (!attachment || attachment.descriptor.name === 'missing-history.png') throw new HttpError(404, 'attachment_unavailable', 'The original synthetic attachment is missing.');
    if (attachment.source.value === historyFile) attachment.source = { type: 'data', value: 'data:application/octet-stream;base64,' + Buffer.from('Synthetic historical file contents.\n').toString('base64') };
    return { attachment };
  }
  async queueReady(id: string) { this.writable(id); const thread = this.thread(id); return thread.phase === 'idle' && !thread.queued; }
  async readSharedQueue(id: string): Promise<QueuePage> {
    this.thread(id); const items = structuredClone(this.sharedRows.get(id) || []).map(item => ({ ...item, canSendNow: true, editable: !item.attachments.length, sendNowUnavailableReason: null }));
    const value = { schemaVersion: 1 as const, threadId: id, source: 'codex' as const, items, paused: false, canPause: false, truncated: false }; return { ...value, revision: revision(value), observedAt: Date.now() };
  }
  async enqueueShared(id: string, input: MessageRequest, files: ResolvedAttachment[], epoch: string) {
    if (epoch !== this.epoch) throw new HttpError(401, 'unauthorized', 'The account changed.'); this.writable(id);
    const rows = this.sharedRows.get(id) || []; if (rows.length >= 20) throw new HttpError(409, 'queue_full', 'The shared queue is full.');
    if (!rows.length && await this.queueReady(id)) return await this.send(id, input, files);
    if (!rows.some(row => row.message.operationId === input.operationId)) rows.push({ id: input.operationId, message: structuredClone(input), attachments: files.map(({ path: _path, ...file }) => file), state: 'queued', error: null, createdAt: 0 });
    this.sharedRows.set(id, rows);
    return 'queue' as const;
  }
  async mutateShared(id: string, input: QueueMutation, epoch: string) {
    if (epoch !== this.epoch) throw new HttpError(401, 'unauthorized', 'The account changed.'); this.writable(id);
    const page = await this.readSharedQueue(id); if (page.revision !== input.expectedRevision) throw new HttpError(409, 'queue_conflict', 'The queue changed.');
    const rows = this.sharedRows.get(id) || [], index = rows.findIndex(row => row.id === input.itemId), item = rows[index];
    if (!item) throw new HttpError(409, 'queue_item_unavailable', 'The queued message was already removed.');
    if (input.action === 'remove') rows.splice(index, 1);
    else if (input.action === 'edit') { if (item.attachments.length || !input.text?.trim()) throw new HttpError(409, 'queue_edit_unavailable', 'This queued input cannot be edited.'); item.message.text = input.text; }
    else if (input.action === 'move') { if (!Number.isInteger(input.index) || input.index! < 0 || input.index! >= rows.length) throw new HttpError(409, 'queue_conflict', 'Invalid queue position.'); rows.splice(index, 1); rows.splice(input.index!, 0, item); }
    else if (input.action === 'send_now') { await this.send(id, item.message, []); rows.splice(index, 1); }
    else throw new HttpError(400, 'invalid_request', 'Unsupported queue action.');
  }
  async sendQueued(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch: string) {
    if (await this.identity() !== expectedEpoch) throw new HttpError(401, 'unauthorized', 'The account changed.');
    if (!await this.queueReady(id)) throw new HttpError(409, 'queue_waiting', 'The owner is still working.');
    await this.send(id, input, attachments);
  }
  async sessionStatus(id: string): Promise<SessionStatusPage> {
    await this.composer(id);
    return { schemaVersion: 1, threadId: id, context: id === 'chat-02' ? { usedTokens: null, contextWindow: 200000, remainingTokens: null, usedPercent: null, unavailableReason: 'Synthetic missing measurement' } : { usedTokens: 50000, contextWindow: 200000, remainingTokens: 150000, usedPercent: 25, unavailableReason: null }, limits: [{ id: 'codex', name: 'Codex', primary: { remainingPercent: 63, windowDurationMins: 300, resetsAt: Date.now() + 3600000 }, secondary: { remainingPercent: 84, windowDurationMins: 10080, resetsAt: Date.now() + 3 * 86400000 } }], limitsUnavailableReason: null, truncated: false, observedAt: Date.now() };
  }
  async composer(id: string): Promise<ComposerOptions> {
    const thread = this.thread(id);
    const readOnly = this.childThreads.some(t => t.id === id);
    return { models: [{ id: 'example-fast', label: 'Example Fast', description: 'Fast synthetic model', efforts: ['low', 'medium', 'high'], defaultEffort: 'medium' }, { id: 'example-reasoning', label: 'Example Reasoning', description: 'Reasoning synthetic model', efforts: ['high', 'xhigh'], defaultEffort: 'high' }], modes: [{ id: 'default', label: 'Default' }, { id: 'plan', label: 'Plan' }], plugins: [{ id: 'example-tools@synthetic', label: 'Example tools', description: 'Synthetic test plugin' }], selectedModel: 'example-fast', selectedEffort: 'medium', selectedMode: 'default', canSend: !readOnly, canStop: !readOnly && thread.phase === 'running', unavailableReason: readOnly ? 'Subagent chats are read-only in Mobile.' : null, maxAttachmentBytes: MAX_ATTACHMENT_BYTES };
  }
  async send(id: string, input: MessageRequest, attachments: ResolvedAttachment[]): Promise<'send' | 'steer'> {
    this.writable(id);
    const options = await this.composer(id);
    const model = options.models.find(m => m.id === (input.model || options.selectedModel));
    if (!model) throw new HttpError(400, 'model_unavailable', 'Choose a model from the current catalog.');
    if (!model.efforts.includes(input.effort || model.defaultEffort)) throw new HttpError(400, 'effort_unavailable', 'Choose a supported reasoning effort for this model.');
    if (input.pluginIds.some(id => !options.plugins.some(p => p.id === id))) throw new HttpError(400, 'plugin_unavailable', 'A selected plugin is no longer installed or enabled.');
    this.sent.push({ id, input, attachments });
    const thread = this.threads.find(t => t.id === id)!;
    const action = thread.phase === 'running' ? 'steer' : 'send';
    const turns = this.extra.get(id) || [];
    const native = { id: input.operationId + '-user', type: 'userMessage', content: [{ type: 'text', text: input.text }, ...attachments.flatMap<Record<string, any>>(a => a.mimeType.startsWith('image/') ? [{ type: 'localImage', path: a.path }] : [{ type: 'text', text: `Attached file: ${a.name}\n${a.path}` }, { type: 'mention', name: a.name, path: a.path }])] };
    this.extraUserItems.set(JSON.stringify([id, input.operationId]), native);
    const user = projectMessage(native, native.id);
    turns.push({ id: input.operationId, status: 'completed', startedAt: Date.now(), truncated: user.truncated, messages: [user, { id: input.operationId + '-assistant', role: 'assistant', text: '## Ready for review\n\nThe change is ready. **Your draft and settings are preserved.**\n\n- Native chat controls\n- Bounded history\n\n```kotlin\nval message = "Hello from Android"\nprintln(message)\n```\n\nYou can continue this conversation on your PC.', truncated: false }] });
    for (const old of turns.slice(0, -10)) this.extraUserItems.delete(JSON.stringify([id, old.id]));
    this.extra.set(id, turns.slice(-10)); thread.updatedAt = Date.now(); return action;
  }
  async stop(id: string) { this.writable(id); await this.composer(id); this.stopped.push(id); this.threads.find(t => t.id === id)!.phase = 'idle'; }
  unwatch(_id: string) {}
  async close() {}
}
