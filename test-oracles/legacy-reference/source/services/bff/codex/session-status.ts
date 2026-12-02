import type { Phase, ThreadSummary } from '../../../contracts/types.js';
import type { ReadRpc } from './rpc.js';
import { tokenUsageFields } from './usage.js';

export interface ObservationStatus {
  tokenUsage?(thread: ThreadSummary): Promise<unknown>;
  bytesReceived: number; projectionPeakBytes: number;
  connect(): Promise<void>; track(thread: ThreadSummary): void;
  observed(): ThreadSummary[]; unwatch(id: string): void; close(): void;
}
export function serverPhase(thread: any): Phase {
  return thread?.status?.type === 'idle' ? 'idle' : thread?.status?.type === 'active'
    ? (thread.status.activeFlags?.some((flag: string) => /waiting|approval/i.test(flag)) ? 'waiting' : 'running') : 'unknown';
}
/** Server observations only. No Desktop IPC, owner discovery or window lifecycle. */
export class SessionStatus implements ObservationStatus {
  private usage = new Map<string, unknown>();
  async tokenUsage(_thread: ThreadSummary) { return this.usage.get(_thread.id) ?? null; }
  updateTokenUsage(id: string, value: unknown) { if (this.usage.has(id) || this.usage.size < 32) this.usage.set(id, tokenUsageFields(value)); }
  bytesReceived = 0; projectionPeakBytes = 0;
  private threads = new Map<string, ThreadSummary>();
  private reading = new Set<string>();
  private rpc?: ReadRpc;
  bind(rpc: ReadRpc) { this.rpc = rpc; }
  async connect() {}
  track(thread: ThreadSummary) {
    if (!this.threads.has(thread.id) && this.threads.size >= 32) return;
    this.threads.set(thread.id, { ...thread });
    if (this.reading.has(thread.id) || !this.rpc) return;
    this.reading.add(thread.id);
    void this.rpc.request('thread/read', { threadId: thread.id, includeTurns: false })
      .then(result => this.update(result.thread)).catch(() => {})
      .finally(() => this.reading.delete(thread.id));
  }
  update(thread: any) {
    if (!thread || typeof thread.id !== 'string') return;
    const old = this.threads.get(thread.id);
    if (!old && this.threads.size >= 32) return;
    this.threads.set(thread.id, { id: thread.id, title: old?.title ?? String(thread.name || 'Chat').slice(0, 160), updatedAt: thread.updatedAt ? thread.updatedAt * 1000 : old?.updatedAt ?? 0, phase: serverPhase(thread), queued: old?.queued ?? false, project: old?.project ?? null });
  }
  observed() { return [...this.threads.values()].map(thread => ({ ...thread })); }
  unwatch(id: string) { this.threads.delete(id); this.usage.delete(id); }
  close() { this.threads.clear(); this.usage.clear(); }
}
