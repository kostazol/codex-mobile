import type { ActivityItem, ActivityParticipant, SubagentSummary, TimelineEvent, TimelinePage } from '../../../contracts/types.js';
import { bytes, clip, HttpError, revision } from '../domain.js';
import { projectActivity } from './activity.js';
import { projectMessage, type AttachmentContext } from './message-attachments.js';
import { participantEvents } from './live-activity.js';

type Native = Record<string, any>;
const sourceId = (id: unknown): id is string => typeof id === 'string' && id.length > 0 && id.length <= 512;
export function decodeTimelineCursor(threadId: string, turnId: string, cursor?: string): string | undefined {
  if (!cursor) return undefined;
  try {
    const value = JSON.parse(Buffer.from(cursor, 'base64url').toString());
    if (value.threadId !== threadId || value.turnId !== turnId || typeof value.cursor !== 'string' || !value.cursor || value.cursor.length > 2400) throw new Error();
    return value.cursor;
  } catch { throw new HttpError(400, 'invalid_cursor', 'This event cursor belongs to another chat or turn, or is invalid.'); }
}
function encodeCursor(threadId: string, turnId: string, cursor: unknown): string | null {
  if (cursor == null) return null;
  if (typeof cursor !== 'string' || !cursor || cursor.length > 2400) throw new HttpError(502, 'source_budget_exceeded', 'The source event cursor exceeded its mobile budget.');
  const result = Buffer.from(JSON.stringify({ threadId, turnId, cursor })).toString('base64url');
  if (result.length > 4096) throw new HttpError(502, 'source_budget_exceeded', 'The event cursor exceeded its mobile budget.');
  return result;
}
/** Desktop task labels come from the task path, not the randomly assigned nickname. */
export function taskLabel(path: unknown): string | null {
  if (typeof path !== 'string' || !path.trim()) return null;
  const leaf = path.split('/').filter(Boolean).at(-1)?.replace(/[_-]+/g, ' ').replace(/\s+/g, ' ').trim();
  return leaf ? clip(leaf[0]!.toUpperCase() + leaf.slice(1), 160).text : null;
}
function eventStatus(event: ActivityParticipant['event']): ActivityItem['status'] {
  // A lifecycle notification is historical. "Started" does not assert that the
  // agent is still running when this row is viewed later.
  return event === 'completed' ? 'completed' : event === 'interrupted' ? 'failed' : 'unknown';
}
/** Input envelopes are oldest first; no timestamp or role-based sorting is allowed. */
export function projectTimeline(threadId: string, turnId: string, rows: Native[], nativeCursor: unknown, agents: SubagentSummary[] = [], mediaContext: AttachmentContext = {}): TimelinePage {
  if (rows.length > 30 || bytes(rows) > 4 * 1024 * 1024) throw new HttpError(502, 'source_budget_exceeded', 'Turn events exceeded their source budget.');
  const events: TimelineEvent[] = [], seen = new Set<string>();
  let truncated = false;
  const add = (event: TimelineEvent) => {
    if (seen.has(event.id)) return;
    if (events.length >= 60) { truncated = true; return; }
    seen.add(event.id); events.push(event);
  };
  for (const [position, entry] of rows.entries()) {
    if (entry.turnId != null && entry.turnId !== turnId) throw new HttpError(502, 'timeline_source_invalid', 'Codex supplied an event from another turn.');
    const item = entry.item || entry;
    if (!sourceId(item.id)) { truncated = true; continue; }
    if (['userMessage', 'agentMessage'].includes(item.type) || item.type === 'steeringUserMessage' && item.status === 'accepted') {
      const id = item.type === 'steeringUserMessage' && sourceId(item.serverUserMessageId) ? item.serverUserMessageId : item.id;
      const message = projectMessage(item, id, 8192, mediaContext);
      truncated ||= message.truncated;
      add({ id, kind: 'message', message });
      continue;
    }
    if (item.type === 'subAgentActivity' || item.type === 'collabAgentToolCall') {
      const source = participantEvents([entry]);
      const capacity = Math.max(1, 60 - events.length - (rows.length - position - 1));
      truncated ||= source.truncated || source.events.size > capacity;
      if (source.events.size) {
        // Reserve one slot for every later source envelope. Spare capacity can
        // show a normal multi-agent group without hiding a newer text or tool.
        for (const [childId, event] of [...source.events].slice(0, capacity)) {
          const agent = agents.find(agent => agent.id === childId && agent.parentThreadId === threadId);
          const title = taskLabel(item.type === 'subAgentActivity' ? item.agentPath : undefined) || taskLabel(agent?.agentPath) || agent?.title || 'Agent';
          const id = source.events.size === 1 ? item.id : `${item.id}:${childId}`;
          if (agent) add({ id, kind: 'subagent', participant: { ...event, agent: { ...agent, title } } });
          else add({ id, kind: 'activity', activity: { id, kind: 'tool', title: clip(`${title} · ${event.event[0]!.toUpperCase()}${event.event.slice(1)}`, 200).text, text: 'Child chat link unavailable.', status: eventStatus(event.event), truncated: false } });
        }
        continue;
      }
    }
    const projected = projectActivity([entry], 1, undefined, 2048, mediaContext);
    if (projected.items[0]) { truncated ||= projected.truncated; add({ id: item.id, kind: 'activity', activity: projected.items[0] }); }
    else if (!(item.type === 'reasoning' || item.tool === 'update_running_summary' || item.type === 'steeringUserMessage')) truncated = true;
  }
  const data = { schemaVersion: 1 as const, threadId, turnId, events, olderCursor: encodeCursor(threadId, turnId, nativeCursor), truncated };
  // Preserve every event identity/order even when JSON escaping multiplies text
  // size. No event is dropped merely to fit the response.
  while (bytes(data) > 130000) {
    let reduced = false;
    for (const event of events) {
      const body = event.kind === 'message' ? event.message : event.kind === 'activity' ? event.activity : null;
      if (body && Buffer.byteLength(body.text) > 128) { body.text = clip(body.text, Math.floor(Buffer.byteLength(body.text) / 2)).text; body.truncated = true; reduced = true; }
      if (event.kind === 'message' && event.message.attachments?.length && bytes(data) > 130000) { event.message.attachments.pop(); event.message.attachmentsTruncated = true; reduced = true; }
      for (const field of ['questions', 'questionReplies'] as const) {
        if (event.kind === 'message' && event.message[field]?.length && bytes(data) > 130000) { event.message[field]!.pop(); event.message.truncated = true; reduced = true; }
      }
    }
    data.truncated = true;
    if (!reduced) throw new HttpError(502, 'source_budget_exceeded', 'Event metadata exceeded its mobile response budget.');
  }
  return { ...data, revision: revision(data), observedAt: Date.now() };
}
