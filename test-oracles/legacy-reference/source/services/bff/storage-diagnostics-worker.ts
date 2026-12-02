import { parentPort, workerData } from 'node:worker_threads';
import { lstat, readFile } from 'node:fs/promises';
import { DatabaseSync } from 'node:sqlite';
import path from 'node:path';
import type { StorageIndexReport, StorageIndexes } from './storage-diagnostics.js';

const { directory } = workerData as { directory: string };
const maximum = BigInt(Number.MAX_SAFE_INTEGER);
const wire = (value: bigint) => Number(value > maximum ? maximum : value);
const record = (value: unknown): value is Record<string, any> => Boolean(value && typeof value === 'object' && !Array.isArray(value));
const count = (values: unknown) => { if (!record(values)) throw Error('Invalid private index.'); return Object.values(values); };
const nonnegative = (value: unknown): value is number => typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
const unknown = (): StorageIndexReport => ({ available: false, metadataBytes: null, counts: null, archive: null, reason: 'unreadable_metadata' });
async function json(name: string) {
  const file = path.join(directory, name);
  let stat;
  try { stat = await lstat(file); } catch (error) { if ((error as NodeJS.ErrnoException).code === 'ENOENT') return null; throw error; }
  // A diagnostic memory budget does not limit storage, uploads or history.
  if (!stat.isFile() || stat.isSymbolicLink() || stat.size > 32 * 1024 * 1024) throw Error('Private metadata cannot be inspected within the diagnostic budget.');
  const data = JSON.parse(await readFile(file, 'utf8'));
  if (!record(data)) throw Error('Invalid private metadata.');
  return { data, bytes: stat.size };
}
async function journal(kind: 'operations' | 'branches'): Promise<StorageIndexReport> {
  try {
    const loaded = await json(kind + '.json'), data = loaded?.data;
    if (data && data.schema !== 1 && !(data.schema === 2 && data.archive === 1)) throw Error('Unsupported private journal.');
    const rows = data ? count(data.rows) : [];
    if (rows.some(row => !record(row) || !record(row.result) || !['accepted', 'uncertain'].includes(row.result.status))) throw Error('Invalid journal rows.');
    const result: StorageIndexReport = { available: true, metadataBytes: loaded?.bytes ?? 0, counts: { hotRecords: rows.length, hotUnknownRecords: rows.filter(row => !row.failure && row.result.status === 'uncertain').length }, archive: null };
    const file = path.join(directory, kind + '.archive.sqlite'), referenced = data?.schema === 2;
    let stat;
    try { stat = await lstat(file, { bigint: true }); } catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    if (!stat && !referenced) return result;
    result.archive = { available: false, referenced, records: null, bytes: stat?.isFile() ? wire(stat.size) : null };
    let db: DatabaseSync | undefined;
    try {
      if (!stat?.isFile() || stat.isSymbolicLink()) throw Error('Missing archive.');
      db = new DatabaseSync(file, { readOnly: true, allowExtension: false });
      db.exec('PRAGMA busy_timeout=1000; PRAGMA query_only=ON; PRAGMA trusted_schema=OFF');
      if (db.prepare('PRAGMA user_version').get()?.user_version !== 1 || db.prepare('PRAGMA journal_mode').get()?.journal_mode !== 'delete') throw Error('Unsupported archive.');
      const identity = db.prepare('SELECT kind FROM metadata').all();
      if (identity.length !== 1 || identity[0]!.kind !== kind) throw Error('Wrong archive kind.');
      const records = db.prepare('SELECT count(*) AS count FROM receipts').get()?.count;
      if (!nonnegative(records)) throw Error('Invalid archive count.');
      result.archive.available = true; result.archive.records = records;
    } catch { result.available = false; result.reason = 'archive_unavailable'; }
    finally { db?.close(); }
    return result;
  } catch { return unknown(); }
}
async function uploads(): Promise<StorageIndexReport> {
  try {
    const loaded = await json('uploads.json'), data = loaded?.data;
    if (data && data.schema !== 1 && !(data.schema === 2 && data.maintenanceVersion === 1)) throw Error('Unsupported upload metadata.');
    const entries = data ? count(data.entries) : [], transfers = data ? count(data.transfers ?? {}) : [], garbage = data ? count(data.garbage ?? {}) : [];
    if (entries.some(row => !record(row) || !record(row.data) || !nonnegative(row.data.size) || row.pins != null && !Array.isArray(row.pins)) || transfers.some(row => !record(row) || row.expectedSize != null && !nonnegative(row.expectedSize))) throw Error('Invalid upload metadata.');
    const verified = entries.reduce((sum, row) => sum + BigInt(row.data.size), 0n);
    const declared = transfers.reduce((sum, row) => sum + BigInt(row.expectedSize ?? 0), 0n);
    return { available: true, metadataBytes: loaded?.bytes ?? 0, archive: null, precisionClamped: verified > maximum || declared > maximum, counts: {
      completedFiles: entries.length, incompleteTransfers: transfers.length, deletionPlans: garbage.length,
      retainedFiles: entries.filter(row => row.retained).length, pinnedFiles: entries.filter(row => row.pins?.length).length,
      verifiedBytes: wire(verified), declaredPendingBytes: wire(declared), unknownTransferSizes: transfers.filter(row => row.expectedSize == null).length,
    } };
  } catch { return unknown(); }
}
async function claims(): Promise<StorageIndexReport> {
  try {
    const loaded = await json('queue-claims.json'), data = loaded?.data;
    if (data && (data.schema !== 1 || !Array.isArray(data.receipts))) throw Error('Unsupported claims.');
    const rows = data ? count(data.rows) : [];
    if (rows.some(row => !record(row) || !['reserved', 'claimed', 'recoverable', 'uncertain'].includes(row.stage))) throw Error('Invalid claims.');
    return { available: true, metadataBytes: loaded?.bytes ?? 0, archive: null, counts: { originals: rows.length, uncertain: rows.filter(row => row.stage === 'uncertain').length, receipts: data?.receipts.length ?? 0 } };
  } catch { return unknown(); }
}
const [operations, branches, files, queueClaims] = await Promise.all([journal('operations'), journal('branches'), uploads(), claims()]);
const report: StorageIndexes = { observedAt: Date.now(), journals: { operations, branches }, uploads: files, queueClaims };
parentPort!.postMessage(report);
