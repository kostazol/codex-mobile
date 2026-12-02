import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm, readFile, mkdir, rmdir, writeFile, access } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { AttachmentStore, CommandJournal } from '../dist/legacy/services/bff/composer.js';
import { JournalArchive } from '../dist/legacy/services/bff/journal-archive.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';
import { HttpError, revision } from '../dist/legacy/services/bff/domain.js';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { spawn } from 'node:child_process';
import { RealCodex } from '../dist/legacy/services/bff/codex/adapter.js';

async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-pin-proof-'), directory = await mkdtemp(prefix);
  let now = 1000, refuseCleanup = false;
  const scope = 'synthetic-device-scope', threadId = 'synthetic-thread', clientId = randomUUID(), operationId = randomUUID();
  const payload = { threadId, text: 'Synthetic original', attachmentIds: [] }, origin = { operationId, payloadHash: revision(payload) };
  const store = new AttachmentStore(directory, () => now, async (file, text) => {
    if (refuseCleanup && Object.values(JSON.parse(text).entries).every(entry => !entry.pins?.length)) throw Object.assign(Error('Synthetic metadata write failure'), { code: 'ENOSPC' });
    await writePrivateFile(file, text);
  });
  const journal = new CommandJournal(directory), uploaded = await store.upload(scope, { operationId: randomUUID(), name: 'synthetic.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Protected exact bytes').toString('base64') });
  const row = Object.values(JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')).entries)[0];
  return { directory, scope, threadId, clientId, operationId, origin, payload, store, journal, uploaded, file: row.data.path,
    expire() { now = 86402000; }, refuse(value) { refuseCleanup = value; },
    reopened() { return new AttachmentStore(directory, () => now); },
    proof: (scope, origin) => journal.isRefused(scope, origin.operationId, origin.payloadHash),
    async orphan() {
      await assert.rejects(journal.execute(scope, operationId, payload, 'send', async () => { await store.pin(scope, [uploaded.id], threadId, clientId, origin); throw new HttpError(409, 'command_rejected', 'Synthetic confirmed refusal'); }), error => error.code === 'command_rejected');
    },
    async close() { await journal.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

test('a durable exact refusal releases an orphan pin after restart without replaying or retaining the expired file', async () => {
  const f = await fixture();
  try {
    await f.orphan(); f.expire(); const reopened = f.reopened();
    await reopened.expire(); await access(f.file);
    const result = await reopened.reconcileRefusedPins(f.proof); assert.equal(result.released, 1);
    await reopened.expire(); await assert.rejects(access(f.file), { code: 'ENOENT' });
    await assert.rejects(f.journal.execute(f.scope, f.operationId, f.payload, 'send', async () => { throw Error('A refused operation must never replay'); }), error => error.code === 'command_rejected');
  } finally { await f.close(); }
});

test('refusal proof requires the exact device operation and payload and survives cold archival', async () => {
  const f = await fixture(), archive = new JournalArchive(f.directory, 'operations');
  try {
    await f.orphan();
    assert.equal(await f.journal.isRefused('another-device', f.operationId, f.origin.payloadHash), false);
    assert.equal(await f.journal.isRefused(f.scope, randomUUID(), f.origin.payloadHash), false);
    assert.equal(await f.journal.isRefused(f.scope, f.operationId, revision({ different: true })), false);
    assert.equal(await f.journal.isRefused(f.scope, f.operationId, f.origin.payloadHash), true);
    const file = path.join(f.directory, 'operations.json'), saved = JSON.parse(await readFile(file, 'utf8'));
    await f.journal.close(); await archive.put(saved.rows, false); await archive.close();
    await writeFile(file, JSON.stringify({ schema: 2, archive: 1, rows: {} }));
    const reopened = new CommandJournal(f.directory);
    try { assert.equal(await reopened.isRefused(f.scope, f.operationId, f.origin.payloadHash), true); }
    finally { await reopened.close(); }
  } finally { await archive.close(); await f.close(); }
});

test('unknown accepted unsaved and in-flight results are never refusal proof', async () => {
  const f = await fixture(); let hold, started, active;
  try {
    const accepted = randomUUID(), unknown = randomUUID(), running = randomUUID();
    await f.journal.execute(f.scope, accepted, f.payload, 'send', async () => 'send');
    await f.journal.execute(f.scope, unknown, f.payload, 'send', async () => { throw Error('Synthetic lost acknowledgement'); });
    const entered = new Promise(resolve => { started = resolve; }), paused = new Promise(resolve => { hold = resolve; });
    active = f.journal.execute(f.scope, running, f.payload, 'send', async () => { started(); await paused; return 'send'; });
    await entered;
    for (const id of [accepted, unknown, running]) assert.equal(await f.journal.isRefused(f.scope, id, f.origin.payloadHash), false);
    hold(); await active;
    const blocker = path.join(f.directory, 'operations.json.tmp'), unsaved = randomUUID();
    await assert.rejects(f.journal.execute(f.scope, unsaved, f.payload, 'send', async () => { await mkdir(blocker); throw new HttpError(409, 'command_rejected', 'Synthetic refusal cannot yet be persisted'); }), error => error.code === 'operation_storage_unavailable');
    assert.equal(await f.journal.isRefused(f.scope, unsaved, f.origin.payloadHash), false);
    await rmdir(blocker);
    await assert.rejects(f.journal.execute(f.scope, unsaved, f.payload, 'send', async () => { throw Error('No replay of known settlement'); }), error => error.code === 'command_rejected');
    assert.equal(await f.journal.isRefused(f.scope, unsaved, f.origin.payloadHash), true);
  } finally { hold?.(); await active; await f.close(); }
});

test('failed pin cleanup retains durable protection until repair and cannot leak into an unrelated save', async () => {
  const f = await fixture();
  try {
    await f.orphan(); f.refuse(true);
    await assert.rejects(f.store.reconcileRefusedPins(f.proof));
    assert.equal(Object.values(JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8')).entries)[0].pins.length, 1);
    await f.store.retain(f.scope, [f.uploaded.id]); // Another commit must preserve the failed unpin.
    assert.equal(Object.values(JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8')).entries)[0].pins.length, 1);
    f.refuse(false); assert.equal((await f.store.reconcileRefusedPins(f.proof)).released, 1);
    f.expire(); await f.reopened().expire(); await access(f.file); // Proven retention remains independent.
  } finally { await f.close(); }
});

test('a newer rearmed reservation cannot inherit stale refusal proof while reconciliation is awaiting storage', async () => {
  const f = await fixture(); let finish, entered;
  try {
    await f.orphan(); const waiting = new Promise(resolve => { finish = resolve; }), started = new Promise(resolve => { entered = resolve; });
    const cleanup = f.store.reconcileRefusedPins(async (scope, origin) => { entered(); await waiting; return f.proof(scope, origin); });
    await started; const reservation = await f.store.rearmPins(f.scope, f.threadId, f.clientId); finish();
    assert.equal((await cleanup).released, 0);
    const pin = Object.values(JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8')).entries)[0].pins[0];
    assert.equal(pin.token, reservation); assert.equal(pin.origin, undefined);
    f.expire(); await f.reopened().expire(); await access(f.file);
  } finally { finish?.(); await f.close(); }
});

test('legacy confirmed unknown and unavailable-archive pins stay protected without blind TTL cleanup', async () => {
  const f = await fixture();
  try {
    await f.orphan(); await f.store.confirmPin(f.scope, f.threadId, f.clientId);
    await f.store.pin(f.scope, [f.uploaded.id], 'legacy-thread', 'legacy-client');
    const result = await f.store.reconcileRefusedPins(async () => { throw Error('No proof call for confirmed or legacy pins'); });
    assert.equal(result.released, 0);
    const fresh = { operationId: randomUUID(), payloadHash: f.origin.payloadHash };
    await f.store.pin(f.scope, [f.uploaded.id], 'unknown-thread', 'unknown-client', fresh);
    assert.equal((await f.store.reconcileRefusedPins(async () => { throw Error('Unavailable private archive'); })).released, 0);
    assert.equal((await f.store.reconcileRefusedPins(f.proof)).released, 0);
    f.expire(); await f.reopened().expire(); await access(f.file);
  } finally { await f.close(); }
});

for (const shared of [false, true]) test(`production ${shared ? 'shared' : 'direct'} owner refusal records cleanup proof without exposing raw payload or changing delivery`, async () => {
  const prefix = path.join(os.tmpdir(), 'codex-pin-http-'), directory = await mkdtemp(prefix), adapter = new MockCodex(shared);
  let now = 1000;
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin', now: () => now, maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(), response = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic pin proof', operationId: randomUUID() } });
    assert.equal(response.statusCode, 200); const session = response.json(), headers = { authorization: `Bearer ${session.accessToken}` };
    const uploaded = await backend.app.inject({ method: 'POST', url: '/v1/attachments', headers, payload: { operationId: randomUUID(), name: 'synthetic.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Keep me').toString('base64') } }); assert.equal(uploaded.statusCode, 200);
    const message = { operationId: randomUUID(), text: 'SYNTHETIC_PRIVATE_TEXT', model: null, effort: null, pluginIds: [], attachmentIds: [uploaded.json().id], delivery: shared ? 'queue' : 'now' }, blocker = path.join(directory, 'uploads.json.tmp'); let calls = 0;
    const refuse = async () => { calls++; await mkdir(blocker); throw new HttpError(409, 'command_rejected', 'Synthetic refusal'); };
    if (shared) adapter.enqueueShared = refuse; else adapter.send = refuse;
    const sent = await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers, payload: message }); assert.equal(sent.statusCode, 409);
    await rmdir(blocker);
    const file = path.join(directory, 'uploads.json'), saved = await readFile(file, 'utf8'), row = Object.values(JSON.parse(saved).entries)[0];
    assert.doesNotMatch(saved, /SYNTHETIC_PRIVATE_TEXT/);
    assert.equal(row.pins[0].origin.operationId, message.operationId);
    now = 86402000;
    const maintenance = await backend.app.inject({ method: 'POST', url: '/internal/storage/maintain', headers: { 'x-pc-admin': 'synthetic-admin' }, payload: {} });
    assert.equal(maintenance.statusCode, 200, maintenance.body); assert.equal(maintenance.json().released, 1);
    await assert.rejects(access(row.data.path), { code: 'ENOENT' }); assert.equal(calls, 1); assert.equal(adapter.sent.length, 0);
    await backend.app.listen({ host: '127.0.0.1', port: 0 }); const address = backend.app.server.address();
    await writeFile(path.join(directory, 'admin.json'), JSON.stringify({ port: address.port, token: 'synthetic-admin' }));
    const child = spawn(process.execPath, ['dist/legacy/services/bff/admin.js', 'storage-maintain'], { env: { ...process.env, CODEX_MOBILE_STATE: directory }, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    let output = '', errors = ''; child.stdout.on('data', bytes => { output += bytes; }); child.stderr.on('data', bytes => { errors += bytes; });
    const status = await new Promise((resolve, reject) => { child.once('error', reject); child.once('close', resolve); });
    assert.equal(status, 0, errors); assert.deepEqual(JSON.parse(output), { examined: 0, released: 0, retained: 0 });
    assert.doesNotMatch(output + errors, /synthetic-admin|SYNTHETIC_PRIVATE_TEXT|payloadHash/);
  } finally { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); }
});

test('maintenance denies missing phone and forged remote administration before source reads or file changes', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-maintenance-auth-'), directory = await mkdtemp(prefix), adapter = new MockCodex();
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-maintenance-admin', maintenance: false });
  try {
    let reads = 0; adapter.identity = async () => { reads++; throw Error('Unauthorized callers must not observe the source'); };
    for (const input of [ {}, { headers: { 'x-pc-admin': 'wrong' } }, { headers: { 'x-pc-admin': 'synthetic-maintenance-admin', 'x-forwarded-for': '127.0.0.1' }, remoteAddress: '192.0.2.5' } ]) {
      const response = await backend.app.inject({ method: 'POST', url: '/internal/storage/maintain', payload: {}, ...input }); assert.equal(response.statusCode, 401);
    }
    assert.equal(reads, 0); await assert.rejects(readFile(path.join(directory, 'uploads.json')), { code: 'ENOENT' });
  } finally { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); }
});

test('confirmed source delivery retains exact file bytes while complete source absence alone may release the pin', async () => {
  for (const evidence of ['queued', 'delivered', 'absent', 'unknown']) {
    const f = await fixture();
    try {
      await f.store.pin(f.scope, [f.uploaded.id], f.threadId, f.clientId); await f.store.confirmPin(f.scope, f.threadId, f.clientId);
      const result = await f.store.reconcileConfirmedPins(async (scope, threadId, clientId) => {
        assert.equal(scope, f.scope); assert.equal(threadId, f.threadId); assert.equal(clientId, f.clientId); return evidence;
      });
      assert.equal(result.released, evidence === 'delivered' || evidence === 'absent' ? 1 : 0);
      assert.equal(result.retained, evidence === 'delivered' ? 1 : 0);
      f.expire(); await f.reopened().expire();
      if (evidence === 'absent') await assert.rejects(access(f.file), { code: 'ENOENT' }); else await access(f.file);
    } finally { await f.close(); }
  }
});

test('a source absence result cannot release a concurrently rearmed confirmed pin', async () => {
  const f = await fixture(); let finish;
  try {
    await f.store.pin(f.scope, [f.uploaded.id], f.threadId, f.clientId); await f.store.confirmPin(f.scope, f.threadId, f.clientId);
    let entered; const started = new Promise(resolve => { entered = resolve; }), waiting = new Promise(resolve => { finish = resolve; });
    const work = f.store.reconcileConfirmedPins(async () => { entered(); await waiting; return 'absent'; });
    await started; await f.store.rearmPins(f.scope, f.threadId, f.clientId); finish();
    assert.equal((await work).released, 0); f.expire(); await f.reopened().expire(); await access(f.file);
  } finally { finish?.(); await f.close(); }
});

test('production history reconciliation retains all observed file paths before proving a different client absent', async () => {
  const f = await fixture(), adapter = new RealCodex('unused');
  try {
    adapter.epoch = 'synthetic-epoch'; adapter.identity = async () => 'synthetic-epoch';
    adapter.readSharedQueue = async () => ({ schemaVersion: 1, threadId: f.threadId, items: [], revision: 'stable', observedAt: 1, source: 'codex' });
    adapter.configureUploads(f.directory); // localImage paths are exact, independent of text rendering.
    const syntheticPaths = Array.from({ length: 300 }, (_, index) => path.join(f.directory, 'uploads', `synthetic-${index}.png`));
    syntheticPaths.push(f.file); const observed = [], calls = [];
    adapter.rpc.request = async (method) => {
      calls.push(method); assert.equal(method, 'thread/items/list', 'Proof reads cannot resume or write a native session');
      return { data: [{ turnId: 'synthetic-turn', item: { type: 'userMessage', id: 'another-client', clientId: 'another-client', content: syntheticPaths.map(file => ({ type: 'localImage', path: file })) } }], nextCursor: null };
    };
    // The store scope must match the existing host-scoped observer contract.
    const indexPath = path.join(f.directory, 'uploads.json'), index = JSON.parse(await readFile(indexPath, 'utf8'));
    Object.values(index.entries)[0].scope = f.scope + ':synthetic-device'; await writeFile(indexPath, JSON.stringify(index));
    const observerStore = new AttachmentStore(f.directory, () => 1000);
    adapter.setAttachmentObserver(async (epoch, paths) => { assert.equal(epoch, 'synthetic-epoch'); assert.ok(paths.length <= 256); observed.push(...paths); await observerStore.retainObserved(f.scope, paths); });
    assert.equal(await adapter.reconcileShared(f.threadId, [{ id: f.clientId, clientUserMessageId: f.clientId, input: [] }], 'synthetic-epoch'), 'absent');
    assert.ok(observed.includes(f.file), 'The last path beyond the 256-reference observation batch must remain protected');
    assert.ok(calls.length >= 2);
    f.expire(); await f.reopened().expire(); await access(f.file);
    assert.equal(Object.values(JSON.parse(await readFile(indexPath, 'utf8')).entries)[0].retained, true);
  } finally { await adapter.close(); await f.close(); }
});

test('failed delivered-pin persistence retains the original reservation and bytes across repair and restart', async () => {
  const f = await fixture();
  try {
    await f.store.pin(f.scope, [f.uploaded.id], f.threadId, f.clientId); await f.store.confirmPin(f.scope, f.threadId, f.clientId); f.refuse(true);
    await assert.rejects(f.store.reconcileConfirmedPins(async () => 'delivered'));
    const first = Object.values(JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8')).entries)[0]; assert.equal(first.pins[0].confirmed, true); assert.notEqual(first.retained, true);
    f.expire(); await f.reopened().expire(); await access(f.file);
    f.refuse(false); const repaired = await f.store.reconcileConfirmedPins(async () => 'delivered'); assert.equal(repaired.released, 1); assert.equal(repaired.retained, 1);
    await f.reopened().expire(); assert.equal(await readFile(f.file, 'utf8'), 'Protected exact bytes');
  } finally { await f.close(); }
});

test('bounded confirmed-pin inspection rotates past unknown identities without starving later safe cleanup', async () => {
  const f = await fixture();
  try {
    for (let i = 0; i < 3; i++) { await f.store.pin(f.scope, [f.uploaded.id], f.threadId, `synthetic-client-${i}`); await f.store.confirmPin(f.scope, f.threadId, `synthetic-client-${i}`); }
    const seen = [], probe = async (_scope, _thread, client) => { seen.push(client); return client === 'synthetic-client-2' ? 'absent' : 'unknown'; };
    assert.equal((await f.store.reconcileConfirmedPins(probe)).examined, 2); assert.deepEqual(seen, ['synthetic-client-0', 'synthetic-client-1']);
    assert.equal((await f.store.reconcileConfirmedPins(probe)).released, 1); assert.ok(seen.includes('synthetic-client-2'));
    f.expire(); await f.reopened().expire(); await access(f.file);
  } finally { await f.close(); }
});

for (const evidence of ['unknown', 'delivered', 'absent']) test(`an idle empty native queue uses ${evidence} history evidence before expiring its file`, async () => {
  const prefix = path.join(os.tmpdir(), 'codex-empty-queue-pin-'), directory = await mkdtemp(prefix), adapter = new MockCodex(true); let now = 1000;
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin', now: () => now, maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(), paired = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic history retention', operationId: randomUUID() } }); assert.equal(paired.statusCode, 200);
    const headers = { authorization: `Bearer ${paired.json().accessToken}` }, uploaded = await backend.app.inject({ method: 'POST', url: '/v1/attachments', headers, payload: { operationId: randomUUID(), name: 'synthetic.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Queue may have delivered this').toString('base64') } }); assert.equal(uploaded.statusCode, 200);
    adapter.queueReady = async () => false;
    const message = { operationId: randomUUID(), text: 'Synthetic queued input', model: null, effort: null, pluginIds: [], attachmentIds: [uploaded.json().id], delivery: 'queue' };
    const sent = await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers, payload: message }); assert.equal(sent.statusCode, 200, sent.body);
    const queue = await adapter.readSharedQueue('chat-03'); assert.equal(queue.items.length, 1);
    await adapter.mutateShared('chat-03', { operationId: randomUUID(), action: 'remove', itemId: queue.items[0].id, expectedRevision: queue.revision }, await adapter.identity());
    adapter.queueReady = async () => true;
    let proofs = 0;
    if (evidence !== 'unknown') adapter.reconcileShared = async (threadId, items) => { proofs++; assert.equal(threadId, 'chat-03'); assert.deepEqual(items.map(item => item.clientUserMessageId), [message.operationId]); return evidence; };
    const row = Object.values(JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')).entries)[0]; assert.equal(row.pins[0].confirmed, true);
    now = 86402000;
    const response = await backend.app.inject({ method: 'POST', url: '/internal/storage/maintain', headers: { 'x-pc-admin': 'synthetic-admin' }, payload: {} }); assert.equal(response.statusCode, 200, response.body);
    if (evidence === 'absent') await assert.rejects(access(row.data.path), { code: 'ENOENT' }); else await access(row.data.path);
    assert.equal(proofs, evidence === 'unknown' ? 0 : 1); assert.equal(adapter.sent.length, 0);
  } finally { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); }
});
