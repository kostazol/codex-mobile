import { DatabaseSync } from 'node:sqlite';
import { readFile, mkdir, open, writeFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import path from 'node:path';
import { assertReleasePath } from './release-paths.mjs';
import { digest } from './bootstrap.mjs';

// Operator-only migration tooling. Never imported by the shipped C# runtime.
export const relayColumns = Object.freeze({
  bindings: ['id', 'host', 'token', 'updated'],
  challenges: ['id', 'host', 'token', 'proof', 'expires'],
  requests: ['id', 'expires'],
  deliveries: ['id', 'digest', 'state', 'expires'],
  limits: ['id', 'count', 'expires'],
});
const integerColumns = new Set(['updated', 'expires', 'count']);
const schemaFile = new URL('../services/push-relay/migrations/0001.sql', import.meta.url);
const schemaQuery = "SELECT type,name,tbl_name,sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*' ORDER BY type,name";
const hash = value => createHash('sha256').update(JSON.stringify(value)).digest('hex');
const fail = () => { throw Error('Relay transfer input or schema is invalid.'); };
const canonical = sql => sql.trim().replace(/;$/, '').replace(/\s+/g, ' ');

/** A DB-level fence also stops old scheduled writers and late receipt updates. */
export function relayFreezePlan(id = randomUUID()) {
  if (typeof id !== 'string' || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(id)) fail();
  const triggers = Object.keys(relayColumns).flatMap(table => ['INSERT', 'UPDATE', 'DELETE'].map(operation => {
    const name = `codex_mobile_freeze_${id.replaceAll('-', '')}_${table}_${operation.toLowerCase()}`;
    return { name, table, sql: `CREATE TRIGGER ${name} BEFORE ${operation} ON ${table} BEGIN SELECT RAISE(ABORT,'relay_migration_frozen'); END` };
  }));
  return { schema: 1, id, triggers, installSql: triggers.map(row => row.sql + ';').join('\n'),
    removeSql: triggers.map(row => `DROP TRIGGER ${row.name};`).join('\n') };
}

export function relayCaptureSql() {
  // Cast INTEGER to TEXT inside SQLite, before the JSON/API number codec can
  // round values above 2^53. Inserts bind checked Int64 values as BigInt.
  return [schemaQuery, ...Object.entries(relayColumns).map(([table, columns]) =>
    `SELECT json_group_array(json_array(${columns.map(name => integerColumns.has(name) ? `CAST(${name} AS TEXT)` : name).join(',')})) AS rows FROM (SELECT ${columns.join(',')} FROM ${table} ORDER BY id)`)].join(';\n') + ';';
}

export function relayCaptureFromResults(results) {
  if (typeof results === 'string') { try { results = JSON.parse(results); } catch { fail(); } }
  if (!Array.isArray(results) || results.length !== 6 || results.some(row => row?.success !== true || !Array.isArray(row.results))) fail();
  const rows = {};
  for (const [index, table] of Object.keys(relayColumns).entries()) {
    const value = results[index + 1].results;
    if (value.length !== 1 || typeof value[0]?.rows !== 'string') fail();
    try { rows[table] = JSON.parse(value[0].rows); } catch { fail(); }
  }
  return { schema: 1, objects: results[0].results, rows };
}

export async function validateRelayCapture(capture, fenceId = null) {
  if (capture?.schema !== 1 || !Array.isArray(capture.objects) || !capture.rows || Array.isArray(capture.rows)
      || Object.keys(capture.rows).sort().join() !== Object.keys(relayColumns).sort().join()) fail();
  const schemaSql = await readFile(schemaFile, 'utf8');
  const reference = new DatabaseSync(':memory:'); let expected;
  try {
    reference.exec(schemaSql);
    expected = reference.prepare(schemaQuery).all();
  } finally { reference.close(); }
  const fence = fenceId === null ? null : relayFreezePlan(fenceId);
  if (fence) expected.push(...fence.triggers.map(row => ({ type: 'trigger', name: row.name, tbl_name: row.table, sql: row.sql })));
  const objects = new Map(expected.map(row => [row.name, row])); const found = new Set();
  for (const object of capture.objects) {
    // D1's provider metadata stays in D1. It is never executed or installed in
    // the portable database. Every application object must match exactly.
    if (object?.type === 'table' && ['_cf_KV', '_cf_METADATA', 'd1_migrations'].includes(object.name) && object.tbl_name === object.name) continue;
    const original = objects.get(object?.name);
    if (!original || found.has(object.name) || object.type !== original.type || object.tbl_name !== original.tbl_name
        || typeof object.sql !== 'string' || canonical(object.sql) !== canonical(original.sql)) fail();
    found.add(object.name);
  }
  if (found.size !== expected.length) fail();
  const rows = {}, counts = {};
  for (const [table, columns] of Object.entries(relayColumns)) {
    const identities = new Set(); const source = capture.rows[table];
    if (!Array.isArray(source)) fail();
    rows[table] = source.map(row => {
      if (!Array.isArray(row) || row.length !== columns.length || typeof row[0] !== 'string' || identities.has(row[0])) fail();
      identities.add(row[0]);
      return row.map((value, index) => {
        if (typeof value !== 'string') fail();
        if (!integerColumns.has(columns[index])) return value;
        if (!/^-?(?:0|[1-9]\d*)$/.test(value)) fail();
        const number = BigInt(value);
        if (number.toString() !== value || number < -(1n << 63n) || number > (1n << 63n) - 1n) fail();
        return number;
      });
    });
    counts[table] = source.length;
  }
  const ordered = Object.fromEntries(Object.keys(relayColumns).map(table => [table, capture.rows[table]]));
  return { schemaSql, rows, counts, recordsSha256: hash(ordered), sourceWriteFenced: fence !== null, fenceId };
}

/** New private directory only; no existing DB, SQL from the source, or cloud writes. */
export async function prepareRelayState(directory, capture, { fenceId = null } = {}) {
  const verified = await validateRelayCapture(capture, fenceId);
  await assertReleasePath(directory);
  await mkdir(directory, { mode: 0o700 }); // No recursive overwrite or live-state target.
  const file = path.join(directory, 'push-relay.sqlite');
  const owned = await open(file, 'wx', 0o600); await owned.close();
  const database = new DatabaseSync(file);
  try {
    database.exec('PRAGMA synchronous=FULL; PRAGMA trusted_schema=OFF; ' + verified.schemaSql);
    database.exec('BEGIN IMMEDIATE');
    try {
      for (const [table, columns] of Object.entries(relayColumns)) {
        const insert = database.prepare(`INSERT INTO ${table}(${columns.join(',')}) VALUES (${columns.map(() => '?').join(',')})`);
        for (const row of verified.rows[table]) insert.run(...row);
      }
      const readback = relayCaptureFromResults(relayCaptureSql().split(';\n').map(sql => ({ success: true, results: database.prepare(sql).all() })));
      if (hash(readback.rows) !== verified.recordsSha256) fail();
      database.exec('COMMIT');
    } catch (error) { database.exec('ROLLBACK'); throw error; }
    if (database.prepare('PRAGMA integrity_check').get().integrity_check !== 'ok') fail();
  } finally { database.close(); }
  const durable = await open(file, 'r+'); try { await durable.sync(); } finally { await durable.close(); }
  const manifest = { schema: 1, recordsSha256: verified.recordsSha256, databaseSha256: await digest(file), counts: verified.counts,
    sourceWriteFenced: verified.sourceWriteFenced, fenceId, productionActivated: false };
  await writeFile(path.join(directory, 'transfer.json'), JSON.stringify(manifest, null, 2) + '\n', { flag: 'wx', mode: 0o600 });
  return manifest;
}
