// Frozen e950af6 AttachmentStore, SHA-256 e3bdfc445da62640f703fd7e5b223cf87ba9b282bae0c3ddd34eea4571352f21
import path from 'node:path';
import { lstat, mkdir, open, readFile, rename, unlink, writeFile } from 'node:fs/promises';
import { createReadStream, type BigIntStats } from 'node:fs';
import { createHash, randomUUID } from 'node:crypto';
import type { Attachment, CommandResult, ResolvedAttachment } from '../../contracts/types.js';
import { HttpError, revision } from '#legacy-bff/domain';
import { writePrivateFile } from '#legacy-bff/private-file';
import { JournalArchive } from '#legacy-bff/journal-archive';

interface AttachmentPin { threadId: string; clientUserMessageId: string; confirmed: boolean; token: string }
interface StoredAttachment { scope: string; hash: string; data: ResolvedAttachment; digest?: string; pins?: AttachmentPin[]; retained?: boolean; migrationGraceUntil?: number }
interface Transfer { scope: string; hash: string; data: ResolvedAttachment; expectedSize: number | null }
// Legacy JSON transport only. New clients send independently retryable chunks.
export const MAX_ATTACHMENT_BYTES = 2 * 1024 * 1024;
export const UPLOAD_CHUNK_BYTES = 512 * 1024;
export const FILE_UPLOAD = { protocol: 'chunks-v1' as const, chunkBytes: UPLOAD_CHUNK_BYTES, maxFileBytes: null, maxAttachments: 8 };
export class AttachmentStore {
  private entries: Record<string, StoredAttachment> = Object.create(null);
  private transfers: Record<string, Transfer> = Object.create(null);
  private ready?: Promise<void>;
  private gate = Promise.resolve();
  private nextPinGroup = 0;
  private fileGates = new Map<string, Promise<void>>();
  constructor(private directory: string, private now: () => number = Date.now) {}
  async pin(scope: string, ids: string[], threadId: string, clientUserMessageId: string) {
    const reservation = randomUUID();
    if (!ids.length) return reservation;
    if (ids.length > 8 || !/^[a-zA-Z0-9_-]{1,128}$/.test(threadId) || !/^[a-zA-Z0-9_-]{1,128}$/.test(clientUserMessageId)) throw new HttpError(400, 'invalid_attachment_pin', 'Invalid queued attachment reference.');
    await this.initialize();
    return this.serialize(async () => {
      const owned = [...new Set(ids)].map(id => Object.values(this.entries).find(entry => entry.scope === scope && entry.data.id === id));
      if (owned.some(entry => !entry || this.expired(entry))) throw new HttpError(404, 'attachment_unavailable', 'A queued attachment expired or belongs to another device.');
      for (const entry of owned) {
        const existing = entry!.pins?.some(pin => pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId);
        if (!existing && (entry!.pins?.length || 0) >= 32) throw new HttpError(507, 'attachment_pin_limit', 'This attachment is already retained by too many queued messages.');
      }
      for (const entry of owned) {
        entry!.pins ??= [];
        const existing = entry!.pins.find(pin => pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId);
        if (existing) { existing.confirmed = false; existing.token = reservation; }
        else entry!.pins.push({threadId, clientUserMessageId, confirmed: false, token: reservation});
      }
      await this.save();
      return reservation;
    });
  }
  /** Recovery already has native input; re-arm its existing references without preview IDs. */
  async rearmPins(scope: string, threadId: string, clientUserMessageId: string) {
    await this.initialize(); const reservation = randomUUID();
    return this.serialize(async () => {
      let changed = false;
      for (const entry of Object.values(this.entries)) if (entry.scope === scope) for (const pin of entry.pins || []) if (pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId) { pin.confirmed = false; pin.token = reservation; changed = true; }
      if (changed) await this.save();
      return reservation;
    });
  }
  async confirmPin(scope: string, threadId: string, clientUserMessageId: string, reservation?: string) {
    await this.initialize();
    await this.serialize(async () => {
      let changed = false;
      for (const entry of Object.values(this.entries)) if (entry.scope === scope) for (const pin of entry.pins || []) if (pin.threadId === threadId && pin.clientUserMessageId === clientUserMessageId && (!reservation || pin.token === reservation) && !pin.confirmed) { pin.confirmed = true; changed = true; }
      if (changed) await this.save();
    });
  }
  /** Only a confirmed refusal or explicit recovery disposal may remove pending pins. */
  async unpin(scope: string, threadId: string, clientUserMessageId: string, reservation?: string) {
    await this.initialize();
    await this.serialize(async () => {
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
    await this.serialize(async () => {
      const entries = ids.map(id => Object.values(this.entries).find(entry => entry.scope === scope && entry.data.id === id));
      if (ids.length > 8 || entries.some(entry => !entry)) throw new HttpError(404, 'attachment_unavailable', 'An attachment is no longer available.');
      for (const entry of entries) entry!.retained = true;
      await this.save();
    });
  }
  /** Only exact paths already recorded by this store can be retained by history. */
  async retainObserved(epoch: string, paths: string[]) {
    await this.initialize();
    const observed = new Set(paths.filter(value => typeof value === 'string' && value.length <= 4096).slice(0, 256).map(value => process.platform === 'win32' ? path.resolve(value).toLowerCase() : path.resolve(value)));
    await this.serialize(async () => {
      let changed = false;
      for (const entry of Object.values(this.entries)) if (!entry.retained && entry.scope.startsWith(epoch + ':') && observed.has(process.platform === 'win32' ? path.resolve(entry.data.path).toLowerCase() : path.resolve(entry.data.path))) { entry.retained = true; changed = true; }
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
      await this.serialize(async () => {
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
  private initialize() {
    return this.ready ??= (async () => {
      await mkdir(path.join(this.directory, 'uploads'), { recursive: true, mode: 0o700 });
      try { const data = JSON.parse(await readFile(path.join(this.directory, 'uploads.json'), 'utf8')); if (data.schema !== 1) throw new Error('Unsupported attachment schema.'); this.entries = data.entries;
        if (Object.values(this.entries).some(entry => entry.pins != null && (!Array.isArray(entry.pins) || entry.pins.length > 32 || entry.pins.some(pin => typeof pin.threadId !== 'string' || typeof pin.clientUserMessageId !== 'string' || typeof pin.token !== 'string' || typeof pin.confirmed !== 'boolean')))) throw new Error('Unsupported attachment retention metadata.');
        this.transfers = data.transfers || Object.create(null);
        if (data.retentionVersion !== 1) { for (const entry of Object.values(this.entries)) entry.migrationGraceUntil = this.now() + 86400000; await this.save(); }
      }
      catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    })();
  }
  private async save() { const file = path.join(this.directory, 'uploads.json'); await writeFile(file + '.tmp', JSON.stringify({ schema: 1, retentionVersion: 1, entries: this.entries, transfers: this.transfers }), { mode: 0o600 }); await rename(file + '.tmp', file); }
  private serialize<T>(work: () => Promise<T>): Promise<T> { const next = this.gate.then(work); this.gate = next.then(() => {}, () => {}); return next; }
  private expired(entry: StoredAttachment) { return entry.data.expiresAt <= this.now() && !entry.pins?.length && !entry.retained && (entry.migrationGraceUntil || 0) <= this.now(); }
  private serializeFile<T>(key: string, work: () => Promise<T>): Promise<T> {
    const task = (this.fileGates.get(key) || Promise.resolve()).then(work);
    const settled = task.then(() => {}, () => {});
    this.fileGates.set(key, settled);
    return task.finally(() => { if (this.fileGates.get(key) === settled) this.fileGates.delete(key); });
  }
  private sameFile(before: BigIntStats, after: BigIntStats) {
    return after.isFile() && (['dev', 'ino', 'size', 'mtimeNs', 'ctimeNs'] as const).every(key => before[key] === after[key]);
  }
  private async prune(ownedKey?: string) {
    let removed = false;
    for (const [key, transfer] of Object.entries(this.transfers)) if (transfer.data.expiresAt <= this.now()) {
      if (this.fileGates.has(key) && key !== ownedKey) continue;
      const boundary = path.resolve(this.directory, 'uploads') + path.sep;
      if (!path.resolve(transfer.data.path).startsWith(boundary)) throw new Error('Transfer path escaped its private directory.');
      if (!this.entries[key]) await unlink(transfer.data.path).catch(error => { if (error.code !== 'ENOENT') throw error; });
      delete this.transfers[key]; removed = true;
    }
    for (const [key, entry] of Object.entries(this.entries)) if (this.expired(entry)) {
      if (this.fileGates.has(key) && key !== ownedKey) continue;
      const boundary = path.resolve(this.directory, 'uploads') + path.sep;
      if (!path.resolve(entry.data.path).startsWith(boundary)) throw new Error('Attachment path escaped its private directory.');
      await unlink(entry.data.path).catch(error => { if (error.code !== 'ENOENT') throw error; }); delete this.entries[key]; removed = true;
    }
    return removed;
  }
  async expire() { await this.initialize(); return this.serialize(async () => { if (await this.prune()) await this.save(); }); }
  async upload(scope: string, input: { operationId: string; name: string; mimeType: string; dataBase64: string }): Promise<Attachment> {
    await this.initialize();
    const key = revision({ scope, operationId: input.operationId });
    return this.serializeFile(key, () => this.serialize(async () => {
      await this.prune(key);
      if (input.dataBase64.length > Math.ceil(MAX_ATTACHMENT_BYTES / 3) * 4 || input.dataBase64.length % 4 !== 0 || /[^A-Za-z0-9+/=]/.test(input.dataBase64)) throw new HttpError(400, 'invalid_attachment', 'Invalid attachment encoding.');
      const content = Buffer.from(input.dataBase64, 'base64');
      if (content.toString('base64') !== input.dataBase64) throw new HttpError(400, 'invalid_attachment', 'Invalid attachment encoding.');
      if (!content.length || content.length > MAX_ATTACHMENT_BYTES) throw new HttpError(413, 'attachment_too_large', 'Choose a nonempty file no larger than 2 MiB.');
      const hash = revision(input);
      if (this.transfers[key]) throw new HttpError(409, 'operation_conflict', 'This upload ID belongs to another file.');
      const previous = this.entries[key];
      if (previous) { if (previous.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This upload ID belongs to another file.'); await this.save(); const { path: _, ...publicData } = previous.data; return publicData; }
      const id = randomUUID(), name = input.name.replace(/[\u0000-\u001f\u007f]/g, '').replace(/[/\\]/g, '_').slice(0, 160) || 'attachment';
      const file = path.resolve(this.directory, 'uploads', id + '-' + name.replace(/[^a-zA-Z0-9._-]/g, '_'));
      const data: ResolvedAttachment = { id, name, mimeType: input.mimeType, size: content.length, expiresAt: this.now() + 86400000, path: file };
      await writeFile(file, content, { flag: 'wx', mode: 0o600 });
      this.entries[key] = { scope, hash, data }; await this.save();
      const { path: _, ...publicData } = data; return publicData;
    }));
  }
  private publicFile(data: ResolvedAttachment): Attachment { const { path: _, ...value } = data; return value; }
  async begin(scope: string, input: { operationId: string; name: string; mimeType: string; size: number | null }) {
    await this.initialize();
    const key = revision({ scope, operationId: input.operationId });
    return this.serializeFile(key, () => this.serialize(async () => {
      await this.prune(key);
      const hash = revision(input);
      const previous = this.entries[key], transfer = this.transfers[key];
      if (previous || transfer) {
        if ((previous || transfer)!.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This upload ID belongs to another file.');
        // A previous metadata write may have failed (for example, disk full).
        // Never acknowledge an in-memory-only transfer or completion receipt.
        await this.save();
        const data = (previous || transfer)!.data;
        const handle = await open(data.path, 'r');
        try { return { offset: (await handle.stat()).size, chunkBytes: UPLOAD_CHUNK_BYTES }; } finally { await handle.close(); }
      }
      const id = randomUUID(), name = input.name.replace(/[\u0000-\u001f\u007f]/g, '').replace(/[/\\]/g, '_').slice(0, 160) || 'attachment';
      const file = path.resolve(this.directory, 'uploads', id + '-' + name.replace(/[^a-zA-Z0-9._-]/g, '_'));
      await writeFile(file, '', { flag: 'wx', mode: 0o600 });
      this.transfers[key] = { scope, hash, expectedSize: input.size, data: { id, name, mimeType: input.mimeType, size: 0, expiresAt: this.now() + 86400000, path: file } };
      await this.save(); return { offset: 0, chunkBytes: UPLOAD_CHUNK_BYTES };
    }));
  }
  async append(scope: string, operationId: string, offset: number, dataBase64: string) {
    await this.initialize();
    if (dataBase64.length > Math.ceil(UPLOAD_CHUNK_BYTES / 3) * 4 || dataBase64.length % 4) throw new HttpError(400, 'invalid_attachment', 'Invalid file chunk.');
    const bytes = Buffer.from(dataBase64, 'base64');
    if (!bytes.length || bytes.length > UPLOAD_CHUNK_BYTES || bytes.toString('base64') !== dataBase64 || !Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(offset + bytes.length)) throw new HttpError(400, 'invalid_attachment', 'Invalid file chunk.');
    const key = revision({ scope, operationId });
    return this.serializeFile(key, async () => {
      const { transfer, previous } = await this.serialize(async () => {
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
        for (let written = overlap; written < bytes.length;) { const count = (await handle.write(bytes, written, bytes.length - written, offset + written)).bytesWritten; if (!count) throw new Error('Incomplete chunk write.'); written += count; }
        if (!previous) await handle.sync(); return { offset: Math.max(length, offset + bytes.length) };
      } finally { await handle.close(); }
    });
  }
  async complete(scope: string, operationId: string, size: number, digest: string): Promise<Attachment> {
    await this.initialize();
    const key = revision({ scope, operationId });
    return this.serializeFile(key, async () => {
      const selected = await this.serialize(async () => {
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
        return await this.serialize(async () => {
          if (this.transfers[key] !== transfer || revision(transfer) !== selected.revision) throw changed();
          if (transfer.data.expiresAt <= this.now()) throw new HttpError(404, 'upload_unavailable', 'This file transfer expired. Select the file again.');
          const after = await handle.stat({ bigint: true }), currentPath = await lstat(transfer.data.path, { bigint: true });
          if (!this.sameFile(before, after) || !this.sameFile(before, currentPath)) throw changed();
          const data = { ...transfer.data, size: length, expiresAt: this.now() + 86400000 };
          this.entries[key] = { scope, hash: transfer.hash, digest, data }; delete this.transfers[key];
          await this.save(); return this.publicFile(data);
        });
      } finally { await handle.close(); }
    });
  }
  async cancel(scope: string, operationId: string) {
    await this.initialize();
    const key = revision({ scope, operationId });
    return this.serializeFile(key, async () => {
      const transfer = await this.serialize(async () => this.entries[key] ? undefined : this.transfers[key]);
      if (transfer) await unlink(transfer.data.path).catch(error => { if (error.code !== 'ENOENT') throw error; });
      return this.serialize(async () => {
        if (transfer && this.transfers[key] === transfer) delete this.transfers[key];
        await this.save(); return { cancelled: true };
      });
    });
  }
  async resolve(scope: string, ids: string[]): Promise<ResolvedAttachment[]> {
    await this.initialize();
    return this.serialize(async () => {
      await this.prune(); await this.save();
      return ids.map(id => { const entry = Object.values(this.entries).find(e => e.scope === scope && e.data.id === id); if (!entry) throw new HttpError(404, 'attachment_unavailable', 'An attachment expired or belongs to another device. Select it again.'); return { ...entry.data }; });
    });
  }
}
