export type Phase = 'running' | 'waiting' | 'idle' | 'unknown';
export interface ContextUsage { usedTokens: number | null; contextWindow: number | null; remainingTokens: number | null; usedPercent: number | null; unavailableReason: string | null }
export interface LimitWindow { remainingPercent: number; windowDurationMins: number | null; resetsAt: number | null }
export interface LimitBucket { id: string; name: string; primary: LimitWindow | null; secondary: LimitWindow | null }
export interface SessionStatusPage { schemaVersion: 1; threadId: string; context: ContextUsage; limits: LimitBucket[]; limitsUnavailableReason: string | null; truncated: boolean; observedAt: number }
export interface UsageLimitContinuation { threadId: string; turnId: string; status: 'waiting' | 'resumed' | 'uncertain' | 'stale'; resetAt: number | null }
export interface UsageLimitContinuationPage { continuation: UsageLimitContinuation | null }
export interface UsageLimitContinuationRequest { turnId: string }
export interface ThreadSummary {
  id: string; title: string; updatedAt: number; phase: Phase; queued: boolean;
  project: string | null; projectId?: string | null;
}
export interface HistoryAttachment { linkTarget?: string; id: string; itemId: string; name: string; kind: 'image' | 'file'; mimeType: string | null; canOpen: boolean; unavailableReason: string | null; size?: number | null }
export interface MessageQuestion { id: string; question: string; options: string[]; truncated: boolean }
export interface QuestionReply { questionId: string; question: string; answer: string; truncated: boolean }
export interface Message { id: string; role: 'user' | 'assistant' | 'tool'; text: string; truncated: boolean; branchable?: boolean; editableStart?: boolean; attachments?: HistoryAttachment[]; attachmentsTruncated?: boolean; questions?: MessageQuestion[]; questionReplies?: QuestionReply[] }
export interface BranchRequest { operationId: string; turnId: string; messageId: string }
export interface EditMessagePreview { revision: string; laterTurnCount: number }
export interface EditMessageRequest { operationId: string; turnId: string; messageId: string; revision: string; text: string }
export interface RenameThreadRequest { operationId: string; name: string }
export interface ActivityItem { id: string; kind: 'reasoning' | 'tool' | 'plan'; title: string; text: string; status: 'running' | 'completed' | 'failed' | 'unknown'; truncated: boolean; image?: HistoryAttachment; groupable?: boolean }
export interface ActivityProgress { itemId: string; text: string; truncated: boolean }
export interface ThreadGoal { objective: string; truncated: boolean; status: 'active' | 'paused' | 'blocked' | 'usageLimited' | 'budgetLimited' | 'complete'; tokensUsed: number; tokenBudget: number | null; timeUsedSeconds: number }
export type GoalAction = 'edit' | 'pause' | 'resume' | 'remove';
export interface GoalPage { threadId: string; revision: string; goal: ThreadGoal | null; actions: GoalAction[]; canCreate?: boolean; unavailableReason: string | null; editUnavailableReason: string | null; unavailableCode?: 'goal_tools_disabled' | 'goal_tools_unverified' }
export interface GoalMutation { operationId: string; expectedRevision: string; action: GoalAction | 'create'; objective?: string }
export interface ActivityParticipant { agent: SubagentSummary; eventId: string; event: 'started' | 'updated' | 'interrupted' | 'completed' | 'unknown' }
export interface TurnFailure { turnId: string; kind: 'capacity' | 'usage_limit' | 'failed'; canRetry?: boolean }
export interface ActivitySnapshot { failure?: TurnFailure; schemaVersion: 1; threadId: string; turnId: string | null; phase: Phase; items: ActivityItem[]; truncated: boolean; revision: string; observedAt: number; progress?: ActivityProgress | null; participants?: ActivityParticipant[]; participantsTruncated?: boolean; goalKnown?: boolean; goal?: ThreadGoal | null; canEditMessages?: boolean }
export interface ActivityDetail { schemaVersion: 1; threadId: string; turnId: string; itemId: string; kind: 'tool'; title: string; status: ActivityItem['status']; command: string | null; output: string | null; exitCode: number | null; truncated: boolean; available: boolean; unavailableReason: string | null; revision: string; observedAt: number }
export interface HistoryGroup { id: string; key: string; kind: 'work' | 'actions'; count: number | null; partial: boolean; categories: ('files' | 'commands' | 'web' | 'tools')[]; running?: boolean }
export type TimelineEvent = ({ id: string; kind: 'message'; message: Message } | { id: string; kind: 'activity'; activity: ActivityItem } | { id: string; kind: 'subagent'; participant: ActivityParticipant } | { id: string; kind: 'group'; group: HistoryGroup }) & { foldedBy?: string };
export interface TimelinePage { schemaVersion: 1; threadId: string; turnId: string; events: TimelineEvent[]; olderCursor: string | null; truncated: boolean; revision: string; observedAt: number; grouped?: boolean; groupId?: string }
export interface Project { id: string; name: string }
export interface ProjectPage { schemaVersion: 1; projects: Project[]; nextCursor: string | null; revision: string; observedAt: number }
export interface ThreadFilter { projectId?: string; projectless?: boolean }
export interface SubagentSummary { id: string; parentThreadId: string; title: string; agentPath: string | null; nickname: string | null; role: string | null; phase: Phase; updatedAt: number; readOnly: true }
export interface SubagentPage { schemaVersion: 1; threadId: string; parentThreadId: string | null; agents: SubagentSummary[]; nextCursor: string | null; truncated: boolean; revision: string; observedAt: number }
export interface Question { id: string; turnId: string; question: string; options: string[]; answer: string | null }
export interface QuestionPage { schemaVersion: 1; threadId: string; questions: Question[]; truncated: boolean; revision: string; observedAt: number; canAnswer: boolean; unavailableReason: string | null }
export interface AnswerRequest { operationId: string; questionId: string; turnId: string; answer: string }
export interface Turn { id: string; status: string; startedAt: number | null; messages: Message[]; truncated: boolean; activity?: ActivityItem[]; activityTruncated?: boolean; outline?: TimelinePage }
export interface ThreadPage {
  schemaVersion: 1; priority: ThreadSummary[]; recent: ThreadSummary[];
  nextCursor: string | null; revision: string; observedAt: number;
  activityCoverage: 'complete' | 'observed';
}
export interface HistoryPage {
  schemaVersion: 1; threadId: string; turns: Turn[]; nextCursor: string | null;
  revision: string; observedAt: number; truncated: boolean;
}
export interface Capabilities {
  renameThreads?: boolean;
  archiveThreads?: boolean;
  createThreads?: boolean;
  messageBranching?: boolean;
  sessionStatus?: boolean;
  usageLimitContinuation?: boolean;
  usageLimitAutoSettings?: boolean;
  sessionConnect?: boolean;
  composerPredictions?: boolean;
  sharedQueue?: boolean; historicalAttachments?: boolean;
  historyPaging: boolean; activityCoverage: 'complete' | 'observed';
  commands: boolean; queueEditing: boolean; attachments: boolean;
  push: boolean; passkeys: false; events: false;
  composer?: boolean; plugins?: boolean; projects?: boolean; activity?: boolean; questions?: boolean; activityDetails?: boolean; subagents?: boolean; liveActivity?: boolean; messageQueue?: boolean; dictation?: boolean; timeline?: boolean;
}
export interface DictationRequest { operationId: string; audioBase64: string; language?: string }
export interface DictationResult { operationId: string; text: string }
export interface ComposerModel { id: string; label: string; description: string; efforts: string[]; defaultEffort: string; serviceTiers?: { id: string; label: string; description: string }[] }
export interface ComposerPlugin { id: string; label: string; description: string }
export interface ComposerPredictionRequest { turnId: string }
export interface ComposerPredictionResult { turnId: string; text: string | null }
export interface ComposerSpeedChange { operationId: string; model: string; effort: string | null; tier: string | null; expected: { model: string; effort: string | null; tier: string | null } }
export type PermissionPreset = 'default' | 'auto-review' | 'read-only' | 'full-access';
export interface ComposerPermissions { known: boolean; current: PermissionPreset | 'custom' | null; available: PermissionPreset[]; canSelect: boolean; unavailableReason: string | null }
export interface ComposerOptions {
  models: ComposerModel[]; modes: { id: string; label: string }[]; plugins: ComposerPlugin[];
  pluginsAvailable?: boolean; pluginsUnavailableReason?: string | null;
  speed?: { known: boolean; selectedTier: string | null };
  permissions?: ComposerPermissions;
  selectedModel: string | null; selectedEffort: string | null; selectedMode: string;
  canSend: boolean; canStop: boolean; unavailableReason: string | null;
  fileUpload?: { protocol: 'chunks-v1'; chunkBytes: number; maxFileBytes: number | null; maxAttachments: number };
}
export interface MessageRequest { operationId: string; text: string; model: string | null; effort: string | null; mode?: 'default' | 'plan'; pluginIds: string[]; attachmentIds: string[]; delivery?: 'queue' | 'now'; permission?: PermissionPreset }
export type CreateThreadRequest = { operationId: string; fromThreadId?: string } &
  ({ projectId: string; projectless?: never } | { projectless: true; projectId?: never });
export interface CommandResult { operationId: string; status: 'accepted' | 'uncertain'; action: 'send' | 'steer' | 'stop' | 'answer' | 'queue' | 'settings' | 'create' | 'branch' | 'retry_turn' | 'edit_message'; thread?: ThreadSummary }
export interface MessageReceipt { receipt: { operationId: string; status: 'accepted'; action: 'send' | 'steer' | 'queue' } | null }
export interface ArchiveThreadRequest { operationId: string }
export interface ArchiveThreadResult { operationId: string; status: 'accepted' | 'uncertain'; threadId: string; archived: boolean | null }
export interface QueueItem { id: string; message: MessageRequest; attachments: Attachment[]; previewAttachments?: { name: string; kind: 'image' | 'file' }[]; state: 'queued' | 'dispatching' | 'uncertain' | 'failed'; error: string | null; createdAt: number; canSendNow?: boolean; editable?: boolean; sendNowUnavailableReason?: string | null }
export interface QueueResolution { operationId: string; outcome: 'accepted' | 'queued' | 'delivered' | 'recoverable' }
export interface QueuePage { schemaVersion: 1; threadId: string; items: QueueItem[]; revision: string; observedAt: number; source: 'mobile-pc' | 'codex'; paused?: boolean; canPause?: boolean; legacyItems?: QueueItem[]; truncated?: boolean; reconciledOperations?: QueueResolution[] }
export type QueueMutation = { operationId: string; expectedRevision: string; text?: string; index?: number } & (
  { action: 'pause' | 'resume'; itemId?: string | null } |
  { action: 'remove' | 'move' | 'edit' | 'send_now' | 'migrate' | 'remove_saved' | 'send_saved_now'; itemId: string }
);
export interface Attachment { id: string; name: string; mimeType: string; size: number; expiresAt: number }
export interface ResolvedAttachment extends Attachment { path: string }
export interface Identity {
  apiVersion: 1; serverId: string; accountEpoch: string; capabilities: Capabilities;
}
export interface Session extends Identity {
  deviceId: string; accessToken: string; refreshToken: string;
  accessExpiresAt: number; refreshExpiresAt: number;
}
export interface Failure { error: string; message: string; retryable: boolean; requiredAction?: 'adapt_pc_server' }
export const LIMITS = { page: 10, historyBytes: 131072, listBytes: 65536, idleMs: 600000,
  cacheEntries: 32, cacheBytes: 16777216, accessMs: 300000, enrollMs: 300000 } as const;
