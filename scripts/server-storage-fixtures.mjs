import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import path from 'node:path';
import { createLegacyFixtureBackup } from './server-fixture-storage.mjs';

export async function writeLegacyStorageFixtures(directory) {
  const { StorageDiagnostics } = await import('../dist/legacy/services/bff/storage-diagnostics.js');
  const { JournalArchive } = await import('../dist/legacy/services/bff/journal-archive.js');
  const { DatabaseSync } = await import('node:sqlite');
  const valid = { schema: 1, rows: { one: { result: { status: 'accepted' }, privatePayload: 'NEVER_EXPOSE_STORAGE_PAYLOAD' }, two: { result: { status: 'uncertain' } }, three: { result: { status: 'uncertain' }, failure: { code: 'refused' } } } };
  const uploads = { schema: 2, maintenanceVersion: 1, entries: { one: { data: { size: 7, path: 'PRIVATE_STORAGE_PATH' }, retained: true, pins: [{}] }, two: { data: { size: 11 }, pins: [] } }, transfers: { known: { expectedSize: 13 }, unknown: { expectedSize: null } }, garbage: { plan: { path: 'PRIVATE_DELETION_PATH' } } };
  const claims = { schema: 1, rows: { a: { stage: 'reserved' }, b: { stage: 'claimed' }, c: { stage: 'uncertain' }, d: { stage: 'recoverable' } }, receipts: [{ operationId: 'PRIVATE_OPERATION' }] };
  const configs = [
    { name: 'empty' }, { name: 'all-valid', operations: valid, branches: valid, uploads, claims },
    { name: 'unmatched-utf16-truthy-refusal', operations: { schema: 1, rows: { original: { result: { status: 'uncertain' }, failure: '\ud800' } } } },
    { name: 'unmatched-utf16-truthy-retention', uploads: { schema: 1, entries: { original: { data: { size: 1 }, retained: '\udfff' } } } },
    ...[{ schema: 3, rows: {} }, { schema: 2, archive: 2, rows: {} }, { schema: 1, rows: [] }, { schema: 1, rows: { invalid: { result: { status: 'future' } } } }, { schema: 1, rows: { invalid: null } }, { schema: 1 }].map((operations, i) => ({ name: 'invalid-journal-' + i, operations })),
    { name: 'required-archive-absent', operations: { schema: 2, archive: 1, rows: {} } },
    ...['operations', 'branches'].flatMap(kind => [{ name: kind + '-cold-required', archive: kind, [kind]: { schema: 2, archive: 1, rows: {} } }, { name: kind + '-cold-unreferenced', archive: kind }]),
    { name: 'archive-wrong-kind', archive: 'operations', wrongKind: true, operations: { schema: 2, archive: 1, rows: {} } },
    { name: 'archive-wrong-version', archive: 'operations', wrongVersion: true },
    { name: 'archive-corrupt', corruptArchive: true, operations: { schema: 2, archive: 1, rows: {} } },
    { name: 'archive-directory', directoryArchive: true, operations: { schema: 2, archive: 1, rows: {} } },
    ...[{ schema: 1, entries: {} }, { ...uploads, schema: 1 }, { ...uploads, transfers: null, garbage: null }, { ...uploads, entries: { a: { data: { size: 9007199254740991 }, pins: null }, b: { data: { size: 9007199254740991 } } }, transfers: { a: { expectedSize: 9007199254740991 }, b: { expectedSize: 9007199254740991 } } }].map((uploads, i) => ({ name: 'uploads-valid-' + i, uploads })),
    ...[{ ...uploads, schema: 7 }, { ...uploads, maintenanceVersion: 2 }, { schema: 1, entries: [] }, { schema: 1, entries: { a: { data: { size: -1 } } } }, { schema: 1, entries: { a: { data: { size: 1.5 } } } }, { schema: 1, entries: { a: { data: { size: 1 }, pins: {} } } }, { schema: 1, entries: {}, transfers: { a: { expectedSize: -1 } } }].map((uploads, i) => ({ name: 'uploads-invalid-' + i, uploads })),
    ...[{ schema: 1, rows: {} }, { ...claims, schema: 2 }, { ...claims, rows: { a: { stage: 'future' } } }, { ...claims, receipts: {} }].map((claims, i) => ({ name: 'claims-invalid-' + i, claims })),
    { name: 'malformed-json', rawUploads: '{broken' }, { name: 'nonobject-json', rawUploads: '[]' },
    { name: 'duplicate-private-index-members', rawUploads: '{"schema":1,"entries":{"a":{"data":{"size":10}},"a":{"data":{"size":20}}},"entries":{"b":{"data":{"size":3}},"b":{"data":{"size":5}}}}' },
    { name: 'oversized-metadata', oversized: true },
  ];
  const rows = [];
  for (const config of configs) {
    const home = path.join(directory, 'storage-index-' + rows.length); await mkdir(home, { recursive: true });
    for (const [key, name] of [['operations', 'operations.json'], ['branches', 'branches.json'], ['uploads', 'uploads.json'], ['claims', 'queue-claims.json']]) if (config[key]) await writeFile(path.join(home, name), JSON.stringify(config[key]));
    if (config.rawUploads) await writeFile(path.join(home, 'uploads.json'), config.rawUploads);
    if (config.oversized) await writeFile(path.join(home, 'uploads.json'), '{}' + ' '.repeat(32 * 1024 * 1024));
    if (config.archive) {
      const archive = new JournalArchive(home, config.archive); await archive.put({ ['a'.repeat(24)]: { hash: 'private-hash', result: { operationId: 'private-id', status: 'uncertain', action: 'send' } } }, false); await archive.close();
      if (config.wrongKind || config.wrongVersion) { const db = new DatabaseSync(path.join(home, config.archive + '.archive.sqlite')); if (config.wrongKind) db.exec("UPDATE metadata SET kind='branches'"); if (config.wrongVersion) db.exec('PRAGMA user_version=2'); db.close(); }
    }
    if (config.corruptArchive) await writeFile(path.join(home, 'operations.archive.sqlite'), 'not-a-database');
    if (config.directoryArchive) await mkdir(path.join(home, 'operations.archive.sqlite'));
    const diagnostics = new StorageDiagnostics(home); let result;
    try { result = await diagnostics.read(); } finally { await diagnostics.close(); }
    const hashes = {}; for (const name of await readdir(home)) { try { hashes[name] = createHash('sha256').update(await readFile(path.join(home, name))).digest('hex'); } catch (error) { if (error.code !== 'EISDIR') throw error; } }
    rows.push({ name: config.name, home, result, hashes });
  }
  await writeFile(path.join(directory, 'storage-index-cases.json'), JSON.stringify(rows));
  await maintenanceFixtures(directory);
  await writeLegacyDiagnosticsFixtures(directory);
  await writeLegacyBackupFixtures(directory);
  return rows.length;
}

export async function writeLegacyBackupFixtures(directory) {
  const fs = await import('node:fs/promises'), crypto = await import('node:crypto');
  const { offlineBackup } = await import('../dist/legacy/services/bff/storage-backup.js');
  const { StorageCapacity } = await import('../dist/legacy/services/bff/storage-capacity.js');
  const { AttachmentStore } = await import('../dist/legacy/services/bff/composer.js');
  const { JournalArchive } = await import('../dist/legacy/services/bff/journal-archive.js');
  const { Auth } = await import('../dist/legacy/services/bff/auth.js');
  const { QueueClaims } = await import('../dist/legacy/services/bff/queue-claims.js');
  const { HttpError, revision } = await import('../dist/legacy/services/bff/domain.js');
  const now = 1793894400000, scope = 'synthetic-backup-scope', threadId = 'backup-chat', clientId = 'backup-client';
  // Native Node SQLite backup still observes Windows' traditional destination
  // path limit. Keep its synthetic source/snapshot namespace short, as the old
  // integration tests do; record ownership before exporting any absolute path.
  const ownedRoot = createLegacyFixtureBackup(directory);
  const operationId = '10000000-0000-4000-8000-000000000001', payload = { text: 'Unknown submission must never be replayed.' };
  const branchRequest = { operationId: '30000000-0000-4000-8000-000000000003', itemId: 'original-item', expectedRevision: 'original-revision' };
  const cases = [];
  for (const name of [
    'complete',
    'restore',
    'schema-one',
    'empty',
    'missing-completed',
    'changed-completed',
    'escaped-completed',
    'bad-digest',
    'invalid-transfers',
    'missing-archive',
    'corrupt-archive',
    'bad-archive-digest',
    'wal-archive',
    'incomplete-and-deleted',
    'duplicate-keys',
    'duplicate-utf16-keys',
    'scientific-allocation'
  ]) {
    const home = path.join(ownedRoot, 'backup-' + name); await fs.mkdir(home, { recursive: true });
    let upload, session, identity, index;
    if (name !== 'empty') {
      const store = new AttachmentStore(home, () => now);
      upload = await store.upload(scope, { operationId, name: 'original.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Private pinned original bytes.').toString('base64') });
      await store.pin(scope, [upload.id], threadId, clientId);
      index = JSON.parse(await fs.readFile(path.join(home, 'uploads.json'), 'utf8'));
      await fs.mkdir(path.join(home, 'nested-empty', '子目录'), { recursive: true });
      await fs.writeFile(path.join(home, 'uploads', 'opaque-old-account-Ω.bin'), Buffer.from([0, 255, 1, 3]));
      const entry = Object.values(index.entries)[0];
      if (name === 'missing-completed') await fs.unlink(entry.data.path);
      if (name === 'changed-completed') await fs.writeFile(entry.data.path, 'changed');
      if (name === 'escaped-completed') entry.data.path = path.join(directory, 'outside-not-owned');
      if (name === 'bad-digest') entry.digest = '0'.repeat(64);
      if (name === 'invalid-transfers') index.transfers = null;
      if (name === 'schema-one') { index.schema = 1; delete index.maintenanceVersion; delete index.retentionVersion; }
      if (name === 'incomplete-and-deleted' || name === 'scientific-allocation') {
        await store.begin(scope, { operationId: '20000000-0000-4000-8000-000000000002', name: 'partial.bin', mimeType: 'application/octet-stream', size: 1000 });
        await store.append(scope, '20000000-0000-4000-8000-000000000002', 0, Buffer.alloc(33, 71).toString('base64'));
        index = JSON.parse(await fs.readFile(path.join(home, 'uploads.json'), 'utf8')); const transfer = Object.values(index.transfers)[0];
        index.transfers.missing = { ...transfer, data: { ...transfer.data, path: path.join(home, 'uploads', 'reserved-not-created') } };
        index.garbage.deleted = { key: 'already-deleted', path: path.join(home, 'uploads', 'already-unlinked') };
      }
      let text = JSON.stringify(index);
      if (name === 'scientific-allocation') text = text.replaceAll('"expectedSize":1000', '"expectedSize":1e3');
      if (name.startsWith('duplicate-')) {
        const key = name === 'duplicate-utf16-keys' ? '\ud800' : 'last-value';
        const section = '{' + JSON.stringify(key) + ':{"data":null},' + JSON.stringify(key) + ':' + JSON.stringify(entry) + '}';
        text = '{"schema":2,"maintenanceVersion":1,"retentionVersion":1,"entries":' + section + ',"transfers":{},"garbage":{}}';
      }
      await fs.writeFile(path.join(home, 'uploads.json'), text);
    }
    if (['complete', 'restore', 'missing-archive', 'corrupt-archive', 'bad-archive-digest', 'wal-archive'].includes(name)) {
      for (const kind of ['operations', 'branches']) {
        const archive = new JournalArchive(home, kind);
        const row = kind === 'operations' ? { hash: revision(payload), result: { operationId, status: 'uncertain', action: 'send' } }
          : { hash: revision({ epoch: 'synthetic-source', sourceId: threadId, request: branchRequest }), dispatched: true, result: { operationId: branchRequest.operationId, status: 'uncertain', action: 'branch' } };
        await archive.put({ [revision({ scope, operationId: kind === 'operations' ? operationId : branchRequest.operationId })]: row }, false); await archive.close();
        await fs.writeFile(path.join(home, kind + '.json'), JSON.stringify({ schema: 2, archive: 1, rows: {} }));
      }
      const archivePath = path.join(home, 'operations.archive.sqlite');
      if (name === 'missing-archive') await fs.unlink(archivePath);
      if (name === 'corrupt-archive') await fs.writeFile(archivePath, 'corrupt-private-archive');
      if (name === 'bad-archive-digest' || name === 'wal-archive') {
        const { DatabaseSync } = await import('node:sqlite'); const db = new DatabaseSync(archivePath);
        try { db.exec(name === 'bad-archive-digest' ? "UPDATE receipts SET digest='invalid'" : 'PRAGMA journal_mode=WAL'); } finally { db.close(); }
      }
    }
    if (name === 'complete' || name === 'restore') {
      const auth = new Auth(home, () => now); await auth.initialize('synthetic-source'); const enrollment = await auth.enrollment(); identity = auth.identity;
      session = await auth.pair(enrollment.secret, 'Snapshot phone', crypto.randomUUID(), { ...identity, capabilities: {} });
      const claims = new QueueClaims(home); const nativeFile = Object.values(index.entries)[0].data.path;
      try { await claims.execute(scope, threadId, crypto.randomUUID(), async hooks => { await hooks.reserve({ id: 'original-native-id', clientUserMessageId: clientId, input: [{ type: 'text', text: 'Keep the exact recovery input.' }, { type: 'image', localPath: nativeFile, url: 'data:image/png;base64,YQ==' }] }); await hooks.claimed(); throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); }, 20, 'synthetic-source'); }
      catch (error) { if (error.code !== 'command_outcome_unknown') throw error; }
      if ((await claims.page(scope, threadId, 'synthetic-source')).length !== 1) throw Error('The actual legacy backup fixture did not persist its original queue claim.');
    }
    let expected;
    try {
      const result = await offlineBackup(home, { capacity: new StorageCapacity(home, { reserveBytes: 0, probe: async () => ({ bavail: 1n << 50n, bsize: 4096n }) }) });
      const manifest = JSON.parse(await fs.readFile(path.join(result.backupPath, 'manifest.json'), 'utf8'));
      expected = { accepted: true, result, manifest };
    } catch { expected = { accepted: false }; }
    const mustFail = ['missing-completed', 'changed-completed', 'escaped-completed', 'bad-digest', 'invalid-transfers', 'missing-archive', 'corrupt-archive', 'bad-archive-digest', 'wal-archive'].includes(name);
    if (expected.accepted === mustFail) throw Error('The actual legacy backup did not produce its required ' + name + ' outcome.');
    cases.push({ name, home, ownedRoot, scope, threadId, clientId, operationId, payload, branchRequest, upload, session, identity, expected });
  }
  const hotHome = path.join(ownedRoot, 'backup-hot-old'), hotCopy = path.join(ownedRoot, 'backup-hot-csharp'); await fs.mkdir(hotHome, { recursive: true }); await fs.mkdir(hotCopy);
  const hotArchive = new JournalArchive(hotHome, 'operations'); await hotArchive.put({ ['a'.repeat(24)]: { hash: revision(payload), result: { operationId, status: 'uncertain', action: 'send' } } }, false); await hotArchive.close();
  const hotPath = path.join(hotHome, 'operations.archive.sqlite'); await fs.writeFile(path.join(hotHome, 'operations.json'), '{"schema":2,"archive":1,"rows":{}}');
  const { spawn } = await import('node:child_process'); const { once } = await import('node:events');
  const writer = spawn(process.execPath, ['--input-type=module', '-e', "import {DatabaseSync} from 'node:sqlite';const db=new DatabaseSync(process.argv[1]);db.exec('PRAGMA journal_mode=DELETE;PRAGMA cache_size=1;BEGIN IMMEDIATE');db.prepare('UPDATE receipts SET value=?').run('x'.repeat(100000));process.stdout.write('READY');setInterval(()=>{},1000);", hotPath], { windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] });
  const closed = once(writer, 'close'); let readyTimer;
  try { await Promise.race([once(writer.stdout, 'data').then(([bytes]) => { if (!String(bytes).includes('READY')) throw Error('The synthetic rollback writer did not reach its checkpoint.'); }), closed.then(() => { throw Error('The synthetic rollback writer exited before its checkpoint.'); }), new Promise((_, reject) => { readyTimer = setTimeout(() => reject(Error('The synthetic rollback writer timed out.')), 30000); })]); }
  finally { clearTimeout(readyTimer); if (writer.exitCode === null && writer.signalCode === null) writer.kill('SIGKILL'); await closed; }
  for (const name of ['operations.json', 'operations.archive.sqlite', 'operations.archive.sqlite-journal']) await fs.copyFile(path.join(hotHome, name), path.join(hotCopy, name));
  const recovered = await offlineBackup(hotHome, { capacity: new StorageCapacity(hotHome, { reserveBytes: 0 }) }); const recoveredManifest = JSON.parse(await fs.readFile(path.join(recovered.backupPath, 'manifest.json'), 'utf8'));
  cases.push({ name: 'hot-rollback', home: hotCopy, ownedRoot, expected: { accepted: true, result: recovered, manifest: recoveredManifest } });
  const links = [];
  for (const kind of ['root', 'backups', 'sidecar']) {
    const home = path.join(ownedRoot, 'backup-link-' + kind), outside = path.join(ownedRoot, 'backup-link-target-' + kind); await fs.mkdir(outside); const marker = path.join(outside, 'marker'); await fs.writeFile(marker, 'NEVER_CHANGE_LINK_TARGET');
    if (kind === 'root') await fs.symlink(outside, home, 'junction');
    else { await fs.mkdir(home); await fs.writeFile(path.join(home, 'opaque'), 'original'); await fs.symlink(outside, path.join(home, kind === 'backups' ? '.backups' : 'operations.archive.sqlite-journal'), 'junction'); }
    let refused = false; try { await offlineBackup(home); } catch { refused = true; } if (!refused) throw Error('The legacy snapshot unexpectedly followed a link.'); links.push({ kind, home, ownedRoot, marker });
  }
  const largeHome = path.join(ownedRoot, 'backup-large-metadata'); await fs.mkdir(largeHome, { recursive: true });
  const largeStore = new AttachmentStore(largeHome, () => now); const uploaded = await largeStore.upload(scope, { operationId, name: 'large-index.txt', mimeType: 'text/plain', dataBase64: 'YQ==' });
  await largeStore.pin(scope, [uploaded.id], threadId, clientId);
  const metadata = JSON.parse(await fs.readFile(path.join(largeHome, 'uploads.json'), 'utf8')); Object.values(metadata.entries)[0].padding = 'p'.repeat(64 * 1024 * 1024);
  await fs.writeFile(path.join(largeHome, 'uploads.json'), JSON.stringify(metadata));
  const reread = new AttachmentStore(largeHome, () => now); await reread.confirmPin(scope, threadId, clientId);
  const utf16Home = path.join(ownedRoot, 'metadata-utf16'); await fs.mkdir(utf16Home); const utf16Store = new AttachmentStore(utf16Home, () => now);
  const utf16Upload = await utf16Store.upload(scope, { operationId, name: 'utf16.txt', mimeType: 'text/plain', dataBase64: 'YQ==' }); await utf16Store.pin(scope, [utf16Upload.id], threadId, clientId);
  const utf16 = JSON.parse(await fs.readFile(path.join(utf16Home, 'uploads.json'), 'utf8')), utf16Entry = Object.values(utf16.entries)[0];
  utf16Entry.padding = '\ud800'; utf16Entry.data.extra = '\ud900'; utf16Entry.pins[0].privateNote = '\udfff'; utf16Entry.pins[0].origin = { operationId, payloadHash: revision(payload), extra: '\udfff' };
  await fs.writeFile(path.join(utf16Home, 'uploads.json'), JSON.stringify(utf16)); await new AttachmentStore(utf16Home, () => now).confirmPin(scope, threadId, clientId);
  if (Object.values(JSON.parse(await fs.readFile(path.join(utf16Home, 'uploads.json'), 'utf8')).entries)[0].padding !== '\ud800') throw Error('The actual legacy metadata writer lost its UTF-16 extension.');
  const partialHome = path.join(ownedRoot, 'metadata-partial-utf16'); await fs.mkdir(partialHome); const partialStore = new AttachmentStore(partialHome, () => now);
  await partialStore.begin(scope, { operationId, name: 'partial-utf16.txt', mimeType: 'text/plain', size: 1 }); await partialStore.append(scope, operationId, 0, 'YQ==');
  const partial = JSON.parse(await fs.readFile(path.join(partialHome, 'uploads.json'), 'utf8')), pending = Object.values(partial.transfers)[0]; pending.extra = '\ud800'; pending.data.extra = '\udfff'; const partialText = JSON.stringify(partial); await fs.writeFile(path.join(partialHome, 'uploads.json'), partialText);
  const completed = await new AttachmentStore(partialHome, () => now).complete(scope, operationId, 1, crypto.createHash('sha256').update('a').digest('hex')); await fs.writeFile(path.join(partialHome, 'uploads.json'), partialText);
  const refused = [];
  for (const change of ['release', 'token', 'origin', 'confirmed']) {
    const home = path.join(ownedRoot, 'metadata-refused-' + change); await fs.mkdir(home); const store = new AttachmentStore(home, () => now);
    const file = await store.upload(scope, { operationId, name: 'proof.txt', mimeType: 'text/plain', dataBase64: 'YQ==' }); const origin = { operationId, payloadHash: revision(payload), extra: 'preserve-unknown-origin' };
    await store.pin(scope, [file.id], threadId, clientId, origin); const before = await fs.readFile(path.join(home, 'uploads.json'), 'utf8');
    const expected = await store.reconcileRefusedPins(async () => {
      if (change === 'token') await store.pin(scope, [file.id], threadId, clientId, origin);
      else if (change === 'origin') await store.pin(scope, [file.id], threadId, clientId, { ...origin, payloadHash: 'c'.repeat(24) });
      else if (change === 'confirmed') await store.confirmPin(scope, threadId, clientId);
      return true;
    });
    await fs.writeFile(path.join(home, 'uploads.json'), before); refused.push({ home, ownedRoot, change, scope, threadId, clientId, uploaded: file, origin, expected });
  }
  await fs.writeFile(path.join(directory, 'backup-cases.json'), JSON.stringify({ now, cases, links, refused, partial: { home: partialHome, ownedRoot, scope, operationId, completed }, large: { home: largeHome, ownedRoot, scope, threadId, clientId, uploaded, size: (await fs.stat(path.join(largeHome, 'uploads.json'))).size }, utf16: { home: utf16Home, ownedRoot, scope, threadId, clientId, uploaded: utf16Upload } }));
}

export async function verifyCSharpBackupFixtures(directory) {
  const { Auth } = await import('../dist/legacy/services/bff/auth.js'); const { CommandJournal, AttachmentStore } = await import('../dist/legacy/services/bff/composer.js');
  const { BranchJournal } = await import('../dist/legacy/services/bff/branch.js'); const { QueueClaims } = await import('../dist/legacy/services/bff/queue-claims.js'); const { randomUUID } = await import('node:crypto');
  const restored = JSON.parse(await readFile(path.join(directory, 'backup-restored-csharp.json'), 'utf8')); const corpus = JSON.parse(await readFile(path.join(directory, 'backup-cases.json'), 'utf8')); const row = corpus.cases.find(value => value.name === 'restore');
  if (!path.resolve(restored.root).startsWith(path.resolve(row.ownedRoot) + path.sep) || await readFile(path.join(row.ownedRoot, 'fixture-owner'), 'utf8') !== path.resolve(directory)) throw Error('Restored backup escaped its synthetic fixture namespace.');
  const auth = new Auth(restored.root); await auth.initialize('reverse-reader-source'); const session = await auth.refresh(restored.session.refreshToken, randomUUID(), { ...auth.identity, capabilities: {} });
  if (session.serverId !== restored.session.serverId || session.accountEpoch !== restored.session.accountEpoch || session.refreshToken !== restored.session.refreshToken) throw Error('Snapshot restore changed permanent phone authority.');
  let dispatches = 0; const journal = new CommandJournal(restored.root), branches = new BranchJournal(restored.root);
  try {
    if ((await journal.execute(restored.scope, restored.operationId, restored.payload, 'send', async () => { dispatches++; throw Error('A restored unknown cannot dispatch.'); })).status !== 'uncertain') throw Error('A restored unknown command changed.');
    if ((await branches.execute(restored.scope, 'synthetic-source', restored.threadId, row.branchRequest, async () => { dispatches++; throw Error('A restored unknown branch cannot dispatch.'); })).status !== 'uncertain') throw Error('A restored unknown branch changed.');
  } finally { await journal.close(); await branches.close(); }
  const files = await new AttachmentStore(restored.root).resolve(restored.scope, [restored.uploadId]); const claims = await new QueueClaims(restored.root).page(restored.scope, restored.threadId, 'synthetic-source');
  if (files.length !== 1 || claims.length !== 1 || dispatches !== 0) throw Error('Snapshot restore lost its original pins or recovery input.');
  return { devices: 1, commands: 1, branches: 1, claims: 1, uploads: 1, dispatches };
}

export async function writeLegacyDiagnosticsFixtures(directory) {
  const {createBff}=await import('../dist/legacy/services/bff/server.js');
  const {MockCodex}=await import('../dist/legacy/services/bff/mock.js');
  const {StorageCapacity}=await import('../dist/legacy/services/bff/storage-capacity.js');
  const {HttpError}=await import('../dist/legacy/services/bff/domain.js');
  const home=path.join(directory,'diagnostics-state');await mkdir(home,{recursive:true});
  const originals={'operations.json':{schema:1,rows:{}},'branches.json':{schema:1,rows:{}},'queue-claims.json':{schema:1,rows:{},receipts:[]},'uploads.json':{schema:2,maintenanceVersion:1,entries:{},transfers:{},garbage:{}}};
  for(const [name,value]of Object.entries(originals))await writeFile(path.join(home,name),JSON.stringify(value));
  const source=new MockCodex();let phase='ready';
  // Pin the optional capability on this synthetic adapter for both serializers.
  source.capabilities.sessionConnect ??= false;
  source.identity=async()=>{if(phase==='unavailable')throw new HttpError(503,'codex_unavailable','Synthetic outage');return phase==='changed'?'changed-source':'synthetic-source';};
  source.sourceHealth=()=>({phase:phase==='unavailable'?'waiting':'ready',error:phase==='unavailable'?'codex_unavailable':null});
  Object.assign(source.metrics,{rpcBytes:17,ipcBytes:5,reads:3,rpcMs:1.5});
  const now=1767225600000,previous=Date.now;Date.now=()=>now;
  const app=await createBff({adapter:source,stateDir:home,adminToken:'synthetic-diagnostics-admin',maintenance:false,now:()=>now,storageCapacity:new StorageCapacity(home,{reserveBytes:0,probe:async()=>({bavail:1n<<60n,bsize:1n})})});
  try {
    const enrollment=await app.auth.enrollment();const session=await app.auth.pair(enrollment.secret,'Synthetic phone',randomUUID(),app.identity());
    const states={};for(const name of Object.keys(originals))states[name]=(await readFile(path.join(home,name))).toString('base64');
    const diagnostics=await app.app.inject({method:'GET',url:'/v1/diagnostics',headers:{authorization:'Bearer '+session.accessToken}});
    const readiness=[];
    for(const condition of ['ready','unavailable','changed','corrupt-index']){
      phase=condition==='corrupt-index'?'ready':condition;
      if(condition==='corrupt-index')await writeFile(path.join(home,'operations.json'),'[]');
      const r=await app.app.inject({method:'GET',url:'/internal/readiness',headers:{'x-pc-admin':'synthetic-diagnostics-admin'}});
      readiness.push({condition,status:r.statusCode,body:r.json()});
    }
    await writeFile(path.join(directory,'diagnostics-cases.json'),JSON.stringify({states,diagnostics:{status:diagnostics.statusCode,body:diagnostics.json()},readiness}));
  } finally {await app.app.close();Date.now=previous;}
}

async function maintenanceFixtures(directory) {
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { AttachmentStore, CommandJournal } = await import('../dist/legacy/services/bff/composer.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const { HttpError, revision } = await import('../dist/legacy/services/bff/domain.js');
  const now = 1793836800000, op = '00000000-0000-4000-8000-000000000021'; let current = now;
  const configs = [
    ...['absent', 'delivered', 'queued', 'unknown'].map(evidence => ({ name: 'confirmed-' + evidence, confirmed: true, evidence })),
    { name: 'active-keeps-confirmed', confirmed: true, evidence: 'absent', active: true },
    { name: 'truncated-keeps-confirmed', confirmed: true, evidence: 'absent', truncated: true },
    { name: 'native-queue-keeps-confirmed', confirmed: true, evidence: 'absent', queued: true },
    { name: 'claim-keeps-confirmed', confirmed: true, evidence: 'absent', claim: true },
    { name: 'different-host-keeps-confirmed', confirmed: true, evidence: 'absent', otherHost: true },
    { name: 'source-changes-after-proof', confirmed: true, evidence: 'absent', sourceChange: true },
    { name: 'read-fails-keeps-confirmed', confirmed: true, evidence: 'absent', readFailure: true },
    { name: 'shared-unsupported-keeps-confirmed', confirmed: true, evidence: 'absent', shared: false },
    { name: 'unconfirmed-no-proof-kept' }, { name: 'exact-refusal-expires', refused: true }, { name: 'mismatched-refusal-kept', refused: true, wrongHash: true },
    { name: 'unsubmitted-expires', noPin: true },
    { name: 'maintenance-missing-admin', confirmed: true, admin: false }, { name: 'maintenance-remote-admin', confirmed: true, remote: true },
    { name: 'maintenance-unknown-fields-removed', noPin: true, body: { unused: true } }, { name: 'maintenance-invalid-body', body: [] },
    { name: 'maintenance-source-unavailable', confirmed: true, unavailable: true },
  ];
  const rows = [], previous = Date.now;
  try {
    Date.now = () => current;
    for (const config of configs) {
      current = now; const home = path.join(directory, 'storage-maintenance-' + rows.length); await mkdir(home, { recursive: true }); let epoch = 'epoch', reads = 0, inspections = 0;
      const adapter = new MockCodex(config.shared !== false); adapter.identity = async () => { if (config.unavailable && current > now) throw new HttpError(503, 'codex_unavailable', 'Synthetic unavailable source', true); return epoch; };
      adapter.readSharedQueue = async id => { reads++; if (config.readFailure) throw Error('Synthetic read failure'); return { schemaVersion: 1, threadId: id, source: 'codex', canPause: false, paused: false, items: config.queued ? [{ id: 'queued', message: { operationId: 'pin-client' } }] : [], truncated: Boolean(config.truncated), revision: 'native', observedAt: current }; };
      adapter.queueReady = async () => !config.active;
      adapter.reconcileShared = async () => { inspections++; if (config.sourceChange) epoch = 'changed-source'; return config.evidence || 'unknown'; };
      const bff = await createBff({ adapter, stateDir: home, adminToken: 'synthetic-storage-admin', maintenance: false, now: () => current });
      try {
        const enrollment = await bff.auth.enrollment(), session = await bff.auth.pair(enrollment.secret, 'Synthetic storage phone', randomUUID(), bff.identity()); const scope = (config.otherHost ? 'other-host' : bff.auth.identity.accountEpoch) + ':' + session.deviceId;
        const store = new AttachmentStore(home, () => current); const uploaded = await store.upload(scope, { operationId: op, name: 'private-original.txt', mimeType: 'text/plain', dataBase64: 'eA==' });
        if (!config.noPin) {
          const payload = { kind: 'send', text: 'PRIVATE_SUBMISSION' }, origin = config.refused ? { operationId: op, payloadHash: config.wrongHash ? 'f'.repeat(24) : revision(payload) } : undefined;
          if (config.refused) { const journal = new CommandJournal(home); try { await journal.execute(scope, op, payload, 'send', async () => { throw new HttpError(409, 'command_rejected', 'Synthetic refusal'); }); } catch (error) { if (error.code !== 'command_rejected') throw error; } finally { await journal.close(); } }
          const pin = await store.pin(scope, [uploaded.id], 'chat', 'pin-client', origin); if (config.confirmed) await store.confirmPin(scope, 'chat', 'pin-client', pin);
        }
        if (config.claim) await writeFile(path.join(home, 'queue-claims.json'), JSON.stringify({ schema: 1, rows: { claim: { scope, threadId: 'chat', operationId: 'claim-operation', native: { id: 'original', clientUserMessageId: 'pin-client', input: [] }, stage: 'uncertain', createdAt: now } }, receipts: [] }));
        const files = {}; for (const name of ['devices.json', 'uploads.json', 'operations.json', 'queue-claims.json']) { try { files[name] = await readFile(path.join(home, name), 'utf8'); } catch (error) { if (error.code !== 'ENOENT') throw error; } }
        current += 2 * 86400000;
        const request = { method: 'POST', url: '/internal/storage/maintain', headers: { ...(config.admin === false ? {} : { 'x-pc-admin': 'synthetic-storage-admin' }) }, ...(config.remote ? { remoteAddress: '192.0.2.1' } : {}), payload: config.body ?? {} };
        const response = await bff.app.inject(request); const after = JSON.parse(await readFile(path.join(home, 'uploads.json'), 'utf8'));
        let exists = true; const uploadPath = Object.values(JSON.parse(files['uploads.json']).entries)[0].data.path;
        try { await readFile(uploadPath); } catch (error) { if (error.code === 'ENOENT') exists = false; else throw error; }
        rows.push({ name: config.name, config, now: current, files, response: response.json(), status: response.statusCode, reads, inspections, after, exists });
      } finally { await bff.app.close(); }
    }
  } finally { Date.now = previous; }
  await writeFile(path.join(directory, 'storage-maintenance-cases.json'), JSON.stringify(rows));
}
