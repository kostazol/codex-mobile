import path from 'node:path';
import { mkdir, readFile, rename, stat, writeFile } from 'node:fs/promises';
import type { Attachment, MessageRequest, QueueItem, QueueMutation, QueuePage } from '../../contracts/types.js';
import { bytes, HttpError, revision } from './domain.js';

interface Row { scope: string; threadId: string; item: QueueItem }
interface Data { schema: 1; rows: Row[]; receipts: Record<string, string>; paused?: string[] }
export interface QueueHost {
  authorized(scope: string): Promise<boolean>;
  idle(threadId: string): Promise<boolean>;
  send(scope: string, threadId: string, message: MessageRequest): Promise<void>;
}
/** Separate PC queue. Never writes the Desktop's full-state queue protocol. */
export class MobileQueue {
  private data: Data = { schema: 1, rows: [], receipts: {} };
  private ready?: Promise<void>;
  private gate = Promise.resolve();
  // Revocation may erase a private row while its owner request is still pending.
  private activeThreads = new Set<string>();
  private ticking = false;
  private nextThread = 0;
  constructor(private directory: string, private host: QueueHost, private now = Date.now) {}
  /** Keep instructions and receipts, but require explicit resume after source changes. */
  async pauseAll() {
    await this.initialize();
    await this.serial(async () => {
      const data = structuredClone(this.data);
      const paused = new Set(data.paused || []);
      for (const row of data.rows) paused.add(revision({ scope: row.scope, threadId: row.threadId }));
      if (paused.size !== (data.paused || []).length) { data.paused = [...paused]; await this.commit(data); }
    });
  }
  private async initialize() {
    return this.ready ??= (async () => {
      await mkdir(this.directory, { recursive: true, mode: 0o700 });
      try {
        const file = path.join(this.directory, 'mobile-queue.json');
        if ((await stat(file)).size > 4194304) throw new Error('Mobile queue exceeds its disk budget.');
        const data: Data = JSON.parse(await readFile(file, 'utf8'));
        if (data.schema !== 1 || !Array.isArray(data.rows) || !data.receipts) throw new Error('Unsupported mobile queue schema.');
        // Reservation may have reached the owner before the process stopped.
        for (const row of data.rows) if (row.item.state === 'dispatching') { row.item.state = 'uncertain'; row.item.error = 'Delivery could not be confirmed. Check this chat in Desktop before removing this entry.'; }
        await this.commit(data);
      } catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    })();
  }
  private async commit(data: Data) {
    if (bytes(data) > 4194304) throw new HttpError(507, 'queue_full', 'The mobile queue storage is full.');
    const file = path.join(this.directory, 'mobile-queue.json');
    await writeFile(file + '.tmp', JSON.stringify(data), { mode: 0o600 });
    await rename(file + '.tmp', file); this.data = data;
  }
  private serial<T>(work: () => Promise<T>): Promise<T> { const task = this.gate.then(work); this.gate = task.then(() => {}, () => {}); return task; }
  private claimed(threadId: string) { return this.activeThreads.has(threadId) || this.data.rows.some(row => row.threadId === threadId && row.item.state === 'dispatching'); }
  private snapshot(scope: string, threadId: string, data = this.data): QueuePage {
    const items = data.rows.filter(r => r.scope === scope && r.threadId === threadId).map(r => ({ ...structuredClone(r.item), canSendNow: r.item.state === 'queued' || r.item.state === 'failed' }));
    const paused = data.paused?.includes(revision({ scope, threadId })) === true;
    return { schemaVersion: 1, threadId, items, source: 'mobile-pc', paused, revision: revision({ threadId, items, paused }), observedAt: this.now() };
  }
  async pauseThread(scope: string, threadId: string, admit?: () => Promise<void>) {
    await this.initialize();
    await this.serial(async () => {
      if (admit) await admit();
      const data = structuredClone(this.data);
      data.paused = [...new Set([...(data.paused || []), ...data.rows.filter(r => r.scope === scope && r.threadId === threadId).map(r => revision({ scope, threadId }))])];
      await this.commit(data);
    });
  }
  async page(scope: string, threadId: string) { await this.initialize(); return this.serial(async () => this.snapshot(scope, threadId)); }
  /** Claim an empty, unpaused lane without publishing a waiting queue row. */
  async dispatchIfEmpty(scope: string, threadId: string, work: () => Promise<void>, admit?: () => Promise<void>): Promise<boolean> {
    await this.initialize();
    const claimed = await this.serial(async () => {
      if (admit) await admit();
      if (this.claimed(threadId) || this.data.rows.some(r => r.threadId === threadId) || this.snapshot(scope, threadId).paused) return false;
      this.activeThreads.add(threadId); return true;
    });
    if (!claimed) return false;
    try { await work(); return true; } finally { this.activeThreads.delete(threadId); }
  }
  /** Recovery is explicit; the legacy worker is disabled when native queues exist. */
  async recover(scope: string, threadId: string, itemId: string, work: (item: QueueItem) => Promise<void>, expectedRevision?: string, admit?: () => Promise<void>) {
    await this.initialize();
    const item = await this.serial(async () => {
      if (admit) await admit();
      if (expectedRevision !== undefined && expectedRevision !== this.snapshot(scope, threadId).revision) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh before sending.');
      const data = structuredClone(this.data), row = data.rows.find(r => r.scope === scope && r.threadId === threadId && r.item.id === itemId);
      if (!row) throw new HttpError(404, 'queue_item_missing', 'This saved message is no longer available.');
      if (row.item.state !== 'queued' && row.item.state !== 'failed') throw new HttpError(409, 'queue_busy', 'Review the previous delivery before moving this saved message.');
      if (this.claimed(threadId)) throw new HttpError(409, 'queue_busy', 'Another queued message is being submitted in this chat. Wait for its acknowledgement.');
      row.item.state = 'dispatching'; row.item.error = null; await this.commit(data); this.activeThreads.add(threadId); return structuredClone(row.item);
    });
    let failure: unknown;
    try { await work(item); } catch (error) { failure = error; }
    await this.serial(async () => {
      try {
        const data = structuredClone(this.data), index = data.rows.findIndex(r => r.scope === scope && r.threadId === threadId && r.item.id === itemId);
        if (index < 0) return;
        if (!failure) data.rows.splice(index, 1);
        else { data.rows[index]!.item.state = failure instanceof HttpError && failure.code !== 'command_outcome_unknown' ? 'failed' : 'uncertain'; data.rows[index]!.item.error = failure instanceof HttpError ? failure.message : 'Delivery could not be confirmed. Check Desktop before another attempt.'; }
        await this.commit(data);
      } finally { this.activeThreads.delete(threadId); }
    });
    if (failure) throw failure;
  }
  private receipt(data: Data, scope: string, operationId: string, payload: unknown) {
    const key = revision({ scope, operationId }), hash = revision(payload), previous = data.receipts[key];
    if (previous) { if (previous !== hash) throw new HttpError(409, 'operation_conflict', 'This operation ID belongs to a different request.'); return true; }
    if (Object.keys(data.receipts).length >= 10000) throw new HttpError(507, 'queue_full', 'The queue receipt journal is full.');
    data.receipts[key] = hash; return false;
  }
  async enqueue(scope: string, threadId: string, message: MessageRequest, attachments: Attachment[], admit?: () => Promise<void>) {
    await this.initialize();
    return this.serial(async () => {
      if (admit) await admit();
      const data = structuredClone(this.data);
      if (this.receipt(data, scope, message.operationId, { kind: 'enqueue', threadId, message })) return;
      const owned = data.rows.filter(r => r.scope === scope), threads = new Set(owned.map(r => r.threadId));
      if (owned.filter(r => r.threadId === threadId).length >= 20 || (!threads.has(threadId) && threads.size >= 8)) throw new HttpError(409, 'queue_full', 'The mobile queue is full. Remove an entry first.');
      data.rows.push({ scope, threadId, item: { id: message.operationId, message: structuredClone(message), attachments, state: 'queued', error: null, createdAt: this.now() } });
      if (bytes(this.snapshot(scope, threadId, data)) > 131072 || bytes(data.rows) > 1048576) throw new HttpError(413, 'queue_full', 'The mobile queue reached its byte limit. Shorten or remove a message.');
      await this.commit(data);
    });
  }
  async mutate(scope: string, threadId: string, request: QueueMutation, admit?: () => Promise<void>) {
    await this.initialize();
    return this.serial(async () => {
      if (admit) await admit();
      const data = structuredClone(this.data);
      if (this.receipt(data, scope, request.operationId, { threadId, ...request })) return this.snapshot(scope, threadId);
      if (request.expectedRevision !== this.snapshot(scope, threadId).revision) throw new HttpError(409, 'queue_conflict', 'The queue changed. Refresh it before editing.');
      if (request.action === 'pause' || request.action === 'resume') {
        const key = revision({ scope, threadId });
        data.paused = (data.paused || []).filter(k => k !== key);
        if (request.action === 'pause') data.paused.push(key);
        await this.commit(data); return this.snapshot(scope, threadId);
      }
      const index = data.rows.findIndex(r => r.scope === scope && r.threadId === threadId && r.item.id === request.itemId), row = data.rows[index];
      if (!row) throw new HttpError(404, 'queue_item_missing', 'This message has already left the mobile queue.');
      if (row.item.state === 'dispatching' || (row.item.state !== 'queued' && request.action !== 'remove')) throw new HttpError(409, 'queue_busy', 'This entry cannot be edited after a dispatch attempt.');
      if (request.action === 'remove') data.rows.splice(index, 1);
      else if (request.action === 'edit') {
        if (request.text === undefined || (!request.text.trim() && !row.item.message.attachmentIds.length)) throw new HttpError(400, 'empty_message', 'Write a message or keep an attachment.');
        row.item.message.text = request.text;
      } else {
        const owned = data.rows.filter(r => r.scope === scope && r.threadId === threadId);
        if (request.index === undefined || request.index < 0 || request.index >= owned.length) throw new HttpError(400, 'invalid_position', 'Choose an existing queue position.');
        owned.splice(owned.indexOf(row), 1); owned.splice(request.index, 0, row);
        let at = 0; data.rows = data.rows.map(r => r.scope === scope && r.threadId === threadId ? owned[at++]! : r);
      }
      if (bytes(this.snapshot(scope, threadId, data)) > 131072 || bytes(data.rows) > 1048576) throw new HttpError(413, 'queue_full', 'The mobile queue reached its byte limit.');
      await this.commit(data); return this.snapshot(scope, threadId);
    });
  }
  async tick(acceptDispatch = () => true) {
    if (this.ticking) return; this.ticking = true;
    try {
      await this.initialize();
      const scopes = [...new Set(this.data.rows.map(r => r.scope))], allowed = new Set<string>();
      for (const scope of scopes) if (await this.host.authorized(scope)) allowed.add(scope);
      const denied = new Set(scopes.filter(scope => !allowed.has(scope)));
      await this.serial(async () => { const data = structuredClone(this.data); data.rows = data.rows.filter(r => !denied.has(r.scope)); if (data.rows.length !== this.data.rows.length) await this.commit(data); });
      const allThreads = [...new Set(this.data.rows.map(r => r.threadId))];
      const start = this.nextThread % Math.max(1, allThreads.length);
      const threads = [...allThreads.slice(start), ...allThreads.slice(0, start)].slice(0, 8);
      this.nextThread = (start + threads.length) % Math.max(1, allThreads.length);
      for (const threadId of threads) {
        if (!acceptDispatch()) break;
        const head = this.data.rows.find(r => r.threadId === threadId);
        if (!head || head.item.state !== 'queued' || this.snapshot(head.scope, threadId).paused) continue;
        try { if (!await this.host.idle(threadId)) continue; } catch { continue; }
        const claimed = await this.serial(async () => {
          if (!acceptDispatch()) return undefined;
          // An edit may have reordered or removed this entry during owner lookup.
          const current = this.data.rows.find(r => r.threadId === threadId);
          if (!current || current.item.state !== 'queued' || this.claimed(threadId) || this.snapshot(current.scope, threadId).paused || revision(current) !== revision(head)) return undefined;
          const data = structuredClone(this.data), row = data.rows.find(r => r.threadId === threadId)!;
          row.item.state = 'dispatching'; await this.commit(data); this.activeThreads.add(threadId); return structuredClone(row);
        });
        if (!claimed) continue;
        let state: QueueItem['state'] | 'sent' = 'uncertain', error: string | null = 'Delivery could not be confirmed. Check this chat in Desktop before removing this entry.';
        try {
          if (!await this.host.authorized(claimed.scope)) throw new HttpError(401, 'unauthorized', 'This device is no longer authorized.');
          await this.host.send(claimed.scope, threadId, claimed.item.message); state = 'sent'; error = null;
        } catch (failure) {
          if (failure instanceof HttpError && failure.code === 'queue_waiting') { state = 'queued'; error = null; }
          else if (failure instanceof HttpError && failure.code !== 'command_outcome_unknown') { state = 'failed'; error = failure.message; }
        }
        await this.serial(async () => {
          try {
            const data = structuredClone(this.data), index = data.rows.findIndex(r => r.scope === claimed.scope && r.item.id === claimed.item.id);
            if (index < 0) return;
            if (state === 'sent') data.rows.splice(index, 1);
            else { data.rows[index]!.item.state = state; data.rows[index]!.item.error = error; }
            await this.commit(data);
          } finally { this.activeThreads.delete(threadId); }
        });
      }
    } finally { this.ticking = false; }
  }
}
