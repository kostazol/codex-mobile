import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { MobileQueue, type QueueHost } from '#legacy-bff/queue';
import { HttpError } from '#legacy-bff/domain';
import type { MessageRequest } from '../contracts/types.js';

const message = (text: string): MessageRequest => ({ operationId: randomUUID(), text, model: null, effort: null, attachmentIds: [], pluginIds: [], delivery: 'queue' });
function latch() { let resolve!: () => void; const promise = new Promise<void>(done => { resolve = done; }); return { promise, resolve }; }
async function inDirectory(work: (directory: string) => Promise<void>) {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-queue-worker-'));
  try { await work(directory); } finally {
    assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep));
    await rm(directory, { recursive: true });
  }
}
function host(send: QueueHost['send'] = async () => {}): QueueHost { return { authorized: async () => true, idle: async () => true, send }; }

test('queue worker respects busy owners and preserves FIFO and dedupe through restart', () => inDirectory(async directory => {
  const sent: string[] = [], owner = host(async (_scope, _thread, body) => { sent.push(body.text); }); let idle = false;
  owner.idle = async () => idle;
  let queue = new MobileQueue(directory, owner);
  const a = message('A'), b = message('B');
  await queue.enqueue('device', 'thread', a, []); await queue.enqueue('device', 'thread', b, []); await queue.enqueue('device', 'thread', a, []);
  await queue.tick(); assert.deepEqual(sent, []);
  queue = new MobileQueue(directory, owner); idle = true;
  await queue.tick(); assert.deepEqual(sent, ['A']);
  assert.deepEqual((await queue.page('device', 'thread')).items.map(item => item.message.text), ['B']);
  await queue.tick(); assert.deepEqual(sent, ['A', 'B']);
  await queue.enqueue('device', 'thread', a, []); await queue.tick(); assert.deepEqual(sent, ['A', 'B']);
}));

test('unknown delivery blocks later messages and never replays after restart', () => inDirectory(async directory => {
  let calls = 0;
  const owner = host(async () => { calls++; throw new HttpError(504, 'command_outcome_unknown', 'Synthetic unknown'); });
  let queue = new MobileQueue(directory, owner);
  await queue.enqueue('device', 'thread', message('A'), []); await queue.enqueue('device', 'thread', message('B'), []);
  await queue.tick(); await queue.tick(); queue = new MobileQueue(directory, owner); await queue.tick();
  assert.equal(calls, 1); assert.deepEqual((await queue.page('device', 'thread')).items.map(item => item.state), ['uncertain', 'queued']);
}));

test('dispatch reservation reaches disk before owner call and crash recovery remains uncertain', () => inDirectory(async directory => {
  let reserved = '', calls = 0;
  const owner = host(async () => { calls++; reserved = await readFile(path.join(directory, 'mobile-queue.json'), 'utf8'); assert.equal(JSON.parse(reserved).rows[0].item.state, 'dispatching'); throw new Error('Simulated lost reply'); });
  const queue = new MobileQueue(directory, owner);
  await queue.enqueue('device', 'thread', message('A'), []); await queue.tick();
  await writeFile(path.join(directory, 'mobile-queue.json'), reserved);
  const restored = new MobileQueue(directory, owner); await restored.tick();
  assert.equal(calls, 1); assert.equal((await restored.page('device', 'thread')).items[0]!.state, 'uncertain');
}));

test('device scopes isolate content and revoked-device entries disappear without dispatch', () => inDirectory(async directory => {
  const allowed = new Set(['old-device', 'new-device']); let calls = 0;
  const owner = host(async () => { calls++; }); owner.authorized = async scope => allowed.has(scope); owner.idle = async () => false;
  const queue = new MobileQueue(directory, owner);
  await queue.enqueue('old-device', 'thread', message('Old private draft'), []); await queue.enqueue('new-device', 'thread', message('New private draft'), []);
  assert.deepEqual((await queue.page('new-device', 'thread')).items.map(item => item.message.text), ['New private draft']);
  assert.deepEqual((await queue.page('other-account', 'thread')).items, []);
  allowed.delete('old-device'); await queue.tick();
  assert.deepEqual((await queue.page('old-device', 'thread')).items, []); assert.equal((await queue.page('new-device', 'thread')).items.length, 1); assert.equal(calls, 0);
  assert.ok(!(await readFile(path.join(directory, 'mobile-queue.json'), 'utf8')).includes('Old private draft'));
}));

test('revocation after idle lookup is checked again before dispatch', () => inDirectory(async directory => {
  let authorizedCalls = 0, sends = 0;
  const owner = host(async () => { sends++; }); owner.authorized = async () => ++authorizedCalls === 1;
  const queue = new MobileQueue(directory, owner); await queue.enqueue('device', 'thread', message('A'), []);
  await queue.tick(); assert.equal(sends, 0); await queue.tick(); assert.equal((await queue.page('device', 'thread')).items.length, 0);
}));

test('concurrent edit during idle lookup cannot dispatch stale message content', () => inDirectory(async directory => {
  const entered = latch(), release = latch(), sent: string[] = [];
  const owner = host(async (_scope, _thread, body) => { sent.push(body.text); }); owner.idle = async () => { entered.resolve(); await release.promise; return true; };
  const queue = new MobileQueue(directory, owner), body = message('Original'); await queue.enqueue('device', 'thread', body, []);
  const tick = queue.tick(); await entered.promise;
  const before = await queue.page('device', 'thread');
  await queue.mutate('device', 'thread', { operationId: randomUUID(), expectedRevision: before.revision, itemId: body.operationId, action: 'edit', text: 'Edited' });
  release.resolve(); await tick; assert.deepEqual(sent, []);
  await queue.tick(); assert.deepEqual(sent, ['Edited']);
}));

test('dispatch claims exclude concurrent ticks and cannot be edited', () => inDirectory(async directory => {
  const entered = latch(), release = latch(); let sends = 0;
  const queue = new MobileQueue(directory, host(async () => { sends++; entered.resolve(); await release.promise; }));
  const body = message('A'); await queue.enqueue('device', 'thread', body, []);
  const tick = queue.tick(); await entered.promise;
  const current = await queue.page('device', 'thread'); assert.equal(current.items[0]!.state, 'dispatching');
  await assert.rejects(queue.mutate('device', 'thread', { operationId: randomUUID(), expectedRevision: current.revision, itemId: body.operationId, action: 'remove' }), (error: any) => error.code === 'queue_busy');
  await queue.tick(); assert.equal(sends, 1); release.resolve(); await tick;
}));

test('known busy race restores queued state without treating the attempt as delivered', () => inDirectory(async directory => {
  let attempts = 0;
  const queue = new MobileQueue(directory, host(async () => { attempts++; throw new HttpError(409, 'queue_waiting', 'Owner became busy'); }));
  await queue.enqueue('device', 'thread', message('A'), []); await queue.tick();
  assert.equal(attempts, 1); const current = await queue.page('device', 'thread'); assert.equal(current.items[0]!.state, 'queued'); assert.equal(current.items[0]!.error, null);
}));

test('queue limits bound items, threads and encoded response bytes without losing accepted entries', () => inDirectory(async directory => {
  const queue = new MobileQueue(directory, host());
  for (let index = 0; index < 20; index++) await queue.enqueue('count-device', 'thread', message('Small ' + index), []);
  await assert.rejects(queue.enqueue('count-device', 'thread', message('Overflow'), []), (error: any) => error.code === 'queue_full');
  for (let index = 1; index < 8; index++) await queue.enqueue('count-device', 'thread-' + index, message('Small'), []);
  await assert.rejects(queue.enqueue('count-device', 'thread-8', message('Overflow'), []), (error: any) => error.code === 'queue_full');
  const large = message('\0'.repeat(16000)); await queue.enqueue('bytes-device', 'thread', large, []);
  await assert.rejects(queue.enqueue('bytes-device', 'thread', message(large.text), []), (error: any) => error.code === 'queue_full');
  assert.equal((await queue.page('count-device', 'thread')).items.length, 20); assert.equal((await queue.page('bytes-device', 'thread')).items.length, 1);
  assert.ok(Buffer.byteLength(JSON.stringify(await queue.page('bytes-device', 'thread'))) <= 131072);
}));

test('authorization sweep does not discard a concurrently enqueued new scope', () => inDirectory(async directory => {
  const entered = latch(), release = latch(); let first = true;
  const owner = host(); owner.idle = async () => false;
  owner.authorized = async () => { if (first) { first = false; entered.resolve(); await release.promise; } return true; };
  const queue = new MobileQueue(directory, owner); await queue.enqueue('device-a', 'thread-a', message('A'), []);
  const tick = queue.tick(); await entered.promise;
  await queue.enqueue('device-b', 'thread-b', message('B'), []); release.resolve(); await tick;
  assert.deepEqual((await queue.page('device-b', 'thread-b')).items.map(item => item.message.text), ['B']);
}));

test('a bounded worker round eventually services later threads instead of starving behind eight busy owners', () => inDirectory(async directory => {
  const sent: string[] = [], owner = host(async (_scope, thread) => { sent.push(thread); }); owner.idle = async thread => thread === 'later';
  const queue = new MobileQueue(directory, owner);
  for (let index = 0; index < 8; index++) await queue.enqueue('device-a', 'busy-' + index, message('A'), []);
  await queue.enqueue('device-b', 'later', message('B'), []);
  await queue.tick(); await queue.tick();
  assert.deepEqual(sent, ['later']);
}));

test('one unavailable owner does not block other independently ready queued threads', () => inDirectory(async directory => {
  const sent: string[] = [], owner = host(async (_scope, thread) => { sent.push(thread); });
  owner.idle = async thread => { if (thread === 'unavailable') throw new HttpError(503, 'desktop_unavailable', 'Synthetic unavailable'); return true; };
  const queue = new MobileQueue(directory, owner);
  await queue.enqueue('device', 'unavailable', message('A'), []); await queue.enqueue('device', 'ready', message('B'), []);
  await assert.doesNotReject(queue.tick()); assert.deepEqual(sent, ['ready']);
}));

test('manual second-row dispatch excludes an automatic first-row claim across device scopes', () => inDirectory(async directory => {
  const idleEntered = latch(), idleRelease = latch(), sendEntered = latch(), sendRelease = latch(), sent: string[] = [];
  const owner = host(async (_scope, _thread, body) => { sent.push(body.text); });
  owner.idle = async () => { idleEntered.resolve(); await idleRelease.promise; return true; };
  const queue = new MobileQueue(directory, owner), a = message('A'), b = message('B');
  await queue.enqueue('device-a', 'thread', a, []); await queue.enqueue('device-b', 'thread', b, []);
  const worker = queue.tick(); await idleEntered.promise;
  const manual = queue.recover('device-b', 'thread', b.operationId, async () => { sent.push('B'); sendEntered.resolve(); await sendRelease.promise; });
  await sendEntered.promise;
  try {
    idleRelease.resolve(); await worker;
    assert.deepEqual(sent, ['B']);
    assert.equal((await queue.page('device-a', 'thread')).items[0]!.state, 'queued');
  } finally { idleRelease.resolve(); sendRelease.resolve(); await Promise.all([worker, manual]); }
  await queue.tick(); assert.deepEqual(sent, ['B', 'A']);
}));

test('automatic first-row dispatch excludes manual second-row dispatch only until its acknowledgement', () => inDirectory(async directory => {
  const entered = latch(), release = latch(), sent: string[] = [];
  const owner = host(async (_scope, _thread, body) => { sent.push(body.text); entered.resolve(); await release.promise; });
  const queue = new MobileQueue(directory, owner), a = message('A'), b = message('B');
  await queue.enqueue('device-a', 'thread', a, []); await queue.enqueue('device-b', 'thread', b, []);
  const worker = queue.tick(); await entered.promise;
  const sendB = async () => queue.recover('device-b', 'thread', b.operationId, async () => { sent.push('B'); });
  try {
    await assert.rejects(sendB(), (error: any) => error.code === 'queue_busy');
    assert.deepEqual(sent, ['A']);
  } finally { release.resolve(); await worker; }
  owner.idle = async () => false;
  await sendB(); assert.deepEqual(sent, ['A', 'B']);
}));

test('revoking a device removes its private row without releasing its in-flight thread claim', () => inDirectory(async directory => {
  const entered = latch(), release = latch(), allowed = new Set(['device-a', 'device-b']), sent: string[] = [];
  const owner = host(async (_scope, _thread, body) => { sent.push(body.text); }); owner.authorized = async scope => allowed.has(scope);
  const queue = new MobileQueue(directory, owner), a = message('A'), b = message('B');
  await queue.enqueue('device-a', 'thread', a, []); await queue.enqueue('device-b', 'thread', b, []);
  const manual = queue.recover('device-b', 'thread', b.operationId, async () => { sent.push('B'); entered.resolve(); await release.promise; });
  await entered.promise; allowed.delete('device-b');
  try {
    await queue.tick();
    assert.deepEqual((await queue.page('device-b', 'thread')).items, []);
    assert.deepEqual(sent, ['B']);
  } finally { release.resolve(); await manual; }
  await queue.tick(); assert.deepEqual(sent, ['B', 'A']);
}));
