import { lstat, readFile, readdir, realpath } from 'node:fs/promises';
import { isDeepStrictEqual } from 'node:util';
import path from 'node:path';
import { digest } from './bootstrap.mjs';
import { featureSourceDigest, instrumentationEvidence } from './feature-baseline.mjs';
import { sameValidationInputs } from './validation-inputs.mjs';
import { requirePerformanceMethods } from './android-performance.mjs';
import { inspectBenchmarkCase } from './performance-evidence.mjs';
import { requirePerformanceConfiguration } from './performance-artifacts.mjs';
import { inspectNativeArtifact, requireEquivalentNativeRuntime } from './native-artifacts.mjs';
import { inspectDistributionApk } from './distribution.mjs';
import { withPerformanceReinspection } from './performance-reinspection-storage.mjs';

const requireThat = (value, message) => { if (!value) throw Error(message); };
const hash = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
const uuid = value => typeof value === 'string' && /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(value);
const same = (actual, expected, message) => requireThat(isDeepStrictEqual(actual, expected), message);
/** Match controls exactly; allow one 4 KiB usable-RAM step on the owned API 35 emulator. */
export function samePerformanceContext(before, measure) {
  if (!before || !measure || typeof before !== 'object' || typeof measure !== 'object' || Array.isArray(before) || Array.isArray(measure)) return false;
  const { payload: beforePayload, ...left } = before, { payload: measurePayload, ...right } = measure;
  if (isDeepStrictEqual(left, right)) return true;
  const { memTotalBytes: leftMemory, ...leftControls } = left, { memTotalBytes: rightMemory, ...rightControls } = right;
  const ownedEmulator = left.build?.version?.sdk === 35 && left.build?.device === 'emu64x' && left.build?.model === 'Android SDK built for x86_64';
  const pageAligned = value => Number.isSafeInteger(value) && value > 0 && value % 4096 === 0;
  return ownedEmulator && pageAligned(leftMemory) && pageAligned(rightMemory) &&
    Math.abs(leftMemory - rightMemory) <= 4096 && isDeepStrictEqual(leftControls, rightControls);
}

const preparation = [
  { suite: 'dev.codex.mobile.VerticalScenarioTest', test: 'pairingPriorityRecentTailOlderAndBackgroundRecovery', status: 'passed' },
  { suite: 'dev.codex.mobile.PerformancePreparationScenarioTest', test: 'preparedConversationPersistsTheLatestReadingPosition', status: 'passed' },
];

export function requireMeasuredPerformanceMode(row, mode, { apk, tests }, policy) {
  const payload = row?.payload;
  requireThat(['before', 'measure'].includes(mode) && row?.completed === true && row.readingOnly !== true && row.acceptedForDelivery === false && row.mode === mode && row.representativePhysicalPerformance === false && row.originalRuntimeObserved === false, 'Incomplete, producer or falsely representative performance report');
  same(row.diagnosticExceptions, ['EMULATOR'], 'Unexpected performance diagnostic exception');
  requireThat(uuid(row.runId) && payload?.runId === row.runId && payload.benchmarkVersion === policy.benchmarkVersion && hash(row.toolApkSha256) && payload.toolApkSha256 === row.toolApkSha256, 'Missing current native measurement identity');
  requireThat(hash(apk) && hash(tests) && hash(row.featureSourceSha256) && row.producerFeatureSourceSha256 === row.featureSourceSha256 && payload.featureSourceSha256 === row.featureSourceSha256 && row.candidateApkSha256 === apk && payload.candidateApkSha256 === apk && row.instrumentationApkSha256 === tests, 'Performance source or APK differs from the accepted native candidate');
  requireThat(Number.isFinite(row.elapsedMs) && row.elapsedMs > 0 && Number.isFinite(Date.parse(row.startedAt)) && Date.parse(row.completedAt) >= Date.parse(row.startedAt), 'Invalid measurement interval');
  same(row.preparationRecords, preparation, 'Missing unchanged native performance preparation');
  same(row.records, policy.cases.map(test => ({ suite: 'dev.codex.mobile.performance.ConversationBenchmark', test, status: 'passed' })), 'Incomplete native performance methods');
  requireThat(row.artifactEvidence?.kind === 'measured-native-artifacts' && row.artifactEvidence.schema === 1 && row.artifactEvidence.mode === mode && row.artifactEvidence.featureSourceSha256 === row.featureSourceSha256, 'Missing current measured artifact evidence');
  return row.records;
}

export function requirePerformanceCapture(report, capture) {
  requireThat(typeof report.rawDirectory === 'string' && Array.isArray(report.cohorts) && Array.isArray(report.files), 'Missing native capture inventory');
  same(capture, { runId: report.runId, rawDirectory: report.rawDirectory, captures: report.cohorts, files: report.files, featureSourceSha256: report.featureSourceSha256 }, 'Raw capture inventory differs from the completed native report');
  requireThat(report.cohorts.length === report.records.length && report.cohorts.every((cohort, index) =>
    cohort.name === report.records[index].test && cohort.captureFailed === false && cohort.captureFailure === null
    && cohort.instrumentationFailed === false && Array.isArray(cohort.files) && cohort.files.length > 0), 'Failed, reordered or incomplete native capture');
  same(report.cohorts.flatMap(cohort => cohort.files), report.files, 'Global and per-method raw inventories differ');
}

/** Admit the pair, never a producer or an independently asserted passing flag. */
export function requirePerformancePair(reports, current, policy) {
  requireThat(reports && Object.keys(reports).sort().join(',') === 'before,measure', 'Both controlled performance modes are mandatory');
  for (const mode of ['before', 'measure']) {
    const row = reports[mode], payload = row?.payload;
    requireMeasuredPerformanceMode(row, mode, current, policy);
    const inputsCurrent = row.validationInputs === undefined
      ? row.featureSourceSha256 === current.sourceInputs && row.sourceRevision === current.sourceRevision
      : sameValidationInputs(row.validationInputs, current.validationInputs?.performance, 'performance');
    requireThat(inputsCurrent, 'Performance source or APK differs from the accepted native candidate');
    requireThat(hash(row.target?.sha256) && payload.targetApkSha256 === row.target.sha256 && row.target.profileableByShell === true && row.target.debuggable === false && row.distribution.debuggable === false && row.distribution.profileableByShell === false, 'Measurement or shipping APK has the wrong native role');
    for (const key of ['packageName', 'versionCode', 'versionName', 'signerSha256']) same(row.target[key], current.distribution[key], 'Measurement target identity differs from the candidate');
    same(row.distribution, current.distribution, 'Measured shipping metadata differs from the current distribution');
    const artifacts = row.artifactEvidence;
    requirePerformanceConfiguration(artifacts.configuration, { mode, runId: artifacts.buildRunId, policy });
    for (const [name, native, compiler] of [['preview', artifacts.candidate, 'R8'], ['benchmark', artifacts.target, mode === 'before' ? 'D8' : 'R8']]) {
      const expected = artifacts.configuration.artifactOutputs[name];
      requireThat(native?.artifactChecksPassed === true && native.standaloneDeliveryAcceptance === false && native.compiler?.compiler === compiler && native.apkSha256 === expected.apkSha256 && native.mappingSha256 === expected.mappingSha256 && native.compiledConfigurationSha256 === expected.configurationSha256, 'Native compiler or artifact hashes differ from the measured role');
    }
    requireThat(artifacts.candidate.apkSha256 === current.apk && artifacts.target.apkSha256 === row.target.sha256, 'Retained APK differs from the measured native payload');
  }
  requireThat(reports.before.runId !== reports.measure.runId && reports.before.artifactEvidence.buildRunId !== reports.measure.artifactEvidence.buildRunId, 'Controlled modes must have distinct native and build invocations');
  same(reports.before.toolApkSha256, reports.measure.toolApkSha256, 'Controlled modes use different performance tools');
  return true;
}

/** Evidence paths must stay inside their owned cohort, including symlink resolution. */
export function isImpactPerformanceDirectory(directory, mode) {
  const parts = directory.split('/');
  return parts.length === 5 && parts.slice(0, 3).join('/') === '.local/impact-validation/runs' && uuid(parts[3]) && parts[4] === `performance-${mode}-artifacts`;
}

export async function performanceEvidencePath(root, mode, relative, directory = `artifacts/performance-${mode}`) {
  requireThat(['before', 'measure'].includes(mode) && typeof relative === 'string' && !/[\x00-\x1f:]/.test(relative), 'Invalid performance evidence path');
  const parts = relative.replaceAll('\\', '/').split('/');
  const directories = directory.split('/');
  requireThat(directory === `artifacts/performance-${mode}` || isImpactPerformanceDirectory(directory, mode), 'Invalid owned performance cohort');
  requireThat(parts.length > directories.length && parts.slice(0, directories.length).join('/') === directory && parts.every(part => part && part !== '.' && part !== '..'), 'Performance evidence leaves its owned cohort');
  const realRoot = await realpath(root), expectedBoundary = path.join(realRoot, ...directories);
  const boundary = await realpath(expectedBoundary), file = await realpath(path.join(root, ...parts));
  requireThat(boundary === expectedBoundary, 'Performance cohort directory resolves outside its owned location');
  const inside = path.relative(boundary, file);
  requireThat(inside && !inside.startsWith('..' + path.sep) && inside !== '..' && !path.isAbsolute(inside), 'Performance evidence resolves outside its owned cohort');
  requireThat(file === path.join(boundary, ...parts.slice(directories.length)), 'Performance evidence must use ordinary paths');
  return file;
}

async function verifyRetainedPerformanceFile(evidencePath, relative, sha256, message, bytes) {
  const file = await evidencePath(relative), info = await lstat(file);
  requireThat(info.isFile() && info.nlink === 1 && hash(sha256)
    && (bytes === undefined || Number.isSafeInteger(bytes) && bytes > 0 && info.size === bytes)
    && await digest(file) === sha256, message);
  return file;
}

const rawFileChanged = 'Native raw JSON or trace bytes differ from the recorded capture';
const compiledConfigurationPath = artifact => `${artifact.evidenceDirectory}/configuration.txt`;

export async function reinspectRetainedArtifact(evidencePath, previous, { expectedCompiler, outputDirectory, reusable }, inspect = inspectNativeArtifact) {
  const apk = await verifyRetainedPerformanceFile(evidencePath, previous.savedApk, previous.apkSha256, 'Retained performance APK has changed');
  const mapping = expectedCompiler === 'R8' || previous.savedMapping
    ? await verifyRetainedPerformanceFile(evidencePath, previous.savedMapping, previous.mappingSha256, 'Retained R8 mapping has changed')
    : undefined;
  const configuration = mapping ? {
    file: await verifyRetainedPerformanceFile(evidencePath, compiledConfigurationPath(previous), previous.compiledConfigurationSha256, 'Retained compiled configuration has changed'),
    sha256: previous.compiledConfigurationSha256,
  } : undefined;
  const canReuse = reusable?.compiler?.compiler === expectedCompiler && ['apkSha256', 'mappingSha256', 'compiledConfigurationSha256'].every(key => reusable[key] === previous[key]);
  const fresh = canReuse ? reusable : await inspect(apk, { expectedCompiler, mapping, configuration, outputDirectory });
  const semantic = ({ evidenceDirectory, savedApk, savedMapping, ...value }) => value;
  same(semantic(fresh), semantic(previous), 'Retained native artifact reinspection differs from its original evidence');
  return { apk, fresh };
}

export async function verifyRetainedPerformanceBytes(root, report, directory) {
  const evidencePath = relative => performanceEvidencePath(root, report.mode, relative, directory);
  const artifacts = report.artifactEvidence;
  for (const file of report.files) {
    requireThat(Number.isSafeInteger(file.bytes) && file.bytes > 0, rawFileChanged);
    await verifyRetainedPerformanceFile(evidencePath, `${report.rawDirectory}/${file.name}`, file.sha256, rawFileChanged, file.bytes);
  }
  await verifyRetainedPerformanceFile(evidencePath, report.savedToolApk, report.toolApkSha256, 'Retained performance tool APK has changed');
  await verifyRetainedPerformanceFile(evidencePath, artifacts.savedConfiguration, artifacts.configurationSha256, 'Retained Gradle configuration has changed');
  for (const role of ['candidate', 'target']) {
    const artifact = artifacts[role];
    requireThat(artifact, 'Missing retained performance APK evidence');
    await verifyRetainedPerformanceFile(evidencePath, artifact.savedApk, artifact.apkSha256, 'Retained performance APK has changed');
    if (role === 'candidate' || report.mode === 'measure') {
      await verifyRetainedPerformanceFile(evidencePath, artifact.savedMapping, artifact.mappingSha256, 'Retained R8 mapping has changed');
      await verifyRetainedPerformanceFile(evidencePath, compiledConfigurationPath(artifact), artifact.compiledConfigurationSha256, 'Retained compiled configuration has changed');
    }
  }
}

export async function inspectPerformanceRaw(root, report, policy, { directory = `artifacts/performance-${report.mode}`, capture } = {}) {
  const { mode } = report;
  const evidencePath = relative => performanceEvidencePath(root, mode, relative, directory);
  const readText = async name => readFile(await evidencePath(`${directory}/${name}`), 'utf8');
  const raw = await evidencePath(report.rawDirectory);
  requireThat(path.basename(raw) === `raw-${report.runId}`, 'Raw capture belongs to a different native invocation');
  requirePerformanceCapture(report, capture ?? JSON.parse(await readText('performance-capture.json')));
  const scope = JSON.parse(await readText('adb-scope.json'));
  requireThat(scope.passed === true && scope.serial === 'emulator-5580' && scope.automaticDiscovery === false, 'Missing owned emulator scope');
  requireThat(Array.isArray(report.cohorts) && report.cohorts.length === policy.cases.length, 'Incomplete raw native capture cohorts');
  const measurements = []; let combined = '';
  for (const [index, name] of policy.cases.entries()) {
    const cohort = report.cohorts[index];
    requireThat(cohort.name === name, 'Reordered native capture');
    const output = await readText(`${name}-instrumentation.txt`);
    requirePerformanceMethods(output, 'ConversationBenchmark', [name]); combined += output + '\n';
    // Validate inventory/name semantics before joining or reading any raw path.
    const json = cohort.files.filter(file => typeof file.name === 'string' && file.name.endsWith('.json'));
    requireThat(json.length === 1 && new RegExp(`^${name}/[A-Za-z0-9_.-]+\\.json$`).test(json[0].name), 'Missing exact per-method native JSON');
    const data = JSON.parse(await readFile(await evidencePath(report.rawDirectory + '/' + json[0].name), 'utf8'));
    measurements.push(inspectBenchmarkCase(data, { name, policy, payload: report.payload }, cohort.files));
    for (const file of cohort.files) {
      requireThat(Number.isSafeInteger(file.bytes) && file.bytes > 0, rawFileChanged);
      await verifyRetainedPerformanceFile(evidencePath, `${report.rawDirectory}/${file.name}`, file.sha256, rawFileChanged, file.bytes);
    }
  }
  same(await readText('performance-instrumentation.txt'), combined, 'Combined native method output differs from individual invocations');
  const actual = [];
  for (const entry of await readdir(raw, { withFileTypes: true })) {
    requireThat(entry.isDirectory() && policy.cases.includes(entry.name), 'Unexpected raw performance directory');
    for (const file of await readdir(path.join(raw, entry.name), { withFileTypes: true })) {
      requireThat(file.isFile(), 'Unexpected non-file raw performance output'); actual.push(`${entry.name}/${file.name}`);
    }
  }
  same(actual.sort(), report.files.map(file => file.name).sort(), 'Raw capture omits or adds files');
  same(measurements, report.measurements, 'Stored measurement summary differs from the actual native samples');
  const prepOutputs = await Promise.all(preparation.map(row => readText(row.suite.split('.').at(-1) + '.txt')));
  requireThat(prepOutputs.every(output => /(?:^|\r?\n)OK \(1 test\)(?:\r?\n|$)/.test(output) && !/FAILURES!!!|INSTRUMENTATION_FAILED/.test(output)), 'Native preparation output is incomplete or failed');
  const prepOutput = prepOutputs.join('\n');
  same(instrumentationEvidence(prepOutput), preparation, 'Raw preparation output differs from accepted native methods');
  return measurements;
}

export async function checkPerformanceDelivery(root, current, cohorts) {
  const policy = JSON.parse(await readFile(path.join(root, 'contracts/performance-policy.json'), 'utf8'));
  const reports = cohorts
    ? { before: cohorts.before.report, measure: cohorts.measure.report }
    : Object.fromEntries(await Promise.all(['before', 'measure'].map(async mode => [mode, JSON.parse(await readFile(path.join(root, 'artifacts', `performance-${mode}`, 'result.json'), 'utf8'))])));
  requirePerformancePair(reports, current, policy);
  return withPerformanceReinspection(root, async scratch => {
    const measurements = {};
    let candidateInspection;
    for (const mode of ['before', 'measure']) {
      const row = reports[mode], artifacts = row.artifactEvidence;
      const cohort = cohorts?.[mode], evidencePath = relative => performanceEvidencePath(root, mode, relative, cohort?.directory);
      measurements[mode] = await inspectPerformanceRaw(root, row, policy, cohort);
      const tool = await evidencePath(row.savedToolApk);
      requireThat(await digest(tool) === row.toolApkSha256, 'Retained performance tool APK has changed');
      const configuration = await evidencePath(artifacts.savedConfiguration);
      requireThat(await digest(configuration) === artifacts.configurationSha256, 'Retained Gradle configuration has changed');
      same(JSON.parse(await readFile(configuration, 'utf8')), artifacts.configuration, 'Retained Gradle configuration differs from its report');
      const checked = {};
      for (const role of ['candidate', 'target']) {
        const { apk, fresh } = await reinspectRetainedArtifact(evidencePath, artifacts[role], {
          expectedCompiler: role === 'candidate' || mode === 'measure' ? 'R8' : 'D8',
          outputDirectory: path.join(scratch, mode, role),
          reusable: role === 'candidate' ? candidateInspection : undefined,
        });
        if (role === 'candidate') candidateInspection = fresh;
        checked[role] = fresh;
        const distribution = await inspectDistributionApk(apk, { allowShellProfiling: role === 'target' });
        same(distribution, role === 'candidate' ? current.distribution : row.target, 'Retained installed metadata differs from the measured APK');
      }
      if (mode === 'measure') requireEquivalentNativeRuntime(checked.candidate, checked.target);
    }
    for (let index = 0; index < policy.cases.length; index++) {
      requireThat(samePerformanceContext(measurements.before[index].context, measurements.measure[index].context), 'Controlled modes use different device/runtime contexts');
    }
    requireThat(await featureSourceDigest(root) === current.sourceInputs, 'Feature inputs changed during performance delivery admission');
    return { passed: true, candidateApkSha256: current.apk, featureSourceSha256: current.sourceInputs, representativePhysicalPerformance: false, modes: ['before', 'measure'], measurements, runIds: { before: reports.before.runId, measure: reports.measure.runId } };
  });
}
