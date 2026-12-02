import test from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { relayColumns, relayFreezePlan, relayCaptureSql, relayCaptureFromResults, validateRelayCapture, prepareRelayState } from '../scripts/server-relay-state.mjs';

async function source() {
  const db = new DatabaseSync(':memory:'); db.exec(await readFile(new URL('../services/push-relay/migrations/0001.sql', import.meta.url), 'utf8'));
  db.exec("INSERT INTO bindings VALUES ('binding','host','synthetic-token',1800000000000); INSERT INTO challenges VALUES ('challenge','host','synthetic-next-token','proof',1800000060000); INSERT INTO requests VALUES ('request',1800000060000); INSERT INTO deliveries VALUES ('accepted','digest-a','accepted',1800000060000),('unknown','digest-u','uncertain',1800000060000),('future','digest-f','future-outcome',1800000060000); INSERT INTO limits VALUES ('limit',9007199254740993,9223372036854775807)");
  return db;
}
function capture(db) { return relayCaptureFromResults(relayCaptureSql().split(';\n').map(sql => ({ success: true, results: db.prepare(sql).all() }))); }

test('relay transfer fences every legacy table mutation and rejects partial or changed write fences', async () => {
  const db = await source();
  try {
    const plan = relayFreezePlan(); assert.equal(plan.triggers.length, 15);
    db.exec(plan.installSql);
    const saved = capture(db); assert.equal((await validateRelayCapture(saved, plan.id)).sourceWriteFenced, true);
    for (const [table, columns] of Object.entries(relayColumns)) {
      const row = saved.rows[table][0]; const values = row.map((value, index) => ['updated', 'expires', 'count'].includes(columns[index]) ? BigInt(value) : index === 0 ? 'another' : value);
      assert.throws(() => db.prepare(`INSERT INTO ${table} VALUES (${columns.map(() => '?').join(',')})`).run(...values), /relay_migration_frozen/);
      assert.throws(() => db.prepare(`UPDATE ${table} SET id=id`).run(), /relay_migration_frozen/);
      assert.throws(() => db.prepare(`DELETE FROM ${table}`).run(), /relay_migration_frozen/);
    }
    assert.deepEqual(capture(db).rows, saved.rows);
    await assert.rejects(validateRelayCapture(saved), /invalid/);
    const partial = structuredClone(saved); partial.objects.pop(); await assert.rejects(validateRelayCapture(partial, plan.id), /invalid/);
    const altered = structuredClone(saved); altered.objects.find(row => row.type === 'trigger').sql = 'CREATE TRIGGER unrelated'; await assert.rejects(validateRelayCapture(altered, plan.id), /invalid/);
    db.exec(plan.removeSql); await validateRelayCapture(capture(db));
    assert.throws(() => relayFreezePlan('untrusted; DROP TABLE bindings'), /invalid/);
  } finally { db.close(); }
});

test('relay transfer preserves exact rows Int64 and all delivery outcomes in a new private SQLite without copying freeze SQL', async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'relay-transfer-')); const db = await source();
  try {
    db.exec('CREATE TABLE _cf_METADATA (key INTEGER PRIMARY KEY, value BLOB)');
    const plan = relayFreezePlan(); db.exec(plan.installSql); const original = capture(db);
    const directory = path.join(home, 'copy'); const receipt = await prepareRelayState(directory, original, { fenceId: plan.id });
    assert.equal(receipt.sourceWriteFenced, true); assert.equal(receipt.productionActivated, false);
    assert.equal(receipt.counts.deliveries, 3);
    assert.doesNotMatch(JSON.stringify(receipt), /synthetic-token|synthetic-next-token|future-outcome/);
    const copy = new DatabaseSync(path.join(directory, 'push-relay.sqlite'));
    try {
      assert.deepEqual(capture(copy).rows, original.rows);
      assert.equal(copy.prepare("SELECT COUNT(*) AS n FROM sqlite_schema WHERE type='trigger'").get().n, 0);
      assert.equal(copy.prepare('UPDATE limits SET count=count+1').run().changes, 1);
      const count = copy.prepare('SELECT count FROM limits'); count.setReadBigInts(true); assert.equal(count.get().count, 9007199254740994n);
    } finally { copy.close(); }
    assert.deepEqual(capture(db).rows, original.rows);
  } finally { db.close(); await rm(home, { recursive: true, force: true }); }
});

test('relay transfer rejects malformed schema rows duplicates and lossy integer input before publishing state', async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'relay-transfer-invalid-')); const db = await source();
  try {
    const original = capture(db);
    for (const change of [x => x.objects.push({ type: 'table', name: 'foreign', tbl_name: 'foreign', sql: 'CREATE TABLE foreign(secret TEXT)' }),
      x => x.rows.bindings.push(x.rows.bindings[0]), x => x.rows.limits[0][1] = 9007199254740992,
      x => x.rows.limits[0][1] = '9223372036854775808', x => x.rows.requests = null,
      x => x.rows.bindings[0].push('foreign-column'), x => x.rows.bindings[0][2] = null]) {
      const bad = structuredClone(original); change(bad);
      const directory = path.join(home, 'refused'); await assert.rejects(prepareRelayState(directory, bad), /invalid/);
      await assert.rejects(readFile(path.join(directory, 'transfer.json')), { code: 'ENOENT' });
    }
    assert.throws(() => relayCaptureFromResults([{ success: false, results: [] }]), /invalid/);
    assert.throws(() => relayCaptureFromResults('SYNTHETIC_PRIVATE_RELAY_TOKEN'), error => error.message.includes('invalid') && !error.message.includes('SYNTHETIC_PRIVATE_RELAY_TOKEN'));
    for (const [create, remove] of [
      ['CREATE TABLE sqliteXforeign(secret TEXT)', 'DROP TABLE sqliteXforeign'],
      ['CREATE VIEW sqliteXview AS SELECT token FROM bindings', 'DROP VIEW sqliteXview'],
      ['CREATE INDEX sqliteXindex ON bindings(token)', 'DROP INDEX sqliteXindex'],
      ['CREATE TABLE _cf_application(secret TEXT)', 'DROP TABLE _cf_application'],
    ]) {
      db.exec(create); await assert.rejects(validateRelayCapture(capture(db)), /invalid/); db.exec(remove);
    }
  } finally { db.close(); await rm(home, { recursive: true, force: true }); }
});

test('relay transfer keeps unfenced copies explicitly nonfinal and never overwrites an existing target', async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'relay-transfer-existing-')); const db = await source();
  try {
    const directory = path.join(home, 'copy'), original = capture(db);
    original.rows.requests = [];
    original.rows = Object.fromEntries(Object.entries(original.rows).reverse());
    const receipt = await prepareRelayState(directory, original); assert.equal(receipt.sourceWriteFenced, false);
    assert.equal(receipt.counts.requests, 0);
    const before = await readFile(path.join(directory, 'push-relay.sqlite'));
    await assert.rejects(prepareRelayState(directory, original), { code: 'EEXIST' });
    assert.deepEqual(await readFile(path.join(directory, 'push-relay.sqlite')), before);
    const unsafe = structuredClone(original); unsafe.objects.find(row => row.type === 'table').sql = 'ATTACH DATABASE untrusted';
    await assert.rejects(validateRelayCapture(unsafe), /invalid/); assert.equal(capture(db).rows.requests.length, 1);
  } finally { db.close(); await rm(home, { recursive: true, force: true }); }
});
