import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rmdir, rm, readFile, readdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID, createHash } from 'node:crypto';
import { AttachmentStore } from '../dist/legacy/services/bff/composer.js';

const scope = 'synthetic-upload-device';
async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-upload-storage-'), directory = await mkdtemp(prefix);
  let now = 1000;
  const store = new AttachmentStore(directory, () => now);
  const metadata = async () => JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8').catch(error => { if (error.code === 'ENOENT') return '{"entries":{},"transfers":{}}'; throw error; }));
  const blocker = path.join(directory, 'uploads.json.tmp');
  async function prepare() {
    const operationId = randomUUID(), bytes = Buffer.from('Synthetic original uploaded bytes.\n');
    const input = { operationId, name: 'original.txt', mimeType: 'text/plain', size: bytes.length };
    await store.begin(scope, input); await store.append(scope, operationId, 0, bytes.toString('base64'));
    const transfer = Object.values((await metadata()).transfers).find(row => row.data.name === input.name);
    return { operationId, input, bytes, file: transfer.data.path, complete: () => store.complete(scope, operationId, bytes.length, createHash('sha256').update(bytes).digest('hex')) };
  }
  const another = () => store.upload(scope, { operationId: randomUUID(), name: 'independent.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Independent synthetic bytes').toString('base64') });
  return { directory, store, blocker, metadata, prepare, another, reopen() { return new AttachmentStore(directory, () => now); }, expire() { now += 86400001; },
    async close() { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

test('failed upload completion cannot leak a volatile attachment through an unrelated commit', async () => {
  const f = await fixture();
  try {
    const original = await f.prepare(); await mkdir(f.blocker);
    await assert.rejects(original.complete()); await rmdir(f.blocker);
    await f.another();
    const data = await f.metadata();
    assert.equal(Object.values(data.entries).some(row => row.data.path === original.file), false);
    assert.ok(Object.values(data.transfers).some(row => row.data.path === original.file));
    assert.deepEqual(await readFile(original.file), original.bytes);
    const completed = await original.complete();
    assert.equal((await f.reopen().resolve(scope, [completed.id]))[0].path, original.file);
  } finally { await f.close(); }
});

test('failed upload allocation cannot leave unjournalled private files', async () => {
  const f = await fixture();
  try {
    await f.another(); await mkdir(f.blocker);
    await assert.rejects(f.store.begin(scope, { operationId: randomUUID(), name: 'failed.txt', mimeType: 'text/plain', size: 10 }));
    const data = await f.metadata(), known = new Set([...Object.values(data.entries), ...Object.values(data.transfers)].map(row => path.basename(row.data.path)));
    const physical = await readdir(path.join(f.directory, 'uploads'));
    assert.deepEqual(physical.filter(name => !known.has(name)), []);
  } finally { await f.close(); }
});

test('failed legacy upload allocation cannot leave unjournalled private files', async () => {
  const f = await fixture();
  try {
    await f.another(); await mkdir(f.blocker); await assert.rejects(f.another());
    const data = await f.metadata(), known = new Set([...Object.values(data.entries), ...Object.values(data.transfers)].map(row => path.basename(row.data.path)));
    assert.deepEqual((await readdir(path.join(f.directory, 'uploads'))).filter(name => !known.has(name)), []);
  } finally { await f.close(); }
});

test('failed attachment pin cannot leak through a later unrelated successful commit', async () => {
  const f = await fixture();
  try {
    const original = await f.prepare(), attachment = await original.complete(); await mkdir(f.blocker);
    await assert.rejects(f.store.pin(scope, [attachment.id], 'synthetic-chat', 'synthetic-client')); await rmdir(f.blocker);
    await f.another();
    const row = Object.values((await f.metadata()).entries).find(row => row.data.id === attachment.id);
    assert.equal(row.pins?.length || 0, 0);
    await f.store.pin(scope, [attachment.id], 'synthetic-chat', 'synthetic-client');
  } finally { await f.close(); }
});

test('failed pin removal keeps the original protected through unrelated commit expiry and restart', async () => {
  const f = await fixture();
  try {
    const original = await f.prepare(), attachment = await original.complete();
    await f.store.pin(scope, [attachment.id], 'synthetic-chat', 'synthetic-client'); await mkdir(f.blocker);
    await assert.rejects(f.store.unpin(scope, 'synthetic-chat', 'synthetic-client')); await rmdir(f.blocker);
    await f.another(); f.expire(); await f.store.expire();
    assert.deepEqual(await readFile(original.file), original.bytes);
    const restored = new AttachmentStore(f.directory, () => 86402000); await restored.expire();
    assert.equal((await restored.resolve(scope, [attachment.id]))[0].path, original.file);
  } finally { await f.close(); }
});

test('failed cancellation metadata cannot delete an original still in the durable active transfer index', async () => {
  const f = await fixture();
  try {
    const original = await f.prepare(); await mkdir(f.blocker);
    await assert.rejects(f.store.cancel(scope, original.operationId));
    assert.ok(Object.values((await f.metadata()).transfers).some(row => row.data.path === original.file));
    assert.deepEqual(await readFile(original.file), original.bytes);
    await rmdir(f.blocker);
    await f.store.cancel(scope, original.operationId);
    await assert.rejects(readFile(original.file), { code: 'ENOENT' });
  } finally { await f.close(); }
});

test('failed expiry metadata cannot delete bytes still indexed as an active transfer', async () => {
  const f = await fixture();
  try {
    const original = await f.prepare(); f.expire(); await mkdir(f.blocker);
    await assert.rejects(f.store.expire());
    assert.deepEqual(await readFile(original.file), original.bytes);
    assert.ok(Object.values((await f.metadata()).transfers).some(row => row.data.path === original.file));
  } finally { await f.close(); }
});

test('a repaired upload index can initialize on the same instance after a failed read', async () => {
  const f = await fixture();
  try {
    await writeFile(path.join(f.directory, 'uploads.json'), '{invalid-synthetic-json');
    await assert.rejects(f.another());
    await writeFile(path.join(f.directory, 'uploads.json'), JSON.stringify({ schema: 1, retentionVersion: 1, entries: {}, transfers: {} }));
    assert.ok((await f.another()).id);
  } finally { await f.close(); }
});
