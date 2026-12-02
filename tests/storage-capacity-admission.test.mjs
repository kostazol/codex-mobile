import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { syncBuiltinESMExports } from 'node:module';
import path from 'node:path';
import os from 'node:os';
import { randomUUID, createHash } from 'node:crypto';
import { AttachmentStore } from '../dist/legacy/services/bff/composer.js';

const reserve = 64n * 1024n * 1024n;
const space = available => ({ bavail: available / 4096n, bfree: 10n ** 12n, bsize: 4096n, blocks: 10n ** 12n, files: 0n, ffree: 0n, type: 0n });
async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-capacity-admission-'), directory = await mkdtemp(prefix);
  const store = new AttachmentStore(directory), bytes = Buffer.alloc(512 * 1024, 29), input = { operationId: randomUUID(), name: 'capacity.bin', mimeType: 'application/octet-stream', size: bytes.length };
  await store.begin('synthetic-capacity', input);
  const file = Object.values(JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')).transfers)[0].data.path;
  return { directory, store, bytes, input, file,
    append() { return store.append('synthetic-capacity', input.operationId, 0, bytes.toString('base64')); },
    async close() { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

test('disk reserve refusal preserves an empty transfer and the same operation resumes exact bytes after space recovers', async t => {
  let available = reserve + 4n * 1024n * 1024n;
  t.mock.method(fs.promises, 'statfs', async () => space(available)); syncBuiltinESMExports();
  const f = await fixture(); available = 0n;
  try {
    await assert.rejects(f.append(), { status: 507, code: 'upload_storage_reserve' });
    assert.equal((await readFile(f.file)).length, 0);
    available = reserve + 4n * 1024n * 1024n;
    const resumed = await f.append(); assert.equal(resumed.offset, f.bytes.length);
    const completed = await f.store.complete('synthetic-capacity', f.input.operationId, f.bytes.length, createHash('sha256').update(f.bytes).digest('hex'));
    assert.deepEqual(await readFile((await f.store.resolve('synthetic-capacity', [completed.id]))[0].path), f.bytes);
  } finally { t.mock.restoreAll(); syncBuiltinESMExports(); await f.close(); }
});

test('unavailable disk measurement refuses a new chunk without pretending the disk is empty or writing bytes', async t => {
  let measured = true;
  t.mock.method(fs.promises, 'statfs', async () => { if (measured) return space(reserve + 4n * 1024n * 1024n); throw Object.assign(Error('Synthetic unavailable filesystem measurement'), { code: 'EIO' }); }); syncBuiltinESMExports();
  const f = await fixture(); measured = false;
  try {
    await assert.rejects(f.append(), { status: 503, code: 'storage_capacity_unavailable' });
    assert.equal((await readFile(f.file)).length, 0);
  } finally { t.mock.restoreAll(); syncBuiltinESMExports(); await f.close(); }
});

test('concurrent chunks cannot oversubscribe the same measured free disk reserve', { timeout: 15000 }, async t => {
  let available = reserve + 4n * 1024n * 1024n;
  t.mock.method(fs.promises, 'statfs', async () => space(available)); syncBuiltinESMExports();
  const a = await fixture(), second = { ...a.input, operationId: randomUUID(), name: 'second-capacity.bin' };
  await a.store.begin('synthetic-capacity', second);
  const file = Object.values(JSON.parse(await readFile(path.join(a.directory, 'uploads.json'), 'utf8')).transfers).find(row => row.data.name === second.name).data.path;
  let release, entered;
  const held = new Promise(done => { release = done; }), started = new Promise(done => { entered = done; });
  const originalOpen = fs.promises.open;
  available = reserve + 700n * 1024n;
  t.mock.method(fs.promises, 'open', async (...args) => {
    const handle = await originalOpen(...args);
    if (args[0] === a.file && args[1] === 'r+') {
      const write = handle.write.bind(handle);
      handle.write = async (...values) => { entered(); await held; return write(...values); };
    }
    return handle;
  }); syncBuiltinESMExports();
  let pending;
  try {
    pending = a.append();
    await Promise.race([started, pending.then(() => { throw Error('The first real writer did not reach its held boundary'); })]);
    await assert.rejects(a.store.append('synthetic-capacity', second.operationId, 0, a.bytes.toString('base64')), { status: 507, code: 'upload_storage_reserve' });
    assert.equal((await readFile(file)).length, 0);
    release(); await pending;
    assert.deepEqual(await readFile(a.file), a.bytes);
  } finally { release(); await pending?.catch(() => {}); t.mock.restoreAll(); syncBuiltinESMExports(); await a.close(); }
});
