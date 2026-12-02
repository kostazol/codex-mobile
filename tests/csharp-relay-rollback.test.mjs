import test from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { mkdtemp, mkdir, readFile, writeFile, readdir, rm, cp, symlink, unlink, stat } from 'node:fs/promises';
import path from 'node:path';
import { tmpdir } from 'node:os';
import { randomUUID, createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { watch } from 'node:fs';
import { getPlatformProxy } from 'wrangler';
import { pinnedDotnet, dotnetEnvironment } from '../scripts/dotnet-sdk.mjs';
import { stageServerRuntime } from '../scripts/server-package.mjs';
import { relayCaptureSql, relayCaptureFromResults, relayFreezePlan, prepareRelayState } from '../scripts/server-relay-state.mjs';
import { captureRelaySnapshot, prepareRelayRollback, relayRollbackRequest, verifyRelayRollback } from '../scripts/server-relay-rollback.mjs';

const hash = value => createHash('sha256').update(value).digest('hex');
const selected = { kind: 'cloudflare-d1', databaseId: '00000000-0000-0000-0000-000000000001', databaseName: 'synthetic-relay' };
const schema = await readFile(new URL('../services/push-relay/migrations/0001.sql', import.meta.url), 'utf8');
function source() {
  const db = new DatabaseSync(':memory:'); db.exec(schema);
  db.exec("INSERT INTO bindings VALUES ('current','host','synthetic-current-token',1800000000000); INSERT INTO challenges VALUES ('proof','host','synthetic-next-token','synthetic-proof',1800000060000); INSERT INTO requests VALUES ('replay',1800000060000); INSERT INTO deliveries VALUES ('accepted','digest-a','accepted',1800000060000),('unknown','digest-u','uncertain',1800000060000),('future','digest-f','future-outcome',1800000060000); INSERT INTO limits VALUES ('limit',9007199254740993,9223372036854775807)");
  return db;
}
const capture = db => relayCaptureFromResults(relayCaptureSql().split(';\n').map(sql => ({ success: true, results: db.prepare(sql).all() })));
async function snapshotFixture(home) {
  const state = path.join(home, 'state'), db = source();
  try { await prepareRelayState(state, capture(db)); } finally { db.close(); }
  const directory = path.join(state, '.backups', randomUUID()); await mkdir(path.join(directory, 'data'), { recursive: true });
  await cp(path.join(state, 'push-relay.sqlite'), path.join(directory, 'data/push-relay.sqlite'));
  const bytes = await readFile(path.join(directory, 'data/push-relay.sqlite'));
  await writeFile(path.join(directory, 'manifest.json'), JSON.stringify({ schema: 1, complete: true, sourceDirectory: state,
    restoreNamespace: 'original-path-only', directories: [], archives: {}, files: [{ path: 'push-relay.sqlite', size: bytes.length, sha256: hash(bytes) }] }));
  return directory;
}

test('relay rollback consumes an actual exclusive CSharp offline snapshot and preserves current state through guarded local D1 batches', { timeout: 180000 }, async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'relay-rollback-runtime-')); let platform;
  try {
    const state = path.join(home, 'state'), db = source();
    try {
      // Enough valid rows to require several bounded JSON chunks; quotes and SQL
      // fragments are data. The obsolete binding used below must disappear.
      const insert = db.prepare('INSERT INTO bindings VALUES (?,?,?,1800000000000)');
      for (let i = 0; i < 100; i++) insert.run('row-' + String(i).padStart(3, '0'), 'host-' + i, "synthetic '); DROP TABLE deliveries; -- " + 'x'.repeat(4096));
      await prepareRelayState(state, capture(db));
    } finally { db.close(); }
    // prepareRelayState's receipt is outside the business DB; a deployed state
    // directory contains the DB/lease, not this local preparation descriptor.
    await unlink(path.join(state, 'transfer.json'));
    const runtime = path.join(home, 'runtime'); await stageServerRuntime(runtime);
    const dotnet = await pinnedDotnet(), env = { ...dotnetEnvironment(dotnet), CODEX_MOBILE_STATE: state, CODEX_MOBILE_UPLOAD_RESERVE_BYTES: '1048576' };
    const backup = () => spawnSync(dotnet, [path.join(runtime, 'CodexMobile.Server.dll'), '--storage-backup'], { env, windowsHide: true, encoding: 'utf8', timeout: 30000 });
    const lease = JSON.stringify({ pid: process.pid, port: 8791, leaseId: randomUUID() });
    await writeFile(path.join(state, 'instance.lock'), lease);
    const refused = backup(); assert.equal(refused.status, 1); assert.match(refused.stderr, /ownership is locked/);
    assert.equal(await readFile(path.join(state, 'instance.lock'), 'utf8'), lease);
    await assert.rejects(readdir(path.join(state, '.backups')), { code: 'ENOENT' });
    await unlink(path.join(state, 'instance.lock'));
    const saved = backup(); assert.equal(saved.status, 0, saved.stderr);
    const result = JSON.parse(saved.stdout); assert.equal(result.files, 1);
    const sourceBytes = await readFile(path.join(state, 'push-relay.sqlite'));
    const copied = path.join(home, 'received', path.basename(result.backupPath)); await cp(result.backupPath, copied, { recursive: true });
    const current = await captureRelaySnapshot(copied); assert.equal(current.counts.bindings, 101);

    const config = path.join(home, 'wrangler.json');
    await writeFile(config, JSON.stringify({ name: 'synthetic-relay-' + randomUUID(), compatibility_date: '2026-10-30',
      d1_databases: [{ binding: 'DB', database_name: selected.databaseName, database_id: selected.databaseId }] }));
    platform = await getPlatformProxy({ configPath: config, envFiles: [], persist: { path: path.join(home, 'd1') }, remoteBindings: false });
    const remote = platform.env.DB;
    await remote.exec(schema.replaceAll('\n', ' '));
    await remote.prepare("INSERT INTO bindings VALUES ('revoked','host','synthetic-old-token',1800000000000)").run();
    const fence = relayFreezePlan(); await remote.batch(fence.triggers.map(row => remote.prepare(row.sql)));
    const readback = async () => ({ ...relayCaptureFromResults(await remote.batch(relayCaptureSql().split(';\n').map(sql => remote.prepare(sql)))), fenceId: fence.id, provider: selected });
    const before = await readback(), directory = path.join(home, 'plan');
    const manifest = await prepareRelayRollback(directory, copied, before);
    assert.equal(manifest.cloudWrites, 0); assert.equal(manifest.productionActivated, false);
    assert.equal(manifest.retainsWriteFence, true); assert.equal(manifest.targetCounts.bindings, 101);
    assert.doesNotMatch(JSON.stringify(manifest), /synthetic-current-token|synthetic-proof|synthetic-old-token/);
    const request = JSON.parse(await readFile(path.join(directory, 'request.json')));
    assert.ok(request.batch.filter(row => row.sql.startsWith('INSERT INTO bindings')).length > 1);
    assert.ok(request.batch.every(row => !row.sql.includes('DROP TABLE deliveries') && row.params.every(value => typeof value === 'string')));
    const prepare = row => remote.prepare(row.sql).bind(...row.params);
    const failed = structuredClone(request.batch); failed.splice(failed.length - 5, 0, { sql: 'SELECT * FROM synthetic_absent_table', params: [] });
    await assert.rejects(remote.batch(failed.map(prepare)));
    assert.deepEqual(await readback(), before, 'D1 binding batch must roll back its data AND dropped/recreated fences');
    const stale = structuredClone(before); stale.rows.bindings[0][2] = 'synthetic-other-token';
    const staleRequest = await relayRollbackRequest(current.capture, stale, fence.id);
    await assert.rejects(remote.batch(staleRequest.request.batch.map(prepare)));
    assert.deepEqual(await readback(), before, 'Data guard must refuse a destination changed since capture');
    await remote.batch(request.batch.map(prepare));
    const after = await readback(); assert.deepEqual(after.rows, current.capture.rows);
    const verified = await verifyRelayRollback(directory, after); assert.equal(verified.verified, true); assert.equal(verified.destinationWriteFenced, true);
    assert.equal(verified.productionActivated, false);
    await assert.rejects(remote.prepare('UPDATE bindings SET token=token').run(), /relay_migration_frozen/);
    await assert.rejects(verifyRelayRollback(directory, { ...after, provider: { ...selected, databaseId: randomUUID() } }), /invalid/);
    assert.deepEqual(await readFile(path.join(state, 'push-relay.sqlite')), sourceBytes);
  } finally { await platform?.dispose(); await rm(home, { recursive: true, force: true }); }
});

test('relay rollback refuses incomplete altered linked or hot snapshots while preserving portable source provenance', async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'relay-rollback-snapshot-'));
  try {
    const directory = await snapshotFixture(home), manifestFile = path.join(directory, 'manifest.json'), original = JSON.parse(await readFile(manifestFile));
    for (const provenance of ['/var/lib/codex-mobile-relay', 'C:\\private\\relay']) {
      await writeFile(manifestFile, JSON.stringify({ ...original, sourceDirectory: provenance }));
      assert.equal((await captureRelaySnapshot(directory)).snapshot.sourceDirectory, provenance);
    }
    for (const mutate of [j => j.complete = false, j => j.sourceDirectory = 'relative', j => j.files[0].sha256 = '0'.repeat(64),
      j => j.files[0].path = '../outside.sqlite', j => j.directories.push('unexpected'), j => j.archives = { unknown: {} }]) {
      const value = structuredClone(original); mutate(value); await writeFile(manifestFile, JSON.stringify(value));
      await assert.rejects(captureRelaySnapshot(directory), /invalid/);
    }
    await writeFile(manifestFile, JSON.stringify(original));
    await writeFile(path.join(directory, 'data/push-relay.sqlite-wal'), 'synthetic');
    await assert.rejects(captureRelaySnapshot(directory), /invalid/); await unlink(path.join(directory, 'data/push-relay.sqlite-wal'));
    const incomplete = directory + '.incomplete'; await cp(directory, incomplete, { recursive: true }); await assert.rejects(captureRelaySnapshot(incomplete), /invalid/);
    const linked = path.join(home, 'linked'); await symlink(directory, linked, process.platform === 'win32' ? 'junction' : 'dir');
    await assert.rejects(captureRelaySnapshot(linked), /invalid/);
    assert.equal((await stat(path.join(directory, 'data/push-relay.sqlite'))).size, original.files[0].size);
  } finally { await rm(home, { recursive: true, force: true }); }
});

test('relay rollback planning requires the exact frozen provider target and never overwrites or trusts a tampered plan', async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'relay-rollback-plan-')); const db = source();
  try {
    const directory = await snapshotFixture(home), fence = relayFreezePlan(); db.exec(fence.installSql);
    const previous = { ...capture(db), fenceId: fence.id, provider: selected };
    for (const change of [j => delete j.provider, j => j.provider.databaseId = 'untrusted', j => j.fenceId = randomUUID(), j => j.objects.pop()]) {
      const bad = structuredClone(previous); change(bad); const output = path.join(home, 'refused');
      await assert.rejects(prepareRelayRollback(output, directory, bad)); await assert.rejects(readFile(path.join(output, 'rollback.json')), { code: 'ENOENT' });
    }
    const plan = path.join(home, 'plan'); await prepareRelayRollback(plan, directory, previous);
    const before = await readFile(path.join(plan, 'rollback.json'));
    await assert.rejects(prepareRelayRollback(plan, directory, previous), { code: 'EEXIST' }); assert.deepEqual(await readFile(path.join(plan, 'rollback.json')), before);
    const bytes = await readFile(path.join(plan, 'request.json')); await writeFile(path.join(plan, 'request.json'), bytes.toString() + ' ');
    await assert.rejects(verifyRelayRollback(plan, previous), /invalid/); await writeFile(path.join(plan, 'request.json'), bytes);
    const incorrect = structuredClone(previous); incorrect.rows.bindings[0][2] = 'changed-current-token';
    await assert.rejects(verifyRelayRollback(plan, incorrect), /invalid/);
    db.exec(fence.removeSql); const unfenced = capture(db);
    await assert.rejects(relayRollbackRequest(unfenced, unfenced, null), /invalid/);
  } finally { db.close(); await rm(home, { recursive: true, force: true }); }
});

test('relay rollback rejects WAL headers before opening immutable snapshots without creating sidecars', async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'relay-rollback-wal-')); let watcher;
  try {
    const directory = await snapshotFixture(home), file = path.join(directory, 'data/push-relay.sqlite');
    const db = new DatabaseSync(file); try { db.exec('PRAGMA journal_mode=WAL; UPDATE limits SET count=count'); } finally { db.close(); }
    const bytes = await readFile(file); assert.equal(bytes[18], 2); assert.equal(bytes[19], 2);
    const manifestFile = path.join(directory, 'manifest.json'), manifest = JSON.parse(await readFile(manifestFile));
    manifest.files[0].sha256 = hash(bytes); manifest.files[0].size = bytes.length; await writeFile(manifestFile, JSON.stringify(manifest));
    assert.deepEqual(await readdir(path.dirname(file)), ['push-relay.sqlite']);
    const events = []; watcher = watch(path.dirname(file), (_event, name) => { if (name) events.push(String(name)); });
    await assert.rejects(captureRelaySnapshot(directory), /invalid/);
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.deepEqual(await readdir(path.dirname(file)), ['push-relay.sqlite']);
    assert.deepEqual(await readFile(file), bytes);
    assert.ok(!events.some(name => /-(?:wal|shm)$/.test(name)), 'An immutable snapshot must be rejected before SQLite creates any WAL sidecar');
  } finally { watcher?.close(); await rm(home, { recursive: true, force: true }); }
});
