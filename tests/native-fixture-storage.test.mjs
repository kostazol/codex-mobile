import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdir, mkdtemp, readFile, rename, rm, stat, unlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { createNativeFixture } from '../scripts/native-fixture-storage.mjs';

const sourceEvidence = JSON.stringify({ runtime: 'synthetic-node-reference', httpApi: false, historyReads: 2, sent: 0 });

async function workspace(t) {
  const directory = await mkdtemp(path.join(tmpdir(), 'cm-native-fixture-'));
  t.after(() => rm(directory, { recursive: true, force: true }));
  return directory;
}

async function syntheticFixture(root) {
  const fixture = await createNativeFixture(root);
  await writeFile(path.join(fixture.directory, 'source-fixture-evidence.json'), sourceEvidence);
  return fixture;
}

test('accepted native fixture disposal keeps adjacent legacy state and the production directory', async t => {
  const root = await workspace(t);
  const protectedPaths = ['.local/bff', '.local/ui-bff-Legacy', 'artifacts/ui-result'];
  for (const relative of protectedPaths) {
    await mkdir(path.join(root, relative), { recursive: true });
    await writeFile(path.join(root, relative, 'keep.txt'), relative);
  }
  const fixture = await syntheticFixture(root);
  const uploads = path.join(fixture.directory, 'uploads');
  await mkdir(uploads);
  await writeFile(path.join(uploads, 'fixture.bin'), 'test bytes');
  assert.deepEqual(await fixture.disposeAfterAcceptance(), { files: 2, bytes: Buffer.byteLength(sourceEvidence + 'test bytes') });
  await assert.rejects(stat(fixture.directory), { code: 'ENOENT' });
  for (const relative of protectedPaths) assert.equal(await readFile(path.join(root, relative, 'keep.txt'), 'utf8'), relative);
});

test('native fixture disposal keeps pins and any remaining lease admin or push state', async t => {
  const fixture = await syntheticFixture(await workspace(t));
  for (const name of ['.retain', 'instance.lock', 'admin.json', 'push-v1.json']) {
    const file = path.join(fixture.directory, name);
    await writeFile(file, 'retain');
    assert.equal(await fixture.disposeAfterAcceptance(), null);
    assert.equal(await readFile(file, 'utf8'), 'retain');
    assert.equal(await readFile(path.join(fixture.directory, 'source-fixture-evidence.json'), 'utf8'), sourceEvidence);
    await unlink(file);
  }
});

test('native fixture disposal refuses unknown sources and a replaced directory', async t => {
  const root = await workspace(t);
  const fixture = await createNativeFixture(root);
  const evidence = path.join(fixture.directory, 'source-fixture-evidence.json');
  await writeFile(evidence, '{}');
  await assert.rejects(fixture.disposeAfterAcceptance(), /synthetic native source/);
  assert.equal(await readFile(evidence, 'utf8'), '{}');
  const saved = path.join(root, '.local/saved-native-fixture');
  await rename(fixture.directory, saved);
  await mkdir(fixture.directory);
  await writeFile(evidence, sourceEvidence);
  await assert.rejects(fixture.disposeAfterAcceptance(), /ownership changed/);
  assert.equal(await readFile(evidence, 'utf8'), sourceEvidence);
  assert.equal(await readFile(path.join(saved, 'source-fixture-evidence.json'), 'utf8'), '{}');
});
