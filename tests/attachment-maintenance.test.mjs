import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rmdir, rm, readFile, writeFile, rename } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { AttachmentStore } from '../dist/legacy/services/bff/composer.js';
import { AttachmentStore as LegacyStore } from '../dist/tests/fixtures/legacy-attachment-store-v1.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';

const now = () => 1000, scope = 'synthetic-scope';
async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-upload-maintenance-'), directory = await mkdtemp(prefix);
  const file = path.join(directory, 'uploads.json');
  const metadata = async () => JSON.parse(await readFile(file, 'utf8'));
  const bytes = Buffer.from('Synthetic exact pending file.\n');
  const input = { operationId: randomUUID(), name: 'pending.txt', mimeType: 'text/plain', size: bytes.length };
  return { directory, metadata, bytes, input,
    async prepare(store) { await store.begin(scope, input); await store.append(scope, input.operationId, 0, bytes.toString('base64')); return Object.values((await metadata()).transfers)[0].data.path; },
    async close() { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

test('schema-one uploads migrate without losing bytes pins or IDs and the real old reader refuses schema two', async () => {
  const f = await fixture();
  try {
    const old = new LegacyStore(f.directory, now);
    const original = await old.upload(scope, { ...f.input, dataBase64: f.bytes.toString('base64') });
    await old.pin(scope, [original.id], 'synthetic-thread', 'synthetic-client');
    assert.equal((await f.metadata()).schema, 1);
    const current = new AttachmentStore(f.directory, now), files = await current.resolve(scope, [original.id]);
    assert.deepEqual(await readFile(files[0].path), f.bytes);
    await current.pin(scope, [original.id], 'synthetic-thread', 'synthetic-client-two');
    const data = await f.metadata(), row = Object.values(data.entries)[0];
    assert.equal(data.schema, 2); assert.equal(row.data.id, original.id); assert.equal(row.pins.length, 2);
    await assert.rejects(new LegacyStore(f.directory, now).resolve(scope, [original.id]), /Unsupported attachment schema/);
    assert.deepEqual(await readFile(files[0].path), f.bytes);
  } finally { await f.close(); }
});

test('failed unlink leaves a durable deletion plan that restart finishes without deleting untracked legacy bytes', async () => {
  const f = await fixture();
  try {
    const store = new AttachmentStore(f.directory, now), file = await f.prepare(store), temporary = file + '.synthetic-held';
    const untracked = path.join(f.directory, 'uploads', 'untracked-old-account-file.bin');
    await writeFile(untracked, 'Synthetic unknown legacy bytes');
    await rename(file, temporary); await mkdir(file);
    await assert.rejects(store.cancel(scope, f.input.operationId));
    const data = await f.metadata();
    assert.equal(Object.keys(data.transfers).length, 0);
    assert.ok(Object.values(data.garbage).some(row => row.path === file));
    await rmdir(file); await rename(temporary, file);
    await new AttachmentStore(f.directory, now).expire();
    await assert.rejects(readFile(file), { code: 'ENOENT' });
    assert.equal(Object.keys((await f.metadata()).garbage).length, 0);
    assert.equal(await readFile(untracked, 'utf8'), 'Synthetic unknown legacy bytes');
  } finally { await f.close(); }
});

test('failed deletion-plan finalization retains a restart-safe tombstone instead of an active missing file', async () => {
  const f = await fixture(); let refuseFinalization = false;
  try {
    const store = new AttachmentStore(f.directory, now, async (file, text) => {
      const value = JSON.parse(text);
      if (refuseFinalization && !Object.keys(value.transfers).length && !Object.keys(value.garbage).length) throw Object.assign(Error('Synthetic finalization failure'), { code: 'ENOSPC' });
      await writePrivateFile(file, text);
    });
    const file = await f.prepare(store); refuseFinalization = true;
    await assert.rejects(store.cancel(scope, f.input.operationId));
    const data = await f.metadata();
    assert.equal(Object.keys(data.transfers).length, 0);
    assert.ok(Object.values(data.garbage).some(row => row.path === file));
    await assert.rejects(readFile(file), { code: 'ENOENT' });
    await new AttachmentStore(f.directory, now).expire();
    assert.equal(Object.keys((await f.metadata()).garbage).length, 0);
  } finally { await f.close(); }
});

test('failed physical allocation resumes its durable reservation with the same file identity', async () => {
  const f = await fixture(); let obstruct = true, allocated;
  try {
    const store = new AttachmentStore(f.directory, now, async (file, text) => {
      await writePrivateFile(file, text);
      const row = Object.values(JSON.parse(text).transfers)[0];
      if (obstruct && row) { obstruct = false; allocated = row.data; await mkdir(allocated.path); }
    });
    await assert.rejects(store.begin(scope, f.input), { code: 'upload_changed' });
    assert.equal(Object.values((await f.metadata()).transfers)[0].data.id, allocated.id);
    await rmdir(allocated.path);
    const resumed = await new AttachmentStore(f.directory, now).begin(scope, f.input);
    assert.equal(resumed.offset, 0);
    assert.equal(Object.values((await f.metadata()).transfers)[0].data.id, allocated.id);
    assert.equal((await readFile(allocated.path)).length, 0);
  } finally { await f.close(); }
});

for (const observation of [false, true]) {
  test(`failed proven retention remains protected until durable repair and restart (${observation ? 'observed history' : 'explicit retention'})`, async () => {
    const f = await fixture(); let clock = 1000;
    try {
      const store = new AttachmentStore(f.directory, () => clock), ownedScope = 'synthetic:phone';
      const original = await store.upload(ownedScope, { ...f.input, dataBase64: f.bytes.toString('base64') });
      const file = (await store.resolve(ownedScope, [original.id]))[0].path;
      const blocker = path.join(f.directory, 'uploads.json.tmp'); await mkdir(blocker);
      await assert.rejects(observation ? store.retainObserved('synthetic', [file]) : store.retain(ownedScope, [original.id]));
      await rmdir(blocker); clock += 86400001;
      await store.expire(); assert.deepEqual(await readFile(file), f.bytes);
      assert.equal(Object.values((await f.metadata()).entries)[0].retained, true);
      await new AttachmentStore(f.directory, () => clock).expire();
      assert.deepEqual(await readFile(file), f.bytes);
    } finally { await f.close(); }
  });
}
