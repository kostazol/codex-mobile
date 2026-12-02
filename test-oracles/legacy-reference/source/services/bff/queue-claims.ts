import { QUEUE_CLAIM_BYTES, QUEUE_JOURNAL_BYTES } from './codex/queue-media.js';
import path from 'node:path';
import { mkdir, readFile } from 'node:fs/promises';
import { writePrivateFile } from './private-file.js';
import type { QueueItem, QueueResolution } from '../../contracts/types.js';
import { randomUUID } from 'node:crypto';
import { bytes, clip, HttpError, revision, type NativeQueueItem, type QueueClaimHooks, type QueueEvidence } from './domain.js';
interface Claim { sourceEpoch?: string; scope: string; threadId: string; operationId: string; native: NativeQueueItem; replacement?: NativeQueueItem; recoveryOperationId?: string; lastAttemptAt?: number; verificationPending?: boolean; stage: 'reserved' | 'claimed' | 'recoverable' | 'uncertain'; createdAt: number }
interface Receipt extends QueueResolution { sourceEpoch?: string; scope: string; threadId: string; at: number }
class ClaimStorageError extends Error {}
/** Original native input is private recovery material, never a background queue. */
export class QueueClaims {
  private rows: Record<string, Claim> = Object.create(null);
  private ready?: Promise<void>;
  private gate = Promise.resolve();
  private receipts: Receipt[] = [];
  // Only these snapshots may be observed outside the serialized transaction.
  private committedRows = this.rows;
  private committedReceipts = this.receipts;
  private active = new Set<string>();
  private inspections = new Map<string, { until: number; work: Promise<void> }>();
  constructor(private directory: string, private write: typeof writePrivateFile = writePrivateFile) {}
  private initialize() { return this.ready ??= (async () => {
    await mkdir(this.directory, { recursive: true, mode: 0o700 });
    try { const raw = await readFile(path.join(this.directory, 'queue-claims.json'), 'utf8'); if (Buffer.byteLength(raw) > QUEUE_JOURNAL_BYTES) throw Error('Queue claim journal exceeded budget.'); const data = JSON.parse(raw); if (data.schema !== 1) throw Error('Unsupported queue claim schema.'); this.rows = data.rows; this.receipts = data.receipts ?? []; Object.values(this.rows).forEach(row => { if (row.stage === 'reserved' || row.stage === 'claimed') row.stage = 'uncertain'; }); }
    catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    this.committedRows = this.rows; this.committedReceipts = this.receipts;
  })().catch(error => { this.ready = undefined; throw error; }); }
  private serial<T>(work: () => Promise<T>): Promise<T> {
    const result = this.gate.then(async () => {
      this.rows = structuredClone(this.committedRows); this.receipts = structuredClone(this.committedReceipts);
      try { return await work(); }
      finally { this.rows = this.committedRows; this.receipts = this.committedReceipts; }
    });
    this.gate = result.then(() => {}, () => {}); return result;
  }
  private async save() {
    const data = JSON.stringify({ schema: 1, rows: this.rows, receipts: this.receipts });
    if (Buffer.byteLength(data) > QUEUE_JOURNAL_BYTES) throw new HttpError(507, 'operation_storage_full', 'Saved queue recovery storage is full.');
    try { await this.write(path.join(this.directory, 'queue-claims.json'), data); }
    catch { throw new ClaimStorageError('The queue claim snapshot could not be committed.'); }
    this.committedRows = this.rows; this.committedReceipts = this.receipts;
  }
  private stage(key: string, row: Claim): Claim['stage'] {
    return !this.active.has(key) && ['reserved', 'claimed'].includes(row.stage) ? 'uncertain' : row.stage;
  }
  private storageRefusal() { return new HttpError(503, 'queue_storage_unavailable', 'The PC could not save this queue change. No new send was attempted. Check disk storage before retrying.', true); }
  private storageUnknown() { return new HttpError(504, 'command_outcome_unknown', 'The PC could not save the queue outcome. The original message is saved for automatic source verification.', true); }
  private receipt(row: Claim, outcome: QueueResolution['outcome']) {
    for (const operationId of [row.operationId, row.recoveryOperationId].filter((id): id is string => Boolean(id))) {
      this.receipts = this.receipts.filter(item => item.scope !== row.scope || item.operationId !== operationId);
      this.receipts.push({ sourceEpoch: row.sourceEpoch, scope: row.scope, threadId: row.threadId, operationId, outcome, at: Date.now() });
    }
    this.receipts = this.receipts.filter(item => item.at > Date.now() - 30 * 86400000).slice(-128);
  }
  async resolutions(scope: string, threadId: string, sourceEpoch?: string): Promise<QueueResolution[]> {
    await this.initialize(); return this.committedReceipts.filter(row => row.scope === scope && row.threadId === threadId && row.sourceEpoch === sourceEpoch).slice(-20).map(({ operationId, outcome }) => ({ operationId, outcome }));
  }
  async reconcile(scope: string, threadId: string, inspect: (items: NativeQueueItem[]) => Promise<QueueEvidence>, authorize: () => Promise<void>, sourceEpoch?: string, allowLegacy = false) {
    await this.initialize();
    for (const [key, snapshot] of Object.entries(this.committedRows).filter(([key, row]) => !this.active.has(key) && row.scope === scope && row.threadId === threadId && ['uncertain', 'recoverable'].includes(this.stage(key, row)) && (row.sourceEpoch === sourceEpoch || allowLegacy && !row.sourceEpoch) && (row.verificationPending || Date.now() - (row.lastAttemptAt ?? row.createdAt) >= 60000)).slice(0, 2)) {
      const existing = this.inspections.get(key);
      if (existing && existing.until > Date.now()) { await existing.work; continue; }
      const fingerprint = revision(snapshot);
      const work: Promise<void> = (async () => {
        try {
          await authorize(); const outcome = await inspect(structuredClone([snapshot.native, ...(snapshot.replacement ? [snapshot.replacement] : [])])); await authorize();
          if (outcome === 'unknown') return;
          await this.serial(async () => {
            const row = this.rows[key]; if (!row || this.active.has(key) || !['uncertain', 'recoverable'].includes(this.stage(key, row)) || revision(row) !== fingerprint) return;
            if (outcome === 'absent' && row.stage === 'recoverable' && row.sourceEpoch === sourceEpoch) return;
            await authorize();
            row.sourceEpoch = sourceEpoch;
            if (outcome === 'absent') { row.stage = 'recoverable'; delete row.verificationPending; this.receipt(row, 'recoverable'); }
            else { this.receipt(row, outcome); delete this.rows[key]; }
            await this.save();
          });
        } catch { /* Keep the private original and retry a read on the next refresh. */ }
      })().finally(() => { const current = this.inspections.get(key); if (current?.work === work) current.until = Date.now() + 5000; });
      this.inspections.set(key, { until: Infinity, work });
      if (this.inspections.size > 128) { const oldest = [...this.inspections].find(([, entry]) => Number.isFinite(entry.until)); if (oldest) this.inspections.delete(oldest[0]); }
      await work;
    }
  }
  async page(scope: string, threadId: string, sourceEpoch?: string): Promise<QueueItem[]> {
    await this.initialize(); return Object.values(this.committedRows).filter(row => row.scope === scope && row.threadId === threadId).map(row => ({ id: `claimed-${row.operationId}`, message: { operationId: row.native.clientUserMessageId, text: clip(row.native.input.filter(part => part.type === 'text').map(part => part.text || '').join('\n') || '[Attachment or rich input]', 2048).text, model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'queue' }, attachments: [], state: row.stage === 'recoverable' && (sourceEpoch === undefined || row.sourceEpoch === sourceEpoch) ? 'queued' : 'uncertain', error: row.stage === 'recoverable' && (sourceEpoch === undefined || row.sourceEpoch === sourceEpoch) ? 'Not delivered. The original message is saved and can be restored to the shared queue.' : 'Delivery is being checked against the shared queue and session history. The original message is saved.', createdAt: row.createdAt, editable: false, canSendNow: row.stage === 'recoverable' && (sourceEpoch === undefined || row.sourceEpoch === sourceEpoch) }));
  }
  async clientIds(threadId: string) { await this.initialize(); return Object.values(this.committedRows).filter(row => row.threadId === threadId).map(row => row.native.clientUserMessageId); }
  async execute(scope: string, threadId: string, operationId: string, work: (hooks: QueueClaimHooks) => Promise<void>, maxClaims = 20, sourceEpoch?: string, admit?: () => Promise<void>) {
    await this.initialize(); const key = revision({ scope, operationId }); let reserved = false;
    const hooks: QueueClaimHooks = {
      reserve: async native => this.serial(async () => {
        if (admit) await admit();
        if (this.rows[key]) throw new HttpError(504, 'command_outcome_unknown', 'A previous queue claim must be reviewed.');
        if (bytes(native) > QUEUE_CLAIM_BYTES || Object.values(this.rows).filter(row => row.scope === scope && row.threadId === threadId).length >= maxClaims || Object.keys(this.rows).length >= 128) throw new HttpError(507, 'operation_storage_full', 'Saved queue recovery storage is full. No queued item was claimed.');
        const row: Claim = { sourceEpoch, scope, threadId, operationId, native: structuredClone(native), stage: 'reserved', createdAt: Date.now() };
        if (bytes({ schema: 1, rows: { ...this.rows, [key]: row } }) > QUEUE_JOURNAL_BYTES) throw new HttpError(507, 'operation_storage_full', 'Saved queue recovery storage is full.');
        this.rows[key] = row;
        try { await this.save(); } catch (error) { if (error instanceof HttpError) throw error; throw this.storageRefusal(); }
        reserved = true; this.active.add(key);
      }),
      claimed: async native => this.serial(async () => {
        if (!this.rows[key]) throw Error('Missing durable queue claim');
        if (native) {
          if (bytes(native) > QUEUE_CLAIM_BYTES || bytes({ schema: 1, rows: { ...this.rows, [key]: { ...this.rows[key], native } } }) > QUEUE_JOURNAL_BYTES) throw new HttpError(504, 'command_outcome_unknown', 'The claimed message exceeded its recovery budget. Review the queue before continuing.');
          this.rows[key]!.native = structuredClone(native);
        }
        this.rows[key]!.stage = 'claimed'; await this.save();
      }),
      replacing: async native => this.serial(async () => {
        if (admit) await admit();
        const row = this.rows[key]; if (!row || row.stage !== 'claimed') throw Error('Missing claimed input before replacement');
        if (bytes({ schema: 1, rows: { ...this.rows, [key]: { ...row, replacement: { id: native.id, clientUserMessageId: native.clientUserMessageId, input: [] } } }, receipts: this.receipts }) > QUEUE_JOURNAL_BYTES) throw new HttpError(507, 'operation_storage_full', 'Recovery storage is full. The original message is saved.');
        row.replacement = { id: native.id, clientUserMessageId: native.clientUserMessageId, input: [] }; await this.save();
      }),
    };
    let ownerCompleted = false;
    try { await work(hooks); ownerCompleted = true; if (reserved) await this.serial(async () => { this.receipt(this.rows[key]!, 'accepted'); delete this.rows[key]; await this.save(); }); }
    catch (error) {
      if (reserved) try { await this.serial(async () => {
        const row = this.rows[key]!;
        if (error instanceof HttpError && error.code === 'queue_item_unavailable' && row.stage === 'reserved') delete this.rows[key];
        else row.stage = !ownerCompleted && row.stage === 'claimed' && error instanceof HttpError && error.code !== 'command_outcome_unknown' ? 'recoverable' : 'uncertain';
        await this.save();
      }); } catch { throw this.storageUnknown(); }
      if (reserved && (ownerCompleted || error instanceof ClaimStorageError)) throw this.storageUnknown();
      throw error;
    } finally { if (reserved) this.active.delete(key); }
  }
  async recover(scope: string, threadId: string, itemId: string, remove: boolean, work: (item: NativeQueueItem) => Promise<void>, operationId?: string, sourceEpoch?: string, inspect?: (item: NativeQueueItem) => Promise<QueueEvidence>, admit?: () => Promise<void>) {
    await this.initialize();
    const entry = await this.serial(async () => {
      if (admit) await admit();
      const found = Object.entries(this.rows).find(([,row]) => row.scope === scope && row.threadId === threadId && `claimed-${row.operationId}` === itemId);
      if (!found) throw new HttpError(409, 'queue_item_unavailable', 'This saved queue item is no longer available.');
      if (this.active.has(found[0])) throw new HttpError(409, 'queue_operation_pending', 'This queue operation is still in progress. Wait for its result.');
      if (remove) { delete this.rows[found[0]]; try { await this.save(); } catch { throw this.storageRefusal(); } return undefined; }
      if (sourceEpoch !== undefined && found[1].sourceEpoch !== sourceEpoch) throw new HttpError(409, 'source_changed', 'This saved message belongs to another session source. Restore its source before recovery.');
      if (found[1].stage !== 'recoverable') throw new HttpError(409, 'queue_item_uncertain', 'Review the uncertain delivery in Desktop. It cannot be replayed.');
      found[1].native.recoveryClientId ??= operationId ?? randomUUID(); found[1].recoveryOperationId = operationId;
      found[1].stage = 'claimed'; found[1].verificationPending = true;
      try { await this.save(); } catch { throw this.storageRefusal(); }
      this.active.add(found[0]); return found;
    });
    if (!entry) return;
    let dispatched = false, ownerCompleted = false;
    try {
      if (inspect) {
        const evidence = await inspect(structuredClone(entry[1].native));
        if (evidence === 'queued' || evidence === 'delivered') { await this.serial(async () => { this.receipt(entry[1], evidence); delete this.rows[entry[0]]; await this.save(); }); return; }
        if (evidence !== 'absent') throw new HttpError(409, 'queue_conflict', 'Delivery verification is still in progress. Nothing was sent. The saved message will be checked again automatically.', true);
      }
      await this.serial(async () => {
        if (admit) await admit();
        const row = this.rows[entry[0]]!;
        row.lastAttemptAt = Date.now();
        delete row.verificationPending;
        await this.save();
      });
      dispatched = true; await work(structuredClone(entry[1].native)); ownerCompleted = true;
      await this.serial(async () => { this.receipt(entry[1], 'accepted'); delete this.rows[entry[0]]; await this.save(); });
    }
    catch (error) {
      try { await this.serial(async () => { this.rows[entry[0]]!.stage = !ownerCompleted && dispatched && error instanceof HttpError && error.code !== 'command_outcome_unknown' ? 'recoverable' : 'uncertain'; await this.save(); }); }
      catch { throw this.storageUnknown(); }
      if (ownerCompleted || error instanceof ClaimStorageError) throw this.storageUnknown();
      throw error;
    }
    finally { this.active.delete(entry[0]); }
  }
}
