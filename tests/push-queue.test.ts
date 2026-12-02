import test from 'node:test';
import assert from 'node:assert/strict';
import { PushObserver } from '#legacy-bff/push-observer';
import type { PushEvent } from '#legacy-bff/push';
import type { QueuePage, ThreadSummary } from '../contracts/types.js';

function fixture() {
  let now = 1000, epoch = 'source', targets = true;
  const thread: ThreadSummary = { id: 'chat', title: 'Synthetic project', updatedAt: 1, phase: 'running', queued: false, project: null };
  const events: PushEvent[] = []; let reads = 0;
  const empty = (): QueuePage => ({ schemaVersion: 1, threadId: thread.id, source: 'codex', items: [], truncated: false, revision: 'queue', observedAt: now });
  let read = async () => empty();
  const adapter = { identity: async () => epoch, list: async () => ({ priority: [thread], recent: [], nextCursor: null }), readSharedQueue: async () => { reads++; return read(); } };
  const observer = new PushObserver(adapter, { hasTargets: () => targets, enqueue: async event => { events.push(event); }, clearSource: async () => {}, tick: async () => {} }, () => now);
  const status = (observer as any).status;
  status.connect = async () => { status.available = true; }; status.track = () => {}; status.refreshPushSubscriptions = () => {}; status.observed = () => [thread];
  status.isCurrentPushState = () => true;
  const state = (turn: string, running: boolean, requests: unknown[] = []) => ({ resumeState: 'resumed', requests, threadRuntimeStatus: { type: running ? 'active' : 'idle' }, turns: [{ turnId: turn, status: running ? 'inProgress' : 'completed' }] });
  let previous: ReturnType<typeof state> | undefined;
  function emit(turn: string, running: boolean, requests: unknown[] = []) { const current = state(turn, running, requests); thread.phase = requests.length ? 'waiting' : running ? 'running' : 'idle'; status.onPushState(thread, previous, current); previous = current; }
  return { observer, events, thread, status, emit, empty, read: (value: typeof read) => { read = value; }, advance: (ms = 5001) => { now += ms; }, reads: () => reads,
    source: (value: string) => { epoch = value; }, targets: (value: boolean) => { targets = value; } };
}

test('queued messages suppress intermediate completion; only the final drained turn notifies', async () => {
  const f = fixture();
  try {
    await f.observer.tick(); f.emit('first', true); f.emit('first', false);
    assert.equal(f.events.length, 0, 'Completion must settle before queue verification');
    f.read(async () => ({ ...f.empty(), items: [{} as any] })); f.advance(); await f.observer.tick();
    assert.equal(f.events.length, 0, 'A stale false queued hint cannot bypass the native queue'); assert.equal(f.reads(), 1);
    f.read(async () => f.empty()); f.emit('second', true); f.emit('second', false); f.advance(); await f.observer.tick();
    assert.equal(f.events.length, 1); assert.equal(f.events[0]!.kind, 'completed'); assert.equal(f.events[0]!.threadTitle, f.thread.title);
    f.advance(); await f.observer.tick(); assert.equal(f.events.length, 1);
  } finally { f.observer.close(); }
});

test('Desktop handoff rows, incomplete queues and read failures never imply completion; input still notifies', async () => {
  const f = fixture();
  try {
    await f.observer.tick();
    for (const [i, read] of [async () => ({ ...f.empty(), items: [{} as any] }), async () => ({ ...f.empty(), legacyItems: [{} as any] }),
      async () => ({ ...f.empty(), truncated: true }), async () => ({ ...f.empty(), threadId: 'another-chat' }), async () => { throw Error('Queue offline'); }].entries()) {
      f.read(read); f.emit(`turn-${i}`, true); f.emit(`turn-${i}`, false); f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0);
    }
    f.emit('input', true); f.emit('input', true, [{}]);
    assert.equal(f.events.length, 1); assert.equal(f.events[0]!.kind, 'input');
    f.advance(); await f.observer.tick(); assert.equal(f.events.length, 1);
  } finally { f.observer.close(); }
});

test('handoff into another turn, source change and disconnect cancel delayed completion', async () => {
  const f = fixture();
  try {
    await f.observer.tick(); f.emit('first', true); f.emit('first', false); f.emit('next', true); f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0);
    f.emit('next', false); f.source('changed'); f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0);
    f.emit('third', true); f.emit('third', false); f.status.available = false; f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0);
    f.emit('fourth', true); f.emit('fourth', false); f.targets(false); f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0);
  } finally { f.observer.close(); }
});

test('a next turn starting while the queue read is pending cannot emit the old completion', async () => {
  const f = fixture(); let finish!: (value: QueuePage) => void;
  try {
    await f.observer.tick(); f.emit('first', true); f.emit('first', false);
    f.read(() => new Promise(resolve => { finish = resolve; })); f.advance(); const pending = f.observer.tick();
    for (let n = 0; !finish && n < 20; n++) await new Promise(resolve => setImmediate(resolve));
    assert.ok(finish, 'Completion verification must read the authoritative queue');
    f.emit('next', true); finish(f.empty()); await pending; assert.equal(f.events.length, 0);
  } finally { f.observer.close(); }
});

test('runtime idle may arrive after the completed turn patch without losing the final notification', async () => {
  const f = fixture();
  try {
    await f.observer.tick(); f.emit('last', true);
    const before = { resumeState: 'resumed', turns: [{ turnId: 'last', status: 'inProgress' }], requests: [] };
    const after = { ...before, turns: [{ turnId: 'last', status: 'completed' }], threadRuntimeStatus: { type: 'active' } };
    f.status.onPushState(f.thread, before, after); f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0); assert.equal(f.reads(), 0);
    f.status.onPushState(f.thread, after, { ...after, threadRuntimeStatus: { type: 'idle' } }); await f.observer.tick();
    assert.equal(f.events.length, 1); assert.equal(f.events[0]!.kind, 'completed');
  } finally { f.observer.close(); }
});

test('a transient unknown queue retries only the same idle completion and stale catalog flags do not replace the fresh queue', async () => {
  const f = fixture();
  try {
    await f.observer.tick(); f.thread.queued = true; f.emit('last', true); f.emit('last', false);
    f.read(async () => { throw Error('Offline'); }); f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0);
    f.read(async () => f.empty()); f.advance(); await f.observer.tick(); assert.equal(f.events.length, 1);
    f.emit('later', true); f.emit('later', false); f.read(async () => { throw Error('Offline'); }); f.advance(); await f.observer.tick();
    f.advance(30001); f.read(async () => f.empty()); await f.observer.tick(); assert.equal(f.events.length, 1, 'Expired completion is never replayed');
  } finally { f.observer.close(); }
});

test('a changed or lost subscription cannot authorize its earlier idle completion', async () => {
  const f = fixture();
  try {
    await f.observer.tick(); f.emit('last', true); f.emit('last', false);
    f.read(async () => { f.status.isCurrentPushState = () => false; return f.empty(); });
    f.advance(); await f.observer.tick(); assert.equal(f.events.length, 0);
  } finally { f.observer.close(); }
});

test('an unrelated question read failure does not hide a verified drained completion', async () => {
  const f = fixture();
  try {
    await f.observer.tick(); f.emit('last', true); f.emit('last', false);
    f.status.observed = () => [{ ...f.thread, id: 'unavailable', phase: 'waiting' }];
    (f.observer as any).adapter.questions = async () => { throw Error('Another session is unavailable'); };
    f.advance(); await f.observer.tick(); assert.equal(f.events.length, 1); assert.equal(f.events[0]!.kind, 'completed');
  } finally { f.observer.close(); }
});

