import { parentPort, workerData } from 'node:worker_threads';
import { DatabaseSync } from 'node:sqlite';
import { chmodSync, existsSync, lstatSync } from 'node:fs';
import { createHash } from 'node:crypto';

const { file, kind } = workerData as { file: string; kind: string };
const digest = (key: string, value: string) => createHash('sha256').update(key + '\0' + value).digest('hex');
const validKey = (key: unknown): key is string => typeof key === 'string' && /^[a-f0-9]{24}$/.test(key);

// Each message closes its connection before replying. Temporary-directory
// cleanup and process shutdown never depend on a live SQLite file descriptor.
parentPort!.on('message', (request: { id: number; action: 'get' | 'put' | 'verify'; key?: string; rows?: Record<string, unknown>; required?: boolean }) => {
  let db: DatabaseSync | undefined;
  try {
    const required = request.action !== 'put' || request.required === true;
    if (required && !existsSync(file)) throw Error('Required archive is missing.');
    if (existsSync(file)) { const stat = lstatSync(file); if (!stat.isFile() || stat.isSymbolicLink()) throw Error('Invalid archive file.'); }
    // Existing archives need a writable connection even for lookup: after an
    // abrupt writer death SQLite must roll back its hot journal before reading.
    // The required-file/version checks still forbid silently creating a new
    // empty history in place of a missing archive.
    db = new DatabaseSync(file, { allowExtension: false });
    db.exec('PRAGMA busy_timeout=5000');
    if (request.action === 'put') chmodSync(file, 0o600);
    const version = db.prepare('PRAGMA user_version').get()!.user_version;
    if (version === 0 && !required) {
      // Avoid WAL on the bundled SQLite 3.50.2. Rollback journaling plus FULL
      // synchronous writes are explicit, verified connection invariants.
      if (db.prepare('PRAGMA journal_mode=DELETE').get()!.journal_mode !== 'delete') throw Error('Unsafe archive journal mode.');
      db.exec('PRAGMA synchronous=FULL; PRAGMA trusted_schema=OFF; BEGIN IMMEDIATE');
      try {
        db.exec('CREATE TABLE metadata(kind TEXT NOT NULL) STRICT; CREATE TABLE receipts(key TEXT PRIMARY KEY, value TEXT NOT NULL, digest TEXT NOT NULL) STRICT, WITHOUT ROWID');
        db.prepare('INSERT INTO metadata(kind) VALUES (?)').run(kind);
        db.exec('PRAGMA user_version=1; COMMIT');
      } catch (error) { if (db.isTransaction) db.exec('ROLLBACK'); throw error; }
    } else if (version !== 1) throw Error('Unsupported archive schema.');
    db.exec('PRAGMA synchronous=FULL; PRAGMA trusted_schema=OFF');
    if (db.prepare('PRAGMA journal_mode').get()!.journal_mode !== 'delete' || db.prepare('PRAGMA synchronous').get()!.synchronous !== 2) throw Error('Unexpected archive durability settings.');
    const identity = db.prepare('SELECT kind FROM metadata').all();
    if (identity.length !== 1 || identity[0]!.kind !== kind) throw Error('Archive belongs to another journal.');
    let value: unknown;
    if (request.action === 'get') {
      if (!validKey(request.key)) throw Error('Invalid archive key.');
      const row = db.prepare('SELECT value, digest FROM receipts WHERE key = ?').get(request.key);
      if (row) {
        if (typeof row.value !== 'string' || row.digest !== digest(request.key, row.value)) throw Error('Archive record checksum mismatch.');
        value = JSON.parse(row.value);
      }
    } else if (request.action === 'put') {
      if (!request.rows || Array.isArray(request.rows)) throw Error('Invalid archive batch.');
      const insert = db.prepare('INSERT INTO receipts(key, value, digest) VALUES (?, ?, ?) ON CONFLICT(key) DO UPDATE SET value=excluded.value, digest=excluded.digest');
      db.exec('BEGIN IMMEDIATE');
      try {
        for (const [key, row] of Object.entries(request.rows)) {
          if (!validKey(key) || !row || typeof row !== 'object') throw Error('Invalid archive record.');
          const json = JSON.stringify(row); insert.run(key, json, digest(key, json));
        }
        db.exec('COMMIT');
      } catch (error) { if (db.isTransaction) db.exec('ROLLBACK'); throw error; }
    } else if (request.action !== 'verify') throw Error('Invalid archive action.');
    db.close(); db = undefined;
    parentPort!.postMessage({ id: request.id, ok: true, value });
  } catch {
    try { db?.close(); } catch { /* Never expose an unconfirmed result. */ }
    parentPort!.postMessage({ id: request.id, ok: false });
  }
});
