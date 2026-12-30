import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, readFile, writeFile, rm, appendFile, link, symlink } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { createHash, randomUUID } from 'node:crypto';
import path from 'node:path';
import { requirePerformancePair, inspectPerformanceRaw, performanceEvidencePath, reinspectRetainedArtifact, samePerformanceContext } from '../scripts/performance-delivery.mjs';
import { inspectBenchmarkCase } from '../scripts/performance-evidence.mjs';

const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const h = 'a'.repeat(64), other = 'b'.repeat(64), mapped = 'c'.repeat(64);
const policy = { cases: ['coldUncompiled', 'coldBaseline', 'scrollUncompiled', 'scrollBaseline'], startupIterations: 10, scrollIterations: 5, benchmarkVersion: '1.5.0', kotlinModuleName: 'codex_mobile', artifactInspection: { agpVersion: '8.13.2' } };
const distribution = { packageName: 'dev.codex.mobile.debug', versionCode: 45, versionName: '0.11.32', signerSha256: h, debuggable: false, profileableByShell: false, sha256: h };
const current = { sourceInputs: h, apk: h, tests: h, sourceRevision: 'd'.repeat(40), distribution };
const preparations = [
  { suite: 'dev.codex.mobile.VerticalScenarioTest', test: 'pairingPriorityRecentTailOlderAndBackgroundRecovery', status: 'passed' },
  { suite: 'dev.codex.mobile.PerformancePreparationScenarioTest', test: 'preparedConversationPersistsTheLatestReadingPosition', status: 'passed' },
];
const output = (suite, name) => `INSTRUMENTATION_STATUS: class=${suite}\nINSTRUMENTATION_STATUS: test=${name}\nINSTRUMENTATION_STATUS_CODE: 0\nOK (1 test)\n`;
function report(mode) {
  const runId = randomUUID(), buildRunId = randomUUID();
  const variants = Object.fromEntries(['release', 'preview', 'benchmark', 'profile'].map(name => { const optimized = name !== 'profile' && !(mode === 'before' && name === 'benchmark'); return [name, { minify: optimized, shrinkResources: optimized, debuggable: false, proguardFiles: ['proguard-android-optimize.txt'] }]; }));
  const artifacts = Object.fromEntries(['preview', 'benchmark'].map(name => [name, { apkSha256: name === 'preview' ? h : other, mappingSha256: variants[name].minify ? mapped : null, configurationSha256: variants[name].minify ? mapped : null }]));
  const native = name => ({ artifactChecksPassed: true, standaloneDeliveryAcceptance: false, ...artifacts[name], compiler: { compiler: variants[name].minify ? 'R8' : 'D8' }, compiledConfigurationSha256: artifacts[name].configurationSha256 });
  return { completed: true, acceptedForDelivery: false, runId, mode, representativePhysicalPerformance: false, originalRuntimeObserved: false, diagnosticExceptions: ['EMULATOR'], featureSourceSha256: h, producerFeatureSourceSha256: h, candidateApkSha256: h, instrumentationApkSha256: h, sourceRevision: current.sourceRevision, distribution: structuredClone(distribution), toolApkSha256: h, target: { ...distribution, sha256: other, profileableByShell: true }, payload: { runId, featureSourceSha256: h, candidateApkSha256: h, targetApkSha256: other, toolApkSha256: h, benchmarkVersion: '1.5.0' }, startedAt: '2026-11-03T00:00:00Z', completedAt: '2026-11-03T00:01:00Z', elapsedMs: 60000, preparationRecords: structuredClone(preparations), records: policy.cases.map(test => ({ suite: 'dev.codex.mobile.performance.ConversationBenchmark', test, status: 'passed' })), artifactEvidence: { schema: 1, mode, buildRunId, kind: 'measured-native-artifacts', featureSourceSha256: h, candidate: native('preview'), target: native('benchmark'), configuration: { schema: 1, runId: buildRunId, mode, variants, artifactOutputs: artifacts, mainKotlinModules: Object.fromEntries(['Debug', 'Release', 'Preview', 'Benchmark', 'Profile'].map(name => [`compile${name}Kotlin`, 'codex_mobile'])), unoptimizedBenchmark: mode === 'before', optimizedResourceShrinking: true, fullMode: true } } };
}

test('performance delivery requires both current controlled modes with unchanged native preparation and explicit diagnostic scope', () => {
  assert.equal(requirePerformancePair({ before: report('before'), measure: report('measure') }, current, policy), true);
});

test('performance delivery rejects missing producer stale mixed skipped and falsely representative cohorts', () => {
  const mutations = [
    rows => { delete rows.before; }, rows => { rows.profile = report('profile'); },
    rows => { rows.before.completed = false; }, rows => { rows.before.acceptedForDelivery = true; },
    rows => { rows.measure.mode = 'profile'; }, rows => { rows.measure.representativePhysicalPerformance = true; },
    rows => { rows.before.originalRuntimeObserved = true; }, rows => { rows.before.diagnosticExceptions.push('DEBUGGABLE'); },
    rows => { rows.before.featureSourceSha256 = other; }, rows => { rows.before.payload.candidateApkSha256 = other; },
    rows => { rows.measure.instrumentationApkSha256 = other; }, rows => { rows.before.sourceRevision = 'old'; },
    rows => { rows.before.target.signerSha256 = other; }, rows => { rows.before.distribution.debuggable = true; },
    rows => { rows.measure.preparationRecords.pop(); }, rows => { rows.before.records[0].status = 'skipped'; },
    rows => { rows.before.artifactEvidence.kind = 'profile-producer-configuration'; },
    rows => { rows.before.artifactEvidence.target.compiler.compiler = 'R8'; },
    rows => { rows.measure.artifactEvidence.configuration.artifactOutputs.benchmark.mappingSha256 = null; },
    rows => { rows.before.runId = rows.measure.runId; rows.before.payload.runId = rows.measure.runId; },
    rows => { rows.before.toolApkSha256 = other; rows.before.payload.toolApkSha256 = other; },
  ];
  for (const change of mutations) {
    const rows = { before: report('before'), measure: report('measure') }; change(rows);
    assert.throws(() => requirePerformancePair(rows, current, policy));
  }
});

async function rawFixture(t, owned = false) {
  const root = await mkdtemp(path.join(tmpdir(), 'cm-delivery-')); t.after(() => rm(root, { recursive: true, force: true }));
  const cohort = owned ? `.local/impact-validation/runs/${randomUUID()}/performance-before-artifacts` : 'artifacts/performance-before';
  const row = report('before'), directory = path.join(root, cohort);
  row.rawDirectory = `${cohort}/raw-${row.runId}`;
  row.files = []; row.cohorts = []; row.measurements = [];
  let combined = '';
  for (const name of policy.cases) {
    const cold = name.startsWith('cold'), count = cold ? 10 : 5;
    await mkdir(path.join(root, row.rawDirectory, name), { recursive: true });
    const scalar = { minimum: 2, maximum: 2, median: 2, coefficientOfVariation: 0, runs: Array(count).fill(2) };
    const sample = (lower, upper) => ({ P50: (lower + upper) / 2, P90: upper, P95: upper, P99: upper, runs: Array.from({ length: count }, () => [lower, upper]) });
    const profilerOutputs = Array.from({ length: count }, (_, index) => ({ type: 'PerfettoTrace', label: `Trace Iteration ${index}`, filename: `ConversationBenchmark_${name}_iter${String(index).padStart(3, '0')}_2026-11-03-12-00-00.perfetto-trace` }));
    const data = { context: { build: { version: { sdk: 35 }, model: 'Android SDK built for x86_64' }, cpuCoreCount: 4, payload: row.payload }, benchmarks: [{ name, params: {}, className: 'dev.codex.mobile.performance.ConversationBenchmark', totalRunTimeNs: 1000, metrics: cold ? { timeToInitialDisplayMs: scalar, timeToFullDisplayMs: scalar } : { frameCount: scalar }, sampledMetrics: cold ? {} : { frameDurationCpuMs: sample(1, 3), frameOverrunMs: sample(-1, 1) }, repeatIterations: count, warmupIterations: 0, thermalThrottleSleepSeconds: 0, profilerOutputs }] };
    const files = [];
    for (const [filename, bytes] of [['benchmarkData.json', Buffer.from(JSON.stringify(data))], ...profilerOutputs.map(trace => [trace.filename, Buffer.from('Synthetic trace integrity fixture ' + trace.filename)])]) {
      await writeFile(path.join(root, row.rawDirectory, name, filename), bytes);
      files.push({ name: `${name}/${filename}`, sha256: sha(bytes), bytes: bytes.length });
    }
    row.files.push(...files); row.cohorts.push({ name, captureFailed: false, captureFailure: null, instrumentationFailed: false, files });
    row.measurements.push(inspectBenchmarkCase(data, { name, policy, payload: row.payload }, files));
    const text = output('dev.codex.mobile.performance.ConversationBenchmark', name); combined += text + '\n';
    await writeFile(path.join(directory, `${name}-instrumentation.txt`), text);
  }
  await writeFile(path.join(directory, 'performance-instrumentation.txt'), combined);
  for (const prep of preparations) await writeFile(path.join(directory, prep.suite.split('.').at(-1) + '.txt'), output(prep.suite, prep.test));
  await writeFile(path.join(directory, 'adb-scope.json'), JSON.stringify({ passed: true, serial: 'emulator-5580', automaticDiscovery: false }));
  const captureFile = path.join(directory, 'performance-capture.json');
  const save = () => writeFile(captureFile, JSON.stringify({ runId: row.runId, rawDirectory: row.rawDirectory, captures: row.cohorts, files: row.files, featureSourceSha256: row.featureSourceSha256 }));
  await save(); return { root, row, directory, cohort, save };
}

test('performance delivery independently rereads all JSON traces inventories and completed native outputs', async t => {
  const { root, row } = await rawFixture(t);
  assert.deepEqual(await inspectPerformanceRaw(root, row, policy), row.measurements);
});

test('performance candidate reinspection reuses only identical verified bytes and compares both semantic reports', async t => {
  const { root } = await rawFixture(t);
  const retained = {};
  const bytes = { 'artifact.apk': 'signed APK', 'mapping.txt': 'R8 mapping', 'configuration.txt': 'compiled R8 configuration' };
  for (const mode of ['before', 'measure']) {
    const evidenceDirectory = `artifacts/performance-${mode}/candidate`;
    await mkdir(path.join(root, evidenceDirectory), { recursive: true });
    for (const [name, data] of Object.entries(bytes)) await writeFile(path.join(root, evidenceDirectory, name), data);
    retained[mode] = {
      evidenceDirectory, savedApk: `${evidenceDirectory}/artifact.apk`, savedMapping: `${evidenceDirectory}/mapping.txt`,
      apkSha256: sha(bytes['artifact.apk']), mappingSha256: sha(bytes['mapping.txt']), compiledConfigurationSha256: sha(bytes['configuration.txt']),
      compiler: { compiler: 'R8' }, canonicalRulesSha256: h,
    };
  }
  const inspected = [];
  const check = (mode, reusable, artifact = retained[mode]) => reinspectRetainedArtifact(
    relative => performanceEvidencePath(root, mode, relative), artifact, { expectedCompiler: 'R8', reusable }, async apk => {
      inspected.push(apk);
      return { ...retained[mode], evidenceDirectory: 'fresh', savedApk: 'fresh/artifact.apk', savedMapping: 'fresh/mapping.txt' };
    });
  const { fresh } = await check('before');
  const repeated = await check('measure', fresh);
  assert.equal(repeated.fresh, fresh);
  assert.equal(repeated.apk, path.join(root, retained.measure.savedApk));
  assert.equal(inspected.length, 1);

  for (const [name, data] of Object.entries(bytes)) {
    const file = path.join(root, retained.measure.evidenceDirectory, name);
    await writeFile(file, 'different retained bytes');
    await assert.rejects(check('measure', fresh), /has changed/);
    await writeFile(file, data);
  }
  await assert.rejects(check('measure', fresh, { ...retained.measure, canonicalRulesSha256: other }), /differs from its original evidence/);
  await assert.rejects(check('measure', fresh, { ...retained.measure, savedMapping: retained.before.savedMapping }), /leaves its owned cohort/);
  const secondApk = path.join(root, retained.measure.savedApk);
  await rm(secondApk);
  await link(path.join(root, retained.before.savedApk), secondApk);
  await assert.rejects(check('measure', fresh), /Retained performance APK has changed/);
  await rm(secondApk);
  await writeFile(secondApk, bytes['artifact.apk']);
  assert.equal(inspected.length, 1);

  const otherMapping = 'a different valid mapping identity';
  await writeFile(path.join(root, retained.measure.savedMapping), otherMapping);
  retained.measure.mappingSha256 = sha(otherMapping);
  assert.notEqual((await check('measure', fresh)).fresh, fresh);
  assert.equal(inspected.length, 2);
});

test('impact performance reinspects the owned raw cohort with the archived capture', async t => {
  const { root, row, directory, cohort } = await rawFixture(t, true);
  const file = path.join(directory, 'performance-capture.json');
  const capture = JSON.parse(await readFile(file, 'utf8'));
  await writeFile(file, '{}');
  assert.deepEqual(await inspectPerformanceRaw(root, row, policy, { directory: cohort, capture }), row.measurements);
  await assert.rejects(inspectPerformanceRaw(root, row, policy, { directory: cohort }), /inventory differs/);
  await assert.rejects(inspectPerformanceRaw(root, row, policy, { directory: cohort.replace('performance-before', 'performance-measure'), capture }), /cohort/);
});

test('performance delivery rejects modified trace bytes truncated native output and stale summary despite a passing report', async t => {
  const { root, row, directory } = await rawFixture(t);
  row.measurements[0].metrics.timeToFullDisplayMs.median = 99;
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /summary/);
  row.measurements[0].metrics.timeToFullDisplayMs.median = 2;
  const filename = path.join(root, row.rawDirectory, row.files.find(file => file.name.endsWith('.perfetto-trace')).name);
  const original = await readFile(filename); await writeFile(filename, Buffer.alloc(original.length));
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /bytes/);
  await writeFile(filename, original);
  await writeFile(path.join(directory, 'coldUncompiled-instrumentation.txt'), 'INSTRUMENTATION_STATUS_CODE: 0');
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /instrumentation/);
});

test('performance delivery rejects omitted extra failed reordered and differently bound raw captures', async t => {
  const { root, row, directory, save } = await rawFixture(t);
  row.cohorts[0].captureFailed = true; await save();
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /Failed/);
  row.cohorts[0].captureFailed = false; await save();
  [row.cohorts[0], row.cohorts[1]] = [row.cohorts[1], row.cohorts[0]]; await save();
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /reordered/);
  [row.cohorts[0], row.cohorts[1]] = [row.cohorts[1], row.cohorts[0]]; await save();
  const jsonEntry = row.files.find(file => file.name.endsWith('.json'));
  const jsonFile = path.join(root, row.rawDirectory, jsonEntry.name), original = await readFile(jsonFile);
  const json = JSON.parse(original); json.context.payload.targetApkSha256 = h;
  const changed = Buffer.from(JSON.stringify(json)); await writeFile(jsonFile, changed);
  jsonEntry.bytes = changed.length; jsonEntry.sha256 = sha(changed); await save();
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /payload/);
  await writeFile(jsonFile, original); jsonEntry.bytes = original.length; jsonEntry.sha256 = sha(original); await save();
  await writeFile(path.join(root, row.rawDirectory, 'coldUncompiled', 'unlisted.txt'), 'extra');
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /omits or adds/);
  await rm(path.join(root, row.rawDirectory, 'coldUncompiled', 'unlisted.txt'));
  await appendFile(path.join(directory, 'performance-instrumentation.txt'), 'old stale result');
  await assert.rejects(inspectPerformanceRaw(root, row, policy), /Combined/);
});

test('performance evidence refuses cross-cohort traversal absolute paths and resolved directory escapes', async t => {
  const { root, row } = await rawFixture(t);
  for (const value of ['C:/private.txt', '/private.txt', '../private.txt', row.rawDirectory + '/../private.txt', 'artifacts/performance-measure/private.txt', row.rawDirectory + '/bad:stream']) await assert.rejects(performanceEvidencePath(root, 'before', value));
  const outside = path.join(root, 'outside'); await mkdir(outside); await writeFile(path.join(outside, 'private.txt'), 'private');
  await symlink(outside, path.join(root, 'artifacts/performance-before', 'escape'), process.platform === 'win32' ? 'junction' : 'dir');
  await assert.rejects(performanceEvidencePath(root, 'before', 'artifacts/performance-before/escape/private.txt'), /outside/);
});

test('CI runs both controlled measurements before aggregate admission and retains only owned performance artifacts', async () => {
  // Keep the accepted receipt name; the owner now selects checks by impact.
  // CI must never label unexecuted local controlled measurements as passed.
  const workflow = await readFile(new URL('../.github/workflows/verify.yml', import.meta.url), 'utf8');
  assert.deepEqual(workflow.match(/scripts\/mobile\.sh bootstrap[^\r\n]*/g), ['scripts/mobile.sh bootstrap --ci']);
  const planStep = workflow.indexOf('bash scripts/mobile.sh ci-plan');
  const emulator = workflow.indexOf("if: steps.plan.outputs.client == 'true'");
  assert.ok(planStep > 0 && planStep < emulator && emulator < workflow.indexOf('bash scripts/mobile.sh bootstrap --ci'));
  assert.match(workflow, /!\.tools\/android-sdk\/system-images/);
  assert.doesNotMatch(workflow, /^\s*\.tools\/(?:security\s*$|downloads|security\/.*rules)/m);
  assert.ok(workflow.indexOf('sudo chmod a+rw /dev/kvm') < workflow.indexOf('bash scripts/mobile.sh "${args[@]}"'));
  assert.match(workflow, /args=\(validation run --ci\)/);
  assert.match(workflow, /IMPACT_MODULE/);
  assert.match(workflow, /persist-credentials: false/);
  assert.doesNotMatch(workflow, /mobile\.sh (?:apk|performance|feature-check)\s*$/m);
  assert.doesNotMatch(workflow, /secrets\.|\.local\/bff|security\/raw/);
  const admission = await readFile(new URL('../scripts/feature-admission.mjs', import.meta.url), 'utf8');
  assert.ok(admission.includes('await checkPerformanceDelivery(root, current)'));
  const impact=await readFile(new URL('../scripts/impact-stages.mjs',import.meta.url),'utf8');
  assert.match(impact,/if\(plan\.checks\.performance&&ci\)push\('controlled-performance','manual'\)/);

});

test('scoped performance receipts preserve original producer hashes while admitting unchanged benchmark inputs after server changes',()=>{
  const identity={schema:2,scope:'performance',sha256:'e'.repeat(64)};
  const rows={before:report('before'),measure:report('measure')};for(const row of Object.values(rows))row.validationInputs=identity;
  const changed={...current,sourceInputs:'f'.repeat(64),sourceRevision:'new-server-commit',validationInputs:{performance:identity}};
  assert.equal(requirePerformancePair(rows,changed,policy),true);
  for(const mutate of [value=>{value.before.validationInputs.sha256='b'.repeat(64);},value=>{value.before.payload.featureSourceSha256='b'.repeat(64);},value=>{value.before.artifactEvidence.featureSourceSha256='b'.repeat(64);},value=>{delete value.measure.validationInputs;}]) {
    const altered=structuredClone(rows);mutate(altered);assert.throws(()=>requirePerformancePair(altered,changed,policy));
  }
  const oldIdentity={...identity,schema:1};
  const oldRows=Object.fromEntries(Object.entries(rows).map(([mode,row])=>[mode,{...row,validationInputs:oldIdentity}]));
  assert.throws(()=>requirePerformancePair(oldRows,changed,policy),/source or APK differs/);
  assert.throws(()=>requirePerformancePair(oldRows,{...changed,validationInputs:{performance:oldIdentity}},policy),/source or APK differs/);
});

const controlledContext = () => ({
  build: { brand: 'Android', device: 'emu64x', model: 'Android SDK built for x86_64', fingerprint: 'same-owned-build', version: { sdk: 35 } },
  cpuCoreCount: 4, cpuLocked: false, cpuMaxFreqHz: 2000, memTotalBytes: 2593214464,
  sustainedPerformanceModeEnabled: false, artMainlineVersion: 352090000,
  osCodenameAbbreviated: 'REL', compilationMode: 'run-from-apk', payload: { runId: 'first' },
});
test('controlled context accepts one observed 4 KiB emulator RAM step without rewriting either report', () => {
  const before = controlledContext(), measure = structuredClone(before); measure.memTotalBytes -= 4096; measure.payload.runId = 'second';
  const original = structuredClone({ before, measure });
  assert.equal(samePerformanceContext(before, measure), true);
  assert.equal(samePerformanceContext(measure, before), true);
  assert.deepEqual({ before, measure }, original);
});
test('controlled context rejects larger RAM changes and unaligned or unknown memory', () => {
  const before = controlledContext();
  for (const memory of [before.memTotalBytes - 8192, before.memTotalBytes + 8192, before.memTotalBytes - 1, undefined, null, 0, -1, NaN, Infinity, String(before.memTotalBytes)]) {
    const measure = structuredClone(before); measure.memTotalBytes = memory;
    assert.equal(samePerformanceContext(before, measure), false);
  }
});
test('one RAM page cannot hide changed CPU, ART, OS, compilation, build or added controls', () => {
  const before = controlledContext();
  for (const modify of [c => c.cpuCoreCount++, c => c.cpuLocked = true, c => c.cpuMaxFreqHz++, c => c.artMainlineVersion++, c => c.compilationMode = 'different', c => c.osCodenameAbbreviated = 'different', c => c.sustainedPerformanceModeEnabled = true, c => c.build.fingerprint = 'different', c => c.build.version.sdk++, c => c.extraControl = 'added']) {
    const measure = structuredClone(before); measure.memTotalBytes -= 4096; modify(measure);
    assert.equal(samePerformanceContext(before, measure), false);
  }
});
test('RAM tolerance never applies to physical, other API or unidentified devices', () => {
  for (const modify of [c => c.build.model = 'Pixel 7', c => c.build.device = 'other', c => c.build.version.sdk = 36, c => delete c.build.device]) {
    const before = controlledContext(); modify(before);
    const measure = structuredClone(before); measure.memTotalBytes -= 4096;
    assert.equal(samePerformanceContext(before, measure), false);
  }
  for (const invalid of [null, undefined, [], 1]) assert.equal(samePerformanceContext(invalid, controlledContext()), false);
});
test('exact runtime controls remain equal with distinct benchmark payload identities', () => {
  const before = controlledContext(), measure = structuredClone(before); measure.payload.runId = 'second';
  assert.equal(samePerformanceContext(before, measure), true);
});
