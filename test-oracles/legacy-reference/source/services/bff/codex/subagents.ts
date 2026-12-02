import type { Phase, SubagentPage, SubagentSummary, ThreadSummary } from '../../../contracts/types.js';
import { bytes, clip, HttpError, revision } from '../domain.js';
type Native = Record<string, any>;
const idPattern = /^[a-zA-Z0-9_-]{1,128}$/;
const validId = (id: unknown): id is string => typeof id === 'string' && idPattern.test(id);
/** The native topology owns these links. Neither forks nor ordinary app-created chats imply parentage. */
export function parentThreadId(thread: Native): string | null {
  const parent = thread.parentThreadId, fallback = thread.source?.subAgent?.thread_spawn?.parent_thread_id;
  if (parent != null && !validId(parent) || fallback != null && !validId(fallback) || parent != null && fallback != null && parent !== fallback) throw new HttpError(502, 'subagent_source_invalid', 'Codex supplied inconsistent subagent relationships.');
  return parent ?? fallback ?? null;
}
export function isSubagent(thread: Native): boolean { return parentThreadId(thread) !== null || thread.source != null && typeof thread.source === 'object' && 'subAgent' in thread.source; }
export function refuseSubagent(thread: Native) {
  if (isSubagent(thread)) throw new HttpError(409, 'subagent_read_only', 'Subagent chats are read-only in Mobile. Send instructions in their parent chat.');
}
export function decodeSubagentCursor(id: string, cursor?: string): string | undefined {
  if (!cursor) return undefined;
  try {
    const decoded = JSON.parse(Buffer.from(cursor, 'base64url').toString());
    if (decoded.threadId !== id || typeof decoded.cursor !== 'string' || !decoded.cursor || decoded.cursor.length > 2800) throw new Error();
    return decoded.cursor;
  } catch { throw new HttpError(400, 'invalid_cursor', 'This subagent cursor belongs to another chat or is invalid.'); }
}
function runtimePhase(thread: Native): Phase {
  if (thread.status?.type === 'active') return thread.status.activeFlags?.some((flag: unknown) => flag === 'waitingOnApproval' || flag === 'waitingOnUserInput') ? 'waiting' : 'running';
  if (thread.status?.type === 'idle') return 'idle';
  return 'unknown';
}
export function projectSubagents(id: string, parent: Native, source: Native, observed: ThreadSummary[] = []): SubagentPage {
  if (parent.id !== id || !Array.isArray(source.data) || source.data.length > 20 || bytes(parent) + bytes(source) > 1048576) throw new HttpError(502, 'source_budget_exceeded', 'Subagent metadata exceeded its source budget.');
  let truncated = Boolean(source.nextCursor);
  const agents: SubagentSummary[] = [], seen = new Set<string>();
  for (const thread of source.data) {
    if (!validId(thread.id) || thread.id === id || parentThreadId(thread) !== id || !thread.source?.subAgent?.thread_spawn) throw new HttpError(502, 'subagent_source_invalid', 'Codex did not honor the direct-subagent relationship filter.');
    if (seen.has(thread.id)) { truncated = true; continue; } seen.add(thread.id);
    const spawn = thread.source.subAgent.thread_spawn;
    const bounded = (value: unknown, maximum: number): string | null => {
      if (typeof value !== 'string' || !value.trim()) return null;
      const clipped = clip(value, maximum); truncated ||= clipped.truncated; return clipped.text;
    };
    const nickname = bounded(thread.agentNickname ?? spawn.agent_nickname, 160), role = bounded(thread.agentRole ?? spawn.agent_role, 160);
    const title = bounded(thread.name || nickname || thread.preview, 200) || 'Untitled subagent';
    const known = observed.find(t => t.id === thread.id)?.phase;
    if (typeof thread.updatedAt !== 'number' || !Number.isFinite(thread.updatedAt)) throw new HttpError(502, 'subagent_source_invalid', 'Codex supplied incomplete subagent metadata.');
    agents.push({ id: thread.id, parentThreadId: id, title, nickname, role, agentPath: bounded(spawn.agent_path, 512), phase: known && known !== 'unknown' ? known : runtimePhase(thread), updatedAt: thread.updatedAt * 1000, readOnly: true });
  }
  let nextCursor: string | null = null;
  if (source.nextCursor != null) {
    if (typeof source.nextCursor !== 'string' || source.nextCursor.length > 2800 || !source.nextCursor) throw new HttpError(502, 'source_budget_exceeded', 'Subagent continuation cursor exceeded its budget.');
    nextCursor = Buffer.from(JSON.stringify({ threadId: id, cursor: source.nextCursor })).toString('base64url');
    if (nextCursor.length > 4096) throw new HttpError(502, 'source_budget_exceeded', 'Subagent continuation cursor exceeded its mobile budget.');
  }
  const data = { schemaVersion: 1 as const, threadId: id, parentThreadId: parentThreadId(parent), agents, nextCursor, truncated };
  const page = { ...data, revision: revision(data), observedAt: Date.now() };
  if (bytes(page) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'Subagents exceeded their mobile response budget.');
  return page;
}
