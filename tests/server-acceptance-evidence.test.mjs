import test from 'node:test';
import assert from 'node:assert/strict';
import { requireServerHandoffEvidence } from '../scripts/server-handoff-operations.mjs';
import { mkdtemp, mkdir, readFile, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { randomUUID, createHash } from 'node:crypto';
import { requireServerCodeEvidence, writeJvmAcceptanceEvidence, writeServerAggregateEvidence } from '../scripts/server-acceptance-evidence.mjs';
import { distributionPaths } from '../scripts/distribution.mjs';

const sha = bytes => createHash('sha256').update(bytes).digest('hex');
async function fixture(t) {
  const workspace = await mkdtemp(path.join(tmpdir(), 'codex-final-evidence-'));
  t.after(async () => { assert.equal(path.dirname(workspace), tmpdir()); await rm(workspace, { recursive: true, force: true }); });
  const baseline = { schema: 1, features: [{ id: 'existing', behavior: 'Keep both accepted checks', checks: [
    { layer: 'node', suite: 'synthetic.test.mjs', test: 'accepted node' }, { layer: 'jvm', suite: 'Synthetic', test: 'acceptedJvm' }
  ] }] };
  const source = 'a'.repeat(64), runId = randomUUID(), options = { sourceDigest: async () => source, baselineLoader: async () => baseline };
  const file = name => path.join(workspace, name);
  const put = async (name, value) => { await mkdir(path.dirname(file(name)), { recursive: true }); await writeFile(file(name), typeof value === 'string' ? value : JSON.stringify(value)); };
  const patch = async (name, mutate) => { const value = JSON.parse(await readFile(file(name), 'utf8')); mutate(value); await put(name, value); };
  const reset = async () => {
    await put('contracts/server-migration.json', { routes: [{ checks: ['RequiredCase'] }], features: [] });
    await put('artifacts/features-node.json', { schema: 1, runId, records: [{ suite: 'synthetic.test.mjs', test: 'accepted node', status: 'passed' }] });
    await put(path.join(distributionPaths.unitResults, 'TEST-Synthetic.xml'), '<testsuite tests="1"><testcase classname="Synthetic" name="acceptedJvm" /></testsuite>');
    await put('artifacts/server-tests/CodexMobile.Tests_net10.0_x64.trx', '<TestRun><Results><UnitTestResult testName="Example.RequiredCase(value: 1)" outcome="Passed" /></Results><ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" notExecuted="0" /></ResultSummary></TestRun>');
    await writeServerAggregateEvidence(workspace, source, runId, options);
    await writeJvmAcceptanceEvidence(workspace, source, options);
  };
  await reset();
  return { workspace, source, runId, options, baseline, file, put, patch, reset, check: () => requireServerCodeEvidence(workspace, options) };
}

test('production handoff refuses missing aggregate evidence before admitting any transition', async () => {
  const trace = [];
  await assert.rejects(requireServerHandoffEvidence({
    inventory: async () => trace.push('inventory'), security: async () => trace.push('security'), native: async () => trace.push('native'),
    aggregate: async () => { trace.push('aggregate'); throw Error('missing_aggregate_evidence'); }
  }), /missing_aggregate_evidence/);
  assert.ok(trace.includes('aggregate'));
});

test('handoff admits every current gate once and any failed gate prevents later transition work', async () => {
  const names = ['inventory', 'aggregate', 'security', 'native'];
  for (const failure of [...names, null]) {
    const trace = [], gates = Object.fromEntries(names.map(name => [name, async () => { trace.push(name); if (name === failure) throw Error(name); }]));
    if (failure) { await assert.rejects(requireServerHandoffEvidence(gates), new RegExp(failure)); assert.deepEqual(trace, names.slice(0, names.indexOf(failure) + 1)); }
    else { await requireServerHandoffEvidence(gates); assert.deepEqual(trace, names); }
  }
});

test('complete code evidence binds actual accepted Node JVM and named CSharp results to frozen source', async t => {
  const f = await fixture(t), result = await f.check();
  assert.equal(result.passed, true); assert.equal(result.csharpResults, 1); assert.equal(result.featureSourceSha256, f.source);
});

test('code evidence refuses missing failed stale or incomplete aggregate and JVM completion receipts', async t => {
  const f = await fixture(t);
  for (const receipt of ['artifacts/server-aggregate.json', 'artifacts/features-jvm.json']) {
    await f.reset(); await rm(f.file(receipt)); await assert.rejects(f.check());
    for (const [key, value] of [['schema', 2], ['passed', false], ['featureSourceSha256', 'b'.repeat(64)], ['baselineSha256', 'c'.repeat(64)]]) {
      await f.reset(); await f.patch(receipt, report => { report[key] = value; }); await assert.rejects(f.check(), /code evidence/);
    }
  }
  for (const [receipt, key] of [['artifacts/server-aggregate.json', 'specsPassed'], ['artifacts/server-aggregate.json', 'fixtureBridgePassed'], ['artifacts/features-jvm.json', 'lintPassed']]) {
    await f.reset(); await f.patch(receipt, report => { report[key] = false; }); await assert.rejects(f.check(), /Incomplete aggregate or lint/);
  }
});

test('code evidence refuses changed missing failed skipped or unexecuted accepted Node and JVM checks', async t => {
  const f = await fixture(t);
  await rm(f.file('artifacts/features-node.json')); await assert.rejects(f.check());
  for (const status of ['failed-or-skipped', 'todo']) {
    await f.reset(); await f.patch('artifacts/features-node.json', report => { report.records[0].status = status; });
    await assert.rejects(f.check(), /Changed Node/);
    const bytes = await readFile(f.file('artifacts/features-node.json'));
    await f.patch('artifacts/server-aggregate.json', report => { report.nodeSha256 = sha(bytes); });
    await assert.rejects(f.check(), /Incomplete node/);
  }
  await f.reset(); await f.patch('artifacts/features-node.json', report => { report.records[0].test = 'unrelated green check'; });
  const node = await readFile(f.file('artifacts/features-node.json'));
  await f.patch('artifacts/server-aggregate.json', report => { report.nodeSha256 = sha(node); });
  await assert.rejects(f.check(), /did not run/);
  await f.reset(); await rm(f.file(path.join(distributionPaths.unitResults, 'TEST-Synthetic.xml'))); await assert.rejects(f.check(), /Changed JVM/);
  await f.reset(); await f.put(path.join(distributionPaths.unitResults, 'TEST-Synthetic.xml'), '<testsuite tests="1" skipped="1"><testcase classname="Synthetic" name="acceptedJvm"><skipped /></testcase></testsuite>');
  await assert.rejects(f.check(), /Changed JVM/);
  await assert.rejects(writeJvmAcceptanceEvidence(f.workspace, f.source, f.options), /Incomplete jvm/);
});

test('code evidence refuses missing changed failed incomplete and unbound CSharp runtime results', async t => {
  const f = await fixture(t), trx = 'artifacts/server-tests/CodexMobile.Tests_net10.0_x64.trx';
  await rm(f.file(trx)); await assert.rejects(f.check());
  for (const mutate of [
    xml => xml.replace('outcome="Passed"', 'outcome="Failed"'),
    xml => xml.replace('total="1"', 'total="2"'),
    xml => xml.replace('RequiredCase', 'UnrelatedCase'),
    xml => xml.replace('failed="0"', 'failed="1"'),
    xml => xml.replace('</TestRun>', ''),
    xml => xml.replace('<Results>', '<OtherResults>')
  ]) {
    await f.reset(); await f.put(trx, mutate(await readFile(f.file(trx), 'utf8')));
    await assert.rejects(f.check(), /Changed C#/);
    const bytes = await readFile(f.file(trx));
    await f.patch('artifacts/server-aggregate.json', report => { report.csharpTrxSha256 = sha(bytes); });
    await assert.rejects(f.check(), /C#/);
  }
  await f.reset(); await f.patch('contracts/server-migration.json', manifest => { manifest.routes[0].checks.push('NotExecuted'); });
  await assert.rejects(f.check(), /Missing C# execution: NotExecuted/);
});

test('code evidence producers refuse changed source baseline or Node run identity before issuing a new receipt', async t => {
  const f = await fixture(t);
  await assert.rejects(writeServerAggregateEvidence(f.workspace, 'b'.repeat(64), f.runId, f.options), /Source changed/);
  await assert.rejects(writeJvmAcceptanceEvidence(f.workspace, 'b'.repeat(64), f.options), /Source changed/);
  await assert.rejects(writeServerAggregateEvidence(f.workspace, f.source, randomUUID(), f.options), /Stale Node/);
  await f.patch('artifacts/server-aggregate.json', report => { report.runId = randomUUID(); }); await assert.rejects(f.check(), /Changed Node/);
  await f.reset();
  const other = structuredClone(f.baseline); other.features[0].checks.push({ layer: 'node', suite: 'new.test.mjs', test: 'newly accepted' });
  await assert.rejects(requireServerCodeEvidence(f.workspace, { ...f.options, baselineLoader: async () => other }), /code evidence/);
});
