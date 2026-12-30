import assert from 'node:assert/strict';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import {
  canReuseCompatibility, qualifyBridgeCompatibility, readCompatibilityCatalog,
  prepareBridgeCompatibilityCompanion, verifyBridgeCompatibilityCompanion, verifyPublicBridgeCatalog
} from '../scripts/delivery-bridge-compatibility.mjs';
import { git } from '../scripts/impact-util.mjs';

const priorVersion = '0.11.143';
const tag = 'v0.11.144';
const bridgeVersion = tag.slice(1);
const desktopVersion = '26.1218.6710.0';
const appServerVersion = '0.180.0';
const appServerSha256 = 'a'.repeat(64);
const setupSha256 = 'b'.repeat(64);
const catalogPath = 'compatibility/windows-shared.json';

function row(overrides = {}) {
  return {
    platform: 'win-x64',
    mode: 'shared',
    bridgeVersion: priorVersion,
    desktopVersion,
    appServerVersion,
    appServerSha256,
    status: 'verified',
    verifiedOn: '2026-12-28',
    evidence: 'https://github.com/kostazol/codex-mobile/blob/' + 'c'.repeat(40)
      + '/docs/reference/shared-compatibility.md',
    ...overrides
  };
}

function catalogText(entries) {
  return JSON.stringify({ schema: 1, entries }, null, 2) + '\n';
}

async function put(root, relative, contents) {
  const file = path.join(root, relative);
  await mkdir(path.dirname(file), { recursive: true });
  await writeFile(file, contents);
  return file;
}

function commit(root, message) {
  git(root, ['add', '--all']);
  git(root, ['-c', 'user.name=Catalog test', '-c', 'user.email=catalog-test@example.invalid',
    '-c', 'commit.gpgsign=false', 'commit', '-qm', message]);
  return git(root, ['rev-parse', 'HEAD']).trim();
}

async function fixture(t) {
  const root = await mkdtemp(path.join(tmpdir(), 'codex-bridge-compatibility-'));
  t.after(() => rm(root, { recursive: true, force: true }));
  git(root, ['init', '-q']);
  await put(root, '.gitignore', '.local/\n');
  await put(root, 'server/CodexMobile.Infrastructure/Runtime.cs', '// original runtime\n');
  await put(root, 'apps/desktop/core/BridgeCompatibilityCatalog.cs', '// original compatibility reader\n');
  await put(root, 'scripts/windows-installer/build.mjs', '// original installer\n');
  await put(root, 'docs/reference/shared-compatibility.md', '# Synthetic qualified release\n');
  const evidenceSource = commit(root, 'Initial synthetic source and evidence');
  const evidence = 'https://github.com/kostazol/codex-mobile/blob/' + evidenceSource
    + '/docs/reference/shared-compatibility.md';
  const verified = row({ evidence });
  const incompatible = row({
    evidence,
    desktopVersion: '26.1217.1.0',
    status: 'incompatible',
    fixedBridgeVersion: '0.11.144'
  });
  await put(root, catalogPath, catalogText([verified, incompatible]));
  const previousSource = commit(root, 'Publish synthetic Bridge compatibility catalog');
  git(root, ['tag', 'v' + priorVersion, previousSource]);

  await put(root, 'README.md', '# New download\n');
  await put(root, 'docs/handoff.md', '# Release handoff\n');
  await put(root, 'tests/compatibility-regression.test.mjs', '// additional tests\n');
  await put(root, 'server/CodexMobile.Tests/CompatibilityTests.cs', '// additional tests\n');
  await put(root, 'apps/android/app/src/main/java/Android.kt', '// Android-only change\n');
  await put(root, 'scripts/delivery.mjs', '// publication-tool-only change\n');
  const source = commit(root, 'Prepare a new release without changing the runtime');
  return { root, previousSource, source, verified, incompatible };
}

const tuple = entry => ({
  bridgeVersion: entry.bridgeVersion,
  desktopVersion: entry.desktopVersion,
  appServerVersion: entry.appServerVersion,
  appServerSha256: entry.appServerSha256,
  status: entry.status
});

test('catalog input accepts the exact verified and incompatible row contract', () => {
  const entries = [
    row(),
    row({ desktopVersion: '26.1217.1.0', status: 'incompatible', fixedBridgeVersion: bridgeVersion })
  ];
  assert.deepEqual(readCompatibilityCatalog(catalogText(entries)), { schema: 1, entries });
});

test('catalog input refuses duplicate tuples, out of contract fields and unsafe evidence', () => {
  for (const invalid of [
    catalogText([row(), row({ status: 'incompatible' })]),
    catalogText([row({ platform: 'win-arm64' })]),
    catalogText([row({ mode: 'ordinary' })]),
    catalogText([row({ bridgeVersion: '00.11.143' })]),
    catalogText([row({ desktopVersion: '26.1218.6710' })]),
    catalogText([row({ desktopVersion: '26.1218.6710.0\n' })]),
    catalogText([row({ appServerSha256: 'A'.repeat(64) })]),
    catalogText([row({ appServerSha256: appServerSha256 + '\n' })]),
    catalogText([row({ status: 'unknown' })]),
    catalogText([row({ verifiedOn: '2026-02-30' })]),
    catalogText([row({ evidence: 'https://github.com/kostazol/codex-mobile/blob/main/docs/evidence.md' })]),
    catalogText([row({ evidence: 'https://github.com.example.invalid/kostazol/codex-mobile/commit/' + 'a'.repeat(40) })]),
    catalogText([row({ fixedBridgeVersion: bridgeVersion })]),
    catalogText([row({ status: 'incompatible', fixedBridgeVersion: priorVersion })]),
    catalogText([row({ unexpected: true })]),
    catalogText(Array.from({ length: 257 }, (_, i) => row({ desktopVersion: '26.1218.' + i + '.0' }))),
    JSON.stringify({ schema: 1, entries: [row()], unexpected: 'x'.repeat(96 * 1024) }),
    '{',
  ]) {
    assert.throws(() => readCompatibilityCatalog(invalid));
  }
});

test('compatibility reuse is restricted to unchanged runtime, packaging and contracts', async t => {
  const { root, previousSource, source } = await fixture(t);
  assert.equal(await canReuseCompatibility(root, previousSource, source), true);

  await put(root, 'apps/desktop/core/BridgeCompatibilityCatalog.cs', '// changed reader\n');
  const coreChanged = commit(root, 'Change shared reader');
  assert.equal(await canReuseCompatibility(root, source, coreChanged), false);

  await put(root, 'server/CodexMobile.Infrastructure/Runtime.cs', '// changed runtime\n');
  const runtimeChanged = commit(root, 'Change native server');
  assert.equal(await canReuseCompatibility(root, coreChanged, runtimeChanged), false);

  await put(root, 'scripts/windows-installer/build.mjs', '// changed installer\n');
  const installerChanged = commit(root, 'Change installer');
  assert.equal(await canReuseCompatibility(root, runtimeChanged, installerChanged), false);

  await put(root, 'scripts/delivery-bridge.mjs', '// change a Windows Setup build dependency\n');
  const buildDependencyChanged = commit(root, 'Change installer build dependency');
  assert.equal(await canReuseCompatibility(root, installerChanged, buildDependencyChanged), false);

  await put(root, 'contracts/native-api.json', '{}\n');
  const contractChanged = commit(root, 'Change API contract');
  assert.equal(await canReuseCompatibility(root, buildDependencyChanged, contractChanged), false);

  git(root, ['mv', 'server/CodexMobile.Infrastructure/Runtime.cs', 'docs/removed-runtime.cs']);
  const runtimeMoved = commit(root, 'Move a runtime file into documentation');
  assert.equal(await canReuseCompatibility(root, contractChanged, runtimeMoved), false);
});

test('release qualification carries forward only verified exact combinations with unchanged inputs', async t => {
  const { root, source, verified } = await fixture(t);
  const options = { source, tag, bridge: { sha256: setupSha256 }, verifiedOn: '2026-12-29' };
  const qualified = await qualifyBridgeCompatibility(root, options);
  assert.equal(qualified.mode, 'reused');
  assert.equal(qualified.rows.length, 1);
  assert.deepEqual(tuple(qualified.rows[0]), tuple({ ...verified, bridgeVersion }));
  assert.equal(qualified.rows[0].platform, 'win-x64');
  assert.equal(qualified.rows[0].mode, 'shared');
  assert.equal(qualified.rows[0].verifiedOn, options.verifiedOn);
  assert.match(qualified.reportText, /0\.11\.143/);
  assert.match(qualified.reportText, /0\.11\.144/);
  assert.ok(qualified.reportText.includes(source));
  assert.ok(qualified.reportText.includes(setupSha256));
  assert.deepEqual(await qualifyBridgeCompatibility(root, options), qualified);
});

test('changed runtime requires fresh qualification instead of copying a row from an older release', async t => {
  const { root } = await fixture(t);
  await put(root, 'server/CodexMobile.Infrastructure/Runtime.cs', '// new native behavior\n');
  const source = commit(root, 'Change native behavior');
  await assert.rejects(() => qualifyBridgeCompatibility(root, {
    source, tag, bridge: { sha256: setupSha256 }
  }));
});

test('qualification cannot inherit a row whose release tag is outside candidate ancestry', async t => {
  const { root, source, previousSource } = await fixture(t);
  const priorTree = git(root, ['rev-parse', previousSource + '^{tree}']).trim();
  const unrelated = git(root, ['-c', 'user.name=Catalog test', '-c', 'user.email=catalog-test@example.invalid',
    '-c', 'commit.gpgsign=false', 'commit-tree', priorTree, '-m', 'Unrelated synthetic root']).trim();
  assert.notEqual(unrelated, previousSource);
  git(root, ['tag', '-f', 'v' + priorVersion, unrelated]);
  await assert.rejects(() => qualifyBridgeCompatibility(root, {
    source, tag, bridge: { sha256: setupSha256 }
  }));
});

test('catalog follows admitted release links and keeps the original Setup producer', async t => {
  const {root,source}=await fixture(t);
  await put(root,'docs/handoff.md','Link to the exact original build');
  const publicationBase=commit(root,'Record release links');
  const options={source,publicationBase,tag,bridge:{sha256:setupSha256},verifiedOn:'2026-12-29'};
  const companion=await prepareBridgeCompatibilityCompanion(root,options);
  const plan={...options,publicSource:companion.publicSource,bridgeCompatibility:companion};
  assert.equal(git(root,['rev-parse',companion.reportSource+'^']).trim(),publicationBase);
  assert.ok(git(root,['show',companion.reportSource+':'+companion.reportPath]).includes('source '+source));
  assert.deepEqual(verifyBridgeCompatibilityCompanion(root,plan),companion);
  assert.throws(()=>verifyBridgeCompatibilityCompanion(root,{...plan,publicationBase:source}),/ancestry/);
});

test('the generated catalog companion is deterministic and keeps the release source and working tree unchanged', async t => {
  const {root,source,verified,incompatible}=await fixture(t);
  const options={source,tag,bridge:{sha256:setupSha256},verifiedOn:'2026-12-29'};
  const companion=await prepareBridgeCompatibilityCompanion(root,options);
  assert.notEqual(companion.publicSource,source);
  assert.equal(git(root,['rev-parse','HEAD']).trim(),source);
  assert.equal(git(root,['status','--porcelain']).trim(),'');
  assert.deepEqual(await prepareBridgeCompatibilityCompanion(root,options),companion);
  assert.equal(git(root,['rev-parse',companion.reportSource+'^']).trim(),source);
  assert.equal(git(root,['rev-parse',companion.publicSource+'^']).trim(),companion.reportSource);
  const plan={tag,source,publicSource:companion.publicSource,bridgeCompatibility:companion};
  assert.deepEqual(verifyBridgeCompatibilityCompanion(root,plan),companion);
  const publicCatalog=git(root,['show',companion.publicSource+':'+catalogPath]);
  const entries=readCompatibilityCatalog(publicCatalog).entries;
  assert.deepEqual(entries.slice(0,2),[verified,incompatible]);
  assert.equal(entries.length,3);
  assert.equal(entries[2].bridgeVersion,bridgeVersion);
  assert.ok(entries[2].evidence.includes(companion.reportSource));
  assert.throws(()=>verifyBridgeCompatibilityCompanion(root,{...plan,bridgeCompatibility:{...companion,catalogSha256:'0'.repeat(64)}}));
  const calls=[];
  await verifyPublicBridgeCatalog(root,plan,{
    fetcher:async(url,request)=>{
      calls.push(url);
      assert.equal(request.headers['Cache-Control'],'no-cache');
      return new Response(calls.length===1?catalogText([verified,incompatible]):publicCatalog);
    },wait:async()=>{}
  });
  assert.equal(calls.length,2);
  await assert.rejects(()=>verifyPublicBridgeCatalog(root,plan,{
    fetcher:async()=>new Response(catalogText([verified,incompatible])),wait:async()=>{}
  }),/publication cannot complete/);
});

async function liveFixture(t) {
  const { root } = await fixture(t);
  await put(root, 'server/CodexMobile.Infrastructure/Runtime.cs', '// change requiring live qualification\n');
  const source = commit(root, 'Change native behavior');
  const checkedAt = new Date(Date.now() - 60000).toISOString();
  const createdAt = new Date(Date.now() - 30000).toISOString();
  const activation = {
    passed: true,
    retained: true,
    version: bridgeVersion,
    source,
    setupSha256,
    backendPid: 4321,
    pairingPreserved: true,
    continuity: { desktop: true, daemon: true, launcher: true },
    checkedAt
  };
  const acceptance = {
    schema: 1,
    runId: '00000000-0000-4000-8000-000000000001',
    bridge: bridgeVersion,
    desktop: desktopVersion,
    appServer: appServerVersion,
    nativeSha256: appServerSha256,
    backendPid: 4321,
    createdAt,
    passed: true,
    sharedTuplePreserved: true,
    completedDistinctFifoTurns: 3,
    emptyMobileQueue: true,
    desktopObservedExactFifoTurns: true,
    waitingFifoObserved: true,
    acknowledgedReplayPreservedQueue: true,
    archived: true,
    temporaryPairingRevoked: true,
    permanentPairingPreserved: true,
    authenticatedReads: Object.fromEntries(
      ['projects', 'composer', 'catalogRunning', 'activity', 'questions', 'history',
        'catalogSettled', 'composerSettingsPreserved'].map(key => [key, { verified: true, status: 200 }])
    ),
    ownedThreadId: '00000000-0000-4000-8000-000000000002',
    privateExampleText: 'private fixture detail to exclude from published evidence'
  };
  const activationFile = await put(root, '.local/qualification/activation.json', JSON.stringify(activation));
  const acceptanceFile = await put(root, '.local/qualification/acceptance.json', JSON.stringify(acceptance));
  const options = { source, tag, bridge: { sha256: setupSha256 }, activationFile, acceptanceFile };
  return { root, source, activation, acceptance, options };
}

test('fresh qualification binds an installed candidate, its actual tuple, and exact operation evidence', async t => {
  const { root, options, acceptance } = await liveFixture(t);
  const qualified = await qualifyBridgeCompatibility(root, options);
  assert.equal(qualified.mode, 'live');
  assert.equal(qualified.rows.length, 1);
  assert.deepEqual(tuple(qualified.rows[0]), tuple(row({ bridgeVersion })));
  assert.equal(qualified.rows[0].verifiedOn, acceptance.createdAt.slice(0, 10));
  assert.ok(qualified.reportText.includes(options.source));
  assert.ok(qualified.reportText.includes(setupSha256));
  assert.ok(qualified.reportText.includes(appServerSha256));
  assert.ok(!qualified.reportText.includes(acceptance.ownedThreadId));
  assert.ok(!qualified.reportText.includes(acceptance.privateExampleText));
  assert.ok(!qualified.reportText.includes(options.activationFile));
  assert.ok(!qualified.reportText.includes(options.acceptanceFile));
  assert.deepEqual(await qualifyBridgeCompatibility(root, options), qualified);
});

test('fresh qualification rejects a mismatched release or incomplete acceptance', async t => {
  const { root, activation, acceptance, options } = await liveFixture(t);
  const invalidActivations = [
    { source: 'd'.repeat(40) },
    { setupSha256: 'd'.repeat(64) },
    { version: priorVersion },
    { backendPid: 123 },
    { passed: false },
    { retained: false },
    { pairingPreserved: false },
    { continuity: { ...activation.continuity, daemon: false } }
  ];
  for (const overrides of invalidActivations) {
    await writeFile(options.activationFile, JSON.stringify({ ...activation, ...overrides }));
    await assert.rejects(() => qualifyBridgeCompatibility(root, options), JSON.stringify(overrides));
  }
  await writeFile(options.activationFile, JSON.stringify(activation));

  const invalidAcceptances = [
    { bridge: priorVersion },
    { backendPid: 123 },
    { nativeSha256: 'invalid' },
    { passed: false },
    { sharedTuplePreserved: false },
    { completedDistinctFifoTurns: 2 },
    { emptyMobileQueue: false },
    { desktopObservedExactFifoTurns: false },
    { waitingFifoObserved: false },
    { acknowledgedReplayPreservedQueue: false },
    { archived: false },
    { temporaryPairingRevoked: false },
    { permanentPairingPreserved: false },
    { authenticatedReads: { ...acceptance.authenticatedReads, activity: { verified: false, status: 200 } } },
    { authenticatedReads: { projects: { verified: true, status: 200 } } }
  ];
  for (const overrides of invalidAcceptances) {
    await writeFile(options.acceptanceFile, JSON.stringify({ ...acceptance, ...overrides }));
    await assert.rejects(() => qualifyBridgeCompatibility(root, options), JSON.stringify(overrides));
  }
  await writeFile(options.acceptanceFile, JSON.stringify(acceptance));
  await assert.rejects(() => qualifyBridgeCompatibility(root, { ...options, activationFile: undefined }));
  await assert.rejects(() => qualifyBridgeCompatibility(root, { ...options, acceptanceFile: undefined }));
});

test('a successfully verified idle-owner replacement can qualify its new tuple', async t => {
  const {root,activation,options}=await liveFixture(t);
  await writeFile(options.activationFile, JSON.stringify({
    ...activation, retained:false, backupVerified:true, rollbackInventoryVerified:true,
    startupPreserved:true, readiness:{ready:true}, continuity:{desktop:false,daemon:false,launcher:false}
  }));
  assert.equal((await qualifyBridgeCompatibility(root,options)).mode,'live');
});
