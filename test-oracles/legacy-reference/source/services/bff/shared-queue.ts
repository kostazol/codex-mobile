import type { QueueItem, QueueMutation, QueuePage } from '../../contracts/types.js';
import { bytes, clip, HttpError, revision, type NativeQueueItem, type QueueClaimHooks, type QueueEvidence } from './domain.js';
import { CommandJournal } from './composer.js';
import { MobileQueue } from './queue.js';
import { QueueClaims } from './queue-claims.js';

export interface SharedQueueHost {
  sourceEpoch?: string;
  allowLegacyRecovery?: boolean;
  read(id: string): Promise<QueuePage>;
  mutate(id: string, input: QueueMutation, hooks?: QueueClaimHooks): Promise<void>;
  recover(id: string, item: QueueItem, now: boolean): Promise<void>;
  claim?(id: string, itemId: string, hooks: QueueClaimHooks): Promise<void>;
  recoverClaim?(id: string, item: NativeQueueItem, now: boolean): Promise<void>;
  authorize(): Promise<void>;
  assertCurrent?(): Promise<void>;
  reconcile?(id: string, items: NativeQueueItem[]): Promise<QueueEvidence>;
}
/** No native queue copy or automatic dispatcher: only receipts and legacy recovery. */
export class SharedQueue {
  constructor(private legacy: MobileQueue, private journal: CommandJournal, readonly claims: QueueClaims) {}
  async page(scope: string, id: string, host: SharedQueueHost): Promise<QueuePage> {
    if (host.reconcile) await this.claims.reconcile(scope, id, items => host.reconcile!(id, items), host.authorize, host.sourceEpoch, host.allowLegacyRecovery);
    const [native, saved, claims] = await Promise.all([host.read(id), this.legacy.page(scope, id), this.claims.page(scope, id, host.sourceEpoch)]);
    const legacyItems = [...saved.items.map(item => ({ ...item, editable: false, canSendNow: item.state === 'queued' || item.state === 'failed' })), ...claims];
    const reconciledOperations = await this.claims.resolutions(scope, id, host.sourceEpoch);
    const value: QueuePage = { ...native, source: 'codex', canPause: false, legacyItems: legacyItems.map(item => ({ ...item, message: { ...item.message } })), reconciledOperations, revision: revision({ native: native.revision, legacy: saved.revision, claims, reconciledOperations }) };
    let cap = 4096;
    while (bytes(value) > 131072 && cap >= 128) { value.truncated = true; value.legacyItems!.forEach(item => { item.message.text = clip(item.message.text, cap).text; }); cap /= 2; }
    if (bytes(value) > 131072) throw new HttpError(502, 'source_budget_exceeded', 'The shared queue exceeded its response budget.');
    return value;
  }
  async mutate(scope: string, id: string, input: QueueMutation, host: SharedQueueHost) {
    const payload = { kind: 'shared-queue', threadId: id, ...input };
    const result = await this.journal.execute(scope, input.operationId, payload, 'queue', async () => {
      const value = await this.page(scope, id, host);
      if (input.expectedRevision !== value.revision) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh it before editing.');
      if (input.action === 'pause' || input.action === 'resume') throw new HttpError(409, 'queue_pause_unavailable', 'The shared Codex queue does not expose a separate pause control.');
      const itemId = input.itemId;
      if (typeof itemId !== 'string') throw new HttpError(400, 'invalid_request', 'This queue action requires a message identity.');
      await host.authorize();
      if (itemId.startsWith('claimed-') && ['remove_saved', 'migrate', 'send_saved_now'].includes(input.action)) {
        await this.claims.recover(scope, id, itemId, input.action === 'remove_saved', async item => {
          await host.authorize();
          if (!host.recoverClaim) throw new HttpError(501, 'not_supported', 'Saved native queue recovery is unavailable.');
          await host.recoverClaim(id, item, input.action === 'send_saved_now');
        }, input.operationId, host.sourceEpoch, host.reconcile ? async item => { await host.authorize(); const evidence = await host.reconcile!(id, [item]); await host.authorize(); return evidence; } : undefined, host.assertCurrent);
      } else if (input.action === 'remove_saved') {
        const saved = await this.legacy.page(scope, id);
        await this.legacy.mutate(scope, id, { ...input, action: 'remove', expectedRevision: saved.revision }, host.assertCurrent);
      } else if (input.action === 'migrate' || input.action === 'send_saved_now') {
        await this.legacy.recover(scope, id, input.itemId, async item => { await host.authorize(); await host.recover(id, item, input.action === 'send_saved_now'); }, undefined, host.assertCurrent);
      } else {
        const native = await host.read(id);
        if (revision({ native: native.revision, legacy: (await this.legacy.page(scope, id)).revision, claims: await this.claims.page(scope, id, host.sourceEpoch), reconciledOperations: await this.claims.resolutions(scope, id, host.sourceEpoch) }) !== input.expectedRevision) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh it before editing.');
        await host.authorize();
        const capacity = 20 - (await this.legacy.page(scope, id)).items.length;
        const work = input.action === 'send_now' && host.claim
          ? (hooks: QueueClaimHooks) => host.claim!(id, itemId, hooks)
          : (hooks: QueueClaimHooks) => host.mutate(id, { ...input, expectedRevision: native.revision }, hooks);
        await this.claims.execute(scope, id, input.operationId, work, capacity, host.sourceEpoch, host.assertCurrent);
      }
      return 'queue';
    }, host.assertCurrent);
    if (result.status !== 'accepted') {
      const page = await this.page(scope, id, host);
      if (page.reconciledOperations?.some(receipt => receipt.operationId === input.operationId) && await this.journal.reconcileQueue(scope, input.operationId, payload)) { await host.authorize(); return page; }
      throw new HttpError(504, 'command_outcome_unknown', 'The queue operation may have reached Codex. Refresh and review it before another action.');
    }
    await host.authorize(); return this.page(scope, id, host);
  }
}
