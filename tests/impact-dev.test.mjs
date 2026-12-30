import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { parseDev, quickGradleTasks, directTestFile } from '../scripts/dev-scope.mjs';
import { scopeFor } from '../scripts/dev.mjs';
import { registerChecks, checkShapes } from '../scripts/dev-contracts.mjs';

test('agent checks select domain suites without starting consumers, publishing or accepting shell input', async () => {
  const impact = JSON.parse(await readFile('contracts/test-impact.json', 'utf8'));
  const file = 'apps/android/app/src/main/java/dev/codex/mobile/history/HistoryNavigation.kt';
  const scope = scopeFor(impact, file, [file]);
  assert.deepEqual(scope.selected, ['history']);
  assert.ok(scope.jvm.includes('HistoryCoordinatorTest'));
  const tasks = quickGradleTasks(scope.jvm);
  assert.ok(tasks.includes('--daemon') && tasks.includes('-Pkotlin.incremental=true'));
  assert.ok(!tasks.some(s => /lint|publish|assemble|--rerun|\*/i.test(s)));
  assert.throws(() => scopeFor(impact, '../history', []));
  assert.throws(() => quickGradleTasks(['A & whoami']));
  assert.throws(() => quickGradleTasks(['*']));
  assert.throws(() => parseDev(['check', 'history', '--write']));
  assert.throws(() => parseDev(['deps', 'queue']));
  assert.deepEqual(parseDev(['register','history.search','--suite','Example','--test','one','--test','two']).test, ['one','two']);
  assert.ok(scopeFor(impact,'server',[]).csharp.length);
  const partial = 'server/CodexMobile.Tests/AttachmentConcurrencyTests.cs';
  assert.deepEqual(directTestFile(partial, await readFile(partial, 'utf8')), { csharp: ['AttachmentStoreTests'], node: [], jvm: [] });
  assert.deepEqual(directTestFile('tests/impact-dev.test.mjs', '').node, ['tests/impact-dev.test.mjs']);
  assert.deepEqual(directTestFile('apps/android/app/src/test/java/Check.kt', 'class Simple {\n@Test fun ok() {}\n}').jvm, ['Simple']);
});

test('agent registration adds both sides once and keeps extra migration evidence and accepted profiles', () => {
  const baseline = { features:[{ id:'x', checks:[] }] };
  const migration = { features:[{ id:'x', checks:['manual review'] }] };
  const check = { layer:'ui', suite:'Example', test:'retainsDraft', profile:'lazy-history' };
  assert.throws(() => registerChecks(baseline, migration,'all',[check]));
  assert.equal(registerChecks(baseline, migration,'x',[check]).length,2);
  assert.deepEqual(registerChecks(baseline, migration,'x',[check]), []);
  assert.throws(() => registerChecks(baseline, migration,'x',[{...check, profile:'full'}]));
  migration.features[0].checks.pop();
  assert.equal(registerChecks(baseline, migration,'all').length,1);
  assert.deepEqual(migration.features[0].checks, ['manual review','ui: Example / retainsDraft']);
});

test('agent schema checks fail on malformed test selectors and missing feature relationships', async () => {
  const docs = {};
  for (const name of ['test-impact','feature-baseline','server-migration'])
    docs[name] = JSON.parse(await readFile('contracts/' + name + '.json', 'utf8'));
  checkShapes(docs);
  docs['test-impact'].modules.history.jvm.push(null);
  assert.throws(() => checkShapes(docs), /test-impact/);
  docs['test-impact'].modules.history.jvm.pop();
  docs['server-migration'].features.pop();
  assert.throws(() => checkShapes(docs), /feature IDs/);
});
