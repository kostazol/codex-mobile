import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, writeFile, unlink, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { StorageCapacity, uploadReserveBytes } from '../dist/legacy/services/bff/storage-capacity.js';

test('capacity reservation releases after a real write error and does not deadlock a later file', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-capacity-write-'), directory = await mkdtemp(prefix);
  const capacity = new StorageCapacity(directory);
  try {
    await assert.rejects(capacity.withWrite(32, () => writeFile(directory, 'Synthetic invalid file target')));
    assert.equal((await capacity.snapshot()).reservedBytes, 0);
    const file = path.join(directory, 'synthetic.txt');
    await capacity.withWrite(32, () => writeFile(file, 'Synthetic successful file'));
    assert.equal(await readFile(file, 'utf8'), 'Synthetic successful file');
    assert.equal((await capacity.snapshot()).reservedBytes, 0);
  } finally { assert.ok(directory.startsWith(prefix)); await rm(directory, { recursive: true }); }
});
test('a zero-growth retry requires no new reservation or successful capacity probe', async () => {
  const capacity = new StorageCapacity('unused', { probe: async () => { throw Error('Synthetic probe outage'); } });
  assert.equal(await capacity.withWrite(0, async () => 'Same verified bytes'), 'Same verified bytes');
  assert.equal((await capacity.snapshot()).availableBytes, null);
  assert.equal((await capacity.snapshot()).measurementAvailable, false);
});
test('capacity uses current free space rather than a permanent accumulated upload quota', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-capacity-reclaim-'), directory = await mkdtemp(prefix);
  const capacity = new StorageCapacity(directory, { reserveBytes: 1024, probe: async () => ({ bavail: 2048n, bsize: 4096n }) });
  try {
    const file = path.join(directory, 'synthetic-reclaimed.bin'), bytes = Buffer.alloc(512 * 1024, 17);
    for (let count = 0; count < 20; count++) {
      await capacity.withWrite(bytes.length, () => writeFile(file, bytes));
      assert.deepEqual(await readFile(file), bytes);
      await unlink(file); // External reclamation, never performed by the capacity coordinator.
    }
    assert.equal((await capacity.snapshot()).reservedBytes, 0);
  } finally { assert.ok(directory.startsWith(prefix)); await rm(directory, { recursive: true }); }
});
test('operator reserve configuration accepts safe byte counts and rejects disabling malformed or overflowing values', () => {
  assert.equal(uploadReserveBytes(), 64 * 1024 * 1024); assert.equal(uploadReserveBytes(''), 64 * 1024 * 1024);
  assert.equal(uploadReserveBytes('1048576'), 1024 * 1024); assert.equal(uploadReserveBytes('134217728'), 128 * 1024 * 1024);
  for (const value of ['0', '-1', '1000', ' 1048576', '1e9', 'NaN', '1.5', '9007199254740992', '999999999999999999999999']) assert.throws(() => uploadReserveBytes(value));
});
test('capacity diagnostics clamp huge byte counts and distinguish invalid measurement from zero space', async () => {
  const huge = new StorageCapacity('unused', { probe: async () => ({ bavail: 2n ** 60n, bsize: 4096n }) });
  assert.equal((await huge.snapshot()).availableBytes, Number.MAX_SAFE_INTEGER); assert.equal((await huge.snapshot()).precisionClamped, true);
  const invalid = new StorageCapacity('unused', { probe: async () => ({ bavail: -1n, bsize: 4096n }) });
  assert.equal((await invalid.snapshot()).measurementAvailable, false); assert.equal((await invalid.snapshot()).availableBytes, null);
  let called = false;
  await assert.rejects(invalid.withWrite(1, async () => { called = true; }), { code: 'storage_capacity_unavailable' }); assert.equal(called, false);
});
