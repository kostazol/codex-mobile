import { Worker } from 'node:worker_threads';

export interface StorageIndexReport {
  available: boolean;
  metadataBytes: number | null;
  counts: Record<string, number> | null;
  archive: { available: boolean; referenced: boolean; records: number | null; bytes: number | null } | null;
  precisionClamped?: boolean;
  reason?: 'unreadable_metadata' | 'archive_unavailable' | 'diagnostics_unavailable';
}
export interface StorageIndexes {
  observedAt: number;
  journals: { operations: StorageIndexReport; branches: StorageIndexReport };
  uploads: StorageIndexReport;
  queueClaims: StorageIndexReport;
}
const unavailable = (): StorageIndexReport => ({ available: false, metadataBytes: null, counts: null, archive: null, reason: 'diagnostics_unavailable' });

/** One coalesced, bounded, read-only worker; no source RPC or store migrations. */
export class StorageDiagnostics {
  private active?: Promise<StorageIndexes>;
  private closed = false;
  constructor(private directory: string) {}
  read(): Promise<StorageIndexes> {
    if (this.active) return this.active;
    if (this.closed) return Promise.reject(Error('Storage diagnostics are closed.'));
    const worker = new Worker(new URL('./storage-diagnostics-worker.js', import.meta.url), { workerData: { directory: this.directory }, resourceLimits: { maxOldGenerationSizeMb: 128 } });
    const result = new Promise<StorageIndexes>(resolve => {
      const failed = () => resolve({ observedAt: Date.now(), journals: { operations: unavailable(), branches: unavailable() }, uploads: unavailable(), queueClaims: unavailable() });
      worker.once('message', resolve); worker.once('error', failed); worker.once('exit', failed);
    }).finally(async () => { await worker.terminate(); if (this.active === result) this.active = undefined; });
    this.active = result;
    return result;
  }
  async close() { this.closed = true; await this.active; }
}
