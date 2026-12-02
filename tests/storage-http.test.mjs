import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, writeFile, readdir, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID, createHash } from 'node:crypto';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { StorageCapacity } from '../dist/legacy/services/bff/storage-capacity.js';
import { JournalArchive } from '../dist/legacy/services/bff/journal-archive.js';
import { DatabaseSync } from 'node:sqlite';
import { execFile, spawnSync } from 'node:child_process';
import { promisify } from 'node:util';
import { setTimeout as delay } from 'node:timers/promises';

async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-storage-http-'), directory = await mkdtemp(prefix);
  let available = 1024n * 1024n * 1024n, outage = false;
  const capacity = new StorageCapacity(directory, { probe: async () => { if (outage) throw Error('Synthetic capacity outage'); return { bavail: available / 4096n, bsize: 4096n }; } });
  const adapter = new MockCodex(true), bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-storage-admin', storageCapacity: capacity, maintenance: false });
  const enrollment = await bff.auth.enrollment(), paired = await bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic capacity device', operationId: randomUUID() } });
  assert.equal(paired.statusCode, 200);
  const session = paired.json(), headers = { authorization: `Bearer ${session.accessToken}` };
  const request = (url, payload) => bff.app.inject({ url, headers, ...(payload ? { method: 'POST', payload } : {}) });
  const operationId = randomUUID(), bytes = Buffer.alloc(1024 * 1024, 31);
  return { directory, adapter, bff, session, capacity, request, operationId, bytes,
    low() { available = 0n; }, repair() { available = 1024n * 1024n * 1024n; outage = false; }, outage() { outage = true; },
    begin() { return request('/v1/attachment-transfers', { operationId, name: 'private-capacity-name.bin', mimeType: 'application/octet-stream', size: bytes.length }); },
    chunk(offset = 0) { return request(`/v1/attachment-transfers/${operationId}/chunks`, { offset, dataBase64: bytes.subarray(offset, offset + 512 * 1024).toString('base64') }); },
    async state() { return JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')); },
    async close() { await bff.app.close(); assert.ok(directory.startsWith(prefix)); await rm(directory, { recursive: true }); } };
}

test('authenticated HTTP low-space retry keeps the partial transfer and completes the same exact file', async () => {
  const f = await fixture();
  try {
    assert.equal((await f.begin()).statusCode, 200); assert.equal((await f.chunk()).statusCode, 200);
    const original = Object.values((await f.state()).transfers)[0].data;
    f.low(); const refused = await f.chunk(512 * 1024);
    assert.equal(refused.statusCode, 507); assert.equal(refused.json().error, 'upload_storage_reserve'); assert.equal(refused.json().retryable, true);
    assert.deepEqual(await readFile(original.path), f.bytes.subarray(0, 512 * 1024));
    assert.equal(Object.values((await f.state()).transfers)[0].data.id, original.id);
    f.repair(); assert.equal((await f.begin()).json().offset, 512 * 1024);
    assert.equal((await f.chunk(512 * 1024)).statusCode, 200);
    const complete = await f.request(`/v1/attachment-transfers/${f.operationId}/complete`, { size: f.bytes.length, sha256: createHash('sha256').update(f.bytes).digest('hex') });
    assert.equal(complete.statusCode, 200); assert.equal(complete.json().id, original.id);
    assert.deepEqual(await readFile(original.path), f.bytes); assert.equal(f.adapter.sent.length, 0);
  } finally { await f.close(); }
});

test('HTTP identical-overlap retry remains acknowledgeable during a capacity outage while new bytes are refused', async () => {
  const f = await fixture();
  try {
    assert.equal((await f.begin()).statusCode, 200); assert.equal((await f.chunk()).statusCode, 200);
    f.outage(); assert.equal((await f.begin()).json().offset, 512 * 1024);
    const overlap = await f.chunk(); assert.equal(overlap.statusCode, 200); assert.equal(overlap.json().offset, 512 * 1024);
    const growth = await f.chunk(512 * 1024);
    assert.equal(growth.statusCode, 503); assert.equal(growth.json().error, 'storage_capacity_unavailable'); assert.equal(growth.json().retryable, true);
    assert.equal((await readFile(Object.values((await f.state()).transfers)[0].data.path)).length, 512 * 1024);
    assert.equal((await f.capacity.snapshot()).availableBytes, null);
  } finally { await f.close(); }
});

test('storage diagnostics require authorization and expose bounded counts without private payloads or writes', async () => {
  const f = await fixture();
  try {
    await f.begin(); await f.chunk();
    const before = await readFile(path.join(f.directory, 'uploads.json')), files = await readdir(f.directory);
    assert.equal((await f.bff.app.inject({ url: '/v1/diagnostics' })).statusCode, 401);
    assert.equal((await f.bff.app.inject({ url: '/internal/storage' })).statusCode, 401);
    assert.equal((await f.bff.app.inject({ url: '/internal/storage', remoteAddress: '198.51.100.6', headers: { 'x-pc-admin': 'synthetic-storage-admin', 'x-forwarded-for': '127.0.0.1' } })).statusCode, 401);
    const response = await f.request('/v1/diagnostics'); assert.equal(response.statusCode, 200);
    const storage = response.json().storage;
    assert.equal(storage.disk.reserveBytes, 64 * 1024 * 1024); assert.equal(storage.disk.measurementAvailable, true);
    assert.equal(storage.uploads.counts.incompleteTransfers, 1); assert.equal(storage.uploads.counts.completedFiles, 0);
    assert.equal(storage.journals.operations.counts.hotRecords, 0);
    const text = JSON.stringify(storage);
    for (const forbidden of ['private-capacity-name', f.operationId, f.session.deviceId, f.session.accessToken, f.session.refreshToken, f.directory]) assert.ok(!text.includes(forbidden), 'Diagnostics must not expose private identity or payload');
    assert.ok(text.length < 8192);
    assert.deepEqual(await readFile(path.join(f.directory, 'uploads.json')), before);
    assert.deepEqual((await readdir(f.directory)).sort(), files.sort());
    const local = await f.bff.app.inject({ url: '/internal/storage', headers: { 'x-pc-admin': 'synthetic-storage-admin' } });
    assert.equal(local.statusCode, 200); assert.equal(local.json().storage.disk.reserveBytes, 64 * 1024 * 1024);
  } finally { await f.close(); }
});

test('diagnostics report missing or corrupt persisted storage as unavailable without empty fallback or repair', async () => {
  const f = await fixture();
  try {
    const operations = path.join(f.directory, 'operations.json'), uploads = path.join(f.directory, 'uploads.json');
    const marker = JSON.stringify({ schema: 2, archive: 1, rows: {} });
    await writeFile(operations, marker); await writeFile(uploads, '{invalid-synthetic-index'); f.outage();
    const response = await f.request('/v1/diagnostics'); assert.equal(response.statusCode, 200);
    const storage = response.json().storage;
    assert.equal(storage.disk.availableBytes, null); assert.equal(storage.disk.measurementAvailable, false);
    assert.equal(storage.uploads.available, false); assert.equal(storage.uploads.counts, null);
    assert.equal(storage.journals.operations.available, false); assert.equal(storage.journals.operations.archive.available, false); assert.equal(storage.journals.operations.archive.records, null);
    assert.equal(await readFile(operations, 'utf8'), marker); assert.equal(await readFile(uploads, 'utf8'), '{invalid-synthetic-index');
  } finally { await f.close(); }
});

test('storage diagnostics inspect real indexed receipts and preserve every hot archive and legacy-upload byte', async () => {
  const f = await fixture(), archive = new JournalArchive(f.directory, 'operations');
  try {
    const key = 'a'.repeat(24), privateRow = { hash: 'private-payload-hash', result: { operationId: randomUUID(), status: 'uncertain', action: 'send' }, privatePayload: 'NEVER_EXPOSE_THIS_RECEIPT' };
    await archive.put({ [key]: privateRow }, false); await archive.close();
    const marker = JSON.stringify({ schema: 2, archive: 1, rows: { ['b'.repeat(24)]: { hash: 'hot-private-hash', result: { operationId: randomUUID(), status: 'accepted', action: 'send' } } } });
    await writeFile(path.join(f.directory, 'operations.json'), marker);
    await f.begin(); await f.chunk(); await f.chunk(512 * 1024);
    await f.request(`/v1/attachment-transfers/${f.operationId}/complete`, { size: f.bytes.length, sha256: createHash('sha256').update(f.bytes).digest('hex') });
    const original = await f.state();
    const legacy = JSON.stringify({ schema: 1, entries: original.entries, transfers: {} });
    await writeFile(path.join(f.directory, 'uploads.json'), legacy);
    const archiveFile = path.join(f.directory, 'operations.archive.sqlite'), before = await readFile(archiveFile);
    const response = await f.request('/v1/diagnostics'), storage = response.json().storage;
    assert.equal(response.statusCode, 200); assert.equal(storage.journals.operations.available, true);
    assert.equal(storage.journals.operations.counts.hotRecords, 1); assert.equal(storage.journals.operations.archive.records, 1);
    assert.equal(storage.journals.operations.archive.referenced, true);
    assert.equal(storage.uploads.counts.completedFiles, 1); assert.equal(storage.uploads.counts.verifiedBytes, f.bytes.length);
    assert.ok(!JSON.stringify(storage).includes('NEVER_EXPOSE_THIS_RECEIPT'));
    assert.equal(await readFile(path.join(f.directory, 'uploads.json'), 'utf8'), legacy);
    assert.equal(await readFile(path.join(f.directory, 'operations.json'), 'utf8'), marker);
    assert.deepEqual(await readFile(archiveFile), before);
  } finally { await archive.close(); await f.close(); }
});

test('an archive lock cannot block BFF health while storage diagnostics are pending', async () => {
  const f = await fixture(), archive = new JournalArchive(f.directory, 'operations'); let db;
  try {
    await archive.put({ ['c'.repeat(24)]: { hash: 'synthetic', result: { operationId: randomUUID(), status: 'uncertain', action: 'send' } } }, false); await archive.close();
    await writeFile(path.join(f.directory, 'operations.json'), JSON.stringify({ schema: 2, archive: 1, rows: {} }));
    db = new DatabaseSync(path.join(f.directory, 'operations.archive.sqlite')); db.exec('BEGIN EXCLUSIVE');
    const pending = f.request('/v1/diagnostics'); await delay(100);
    const started = performance.now(), health = await f.bff.app.inject({ url: '/healthz' });
    assert.equal(health.statusCode, 200); assert.ok(performance.now() - started < 500, 'A diagnostic SQLite wait must stay off the BFF event loop');
    db.exec('ROLLBACK'); db.close(); db = undefined;
    assert.equal((await pending).json().storage.journals.operations.archive.records, 1);
  } finally { if (db) { db.exec('ROLLBACK'); db.close(); } await archive.close(); await f.close(); }
});

test('local storage status remains available without a native source and the admin CLI uses only the selected fixture', async () => {
  const f = await fixture();
  try {
    const address = await f.bff.app.listen({ host: '127.0.0.1', port: 0 }), port = Number(new URL(address).port);
    await writeFile(path.join(f.directory, 'admin.json'), JSON.stringify({ port, token: 'synthetic-storage-admin' }), { mode: 0o600 });
    f.adapter.identity = async () => { throw Error('Synthetic unavailable source'); };
    const local = await f.bff.app.inject({ url: '/internal/storage', headers: { 'x-pc-admin': 'synthetic-storage-admin' } });
    assert.equal(local.statusCode, 200); assert.equal(local.json().storage.disk.measurementAvailable, true);
    const result = await promisify(execFile)(process.execPath, ['dist/legacy/services/bff/admin.js', 'storage'], { cwd: process.cwd(), env: { ...process.env, CODEX_MOBILE_STATE: f.directory }, windowsHide: true, timeout: 10000 });
    assert.equal(JSON.parse(result.stdout).storage.disk.reserveBytes, 64 * 1024 * 1024);
  } finally { await f.close(); }
});

test('invalid startup reserve configuration cannot create a state lock or authorization records', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-invalid-reserve-'), directory = await mkdtemp(prefix);
  try {
    const result = spawnSync(process.execPath, ['dist/legacy/services/bff/main.js', '--mock'], { cwd: process.cwd(), env: { ...process.env, CODEX_MOBILE_STATE: directory, CODEX_MOBILE_UPLOAD_RESERVE_BYTES: '0' }, encoding: 'utf8', windowsHide: true, timeout: 10000 });
    assert.notEqual(result.status, 0); assert.match(result.stderr, /CODEX_MOBILE_UPLOAD_RESERVE_BYTES/);
    assert.deepEqual(await readdir(directory), []);
  } finally { assert.ok(directory.startsWith(prefix)); await rm(directory, { recursive: true }); }
});
