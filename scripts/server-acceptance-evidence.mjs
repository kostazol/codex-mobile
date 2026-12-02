import { readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { featureSourceDigest, featureDigest, loadFeatureBaseline, requireFeatureEvidence, readJvmEvidence } from './feature-inventory.mjs';
import { distributionPaths } from './distribution.mjs';

const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const json = async file => JSON.parse(await readFile(file, 'utf8'));
const ensure = (value, message) => { if (!value) throw Error(message); };
const aggregateFile = 'artifacts/server-aggregate.json';
const trxFile = 'artifacts/server-tests/CodexMobile.Tests_net10.0_x64.trx';
const defaults = { sourceDigest: featureSourceDigest, baselineLoader: loadFeatureBaseline };
async function inputs(workspace, options) {
  const { sourceDigest, baselineLoader } = { ...defaults, ...options };
  return { source: await sourceDigest(workspace), baseline: await baselineLoader(workspace) };
}
function checkRecords(baseline, layer, records) {
  ensure(Array.isArray(records) && records.length && records.every(row => row.status === 'passed'), `Incomplete ${layer} execution evidence`);
  requireFeatureEvidence(baseline, layer, records);
}
function checkTrx(bytes, manifest) {
  const xml = bytes.toString('utf8');
  const counterTags = [...xml.matchAll(/<Counters\b([^>]+)\/>/g)];
  ensure(counterTags.length === 1 && /<TestRun\b/.test(xml) && /<\/TestRun>\s*$/.test(xml)
    && /<ResultSummary\s+outcome="Completed">/.test(xml), 'Incomplete C# execution evidence');
  const counters = Object.fromEntries([...counterTags[0][1].matchAll(/([A-Za-z]+)="(\d+)"/g)].map(([, key, value]) => [key, Number(value)]));
  const resultBlocks = [...xml.matchAll(/<Results>([\s\S]*?)<\/Results>/g)];
  ensure(resultBlocks.length === 1, 'Incomplete C# results');
  const rows = [...resultBlocks[0][1].matchAll(/<UnitTestResult\b([^>]+)>/g)].map(([, attributes]) => ({
    name: /\btestName="([^"]+)"/.exec(attributes)?.[1]?.split('(')[0].split('.').at(-1),
    outcome: /\boutcome="([^"]+)"/.exec(attributes)?.[1]
  }));
  ensure(counters.total > 0 && counters.total === rows.length && counters.executed === counters.total && counters.passed === counters.total
    && Object.entries(counters).every(([key, value]) => ['total', 'executed', 'passed', 'completed'].includes(key) || value === 0)
    && rows.every(row => row.name && row.outcome === 'Passed'), 'Failed or skipped C# execution evidence');
  const passed = new Set(rows.map(row => row.name));
  for (const entry of [...manifest.routes, ...(manifest.additionalRoutes ?? []), ...manifest.features])
    for (const method of entry.checks.filter(name => !name.includes(':')))
      ensure(passed.has(method), `Missing C# execution: ${method}`);
  return rows.length;
}

/** Called only after the complete Node/C#/spec/fixture wrapper exits successfully. */
export async function writeServerAggregateEvidence(workspace, expectedSource, runId, options) {
  const { source, baseline } = await inputs(workspace, options);
  ensure(source === expectedSource, 'Source changed during aggregate acceptance');
  const nodeBytes = await readFile(path.join(workspace, 'artifacts/features-node.json')), node = JSON.parse(nodeBytes);
  ensure(node.schema === 1 && node.runId === runId, 'Stale Node execution evidence');
  checkRecords(baseline, 'node', node.records);
  const trx = await readFile(path.join(workspace, trxFile)), manifest = await json(path.join(workspace, 'contracts/server-migration.json'));
  const count = checkTrx(trx, manifest);
  const report = { schema: 1, passed: true, featureSourceSha256: source, baselineSha256: featureDigest(baseline), runId,
    nodeSha256: sha(nodeBytes), csharpTrxSha256: sha(trx), csharpResults: count, specsPassed: true, fixtureBridgePassed: true };
  await writeFile(path.join(workspace, aggregateFile), JSON.stringify(report, null, 2));
  return report;
}

/** Called after both JVM tests and lint, never by the raw XML reader. */
export async function writeJvmAcceptanceEvidence(workspace, expectedSource, options) {
  const { source, baseline } = await inputs(workspace, options);
  ensure(source === expectedSource, 'Source changed during JVM acceptance');
  const records = await readJvmEvidence(path.join(workspace, distributionPaths.unitResults));
  checkRecords(baseline, 'jvm', records);
  const report = { schema: 1, passed: true, featureSourceSha256: source, baselineSha256: featureDigest(baseline), lintPassed: true,
    recordsSha256: sha(JSON.stringify(records)) };
  await writeFile(path.join(workspace, 'artifacts/features-jvm.json'), JSON.stringify(report, null, 2));
  return report;
}

/** Read-only pre-shutdown gate: declarations never substitute for executed checks. */
export async function requireServerCodeEvidence(workspace, options) {
  const { source, baseline } = await inputs(workspace, options), baselineSha256 = featureDigest(baseline);
  const aggregate = await json(path.join(workspace, aggregateFile)), jvm = await json(path.join(workspace, 'artifacts/features-jvm.json'));
  for (const report of [aggregate, jvm]) ensure(report.schema === 1 && report.passed === true
    && report.featureSourceSha256 === source && report.baselineSha256 === baselineSha256, 'Stale or failed source-bound code evidence');
  ensure(aggregate.specsPassed === true && aggregate.fixtureBridgePassed === true && jvm.lintPassed === true, 'Incomplete aggregate or lint evidence');
  const nodeBytes = await readFile(path.join(workspace, 'artifacts/features-node.json')), node = JSON.parse(nodeBytes);
  ensure(node.schema === 1 && node.runId === aggregate.runId && sha(nodeBytes) === aggregate.nodeSha256, 'Changed Node execution evidence');
  checkRecords(baseline, 'node', node.records);
  const records = await readJvmEvidence(path.join(workspace, distributionPaths.unitResults));
  ensure(sha(JSON.stringify(records)) === jvm.recordsSha256, 'Changed JVM execution evidence');
  checkRecords(baseline, 'jvm', records);
  const trx = await readFile(path.join(workspace, trxFile));
  ensure(sha(trx) === aggregate.csharpTrxSha256, 'Changed C# execution evidence');
  const count = checkTrx(trx, await json(path.join(workspace, 'contracts/server-migration.json')));
  ensure(count === aggregate.csharpResults, 'Changed C# result count');
  return { passed: true, featureSourceSha256: source, csharpResults: count };
}
