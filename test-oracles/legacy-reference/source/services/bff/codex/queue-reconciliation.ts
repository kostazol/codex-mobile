import type { QueuePage } from '../../../contracts/types.js';
import { bytes, revision, type NativeQueueItem, type QueueEvidence } from '../domain.js';

type Native = Record<string, any>;
/** Read-only identity proof. Missing/truncated data is never proof of absence. */
export async function reconcileQueueDelivery(items: NativeQueueItem[], readQueue: () => Promise<QueuePage>, readItems: (cursor?: string) => Promise<Native>, authorize: () => Promise<void>): Promise<QueueEvidence> {
  const ids = new Set(items.flatMap(item => [item.id, item.clientUserMessageId, item.recoveryClientId, item.desktopRestore?.message?.id, item.desktopRestore?.message?.clientUserMessageId, item.desktopRestore?.serverSubmission?.clientUserMessageId]).filter((id): id is string => typeof id === 'string' && id.length > 0));
  if (!ids.size) return 'unknown';
  const queued = (page: QueuePage) => page.items.some(item => ids.has(item.id) || ids.has(item.message.operationId));
  const completeQueue = (page: QueuePage) => !page.truncated && !page.items.some(item => item.state === 'uncertain' || item.state === 'dispatching');
  const validPage = (page: Native) => Array.isArray(page.data) && page.data.length <= 50 && page.data.every((entry: Native) => entry?.item && typeof entry.item.id === 'string' && typeof entry.item.type === 'string') && (page.nextCursor == null || typeof page.nextCursor === 'string' && page.nextCursor.length > 0);
  try {
    await authorize(); const before = await readQueue();
    if (queued(before)) { await authorize(); return 'queued'; }
    if (!completeQueue(before)) return 'unknown';
    let cursor: string | undefined, head: string[] | undefined, total = 0, reads = 0;
    const cursors = new Set<string>(), deadline = Date.now() + 10000;
    const identity = (entry: Native) => revision([entry.turnId ?? null, entry.item.type, entry.item.id,
      ...(entry.item.type === 'userMessage' ? [entry.item.clientId ?? null, entry.item.clientUserMessageId ?? null] : [])]);
    const delivered = (page: Native) => page.data.some((entry: Native) => entry.item.type === 'userMessage' && [entry.item.id, entry.item.clientId, entry.item.clientUserMessageId].some(id => typeof id === 'string' && ids.has(id)));
    const read = async (at?: string): Promise<Native> => {
      if (++reads > 200 || Date.now() >= deadline) throw Error('Inspection budget');
      await authorize(); const value = await readItems(at);
      if (!validPage(value) || (total += bytes(value)) > 32 * 1024 * 1024 || Date.now() >= deadline) throw Error('Incomplete history');
      return value;
    };
    for (;;) {
      const page = await read(cursor); head ??= page.data.map(identity);
      if (delivered(page)) { await authorize(); return 'delivered'; }
      if (!page.nextCursor) break;
      if (cursors.has(page.nextCursor)) return 'unknown';
      cursors.add(page.nextCursor); cursor = page.nextCursor;
    }
    const after = await readQueue(); await authorize();
    if (queued(after)) return 'queued';
    if (!completeQueue(after) || before.revision !== after.revision) return 'unknown';
    // Agent output may mutate or new events may be prepended during a full scan.
    // Inspect that new prefix until the complete ordered old head is reached.
    // Missing/reordered boundaries still cannot establish absence.
    cursor = undefined; cursors.clear(); let matched = 0;
    const boundary = new Set(head!);
    for (;;) {
      const latest = await read(cursor);
      if (delivered(latest)) { await authorize(); return 'delivered'; }
      for (const entry of latest.data) {
        const key = identity(entry);
        if (!boundary.has(key)) continue;
        if (key !== head![matched]) return 'unknown';
        if (++matched === head!.length) break;
      }
      if (head!.length ? matched === head!.length : !latest.nextCursor) {
        const final = await readQueue(); await authorize();
        if (queued(final)) return 'queued';
        return completeQueue(final) && before.revision === final.revision ? 'absent' : 'unknown';
      }
      if (!latest.nextCursor || cursors.has(latest.nextCursor)) return 'unknown';
      cursors.add(latest.nextCursor); cursor = latest.nextCursor;
    }
  } catch { /* An unavailable source must not turn a timeout into permission to replay. */ }
  return 'unknown';
}
