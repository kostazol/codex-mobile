import { open, readFile, writeFile, mkdir, readdir, lstat, unlink, rename, copyFile, chmod } from 'node:fs/promises';
import { constants, createReadStream } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { DatabaseSync, backup } from 'node:sqlite';
import { randomUUID, createHash } from 'node:crypto';
import path from 'node:path';
import { StorageCapacity } from './storage-capacity.js';
import type { JournalKind } from './journal-archive.js';
import { stateRecoveryDirectory, withStateLeaseGuard } from './state-lease.js';

interface FileEntry { path: string; size: number; sha256: string }
interface Inventory { files: FileEntry[]; directories: string[] }
interface ArchiveEntry { kind: JournalKind; count: number; digest: string }
type Json = Record<string, unknown>;

const code = (error: unknown) => (error as NodeJS.ErrnoException).code;
function inside(root: string, value: string) {
  const base = path.resolve(root) + path.sep, target = path.resolve(value);
  const compare = (text: string) => process.platform === 'win32' ? text.toLowerCase() : text;
  if (!compare(target).startsWith(compare(base))) throw Error('Snapshot path escaped its private boundary.');
  return target;
}
async function hash(file: string) {
  const digest = createHash('sha256');
  for await (const chunk of createReadStream(file)) digest.update(chunk);
  return digest.digest('hex');
}
async function flush(file: string) {
  const handle = await open(file, 'r+');
  try { await handle.sync(); } finally { await handle.close(); }
}
async function flushDirectory(directory: string) {
  // Node cannot fsync directory handles on Windows. File flushes still precede
  // publication; do not claim power-loss durability of the directory rename.
  if (process.platform === 'win32') return;
  const handle = await open(directory, 'r');
  try { await handle.sync(); } finally { await handle.close(); }
}
async function privateDirectory(directory: string) {
  try { await mkdir(directory, { mode: 0o700 }); }
  catch (error) { if (code(error) !== 'EEXIST') throw error; }
  const info = await lstat(directory);
  if (!info.isDirectory() || info.isSymbolicLink()) throw Error('Snapshot directory must not be a symlink or another file.');
  if (process.platform === 'win32') {
    const sid = execFileSync('whoami', ['/user', '/fo', 'csv', '/nh'], { encoding: 'utf8', windowsHide: true }).match(/S-1-5-[\d-]+/)?.[0];
    if (!sid) throw Error('Cannot resolve the private snapshot owner.');
    execFileSync('icacls', [directory, '/inheritance:r', '/grant:r', `*${sid}:(OI)(CI)F`], { stdio: 'ignore', windowsHide: true });
  } else await chmod(directory, 0o700);
}
async function acquire(directory: string, id: string) {
  const file = path.join(directory, 'instance.lock');
  let handle;
  try { handle = await open(file, 'wx', 0o600); }
  catch (error) {
    if (code(error) !== 'EEXIST') throw error;
    // Never unlink even a stale/unreadable lock here. This avoids racing an old
    // BFF's stale-lock recovery. A clean BFF shutdown removes its own lock.
    throw Object.assign(Error('State ownership is locked. Stop only this BFF cleanly before an offline snapshot; leave Desktop running. Preserve and inspect any stale lock.'), { code: 'storage_in_use' });
  }
  try { await handle.writeFile(JSON.stringify({ pid: process.pid, kind: 'snapshot', snapshotId: id })); await handle.sync(); }
  finally { await handle.close(); }
  const owns = async () => {
    const info = await lstat(file);
    if (!info.isFile() || info.isSymbolicLink()) return false;
    const value = JSON.parse(await readFile(file, 'utf8'));
    return value.pid === process.pid && value.kind === 'snapshot' && value.snapshotId === id;
  };
  return { owns, async release() { if (await owns()) { await unlink(file); await flushDirectory(directory); } } };
}
const object = (value: unknown): value is Json => value !== null && typeof value === 'object' && !Array.isArray(value);
async function json(directory: string, name: string): Promise<Json | undefined> {
  let text: string;
  const file = inside(directory, path.join(directory, name));
  try {
    const info = await lstat(file);
    if (!info.isFile() || info.isSymbolicLink()) throw Error('Invalid private-state index path.');
    text = await readFile(file, 'utf8');
  } catch (error) { if (code(error) === 'ENOENT') return; throw error; }
  const value: unknown = JSON.parse(text);
  if (!object(value)) throw Error('Invalid private-state index.');
  return value;
}
function archiveDigest(db: DatabaseSync, kind: JournalKind): ArchiveEntry {
  db.exec('PRAGMA busy_timeout=1000; PRAGMA trusted_schema=OFF');
  if (db.prepare('PRAGMA user_version').get()?.user_version !== 1 || db.prepare('PRAGMA journal_mode').get()?.journal_mode !== 'delete') throw Error('Unsupported snapshot archive.');
  const identity = db.prepare('SELECT kind FROM metadata').all();
  if (identity.length !== 1 || identity[0]!.kind !== kind || db.prepare('PRAGMA quick_check').get()?.quick_check !== 'ok') throw Error('Snapshot archive failed validation.');
  const digest = createHash('sha256'); let count = 0;
  for (const row of db.prepare('SELECT key,value,digest FROM receipts ORDER BY key').iterate()) {
    if (typeof row.key !== 'string' || !/^[a-f0-9]{24}$/.test(row.key) || typeof row.value !== 'string' || row.digest !== createHash('sha256').update(row.key + '\0' + row.value).digest('hex') || !object(JSON.parse(row.value))) throw Error('Snapshot archive contains an unverified receipt.');
    digest.update(row.key + '\0' + row.value + '\0' + row.digest); count++;
  }
  return { kind, count, digest: digest.digest('hex') };
}
async function recoverArchives(directory: string) {
  const archives = new Map<string, ArchiveEntry>();
  for (const kind of ['operations', 'branches'] as const) {
    const metadata = await json(directory, kind + '.json');
    if (metadata && ((metadata.schema !== 1 && !(metadata.schema === 2 && metadata.archive === 1)) || !object(metadata.rows))) throw Error('Unsupported source journal.');
    const name = kind + '.archive.sqlite', file = path.join(directory, name);
    let info;
    try { info = await lstat(file); } catch (error) { if (code(error) !== 'ENOENT') throw error; }
    if (!info) { if (metadata?.schema === 2) throw Error('A required source archive is missing.'); continue; }
    if (!info.isFile() || info.isSymbolicLink()) throw Error('Invalid source archive path.');
    // Only after exclusive private-state ownership: recover a hot rollback
    // journal before inventorying. Never open a native Codex session database.
    const db = new DatabaseSync(file, { allowExtension: false });
    try { archives.set(name, archiveDigest(db, kind)); } finally { db.close(); }
    for (const suffix of ['-journal', '-wal', '-shm']) {
      try { await lstat(file + suffix); throw Error('Unresolved private archive sidecar; preserve and inspect it before backup.'); }
      catch (error) { if (code(error) !== 'ENOENT') throw error; }
    }
  }
  return archives;
}
async function inventory(directory: string, hashFiles = true): Promise<Inventory> {
  const files: FileEntry[] = [], directories: string[] = [];
  async function visit(relative: string) {
    const folder = relative ? inside(directory, path.join(directory, relative)) : directory;
    for (const entry of await readdir(folder, { withFileTypes: true })) {
      const name = relative ? path.join(relative, entry.name) : entry.name;
      if (!relative && ['instance.lock', 'admin.json', '.backups', stateRecoveryDirectory].includes(entry.name)) continue;
      const file = inside(directory, path.join(directory, name)), info = await lstat(file);
      if (info.isSymbolicLink()) throw Error('Snapshot cannot follow a private-state symlink.');
      if (info.isDirectory()) { directories.push(name); await visit(name); }
      else if (info.isFile()) {
        if (!Number.isSafeInteger(info.size)) throw Error('Snapshot file size cannot be represented exactly.');
        files.push({ path: name, size: info.size, sha256: hashFiles ? await hash(file) : '' });
      } else throw Error('Unsupported private-state file.');
    }
  }
  await visit('');
  return { files: files.sort((a, b) => a.path.localeCompare(b.path)), directories: directories.sort() };
}
async function validateIndexes(directory: string, files: FileEntry[]) {
  // This is an offline integrity boundary, not initialization: no migration,
  // refresh credential issuance, queue reconciliation or deletion is permitted.
  for (const name of ['devices.json', 'queue-claims.json', 'mobile-queue.json']) {
    const value = await json(directory, name);
    if (value && value.schema !== 1) throw Error('Unsupported private-state index schema.');
  }
  const value = await json(directory, 'uploads.json');
  if (!value) return { completed: 0, incomplete: 0, missingAllocations: 0, deletionPlans: 0 };
  if ((value.schema !== 1 && !(value.schema === 2 && value.maintenanceVersion === 1)) || !object(value.entries) || (value.transfers !== undefined && !object(value.transfers)) || (value.garbage !== undefined && !object(value.garbage))) throw Error('Unsupported attachment index.');
  const byPath = new Map(files.map(file => [path.resolve(directory, file.path), file]));
  const uploadPath = (file: unknown) => {
    if (typeof file !== 'string' || !path.isAbsolute(file)) throw Error('Invalid attachment storage reference.');
    return inside(path.join(directory, 'uploads'), file);
  };
  let missingAllocations = 0;
  for (const row of Object.values(value.entries)) {
    if (!object(row) || !object(row.data)) throw Error('Invalid completed attachment.');
    const file = byPath.get(uploadPath(row.data.path));
    if (!file || file.size !== row.data.size || (row.digest !== undefined && row.digest !== file.sha256)) throw Error('Completed attachment bytes are missing or changed.');
  }
  for (const row of Object.values(value.transfers ?? {})) {
    if (!object(row) || !object(row.data)) throw Error('Invalid incomplete attachment.');
    const file = byPath.get(uploadPath(row.data.path));
    if (!file) missingAllocations++;
    else if (row.expectedSize !== null && (typeof row.expectedSize !== 'number' || !Number.isSafeInteger(row.expectedSize) || row.expectedSize < file.size)) throw Error('Incomplete attachment exceeds its allocation.');
  }
  for (const row of Object.values(value.garbage ?? {})) {
    if (!object(row)) throw Error('Invalid attachment deletion plan.');
    uploadPath(row.path); // A completed deletion may legitimately have no bytes.
  }
  return { completed: Object.keys(value.entries).length, incomplete: Object.keys(value.transfers ?? {}).length, missingAllocations, deletionPlans: Object.keys(value.garbage ?? {}).length };
}

/** Offline, private BFF-only snapshot. Restore at the exact original namespace. */
export async function offlineBackup(input: string, options: { capacity?: StorageCapacity } = {}) {
  const directory = path.resolve(input), id = randomUUID(), info = await lstat(directory);
  if (!info.isDirectory() || info.isSymbolicLink()) throw Error('State directory must be an existing real directory.');
  const lock = await withStateLeaseGuard(directory, () => acquire(directory, id));
  try {
    // Reject linked sidecars/parents before SQLite can try rollback recovery.
    await inventory(directory, false);
    const archives = await recoverArchives(directory), source = await inventory(directory);
    const attachments = await validateIndexes(directory, source.files);
    const backups = inside(directory, path.join(directory, '.backups'));
    await privateDirectory(backups);
    const stage = inside(backups, path.join(backups, id + '.incomplete')), target = inside(backups, path.join(backups, id));
    await privateDirectory(stage); const data = inside(stage, path.join(stage, 'data')); await privateDirectory(data);
    for (const relative of source.directories) await mkdir(inside(data, path.join(data, relative)), { recursive: true, mode: 0o700 });
    const capacity = options.capacity ?? new StorageCapacity(directory), copied: FileEntry[] = [];
    for (const item of source.files) {
      const from = inside(directory, path.join(directory, item.path)), to = inside(data, path.join(data, item.path)), archived = archives.get(item.path);
      await capacity.withWrite(item.size, async () => {
        if (archived) {
          // Node's backup API overwrites its destination. Reserve only our new
          // generated file first; never accept an operator-supplied destination.
          const reserved = await open(to, 'wx', 0o600); await reserved.close();
          const db = new DatabaseSync(from, { readOnly: true, allowExtension: false });
          try { await backup(db, to); } finally { db.close(); }
          const verify = new DatabaseSync(to, { readOnly: true, allowExtension: false });
          try { const value = archiveDigest(verify, archived.kind); if (value.count !== archived.count || value.digest !== archived.digest) throw Error('Snapshot changed an indexed receipt.'); } finally { verify.close(); }
        } else await copyFile(from, to, constants.COPYFILE_EXCL);
        await chmod(to, 0o600); await flush(to);
      });
      const file = { path: item.path, size: (await lstat(to)).size, sha256: await hash(to) };
      if (!archived && (file.sha256 !== item.sha256 || file.size !== item.size)) throw Error('Snapshot bytes differ from the source.');
      copied.push(file);
    }
    if (JSON.stringify(await inventory(directory)) !== JSON.stringify(source) || !await lock.owns()) throw Error('Source changed during snapshot; no complete snapshot was published.');
    // Flush every nested directory, including empty ones, before publishing.
    for (const relative of [...source.directories].sort((a, b) => b.length - a.length)) await flushDirectory(inside(data, path.join(data, relative)));
    const manifest = path.join(stage, 'manifest.json');
    await writeFile(manifest, JSON.stringify({ schema: 1, complete: true, sourceDirectory: directory, restoreNamespace: 'original-path-only', files: copied, directories: source.directories, archives: Object.fromEntries(archives), attachments }, null, 2), { flag: 'wx', mode: 0o600 });
    await flush(manifest); await flushDirectory(data); await flushDirectory(stage);
    // Both recursive move targets are confined to the generated private root.
    // Keep failed .incomplete attempts and all existing snapshots for inspection.
    inside(backups, stage); inside(backups, target);
    await rename(stage, target); await flushDirectory(backups);
    return { backupPath: target, files: copied.length, archives: archives.size, bytes: copied.reduce((sum, file) => sum + BigInt(file.size), 0n).toString(), attachments };
  } finally { await lock.release(); }
}
