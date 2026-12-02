import { Worker } from 'node:worker_threads';
import path from 'node:path';

export type JournalKind = 'operations' | 'branches';
type Request = { action: 'get'; key: string } | { action: 'put'; rows: Record<string, unknown>; required: boolean } | { action: 'verify' };

/** Indexed cold receipts. SQLite work stays off the BFF event loop. */
export class JournalArchive {
  private worker?: Worker;
  private serial = 0;
  private pending = new Map<number, { resolve(value: unknown): void; reject(error: Error): void }>();
  constructor(private directory: string, private kind: JournalKind) {
    if (!['operations', 'branches'].includes(kind)) throw Error('Invalid journal archive kind.');
  }
  private start() {
    if (this.worker) return this.worker;
    const worker = new Worker(new URL('./journal-archive-worker.js', import.meta.url), { workerData: { file: path.join(this.directory, `${this.kind}.archive.sqlite`), kind: this.kind } });
    this.worker = worker;
    worker.on('message', (reply: { id: number; ok: boolean; value?: unknown }) => {
      const item = this.pending.get(reply.id); if (!item) return;
      this.pending.delete(reply.id);
      if (reply.ok) item.resolve(reply.value); else item.reject(Error('The private journal archive could not be verified or committed.'));
      if (!this.pending.size) worker.unref();
    });
    const failed = () => {
      if (this.worker !== worker) return;
      this.worker = undefined;
      for (const item of this.pending.values()) item.reject(Error('The private journal archive worker stopped before confirmation.'));
      this.pending.clear();
    };
    worker.on('error', failed); worker.on('exit', failed); worker.unref();
    return worker;
  }
  private request(value: Request): Promise<unknown> {
    const worker = this.start(), id = ++this.serial;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject }); worker.ref();
      try { worker.postMessage({ ...value, id }); }
      catch { this.pending.delete(id); if (!this.pending.size) worker.unref(); reject(Error('The private journal archive request could not be scheduled.')); }
    });
  }
  async get<T>(key: string): Promise<T | undefined> { return await this.request({ action: 'get', key }) as T | undefined; }
  async verify() { await this.request({ action: 'verify' }); }
  async put(rows: Record<string, unknown>, required: boolean) { await this.request({ action: 'put', rows, required }); }
  async close() {
    if (this.pending.size) throw Error('Cannot close an archive while it is in use.');
    const worker = this.worker; this.worker = undefined;
    if (worker) await worker.terminate();
  }
}
