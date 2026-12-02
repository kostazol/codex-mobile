import { createHash } from 'node:crypto';
import type { BranchRequest, CreateThreadRequest, RenameThreadRequest, SessionStatusPage, GoalPage, GoalMutation } from '../../contracts/types.js';
import type { ActivityDetail, ActivitySnapshot, AnswerRequest, Capabilities, ComposerOptions, ComposerSpeedChange, MessageRequest, QuestionPage, QueueMutation, QueuePage, ResolvedAttachment, HistoryPage, ProjectPage, SubagentPage, ThreadFilter, ThreadSummary, TimelinePage, Turn } from '../../contracts/types.js';
import { LIMITS } from '../../contracts/types.js';
import type { HistoricalMediaSource } from './codex/message-attachments.js';
export class HttpError extends Error {
  diagnostic?: 'owner_transport' | 'owner_error' | 'owner_ack_invalid';
  constructor(public status: number, public code: string, message: string, public retryable = false) { super(message); }
}
export class RetryBeforeDispatch extends HttpError {
  static from(error: unknown) {
    if (error instanceof HttpError) return new RetryBeforeDispatch(error.status, error.code, error.message, error.retryable);
    return new RetryBeforeDispatch(503, 'turn_retry_preparation_failed', 'Could not check the Desktop chat. Refresh and try again.', true);
  }
}
export const revision = (value: unknown) => createHash('sha256').update(JSON.stringify(value)).digest('hex').slice(0, 24);
export const bytes = (value: unknown) => Buffer.byteLength(JSON.stringify(value));
export const clip = (value: string, limit = 2048) => {
  const b = Buffer.from(value); return { text: b.length > limit ? b.subarray(0, limit).toString('utf8').replace(/\uFFFD$/, '') : value, truncated: b.length > limit };
};
export interface NativeQueueItem { id: string; clientUserMessageId: string; input: Record<string, any>[]; desktopRestore?: Record<string, any>; recoveryClientId?: string }
export type QueueEvidence = 'queued' | 'delivered' | 'absent' | 'unknown';
export interface QueueClaimHooks { reserve(item: NativeQueueItem): Promise<void>; claimed(item?: NativeQueueItem): Promise<void>; replacing?(item: NativeQueueItem): Promise<void> }
export interface BranchHooks { dispatch(): Promise<void>; created(thread: ThreadSummary): Promise<void> }
export interface Adapter {
  renameThread?(id: string, input: RenameThreadRequest, epoch: string, beforeDispatch: () => Promise<void>): Promise<void>;
  threadName?(id: string): Promise<string>;
  branchThread?(id: string, input: BranchRequest, epoch: string, hooks: BranchHooks, known?: ThreadSummary): Promise<ThreadSummary>;
  createThread?(input: CreateThreadRequest, expectedEpoch: string, beforeDispatch: () => Promise<void>): Promise<ThreadSummary>;
  sessionStatus?(id: string): Promise<SessionStatusPage>;
  goal?(id: string): Promise<GoalPage>;
  mutateGoal?(id: string, input: GoalMutation, epoch: string): Promise<void>;
  configureUploads?(directory: string): void;
  readonly capabilities: Capabilities;
  readonly metrics: { rpcBytes: number; ipcBytes: number; reads: number; rpcMs: number };
  identity(): Promise<string>;
  sourceHealth?(): { phase: string; error: string | null };
  list(cursor?: string, filter?: ThreadFilter): Promise<{ recent: ThreadSummary[]; priority: ThreadSummary[]; nextCursor: string | null }>;
  projects?(cursor?: string, query?: string): Promise<ProjectPage>;
  subagents?(id: string, cursor?: string): Promise<SubagentPage>;
  activity?(id: string): Promise<ActivitySnapshot>;
  activityDetail?(id: string, turnId: string, itemId: string): Promise<ActivityDetail>;
  events?(id: string, turnId: string, cursor?: string): Promise<TimelinePage>;
  historicalAttachment?(id: string, turnId: string, itemId: string, attachmentId: string): Promise<HistoricalMediaSource>;
  setAttachmentObserver?(observer: (epoch: string, paths: string[]) => Promise<void>): void;
  questions?(id: string): Promise<QuestionPage>;
  answer?(id: string, input: AnswerRequest, beforeDispatch?: () => Promise<void>, expectedEpoch?: string): Promise<void>;
  history(id: string, cursor?: string, options?: { summaryOnly?: boolean }): Promise<HistoryPage>;
  observed(): ThreadSummary[];
  unwatch(id: string): void;
  composer?(id: string): Promise<ComposerOptions>;
  connectSession?(id: string, expectedEpoch?: string): Promise<void>;
  changeSpeed?(id: string, input: ComposerSpeedChange, expectedEpoch?: string): Promise<void>;
  send?(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch?: string): Promise<'send' | 'steer'>;
  queueReady?(id: string): Promise<boolean>;
  readSharedQueue?(id: string): Promise<QueuePage>;
  reconcileShared?(id: string, items: NativeQueueItem[], expectedEpoch: string): Promise<QueueEvidence>;
  enqueueShared?(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch: string): Promise<void | 'send' | 'steer' | 'queue'>;
  mutateShared?(id: string, input: QueueMutation, expectedEpoch: string, hooks?: QueueClaimHooks): Promise<void>;
  sendSharedNow?(id: string, itemId: string, expectedEpoch: string, hooks: QueueClaimHooks): Promise<void>;
  recoverShared?(id: string, item: NativeQueueItem, immediate: boolean, expectedEpoch: string): Promise<void>;
  sendQueued?(id: string, input: MessageRequest, attachments: ResolvedAttachment[], expectedEpoch: string): Promise<void>;
  stop?(id: string, expectedEpoch?: string): Promise<void>;
  prepareTurnRetry?(id: string, turnId: string, epoch: string): Promise<() => Promise<void>>;
  transcribe?(audio: Buffer, language: string | undefined, signal: AbortSignal, expectedEpoch: string): Promise<string>;
  close(): Promise<void>;
}
export const baseCapabilities: Capabilities = { historyPaging: true, activityCoverage: 'observed', commands: false, queueEditing: false, voice: false, attachments: false, push: false, passkeys: false, events: false };
export function page(id: string, turns: Turn[], nextCursor: string | null, now = Date.now()): HistoryPage {
  const result: HistoryPage = { schemaVersion: 1, threadId: id, turns, nextCursor, revision: revision({ id, turns, nextCursor }), observedAt: now, truncated: turns.some(t => t.truncated || t.activityTruncated || t.messages.some(m => m.truncated)) };
  if (bytes(result) <= LIMITS.historyBytes) return result;
  // JSON escaping also consumes the wire budget. Preserve every existing message
  // and turn; discard oldest supplemental activity first and mark the loss.
  result.turns = [...turns];
  for (let index = 0; index < turns.length && bytes(result) > LIMITS.historyBytes; index++) {
    const turn = turns[index]!;
    if (!turn.activity?.length) continue;
    result.turns[index] = { ...turn, activity: [], activityTruncated: true };
    result.truncated = true;
  }
  if (bytes(result) > LIMITS.historyBytes) result.turns = structuredClone(result.turns);
  for (const turn of result.turns) for (const message of turn.messages) {
    while (bytes(result) > LIMITS.historyBytes && message.attachments?.length) { message.attachments.pop(); message.attachmentsTruncated = true; result.truncated = true; }
    for (const field of ['questions', 'questionReplies'] as const) {
      while (bytes(result) > LIMITS.historyBytes && message[field]?.length) { message[field]!.pop(); message.truncated = true; result.truncated = true; }
    }
  }
  result.revision = revision({ id, turns: result.turns, nextCursor });
  return result;
}
