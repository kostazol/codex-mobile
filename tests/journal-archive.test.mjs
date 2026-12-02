import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, writeFile, rename, rm, stat } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { CommandJournal } from '../dist/legacy/services/bff/composer.js';
import { BranchJournal } from '../dist/legacy/services/bff/branch.js';
import { JournalArchive } from '../dist/legacy/services/bff/journal-archive.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';
import { revision } from '../dist/legacy/services/bff/domain.js';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { LegacyCommandJournal } from '../dist/tests/fixtures/legacy-command-journal-v1.js';

const scope = 'synthetic-archive-scope';
const command = index => ({ operationId: `synthetic-${index}`, payload: { text: `Synthetic input ${index}` } });
async function fixture(kind = 'operations') {
  const prefix = path.join(os.tmpdir(), 'codex-journal-archive-'), directory = await mkdtemp(prefix), journals = [];
  const rows = Object.create(null);
  for (let index = 0; index < 10000; index++) {
    const { operationId, payload } = command(index);
    rows[revision({ scope, operationId })] = { hash: revision(payload), result: { operationId, status: index === 0 ? 'uncertain' : 'accepted', action: index === 0 ? 'queue' : 'send' } };
  }
  const file = path.join(directory, `${kind}.json`), archiveFile = path.join(directory, `${kind}.archive.sqlite`);
  await writeFile(file, JSON.stringify({ schema: 1, rows }), { mode: 0o600 });
  return { directory, file, archiveFile, rows, track(journal) { journals.push(journal); return journal; },
    async close() { for (const journal of journals) await journal.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}
async function execute(journal, index, work = async () => { throw Error('Historical receipt must not redispatch'); }) {
  const input = command(index); return journal.execute(scope, input.operationId, input.payload, 'send', work);
}

test('legacy ten-thousand-row journals compact to indexed receipts while preserving cold unknowns and scope bindings', async () => {
  const f = await fixture(); let sends = 0, ticks = 0;
  const timer = setInterval(() => { ticks++; }, 1);
  try {
    const journal = f.track(new CommandJournal(f.directory));
    assert.equal((await execute(journal, 'new', async () => { sends++; return 'send'; })).status, 'accepted');
    assert.equal(sends, 1); assert.ok(ticks > 0, 'Archive I/O must yield the main event loop');
    const hot = JSON.parse(await readFile(f.file, 'utf8'));
    assert.equal(hot.schema, 2); assert.equal(hot.archive, 1); assert.ok(Object.keys(hot.rows).length <= 256);
    assert.equal(hot.rows[revision({ scope, operationId: command(0).operationId })], undefined);
    assert.equal((await execute(journal, 0)).status, 'uncertain');
    assert.equal((await execute(journal, 1)).status, 'accepted');
    const reopened = f.track(new CommandJournal(f.directory));
    for (const index of [0, 1, 5000, 9999]) assert.equal((await execute(reopened, index)).status, index === 0 ? 'uncertain' : 'accepted');
    await assert.rejects(reopened.execute(scope, command(0).operationId, { text: 'Different payload' }, 'send', async () => { sends++; return 'send'; }), error => error.code === 'operation_conflict');
    await reopened.execute('another-scope', command(0).operationId, command(0).payload, 'send', async () => { sends++; return 'send'; });
    assert.equal(sends, 2);
    const db = new DatabaseSync(f.archiveFile, { readOnly: true });
    try { assert.equal(db.prepare('PRAGMA journal_mode').get().journal_mode, 'delete'); assert.ok(db.prepare('SELECT count(*) as n FROM receipts').get().n >= 9745); }
    finally { db.close(); }
    await assert.rejects(stat(f.archiveFile + '-wal'), { code: 'ENOENT' });
  } finally { clearInterval(timer); await f.close(); }
});

for (const fault of ['archive', 'hot']) test(`failed ${fault} migration keeps the complete legacy journal and can retry without dispatch loss`, async () => {
  const f = await fixture(); const before = await readFile(f.file); let failing = true, sends = 0;
  const actual = new JournalArchive(f.directory, 'operations');
  class FaultArchive extends JournalArchive {
    async put(rows, required) { if (failing && fault === 'archive') throw Error('Synthetic archive failure'); await actual.put(rows, required); }
    async get(key) { return actual.get(key); }
    async close() { await actual.close(); await super.close(); }
  }
  const archive = new FaultArchive(f.directory, 'operations');
  const writer = async (file, text) => { if (failing && fault === 'hot') throw Error('Synthetic hot snapshot failure'); await writePrivateFile(file, text); };
  try {
    const journal = f.track(new CommandJournal(f.directory, writer, archive));
    const work = async () => { sends++; return 'send'; };
    await assert.rejects(execute(journal, 'new', work), error => error.code === 'operation_storage_unavailable');
    assert.equal(sends, 0); assert.deepEqual(await readFile(f.file), before);
    assert.equal((await execute(journal, 0)).status, 'uncertain');
    failing = false;
    assert.equal((await execute(journal, 'new', work)).status, 'accepted'); assert.equal(sends, 1);
    const reopened = f.track(new CommandJournal(f.directory));
    assert.equal((await execute(reopened, 0)).status, 'uncertain');
    assert.equal((await execute(reopened, 'new')).status, 'accepted'); assert.equal(sends, 1);
  } finally { await f.close(); }
});

test('a required archive cannot be silently recreated when missing and restoration can retry the same instance', async () => {
  const f = await fixture(); let sends = 0;
  try {
    const first = f.track(new CommandJournal(f.directory)); await execute(first, 'new', async () => 'send'); await first.close();
    const backup = f.archiveFile + '.owned-backup'; await rename(f.archiveFile, backup);
    const reopened = f.track(new CommandJournal(f.directory));
    await assert.rejects(execute(reopened, 0), error => error.code === 'operation_storage_unavailable');
    await assert.rejects(execute(reopened, 'another', async () => { sends++; return 'send'; }), error => error.code === 'operation_storage_unavailable');
    await assert.rejects(stat(f.archiveFile), { code: 'ENOENT' }); assert.equal(sends, 0);
    await rename(backup, f.archiveFile);
    assert.equal((await execute(reopened, 0)).status, 'uncertain');
    await execute(reopened, 'another', async () => { sends++; return 'send'; }); assert.equal(sends, 1);
  } finally { await f.close(); }
});

test('corrupt cold record bytes fail closed instead of being mistaken for a new operation', async () => {
  const f = await fixture(); let sends = 0;
  try {
    const first = f.track(new CommandJournal(f.directory)); await execute(first, 'new', async () => 'send'); await first.close();
    const db = new DatabaseSync(f.archiveFile);
    try { db.prepare('UPDATE receipts SET value=? WHERE key=?').run('{}', revision({ scope, operationId: command(0).operationId })); }
    finally { db.close(); }
    const reopened = f.track(new CommandJournal(f.directory));
    await assert.rejects(execute(reopened, 0, async () => { sends++; return 'send'; }), error => error.code === 'operation_storage_unavailable'); assert.equal(sends, 0);
  } finally { await f.close(); }
});

test('a cold queue settlement dominates the old tombstone and remains accepted after another compaction', async () => {
  const f = await fixture();
  try {
    const journal = f.track(new CommandJournal(f.directory)); await execute(journal, 'new', async () => 'send');
    assert.equal(await journal.reconcileQueue(scope, command(0).operationId, command(0).payload), true);
    assert.equal((await execute(journal, 0)).status, 'accepted');
    for (let index = 0; index < 260; index++) await execute(journal, `added-${index}`, async () => 'send');
    const reopened = f.track(new CommandJournal(f.directory)); assert.equal((await execute(reopened, 0)).status, 'accepted');
    const hot = JSON.parse(await readFile(f.file, 'utf8')); assert.ok(Object.keys(hot.rows).length <= 256);
  } finally { await f.close(); }
});

test('branch archive preserves unknown creations and checkpoint-only continuation with exact source bindings', async () => {
  const f = await fixture('branches'); let forks = 0, readbacks = 0;
  const epoch = 'synthetic-source', sourceId = 'synthetic-chat', thread = { id: 'synthetic-fork', title: 'Synthetic fork', updatedAt: 1, phase: 'idle', queued: false, project: null };
  const request = index => ({ operationId: `synthetic-${index}`, turnId: 'synthetic-turn', messageId: 'synthetic-message' });
  const rows = Object.create(null);
  for (let index = 0; index < 10000; index++) {
    const input = request(index);
    rows[revision({ scope, operationId: input.operationId })] = { hash: revision({ epoch, sourceId, request: input }), dispatched: true, result: { operationId: input.operationId, status: index < 2 ? 'uncertain' : 'accepted', action: 'branch', ...(index === 0 ? {} : { thread }) } };
  }
  await writeFile(f.file, JSON.stringify({ schema: 1, rows }));
  const work = async (hooks, known) => { if (known) { readbacks++; assert.deepEqual(known, thread); } else { await hooks.dispatch(); forks++; await hooks.created(thread); } return thread; };
  try {
    const journal = f.track(new BranchJournal(f.directory));
    await journal.execute(scope, epoch, sourceId, request('new'), work); assert.equal(forks, 1);
    assert.equal((await journal.execute(scope, epoch, sourceId, request(0), work)).status, 'uncertain'); assert.equal(forks, 1);
    assert.equal((await journal.execute(scope, epoch, sourceId, request(1), work)).status, 'accepted'); assert.equal(readbacks, 1); assert.equal(forks, 1);
    const reopened = f.track(new BranchJournal(f.directory));
    assert.equal((await reopened.execute(scope, epoch, sourceId, request(1), work)).status, 'accepted'); assert.equal(readbacks, 1);
    await assert.rejects(reopened.execute(scope, 'another-source', sourceId, request(0), work), error => error.code === 'operation_conflict'); assert.equal(forks, 1);
    assert.ok(Object.keys(JSON.parse(await readFile(f.file, 'utf8')).rows).length <= 256);
  } finally { await f.close(); }
});

test('small journals preserve their schema-one format without starting an archive', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-journal-archive-small-'), directory = await mkdtemp(prefix), journal = new CommandJournal(directory);
  try {
    await execute(journal, 'new', async () => 'send');
    assert.equal(JSON.parse(await readFile(path.join(directory, 'operations.json'), 'utf8')).schema, 1);
    await assert.rejects(stat(path.join(directory, 'operations.archive.sqlite')), { code: 'ENOENT' });
  } finally { await journal.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); }
});

test('the old schema-one implementation refuses an archived journal without forgetting or replaying it', async () => {
  const f = await fixture(); let sends = 0;
  try {
    const journal = f.track(new CommandJournal(f.directory)); await execute(journal, 'new', async () => 'send');
    const before = await readFile(f.file), legacy = new LegacyCommandJournal(f.directory);
    await assert.rejects(execute(legacy, 0, async () => { sends++; return 'send'; }));
    await assert.rejects(execute(legacy, 'different', async () => { sends++; return 'send'; }));
    assert.equal(sends, 0); assert.deepEqual(await readFile(f.file), before);
  } finally { await f.close(); }
});

test('a SQLite transaction failure rolls back its entire cold-record batch', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-journal-archive-transaction-'), directory = await mkdtemp(prefix), archive = new JournalArchive(directory, 'operations');
  const existing = '1'.repeat(24), first = '2'.repeat(24), rejected = '3'.repeat(24);
  try {
    await archive.put({ [existing]: { synthetic: 'old' } }, false);
    const db = new DatabaseSync(path.join(directory, 'operations.archive.sqlite'));
    try { db.exec(`CREATE TRIGGER synthetic_abort BEFORE INSERT ON receipts WHEN NEW.key='${rejected}' BEGIN SELECT RAISE(ABORT, 'Synthetic write failure'); END`); }
    finally { db.close(); }
    await assert.rejects(archive.put({ [first]: { synthetic: 'new' }, [rejected]: { synthetic: 'refused' } }, true));
    assert.deepEqual(await archive.get(existing), { synthetic: 'old' });
    assert.equal(await archive.get(first), undefined); assert.equal(await archive.get(rejected), undefined);
  } finally { await archive.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); }
});

test('real BFF health requests remain responsive while its command journal waits for a SQLite lock', async () => {
  const f = await fixture(); let backend, db, sending;
  try {
    const journal = f.track(new CommandJournal(f.directory)); await execute(journal, 'new', async () => 'send'); await journal.close();
    const adapter = new MockCodex(); backend = await createBff({ adapter, stateDir: f.directory, adminToken: 'synthetic', maintenance: false });
    const enrollment = await backend.auth.enrollment();
    const { randomUUID } = await import('node:crypto');
    const session = await backend.auth.pair(enrollment.secret, 'Synthetic archive probe', randomUUID(), backend.identity());
    const origin = await backend.app.listen({ host: '127.0.0.1', port: 0 });
    db = new DatabaseSync(f.archiveFile); db.exec('BEGIN EXCLUSIVE');
    let completed = false;
    sending = fetch(origin + '/v1/threads/chat-03/messages', { method: 'POST', headers: { authorization: `Bearer ${session.accessToken}`, 'content-type': 'application/json' }, body: JSON.stringify({ operationId: randomUUID(), text: 'Synthetic archive responsiveness', model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'now' }), signal: AbortSignal.timeout(10000) }).then(response => { completed = true; return response; });
    const health = await fetch(origin + '/healthz', { signal: AbortSignal.timeout(1000) }); assert.equal(health.status, 200);
    await new Promise(resolve => setTimeout(resolve, 100));
    assert.equal(completed, false); assert.equal(adapter.sent.length, 0);
    db.exec('COMMIT'); db.close(); db = undefined;
    const sent = await sending; assert.equal(sent.status, 200); assert.equal((await sent.json()).status, 'accepted'); assert.equal(adapter.sent.length, 1);
  } finally {
    if (db) { if (db.isTransaction) db.exec('ROLLBACK'); db.close(); }
    await sending?.catch(() => {}); await backend?.app.close(); await f.close();
  }
});

test('an abrupt SQLite writer death recovers its hot rollback journal without losing an unknown operation', async () => {
  const f = await fixture(); let writer;
  try {
    const first = f.track(new CommandJournal(f.directory)); await execute(first, 'new', async () => 'send'); await first.close();
    const script = `
      const { DatabaseSync } = require('node:sqlite');
      const db = new DatabaseSync(process.argv[1]);
      db.exec('PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA cache_size=5; BEGIN IMMEDIATE');
      db.exec('DELETE FROM receipts');
      const put = db.prepare('INSERT INTO receipts(key,value,digest) VALUES (?,?,?)');
      for (let i=0; i<2000; i++) put.run(i.toString(16).padStart(24,'0'), JSON.stringify({ synthetic: 'uncommitted'.repeat(256) }), 'uncommitted');
      process.stdout.write('SYNTHETIC_TRANSACTION_OPEN\\n');
      setInterval(() => {}, 1000);
    `;
    writer = spawn(process.execPath, ['-e', script, f.archiveFile], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    const opened = new Promise((resolve, reject) => {
      let output = '';
      writer.stdout.on('data', bytes => { output += bytes.toString(); if (output.includes('SYNTHETIC_TRANSACTION_OPEN')) resolve(); });
      writer.once('error', reject); writer.once('exit', () => reject(Error('Synthetic writer exited before opening its transaction')));
    });
    await opened;
    assert.ok((await stat(f.archiveFile + '-journal')).size > 512);
    const closed = once(writer, 'close'); writer.kill('SIGKILL'); await closed; writer = undefined;
    const reopened = f.track(new CommandJournal(f.directory));
    assert.equal((await execute(reopened, 0)).status, 'uncertain');
    assert.equal((await execute(reopened, 1)).status, 'accepted');
    await assert.rejects(stat(f.archiveFile + '-journal'), { code: 'ENOENT' });
  } finally { if (writer) { const closed = once(writer, 'close'); writer.kill('SIGKILL'); await closed; } await f.close(); }
});
