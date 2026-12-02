import { LIMITS, type HistoryPage, type ThreadSummary } from '../../contracts/types.js';
import { bytes, type Adapter, HttpError } from './domain.js';
interface Entry { value?: HistoryPage; fetchedAt: number; touched: number; active: boolean; size: number }
export class TailCache {
  private entries = new Map<string, Entry>();
  private pending = new Map<string, Promise<HistoryPage>>();
  private generation = 0;
  constructor(private adapter: Adapter, private now = Date.now) {}
  get size() { return this.entries.size; }
  get totalBytes() { return [...this.entries.values()].reduce((n, e) => n + e.size, 0); }
  clear() { this.generation++; for (const id of this.entries.keys()) this.adapter.unwatch(id); this.entries.clear(); this.pending.clear(); }
  invalidate(id: string) { this.entries.delete(id); this.pending.delete(id); }
  async get(id: string, force = false): Promise<HistoryPage> {
    let entry = this.entries.get(id);
    if (!entry) {
      this.sweep();
      if (this.entries.size >= LIMITS.cacheEntries) {
        const oldest = [...this.entries].filter(([, e]) => !e.active).sort((a, b) => a[1].touched - b[1].touched)[0];
        if (!oldest) throw new HttpError(503, 'observation_limit', 'The PC is already observing its maximum number of active sessions.', true);
        this.entries.delete(oldest[0]); this.adapter.unwatch(oldest[0]);
      }
      entry = { fetchedAt: 0, touched: this.now(), active: false, size: 0 }; this.entries.set(id, entry);
    }
    entry.touched = this.now();
    if (!force && entry.value && this.now() - entry.fetchedAt < 2000) return entry.value;
    const inFlight = this.pending.get(id); if (inFlight) return inFlight;
    const epoch = this.generation, held = entry;
    const work = this.adapter.history(id).then(value => {
      if (bytes(value) > LIMITS.historyBytes) throw new HttpError(502, 'source_budget_exceeded', 'History projection exceeded its byte budget.');
      if (epoch === this.generation && this.entries.get(id) === held) {
        held.value = value; held.size = bytes(value); held.fetchedAt = this.now();
        if (this.totalBytes > LIMITS.cacheBytes) { this.entries.delete(id); throw new HttpError(503, 'cache_budget_exceeded', 'PC cache is full.', true); }
      }
      return value;
    }).finally(() => { if (this.pending.get(id) === work) this.pending.delete(id); });
    this.pending.set(id, work); return work;
  }
  async maintain(observed: ThreadSummary[]) {
    const active = new Set(observed.filter(t => t.phase === 'running' || t.phase === 'waiting' || t.queued).map(t => t.id));
    for (const [id, entry] of this.entries) {
      if (entry.active && !active.has(id)) entry.touched = this.now();
      entry.active = active.has(id);
    }
    await Promise.allSettled([...active].slice(0, LIMITS.cacheEntries).map(async id => {
      await this.get(id); const e = this.entries.get(id); if (e) e.active = true;
    }));
    this.sweep();
  }
  sweep() {
    for (const [id, e] of this.entries) if (!e.active && !this.pending.has(id) && this.now() - e.touched >= LIMITS.idleMs) { this.entries.delete(id); this.adapter.unwatch(id); }
  }
}
