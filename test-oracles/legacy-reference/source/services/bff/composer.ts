import path from 'node:path';
import { lstat, mkdir, open, readFile, rename, unlink, writeFile } from 'node:fs/promises';
import { createReadStream, type BigIntStats } from 'node:fs';
import { createHash, randomUUID } from 'node:crypto';
import type { Attachment, CommandResult, ResolvedAttachment } from '../../contracts/types.js';
import { HttpError, RetryBeforeDispatch, revision, type QueueEvidence } from './domain.js';
import { writePrivateFile } from './private-file.js';
import { StorageCapacity } from './storage-capacity.js';
import { AttachmentStorageError } from './attachment-storage.js';
import { JournalArchive } from './journal-archive.js';

type Outcome = { retryBeforeDispatch?: true; hash: string; result: CommandResult; diagnostic?: HttpError['diagnostic']; failure?: { status: number; code: string; message: string; retryable?: boolean } };
type Admission = { row: Outcome } | { task: Promise<CommandResult> };
/** Durable reservation is written before dispatch. Unknown outcomes never replay. */
export class CommandJournal {
  private rows: Record<string, Outcome> = Object.create(null);
  private ready?: Promise<void>;
  private gate = Promise.resolve();
  private running = new Map<string, Promise<CommandResult>>();
  private settlements = new Map<string, Outcome>();
  private archived = false;
  private archive: JournalArchive;
  constructor(private directory: string, private write: typeof writePrivateFile = writePrivateFile, archive?: JournalArchive) { this.archive = archive ?? new JournalArchive(directory, 'operations'); }
  private initialize() {
    return this.ready ??= (async () => {
      await mkdir(this.directory, { recursive: true, mode: 0o700 });
      try { const data = JSON.parse(await readFile(path.join(this.directory, 'operations.json'), 'utf8')); if ((data.schema !== 1 && !(data.schema === 2 && data.archive === 1)) || !data.rows || typeof data.rows !== 'object' || Array.isArray(data.rows)) throw new Error('Unsupported operation journal schema.'); this.rows = data.rows; this.archived = data.schema === 2; if (this.archived) await this.archive.verify(); }
      catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    })().catch(() => { this.ready = undefined; throw this.unavailable(); });
  }
  private async save(rows: Record<string, Outcome>, committing: string) {
    let hot = rows, archived = this.archived;
    // Only previously committed, unchanged rows may become visible in the
    // archive. The current admission stays hot even if every old row is active.
    const cold = Object.keys(this.rows).filter(key => key !== committing && !this.running.has(key) && !this.settlements.has(key)).slice(0, Math.max(0, Object.keys(rows).length - 256));
    if (cold.length) {
      await this.archive.put(Object.fromEntries(cold.map(key => [key, rows[key]!])), archived);
      archived = true;
      const remove = new Set(cold); hot = Object.fromEntries(Object.entries(rows).filter(([key]) => !remove.has(key)));
    }
    const file = path.join(this.directory, 'operations.json');
    await this.write(file, JSON.stringify({ schema: archived ? 2 : 1, ...(archived ? { archive: 1 } : {}), rows: hot }));
    return { hot, archived };
  }
  private serialize<T>(work: () => Promise<T>): Promise<T> {
    const result = this.gate.then(work); this.gate = result.then(() => {}, () => {}); return result;
  }
  private async commit(key: string, row: Outcome) {
    const next = { ...this.rows, [key]: row };
    let saved;
    try { saved = await this.save(next, key); }
    catch { throw new HttpError(503, 'operation_storage_unavailable', 'The PC could not save the operation. Retry this same operation after checking disk storage.', true); }
    this.rows = saved.hot; this.archived = saved.archived;
  }
  private unavailable() { return new HttpError(503, 'operation_storage_unavailable', 'The PC could not verify the operation journal. Check disk storage and retry this same operation.', true); }
  private async lookup(key: string) {
    try { return this.rows[key] ?? (this.archived ? await this.archive.get<Outcome>(key) : undefined); }
    catch { throw this.unavailable(); }
  }
  async close() { await this.archive.close(); }
  /** Only the exact committed refusal is cleanup proof, never a volatile result. */
  async isRefused(scope: string, operationId: string, payloadHash: string): Promise<boolean> {
    await this.initialize(); const key = revision({ scope, operationId });
    return this.serialize(async () => {
      if (this.running.has(key) || this.settlements.has(key)) return false;
      const row = await this.lookup(key);
      return row?.hash === payloadHash && row.result?.operationId === operationId &&
        Number.isInteger(row.failure?.status) && row.failure!.status >= 400 && row.failure!.status < 600 &&
        typeof row.failure?.code === 'string' && row.failure.code !== 'command_outcome_unknown';
    });
  }
  private result(row: Outcome): CommandResult {
    if (row.failure) throw new HttpError(row.failure.status, row.failure.code, row.failure.message, row.failure.retryable ?? false);
    return row.result;
  }
  private async settle(key: string, row: Outcome) {
    // Retain a known owner outcome for persistence-only retries. It must not
    // leak into another operation's snapshot or acknowledge an unsaved result.
    this.settlements.set(key, row);
    await this.commit(key, row);
    this.settlements.delete(key);
  }
  private async perform(key: string, reservation: Outcome, operationId: string, work: () => Promise<CommandResult['action'] | Pick<CommandResult, 'action' | 'thread'>>) {
    let outcome: Outcome;
    try {
      const performed = await work();
      outcome = { ...reservation, result: { operationId, status: 'accepted', ...(typeof performed === 'string' ? { action: performed } : performed) } };
    } catch (error) {
      if (error instanceof HttpError && error.code !== 'command_outcome_unknown') {
        outcome = { ...reservation, ...(error instanceof RetryBeforeDispatch && reservation.result.action === 'retry_turn' ? { retryBeforeDispatch: true as const } : {}), failure: { status: error.status, code: error.code, message: error.message, retryable: error.retryable } };
      } else if (error instanceof HttpError && error.diagnostic) outcome = { ...reservation, diagnostic: error.diagnostic };
      else return reservation.result; // The durable unknown result never redispatches.
    }
    // Storage failures are outside the owner catch. They cannot be swallowed
    // as though the owner had durably accepted or rejected the command.
    await this.serialize(() => this.settle(key, outcome));
    return this.result(outcome);
  }
  private async existing(key: string, hash: string, action: CommandResult['action'], assertCurrent?: () => void | Promise<void>): Promise<Admission | undefined> {
    const row = await this.lookup(key);
    if (assertCurrent) await assertCurrent();
    if (row && row.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This operation ID belongs to a different request.');
    const active = this.running.get(key); if (active) return { task: active };
    const pending = this.settlements.get(key);
    if (pending) { await this.settle(key, pending); return { row: pending }; }
    if (row && !(action === 'retry_turn' && row.retryBeforeDispatch && row.failure)) return { row };
  }
  async replayTurnRetry(scope: string, operationId: string, payload: unknown, assertCurrent?: () => void | Promise<void>): Promise<CommandResult | undefined> {
    await this.initialize();
    const key = revision({ scope, operationId }), hash = revision(payload);
    const admitted = await this.serialize(() => this.existing(key, hash, 'retry_turn', assertCurrent));
    if (admitted) return 'task' in admitted ? admitted.task : this.result(admitted.row);
  }
  async execute(scope: string, operationId: string, payload: unknown, action: CommandResult['action'], work: () => Promise<CommandResult['action'] | Pick<CommandResult, 'action' | 'thread'>>, assertCurrent?: () => void | Promise<void>): Promise<CommandResult> {
    await this.initialize();
    const key = revision({ scope, operationId }), hash = revision(payload);
    const admitted = await this.serialize(async (): Promise<Admission> => {
      const existing = await this.existing(key, hash, action, assertCurrent);
      if (existing) return existing;
      if (assertCurrent) await assertCurrent();
      const reservation: Outcome = { hash, result: { operationId, status: 'uncertain', action } };
      await this.commit(key, reservation);
      const task = Promise.resolve().then(() => this.perform(key, reservation, operationId, work)).finally(() => {
        if (this.running.get(key) === task) this.running.delete(key);
      });
      this.running.set(key, task);
      return { task };
    });
    return 'task' in admitted ? admitted.task : this.result(admitted.row);
  }
  async confirmRename(scope: string, operationId: string, payload: { kind: 'rename'; epoch: string; thread: string; name: string }, assertCurrent: () => Promise<void>) {
    await this.initialize(); const key = revision({ scope, operationId });
    return this.serialize(async () => {
      const row = this.settlements.get(key) ?? await this.lookup(key);
      await assertCurrent();
      if (!row || row.hash !== revision(payload) || row.result.action !== 'settings' || row.failure || this.running.has(key))
        throw new HttpError(409, 'operation_conflict', 'The saved rename request no longer matches.');
      await this.settle(key, { ...row, result: { ...row.result, status: 'accepted' } });
      return this.result(this.rows[key]!);
    });
  }
  /** Only exact, source-scoped queue receipts may settle an old unknown command. */
  async reconcileQueue(scope: string, operationId: string, payload: unknown) {
    await this.initialize(); const key = revision({ scope, operationId });
    return this.serialize(async () => {
      const row = this.settlements.get(key) ?? await this.lookup(key);
      if (!row || row.result.action !== 'queue' || row.failure || this.running.has(key)) return false;
      if (row.hash !== revision(payload)) throw new HttpError(409, 'operation_conflict', 'This operation ID belongs to a different request.');
      if (row.result.status !== 'accepted' || this.settlements.has(key)) await this.settle(key, { ...row, result: { ...row.result, status: 'accepted' } });
      return true;
    });
  }
}

export interface AttachmentPinOrigin { operationId: string; payloadHash: string }
const validPinOrigin = (value: unknown): value is AttachmentPinOrigin => {
  if (!value || typeof value !== 'object') return false;
  const origin = value as AttachmentPinOrigin;
  return typeof origin.operationId === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(origin.operationId) && typeof origin.payloadHash === 'string' && /^[a-f0-9]{24}$/.test(origin.payloadHash);
};
interface AttachmentPin { threadId: string; clientUserMessageId: string; confirmed: boolean; token: string; origin?: AttachmentPinOrigin }
interface StoredAttachment { scope: string; hash: string; data: ResolvedAttachment; digest?: string; pins?: AttachmentPin[]; retained?: boolean; migrationGraceUntil?: number }
interface Transfer { legacy?: boolean; scope: string; hash: string; data: ResolvedAttachment; expectedSize: number | null }
// Legacy JSON transport only. New clients send independently retryable chunks.
export const MAX_ATTACHMENT_BYTES = 2 * 1024 * 1024;
export const UPLOAD_CHUNK_BYTES = 512 * 1024;
export const FILE_UPLOAD = { protocol: 'chunks-v1' as const, chunkBytes: UPLOAD_CHUNK_BYTES, maxFileBytes: null, maxAttachments: 8 };
export class AttachmentStore {
  private entries: Record<string, StoredAttachment> = Object.create(null);
  private transfers: Record<string, Transfer> = Object.create(null);
  private garbage: Record<string, { key: string; path: string }> = Object.create(null);
  private retentionPending = new Set<string>();
  private ready?: Promise<void>;
  private gate = Promise.resolve();
  private nextPinGroup = 0;
  private nextRefusalPin = 0;
  private nextConfirmedPin = 0;
  private fileGates = new Map<string, Promise<void>>();
  constructor(private directory: string, private now: () => number = Date.now, private write: typeof writePrivateFile = writePrivateFile, private capacity: StorageCapacity = new StorageCapacity(directory)) {}
  async pin(scope: string, ids: string[], threadId: string, clientUserMessageId: string, origin?: AttachmentPinOrigin) {
    const reservation = randomUUID();
    if (!ids.length) return reservation;
    if (ids.length > 8 || !/^[a-zA-Z0-9_-]{1,128}$/.test(threadId) || !/^[a-zA-Z0-9_-]{1,128}$/.test(clientUserMessageId) || origin !== undefined && !validPinOrigin(origin)) throw new HttpError(400, 'invalid_attachment_pin', 'Invalid queued attachment reference.');
    await this.initialize();
    return this.mutate(async () => {
      const owned = [...new Set(ids)].map(id => Object.values(this.entries).find(entry => entry.scope === scope && entry.data.id === id));
      if (owned.some(entry => !entry || this.expired(entry))) throw new HttpError(404, 'attachment_unavailable', 'A queued attachment expired or belongs to another device.');
      for (const entry of owned) {
        const existing = entry!.pins?.some(pin => pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId);
        if (!existing && (entry!.pins?.length || 0) >= 32) throw new HttpError(507, 'attachment_pin_limit', 'This attachment is already retained by too many queued messages.');
      }
      for (const entry of owned) {
        entry!.pins ??= [];
        const existing = entry!.pins.find(pin => pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId);
        if (existing) { existing.confirmed = false; existing.token = reservation; if (origin) existing.origin = { ...origin }; else delete existing.origin; }
        else entry!.pins.push({threadId, clientUserMessageId, confirmed: false, token: reservation, ...(origin ? { origin: { ...origin } } : {})});
      }
      await this.save();
      return reservation;
    });
  }
  /** Recovery already has native input; re-arm its existing references without preview IDs. */
  async rearmPins(scope: string, threadId: string, clientUserMessageId: string) {
    await this.initialize(); const reservation = randomUUID();
    return this.mutate(async () => {
      let changed = false;
      for (const entry of Object.values(this.entries)) if (entry.scope === scope) for (const pin of entry.pins || []) if (pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId) { pin.confirmed = false; pin.token = reservation; delete pin.origin; changed = true; }
      if (changed) await this.save();
      return reservation;
    });
  }
  async confirmPin(scope: string, threadId: string, clientUserMessageId: string, reservation?: string) {
    await this.initialize();
    await this.mutate(async () => {
      let changed = false;
      for (const entry of Object.values(this.entries)) if (entry.scope === scope) for (const pin of entry.pins || []) if (pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId && (!reservation || pin.token === reservation) && !pin.confirmed) { pin.confirmed = true; changed = true; }
      if (changed) await this.save();
    });
  }
  /** Only a confirmed refusal or explicit recovery disposal may remove pending pins. */
  async unpin(scope: string, threadId: string, clientUserMessageId: string, reservation?: string) {
    await this.initialize();
    await this.mutate(async () => {
      let changed = false;
      for (const entry of Object.values(this.entries)) if (entry.scope === scope && entry.pins?.length) {
        const kept = entry.pins.filter(pin => pin.threadId !== threadId || pin.clientUserMessageId !== clientUserMessageId || Boolean(reservation && pin.token !== reservation));
        if (kept.length !== entry.pins.length) { entry.pins = kept; changed = true; }
      }
      if (changed) await this.save();
    });
  }
  async retain(scope: string, ids: string[]) {
    if (!ids.length) return;
    await this.initialize();
    await this.mutate(async () => {
      const entries = ids.map(id => Object.values(this.entries).find(entry => entry.scope === scope && entry.data.id === id));
      if (ids.length > 8 || entries.some(entry => !entry)) throw new HttpError(404, 'attachment_unavailable', 'An attachment is no longer available.');
      for (const entry of entries) { entry!.retained = true; this.retentionPending.add(entry!.data.id); }
      await this.save();
    });
  }
  /** Only exact paths already recorded by this store can be retained by history. */
  async retainObserved(epoch: string, paths: string[]) {
    await this.initialize();
    const observed = new Set(paths.filter(value => typeof value === 'string' && value.length <= 4096).slice(0, 256).map(value => process.platform === 'win32' ? path.resolve(value).toLowerCase() : path.resolve(value)));
    await this.mutate(async () => {
      let changed = false;
      for (const entry of Object.values(this.entries)) if (!entry.retained && entry.scope.startsWith(epoch + ':') && observed.has(process.platform === 'win32' ? path.resolve(entry.data.path).toLowerCase() : path.resolve(entry.data.path))) { entry.retained = true; this.retentionPending.add(entry.data.id); changed = true; }
      if (changed) await this.save();
    });
  }
  async reconcilePins(probe: (scope: string, threadId: string) => Promise<{ clientUserMessageIds: string[]; safeToRelease: boolean }>) {
    await this.initialize();
    const references = await this.serialize(async () => Object.entries(this.entries).flatMap(([key, entry]) => (entry.pins || []).map(pin => ({key, scope: entry.scope, pin: {...pin}}))));
    const groups = [...new Set(references.map(ref => JSON.stringify([ref.scope, ref.pin.threadId])))];
    const start = this.nextPinGroup % Math.max(1, groups.length), selected = [...groups.slice(start), ...groups.slice(0, start)].slice(0, 8);
    this.nextPinGroup = (start + selected.length) % Math.max(1, groups.length);
    for (const group of selected) {
      const [scope, threadId] = JSON.parse(group) as [string, string];
      let state: {clientUserMessageIds: string[]; safeToRelease: boolean};
      try {
        state = await probe(scope, threadId);
        if (!Array.isArray(state.clientUserMessageIds) || state.clientUserMessageIds.length > 1024 || state.clientUserMessageIds.some(id => typeof id !== 'string' || id.length > 128) || typeof state.safeToRelease !== 'boolean') continue;
      } catch { continue; } // A source outage cannot erase retained attachments.
      const present = new Set(state.clientUserMessageIds);
      await this.mutate(async () => {
        let changed = false;
        for (const ref of references.filter(ref => ref.scope === scope && ref.pin.threadId === threadId)) {
          const entry = this.entries[ref.key];
          if (entry?.scope !== scope) continue;
          const pin = entry.pins?.find(pin => pin.token === ref.pin.token);
          if (!pin) continue; // A newer reservation must not inherit this observation.
          if (present.has(pin.clientUserMessageId)) { if (!pin.confirmed) { pin.confirmed = true; changed = true; } }
          else if (state.safeToRelease && ref.pin.confirmed && pin.confirmed) { entry.pins = entry.pins!.filter(candidate => candidate.token !== pin.token); changed = true; }
        }
        if (changed) await this.save();
      });
    }
  }
  /** Release only refused reservations whose immutable origin still matches. */
  async reconcileRefusedPins(probe: (scope: string, origin: AttachmentPinOrigin) => Promise<boolean>) {
    await this.initialize();
    const references = await this.serialize(async () => Object.entries(this.entries).flatMap(([key, entry]) =>
      (entry.pins || []).filter(pin => !pin.confirmed && pin.origin).map(pin => ({ key, scope: entry.scope, token: pin.token, origin: { ...pin.origin! } }))));
    const start = this.nextRefusalPin % Math.max(1, references.length);
    const selected = [...references.slice(start), ...references.slice(0, start)].slice(0, 64);
    this.nextRefusalPin = (start + selected.length) % Math.max(1, references.length);
    if (!selected.length) return { examined: 0, released: 0 };
    const refused: typeof selected = [];
    let examined = 0;
    for (const ref of selected) {
      examined++;
      try { if (await probe(ref.scope, { ...ref.origin }) === true) refused.push(ref); }
      catch { break; } // One unavailable archive does not justify 64 repeated waits.
    }
    if (!refused.length) return { examined, released: 0 };
    return this.mutate(async () => {
      let released = 0;
      for (const ref of refused) {
        const entry = this.entries[ref.key]; if (entry?.scope !== ref.scope) continue;
        const pin = entry.pins?.find(pin => pin.token === ref.token && !pin.confirmed && pin.origin?.operationId === ref.origin.operationId && pin.origin.payloadHash === ref.origin.payloadHash);
        if (!pin) continue; // Recovery/confirmation during the read owns the pin now.
        entry.pins = entry.pins!.filter(candidate => candidate !== pin); released++;
      }
      if (released) await this.save();
      return { examined, released };
    });
  }
  /** A vanished queue row may have been delivered. Require history evidence. */
  async reconcileConfirmedPins(probe: (scope: string, threadId: string, clientId: string) => Promise<QueueEvidence>) {
    await this.initialize();
    const groups = await this.serialize(async () => {
      const values = new Map<string, { scope: string; threadId: string; clientId: string; references: { key: string; token: string }[] }>();
      for (const [key, entry] of Object.entries(this.entries)) for (const pin of entry.pins || []) if (pin.confirmed) {
        const id = JSON.stringify([entry.scope, pin.threadId, pin.clientUserMessageId]);
        const group = values.get(id) ?? { scope: entry.scope, threadId: pin.threadId, clientId: pin.clientUserMessageId, references: [] };
        group.references.push({ key, token: pin.token }); values.set(id, group);
      }
      return [...values.values()];
    });
    const start = this.nextConfirmedPin % Math.max(1, groups.length);
    // Full history proof has its own read budget. Two identities per pass share
    // one probe across all eight files and rotate fairly through later passes.
    const selected = [...groups.slice(start), ...groups.slice(0, start)].slice(0, 2);
    this.nextConfirmedPin = (start + selected.length) % Math.max(1, groups.length);
    let released = 0, retained = 0;
    for (const group of selected) {
      let evidence: QueueEvidence;
      try { evidence = await probe(group.scope, group.threadId, group.clientId); } catch { continue; }
      if (evidence !== 'delivered' && evidence !== 'absent') continue;
      const changed = await this.mutate(async () => {
        let removed = 0, preserved = 0;
        for (const ref of group.references) {
          const entry = this.entries[ref.key]; if (entry?.scope !== group.scope) continue;
          const pin = entry.pins?.find(pin => pin.token === ref.token && pin.confirmed && pin.threadId === group.threadId && pin.clientUserMessageId === group.clientId);
          if (!pin) continue;
          if (evidence === 'delivered' && !entry.retained) { entry.retained = true; this.retentionPending.add(entry.data.id); preserved++; }
          entry.pins = entry.pins!.filter(candidate => candidate !== pin); removed++;
        }
        if (removed) await this.save();
        return { removed, preserved };
      });
      released += changed.removed; retained += changed.preserved;
    }
    return { examined: selected.length, released, retained };
  }
  private initialize() {
    return this.ready ??= (async () => {
      await mkdir(path.join(this.directory, 'uploads'), { recursive: true, mode: 0o700 });
      try { const data = JSON.parse(await readFile(path.join(this.directory, 'uploads.json'), 'utf8')); if (data.schema !== 1 && !(data.schema === 2 && data.maintenanceVersion === 1)) throw new Error('Unsupported attachment schema.'); this.entries = data.entries;
        if (Object.values(this.entries).some(entry => entry.pins != null && (!Array.isArray(entry.pins) || entry.pins.length > 32 || entry.pins.some(pin => typeof pin.threadId !== 'string' || typeof pin.clientUserMessageId !== 'string' || typeof pin.token !== 'string' || typeof pin.confirmed !== 'boolean' || pin.origin !== undefined && !validPinOrigin(pin.origin))))) throw new Error('Unsupported attachment retention metadata.');
        this.transfers = data.transfers || Object.create(null);
        this.garbage = data.garbage || Object.create(null);
        if (Object.values(this.garbage).some(row => !row || typeof row.key !== 'string' || typeof row.path !== 'string')) throw new Error('Invalid attachment cleanup metadata.');
        if (data.retentionVersion !== 1) { for (const entry of Object.values(this.entries)) entry.migrationGraceUntil = this.now() + 86400000; await this.save(); }
      }
      catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    })().catch(error => { this.ready = undefined; throw error instanceof AttachmentStorageError ? error : new AttachmentStorageError(error); });
  }
  private async save() {
    const pending = [...this.retentionPending];
    for (const entry of Object.values(this.entries)) if (this.retentionPending.has(entry.data.id)) entry.retained = true;
    try { await this.write(path.join(this.directory, 'uploads.json'), JSON.stringify({ schema: 2, maintenanceVersion: 1, retentionVersion: 1, entries: this.entries, transfers: this.transfers, garbage: this.garbage })); }
    catch (error) { throw new AttachmentStorageError(error); }
    for (const id of pending) this.retentionPending.delete(id);
  }
  /** Stage metadata privately; failed replacement cannot leak through a later commit. */
  private mutate<T>(work: () => Promise<T>): Promise<T> {
    return this.serialize(async () => {
      const entries = this.entries, transfers = this.transfers, garbage = this.garbage;
      this.entries = structuredClone(entries);
      // Transfer values are immutable. Keep their identities across unrelated commits,
      // preserving the R04 descriptor/revision checks during whole-file verification.
      this.transfers = { ...transfers }; this.garbage = { ...garbage };
      try { return await work(); }
      catch (error) { this.entries = entries; this.transfers = transfers; this.garbage = garbage; throw error; }
    });
  }
  private serialize<T>(work: () => Promise<T>): Promise<T> { const next = this.gate.then(work); this.gate = next.then(() => {}, () => {}); return next; }
  private expired(entry: StoredAttachment) { return entry.data.expiresAt <= this.now() && !entry.pins?.length && !entry.retained && !this.retentionPending.has(entry.data.id) && (entry.migrationGraceUntil || 0) <= this.now(); }
  private serializeFile<T>(key: string, work: () => Promise<T>): Promise<T> {
    const task = (this.fileGates.get(key) || Promise.resolve()).then(work);
    const settled = task.then(() => {}, () => {});
    this.fileGates.set(key, settled);
    return task.finally(() => { if (this.fileGates.get(key) === settled) this.fileGates.delete(key); });
  }
  private sameFile(before: BigIntStats, after: BigIntStats) {
    return after.isFile() && (['dev', 'ino', 'size', 'mtimeNs', 'ctimeNs'] as const).every(key => before[key] === after[key]);
  }
  private privatePath(file: string) {
    const boundary = path.resolve(this.directory, 'uploads') + path.sep;
    if (!path.resolve(file).startsWith(boundary)) throw new Error('Attachment path escaped its private directory.');
    return file;
  }
  private discardLater(key: string, file: string) {
    this.privatePath(file);
    this.garbage[revision({ key, file })] = { key, path: file };
  }
  private async prune(ownedKey?: string) {
    let removed = false;
    for (const [key, transfer] of Object.entries(this.transfers)) if (transfer.data.expiresAt <= this.now()) {
      if (this.fileGates.has(key) && key !== ownedKey) continue;
      if (!this.entries[key]) this.discardLater(key, transfer.data.path);
      delete this.transfers[key]; removed = true;
    }
    for (const [key, entry] of Object.entries(this.entries)) if (this.expired(entry)) {
      if (this.fileGates.has(key) && key !== ownedKey) continue;
      this.discardLater(key, entry.data.path); delete this.entries[key]; removed = true;
    }
    return removed;
  }
  private async sweepGarbage(ownedKey?: string) {
    const rows = await this.serialize(async () => Object.entries(this.garbage).slice(0, 64));
    for (const [id, row] of rows) {
      if (this.fileGates.has(row.key) && row.key !== ownedKey) continue;
      const work = async () => {
        const eligible = await this.serialize(async () => this.garbage[id]?.path === row.path &&
          !Object.values(this.entries).some(entry => entry.data.path === row.path) &&
          !Object.values(this.transfers).some(transfer => transfer.data.path === row.path));
        if (!eligible) return;
        await unlink(this.privatePath(row.path)).catch(error => { if (error.code !== 'ENOENT') throw error; });
        await this.mutate(async () => { delete this.garbage[id]; await this.save(); });
      };
      if (row.key === ownedKey) await work(); else await this.serializeFile(row.key, work);
    }
  }
  async expire() {
    await this.initialize();
    await this.mutate(async () => { if (await this.prune() || this.retentionPending.size) await this.save(); });
    await this.sweepGarbage();
  }
  async upload(scope: string, input: { operationId: string; name: string; mimeType: string; dataBase64: string }, admit?: () => Promise<void>): Promise<Attachment> {
    await this.initialize(); await this.expire();
    if (input.dataBase64.length > Math.ceil(MAX_ATTACHMENT_BYTES / 3) * 4 || input.dataBase64.length % 4 !== 0 || /[^A-Za-z0-9+/=]/.test(input.dataBase64)) throw new HttpError(400, 'invalid_attachment', 'Invalid attachment encoding.');
    const content = Buffer.from(input.dataBase64, 'base64');
    if (content.toString('base64') !== input.dataBase64) throw new HttpError(400, 'invalid_attachment', 'Invalid attachment encoding.');
    if (!content.length || content.length > MAX_ATTACHMENT_BYTES) throw new HttpError(413, 'attachment_too_large', 'Choose a nonempty file no larger than 2 MiB.');
    const key = revision({ scope, operationId: input.operationId }), hash = revision(input);
    return this.serializeFile(key, async () => {
      const selected = await this.mutate(async () => {
        if (admit) await admit();
        const previous = this.entries[key], transfer = this.transfers[key];
        if (previous) { if (previous.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This upload ID belongs to another file.'); return { previous }; }
        if (transfer) { if (!transfer.legacy || transfer.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This upload ID belongs to another file.'); return { transfer }; }
        const data = this.allocate(input.name, input.mimeType);
        const next = { scope, hash, legacy: true, expectedSize: content.length, data };
        this.transfers[key] = next; await this.save(); return { transfer: next };
      });
      if (selected.previous) return this.publicFile(selected.previous.data);
      const transfer = selected.transfer!;
      await this.ensureAllocated(transfer.data.path, admit);
      const handle = await open(this.privatePath(transfer.data.path), 'r+');
      try {
        const length = (await handle.stat()).size;
        if (length > content.length) throw new HttpError(409, 'upload_changed', 'The file changed during upload.');
        const old = Buffer.alloc(length);
        for (let read = 0; read < length;) { const count = (await handle.read(old, read, length - read, read)).bytesRead; if (!count) throw new Error('Incomplete file read.'); read += count; }
        if (!old.equals(content.subarray(0, length))) throw new HttpError(409, 'upload_changed', 'The file changed during upload.');
        await this.capacity.withWrite(content.length - length, async () => {
          if (admit) await admit();
          for (let written = length; written < content.length;) { const count = (await handle.write(content, written, content.length - written, written)).bytesWritten; if (!count) throw new Error('Incomplete file write.'); written += count; }
          await handle.sync();
        });
      } finally { await handle.close(); }
      return this.mutate(async () => {
        if (admit) await admit();
        if (this.transfers[key] !== transfer) throw new HttpError(409, 'upload_changed', 'The file transfer changed.');
        const data = { ...transfer.data, size: content.length };
        this.entries[key] = { scope, hash, data }; delete this.transfers[key];
        await this.save(); return this.publicFile(data);
      });
    });
  }
  private allocate(rawName: string, mimeType: string): ResolvedAttachment {
    const id = randomUUID(), name = rawName.replace(/[\u0000-\u001f\u007f]/g, '').replace(/[/\\]/g, '_').slice(0, 160) || 'attachment';
    return { id, name, mimeType, size: 0, expiresAt: this.now() + 86400000, path: path.resolve(this.directory, 'uploads', id + '-' + name.replace(/[^a-zA-Z0-9._-]/g, '_')) };
  }
  private async ensureAllocated(file: string, admit?: () => Promise<void>) {
    this.privatePath(file);
    try { if ((await lstat(file)).isFile()) return; }
    catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    await this.capacity.withWrite(4096, async () => {
      if (admit) await admit();
      try { const handle = await open(file, 'wx', 0o600); try { await handle.sync(); } finally { await handle.close(); } }
      catch (error) { if ((error as NodeJS.ErrnoException).code !== 'EEXIST') throw error; }
    });
    if (!(await lstat(file)).isFile()) throw new HttpError(409, 'upload_changed', 'The file transfer path changed.');
  }
  private publicFile(data: ResolvedAttachment): Attachment { const { path: _, ...value } = data; return value; }
  async begin(scope: string, input: { operationId: string; name: string; mimeType: string; size: number | null }, admit?: () => Promise<void>) {
    await this.initialize(); await this.expire();
    const key = revision({ scope, operationId: input.operationId }), hash = revision(input);
    return this.serializeFile(key, async () => {
      const selected = await this.mutate(async () => {
        if (admit) await admit();
        const previous = this.entries[key], transfer = this.transfers[key];
        if (previous || transfer) {
          if ((previous || transfer)!.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This upload ID belongs to another file.');
          return { data: (previous || transfer)!.data, complete: Boolean(previous) };
        }
        const data = this.allocate(input.name, input.mimeType);
        this.transfers[key] = { scope, hash, expectedSize: input.size, data };
        await this.save(); return { data, complete: false };
      });
      if (!selected.complete) await this.ensureAllocated(selected.data.path, admit);
      const handle = await open(this.privatePath(selected.data.path), 'r');
      try { return { offset: (await handle.stat()).size, chunkBytes: UPLOAD_CHUNK_BYTES }; } finally { await handle.close(); }
    });
  }
  async append(scope: string, operationId: string, offset: number, dataBase64: string, admit?: () => Promise<void>) {
    await this.initialize();
    if (dataBase64.length > Math.ceil(UPLOAD_CHUNK_BYTES / 3) * 4 || dataBase64.length % 4) throw new HttpError(400, 'invalid_attachment', 'Invalid file chunk.');
    const bytes = Buffer.from(dataBase64, 'base64');
    if (!bytes.length || bytes.length > UPLOAD_CHUNK_BYTES || bytes.toString('base64') !== dataBase64 || !Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(offset + bytes.length)) throw new HttpError(400, 'invalid_attachment', 'Invalid file chunk.');
    const key = revision({ scope, operationId });
    return this.serializeFile(key, async () => {
      const { transfer, previous } = await this.serialize(async () => {
        if (admit) await admit();
        const transfer = this.transfers[key], previous = this.entries[key];
        if (!transfer && !previous) throw new HttpError(404, 'upload_unavailable', 'This file transfer expired. Select the file again.');
        if (transfer && transfer.data.expiresAt <= this.now()) throw new HttpError(404, 'upload_unavailable', 'This file transfer expired. Select the file again.');
        if (transfer?.expectedSize != null && offset + bytes.length > transfer.expectedSize) throw new HttpError(409, 'upload_changed', 'The selected file changed during upload. Select it again.');
        return { transfer, previous };
      });
      const handle = await open((previous || transfer)!.data.path, previous ? 'r' : 'r+');
      try {
        const length = (await handle.stat()).size;
        if (offset > length || previous && offset + bytes.length > length) throw new HttpError(409, 'upload_offset', 'Resume this transfer from its confirmed offset.');
        const overlap = Math.min(length - offset, bytes.length), old = Buffer.alloc(overlap);
        for (let read = 0; read < overlap;) { const count = (await handle.read(old, read, overlap - read, offset + read)).bytesRead; if (!count) throw new Error('Incomplete chunk read.'); read += count; }
        if (!old.equals(bytes.subarray(0, overlap))) throw new HttpError(409, 'upload_changed', 'The selected file changed during upload. Select it again.');
        await this.capacity.withWrite(bytes.length - overlap, async () => {
          if (admit) await admit();
          for (let written = overlap; written < bytes.length;) { const count = (await handle.write(bytes, written, bytes.length - written, offset + written)).bytesWritten; if (!count) throw new Error('Incomplete chunk write.'); written += count; }
          if (!previous) await handle.sync();
        }); return { offset: Math.max(length, offset + bytes.length) };
      } finally { await handle.close(); }
    });
  }
  async complete(scope: string, operationId: string, size: number, digest: string, admit?: () => Promise<void>): Promise<Attachment> {
    await this.initialize();
    const key = revision({ scope, operationId });
    return this.serializeFile(key, async () => {
      const selected = await this.serialize(async () => {
        if (admit) await admit();
        const previous = this.entries[key], transfer = this.transfers[key];
        if (previous) {
          if (previous.digest !== digest || previous.data.size !== size) throw new HttpError(409, 'upload_changed', 'The selected file changed during upload.');
          await this.save(); return { previous: this.publicFile(previous.data) };
        }
        if (!transfer || transfer.data.expiresAt <= this.now()) throw new HttpError(404, 'upload_unavailable', 'This file transfer expired. Select the file again.');
        if (!size || transfer.expectedSize != null && transfer.expectedSize !== size) throw new HttpError(409, 'upload_changed', 'The selected file changed during upload.');
        return { transfer, revision: revision(transfer) };
      });
      if (selected.previous) return selected.previous;
      const transfer = selected.transfer!;
      const changed = () => new HttpError(409, 'upload_changed', 'File verification failed. Select the file again.');
      const beforePath = await lstat(transfer.data.path, { bigint: true });
      if (!beforePath.isFile()) throw changed();
      const handle = await open(transfer.data.path, 'r');
      try {
        const before = await handle.stat({ bigint: true });
        if (!this.sameFile(beforePath, before) || before.size !== BigInt(size)) throw changed();
        const hash = createHash('sha256'); let length = 0;
        // Keep the descriptor pinned through the short final metadata commit.
        for await (const bytes of createReadStream(transfer.data.path, { fd: handle.fd, start: 0, autoClose: false })) { length += bytes.length; hash.update(bytes); }
        if (length !== size || hash.digest('hex') !== digest) throw changed();
        return await this.mutate(async () => {
          if (this.transfers[key] !== transfer || revision(transfer) !== selected.revision) throw changed();
          if (transfer.data.expiresAt <= this.now()) throw new HttpError(404, 'upload_unavailable', 'This file transfer expired. Select the file again.');
          const after = await handle.stat({ bigint: true }), currentPath = await lstat(transfer.data.path, { bigint: true });
          if (!this.sameFile(before, after) || !this.sameFile(before, currentPath)) throw changed();
          if (admit) await admit();
          const data = { ...transfer.data, size: length, expiresAt: this.now() + 86400000 };
          this.entries[key] = { scope, hash: transfer.hash, digest, data }; delete this.transfers[key];
          await this.save(); return this.publicFile(data);
        });
      } finally { await handle.close(); }
    });
  }
  async cancel(scope: string, operationId: string, admit?: () => Promise<void>) {
    await this.initialize();
    const key = revision({ scope, operationId });
    return this.serializeFile(key, async () => {
      await this.mutate(async () => {
        if (admit) await admit();
        const transfer = this.entries[key] ? undefined : this.transfers[key];
        if (transfer) { this.discardLater(key, transfer.data.path); delete this.transfers[key]; await this.save(); }
      });
      await this.sweepGarbage(key); return { cancelled: true };
    });
  }
  async resolve(scope: string, ids: string[]): Promise<ResolvedAttachment[]> {
    await this.initialize(); await this.expire();
    return this.serialize(async () => {
      return ids.map(id => { const entry = Object.values(this.entries).find(e => e.scope === scope && e.data.id === id); if (!entry) throw new HttpError(404, 'attachment_unavailable', 'An attachment expired or belongs to another device. Select it again.'); return { ...entry.data }; });
    });
  }
}
