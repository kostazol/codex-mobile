/** JSON Schema draft 7 for API v1 fixture checks. */
// Goal detail intentionally has a larger bound than the compact activity projection.
export const goalPageSchema = {
  type: 'object', required: ['threadId', 'revision', 'goal', 'actions', 'unavailableReason', 'editUnavailableReason'],
  properties: {
    threadId: { type: 'string' }, revision: { type: 'string', minLength: 1, maxLength: 128 },
    goal: { anyOf: [{ type: 'null' }, { type: 'object', required: ['objective', 'status', 'truncated', 'tokensUsed', 'tokenBudget', 'timeUsedSeconds'],
      properties: { objective: { type: 'string', maxLength: 16000 }, status: { enum: ['active', 'paused', 'blocked', 'usageLimited', 'budgetLimited', 'complete'] },
        truncated: { type: 'boolean' }, tokensUsed: { type: 'integer', minimum: 0 }, tokenBudget: { type: ['integer', 'null'], minimum: 0 }, timeUsedSeconds: { type: 'integer', minimum: 0 } } }] },
    actions: { type: 'array', maxItems: 4, uniqueItems: true, items: { enum: ['edit', 'pause', 'resume', 'remove'] } },
    canCreate: { type: 'boolean' },
    unavailableReason: { type: ['string', 'null'] }, editUnavailableReason: { type: ['string', 'null'] },
  },
};
const text = { type: 'string' };
const nullableText = { type: ['string', 'null'] };
const number = { type: 'number' };
const bool = { type: 'boolean' };
const object = (properties: Record<string, unknown>, optional: string[] = []) => ({ type: 'object', required: Object.keys(properties).filter(key => !optional.includes(key)), properties });
const array = (items: unknown, maxItems: number) => ({ type: 'array', items, maxItems });
const chat = object({ id: text, title: text, updatedAt: number, phase: { enum: ['running', 'waiting', 'idle', 'unknown'] }, queued: bool, project: nullableText, projectId: nullableText }, ['projectId']);
export const historyAttachmentSchema = object({ id: { type: 'string', pattern: '^[a-f0-9]{64}$' }, itemId: { type: 'string', minLength: 1, maxLength: 512 }, name: { type: 'string', minLength: 1, maxLength: 160 }, kind: { enum: ['image', 'file'] }, mimeType: nullableText, canOpen: bool, unavailableReason: nullableText, size: { type: ['integer', 'null'], minimum: 0 }, linkTarget: { type: 'string', minLength: 1, maxLength: 4096 } }, ['size', 'linkTarget']);
const messageQuestion = object({ id: { type: 'string', maxLength: 512 }, question: { type: 'string', maxLength: 2048 }, options: array({ type: 'string', maxLength: 512 }, 12), truncated: bool });
const questionReply = object({ questionId: { type: 'string', maxLength: 512 }, question: { type: 'string', maxLength: 2048 }, answer: { type: 'string', maxLength: 16000 }, truncated: bool });
const message = object({ id: text, role: { enum: ['user', 'assistant', 'tool'] }, text, truncated: bool, attachments: array(historyAttachmentSchema, 8), attachmentsTruncated: bool, questions: array(messageQuestion, 12), questionReplies: array(questionReply, 12) }, ['attachments', 'attachmentsTruncated', 'questions', 'questionReplies']);
export const activityItemSchema = object({ id: text, kind: { enum: ['reasoning', 'tool', 'plan'] }, title: text, text, status: { enum: ['running', 'completed', 'failed', 'unknown'] }, truncated: bool, image: historyAttachmentSchema }, ['image']);
const turn = object({ id: text, status: text, startedAt: { type: ['number', 'null'] }, messages: array(message, 4), truncated: bool, activity: array(activityItemSchema, 20), activityTruncated: bool, settings: object({ model: text, effort: text, serviceTier: text }, ['serviceTier']) }, ['activity', 'activityTruncated', 'settings']);
export const threadPageSchema = object({ schemaVersion: { const: 1 }, priority: array(chat, 32), recent: array(chat, 10), nextCursor: nullableText, revision: text, observedAt: number, activityCoverage: { enum: ['complete', 'observed'] } });
export const historyPageSchema = object({ schemaVersion: { const: 1 }, threadId: text, turns: array(turn, 10), nextCursor: nullableText, revision: text, observedAt: number, truncated: bool });
export const capabilitiesSchema = object({ sessionStatus: bool, historyPaging: bool, activityCoverage: { enum: ['complete', 'observed'] }, commands: bool, queueEditing: bool, attachments: bool, push: bool, passkeys: { const: false }, events: { const: false }, composer: bool, composerPredictions: bool, plugins: bool, projects: bool, activity: bool, questions: bool, activityDetails: bool, subagents: bool, liveActivity: bool, messageQueue: bool, dictation: bool, timeline: bool, sharedQueue: bool, historicalAttachments: bool, sessionConnect: bool }, ['sessionStatus', 'composer', 'composerPredictions', 'plugins', 'projects', 'activity', 'questions', 'activityDetails', 'subagents', 'liveActivity', 'messageQueue', 'dictation', 'timeline', 'sharedQueue', 'historicalAttachments', 'sessionConnect']);
export const dictationRequestSchema = object({ operationId: { type: 'string', format: 'uuid' }, audioBase64: { type: 'string', maxLength: 2560060 }, language: { type: 'string', maxLength: 35 } }, ['language']);
export const dictationResultSchema = object({ operationId: { type: 'string', format: 'uuid' }, text: { type: 'string', maxLength: 16384 } });
export const sessionSchema = object({ apiVersion: { const: 1 }, serverId: text, accountEpoch: text, capabilities: capabilitiesSchema, deviceId: text, accessToken: text, refreshToken: text, accessExpiresAt: number, refreshExpiresAt: number });
export const composerPredictionRequestSchema = object({ turnId: text });
export const composerPredictionResultSchema = object({ turnId: text, text: nullableText });
export const composerSchema = object({ models: array(object({ id: text, label: text, description: text, efforts: array(text, 16), defaultEffort: text, serviceTiers: array(object({ id: text, label: text, description: text }), 16) }, ['serviceTiers']), 100), modes: array(object({ id: text, label: text }), 8), plugins: array(object({ id: text, label: text, description: text }), 100), pluginsAvailable: bool, pluginsUnavailableReason: nullableText, speed: object({ known: bool, selectedTier: nullableText, desktopWritable: bool, lastKnownTier: text }, ['desktopWritable', 'lastKnownTier']), selectedModel: nullableText, selectedEffort: nullableText, selectedMode: text, canSend: bool, canStop: bool, unavailableReason: nullableText, fileUpload: object({ protocol: { const: 'chunks-v1' }, chunkBytes: number, maxFileBytes: { type: ['number', 'null'] }, maxAttachments: number }) }, ['pluginsAvailable', 'pluginsUnavailableReason', 'speed', 'fileUpload']);
export const commandSchema = object({ operationId: text, status: { enum: ['accepted', 'uncertain'] }, action: { enum: ['send', 'steer', 'stop', 'answer', 'queue', 'settings', 'create', 'branch', 'retry_turn', 'edit_message'] } });
const editCoordinate = { type: 'string', pattern: '^[A-Za-z0-9_-]{1,128}$' };
export const editMessagePreviewSchema = object({ revision: editCoordinate, laterTurnCount: { type: 'integer', minimum: 0 } });
export const editMessageRequestSchema = { ...object({ operationId: { type: 'string', format: 'uuid' }, turnId: editCoordinate, messageId: { type: 'string', minLength: 1, maxLength: 512 }, revision: editCoordinate, text: { type: 'string', minLength: 1, maxLength: 16000, pattern: '\\S' } }), additionalProperties: false };
export const attachmentSchema = object({ id: text, name: text, mimeType: text, size: { type: 'integer', minimum: 1, maximum: Number.MAX_SAFE_INTEGER }, expiresAt: number });
const queueItemSchema = object({ id: text, message: object({ operationId: text, text, model: nullableText, effort: nullableText, mode: { enum: ['default', 'plan'] }, pluginIds: array(text, 8), attachmentIds: array(text, 8), delivery: { enum: ['queue', 'now'] } }, ['mode', 'delivery']), attachments: array(attachmentSchema, 8), previewAttachments: array(object({ name: { type: 'string', maxLength: 160 }, kind: { enum: ['image', 'file'] } }), 8), state: { enum: ['queued', 'dispatching', 'uncertain', 'failed'] }, error: nullableText, createdAt: number, canSendNow: bool, editable: bool, sendNowUnavailableReason: nullableText }, ['canSendNow', 'editable', 'sendNowUnavailableReason', 'previewAttachments']);
export const queuePageSchema = object({ schemaVersion: { const: 1 }, threadId: text, source: { enum: ['mobile-pc', 'codex'] }, paused: bool, canPause: bool, truncated: bool, revision: text, observedAt: number, items: array(queueItemSchema, 20), legacyItems: array(queueItemSchema, 20) }, ['paused', 'canPause', 'truncated', 'legacyItems']);
export const projectPageSchema = object({ schemaVersion: { const: 1 }, projects: array(object({ id: text, name: text }), 20), nextCursor: nullableText, revision: text, observedAt: number });
const subagentSchema = object({ id: text, parentThreadId: text, title: text, agentPath: nullableText, nickname: nullableText, role: nullableText, phase: { enum: ['running', 'waiting', 'idle', 'unknown'] }, updatedAt: number, readOnly: { const: true } });
export const goalSchema = object({ objective: { type: 'string', maxLength: 2048 }, truncated: bool, status: { enum: ['active', 'paused', 'blocked', 'usageLimited', 'budgetLimited', 'complete'] }, tokensUsed: { type: 'integer', minimum: 0 }, tokenBudget: { type: ['integer', 'null'], minimum: 0 }, timeUsedSeconds: { type: 'integer', minimum: 0 } });
export const activitySchema = object({ schemaVersion: { const: 1 }, threadId: text, turnId: nullableText, phase: { enum: ['running', 'waiting', 'idle', 'unknown'] }, items: array(activityItemSchema, 20), truncated: bool, revision: text, observedAt: number, progress: { anyOf: [{ type: 'null' }, object({ itemId: text, text, truncated: bool })] }, participants: array(object({ agent: subagentSchema, eventId: text, event: { enum: ['started', 'updated', 'interrupted', 'completed', 'unknown'] } }), 20), participantsTruncated: bool, goalKnown: bool, goal: { anyOf: [{ type: 'null' }, goalSchema] }, failure: object({ turnId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, kind: { enum: ['capacity', 'usage_limit', 'failed'] }, canRetry: bool }, ['canRetry']) }, ['progress', 'participants', 'participantsTruncated', 'goalKnown', 'goal', 'failure']);
export const questionPageSchema = object({ schemaVersion: { const: 1 }, threadId: text, questions: array(object({ id: text, turnId: text, question: text, options: array(text, 12), answer: nullableText }), 12), truncated: bool, canAnswer: bool, unavailableReason: nullableText, revision: text, observedAt: number });
export const activityDetailSchema = object({ schemaVersion: { const: 1 }, threadId: text, turnId: text, itemId: text, kind: { const: 'tool' }, title: text, status: { enum: ['running', 'completed', 'failed', 'unknown'] }, command: nullableText, output: nullableText, exitCode: { type: ['number', 'null'] }, truncated: bool, available: bool, unavailableReason: nullableText, revision: text, observedAt: number });
export const subagentPageSchema = object({ schemaVersion: { const: 1 }, threadId: text, parentThreadId: nullableText, agents: array(subagentSchema, 20), nextCursor: nullableText, truncated: bool, revision: text, observedAt: number });
export const timelineEventSchema = { oneOf: [
  { ...object({ id: text, kind: { const: 'message' }, message }), additionalProperties: false },
  { ...object({ id: text, kind: { const: 'activity' }, activity: activityItemSchema }), additionalProperties: false },
  { ...object({ id: text, kind: { const: 'subagent' }, participant: object({ agent: subagentSchema, eventId: text, event: { enum: ['started', 'updated', 'interrupted', 'completed', 'unknown'] } }) }), additionalProperties: false },
] };
export const timelinePageSchema = object({ schemaVersion: { const: 1 }, threadId: text, turnId: text, events: array(timelineEventSchema, 60), olderCursor: nullableText, truncated: bool, revision: text, observedAt: number });
const groupReference = { type: 'string', pattern: '^[a-f0-9]{64}$' };
export const historyGroupSchema = object({ id: groupReference, key: { type: 'string', minLength: 1, maxLength: 1280 }, kind: { enum: ['work', 'actions'] }, count: { type: ['integer', 'null'], minimum: 0 }, partial: bool, categories: { ...array({ enum: ['files', 'commands', 'web', 'tools'] }, 4), uniqueItems: true } });
historyGroupSchema.properties.running = bool;
timelineEventSchema.oneOf.forEach(schema => { schema.properties.foldedBy = groupReference; });
timelineEventSchema.oneOf.push({ ...object({ id: groupReference, kind: { const: 'group' }, group: historyGroupSchema }), additionalProperties: false });
timelinePageSchema.properties.grouped = bool;
timelinePageSchema.properties.groupId = groupReference;
turn.properties.outline = timelinePageSchema;
capabilitiesSchema.properties.createThreads = bool;
capabilitiesSchema.properties.messageBranching = bool;
capabilitiesSchema.properties.usageLimitContinuation = bool;
capabilitiesSchema.properties.usageLimitAutoSettings = bool;
message.properties.branchable = bool;
message.properties.editableStart = bool;
activitySchema.properties.canEditMessages = bool;
commandSchema.properties.thread = chat;
activityItemSchema.properties.groupable = bool;
timelinePageSchema.properties.events = array(timelineEventSchema, 512);
Object.assign(timelinePageSchema, { allOf: [{ if: { required: ['grouped', 'groupId'], properties: { grouped: { const: true }, groupId: groupReference } }, then: {}, else: { properties: { events: { type: 'array', maxItems: 60 } } } }] });

const nullableCounter = { type: ['integer', 'null'], minimum: 0, maximum: Number.MAX_SAFE_INTEGER };
export const usageLimitContinuationRequestSchema = { ...object({ turnId: editCoordinate }), additionalProperties: false };
export const usageLimitAutoSettingSchema = { ...object({ enabled: bool }), additionalProperties: false };
export const usageLimitContinuationPageSchema = object({ continuation: { anyOf: [
  object({ threadId: editCoordinate, turnId: editCoordinate, status: { enum: ['waiting', 'resumed', 'uncertain', 'stale'] }, resetAt: nullableCounter }),
  { type: 'null' },
] } });
const limitWindowSchema = { anyOf: [object({ remainingPercent: { type: 'number', minimum: 0, maximum: 100 }, windowDurationMins: nullableCounter, resetsAt: nullableCounter }), { type: 'null' }] };
export const sessionStatusSchema = object({ schemaVersion: { const: 1 }, threadId: text, context: object({ usedTokens: nullableCounter, contextWindow: nullableCounter, remainingTokens: nullableCounter, usedPercent: { type: ['number', 'null'], minimum: 0, maximum: 100 }, unavailableReason: nullableText }), limits: array(object({ id: text, name: text, primary: limitWindowSchema, secondary: limitWindowSchema }), 8), limitsUnavailableReason: nullableText, truncated: bool, observedAt: number });
