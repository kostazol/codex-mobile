import type { CreateThreadRequest, MessageRequest, ResolvedAttachment, QueueItem, ThreadSummary } from '../contracts/types.js';
import { HttpError, type QueueClaimHooks } from '#legacy-bff/domain';
import { MockCodex } from '#legacy-bff/mock';

/** Synthetic owner only. The BFF/journal/claim/file writer remain production code. */
export class StorageRecoverySource extends MockCodex {
  override async createThread(input: CreateThreadRequest, expectedEpoch: string, beforeDispatch: () => Promise<void>): Promise<ThreadSummary> {
    if (!input.projectless) return super.createThread(input, expectedEpoch, beforeDispatch);
    if (expectedEpoch !== await this.identity()) throw new HttpError(409, 'source_changed', 'The synthetic source changed.');
    if (input.fromThreadId && this.threads.find(row => row.id === input.fromThreadId)?.projectId !== null)
      throw new HttpError(409, 'project_changed', 'The synthetic chat project changed.');
    await beforeDispatch();
    const thread: ThreadSummary = { id: `chat-created-${this.createdThreads.size + 1}`, title: 'New chat', project: null, projectId: null,
      phase: 'idle', updatedAt: Date.now(), queued: false };
    this.createdThreads.add(thread.id);
    this.threads.unshift(thread);
    return thread;
  }
  async restoreSharedRow(id: string, row: QueueItem, epoch: string) {
    if (epoch !== await this.identity()) throw new HttpError(409, 'source_changed', 'The synthetic source changed.');
    await this.queueReady(id); // Includes the same writable-parent validation.
    const rows = this.sharedRows.get(id) || [];
    if (!rows.some(value => value.id === row.id)) rows.unshift(structuredClone(row));
    this.sharedRows.set(id, rows);
  }
  private files = new Map<string, ResolvedAttachment[]>();
  override async enqueueShared(id: string, input: MessageRequest, files: ResolvedAttachment[], epoch: string) {
    const result = await super.enqueueShared(id, input, files, epoch);
    this.files.set(input.operationId, structuredClone(files));
    return result;
  }
  async sendSharedNow(id: string, itemId: string, epoch: string, hooks: QueueClaimHooks) {
    if (epoch !== await this.identity()) throw new HttpError(409, 'source_changed', 'The synthetic source changed.');
    const page = await this.readSharedQueue(id), item = page.items.find(row => row.id === itemId);
    if (!item) throw new HttpError(409, 'queue_item_unavailable', 'The synthetic queued item disappeared.');
    const files = this.files.get(item.message.operationId) || [];
    await hooks.reserve({ id: item.id, clientUserMessageId: item.message.operationId, input: [
      { type: 'text', text: item.message.text },
      ...files.flatMap<Record<string, unknown>>(file => file.mimeType.startsWith('image/')
        ? [{ type: 'localImage', path: file.path }]
        : [{ type: 'text', text: `Attached file: ${file.name}\n${file.path}` }, { type: 'mention', name: file.name, path: file.path }]),
    ] });
    await this.mutateShared(id, { operationId: item.message.operationId, expectedRevision: page.revision, action: 'remove', itemId }, epoch);
    await hooks.claimed();
    await this.send(id, item.message, files);
  }
}
