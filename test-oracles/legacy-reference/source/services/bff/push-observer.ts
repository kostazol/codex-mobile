import { DesktopStatus } from './codex/ipc.js';
import type { Adapter } from './domain.js';
import type { PushBridge, PushEvent } from './push.js';
import { digest } from '../push-relay/protocol.js';
import { randomUUID } from 'node:crypto';
import { confirmationPrefix } from './codex/pending-inputs.js';
type TurnState = { turnId?: string; status?: string };
type State = { requests?: unknown[]; resumeState?: string; threadRuntimeStatus?: { type?: string }; turns?: TurnState[]; turnHistory?: { history?: { entitiesByKey?: Record<string, TurnState> } } };
const turns = (state: State) => [...(state.turns ?? []), ...Object.values(state.turnHistory?.history?.entitiesByKey ?? {})];
export function pushTransition(threadId: string, queued: boolean, previous?: State, current?: State): PushEvent | null {
  if (!previous || !current || current.resumeState !== 'resumed') return null;
  if ((current.requests?.length ?? 0) > (previous.requests?.length ?? 0)) return { kind: 'input', threadId, eventId: randomUUID() };
  const currentTurns = turns(current), old = new Map(turns(previous).map(turn => [turn.turnId, turn.status]));
  const completed = currentTurns.find(turn => turn.turnId && turn.status === 'completed' && old.get(turn.turnId) === 'inProgress');
  if (!queued && !current.requests?.length && completed && !currentTurns.some(turn => turn.status === 'inProgress')) return { kind: 'completed', threadId, eventId: digest(`completed:${threadId}:${completed.turnId}`) };
  return null;
}
/** Own subscription lifetime, independent of Android foreground/cache eviction. */
export class PushObserver {
  private status = new DesktopStatus();
  private timer?: NodeJS.Timeout;
  private activePoll?: Promise<void>;
  private pendingEnqueues = new Set<Promise<void>>();
  private epoch?: string;
  private questions = new Map<string, Set<string>>();
  private completions = new Map<string, { event: PushEvent; previous: State; current: State; at: number; epoch?: string }>();
  private closed = false;
  constructor(private adapter: Pick<Adapter, 'identity' | 'list' | 'questions' | 'readSharedQueue'>, private bridge: Pick<PushBridge, 'hasTargets' | 'enqueue' | 'clearSource' | 'tick'>, private now = Date.now, private onFailure: () => void = () => {}, initialSource?: string) {
    this.epoch = initialSource;
    this.status.onPushState = (thread, previous, current) => {
      const epoch = this.epoch;
      if (this.closed || epoch === undefined) return;
      // Catalog/legacy queued flags are only hints. Check the actual native and
      // Desktop handoff queue after the completion has settled for one poll.
      const event = pushTransition(thread.id, false, previous, current);
      if (event?.kind === 'input') {
        this.completions.delete(thread.id);
        const enqueue = this.enqueue(epoch, { ...event, threadTitle: thread.title }).then(() => {}, this.onFailure)
          .finally(() => { this.pendingEnqueues.delete(enqueue); });
        this.pendingEnqueues.add(enqueue);
      } else if (event?.kind === 'completed') {
        if (this.completions.size < 32 || this.completions.has(thread.id)) this.completions.set(thread.id, { event: { ...event, threadTitle: thread.title }, previous: previous!, current: current!, at: this.now(), epoch });
      } else {
        const pending = this.completions.get(thread.id);
        if (pending && previous && current && pushTransition(thread.id, false, pending.previous, current)?.eventId === pending.event.eventId) pending.current = current;
        else this.completions.delete(thread.id);
      }
    };
  }
  private async sourceCurrent(epoch: string | undefined) {
    if (epoch === undefined || this.closed || this.epoch !== epoch) return false;
    const current = await this.adapter.identity();
    return !this.closed && this.epoch === epoch && current === epoch;
  }
  private enqueue(epoch: string | undefined, event: PushEvent) {
    return this.bridge.enqueue(event, undefined, () => this.sourceCurrent(epoch));
  }
  private async completed() {
    for (const [id, pending] of this.completions) {
      if (this.now() - pending.at < 5000) continue;
      if (this.now() - pending.at > 30000 || pending.epoch !== this.epoch || !this.adapter.readSharedQueue) { this.completions.delete(id); continue; }
      if (pending.current.threadRuntimeStatus?.type && pending.current.threadRuntimeStatus.type !== 'idle') continue;
      if (!this.status.isCurrentPushState(id, pending.current)) { this.completions.delete(id); continue; }
      try {
        const queue = await this.adapter.readSharedQueue(id);
        if (this.completions.get(id) !== pending || this.closed || !this.status.available || !this.bridge.hasTargets()) continue;
        if (queue.schemaVersion !== 1 || queue.threadId !== id || queue.source !== 'codex' || !Array.isArray(queue.items) || queue.truncated !== false || queue.legacyItems !== undefined && !Array.isArray(queue.legacyItems)) continue;
        // Any waiting/dispatching/paused/recovery row means work is not finished.
        if (queue.items.length || queue.legacyItems?.length) { this.completions.delete(id); continue; }
        if (await this.adapter.identity() !== pending.epoch || this.completions.get(id) !== pending || this.closed || !this.status.available || !this.bridge.hasTargets()) continue;
        if (pending.current.threadRuntimeStatus?.type && pending.current.threadRuntimeStatus.type !== 'idle') continue;
        if (!this.status.isCurrentPushState(id, pending.current)) { this.completions.delete(id); continue; }
        if (pushTransition(id, false, pending.previous, pending.current)?.eventId !== pending.event.eventId) { this.completions.delete(id); continue; }
        this.completions.delete(id); await this.enqueue(pending.epoch, pending.event);
      } catch { this.onFailure(); /* Unknown queue state cannot imply completion. */ }
    }
  }
  start() { this.timer = setInterval(() => { void this.tick(); }, 5000); this.timer.unref(); void this.tick(); }
  async tick() {
    if (this.activePoll || this.closed) return;
    this.activePoll = this.poll().finally(() => { this.activePoll = undefined; });
    await this.activePoll;
  }
  private async poll() {
    try {
      if (!this.bridge.hasTargets()) { this.status.close(); this.questions.clear(); this.completions.clear(); return; }
      const epoch = await this.adapter.identity();
      if (this.closed) return;
      if (this.epoch && this.epoch !== epoch) { this.status.close(); this.questions.clear(); this.completions.clear(); await this.bridge.clearSource(); }
      this.epoch = epoch;
      if (!this.status.available) this.completions.clear();
      await this.status.connect();
      if (this.closed) return;
      const page = await this.adapter.list();
      if (!await this.sourceCurrent(epoch)) return;
      for (const thread of [...page.priority, ...page.recent].slice(0, 24)) this.status.track(thread);
      this.status.refreshPushSubscriptions();
      for (const thread of this.status.observed().filter(row => row.phase === 'running' || row.phase === 'waiting').slice(0, 8)) {
        if (!this.adapter.questions) break;
        const value = await this.adapter.questions(thread.id);
        if (!await this.sourceCurrent(epoch)) return;
        // Native pending confirmations already notify through the IPC requests transition.
        const current = new Set(value.questions.filter(q => !q.answer && !q.id.startsWith(confirmationPrefix)).map(q => q.id)), old = this.questions.get(thread.id);
        if (current.size) this.completions.delete(thread.id);
        if (old) for (const id of current) {
          if (this.closed) return;
          if (!old.has(id)) await this.enqueue(epoch, { kind: 'input', threadId: thread.id, threadTitle: thread.title, eventId: digest(`question:${thread.id}:${id}`) });
        }
        this.questions.set(thread.id, current);
        if (this.questions.size > 64) this.questions.delete(this.questions.keys().next().value!);
      }
    } catch { if (!this.closed) this.onFailure(); }
    finally {
      if (!this.closed) {
        await this.completed().catch(this.onFailure);
        const epoch = this.epoch;
        if (!this.closed) await this.bridge.tick(() => this.sourceCurrent(epoch)).catch(this.onFailure);
      }
    }
  }
  async close() {
    this.closed = true;
    if (this.timer) clearInterval(this.timer);
    this.completions.clear();
    this.status.close();
    await Promise.allSettled([this.activePoll, ...this.pendingEnqueues]);
    this.status.close();
  }
}
