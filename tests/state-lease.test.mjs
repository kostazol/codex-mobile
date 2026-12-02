import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { mkdir, mkdtemp, readFile, rm, rmdir, stat, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { acquireBffState, stateRecoveryDirectory, withStateLeaseGuard } from '../dist/legacy/services/bff/state-lease.js';
import { offlineBackup } from '../dist/legacy/services/bff/storage-backup.js';

test('concurrent startup recovers a dead BFF lease exactly once and excludes snapshots', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-state-lease-'));
  const lock = join(directory, 'instance.lock');
  let release;
  try {
    const dead = await new Promise((resolve, reject) => {
      const child = execFile(process.execPath, ['-e', ''], error => error ? reject(error) : resolve(child.pid));
    });
    await writeFile(lock, JSON.stringify({ pid: dead, port: 8787 }));
    const contenders = await Promise.allSettled([acquireBffState(directory, 8787), acquireBffState(directory, 8789)]);
    const owners = contenders.filter(result => result.status === 'fulfilled');
    release = owners[0]?.value;
    assert.equal(owners.length, 1);
    assert.equal(contenders.find(result => result.status === 'rejected').reason.code, 'storage_in_use');
    const live = await readFile(lock, 'utf8');
    assert.equal(JSON.parse(live).pid, process.pid);
    await assert.rejects(offlineBackup(directory), { code: 'storage_in_use' });
    assert.equal(await readFile(lock, 'utf8'), live);
    await release();
    release = undefined;
    await assert.rejects(stat(lock), { code: 'ENOENT' });
    await withStateLeaseGuard(directory, async () => {
      await assert.rejects(acquireBffState(directory, 8787), { code: 'storage_in_use' });
      await assert.rejects(offlineBackup(directory), { code: 'storage_in_use' });
    });
    const guard = join(directory, stateRecoveryDirectory);
    await mkdir(guard); // Simulate an interrupted holder in the isolated fixture.
    const abandoned = { code: 'storage_in_use', message: /\.instance-recovery.*docs\/operations\.md/ };
    await assert.rejects(acquireBffState(directory, 8787), abandoned);
    await assert.rejects(offlineBackup(directory), abandoned);
    assert.ok((await stat(guard)).isDirectory());
    await rmdir(guard);
    release = await acquireBffState(directory, 8787);
    await release();
    release = undefined;
    const snapshot = JSON.stringify({ pid: dead, kind: 'snapshot', snapshotId: 'synthetic' });
    await writeFile(lock, snapshot);
    await assert.rejects(acquireBffState(directory, 8787), { code: 'storage_in_use' });
    assert.equal(await readFile(lock, 'utf8'), snapshot);
  } finally {
    await release?.();
    await rm(directory, { recursive: true, force: true });
  }
});
