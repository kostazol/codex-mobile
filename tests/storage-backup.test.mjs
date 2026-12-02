import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, readFile, writeFile, readdir, rm, rename, cp, statfs, stat, symlink } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import os from 'node:os';
import { randomUUID, createHash } from 'node:crypto';
import { spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { DatabaseSync } from 'node:sqlite';
import { offlineBackup } from '../dist/legacy/services/bff/storage-backup.js';
import { StorageCapacity } from '../dist/legacy/services/bff/storage-capacity.js';
import { JournalArchive } from '../dist/legacy/services/bff/journal-archive.js';
import { CommandJournal } from '../dist/legacy/services/bff/composer.js';
import { Auth } from '../dist/legacy/services/bff/auth.js';
import { AttachmentStore } from '../dist/legacy/services/bff/composer.js';
import { BranchJournal } from '../dist/legacy/services/bff/branch.js';
import { revision } from '../dist/legacy/services/bff/domain.js';
import { HttpError } from '../dist/legacy/services/bff/domain.js';
import { QueueClaims } from '../dist/legacy/services/bff/queue-claims.js';

async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-offline-snapshot-'), root = await mkdtemp(prefix), directory = path.join(root, 'state');
  await mkdir(directory);
  return { root, directory, async close() { assert.ok(root.startsWith(prefix)); await rm(root, { recursive: true }); } };
}
test('a live state owner prevents every offline snapshot write and keeps its lock and bytes unchanged', async () => {
  const f = await fixture();
  try {
    const original = JSON.stringify({ pid: process.pid, port: 8787 });
    await writeFile(path.join(f.directory, 'instance.lock'), original);
    await assert.rejects(offlineBackup(f.directory), { code: 'storage_in_use' });
    assert.equal(await readFile(path.join(f.directory, 'instance.lock'), 'utf8'), original);
    assert.deepEqual(await readdir(f.directory), ['instance.lock']);
  } finally { await f.close(); }
});
test('offline backup restores exact permanent authorization unknown cold receipts and opaque bytes at the original namespace', async () => {
  const f = await fixture(), archive = new JournalArchive(f.directory, 'operations'), branches = new JournalArchive(f.directory, 'branches');
  try {
    const auth = new Auth(f.directory); await auth.initialize('synthetic-source');
    const enrollment = await auth.enrollment(), session = await auth.pair(enrollment.secret, 'Synthetic snapshot device', randomUUID(), { ...auth.identity, capabilities: {} });
    const operationId = randomUUID(), scope = 'synthetic-snapshot-scope', payload = { text: 'Do not replay this unknown' };
    await archive.put({ [revision({ scope, operationId })]: { hash: revision(payload), result: { operationId, status: 'uncertain', action: 'send' } } }, false); await archive.close();
    await writeFile(path.join(f.directory, 'operations.json'), JSON.stringify({ schema: 2, archive: 1, rows: {} }));
    const branchRequest = { operationId: randomUUID(), itemId: 'synthetic-item', expectedRevision: 'synthetic-revision' };
    const epoch = 'synthetic-epoch', sourceId = 'synthetic-chat';
    await branches.put({ [revision({ scope, operationId: branchRequest.operationId })]: { hash: revision({ epoch, sourceId, request: branchRequest }), dispatched: true, result: { operationId: branchRequest.operationId, status: 'uncertain', action: 'branch' } } }, false); await branches.close();
    await writeFile(path.join(f.directory, 'branches.json'), JSON.stringify({ schema: 2, archive: 1, rows: {} }));
    const store = new AttachmentStore(f.directory), uploaded = await store.upload(scope, { operationId: randomUUID(), name: 'synthetic.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Keep these exact pinned bytes').toString('base64') });
    await store.pin(scope, [uploaded.id], sourceId, 'synthetic-client-id');
    const claims = new QueueClaims(f.directory), claimId = randomUUID();
    const nativeFile = Object.values(JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8')).entries)[0].data.path;
    const native = { id: randomUUID(), clientUserMessageId: randomUUID(), input: [{ type: 'text', text: 'Original private rich recovery input' }, { type: 'image', url: 'data:image/png;base64,c3ludGhldGlj', localPath: nativeFile }] };
    // Use the real claim transition, not a hand-written approximation of its schema.
    await assert.rejects(claims.execute(scope, sourceId, claimId, async hooks => {
      await hooks.reserve(native); await hooks.claimed();
      throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost confirmation');
    }, 20, epoch), error => error.code === 'command_outcome_unknown');
    const claimsBefore = await readFile(path.join(f.directory, 'queue-claims.json'), 'utf8');
    await writeFile(path.join(f.directory, 'uploads', 'opaque-old-account.bin'), 'Synthetic bytes with unknown ownership');
    const result = await offlineBackup(f.directory);
    const manifest = JSON.parse(await readFile(path.join(result.backupPath, 'manifest.json'), 'utf8'));
    assert.equal(manifest.complete, true); assert.equal(result.archives, 2);
    assert.equal(manifest.restoreNamespace, 'original-path-only');
    for (const file of manifest.files) assert.match(file.sha256, /^[a-f0-9]{64}$/);
    assert.ok(!(await readdir(f.directory)).includes('instance.lock'));
    const retired = path.join(f.root, 'retired-state');
    for (const target of [f.directory, retired]) assert.ok(path.resolve(target).startsWith(path.resolve(f.root) + path.sep));
    await rename(f.directory, retired); await mkdir(f.directory);
    await cp(path.join(retired, '.backups', path.basename(result.backupPath), 'data'), f.directory, { recursive: true });
    const restored = new Auth(f.directory); await restored.initialize('different-synthetic-source');
    const fresh = await restored.refresh(session.refreshToken, randomUUID(), { ...restored.identity, capabilities: {} });
    assert.ok(fresh.refreshToken === session.refreshToken); assert.equal(fresh.serverId, session.serverId); assert.equal(fresh.accountEpoch, session.accountEpoch);
    const journal = new CommandJournal(f.directory);
    try { assert.equal((await journal.execute(scope, operationId, payload, 'send', async () => { throw Error('A restored unknown receipt cannot dispatch'); })).status, 'uncertain'); }
    finally { await journal.close(); }
    const branchJournal = new BranchJournal(f.directory);
    try { assert.equal((await branchJournal.execute(scope, epoch, sourceId, branchRequest, async () => { throw Error('An unknown restored branch cannot create another thread'); })).status, 'uncertain'); }
    finally { await branchJournal.close(); }
    assert.equal((await new AttachmentStore(f.directory).resolve(scope, [uploaded.id]))[0].size, Buffer.byteLength('Keep these exact pinned bytes'));
    const restoredIndex = JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8'));
    const protectedEntry = Object.values(restoredIndex.entries)[0];
    assert.equal(protectedEntry.pins.length, 1);
    assert.equal(await readFile(protectedEntry.data.path, 'utf8'), 'Keep these exact pinned bytes');
    assert.equal(await readFile(path.join(f.directory, 'queue-claims.json'), 'utf8'), claimsBefore);
    const restoredClaims = new QueueClaims(f.directory), claimPage = await restoredClaims.page(scope, sourceId, epoch);
    assert.equal(claimPage.length, 1); assert.equal(claimPage[0].state, 'uncertain'); assert.equal(claimPage[0].canSendNow, false);
    assert.deepEqual(await restoredClaims.clientIds(sourceId), [native.clientUserMessageId]);
    assert.deepEqual(Object.values(JSON.parse(claimsBefore).rows)[0].native, native);
    assert.equal(await readFile(path.join(f.directory, 'uploads', 'opaque-old-account.bin'), 'utf8'), 'Synthetic bytes with unknown ownership');
  } finally { await archive.close(); await branches.close(); await f.close(); }
});
test('a source change after copying cannot publish a complete snapshot or erase the source', async () => {
  const f = await fixture();
  try {
    const file = path.join(f.directory, 'synthetic-state.json'); await writeFile(file, '{"version":1}');
    const capacity = new StorageCapacity(f.directory, { probe: async () => { await writeFile(file, '{"version":2}'); return statfs(f.directory, { bigint: true }); } });
    await assert.rejects(offlineBackup(f.directory, { capacity }), /Snapshot bytes differ|Source changed/);
    assert.equal(await readFile(file, 'utf8'), '{"version":2}');
    assert.ok((await readdir(path.join(f.directory, '.backups'))).every(name => name.endsWith('.incomplete')));
    assert.ok(!(await readdir(f.directory)).includes('instance.lock'));
  } finally { await f.close(); }
});

test('offline backup preserves stale malformed and symlink ownership locks without reclaiming them', async () => {
  const f = await fixture();
  try {
    const lock = path.join(f.directory, 'instance.lock');
    for (const text of ['{"pid":999999999}', 'not a valid lock']) {
      await writeFile(lock, text); await assert.rejects(offlineBackup(f.directory), { code: 'storage_in_use' });
      assert.equal(await readFile(lock, 'utf8'), text); assert.deepEqual(await readdir(f.directory), ['instance.lock']);
    }
    await rm(lock); const outside = path.join(f.root, 'outside-lock'); await writeFile(outside, 'Untouched synthetic bytes');
    // A directory junction also occupies the canonical lock name on Windows.
    await symlink(f.root, lock, process.platform === 'win32' ? 'junction' : 'dir');
    await assert.rejects(offlineBackup(f.directory), { code: 'storage_in_use' });
    assert.equal(await readFile(outside, 'utf8'), 'Untouched synthetic bytes');
  } finally { await f.close(); }
});

test('snapshot ownership excludes actual BFF startup and another snapshot until publication', async () => {
  const f = await fixture(); let checked = false;
  try {
    await writeFile(path.join(f.directory, 'synthetic.json'), '{}');
    const capacity = new StorageCapacity(f.directory, { probe: async () => {
      if (!checked) {
        checked = true;
        await assert.rejects(offlineBackup(f.directory), { code: 'storage_in_use' });
        const child = spawnSync(process.execPath, ['dist/legacy/services/bff/main.js', '--mock'], { cwd: path.resolve('.'), env: { ...process.env, CODEX_MOBILE_STATE: f.directory, CODEX_MOBILE_PORT: '19987' }, encoding: 'utf8', windowsHide: true, timeout: 15000 });
        assert.equal(child.status, 1, child.error?.message); assert.match(child.stderr, /already owns this state directory/);
        await assert.rejects(stat(path.join(f.directory, 'admin.json')), { code: 'ENOENT' });
      }
      return statfs(f.directory, { bigint: true });
    } });
    const result = await offlineBackup(f.directory, { capacity }); assert.equal(checked, true);
    assert.equal(JSON.parse(await readFile(path.join(result.backupPath, 'manifest.json'), 'utf8')).complete, true);
    await assert.rejects(stat(path.join(f.directory, 'instance.lock')), { code: 'ENOENT' });
  } finally { await f.close(); }
});

test('failed backup growth cannot publish a snapshot erase the source or block a repaired retry', async () => {
  const f = await fixture();
  try {
    const file = path.join(f.directory, 'synthetic.json'); await writeFile(file, '{"keep":"original"}');
    const capacity = new StorageCapacity(f.directory, { probe: async () => ({ bavail: 0n, bsize: 4096n }) });
    await assert.rejects(offlineBackup(f.directory, { capacity }), error => error.status === 507);
    assert.equal(await readFile(file, 'utf8'), '{"keep":"original"}');
    assert.ok((await readdir(path.join(f.directory, '.backups'))).every(name => name.endsWith('.incomplete')));
    const result = await offlineBackup(f.directory);
    assert.equal(await readFile(path.join(result.backupPath, 'data', 'synthetic.json'), 'utf8'), '{"keep":"original"}');
    assert.equal((await readdir(path.join(f.directory, '.backups'))).filter(name => !name.endsWith('.incomplete')).length, 1);
  } finally { await f.close(); }
});

test('snapshot copies empty directories and schema-one metadata without migration or private output', async () => {
  const f = await fixture();
  try {
    await mkdir(path.join(f.directory, 'uploads', 'empty'), { recursive: true });
    const metadata = JSON.stringify({ schema: 1, retentionVersion: 1, entries: {}, transfers: {} });
    await writeFile(path.join(f.directory, 'uploads.json'), metadata);
    await writeFile(path.join(f.directory, 'admin.json'), '{"token":"Synthetic ephemeral administration secret"}');
    const result = await offlineBackup(f.directory), destination = path.join(result.backupPath, 'data');
    assert.equal(await readFile(path.join(destination, 'uploads.json'), 'utf8'), metadata);
    assert.equal(await readFile(path.join(f.directory, 'uploads.json'), 'utf8'), metadata);
    assert.equal((await stat(path.join(destination, 'uploads', 'empty'))).isDirectory(), true);
    await assert.rejects(stat(path.join(destination, 'admin.json')), { code: 'ENOENT' });
    assert.doesNotMatch(JSON.stringify(result), /Synthetic|token|sha256|entries/);
    if (process.platform !== 'win32') assert.equal((await stat(result.backupPath)).mode & 0o777, 0o700);
  } finally { await f.close(); }
});

test('snapshot rejects missing changed and escaped completed attachment references without publishing', async () => {
  const f = await fixture();
  try {
    const store = new AttachmentStore(f.directory), scope = 'synthetic-scope';
    const operationId = randomUUID();
    await store.begin(scope, { operationId, name: 'synthetic.txt', mimeType: 'text/plain', size: 8 });
    await store.append(scope, operationId, 0, Buffer.from('original').toString('base64'));
    const uploaded = await store.complete(scope, operationId, 8, createHash('sha256').update('original').digest('hex'));
    const file = path.join(f.directory, 'uploads.json'), index = JSON.parse(await readFile(file, 'utf8')), entry = Object.values(index.entries)[0];
    await writeFile(entry.data.path, 'changed!');
    await assert.rejects(offlineBackup(f.directory), /bytes are missing or changed/);
    await rm(entry.data.path); await assert.rejects(offlineBackup(f.directory), /bytes are missing or changed/);
    entry.data.path = path.join(f.root, 'foreign.txt'); await writeFile(file, JSON.stringify(index));
    await assert.rejects(offlineBackup(f.directory), /private boundary/);
    assert.equal(uploaded.size, 8); await assert.rejects(stat(path.join(f.directory, '.backups')), { code: 'ENOENT' });
  } finally { await f.close(); }
});

test('snapshot retains incomplete allocations deletion plans and opaque files without inventing missing bytes', async () => {
  const f = await fixture();
  try {
    const store = new AttachmentStore(f.directory), scope = 'synthetic-scope', operationId = randomUUID();
    await store.begin(scope, { operationId, name: 'synthetic.bin', mimeType: 'application/octet-stream', size: 100 });
    await store.append(scope, operationId, 0, Buffer.alloc(33, 71).toString('base64'));
    const file = path.join(f.directory, 'uploads.json'), index = JSON.parse(await readFile(file, 'utf8'));
    index.transfers.syntheticMissing = { ...Object.values(index.transfers)[0], data: { ...Object.values(index.transfers)[0].data, id: randomUUID(), path: path.join(f.directory, 'uploads', 'reserved-not-created') } };
    index.garbage.syntheticDeleted = { key: 'synthetic-key', path: path.join(f.directory, 'uploads', 'already-unlinked') };
    await writeFile(file, JSON.stringify(index));
    await writeFile(path.join(f.directory, 'uploads', 'opaque.bin'), 'Preserve unknown ownership');
    const result = await offlineBackup(f.directory), destination = path.join(result.backupPath, 'data');
    assert.deepEqual(result.attachments, { completed: 0, incomplete: 2, missingAllocations: 1, deletionPlans: 1 });
    assert.equal(await readFile(path.join(destination, 'uploads.json'), 'utf8'), JSON.stringify(index));
    assert.equal(await readFile(path.join(destination, 'uploads', 'opaque.bin'), 'utf8'), 'Preserve unknown ownership');
  } finally { await f.close(); }
});

test('missing corrupt or checksum-invalid required archives cannot become complete empty snapshots', async () => {
  const f = await fixture(), archive = new JournalArchive(f.directory, 'operations');
  try {
    await writeFile(path.join(f.directory, 'operations.json'), JSON.stringify({ schema: 2, archive: 1, rows: {} }));
    await assert.rejects(offlineBackup(f.directory), /required source archive is missing/);
    const file = path.join(f.directory, 'operations.archive.sqlite'); await writeFile(file, 'Corrupt synthetic database');
    await assert.rejects(offlineBackup(f.directory)); assert.equal(await readFile(file, 'utf8'), 'Corrupt synthetic database'); await rm(file);
    await archive.put({ ['a'.repeat(24)]: { hash: 'synthetic', result: { status: 'uncertain' } } }, false); await archive.close();
    const db = new DatabaseSync(file); try { db.exec("UPDATE receipts SET digest='bad'" ); } finally { db.close(); }
    await assert.rejects(offlineBackup(f.directory), /unverified receipt/);
    await assert.rejects(stat(path.join(f.directory, '.backups')), { code: 'ENOENT' });
  } finally { await archive.close(); await f.close(); }
});

test('offline snapshot recovers a real hot rollback journal before backing up unknown receipts', async () => {
  const f = await fixture(), archive = new JournalArchive(f.directory, 'operations'); let writer;
  try {
    const file = path.join(f.directory, 'operations.archive.sqlite'), key = 'a'.repeat(24), row = { hash: 'synthetic', result: { status: 'uncertain' } };
    await archive.put({ [key]: row }, false); await archive.close();
    await writeFile(path.join(f.directory, 'operations.json'), JSON.stringify({ schema: 2, archive: 1, rows: {} }));
    const script = `const { DatabaseSync } = require('node:sqlite'); const db = new DatabaseSync(process.argv[1]); db.exec('PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA cache_size=5; BEGIN IMMEDIATE; DELETE FROM receipts'); const put = db.prepare('INSERT INTO receipts(key,value,digest) VALUES (?,?,?)'); for (let i=0; i<2000; i++) put.run(i.toString(16).padStart(24,'0'), JSON.stringify({synthetic:'uncommitted'.repeat(256)}), 'uncommitted'); process.stdout.write('SYNTHETIC_OPEN'); setInterval(()=>{},1000);`;
    writer = spawn(process.execPath, ['-e', script, file], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    await new Promise((resolve, reject) => { let output = ''; writer.stdout.on('data', bytes => { output += bytes.toString(); if (output.includes('SYNTHETIC_OPEN')) resolve(); }); writer.once('error', reject); writer.once('exit', () => reject(Error('Synthetic writer exited early'))); });
    assert.ok((await stat(file + '-journal')).size > 512);
    const closed = once(writer, 'close'); writer.kill('SIGKILL'); await closed; writer = undefined;
    const result = await offlineBackup(f.directory), restored = new JournalArchive(path.join(result.backupPath, 'data'), 'operations');
    try { assert.deepEqual(await restored.get(key), row); } finally { await restored.close(); }
    await assert.rejects(stat(file + '-journal'), { code: 'ENOENT' });
    assert.equal(result.archives, 1);
  } finally { if (writer) { const closed = once(writer, 'close'); writer.kill('SIGKILL'); await closed; } await archive.close(); await f.close(); }
});

test('snapshot rejects symlinked state and backup directories without writing into their targets', async () => {
  const f = await fixture();
  try {
    const target = path.join(f.root, 'outside'); await mkdir(target);
    await symlink(target, path.join(f.directory, '.backups'), process.platform === 'win32' ? 'junction' : 'dir');
    await assert.rejects(offlineBackup(f.directory), /symlink/); assert.deepEqual(await readdir(target), []);
    await rm(path.join(f.directory, '.backups'));
    await symlink(target, path.join(f.directory, 'foreign'), process.platform === 'win32' ? 'junction' : 'dir');
    await assert.rejects(offlineBackup(f.directory), /symlink/); assert.deepEqual(await readdir(target), []);
  } finally { await f.close(); }
});

test('snapshot refuses linked archive sidecars before SQLite recovery can touch an outside target', async () => {
  const f = await fixture(), archive = new JournalArchive(f.directory, 'operations');
  try {
    await archive.put({ ['a'.repeat(24)]: { synthetic: 'Private receipt' } }, false); await archive.close();
    const target = path.join(f.root, 'outside'); await mkdir(target); await writeFile(path.join(target, 'keep'), 'Untouched');
    await symlink(target, path.join(f.directory, 'operations.archive.sqlite-journal'), process.platform === 'win32' ? 'junction' : 'dir');
    await assert.rejects(offlineBackup(f.directory), /symlink/);
    assert.deepEqual(await readdir(target), ['keep']); assert.equal(await readFile(path.join(target, 'keep'), 'utf8'), 'Untouched');
  } finally { await archive.close(); await f.close(); }
});

test('snapshot never removes a replacement ownership lock or publishes after losing ownership', async () => {
  const f = await fixture();
  try {
    await writeFile(path.join(f.directory, 'synthetic.json'), '{}');
    const replacement = JSON.stringify({ pid: process.pid, kind: 'snapshot', snapshotId: randomUUID() });
    const capacity = new StorageCapacity(f.directory, { probe: async () => { await writeFile(path.join(f.directory, 'instance.lock'), replacement); return statfs(f.directory, { bigint: true }); } });
    await assert.rejects(offlineBackup(f.directory, { capacity }), /Source changed/);
    assert.equal(await readFile(path.join(f.directory, 'instance.lock'), 'utf8'), replacement);
    assert.ok((await readdir(path.join(f.directory, '.backups'))).every(name => name.endsWith('.incomplete')));
  } finally { await f.close(); }
});

test('offline snapshot CLI uses only the selected state and never renders corrupt credential contents', async () => {
  const f = await fixture();
  const script = fileURLToPath(new URL('./fixtures/frozen-storage-backup.mjs', import.meta.url));
  const cli = (args, directory = f.directory) => spawnSync(process.execPath, [script, ...args], { env: { ...process.env, CODEX_MOBILE_SNAPSHOT_FIXTURE: directory }, encoding: 'utf8', windowsHide: true, timeout: 15000 });
  try {
    const secret = 'SYNTHETIC_PRIVATE_KEY_MUST_NEVER_REACH_TERMINAL';
    await writeFile(path.join(f.directory, 'devices.json'), secret);
    const failed = cli([]); assert.equal(failed.status, 1, failed.error?.message);
    assert.match(failed.stderr, /Offline snapshot failed/); assert.doesNotMatch(failed.stderr + failed.stdout, new RegExp(secret));
    assert.equal(await readFile(path.join(f.directory, 'devices.json'), 'utf8'), secret);
    await writeFile(path.join(f.directory, 'devices.json'), JSON.stringify({ schema: 1, synthetic: secret }));
    const passed = cli([]); assert.equal(passed.status, 0, passed.stderr);
    assert.doesNotMatch(passed.stdout + passed.stderr, new RegExp(secret));
    const result = JSON.parse(passed.stdout); assert.ok(result.backupPath.startsWith(path.join(f.directory, '.backups') + path.sep));
    assert.equal(result.files, 1); assert.deepEqual(Object.keys(result).sort(), ['archives', 'attachments', 'backupPath', 'bytes', 'files']);
    const second = cli([]); assert.equal(second.status, 0, second.stderr); assert.equal(JSON.parse(second.stdout).files, 1);
    assert.equal(cli(['unrecognized-option']).status, 1);
    assert.equal(cli([], f.root).status, 1);
    assert.deepEqual(await readdir(f.root), ['state']);
  } finally { await f.close(); }
});
