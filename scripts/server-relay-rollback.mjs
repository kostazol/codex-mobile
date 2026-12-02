import { DatabaseSync } from 'node:sqlite';
import { readFile, readdir, mkdir, writeFile, stat } from 'node:fs/promises';
import path from 'node:path';
import { createHash, randomUUID } from 'node:crypto';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';
import { relayColumns, relayFreezePlan, relayCaptureSql, relayCaptureFromResults, validateRelayCapture } from './server-relay-state.mjs';

// Private operator tooling, never a dependency of the shipped C# runtime.
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const uuid = value => typeof value === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(value);
const hex = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
const integers = new Set(['updated', 'expires', 'count']);
const refuse = () => { throw Error('Relay rollback input or verification is invalid. Keep both writers stopped and preserve the private records.'); };
const json = bytes => { try { return JSON.parse(bytes); } catch { refuse(); } };
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const provider = capture => {
  const value = capture?.provider;
  if (value?.kind !== 'cloudflare-d1' || !uuid(value.databaseId)
      || typeof value.databaseName !== 'string' || !/^[a-zA-Z0-9_-]{1,64}$/.test(value.databaseName)) refuse();
  return { kind: value.kind, databaseId: value.databaseId, databaseName: value.databaseName };
};
const projection = columns => columns.map((name, i) => integers.has(name)
  ? `CAST(json_extract(value,'$[${i}]') AS INTEGER)` : `json_extract(value,'$[${i}]')`).join(',');
const check = (condition, params) => ({ sql: `SELECT CASE WHEN ${condition} THEN 1 ELSE json('relay_rollback_refused') END`, params });

/** Read an immutable C# offline backup, including one copied from the Linux VM. */
export async function captureRelaySnapshot(directory) {
  try {
    await assertReleaseTree(directory);
    if (!uuid(path.basename(directory)) || !same((await readdir(directory)).sort(), ['data', 'manifest.json'])
        || !same(await readdir(path.join(directory, 'data')), ['push-relay.sqlite'])) refuse();
    const bytes = await readFile(path.join(directory, 'manifest.json'));
    if (bytes.length > 65536) refuse();
    const manifest = json(bytes), entry = manifest.files?.[0];
    if (manifest.schema !== 1 || manifest.complete !== true || manifest.restoreNamespace !== 'original-path-only'
        || typeof manifest.sourceDirectory !== 'string' || !manifest.sourceDirectory.length
        || !(path.posix.isAbsolute(manifest.sourceDirectory) || path.win32.isAbsolute(manifest.sourceDirectory))
        || manifest.files?.length !== 1 || entry?.path !== 'push-relay.sqlite'
        || !Number.isSafeInteger(entry.size) || entry.size < 512 || !hex(entry.sha256)
        || !Array.isArray(manifest.directories) || manifest.directories.length
        || !manifest.archives || Object.keys(manifest.archives).length) refuse();
    const file = path.join(directory, 'data/push-relay.sqlite');
    const databaseBytes = await readFile(file);
    // Even a read-only SQLite connection can create WAL/SHM in a writable
    // directory. Reject its header before SQLite sees this immutable backup.
    if ((await stat(file)).size !== entry.size || sha(databaseBytes) !== entry.sha256
        || !databaseBytes.subarray(0, 16).equals(Buffer.from('SQLite format 3\0'))
        || databaseBytes[18] !== 1 || databaseBytes[19] !== 1) refuse();
    const db = new DatabaseSync(file, { readOnly: true }); let capture;
    try {
      db.exec('PRAGMA trusted_schema=OFF; PRAGMA busy_timeout=1000');
      if (db.prepare('PRAGMA journal_mode').get().journal_mode !== 'delete'
          || db.prepare('PRAGMA integrity_check').get().integrity_check !== 'ok') refuse();
      capture = relayCaptureFromResults(relayCaptureSql().split(';\n').map(sql => ({ success: true, results: db.prepare(sql).all() })));
    } finally { db.close(); }
    const verified = await validateRelayCapture(capture);
    if (sha(await readFile(file)) !== entry.sha256 || !bytes.equals(await readFile(path.join(directory, 'manifest.json')))) refuse();
    return { capture, counts: verified.counts, recordsSha256: verified.recordsSha256,
      snapshot: { id: path.basename(directory), directory, sourceDirectory: manifest.sourceDirectory,
        manifestSha256: sha(bytes), databaseSha256: entry.sha256 } };
  } catch { refuse(); }
}

// Keep aggregate JSON parameters small; a single large valid row uses ordinary
// bound scalar fields instead. Values never become SQL text or numeric JSON.
function chunks(rows) {
  const result = []; let group = [], bytes = 2;
  for (const row of rows) {
    const size = Buffer.byteLength(JSON.stringify(row), 'utf8') + 1;
    if (bytes + size > 262144 && group.length) { result.push({ rows: group }); group = []; bytes = 2; }
    if (size > 262144) result.push({ scalar: row });
    else { group.push(row); bytes += size; }
  }
  if (group.length) result.push({ rows: group });
  return result;
}

/** Fixed schema/data guards precede any mutation; final owned fences stay installed. */
export async function relayRollbackRequest(current, destination, fenceId) {
  const target = await validateRelayCapture(current);
  const previous = await validateRelayCapture(destination, fenceId);
  if (!previous.sourceWriteFenced) refuse();
  const fence = relayFreezePlan(fenceId), schema = "SELECT type,name,tbl_name,sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
  const objects = destination.objects.map(row => [row.type, row.name, row.tbl_name, row.sql]);
  const batch = [check(`(SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*')=CAST(? AS INTEGER)
    AND NOT EXISTS (${schema} EXCEPT SELECT ${[0, 1, 2, 3].map(i => `json_extract(value,'$[${i}]')`).join(',')} FROM json_each(?))`,
    [String(objects.length), JSON.stringify(objects)])];
  for (const [table, columns] of Object.entries(relayColumns)) {
    batch.push(check(`(SELECT COUNT(*) FROM ${table})=CAST(? AS INTEGER)`, [String(previous.counts[table])]));
    for (const part of chunks(destination.rows[table])) {
      if (part.scalar) batch.push(check(`EXISTS (SELECT 1 FROM ${table} WHERE ${columns.map(name => `${name}=${integers.has(name) ? 'CAST(? AS INTEGER)' : '?'}`).join(' AND ')})`, part.scalar));
      else batch.push(check(`NOT EXISTS (SELECT ${projection(columns)} FROM json_each(?) EXCEPT SELECT ${columns.join(',')} FROM ${table})`, [JSON.stringify(part.rows)]));
    }
  }
  batch.push(...fence.triggers.map(row => ({ sql: 'DROP TRIGGER ' + row.name, params: [] })));
  for (const [table, columns] of Object.entries(relayColumns)) {
    batch.push({ sql: 'DELETE FROM ' + table, params: [] });
    for (const part of chunks(current.rows[table])) batch.push(part.scalar
      ? { sql: `INSERT INTO ${table}(${columns.join(',')}) VALUES (${columns.map(name => integers.has(name) ? 'CAST(? AS INTEGER)' : '?').join(',')})`, params: part.scalar }
      : { sql: `INSERT INTO ${table}(${columns.join(',')}) SELECT ${projection(columns)} FROM json_each(?)`, params: [JSON.stringify(part.rows)] });
  }
  batch.push(...fence.triggers.map(row => ({ sql: row.sql, params: [] })));
  return { request: { batch }, target, previous };
}

/** Creates only a new private plan; does not contact D1, unfreeze, send or activate. */
export async function prepareRelayRollback(directory, snapshotDirectory, destination) {
  const destinationProvider = provider(destination);
  const source = await captureRelaySnapshot(snapshotDirectory);
  const { request, target, previous } = await relayRollbackRequest(source.capture, destination, destination.fenceId);
  await assertReleasePath(directory, [snapshotDirectory]);
  // A local snapshot's source root is also protected. A copied Linux provenance
  // path is metadata, never resolved/opened as a Windows path (or vice versa).
  if (path.basename(path.dirname(snapshotDirectory)) === '.backups') await assertReleasePath(directory, [path.dirname(path.dirname(snapshotDirectory))]);
  await mkdir(directory, { mode: 0o700 });
  const requestBytes = JSON.stringify(request) + '\n', destinationBytes = JSON.stringify(destination) + '\n';
  await writeFile(path.join(directory, 'request.json'), requestBytes, { flag: 'wx', mode: 0o600 });
  await writeFile(path.join(directory, 'destination.json'), destinationBytes, { flag: 'wx', mode: 0o600 });
  const manifest = { schema: 1, id: randomUUID(), direction: 'sqlite-to-d1', sourceSnapshot: source.snapshot,
    targetRecordsSha256: target.recordsSha256, targetCounts: target.counts,
    destinationRecordsSha256: previous.recordsSha256, destinationProvider, fenceId: previous.fenceId,
    requestSha256: sha(requestBytes), destinationSha256: sha(destinationBytes),
    retainsWriteFence: true, requiresBothWritersStopped: true, cloudWrites: 0, productionActivated: false };
  await writeFile(path.join(directory, 'rollback.json'), JSON.stringify(manifest, null, 2) + '\n', { flag: 'wx', mode: 0o600 });
  return manifest;
}

/** Verify the exact prepared request/snapshot and a fresh still-fenced D1 readback. */
export async function verifyRelayRollback(directory, readback) {
  try {
    await assertReleaseTree(directory);
    if (!same((await readdir(directory)).sort(), ['destination.json', 'request.json', 'rollback.json'])) refuse();
    const manifest = json(await readFile(path.join(directory, 'rollback.json')));
    if (manifest.schema !== 1 || !uuid(manifest.id) || manifest.direction !== 'sqlite-to-d1'
        || manifest.retainsWriteFence !== true || manifest.requiresBothWritersStopped !== true
        || manifest.cloudWrites !== 0 || manifest.productionActivated !== false) refuse();
    const request = await readFile(path.join(directory, 'request.json')), destination = await readFile(path.join(directory, 'destination.json'));
    if (sha(request) !== manifest.requestSha256 || sha(destination) !== manifest.destinationSha256) refuse();
    const source = await captureRelaySnapshot(manifest.sourceSnapshot.directory);
    if (!same(source.snapshot, manifest.sourceSnapshot)) refuse();
    const regenerated = await relayRollbackRequest(source.capture, json(destination), manifest.fenceId);
    if (!same(provider(json(destination)), manifest.destinationProvider) || !same(provider(readback), manifest.destinationProvider)) refuse();
    if (!same(json(request), regenerated.request) || manifest.targetRecordsSha256 !== regenerated.target.recordsSha256
        || !same(manifest.targetCounts, regenerated.target.counts)
        || manifest.destinationRecordsSha256 !== regenerated.previous.recordsSha256) refuse();
    const actual = await validateRelayCapture(readback, manifest.fenceId);
    if (!actual.sourceWriteFenced || actual.recordsSha256 !== manifest.targetRecordsSha256 || !same(actual.counts, manifest.targetCounts)) refuse();
    return { schema: 1, id: manifest.id, verified: true, recordsSha256: actual.recordsSha256,
      counts: actual.counts, destinationWriteFenced: true, productionActivated: false };
  } catch { refuse(); }
}
