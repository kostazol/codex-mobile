import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdir, mkdtemp, readFile, readdir, rm, symlink, unlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { withPerformanceReinspection } from '../scripts/performance-reinspection-storage.mjs';

async function fixture(t) {
  const workspace = await mkdtemp(path.join(tmpdir(), 'cm-reinspection-'));
  t.after(() => rm(workspace, { recursive: true, force: true }));
  const producer = path.join(workspace, 'artifacts/performance-before/artifact-inspection');
  await mkdir(producer, { recursive: true });
  await writeFile(path.join(producer, 'artifact.apk'), 'durable producer APK');
  return { workspace, producer, scratch: path.join(workspace, '.local/performance-reinspection') };
}

test('only a successful reinspection is disposed and producer bytes are retained', async t => {
  const { workspace, producer, scratch } = await fixture(t);
  let failed;
  await assert.rejects(withPerformanceReinspection(workspace, async directory => {
    failed = directory;
    await writeFile(path.join(directory, 'diagnostic.txt'), 'failure evidence');
    throw Error('Reinspection comparison failed.');
  }), /comparison failed/);
  const result = await withPerformanceReinspection(workspace, async directory => {
    const output = path.join(directory, 'before/candidate/artifact-123456');
    await mkdir(output, { recursive: true });
    await writeFile(path.join(output, 'artifact.apk'), 'temporary inspection APK');
    return { passed: true };
  });
  assert.deepEqual(result, { passed: true });
  assert.deepEqual(await readdir(scratch), [path.basename(failed)]);
  assert.equal(await readFile(path.join(failed, 'diagnostic.txt'), 'utf8'), 'failure evidence');
  assert.equal(await readFile(path.join(producer, 'artifact.apk'), 'utf8'), 'durable producer APK');
});

test('a linked entry stops scratch cleanup before any files are removed', async t => {
  const { workspace, producer } = await fixture(t);
  let directory, link;
  try {
    await withPerformanceReinspection(workspace, async attempt => {
      directory = attempt;
      await writeFile(path.join(directory, 'inspection.txt'), 'keep for review');
      link = path.join(directory, 'producer-link');
      await symlink(producer, link, process.platform === 'win32' ? 'junction' : 'dir');
    });
    assert.equal(await readFile(path.join(directory, 'inspection.txt'), 'utf8'), 'keep for review');
    assert.equal(await readFile(path.join(producer, 'artifact.apk'), 'utf8'), 'durable producer APK');
  } finally {
    if (link) await unlink(link).catch(error => { if (error.code !== 'ENOENT') throw error; });
  }
});
