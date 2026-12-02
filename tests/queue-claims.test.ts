import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { QueueClaims } from '#legacy-bff/queue-claims';
import { SharedQueue, type SharedQueueHost } from '#legacy-bff/shared-queue';
import { MobileQueue } from '#legacy-bff/queue';
import { CommandJournal } from '#legacy-bff/composer';
import { bytes, HttpError, revision, type NativeQueueItem } from '#legacy-bff/domain';
import type { MessageRequest, QueuePage } from '../contracts/types.js';

const scope = 'synthetic-account:device-a', thread = 'synthetic-thread';
const refused = () => new HttpError(409, 'desktop_owner_unavailable', 'Synthetic owner refusal before dispatch.');
const unknown = () => new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement.');
const errorCode = (code: string) => (error: unknown) => error instanceof HttpError && error.code === code;
const native = (): NativeQueueItem => ({ id: randomUUID(), clientUserMessageId: randomUUID(), input: [
  { type: 'text', text: 'Synthetic rich input ' + 'x'.repeat(6000), text_elements: [{ start: 0, end: 9 }] },
  { type: 'mention', name: 'Fixture', path: 'fixture://synthetic-document' },
  { type: 'image', url: 'data:image/png;base64,c3ludGhldGlj' },
] });
const deferred = () => { let resolve!: () => void; const promise = new Promise<void>(done => { resolve = done; }); return { promise, resolve }; };

test('a fresh identity reconciliation unlocks an absent claimed message without dispatching it', () => fixture(async (directory, claims) => {
  const item = native(), operationId = randomUUID();
  await assert.rejects(claims.execute(scope, thread, operationId, async hooks => { await hooks.reserve(item); await hooks.claimed(); throw unknown(); }));
  const file = path.join(directory, 'queue-claims.json');
  const data = JSON.parse(await readFile(file, 'utf8')); Object.values<any>(data.rows)[0].createdAt -= 120000;
  await import('node:fs/promises').then(fs => fs.writeFile(file, JSON.stringify(data)));
  const shared = new SharedQueue(new MobileQueue(directory, { authorized: async () => true, idle: async () => false, send: async () => { throw Error('No dispatch'); } }), new CommandJournal(directory), new QueueClaims(directory));
  const host: SharedQueueHost & { reconcile: (...args: any[]) => Promise<string> } = {
    authorize: async () => {}, read: async () => ({ schemaVersion: 1, threadId: thread, source: 'codex', items: [], revision: 'empty', observedAt: Date.now() }),
    mutate: async () => { throw Error('No mutation during reconciliation'); }, recover: async () => { throw Error('No replay'); }, reconcile: async () => 'absent',
  };
  const page = await shared.page(scope, thread, host);
  assert.equal(page.legacyItems?.[0]?.state, 'queued');
  assert.equal(page.legacyItems?.[0]?.canSendNow, true);
}));

test('an incomplete pre-dispatch verification is a known refusal and retries after five seconds without a send loop', t => fixture(async (directory, claims) => {
  let now = Date.now(); t.mock.method(Date, 'now', () => now);
  const item = native(), originalOperation = randomUUID();
  await assert.rejects(claims.execute(scope, thread, originalOperation, async hooks => { await hooks.reserve(item); await hooks.claimed(); throw refused(); }, 20, 'source-a'));
  const restored = new QueueClaims(directory), sent: NativeQueueItem[] = [];
  let evidence: 'unknown' | 'absent' = 'unknown';
  const host: SharedQueueHost = {
    sourceEpoch: 'source-a', authorize: async () => {},
    read: async () => ({ schemaVersion: 1, threadId: thread, source: 'codex', items: [], revision: 'empty', observedAt: now }),
    mutate: async () => { throw Error('No native mutation'); }, recover: async () => { throw Error('Not a legacy message'); },
    reconcile: async () => evidence, recoverClaim: async (_id, saved) => { sent.push(structuredClone(saved)); },
  };
  const shared = new SharedQueue(new MobileQueue(directory, { authorized: async () => true, idle: async () => false, send: async () => {} }), new CommandJournal(directory), restored);
  const before = await shared.page(scope, thread, host), itemId = before.legacyItems![0]!.id;
  await assert.rejects(shared.mutate(scope, thread, { operationId: randomUUID(), expectedRevision: before.revision, action: 'send_saved_now', itemId }, host), errorCode('queue_conflict'));
  assert.equal(sent.length, 0, 'Verification failure happened before dispatch');
  assert.equal((await restored.page(scope, thread, 'source-a'))[0]!.state, 'uncertain');
  evidence = 'absent'; now += 6000;
  const ready = await shared.page(scope, thread, host);
  assert.equal(ready.legacyItems![0]!.canSendNow, true, 'A read-only failure must not add a sixty-second dispatch quarantine');
  const request = { operationId: randomUUID(), expectedRevision: ready.revision, action: 'send_saved_now' as const, itemId };
  await shared.mutate(scope, thread, request, host); await shared.mutate(scope, thread, request, host);
  assert.equal(sent.length, 1); assert.deepEqual(sent[0]!.input, item.input);
  assert.equal((await shared.page(scope, thread, host)).legacyItems?.length, 0);
}));

test('a verified receipt resolves the original uncertain queue command on exact retry without repeating its claim', t => fixture(async (directory, claims) => {
  let now = Date.now(); t.mock.method(Date, 'now', () => now);
  const item = native(); let present = true, calls = 0;
  let evidence: 'unknown' | 'delivered' = 'unknown';
  const host: SharedQueueHost = {
    sourceEpoch: 'source-a', authorize: async () => {},
    read: async () => ({ schemaVersion: 1, threadId: thread, source: 'codex', items: present ? [{ id: item.id, message: { operationId: item.clientUserMessageId, text: 'Synthetic', model: null, effort: null, pluginIds: [], attachmentIds: [] }, attachments: [], state: 'queued', error: null, createdAt: 0, canSendNow: true }] : [], revision: present ? 'present' : 'empty', observedAt: now }),
    mutate: async () => { throw Error('Not a native mutation'); }, recover: async () => { throw Error('No replay'); }, reconcile: async () => evidence,
    claim: async (_id, _itemId, hooks) => { calls++; await hooks.reserve(item); present = false; await hooks.claimed(); throw unknown(); },
  };
  const shared = new SharedQueue(new MobileQueue(directory, { authorized: async () => true, idle: async () => false, send: async () => {} }), new CommandJournal(directory), claims);
  const page = await shared.page(scope, thread, host);
  const request = { operationId: randomUUID(), expectedRevision: page.revision, itemId: item.id, action: 'send_now' as const };
  await assert.rejects(shared.mutate(scope, thread, request, host), errorCode('command_outcome_unknown'));
  now += 120000; evidence = 'delivered';
  const resolved = await shared.mutate(scope, thread, request, host);
  assert.equal(calls, 1); assert.equal(resolved.legacyItems?.length, 0);
  assert.ok(resolved.reconciledOperations?.some(receipt => receipt.operationId === request.operationId && receipt.outcome === 'delivered'));
  await assert.rejects(shared.mutate(scope, thread, { ...request, itemId: 'different-item' }, host), errorCode('operation_conflict'));
  await shared.mutate(scope, thread, request, host); assert.equal(calls, 1);
}));

test('queue journal reconciliation cannot acknowledge another payload, scope, command, refusal or running write', () => fixture(async (directory) => {
  const journal = new CommandJournal(directory), payload = { kind: 'shared-queue', threadId: thread, value: 'original' };
  const operation = randomUUID();
  assert.equal((await journal.execute(scope, operation, payload, 'queue', async () => { throw unknown(); })).status, 'uncertain');
  assert.equal(await journal.reconcileQueue('another-device', operation, payload), false);
  await assert.rejects(journal.reconcileQueue(scope, operation, { ...payload, value: 'changed' }), errorCode('operation_conflict'));
  const send = randomUUID();
  await journal.execute(scope, send, payload, 'send', async () => { throw unknown(); });
  assert.equal(await journal.reconcileQueue(scope, send, payload), false);
  const failed = randomUUID();
  await assert.rejects(journal.execute(scope, failed, payload, 'queue', async () => { throw refused(); }));
  assert.equal(await journal.reconcileQueue(scope, failed, payload), false);
  const entered = deferred(), finish = deferred(), runningId = randomUUID();
  const running = journal.execute(scope, runningId, payload, 'queue', async () => { entered.resolve(); await finish.promise; return 'queue'; });
  await entered.promise;
  try { assert.equal(await journal.reconcileQueue(scope, runningId, payload), false); }
  finally { finish.resolve(); await running; }
  assert.equal(await journal.reconcileQueue(scope, operation, payload), true);
  assert.equal((await journal.execute(scope, operation, payload, 'queue', async () => { throw Error('Never replay'); })).status, 'accepted');
}));
async function fixture(work: (directory: string, claims: QueueClaims) => Promise<void>) {
  const prefix = path.join(os.tmpdir(), 'codex-mobile-claims-'), directory = await mkdtemp(prefix);
  try { await work(directory, new QueueClaims(directory)); }
  finally { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true, force: true }); }
}

test('a lost queue claim acknowledgement preserves exact private input across restart and never replays it', () => fixture(async (directory, claims) => {
  const item = native(), operationId = randomUUID();
  await assert.rejects(claims.execute(scope, thread, operationId, async hooks => {
    await hooks.reserve(item);
    const persisted = JSON.parse(await readFile(path.join(directory, 'queue-claims.json'), 'utf8'));
    assert.deepEqual(Object.values<any>(persisted.rows)[0].native, item, 'reserve is durable before owner removal');
    throw unknown();
  }), errorCode('command_outcome_unknown'));
  const restored = new QueueClaims(directory), id = `claimed-${operationId}`;
  const rows = await restored.page(scope, thread);
  assert.equal(rows.length, 1); assert.equal(rows[0]!.state, 'uncertain'); assert.equal(rows[0]!.canSendNow, false);
  assert.ok(rows[0]!.message.text.length < item.input[0]!.text.length, 'public preview is bounded independently of raw recovery');
  assert.equal(JSON.stringify(rows).includes('fixture://synthetic-document'), false, 'raw rich input stays private');
  let dispatched = 0;
  await assert.rejects(restored.recover(scope, thread, id, false, async () => { dispatched++; }), errorCode('queue_item_uncertain'));
  await assert.rejects(restored.execute(scope, thread, operationId, async hooks => { await hooks.reserve(item); dispatched++; }), errorCode('command_outcome_unknown'));
  assert.equal(dispatched, 0);
  assert.deepEqual(await restored.page('synthetic-account:device-b', thread), []);
  assert.deepEqual(await restored.page('other-account:device-a', thread), []);
  await assert.rejects(restored.recover('synthetic-account:device-b', thread, id, true, async () => {}), errorCode('queue_item_unavailable'));
  const persisted = JSON.parse(await readFile(path.join(directory, 'queue-claims.json'), 'utf8'));
  assert.deepEqual(Object.values<any>(persisted.rows)[0].native, item);
  await restored.recover(scope, thread, id, true, async () => { throw Error('Discard must not dispatch.'); });
  assert.deepEqual(await restored.page(scope, thread), []);
}));

test('only a confirmed claim followed by known refusal permits explicit exact-input recovery', () => fixture(async (directory, claims) => {
  const item = native(), operationId = randomUUID(), id = `claimed-${operationId}`;
  await assert.rejects(claims.execute(scope, thread, operationId, async hooks => { await hooks.reserve(item); await hooks.claimed(); throw refused(); }), errorCode('desktop_owner_unavailable'));
  const restored = new QueueClaims(directory), rows = await restored.page(scope, thread);
  assert.equal(rows[0]!.state, 'queued'); assert.equal(rows[0]!.canSendNow, true);
  let calls = 0;
  await restored.recover(scope, thread, id, false, async input => { calls++; assert.ok(input.recoveryClientId); const { recoveryClientId, ...original } = input; assert.deepEqual(original, item); });
  assert.equal(calls, 1); assert.deepEqual(await restored.page(scope, thread), []);
  await assert.rejects(restored.recover(scope, thread, id, false, async () => { calls++; }), errorCode('queue_item_unavailable'));
  assert.equal(calls, 1);
}));

test('in-flight explicit recovery cannot discard its durable input and an unknown result stays nonreplayable', () => fixture(async (directory, claims) => {
  const item = native(), operationId = randomUUID(), id = `claimed-${operationId}`;
  await assert.rejects(claims.execute(scope, thread, operationId, async hooks => { await hooks.reserve(item); await hooks.claimed(); throw refused(); }), errorCode('desktop_owner_unavailable'));
  const entered = deferred(), finish = deferred();
  const recovery = claims.recover(scope, thread, id, false, async input => { assert.ok(input.recoveryClientId); const { recoveryClientId, ...original } = input; assert.deepEqual(original, item); entered.resolve(); await finish.promise; throw unknown(); });
  const rejected = assert.rejects(recovery, errorCode('command_outcome_unknown'));
  await entered.promise;
  try {
    await assert.rejects(claims.recover(scope, thread, id, true, async () => {}), errorCode('queue_operation_pending'));
    await assert.rejects(claims.recover(scope, thread, id, false, async () => {}), errorCode('queue_operation_pending'));
    const persisted = JSON.parse(await readFile(path.join(directory, 'queue-claims.json'), 'utf8'));
    const { recoveryClientId, ...original } = Object.values<any>(persisted.rows)[0].native; assert.ok(recoveryClientId); assert.deepEqual(original, item);
    const restarted = new QueueClaims(directory);
    assert.equal((await restarted.page(scope, thread))[0]!.state, 'uncertain', 'a crash during dispatch cannot grant replay');
  } finally { finish.resolve(); await rejected; }
  assert.equal((await claims.page(scope, thread))[0]!.state, 'uncertain');
  await assert.rejects(claims.recover(scope, thread, id, false, async () => {}), errorCode('queue_item_uncertain'));
}));

test('an in-flight initial reservation cannot be discarded and a confirmed missing native item removes the saved copy', () => fixture(async (_directory, claims) => {
  const item = native(), operationId = randomUUID(), id = `claimed-${operationId}`, entered = deferred(), finish = deferred();
  const claim = claims.execute(scope, thread, operationId, async hooks => { await hooks.reserve(item); entered.resolve(); await finish.promise; throw new HttpError(409, 'queue_item_unavailable', 'Already consumed.'); });
  const rejected = assert.rejects(claim, errorCode('queue_item_unavailable'));
  await entered.promise;
  try { await assert.rejects(claims.recover(scope, thread, id, true, async () => {}), errorCode('queue_operation_pending')); }
  finally { finish.resolve(); await rejected; }
  assert.deepEqual(await claims.page(scope, thread), []);
}));

test('large legacy previews remain removable and migration uses full saved input without changing Desktop rows', () => fixture(async (directory, claims) => {
  const legacy = new MobileQueue(directory, { authorized: async () => true, idle: async () => false, send: async () => { throw Error('No background dispatch in this test.'); } });
  const messages: MessageRequest[] = Array.from({ length: 6 }, (_, i) => ({ operationId: randomUUID(), text: `Saved ${i}:` + 's'.repeat(15000), model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'queue' }));
  for (const message of messages) await legacy.enqueue(scope, thread, message, []);
  await legacy.pauseThread(scope, thread);
  const desktop: QueuePage = { schemaVersion: 1, threadId: thread, source: 'codex', paused: false, items: Array.from({ length: 16 }, (_, i) => ({ id: `desktop-${i}`, message: { ...messages[0]!, operationId: randomUUID(), text: `Desktop ${i}:` + 'd'.repeat(3000) }, attachments: [], state: 'queued', error: null, createdAt: 0 })), revision: 'synthetic-native-revision', observedAt: 1 };
  const originalNative = structuredClone(desktop), migrated: MessageRequest[] = [];
  const host: SharedQueueHost = { authorize: async () => {}, read: async () => structuredClone(desktop), mutate: async () => { throw Error('Legacy recovery must not mutate Desktop rows.'); }, recover: async (_id, item, now) => { assert.equal(now, false); migrated.push(item.message); } };
  const shared = new SharedQueue(legacy, new CommandJournal(directory), claims);
  let page = await shared.page(scope, thread, host);
  assert.ok(bytes(page) <= 131072); assert.equal(page.truncated, true); assert.equal(page.legacyItems!.length, messages.length);
  assert.deepEqual(page.legacyItems!.map(item => item.id), messages.map(item => item.operationId));
  assert.ok(page.legacyItems![0]!.message.text.length < messages[0]!.text.length);
  assert.deepEqual((await legacy.page(scope, thread)).items.map(item => item.message), messages, 'projection must not replace private saved inputs');
  await shared.mutate(scope, thread, { operationId: randomUUID(), expectedRevision: page.revision, itemId: messages[0]!.operationId, action: 'remove_saved' }, host);
  page = await shared.page(scope, thread, host);
  const migration = { operationId: randomUUID(), expectedRevision: page.revision, itemId: messages[1]!.operationId, action: 'migrate' as const };
  await shared.mutate(scope, thread, migration, host);
  await shared.mutate(scope, thread, migration, host);
  assert.deepEqual(migrated, [messages[1]], 'lost acknowledgement retry does not repeat the recovery');
  assert.equal((await legacy.page(scope, thread)).paused, true);
  assert.deepEqual(desktop, originalNative); assert.equal((await shared.page(scope, thread, host)).legacyItems!.length, 4);
  assert.equal(revision(desktop), revision(originalNative));
}));

test('identity receipts survive restart, remain scoped, and never inspect active claims or another source', () => fixture(async (directory, claims) => {
  const operationId = randomUUID(), item = native();
  await assert.rejects(claims.execute(scope, thread, operationId, async hooks => { await hooks.reserve(item); await hooks.claimed(); throw unknown(); }, 20, 'source-a'));
  let inspections = 0;
  await claims.reconcile(scope, thread, async () => { inspections++; return 'absent'; }, async () => {}, 'source-a');
  assert.equal(inspections, 0, 'ambiguous writes get a quiescence period');
  const file = path.join(directory, 'queue-claims.json'), data = JSON.parse(await readFile(file, 'utf8')); Object.values<any>(data.rows)[0].createdAt -= 120000;
  await import('node:fs/promises').then(fs => fs.writeFile(file, JSON.stringify(data)));
  const restored = new QueueClaims(directory);
  for (const [boundary, source] of [['other-device', 'source-a'], [scope, 'source-b']]) await restored.reconcile(boundary!, thread, async () => { inspections++; return 'absent'; }, async () => {}, source);
  assert.equal(inspections, 0);
  await assert.rejects(restored.recover(scope, thread, `claimed-${operationId}`, false, async () => { throw Error('Wrong source must not dispatch'); }, randomUUID(), 'source-b'), errorCode('source_changed'));
  await restored.reconcile(scope, thread, async inputs => { inspections++; assert.deepEqual(inputs, [item]); return 'delivered'; }, async () => {}, 'source-a');
  assert.equal(inspections, 1); assert.deepEqual(await restored.page(scope, thread), []);
  const restarted = new QueueClaims(directory);
  assert.deepEqual(await restarted.resolutions(scope, thread, 'source-a'), [{ operationId, outcome: 'delivered' }]);
  assert.deepEqual(await restarted.resolutions(scope, thread, 'source-b'), []);
  assert.deepEqual(await restarted.resolutions('other-device', thread, 'source-a'), []);
}));

test('a source-scoped accepted edit receipt does not block the next queue mutation', () => fixture(async (directory, claims) => {
  const item = native(); let mutations = 0;
  const host: SharedQueueHost = {
    sourceEpoch: 'source-a', authorize: async () => {},
    read: async () => ({ schemaVersion: 1, threadId: thread, source: 'codex', items: [], revision: 'stable-native', observedAt: 1 }),
    recover: async () => {}, mutate: async (_id, _input, hooks) => { await hooks!.reserve(item); await hooks!.claimed(); mutations++; },
  };
  const shared = new SharedQueue(new MobileQueue(directory, { authorized: async () => true, idle: async () => false, send: async () => {} }), new CommandJournal(directory), claims);
  for (let n = 0; n < 2; n++) {
    const page = await shared.page(scope, thread, host);
    await shared.mutate(scope, thread, { operationId: randomUUID(), expectedRevision: page.revision, itemId: item.id, action: 'edit', text: 'Edited' }, host);
  }
  assert.equal(mutations, 2); assert.equal((await claims.resolutions(scope, thread, 'source-a')).length, 2);
  assert.deepEqual(await claims.resolutions(scope, thread), []);
}));

test('a history inspection taking longer than the retry interval is still shared by concurrent refreshes', t => fixture(async (_directory, claims) => {
  const operationId = randomUUID();
  await assert.rejects(claims.execute(scope, thread, operationId, async hooks => { await hooks.reserve(native()); await hooks.claimed(); throw unknown(); }));
  let time = Date.now() + 120000; t.mock.method(Date, 'now', () => time);
  const entered = deferred(), finish = deferred(); let reads = 0;
  const inspect = async () => { reads++; entered.resolve(); await finish.promise; return 'absent' as const; };
  const first = claims.reconcile(scope, thread, inspect, async () => {});
  await entered.promise; time += 6000;
  const second = claims.reconcile(scope, thread, inspect, async () => {});
  try { for (let n = 0; n < 10; n++) await Promise.resolve(); assert.equal(reads, 1); }
  finally { finish.resolve(); await Promise.all([first, second]); }
}));
