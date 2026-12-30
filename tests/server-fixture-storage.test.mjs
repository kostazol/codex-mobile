import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import fs from 'node:fs';
import { link, mkdir, mkdtemp, readFile, readdir, rename, rm, rmdir, symlink, unlink, writeFile } from 'node:fs/promises';
import { syncBuiltinESMExports } from 'node:module';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { applyLegacyFixtureCleanup, createLegacyFixtureBackup, createLegacyFixtureDirectory, planLegacyFixtureCleanup, planLegacyFixtureResume, removeSuccessfulLegacyReceiptFixtures, resumeLegacyFixtureCleanup } from '../scripts/server-fixture-storage.mjs';
import { selectedLegacyReceiptFixtureFamilies, unclassifiedLegacyFixtureClasses } from '../scripts/server-fixtures.mjs';
import { serverClassesInSource } from '../scripts/dev-scope.mjs';

test('reviewed C# module selectors use their owned oracle families in full-generator order', async () => {
  const { modules } = JSON.parse(await readFile(new URL('../contracts/test-impact.json', import.meta.url), 'utf8'));
  const expected = {
    'server-status': ['usage'],
    'server-projects': ['catalog', 'queue-command', 'lifecycle'],
    'server-push': ['queue-command', 'push-relay', 'push-bridge', 'push-observer'],
    'server-auth': ['auth'],
    'server-storage': ['queue-claim', 'storage'],
    'server-source': ['ipc', 'status', 'owner', 'usage', 'catalog', 'observation', 'retry', 'answer', 'composer', 'composer-control', 'queue-command', 'goal', 'message'],
    'wire-protocol': ['account'],
    'server-history': ['history', 'timeline', 'native-events', 'native-history', 'lazy-projection', 'lazy-index', 'media'],
    desktop: [],
  };
  for (const [module, families] of Object.entries(expected))
    assert.deepEqual(selectedLegacyReceiptFixtureFamilies(modules[module].csharp), families, module);
});

test('every explicit C# impact selector has a reviewed or intentionally full oracle classification', async () => {
  const { modules } = JSON.parse(await readFile(new URL('../contracts/test-impact.json', import.meta.url), 'utf8'));
  const classes = Object.values(modules).flatMap(module => module.csharp ?? []);
  assert.deepEqual(unclassifiedLegacyFixtureClasses(classes), []);
  const directory = new URL('../server/CodexMobile.Tests/', import.meta.url);
  for (const file of (await readdir(directory)).filter(f => f.endsWith('.cs'))) {
    const source = await readFile(new URL(file, directory), 'utf8');
    const suites = serverClassesInSource(source);
    if (/\[(?:Fact|Theory)\b/.test(source)) assert.ok(suites.length, 'Review test declarations in ' + file);
    assert.deepEqual(unclassifiedLegacyFixtureClasses(suites), [], file);
  }
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['AttachmentStoreTests', 'AttachmentApiTests']), ['upload', 'attachment-api']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['PcQueueNativeTests', 'NativeQueueImageTests', 'StorageNativeTests']), ['queue-command']);
  assert.deepEqual(unclassifiedLegacyFixtureClasses(['*', 'ReceiptCompatibilityTests', 'UnreviewedTests']), ['UnreviewedTests']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['ComposerControlHttpTests']), ['composer-control']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['StorageLifetimeTests']), ['queue-command']);
  assert.equal(selectedLegacyReceiptFixtureFamilies(['ReceiptCompatibilityTests', 'GoalTests']), null);
});
test('fixture selection keeps transitive readers and defaults to a full corpus for unknown classes', () => {
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['GoalTests']), ['goal']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['DesktopProjectCreationTests']), ['lifecycle']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['PushObserverTests', 'NativeChatHttpTests']), ['queue-command', 'push-observer']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['NativeThreadTitleTests']), ['message']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['ChatHttpTests', 'ChatLifecycleTests']), ['chat-api', 'lifecycle', 'message']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['BackgroundHistoryTests']), ['lazy-index']);
  assert.deepEqual(selectedLegacyReceiptFixtureFamilies(['SourceLifecycleTests', 'HttpTests']), []);
  assert.equal(selectedLegacyReceiptFixtureFamilies(['NativeSourceTests', 'UnreviewedTests']), null);
  assert.equal(selectedLegacyReceiptFixtureFamilies(['NativeSourceTests', '*']), null);
  assert.equal(selectedLegacyReceiptFixtureFamilies([]), null);
  assert.equal(selectedLegacyReceiptFixtureFamilies(), null);
});

const future = () => Date.now() + 3 * 24 * 60 * 60 * 1000;
const linkType = process.platform === 'win32' ? 'junction' : 'dir';

async function workspace(t) {
  const root = await mkdtemp(path.join(tmpdir(), 'codex-mobile-fixture-storage-'));
  t.after(async () => {
    const boundary = path.resolve(tmpdir()) + path.sep;
    assert.ok(root.startsWith(boundary) && path.basename(root).startsWith('codex-mobile-fixture-storage-'));
    await rm(root, { recursive: true, force: true });
  });
  return root;
}

async function oldCorpus(root) {
  const directory = path.join(root, '.local/server-compatibility', randomUUID());
  await mkdir(directory, { recursive: true });
  const rows = Array(280).fill(null);
  await writeFile(path.join(directory, 'cases.json'), JSON.stringify({
    scope: 'fixture-host:fixture-phone', epoch: 'fixture-account', sourceId: 'fixture-source-thread', commands: rows, branches: rows,
  }));
  return directory;
}

function backupCompanion(t, directory) {
  const backup = createLegacyFixtureBackup(directory);
  t.after(async () => {
    assert.equal(path.dirname(backup), path.resolve(tmpdir()));
    assert.match(path.basename(backup), /^codex-mobile-backup-[a-z0-9]{6}$/i);
    await rm(backup, { recursive: true, force: true });
  });
  return backup;
}

test('successful fixture cleanup removes the owned corpus, backup and internal junctions', async t => {
  const root = await workspace(t);
  const directory = await createLegacyFixtureDirectory(root);
  const backup = backupCompanion(t, directory);
  const data = path.join(directory, 'data');
  const backupData = path.join(backup, 'data');
  await mkdir(data);
  await mkdir(backupData);
  await writeFile(path.join(data, 'synthetic'), 'synthetic');
  await writeFile(path.join(backupData, 'synthetic'), 'synthetic backup');
  await symlink(data, path.join(directory, 'alias'), linkType);
  await symlink(backupData, path.join(backup, 'alias'), linkType);
  const foreign = await oldCorpus(root);
  assert.throws(() => createLegacyFixtureBackup(foreign), /owned fixture/);
  assert.throws(() => createLegacyFixtureBackup(directory), /one backup companion/);
  await assert.rejects(removeSuccessfulLegacyReceiptFixtures(foreign), /created by this runner/);
  await removeSuccessfulLegacyReceiptFixtures(directory);
  await assert.rejects(readFile(path.join(data, 'synthetic')), { code: 'ENOENT' });
  await assert.rejects(readFile(path.join(backup, 'fixture-owner')), { code: 'ENOENT' });
  await assert.rejects(readFile(path.join(backupData, 'synthetic')), { code: 'ENOENT' });
  assert.ok(await readFile(path.join(foreign, 'cases.json')));
});

test('backup cleanup preserves the corpus and companion when pinned or ownership and links are unsafe', async t => {
  const root = await workspace(t);
  const directory = await createLegacyFixtureDirectory(root);
  const backup = backupCompanion(t, directory);
  const marker = path.join(backup, 'fixture-owner');
  const pin = path.join(directory, '.retain');
  const sentinel = path.join(root, 'unrelated');
  const evidence = path.join(directory, 'diagnostic');
  await writeFile(sentinel, 'keep unrelated data');
  await writeFile(evidence, 'keep corpus diagnostics');

  await writeFile(pin, 'keep both');
  await removeSuccessfulLegacyReceiptFixtures(directory);
  assert.equal(await readFile(marker, 'utf8'), directory);
  assert.equal(await readFile(evidence, 'utf8'), 'keep corpus diagnostics');
  await unlink(pin);

  await writeFile(marker, root);
  await assert.rejects(removeSuccessfulLegacyReceiptFixtures(directory), /backup ownership changed/);
  assert.equal(await readFile(evidence, 'utf8'), 'keep corpus diagnostics');
  await writeFile(marker, directory);

  const escaping = path.join(backup, 'escape');
  await symlink(root, escaping, linkType);
  try {
    await assert.rejects(removeSuccessfulLegacyReceiptFixtures(directory), /link outside/);
  } finally {
    await unlink(escaping);
  }
  const hardlink = path.join(backup, 'hardlink');
  await link(sentinel, hardlink);
  try {
    await assert.rejects(removeSuccessfulLegacyReceiptFixtures(directory), /Unexpected fixture filesystem entry/);
  } finally {
    await unlink(hardlink);
  }
  assert.equal(await readFile(marker, 'utf8'), directory);
  assert.equal(await readFile(evidence, 'utf8'), 'keep corpus diagnostics');
  assert.equal(await readFile(sentinel, 'utf8'), 'keep unrelated data');
  await removeSuccessfulLegacyReceiptFixtures(directory);
});

test('historical cleanup requires the unchanged reviewed plan and an idle runner', async t => {
  const root = await workspace(t);
  const disposable = await oldCorpus(root);
  const pinned = await oldCorpus(root);
  await writeFile(path.join(pinned, '.retain'), 'keep');
  const managed = await createLegacyFixtureDirectory(root);
  await writeFile(path.join(managed, 'failure.txt'), 'kept for diagnosis');
  const foreign = await oldCorpus(root);
  const production = path.join(root, '.local/bff');
  await mkdir(production);
  await writeFile(path.join(production, 'sentinel'), 'keep production');
  const outside = path.join(foreign, 'outside');
  await symlink(production, outside, linkType);

  assert.equal((await planLegacyFixtureCleanup(root)).selected.length, 0);
  const now = future();
  const plan = await planLegacyFixtureCleanup(root, now);
  assert.deepEqual(plan.selected.map(entry => entry.id), [path.basename(disposable)]);
  assert.equal(plan.preserved.managedOrPinned, 2);
  assert.equal(plan.preserved.unknownOrUnsafe, 1);

  const lock = path.join(root, '.local/validation-runner.lock');
  await writeFile(lock, 'active');
  await assert.rejects(applyLegacyFixtureCleanup(root, plan.sha256, now), /validation runner/);
  assert.equal(await readFile(lock, 'utf8'), 'active');
  await unlink(lock);

  await writeFile(path.join(disposable, 'new-file'), 'changed');
  await assert.rejects(applyLegacyFixtureCleanup(root, plan.sha256, now), /selection changed/);
  const freshPlan = await planLegacyFixtureCleanup(root, now);
  const result = await applyLegacyFixtureCleanup(root, freshPlan.sha256, now);
  assert.equal(result.removed, 1);
  assert.equal(result.logicalBytes, freshPlan.bytes);
  await assert.rejects(readFile(path.join(disposable, 'cases.json')), { code: 'ENOENT' });
  assert.equal(await readFile(path.join(production, 'sentinel'), 'utf8'), 'keep production');
  assert.equal(await readFile(path.join(managed, 'failure.txt'), 'utf8'), 'kept for diagnosis');
  assert.equal(await readFile(path.join(pinned, '.retain'), 'utf8'), 'keep');
  await unlink(outside);
});

test('a reviewed retirement can resume only its unchanged residual corpus after a partial unlink', async t => {
  const root = await workspace(t);
  const directory = await oldCorpus(root);
  const id = path.basename(directory);
  const first = path.join(directory, '00-alias.txt');
  const blocked = path.join(directory, '01-alias.txt');
  const residual = path.join(directory, '02-residual.txt');
  await writeFile(first, 'internal aliases');
  await link(first, blocked);
  await writeFile(residual, 'part of the reviewed corpus');
  const now = future();
  const original = await planLegacyFixtureCleanup(root, now);
  assert.deepEqual(original.selected.map(entry => entry.id), [id]);

  const unlinkNormally = fs.unlinkSync;
  const failure = t.mock.method(fs, 'unlinkSync', (file, ...args) => {
    if (file === blocked) throw Object.assign(Error('Synthetic unlink interruption'), { code: 'EPERM' });
    return unlinkNormally(file, ...args);
  });
  syncBuiltinESMExports();
  try {
    await assert.rejects(applyLegacyFixtureCleanup(root, original.sha256, now), { code: 'EPERM' });
  } finally {
    failure.mock.restore();
    syncBuiltinESMExports();
  }

  await assert.rejects(readFile(first), { code: 'ENOENT' });
  assert.equal(await readFile(blocked, 'utf8'), 'internal aliases');
  assert.ok(await readFile(path.join(directory, 'cases.json')));
  const other = await oldCorpus(root);
  const ordinary = await planLegacyFixtureCleanup(root, now);
  assert.deepEqual(ordinary.pending, [id]);
  assert.deepEqual(ordinary.selected.map(entry => entry.id), [path.basename(other)]);

  const resume = await planLegacyFixtureResume(root, id);
  assert.equal(resume.originalPlanSha256, original.sha256);
  assert.equal(resume.files, 3);
  const lock = path.join(root, '.local/validation-runner.lock');
  await writeFile(lock, 'active');
  await assert.rejects(resumeLegacyFixtureCleanup(root, id, resume.sha256), /validation runner/);
  await unlink(lock);

  const pin = path.join(directory, '.retain');
  await writeFile(pin, 'keep');
  await assert.rejects(planLegacyFixtureResume(root, id), /pinned/);
  await unlink(pin);
  const added = path.join(directory, 'unreviewed.txt');
  await writeFile(added, 'new data');
  await assert.rejects(planLegacyFixtureResume(root, id), /no longer matches/);
  await unlink(added);

  const displaced = path.join(root, 'displaced-fixture');
  await rename(directory, displaced);
  await mkdir(directory);
  await assert.rejects(planLegacyFixtureResume(root, id), /no longer matches/);
  await rmdir(directory);
  await rename(displaced, directory);

  await unlink(residual);
  await assert.rejects(resumeLegacyFixtureCleanup(root, id, resume.sha256), /selection changed/);
  const updated = await planLegacyFixtureResume(root, id);
  assert.equal((await resumeLegacyFixtureCleanup(root, id, updated.sha256)).removed, 1);
  assert.deepEqual((await planLegacyFixtureCleanup(root, now)).pending, []);
  await assert.rejects(readFile(blocked), { code: 'ENOENT' });
  assert.ok(await readFile(path.join(other, 'cases.json')));
});

test('fixture retirement sync and publication failures never touch the corpus or another staging file', async t => {
  const root = await workspace(t);
  const directory = await oldCorpus(root);
  const proof = path.join(directory, 'synthetic.txt');
  await writeFile(proof, 'retained until publication');
  const journals = path.join(root, '.local/server-fixture-retirements');
  await mkdir(journals);
  const otherStage = '.unrelated.tmp';
  await writeFile(path.join(journals, otherStage), 'keep other staging');
  const now = future();
  const original = await planLegacyFixtureCleanup(root, now);
  assert.deepEqual(original.pending, []);

  for (const method of ['fsyncSync', 'renameSync']) {
    const failure = t.mock.method(fs, method, () => { throw Object.assign(Error('Synthetic publication failure'), { code: 'EPERM' }); });
    syncBuiltinESMExports();
    try {
      await assert.rejects(applyLegacyFixtureCleanup(root, original.sha256, now), { code: 'EPERM' });
    } finally {
      failure.mock.restore();
      syncBuiltinESMExports();
    }
    assert.equal(await readFile(proof, 'utf8'), 'retained until publication');
    assert.deepEqual(await readdir(journals), [otherStage]);
    assert.equal(await readFile(path.join(journals, otherStage), 'utf8'), 'keep other staging');
    assert.deepEqual(await planLegacyFixtureCleanup(root, now), original);
  }
  assert.equal((await applyLegacyFixtureCleanup(root, original.sha256, now)).removed, 1);
});

test('historical cleanup refuses an external hardlink before retiring any entries', async t => {
  const root = await workspace(t);
  const directory = await oldCorpus(root);
  const sentinel = path.join(root, 'unrelated');
  const alias = path.join(directory, 'outside-alias');
  await writeFile(sentinel, 'keep');
  await link(sentinel, alias);
  const now = future();
  const plan = await planLegacyFixtureCleanup(root, now);
  await assert.rejects(applyLegacyFixtureCleanup(root, plan.sha256, now), /hardlink outside/);
  assert.equal(await readFile(sentinel, 'utf8'), 'keep');
  assert.equal(await readFile(alias, 'utf8'), 'keep');
  assert.ok(await readFile(path.join(directory, 'cases.json')));
  assert.deepEqual((await planLegacyFixtureCleanup(root, now)).pending, []);
});
