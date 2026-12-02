import { createHash, randomUUID } from 'node:crypto';
import { mkdir, readFile, readdir, writeFile, mkdtemp, copyFile, unlink, rmdir } from 'node:fs/promises';
import { constants } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { root, exists } from './bootstrap.mjs';
import { featureSourceDigest, instrumentationEvidence } from './feature-baseline.mjs';
import { inspectDistributionApk, distributionPaths } from './distribution.mjs';
import { inspectBenchmarkCase } from './performance-evidence.mjs';

const performanceFlags = new Set(['--performance-only', '--collect-baseline', '--measure-unoptimized', '--check-reading']);
export function parsePerformanceMode(args) {
  if (!Array.isArray(args) || !args.includes('--performance-only') || new Set(args).size !== args.length || args.some(value => !performanceFlags.has(value)) || args.includes('--collect-baseline') && args.length !== 2) throw Error('Performance uses only the isolated emulator. Use --collect-baseline alone, or optionally pair --check-reading with --measure-unoptimized.');
  if (args.includes('--collect-baseline')) return 'profile';
  return args.includes('--measure-unoptimized') ? 'before' : 'measure';
}

export function requirePerformanceMethods(output, className, names) {
  const records = instrumentationEvidence(output);
  if (!new RegExp(`(?:^|\\r?\\n)OK \\(${names.length} test${names.length === 1 ? '' : 's'}\\)(?:\\r?\\n|$)`).test(output) || /FAILURES!!!|INSTRUMENTATION_FAILED/.test(output) || records.length !== names.length || records.some(row => row.suite !== `dev.codex.mobile.performance.${className}` || row.status !== 'passed') || JSON.stringify(records.map(row => row.test).sort()) !== JSON.stringify([...names].sort())) throw Error('Performance instrumentation is incomplete, failed, duplicated or skipped.');
  return records;
}

export async function runPerformanceCases({ className, names, execute, capture, validate = () => {}, timeoutMs = 600000 }) {
  if (!['ConversationBenchmark', 'ConversationProfile'].includes(className) || !Array.isArray(names) || !names.length || new Set(names).size !== names.length || names.some(name => !/^[A-Za-z]+$/.test(name))) throw Error('Expected distinct named performance methods.');
  if (timeoutMs !== (className === 'ConversationProfile' ? 1200000 : 600000)) throw Error('Performance method host budget differs from its measured or profile-collection policy.');
  const records = [], cohorts = [];
  for (const name of names) {
    let output, failure;
    try { output = await execute(`dev.codex.mobile.performance.${className}#${name}`, timeoutMs); }
    catch (error) { output = error.output ?? ''; failure = error; }
    // Capture before validation, including transport failures. A later invocation
    // clears AndroidX's output directory, so each method needs its own raw copy.
    const cohort = await capture(name, output, failure); cohorts.push(cohort);
    if (failure) throw failure;
    records.push(...requirePerformanceMethods(output, className, [name]));
    await validate(cohort, { name, output });
  }
  return { records, cohorts };
}

export function collectedApplicationProfiles(files, kotlinModuleName = 'codex_mobile') {
  if (typeof kotlinModuleName !== 'string' || !/^[A-Za-z][A-Za-z0-9_]*$/.test(kotlinModuleName)) throw Error('Expected a stable main Kotlin module name.');
  const rules = suffix => [...new Set(files.filter(file => file.name.endsWith(suffix)).flatMap(file => file.text.split(/\r?\n/)).filter(line => line && !line.startsWith('#')))].sort();
  const startup = rules('-startup-prof.txt'), reading = rules('-baseline-prof.txt');
  if (!startup.length || !reading.length || [...startup, ...reading].some(line => !/^[HSP]*Ldev\/codex\/mobile\//.test(line) || line.includes('Ldev/codex/mobile/performance/') || /[\r\n\0*]/.test(line))) throw Error('Actual startup and reading application rules are required; library-only, wildcard or producer rules cannot replace them.');
  if (!startup.some(line => line.includes('MainActivity')) || !reading.some(line => line.includes('ChatTimeline') || line.includes('ChatMessage'))) throw Error('Collected profile omits application startup or conversation rendering.');
  if ([...startup, ...reading].some(line => { const module = /->write\$Self\$([^;(]+)\(/.exec(line)?.[1]; return module && module !== kotlinModuleName; })) throw Error('Collected serializer rules use a different Kotlin module from the shipping app; collect again without rewriting native descriptors.');
  return { baseline: [...new Set([...startup, ...reading])].sort().join('\n') + '\n', startup: startup.join('\n') + '\n', startupRules: startup.length, readingRules: reading.length };
}

const digest = bytes => createHash('sha256').update(bytes).digest('hex');
export async function capturePerformanceFiles({ directory, adbText }) {
  // Native Windows ADB appends /./ to a directory pull and fails near MAX_PATH.
  // Node's filesystem supports the deeper permanent evidence paths. Stage only
  // synthetic benchmark outputs under a unique short temp directory, then copy.
  const stagingBase = path.resolve(tmpdir()), staging = await mkdtemp(path.join(stagingBase, 'cm-perf-'));
  try {
    adbText(['pull', '/sdcard/Android/media/dev.codex.mobile.performance/.', staging], 60000);
    const files = [];
    for (const entry of await readdir(staging, { withFileTypes: true })) {
      if (!entry.isFile() || entry.isSymbolicLink()) throw Error('Unexpected non-file in native performance output.');
      const name = entry.name, destination = path.join(directory, name);
      await copyFile(path.join(staging, name), destination, constants.COPYFILE_EXCL);
      const bytes = await readFile(destination);
      files.push({ name, sha256: digest(bytes), bytes: bytes.length, ...(name.endsWith('.txt') ? { text: bytes.toString('utf8') } : {}) });
    }
    return files;
  } finally {
    // No recursive deletion: only flat files below this exact mkdtemp owner.
    if (path.dirname(path.resolve(staging)) !== stagingBase || !path.basename(staging).startsWith('cm-perf-')) throw Error('Unsafe performance staging cleanup boundary.');
    for (const entry of await readdir(staging, { withFileTypes: true })) {
      if (!entry.isFile() && !entry.isSymbolicLink()) throw Error('Unexpected staging directory; preserve it for inspection.');
      await unlink(path.join(staging, entry.name));
    }
    await rmdir(staging);
  }
}
export async function runAndroidPerformance({ mode, out, env, adbText, buildEvidence, artifactEvidence, preparationRecords, readingOnly = false }) {
  const preparationIds = ['dev.codex.mobile.VerticalScenarioTest/pairingPriorityRecentTailOlderAndBackgroundRecovery', 'dev.codex.mobile.PerformancePreparationScenarioTest/preparedConversationPersistsTheLatestReadingPosition'].sort();
  if (!Array.isArray(preparationRecords) || preparationRecords.length !== preparationIds.length || preparationRecords.some(row => row.status !== 'passed') || JSON.stringify(preparationRecords.map(row => `${row.suite}/${row.test}`).sort()) !== JSON.stringify(preparationIds)) throw Error('Actual authenticated native preparation and durable reading-position evidence are required.');
  const scope = JSON.parse(await readFile(path.join(out, 'adb-scope.json'), 'utf8'));
  if (!scope.passed || scope.serial !== 'emulator-5580' || scope.automaticDiscovery !== false || adbText(['shell', 'getprop', 'ro.kernel.qemu']).trim() !== '1') throw Error('Performance requires the verified test-owned emulator transport.');
  const policy = JSON.parse(await readFile(path.join(root, 'contracts/performance-policy.json'), 'utf8'));
  const variant = mode === 'profile' ? 'profile' : 'benchmark';
  const toolApk = path.join(root, `apps/android/performance/build/outputs/apk/${variant}/performance-${variant}.apk`);
  const targetApk = path.join(root, `apps/android/app/build/outputs/apk/${variant}/app-${variant}.apk`);
  const target = await inspectDistributionApk(targetApk, { env, allowShellProfiling: true });
  if (!target.profileableByShell) throw Error('The performance target must actually permit shell profiling.');
  if (target.signerSha256 !== buildEvidence.distribution.signerSha256) throw Error('Performance target would lose the prepared signing identity.');
  if (artifactEvidence?.mode !== mode || artifactEvidence.featureSourceSha256 !== buildEvidence.featureSourceSha256 || artifactEvidence.kind !== (mode === 'profile' ? 'profile-producer-configuration' : 'measured-native-artifacts') || mode !== 'profile' && (artifactEvidence.candidate?.apkSha256 !== buildEvidence.candidateApkSha256 || artifactEvidence.target?.apkSha256 !== target.sha256)) throw Error('Current resolved compiler/configuration/profile evidence is required before performance execution.');
  if (mode === 'measure' && (!await exists(path.join(root, 'apps/android/app/src/main/baseline-prof.txt')) || !await exists(path.join(root, 'apps/android/app/build/outputs/mapping/preview/mapping.txt')))) throw Error('Optimized measurement requires generated application rules and current R8 mapping first.');
  adbText(['install', '-r', '-t', targetApk], 60000);
  adbText(['install', '-r', '-t', toolApk], 60000);
  adbText(['shell', 'pm', 'clear', 'dev.codex.mobile.performance']);
  const className = mode === 'profile' ? 'ConversationProfile' : 'ConversationBenchmark';
  // EMULATOR is the only permitted diagnostic exception. Debuggable/profileable,
  // battery, thermal and all other framework failures remain real failures.
  const started = Date.now(), runId = randomUUID(), toolApkSha256 = digest(await readFile(toolApk));
  const savedToolApk = path.join(out, `tool-${runId}.apk`);
  await copyFile(toolApk, savedToolApk, constants.COPYFILE_EXCL);
  if (digest(await readFile(savedToolApk)) !== toolApkSha256) throw Error('Retained performance tool differs from the measured APK.');
  const payload = { runId, featureSourceSha256: buildEvidence.featureSourceSha256, candidateApkSha256: buildEvidence.candidateApkSha256, targetApkSha256: target.sha256, toolApkSha256, benchmarkVersion: policy.benchmarkVersion };
  const raw = path.join(out, `raw-${runId}`); await mkdir(raw);
  const names = readingOnly ? ['scrollBaseline'] : mode === 'profile' ? ['startup', 'reading'] : policy.cases;
  const files = [], captures = [], measurements = []; let combinedOutput = '';
  await writeFile(path.join(out, 'performance-instrumentation.txt'), combinedOutput);
  const saveCapture = () => writeFile(path.join(out, 'performance-capture.json'), JSON.stringify({ runId, rawDirectory: path.relative(root, raw), captures, files: files.map(({ text, ...metadata }) => metadata), featureSourceSha256: buildEvidence.featureSourceSha256 }, null, 2));
  await saveCapture();
  // Profile generation may repeat the shared reading journey fifteen times to
  // stabilize coverage. Its collection budget is distinct from measured-method
  // and application latency budgets; iterations/assertions remain unchanged.
  const { records, cohorts } = await runPerformanceCases({ className, names, timeoutMs: mode === 'profile' ? policy.profileMethodTimeoutMs : 600000,
    execute: (selection, timeout) => {
      console.log(`Measuring ${selection} with a separate ${timeout} ms host bound.`);
      return adbText(['shell', 'am', 'instrument', '-w', '-r', '-e', 'class', selection,
        ...Object.entries(payload).flatMap(([key, value]) => ['-e', `androidx.benchmark.output.payload.${key}`, value]),
        ...(mode === 'profile' ? [] : ['-e', 'androidx.benchmark.suppressErrors', 'EMULATOR']),
        'dev.codex.mobile.performance/androidx.test.runner.AndroidJUnitRunner'], timeout);
    },
    capture: async (name, output, instrumentationFailure) => {
      combinedOutput += output + '\n';
      await writeFile(path.join(out, 'performance-instrumentation.txt'), combinedOutput);
      await writeFile(path.join(out, `${name}-instrumentation.txt`), output);
      const directory = path.join(raw, name); await mkdir(directory);
      const caseFiles = []; let captureFailed = false, captureFailure = null;
      try {
        caseFiles.push(...(await capturePerformanceFiles({ directory, adbText })).map(file => ({ ...file, name: `${name}/${file.name}` })));
      } catch (error) { captureFailed = true; captureFailure = { ...(error.transport ?? { code: error.code ?? 'CAPTURE_FAILED' }), message: error.message, ...(error.diagnosticStderr ? { stderr: error.diagnosticStderr } : {}) }; }
      files.push(...caseFiles);
      const cohort = { name, captureFailed, captureFailure, instrumentationFailed: Boolean(instrumentationFailure), files: caseFiles.map(({ text, ...metadata }) => metadata) };
      captures.push(cohort);
      await saveCapture();
      if (captureFailed && !instrumentationFailure) throw Error('Native performance output capture is incomplete.');
      return cohort;
    },
    validate: async (cohort, { name }) => {
      if (mode === 'profile') return;
      const json = cohort.files.filter(file => file.name.endsWith('.json'));
      if (json.length !== 1) throw Error('Each measured method requires its own actual JSON output.');
      measurements.push(inspectBenchmarkCase(JSON.parse(await readFile(path.join(raw, json[0].name), 'utf8')), { name, policy, payload }, cohort.files));
    },
  });
  if (mode !== 'profile' && (!files.some(file => file.name.endsWith('.json')) || !files.some(file => file.name.endsWith('.perfetto-trace')))) {
    throw Error('Native performance JSON and traces are required.');
  }
  if (await featureSourceDigest(root) !== buildEvidence.featureSourceSha256) throw Error('Performance inputs changed during native execution.');
  for (const [file, expected] of [[targetApk, target.sha256], [toolApk, toolApkSha256], [path.join(root, distributionPaths.apk), buildEvidence.candidateApkSha256]]) if (digest(await readFile(file)) !== expected) throw Error('A performance/candidate APK changed during native execution.');
  const result = { completed: !readingOnly, readingOnly, acceptedForDelivery: false, runId, payload, measurements, mode, scope: 'Test-owned API 35 x86_64 emulator diagnostic; not representative physical-device speed, original UI or full functional acceptance', representativePhysicalPerformance: false, diagnosticExceptions: mode === 'profile' ? [] : ['EMULATOR'], startedAt: new Date(started).toISOString(), completedAt: new Date().toISOString(), elapsedMs: Date.now() - started, target, toolApkSha256, records, rawDirectory: path.relative(root, raw), files: files.map(({ text, ...metadata }) => metadata), producerFeatureSourceSha256: buildEvidence.featureSourceSha256, ...buildEvidence };
  result.cohorts = cohorts;
  result.preparationRecords = preparationRecords;
  result.artifactEvidence = artifactEvidence;
  result.savedToolApk = path.relative(root, savedToolApk);
  if (mode === 'profile') {
    const profiles = collectedApplicationProfiles(files, policy.kotlinModuleName);
    await writeFile(path.join(root, 'apps/android/app/src/main/baseline-prof.txt'), profiles.baseline);
    await writeFile(path.join(root, 'apps/android/app/src/main/startup-prof.txt'), profiles.startup);
    result.generatedProfiles = { baselineSha256: digest(profiles.baseline), startupSha256: digest(profiles.startup), startupRules: profiles.startupRules, readingRules: profiles.readingRules, kotlinModuleName: policy.kotlinModuleName };
    result.featureSourceSha256 = await featureSourceDigest(root);
  }
  await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
  return result;
}
