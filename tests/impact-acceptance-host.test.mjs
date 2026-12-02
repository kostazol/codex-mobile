import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdir, mkdtemp, readFile, readdir, rm, symlink, unlink, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { prepareImpactAcceptanceHost, removeImpactAcceptanceHost } from '../scripts/impact-acceptance-host.mjs';
import { impactDirectory } from '../scripts/impact-proof.mjs';
import { assertReleaseTree } from '../scripts/release-paths.mjs';

async function fixture(callback) {
  const root = await mkdtemp(path.join(os.tmpdir(), 'impact-acceptance-test-'));
  try {
    const attempt = randomUUID();
    const directory = path.join(root, impactDirectory, 'runs', attempt);
    const lock = path.join(root, '.local/validation-runner.lock');
    const execution = path.join(root, impactDirectory, 'execution.json');
    await mkdir(directory, { recursive: true });
    await writeFile(lock, String(process.ppid));
    await writeFile(execution, JSON.stringify({ state: 'running', attempt }));
    await callback({ root, attempt, directory, lock, execution });
  } finally {
    await assertReleaseTree(root);
    await rm(root, { recursive: true, force: true });
  }
}

async function publishFixture(runtime) {
  for (const extension of ['dll', 'deps.json', 'runtimeconfig.json']) {
    await writeFile(path.join(runtime, 'CodexMobile.AcceptanceHost.' + extension), extension);
  }
  await mkdir(path.join(runtime, 'runtimes'));
  await writeFile(path.join(runtime, 'runtimes', 'native.dll'), 'native dependency');
}

test('one owned run reuses exact C# runtime bytes and discards only its package', () => fixture(async ({ root, attempt, directory, lock, execution }) => {
  let builds = 0;
  let identity = 'one';
  const options = { fingerprint: async () => identity, publish: async runtime => {
    builds++;
    await publishFixture(runtime);
  } };
  const prepare = () => prepareImpactAcceptanceHost(root, directory, options);
  const dll = await prepare();
  assert.equal(await prepare(), dll);
  assert.equal(builds, 1);

  identity = 'changed C# source or SDK';
  await assert.rejects(prepare, /inputs or runtime bytes changed/);
  assert.equal(await readFile(dll, 'utf8'), 'dll');
  identity = 'one';
  await writeFile(path.join(path.dirname(dll), 'runtimes', 'native.dll'), 'modified bytes');
  await assert.rejects(prepare, /inputs or runtime bytes changed/);
  assert.equal(builds, 1);

  const retained = path.join(directory, 'raw-test-proof.json');
  await writeFile(retained, 'keep');
  await writeFile(execution, JSON.stringify({ state: 'failed', attempt }));
  await writeFile(lock, String(process.pid));
  await removeImpactAcceptanceHost(root, directory);
  assert.deepEqual(await readdir(directory), ['raw-test-proof.json']);
  assert.equal(await readFile(retained, 'utf8'), 'keep');
}));

test('a failed or changed publish leaves no reusable acceptance package', () => fixture(async ({ root, directory }) => {
  const prepare = options => prepareImpactAcceptanceHost(root, directory, options);
  await assert.rejects(prepare({
    fingerprint: async () => 'one',
    publish: async runtime => {
      await publishFixture(runtime);
      throw Error('simulated publish failure');
    },
  }), /simulated publish failure/);
  assert.deepEqual(await readdir(directory), []);
  let calls = 0;
  await assert.rejects(prepare({
    fingerprint: async () => ++calls,
    publish: publishFixture,
  }), /inputs changed during publish/);
  assert.deepEqual(await readdir(directory), []);
  await prepare({ fingerprint: async () => 'two', publish: publishFixture });
  assert.deepEqual(await readdir(directory), ['acceptance-host']);
}));

test('foreign and linked acceptance paths are rejected before publish or removal', () => fixture(async ({ root, directory, lock }) => {
  const options = { fingerprint: async () => 'one', publish: publishFixture };
  const prepare = () => prepareImpactAcceptanceHost(root, directory, options);
  await writeFile(lock, String(process.ppid + 1));
  await assert.rejects(prepare, /current owned impact run/);
  await assert.rejects(() => prepareImpactAcceptanceHost(root, path.join(directory, randomUUID()), options), /exact impact run directory/);
  await writeFile(lock, String(process.ppid));
  const linked = path.join(directory, 'acceptance-host');
  const protectedDirectory = path.join(root, '.local/bff');
  await mkdir(protectedDirectory);
  await writeFile(path.join(protectedDirectory, 'sentinel'), 'protected');
  await symlink(protectedDirectory, linked, process.platform === 'win32' ? 'junction' : 'dir');
  try {
    await assert.rejects(prepare, /linked or symbolic/);
    await writeFile(lock, String(process.pid));
    await assert.rejects(() => removeImpactAcceptanceHost(root, directory), /linked or symbolic/);
    assert.equal(await readFile(path.join(protectedDirectory, 'sentinel'), 'utf8'), 'protected');
  } finally {
    await unlink(linked);
  }
}));
