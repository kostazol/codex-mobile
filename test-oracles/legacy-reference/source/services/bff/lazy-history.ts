import { createHash } from 'node:crypto';
import type { HistoryGroup, HistoryPage, TimelineEvent, TimelinePage, Turn } from '../../contracts/types.js';
import { bytes, clip, HttpError, revision, type Adapter } from './domain.js';

type Entry = { epoch: string; threadId: string; turnId: string; fingerprint: string; at: number; root: TimelineEvent[]; groups: Map<string, TimelineEvent[]>; size: number; partial: boolean };
type Metadata = { epoch: string; threadId: string; turn: Turn };
const failure = () => new HttpError(503, 'history_index_unavailable', 'This history group could not be prepared. Open it to retry.', true);
export function workCategory(event: TimelineEvent): HistoryGroup['categories'][number] | null {
  if (event.kind !== 'activity' || event.activity.kind !== 'tool' || event.activity.status !== 'completed' || event.activity.image) return null;
  return ({ 'File changes': 'files', Terminal: 'commands', 'Web search': 'web' } as const)[event.activity.title as 'Terminal'] ?? null;
}
function liveCategory(event: TimelineEvent): HistoryGroup['categories'][number] | null {
  // Desktop groups ordinary tool types regardless of success. Outcomes remain
  // in the explicitly loaded children/details, not separate root-level rows.
  if (event.kind !== 'activity' || event.activity.kind !== 'tool' || event.activity.image) return null;
  return workCategory({ ...event, activity: { ...event.activity, status: 'completed' } }) ?? (event.activity.groupable ? 'tools' : null);
}
const persistent = (event: TimelineEvent) => event.kind === 'message' && (event.message.role === 'user' || Boolean(event.message.questions?.length || event.message.questionReplies?.length));

/** PC-only projection/index. It never executes, follows, resumes or reads raw RPC. */
export class LazyHistory {
  private entries = new Map<string, Entry>();
  private metadata = new Map<string, Metadata>();
  private inFlight = new Map<string, Promise<Entry>>();
  private generation = 0;
  private builders = 0;
  private waiters: (() => void)[] = [];
  readonly metrics = { builds: 0, sourcePages: 0, groupReads: 0, hits: 0 };
  constructor(private adapter: Adapter, private epoch: () => string, private options: { now?: () => number; maxPages?: number; maxEntryBytes?: number; maxCacheBytes?: number; ttlMs?: number } = {}) {}
  private now() { return this.options.now?.() ?? Date.now(); }
  private key(id: string, turnId: string) { return JSON.stringify([this.epoch(), id, turnId]); }
  private makeGroup(id: string, turnId: string, key: string, kind: HistoryGroup['kind'], count: number | null, categories: HistoryGroup['categories'] = [], partial = false, contents: unknown = 'pending'): TimelineEvent & { kind: 'group' } {
    const ref = createHash('sha256').update(JSON.stringify([this.epoch(), id, turnId, key, revision(contents)])).digest('hex');
    return { id: ref, kind: 'group', group: { id: ref, key, kind, count, partial, categories } };
  }
  clear() { this.generation++; this.entries.clear(); this.metadata.clear(); }
  private remember(id: string, turn: Turn) {
    const key = this.key(id, turn.id);
    this.metadata.delete(key); this.metadata.set(key, { epoch: this.epoch(), threadId: id, turn: { ...turn, outline: undefined } });
    while (this.metadata.size > 128) this.metadata.delete(this.metadata.keys().next().value!);
  }
  private async findTurn(id: string, turnId: string): Promise<Turn> {
    const known = this.metadata.get(this.key(id, turnId)); if (known?.turn.status === 'completed') return known.turn;
    const started = Date.now(), cursors = new Set<string>(); let cursor: string | undefined;
    for (let n = 0; n < 256 && Date.now() - started < 8000; n++) {
      const page = await this.adapter.history(id, cursor, { summaryOnly: true });
      if (page.threadId !== id || page.turns.length > 10 || bytes(page) > 131072) throw failure();
      page.turns.forEach(turn => this.remember(id, turn));
      const found = page.turns.find(turn => turn.id === turnId); if (found) return found;
      if (!page.nextCursor) break;
      if (cursors.has(page.nextCursor)) throw failure(); cursors.add(page.nextCursor); cursor = page.nextCursor;
    }
    throw new HttpError(404, 'turn_unavailable', 'The requested history turn is unavailable.');
  }
  private async getEntry(id: string, turn: Turn, active = false): Promise<Entry> {
    if (turn.status !== 'completed' && !active) throw new HttpError(409, 'group_changed', 'This turn is active. Refresh its history.', true);
    const key = this.key(id, turn.id), fingerprint = revision({ ...turn, outline: undefined });
    const cached = this.entries.get(key);
    if (cached && cached.fingerprint === fingerprint && this.now() - cached.at < (turn.status === 'completed' ? this.options.ttlMs ?? 600000 : 2000)) {
      this.entries.delete(key); this.entries.set(key, cached); this.metrics.hits++; return cached;
    }
    const workKey = JSON.stringify([key, fingerprint]), old = this.inFlight.get(workKey); if (old) return old;
    if (this.inFlight.size >= 32) throw failure();
    const epoch = this.epoch(), generation = this.generation;
    const task = (async () => {
      if (this.builders >= 2) await new Promise<void>(resolve => this.waiters.push(resolve));
      this.builders++;
      try {
        if (generation !== this.generation || epoch !== this.epoch()) throw new HttpError(409, 'source_changed', 'Refresh history after the source change.', true);
        const entry = await this.build(id, turn, fingerprint);
        if (generation !== this.generation || epoch !== this.epoch()) throw new HttpError(409, 'source_changed', 'Refresh history after the source change.', true);
        this.entries.delete(key); this.entries.set(key, entry);
        while (this.entries.size > 64 || [...this.entries.values()].reduce((sum, row) => sum + row.size, 0) > (this.options.maxCacheBytes ?? 32 * 1024 * 1024)) this.entries.delete(this.entries.keys().next().value!);
        return entry;
      } finally { this.builders--; this.waiters.shift()?.(); }
    })();
    this.inFlight.set(workKey, task);
    try { return await task; } finally { if (this.inFlight.get(workKey) === task) this.inFlight.delete(workKey); }
  }
  private async build(id: string, turn: Turn, fingerprint: string): Promise<Entry> {
    if (!this.adapter.events) throw failure();
    const started = Date.now(), cursors = new Set<string>(), seen = new Set<string>();
    let cursor: string | undefined, size = 0, partial = false, complete = false;
    const chunks: TimelineEvent[][] = [];
    this.metrics.builds++;
    for (let n = 0; n < (this.options.maxPages ?? 256) && Date.now() - started < 8000; n++) {
      const page = await this.adapter.events(id, turn.id, cursor); this.metrics.sourcePages++;
      if (page.threadId !== id || page.turnId !== turn.id || page.events.length > 60 || bytes(page) > 131072 || page.events.some(e => e.kind === 'group')) throw failure();
      size += bytes(page); if (size > (this.options.maxEntryBytes ?? 8 * 1024 * 1024)) throw failure();
      const older = page.events.filter(event => { if (seen.has(event.id)) return false; seen.add(event.id); return true; });
      chunks.push(older); partial ||= page.truncated;
      if (!page.olderCursor) { complete = true; break; }
      if (cursors.has(page.olderCursor)) throw failure(); cursors.add(page.olderCursor); cursor = page.olderCursor;
    }
    if (!complete) throw failure();
    const live = turn.status !== 'completed';
    // Desktop's lr(reasoning) returns null; the separate progress footer keeps
    // the current published headline. It must not split adjacent tool groups.
    const events = chunks.reverse().flat().filter(event => !live || event.kind !== 'activity' || event.activity.kind !== 'reasoning');
    const category = live ? liveCategory : workCategory;
    const groups = new Map<string, TimelineEvent[]>();
    const actions = (rows: TimelineEvent[]) => {
      const result: TimelineEvent[] = [];
      for (let i = 0; i < rows.length;) {
        if (!category(rows[i]!)) { result.push(rows[i++]!); continue; }
        let end = i + 1; while (end < rows.length && category(rows[end]!)) end++;
        const running = rows.slice(i, end).some(event => event.kind === 'activity' && event.activity.status === 'running');
        // Keep active singletons lazy too: Desktop's standalone summary still
        // does not require sending a command preview into the closed outline.
        if (end - i === 1 && !running && !live) result.push(rows[i]!);
        else {
          const members = rows.slice(i, end), categories = [...new Set(members.map(category).filter((v): v is HistoryGroup['categories'][number] => v != null))];
          const group = this.makeGroup(id, turn.id, `work:${turn.id}:${(live ? members[0] : members.at(-1))!.id}`, 'actions', members.length, categories, partial, members);
          if (live) group.group.running = running;
          groups.set(group.id, members); result.push(group);
        }
        i = end;
      }
      return result;
    };
    const final = events.length - 1;
    const hasFinal = !live && events[final]?.kind === 'message' && (events[final] as TimelineEvent & { kind: 'message' }).message.role === 'assistant';
    const foldable = hasFinal ? events.map((event, i) => i < final && !persistent(event) ? i : -1).filter(i => i >= 0) : [];
    let root: TimelineEvent[];
    if (!foldable.length) root = actions(events);
    else {
      const start = foldable[0]!;
      const outer = this.makeGroup(id, turn.id, `previous:${turn.id}:${events[final]!.id}`, 'work', foldable.length, [], partial, events.slice(start, final));
      groups.set(outer.id, actions(events.slice(start, final)));
      root = [...events.slice(0, start), outer, ...events.slice(start, final).filter(persistent).map(event => ({ ...event, foldedBy: outer.id })), events[final]!];
    }
    return { epoch: this.epoch(), threadId: id, turnId: turn.id, fingerprint, at: this.now(), root, groups, size: bytes({ root, groups: [...groups] }), partial };
  }
  private response(entry: Entry, nodes: TimelineEvent[], cursor?: string, groupId?: string): TimelinePage {
    const contentRevision = revision(nodes); let end = nodes.length;
    if (cursor) {
      try {
        const value = JSON.parse(Buffer.from(cursor, 'base64url').toString());
        if (value.epoch !== entry.epoch || value.thread !== entry.threadId || value.turn !== entry.turnId || value.group !== (groupId ?? '') || value.revision !== contentRevision || !Number.isInteger(value.end) || value.end < 1 || value.end > nodes.length) throw new Error();
        end = value.end;
      } catch { throw new HttpError(409, 'group_changed', 'This history group changed. Reload it.', true); }
    }
    let start = end, used = 2;
    const nodeLimit = groupId ? 512 : 60;
    while (start > 0 && end - start < nodeLimit) {
      const size = bytes(nodes[start - 1]) + (start < end ? 1 : 0);
      if (used + size > 120000 && start < end) break;
      used += size; start--;
    }
    const events = structuredClone(nodes.slice(start, end)); let shortened = false;
    // One unusually large persistent message must not make the entire page unreadable.
    while (bytes(events) > 120000) {
      let changed = false;
      for (const event of events) if (event.kind === 'message' && Buffer.byteLength(event.message.text) > 128) {
        event.message.text = clip(event.message.text, Math.floor(Buffer.byteLength(event.message.text) / 2)).text; event.message.truncated = true; changed = shortened = true;
      }
      if (!changed) throw failure();
    }
    const olderCursor = start ? Buffer.from(JSON.stringify({ epoch: entry.epoch, thread: entry.threadId, turn: entry.turnId, group: groupId ?? '', revision: contentRevision, end: start })).toString('base64url') : null;
    const data = { schemaVersion: 1 as const, threadId: entry.threadId, turnId: entry.turnId, events, olderCursor, truncated: entry.partial || shortened, grouped: true, ...(groupId ? { groupId } : {}) };
    return { ...data, revision: revision(data), observedAt: entry.at };
  }
  async outline(id: string, turnId: string, cursor?: string, active = false) {
    const entry = await this.getEntry(id, await this.findTurn(id, turnId), active); return this.response(entry, entry.root, cursor);
  }
  async group(id: string, turnId: string, groupId: string, cursor?: string) {
    this.metrics.groupReads++;
    const entry = await this.getEntry(id, await this.findTurn(id, turnId), true), nodes = entry.groups.get(groupId);
    if (!nodes) throw new HttpError(409, 'group_changed', 'This history group changed. Refresh its outline.', true);
    return this.response(entry, nodes, cursor, groupId);
  }
  async history(id: string, cursor?: string, active = false): Promise<HistoryPage> {
    const epoch = this.epoch(), generation = this.generation;
    const source = await this.adapter.history(id, cursor, { summaryOnly: true });
    if (source.threadId !== id || source.turns.length > 10 || bytes(source) > 131072) throw failure();
    source.turns.forEach(turn => this.remember(id, turn));
    const deadline = Date.now() + 4500;
    const turns = await Promise.all(source.turns.map(async turn => {
      if (turn.status !== 'completed' && !active) return turn;
      let outline: TimelinePage;
      try {
        let timer: ReturnType<typeof setTimeout> | undefined;
        const entry = await Promise.race([this.getEntry(id, turn, active), new Promise<never>((_, reject) => { timer = setTimeout(() => reject(failure()), Math.max(0, deadline - Date.now())); })]).finally(() => { if (timer) clearTimeout(timer); });
        outline = this.response(entry, entry.root);
      }
      catch (error) {
        if (generation !== this.generation || epoch !== this.epoch()) throw error;
        const final = turn.messages.at(-1), visible = turn.messages.filter(message => message.role === 'user' || message.questions?.length || message.questionReplies?.length || message === final);
        const live = turn.status !== 'completed';
        const outer = this.makeGroup(id, turn.id, live ? `work:${turn.id}:unavailable` : `previous:${turn.id}:${final?.id ?? 'unknown'}`, live ? 'actions' : 'work', null, [], true);
        const root: TimelineEvent[] = visible.map(message => ({ id: message.id, kind: 'message' as const, message })); root.splice(Math.max(0, root.length - 1), 0, outer);
        const data = { schemaVersion: 1 as const, threadId: id, turnId: turn.id, events: root, olderCursor: null, truncated: true, grouped: true };
        outline = { ...data, revision: revision(data), observedAt: this.now() };
      }
      const messages = outline.events.flatMap(event => event.kind === 'message' ? [event.message] : []);
      return { ...turn, messages: messages.slice(-4), activity: [], activityTruncated: false, outline };
    }));
    if (generation !== this.generation || epoch !== this.epoch()) throw new HttpError(409, 'source_changed', 'Refresh history after the source change.', true);
    const data = { ...source, turns };
    // Budget the complete history envelope too, without silently losing turn IDs.
    for (const turn of turns) if (turn.outline) while (bytes(data) > 128000) {
      let changed = false;
      for (const event of turn.outline.events) if (event.kind === 'message' && Buffer.byteLength(event.message.text) > 128) {
        event.message.text = clip(event.message.text, Math.floor(Buffer.byteLength(event.message.text) / 2)).text; event.message.truncated = true; changed = true;
      }
      if (!changed) break;
      turn.outline.truncated = true; turn.outline.revision = revision({ events: turn.outline.events, olderCursor: turn.outline.olderCursor, grouped: true });
    }
    if (bytes(data) > 131072) throw failure();
    return { ...data, revision: revision({ id, turns, nextCursor: source.nextCursor }), observedAt: this.now() };
  }
}
