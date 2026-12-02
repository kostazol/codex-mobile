import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rmdir, readFile, writeFile, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { QueueClaims } from '../dist/legacy/services/bff/queue-claims.js';
import { HttpError, revision } from '../dist/legacy/services/bff/domain.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';
import { SharedQueue } from '../dist/legacy/services/bff/shared-queue.js';
import { CommandJournal } from '../dist/legacy/services/bff/composer.js';
import { MobileQueue } from '../dist/legacy/services/bff/queue.js';

const scope = 'synthetic-scope', thread = 'synthetic-thread', epoch = 'synthetic-source';
async function fixture(write) {
  const prefix = path.join(os.tmpdir(), 'codex-claim-storage-review-'), directory = await mkdtemp(prefix);
  const claims = new QueueClaims(directory, write), operationId = randomUUID();
  const native = { id: randomUUID(), clientUserMessageId: randomUUID(), input: [
    { type: 'text', text: 'Synthetic original text', text_elements: [{ start: 0, end: 9 }] },
    { type: 'mention', name: 'Synthetic document', path: 'fixture://document' },
    { type: 'image', url: 'data:image/png;base64,c3ludGhldGlj' },
  ] };
  return { directory, claims, operationId, native, itemId: `claimed-${operationId}`, blocker: path.join(directory, 'queue-claims.json.tmp'),
    async seed(uncertain = false) {
      await assert.rejects(claims.execute(scope, thread, operationId, async hooks => {
        await hooks.reserve(native); await hooks.claimed();
        throw new HttpError(uncertain ? 504 : 409, uncertain ? 'command_outcome_unknown' : 'desktop_owner_unavailable', 'Synthetic source failure');
      }, 20, epoch));
    },
    async close() { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

const deferred = () => { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; };
const code = expected => error => error instanceof HttpError && error.code === expected;

test('a repaired claim journal can reopen on the same instance without losing the saved original', async () => {
  const f = await fixture(), file = path.join(f.directory, 'queue-claims.json');
  try {
    await mkdir(file); await assert.rejects(f.claims.page(scope, thread, epoch));
    await rmdir(file);
    await writeFile(file, JSON.stringify({ schema: 1, rows: { [revision({ scope, operationId: f.operationId })]: { scope, threadId: thread, sourceEpoch: epoch, operationId: f.operationId, native: f.native, stage: 'uncertain', createdAt: Date.now() } }, receipts: [] }));
    const page = await f.claims.page(scope, thread, epoch);
    assert.equal(page.length, 1); assert.equal(page[0].state, 'uncertain'); assert.equal(page[0].canSendNow, false);
    assert.deepEqual(await f.claims.clientIds(thread), [f.native.clientUserMessageId]);
    assert.deepEqual(await f.claims.resolutions(scope, thread, epoch), []);
  } finally { await f.close(); }
});

test('stale claim reservation and removal leave saved originals intact after waiting for the writer', async () => {
  const entered = deferred(), release = deferred();
  let hold = false, currentSource = epoch, nativeRemovals = 0;
  const f = await fixture(async (file, contents) => {
    if (hold) { entered.resolve(); await release.promise; }
    await writePrivateFile(file, contents);
  });
  let blocker, staleReserve, staleRemove;
  try {
    await f.seed();
    hold = true;
    const unrelatedId = randomUUID();
    blocker = f.claims.execute(scope, 'other-thread', unrelatedId, async hooks => {
      await hooks.reserve(f.native);
      await hooks.claimed();
    }, 20, epoch);
    await entered.promise;
    const admit = async () => {
      if (currentSource !== epoch) throw new HttpError(409, 'source_changed', 'Synthetic source change');
    };
    staleReserve = assert.rejects(f.claims.execute(scope, thread, randomUUID(), async hooks => {
      await hooks.reserve(f.native);
      nativeRemovals++;
    }, 20, epoch, admit), code('source_changed'));
    staleRemove = assert.rejects(f.claims.recover(scope, thread, f.itemId, true, async () => {
      throw Error('A removal cannot dispatch');
    }, undefined, epoch, undefined, admit), code('source_changed'));
    currentSource = 'replacement-source';
    release.resolve();
    await Promise.all([blocker, staleReserve, staleRemove]);
    assert.equal(nativeRemovals, 0);
    const reopened = new QueueClaims(f.directory);
    assert.deepEqual(await reopened.clientIds(thread), [f.native.clientUserMessageId]);
    assert.deepEqual(await reopened.resolutions(scope, thread, epoch), []);
  } finally {
    release.resolve();
    await Promise.allSettled([blocker, staleReserve, staleRemove]);
    await f.close();
  }
});

test('pending failed reservation stays invisible to concurrent queue reads', async () => {
  const entered = deferred(), release = deferred(); let writes = 0, removals = 0;
  const f = await fixture(async (file, text) => {
    if (++writes === 1) { entered.resolve(); await release.promise; throw Object.assign(Error('Synthetic disk failure'), { code: 'ENOSPC' }); }
    await writePrivateFile(file, text);
  });
  try {
    const task = f.claims.execute(scope, thread, f.operationId, async hooks => { await hooks.reserve(f.native); removals++; await hooks.claimed(); }, 20, epoch);
    const rejected = assert.rejects(task, code('queue_storage_unavailable'));
    await entered.promise;
    assert.deepEqual(await f.claims.page(scope, thread, epoch), []);
    assert.deepEqual(await f.claims.clientIds(thread), []);
    assert.deepEqual(await f.claims.resolutions(scope, thread, epoch), []);
    release.resolve(); await rejected; assert.equal(removals, 0);
    await f.claims.execute(scope, thread, f.operationId, async hooks => { await hooks.reserve(f.native); removals++; await hooks.claimed(); }, 20, epoch);
    assert.equal(removals, 1);
  } finally { release.resolve(); await f.close(); }
});

test('failed completion stays private while pending and cannot leak through another successful claim', async () => {
  const entered = deferred(), release = deferred(); let writes = 0, sends = 0;
  const f = await fixture(async (file, text) => {
    if (++writes === 3) { entered.resolve(); await release.promise; throw Object.assign(Error('Synthetic disk failure'), { code: 'EIO' }); }
    await writePrivateFile(file, text);
  });
  try {
    const task = f.claims.execute(scope, thread, f.operationId, async hooks => { await hooks.reserve(f.native); await hooks.claimed(); sends++; }, 20, epoch);
    const rejected = assert.rejects(task, code('command_outcome_unknown'));
    await entered.promise;
    assert.equal(sends, 1); assert.equal((await f.claims.page(scope, thread, epoch)).length, 1);
    assert.deepEqual(await f.claims.resolutions(scope, thread, epoch), []);
    release.resolve(); await rejected;
    await f.claims.execute(scope, thread, randomUUID(), async hooks => { await hooks.reserve({ ...f.native, id: randomUUID(), clientUserMessageId: randomUUID() }); await hooks.claimed(); }, 20, epoch);
    assert.equal((await f.claims.resolutions(scope, thread, epoch)).some(row => row.operationId === f.operationId), false);
    const data = JSON.parse(await readFile(path.join(f.directory, 'queue-claims.json'), 'utf8'));
    assert.deepEqual(Object.values(data.rows)[0].native, f.native);
    assert.equal(data.receipts.some(row => row.operationId === f.operationId), false);
    assert.equal((await new QueueClaims(f.directory).page(scope, thread, epoch)).length, 1);
  } finally { release.resolve(); await f.close(); }
});

test('production shared queue settles a failed delivery receipt from exact source proof without replay', async t => {
  const f = await fixture(); let sends = 0, removals = 0, time = Date.now(), sourceItems = [f.native];
  t.mock.method(Date, 'now', () => time);
  const shared = new SharedQueue(new MobileQueue(f.directory, { authorized: async () => true, idle: async () => true, send: async () => { throw Error('No legacy dispatch'); } }), new CommandJournal(f.directory), f.claims);
  const page = () => ({ schemaVersion: 1, threadId: thread, source: 'codex', items: sourceItems.map(item => ({ id: item.id, state: 'queued', editable: true, message: { operationId: item.clientUserMessageId, text: 'Synthetic original text', model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'queue' }, attachments: [], createdAt: time })), revision: sourceItems.length ? 'queued' : 'empty', observedAt: time });
  const host = { sourceEpoch: epoch, authorize: async () => {}, read: async () => page(), mutate: async () => { throw Error('No unrelated mutation'); }, recover: async () => { throw Error('No legacy recovery'); }, reconcile: async () => 'delivered',
    claim: async (id, itemId, hooks) => { assert.equal(id, thread); assert.equal(itemId, f.native.id); await hooks.reserve(f.native); removals++; sourceItems = []; await hooks.claimed(); sends++; await mkdir(f.blocker); } };
  try {
    const initial = await shared.page(scope, thread, host);
    const input = { operationId: f.operationId, action: 'send_now', itemId: f.native.id, expectedRevision: initial.revision };
    await assert.rejects(shared.mutate(scope, thread, input, host), code('command_outcome_unknown'));
    assert.equal(sends, 1); assert.equal(removals, 1);
    assert.equal((await shared.page(scope, thread, host)).legacyItems.length, 1);
    await rmdir(f.blocker); time += 61000;
    const settled = await shared.mutate(scope, thread, input, host);
    assert.equal(sends, 1); assert.equal(removals, 1); assert.equal(settled.legacyItems.length, 0);
    assert.ok(settled.reconciledOperations.some(row => row.operationId === f.operationId && row.outcome === 'delivered'));
    const reopened = new SharedQueue(new MobileQueue(f.directory, { authorized: async () => true, idle: async () => true, send: async () => { throw Error('No legacy dispatch'); } }), new CommandJournal(f.directory), new QueueClaims(f.directory));
    await reopened.mutate(scope, thread, input, { ...host, claim: async () => { throw Error('A settled delivery must never be claimed again'); } });
    assert.equal(sends, 1);
  } finally { await f.close(); }
});

test('a proven pre-owner storage refusal keeps the native item and allows a fresh queue intent', async () => {
  const f = await fixture(); let sends = 0, sourceItems = [f.native];
  const shared = new SharedQueue(new MobileQueue(f.directory, { authorized: async () => true, idle: async () => true, send: async () => { throw Error('No legacy dispatch'); } }), new CommandJournal(f.directory), f.claims);
  const host = { sourceEpoch: epoch, authorize: async () => {}, read: async () => ({ schemaVersion: 1, threadId: thread, source: 'codex', items: sourceItems.map(item => ({ id: item.id, state: 'queued', editable: true, message: { operationId: item.clientUserMessageId, text: 'Synthetic original text', model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'queue' }, attachments: [], createdAt: 1 })), revision: sourceItems.length ? 'queued' : 'empty', observedAt: Date.now() }), mutate: async () => { throw Error('No unrelated mutation'); }, recover: async () => { throw Error('No legacy recovery'); },
    claim: async (id, itemId, hooks) => { await hooks.reserve(f.native); sourceItems = []; await hooks.claimed(); sends++; } };
  try {
    const initial = await shared.page(scope, thread, host);
    const input = { operationId: f.operationId, action: 'send_now', itemId: f.native.id, expectedRevision: initial.revision };
    await mkdir(f.blocker);
    await assert.rejects(shared.mutate(scope, thread, input, host), code('queue_storage_unavailable'));
    assert.equal(sends, 0); assert.equal(sourceItems.length, 1);
    assert.equal((await shared.page(scope, thread, host)).legacyItems.length, 0);
    await rmdir(f.blocker);
    await assert.rejects(shared.mutate(scope, thread, input, host), code('queue_storage_unavailable'));
    assert.equal(sends, 0);
    const current = await shared.page(scope, thread, host);
    await shared.mutate(scope, thread, { ...input, operationId: randomUUID(), expectedRevision: current.revision }, host);
    assert.equal(sends, 1); assert.equal(sourceItems.length, 0);
  } finally { await f.close(); }
});

test('recovery keeps its stable rich input after failed completion and resolves both intent IDs without another send', async t => {
  const f = await fixture(); let sends = 0, time = Date.now(); const recoveryId = randomUUID();
  t.mock.method(Date, 'now', () => time);
  try {
    await f.seed();
    await assert.rejects(f.claims.recover(scope, thread, f.itemId, false, async item => {
      assert.deepEqual(item.input, f.native.input); assert.equal(item.recoveryClientId, recoveryId);
      sends++; await mkdir(f.blocker);
    }, recoveryId, epoch, async () => 'absent'), code('command_outcome_unknown'));
    assert.equal(sends, 1); assert.equal((await f.claims.page(scope, thread, epoch))[0].canSendNow, false);
    assert.deepEqual(await f.claims.resolutions(scope, thread, epoch), []);
    await rmdir(f.blocker); time += 61000;
    await f.claims.reconcile(scope, thread, async items => {
      assert.deepEqual(items[0].input, f.native.input); assert.equal(items[0].recoveryClientId, recoveryId);
      return 'delivered';
    }, async () => {}, epoch);
    assert.deepEqual(await f.claims.page(scope, thread, epoch), []);
    const receipts = await new QueueClaims(f.directory).resolutions(scope, thread, epoch);
    assert.deepEqual(new Set(receipts.map(row => row.operationId)), new Set([f.operationId, recoveryId]));
    assert.ok(receipts.every(row => row.outcome === 'delivered')); assert.equal(sends, 1);
  } finally { await f.close(); }
});

test('an ambiguous after-replacement completion never acknowledges or repeats a send', async t => {
  let writes = 0, failed = false, sends = 0, time = Date.now();
  t.mock.method(Date, 'now', () => time);
  const f = await fixture(async (file, text) => {
    await writePrivateFile(file, text);
    if (++writes === 3) { failed = true; throw Error('Synthetic acknowledgement loss after replacement'); }
  });
  try {
    const work = async hooks => { await hooks.reserve(f.native); await hooks.claimed(); sends++; };
    await assert.rejects(f.claims.execute(scope, thread, f.operationId, work, 20, epoch), code('command_outcome_unknown'));
    assert.equal(failed, true); assert.equal(sends, 1);
    await assert.rejects(f.claims.execute(scope, thread, f.operationId, work, 20, epoch), code('command_outcome_unknown'));
    assert.equal(sends, 1); assert.deepEqual(await f.claims.resolutions(scope, thread, epoch), []);
    time += 61000;
    const restored = new QueueClaims(f.directory);
    await restored.reconcile(scope, thread, async () => 'delivered', async () => {}, epoch);
    assert.deepEqual(await restored.page(scope, thread, epoch), []);
    assert.equal((await restored.resolutions(scope, thread, epoch))[0].outcome, 'delivered'); assert.equal(sends, 1);
  } finally { await f.close(); }
});

test('a failed claim reservation cannot publish a phantom private queue item or block an unsent retry', async () => {
  const f = await fixture(); let removals = 0;
  const run = () => f.claims.execute(scope, thread, f.operationId, async hooks => { await hooks.reserve(f.native); removals++; await hooks.claimed(); }, 20, epoch);
  try {
    await mkdir(f.blocker); await assert.rejects(run()); assert.equal(removals, 0);
    assert.equal((await f.claims.page(scope, thread, epoch)).length, 0);
    await rmdir(f.blocker); await run(); assert.equal(removals, 1);
    assert.equal((await new QueueClaims(f.directory).page(scope, thread, epoch)).length, 0);
  } finally { await f.close(); }
});

test('a failed claim completion cannot expose an unsaved acceptance or erase its private original', async () => {
  const f = await fixture(); let delivered = 0;
  try {
    await assert.rejects(f.claims.execute(scope, thread, f.operationId, async hooks => {
      await hooks.reserve(f.native); await hooks.claimed(); delivered++; await mkdir(f.blocker);
    }, 20, epoch));
    assert.equal(delivered, 1);
    assert.equal((await f.claims.page(scope, thread, epoch)).length, 1);
    assert.equal((await f.claims.resolutions(scope, thread, epoch)).length, 0);
  } finally { await f.close(); }
});

test('failed saved-message cancellation keeps the original available until durable removal', async () => {
  const f = await fixture();
  try {
    await f.seed(); await mkdir(f.blocker);
    await assert.rejects(f.claims.recover(scope, thread, f.itemId, true, async () => { throw Error('Cancellation must not send'); }));
    assert.equal((await f.claims.page(scope, thread, epoch)).length, 1);
    await rmdir(f.blocker);
    await f.claims.recover(scope, thread, f.itemId, true, async () => { throw Error('Cancellation must not send'); });
    assert.equal((await new QueueClaims(f.directory).page(scope, thread, epoch)).length, 0);
  } finally { await f.close(); }
});

test('failed recovery reservation cannot leave a never-dispatched saved message permanently in flight', async () => {
  const f = await fixture(); let sends = 0;
  const recover = () => f.claims.recover(scope, thread, f.itemId, false, async () => { sends++; }, randomUUID(), epoch, async () => 'absent');
  try {
    await f.seed(); await mkdir(f.blocker); await assert.rejects(recover()); assert.equal(sends, 0);
    const item = (await f.claims.page(scope, thread, epoch))[0];
    assert.equal(item.state, 'queued'); assert.equal(item.canSendNow, true);
    await rmdir(f.blocker); await recover(); assert.equal(sends, 1);
    assert.equal((await new QueueClaims(f.directory).page(scope, thread, epoch)).length, 0);
  } finally { await f.close(); }
});

for (const outcome of ['absent', 'delivered']) {
  test(`failed ${outcome} reconciliation cannot publish a volatile resolution`, async () => {
    const f = await fixture();
    try {
      await f.seed(true);
      const file = path.join(f.directory, 'queue-claims.json'), data = JSON.parse(await readFile(file, 'utf8'));
      Object.values(data.rows)[0].createdAt -= 120000;
      await writeFile(file, JSON.stringify(data));
      const restored = new QueueClaims(f.directory); await mkdir(f.blocker);
      await restored.reconcile(scope, thread, async () => outcome, async () => {}, epoch);
      const item = (await restored.page(scope, thread, epoch))[0];
      assert.ok(item); assert.equal(item.state, 'uncertain'); assert.equal(item.canSendNow, false);
      assert.equal((await restored.resolutions(scope, thread, epoch)).length, 0);
    } finally { await f.close(); }
  });
}
