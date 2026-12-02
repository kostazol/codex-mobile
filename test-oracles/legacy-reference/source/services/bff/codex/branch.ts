import type { BranchRequest } from '../../../contracts/types.js';
import { bytes, HttpError } from '../domain.js';
type Native = Record<string, any>;

/** Validate canonical item membership without loading the source as a writer. */
export async function validateBranchMessage(read: (method: string, params: unknown) => Promise<Native>, id: string, input: BranchRequest) {
  let cursor: string | undefined; const seen = new Set<string>(); let total = 0;
  for (let page = 0; page < 200; page++) {
    const response = await read('thread/items/list', { threadId: id, turnId: input.turnId, limit: 50, sortDirection: 'desc', ...(cursor ? { cursor } : {}) });
    total += bytes(response);
    if (!Array.isArray(response.data) || response.data.length > 50 || total > 16 * 1024 * 1024) break;
    for (const entry of response.data) {
      if (entry.turnId != null && entry.turnId !== input.turnId) throw new HttpError(409, 'branch_boundary_changed', 'The selected response no longer belongs to this turn. Refresh the chat.');
      const item = entry.item ?? entry;
      if (item.id === input.messageId) {
        if (item.type !== 'agentMessage') throw new HttpError(409, 'branch_boundary_unavailable', 'Choose an assistant response to branch from.');
        return;
      }
    }
    if (!response.nextCursor) throw new HttpError(409, 'branch_boundary_unavailable', 'The selected response is no longer available. Refresh the chat.');
    if (typeof response.nextCursor !== 'string' || response.nextCursor.length > 2400 || seen.has(response.nextCursor)) break;
    cursor = response.nextCursor; seen.add(cursor);
  }
  throw new HttpError(503, 'branch_source_budget', 'This response could not be verified within the source budget. No branch was created.', true);
}
