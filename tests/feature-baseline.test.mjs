import test from 'node:test';
import assert from 'node:assert/strict';
import { validateBaseline, inspectFeatureEvidence, instrumentationEvidence, readJvmEvidence, inspectUiProfiles, featureDigest, featureSourceDigest, uiFeatureProfile } from '../scripts/feature-baseline.mjs';
import { mkdtemp, mkdir, writeFile, unlink, rm } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import { tmpdir } from 'node:os';
import path from 'node:path';
const baseline = { schema: 1, features: [{ id: 'queue.edit', behavior: 'Waiting messages can be edited', checks: [{ layer: 'node', suite: 'queue.test.js', test: 'edits rich text' }] }] };

test('UI diagnostic scopes cannot earn full acceptance and missing or conflicting modes fail closed', () => {
  assert.equal(uiFeatureProfile([]), 'full'); assert.equal(uiFeatureProfile(['--serial', 'synthetic-device']), 'full');
  for (const mode of ['performance', 'distribution', 'waveform', 'session-status', 'queue-layout', 'dictation', 'dictation-locale',
    'viewed-image', 'timeline', 'attachments', 'composer-send', 'storage-recovery', 'composer-reference', 'history-reference',
    'navigation', 'push', 'push-live', 'question-history', 'question-answer', 'desktop-launch'])
    assert.equal(uiFeatureProfile([`--${mode}-only`]), null, mode);
  assert.equal(uiFeatureProfile(['--lazy-history-only']), 'lazy-history');
  assert.equal(uiFeatureProfile(['--project-create-only']), 'project-create');
  assert.equal(uiFeatureProfile(['--pending-confirmation-only']), 'pending-confirmation');
  assert.throws(() => uiFeatureProfile(['--deskop-launch-only']), /Unknown UI diagnostic/);
  assert.throws(() => uiFeatureProfile(['--desktop-launch-only', '--lazy-history-only']), /Choose one/);
  assert.throws(() => uiFeatureProfile(['--performance-only', '--desktop-launch-only']), /Choose one/);
});

test('source receipts invalidate dependency build public-config and security-policy changes independently of staging', async () => {
  const prefix = path.join(tmpdir(), 'feature-policy-source-'), dir = await mkdtemp(prefix);
  const git = args => execFileSync('git', args, { cwd: dir, windowsHide: true, stdio: 'pipe' });
  try {
    git(['init']);
    const files = ['package.json', 'package-lock.json', 'tsconfig.json', '.npmrc', 'config/push-public.json', 'security/policy.json', '.github/actions/security/action.yml',
      'deploy/push-relay/README.md', 'deploy/push-relay/relay.env.example', 'deploy/push-relay/nginx.conf.example'];
    for (const file of files) { await mkdir(path.dirname(path.join(dir, file)), { recursive: true }); await writeFile(path.join(dir, file), '{}\n'); }
    git(['add', '-A']);
    for (const file of files) {
      const before = await featureSourceDigest(dir); await writeFile(path.join(dir, file), '{"changed":true}\n');
      const after = await featureSourceDigest(dir); assert.notEqual(after, before, `${file} changes must invalidate every source-bound receipt`);
      git(['add', '-A']); assert.equal(await featureSourceDigest(dir), after, 'Staging cannot change the input identity');
    }
  } finally { assert.ok(path.resolve(dir).startsWith(path.resolve(prefix))); await rm(dir, { recursive: true }); }
});
test('source receipts bind tracked deletions and untracked replacements independently of staging', async () => {
  const dir = await mkdtemp(path.join(tmpdir(), 'feature-source-'));
  const git = args => execFileSync('git', args, { cwd: dir, windowsHide: true, stdio: 'pipe' });
  try {
    git(['init']); await mkdir(path.join(dir, 'scripts'));
    const original = path.join(dir, 'scripts', 'old.mjs'), replacement = path.join(dir, 'scripts', 'new.mjs');
    await writeFile(original, 'original'); git(['add', 'scripts']);
    const before = await featureSourceDigest(dir);
    await unlink(original);
    const deleted = await featureSourceDigest(dir);
    assert.notEqual(deleted, before);
    git(['add', '-A']); assert.equal(await featureSourceDigest(dir), deleted);
    await writeFile(replacement, 'replacement');
    const added = await featureSourceDigest(dir); assert.notEqual(added, deleted);
    git(['add', '-A']); assert.equal(await featureSourceDigest(dir), added);
    await writeFile(replacement, 'changed'); assert.notEqual(await featureSourceDigest(dir), added);
  } finally { await rm(dir, { recursive: true }); }
});
test('green test totals cannot replace a missing, skipped or todo accepted behavior', () => {
  assert.equal(inspectFeatureEvidence(baseline, 'node', []).passed, false);
  for (const status of ['skipped', 'todo', 'failed']) assert.equal(inspectFeatureEvidence(baseline, 'node', [{ suite: 'queue.test.js', test: 'edits rich text', status }]).passed, false);
  assert.equal(inspectFeatureEvidence(baseline, 'node', [{ suite: 'queue.test.js', test: 'edits rich text', status: 'passed' }]).passed, true);
});
test('removing an accepted feature or its old assertion fails the baseline comparison', () => {
  assert.ok(validateBaseline({ schema: 1, features: [] }, baseline).length);
  const changed = structuredClone(baseline); changed.features[0].checks[0].test = 'only text works';
  assert.ok(validateBaseline(changed, baseline).some(problem => problem.includes('accepted check removed')));
});
test('a misspelled UI profile cannot silently exempt a new feature from execution', () => {
  const unknown = { schema: 1, features: [{ id: 'project', behavior: 'Create chat', checks: [{ layer: 'ui', suite: 'ProjectTest', test: 'create', profile: 'project-creat' }] }] };
  assert.ok(validateBaseline(unknown).some(problem => problem.includes('unknown UI profile')));
});
test('instrumentation success must identify the actual method; ignored or absent methods fail', () => {
  const source = code => `INSTRUMENTATION_STATUS: class=dev.QueueTest\nINSTRUMENTATION_STATUS: test=edit\nINSTRUMENTATION_STATUS_CODE: ${code}\n`;
  assert.deepEqual(instrumentationEvidence(source(1) + source(0)), [{ suite: 'dev.QueueTest', test: 'edit', status: 'passed' }]);
  assert.equal(instrumentationEvidence(source(-3))[0].status, 'failed-or-skipped');
  assert.deepEqual(instrumentationEvidence('OK (1 test)'), []);
  const progress = 'INSTRUMENTATION_STATUS: capturedDurationMs=416\nINSTRUMENTATION_STATUS_CODE: 2\n';
  assert.deepEqual(instrumentationEvidence(source(1) + progress + source(0)), [{ suite: 'dev.QueueTest', test: 'edit', status: 'passed' }]);
  assert.deepEqual(instrumentationEvidence(source(1) + progress), []);
  assert.equal(instrumentationEvidence(source(1) + progress + source(-2))[0].status, 'failed-or-skipped');
});
test('JVM receipt reader rejects ignored and failed tests rather than trusting suite totals', async () => {
  const dir = await mkdtemp(path.join(tmpdir(), 'feature-receipts-'));
  try {
    await writeFile(path.join(dir, 'TEST-synthetic.xml'), '<testsuite tests="3" skipped="1" failures="1"><testcase classname="Queue" name="pass"/><testcase classname="Queue" name="skip"><skipped/></testcase><testcase classname="Queue" name="fail"><failure>bad</failure></testcase></testsuite>');
    assert.deepEqual((await readJvmEvidence(dir)).map(item => item.status), ['passed', 'failed-or-skipped', 'failed-or-skipped']);
  } finally { await rm(dir, { recursive: true }); }
});
test('UI acceptance cannot mix profiles, old test binaries or a previous source tree', () => {
  const fixture = { schema: 1, features: [{ id: 'edit', behavior: 'Edit', checks: [{ layer: 'ui', suite: 'Queue', test: 'edit' }] }] };
  const reports = Object.fromEntries(['full', 'lazy-history', 'project-create', 'pending-confirmation'].map(profile => [profile, { profile, baselineSha256: featureDigest(fixture), candidateApkSha256: 'app', sourceRevision: 'source', instrumentationApkSha256: 'tests', featureSourceSha256: 'inputs', records: [{ suite: 'Queue', test: 'edit', status: 'passed' }] }]));
  const current = { apk: 'app', tests: 'tests', sourceInputs: 'inputs' };
  assert.equal(inspectUiProfiles(fixture, reports, current).passed, true);
  const dotnet = structuredClone(reports); Object.values(dotnet).forEach(report => { report.serverRuntime = 'dotnet'; });
  assert.equal(inspectUiProfiles(fixture, dotnet, current, 'dotnet').passed, true);
  for (const profile of Object.keys(dotnet)) {
    const wrong = structuredClone(dotnet); wrong[profile].serverRuntime = 'node-reference';
    assert.throws(() => inspectUiProfiles(fixture, wrong, current, 'dotnet'), /Wrong server runtime/);
  }
  assert.throws(() => inspectUiProfiles(fixture, reports, current, 'dotnet'), /Wrong server runtime/);
  const missing = structuredClone(reports); delete missing['project-create'];
  assert.throws(() => inspectUiProfiles(fixture, missing, current), /Missing UI feature profile/);
  for (const key of ['candidateApkSha256', 'sourceRevision', 'instrumentationApkSha256', 'featureSourceSha256']) {
    const mixed = structuredClone(reports); mixed['lazy-history'][key] = 'older';
    assert.throws(() => inspectUiProfiles(fixture, mixed, current), /Mixed/);
  }
  assert.throws(() => inspectUiProfiles(fixture, reports, { ...current, tests: 'changed' }), /Current app, tests or source/);
  const skipped = structuredClone(reports); skipped.full.records[0].status = 'skipped';
  assert.throws(() => inspectUiProfiles(fixture, skipped, current), /skipped/);
});

test('scoped native receipts reuse unchanged Android inputs across server commits and reject stale runtime or binaries', () => {
  const fixture = {schema:1,features:[{id:'edit',behavior:'Edit',checks:[{layer:'ui',suite:'Queue',test:'edit'}]}]};
  const identity={schema:1,scope:'android-reference',sha256:'a'.repeat(64)};
  const reports=Object.fromEntries(['full','lazy-history','project-create','pending-confirmation'].map((profile,index)=>[profile,{profile,baselineSha256:featureDigest(fixture),candidateApkSha256:'app',instrumentationApkSha256:'tests',sourceRevision:'producer-'+index,featureSourceSha256:'original-'+index,serverRuntime:'node-reference',validationInputs:identity,records:[{suite:'Queue',test:'edit',status:'passed'}]}]));
  const current={apk:'app',tests:'tests',sourceInputs:'current-server-inputs',sourceRevision:'current-commit',validationInputs:{'android-reference':identity,'android-dotnet':{...identity,scope:'android-dotnet',sha256:'b'.repeat(64)}}};
  assert.equal(inspectUiProfiles(fixture,reports,current).sourceRevision,'current-commit');
  for(const mutate of [rows=>{delete rows.full.validationInputs;},rows=>{rows.full.validationInputs={...identity,sha256:'c'.repeat(64)};},rows=>{rows.full.serverRuntime='dotnet';},rows=>{rows.full.serverRuntime='unknown';},rows=>{rows.full.instrumentationApkSha256='other';},rows=>{rows.full.records[0].status='skipped';}]) {
    const altered=structuredClone(reports);mutate(altered);assert.throws(()=>inspectUiProfiles(fixture,altered,current));
  }
});