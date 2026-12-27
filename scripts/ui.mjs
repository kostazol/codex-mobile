import { spawn, spawnSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { mkdir, readFile, writeFile, open, stat, unlink, rmdir } from 'node:fs/promises';
import { createWriteStream } from 'node:fs';
import path from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { environment, exists, root, run, win } from './bootstrap.mjs';
import { validationInputs } from './validation-inputs.mjs';
import { loadFeatureBaseline, featureDigest, featureSourceDigest, requireFeatureEvidence, instrumentationEvidence, uiFeatureProfile } from './feature-inventory.mjs';
import { distributionPaths, inspectDistributionApk } from './distribution.mjs';
import { advanceCSharpAcceptanceRateWindow, prepareCSharpAcceptanceHost, startCSharpAcceptanceHost, stopCSharpAcceptanceHost } from './server-acceptance.mjs';
import { runSelectedNative } from './impact-native.mjs';
import { parsePerformanceMode, runAndroidPerformance } from './android-performance.mjs';
import { inspectPerformanceArtifacts } from './performance-artifacts.mjs';
import { createNativeFixture } from './native-fixture-storage.mjs';
import { gradleInvocation } from './impact-command.mjs';
import { androidEmulatorCores as emulatorCores, androidEmulatorRenderer as renderer, assertOwnedAndroidDevice, ownedAdbConnection, ownedAdbEnvironment, ownedAndroidSerial, startOwnedAndroidEmulator } from './owned-android-emulator.mjs';
import { requestSharedNativeTransport, sharedNativeStage, watchSharedNativeAbort } from './shared-native-emulator.mjs';

const args = process.argv.slice(2);
const pushLiveOnly = args.includes('--push-live-only');
if (pushLiveOnly && args.includes('--serial')) throw Error('Live FCM diagnostics require the isolated test-owned emulator. Omit --serial.');
const env = await environment();
const impactArg=args.indexOf('--impact-selection');
let impactSelection=null;
if(impactArg>=0){
 if(!args[impactArg+1]||args.includes('--serial')||args.some(x=>x.endsWith('-only')))throw Error('Impact selection uses only an owned emulator and one fixture.');
 const value=JSON.parse(await readFile(path.resolve(args[impactArg+1]),'utf8'));
 if(value.schema!==1||!Array.isArray(value.tests)||!value.tests.length)throw Error('Missing impact native selection');
 const {nativeSelection}=await import('./impact-selectors.mjs');
 impactSelection=await nativeSelection(root,value.tests.map(x=>x.id));
}
const preparedApk=args.includes('--prepared-apk');
const evidenceArg=args.indexOf('--evidence-dir');
const ciFunctional = args.includes('--ci-functional');
if (ciFunctional && process.env.GITHUB_ACTIONS !== 'true') throw Error('CI functional mode is only available in GitHub Actions.');
const performanceOnly = args.includes('--performance-only');
const preparedPerformance = performanceOnly && preparedApk && evidenceArg >= 0;
const performanceArgs = preparedPerformance
  ? args.filter((_, index) => index !== args.indexOf('--prepared-apk') && index !== evidenceArg && index !== evidenceArg + 1)
  : args;
const performanceMode = performanceOnly ? parsePerformanceMode(performanceArgs) : null;
const performanceReadingOnly = args.includes('--check-reading');
const performanceOutput = performanceReadingOnly ? 'reading' + (performanceMode === 'before' ? '-before' : '') : performanceMode;
if (performanceReadingOnly && !performanceOnly) throw Error('Reading synchronization diagnostics require --performance-only.');
if (preparedPerformance && (performanceReadingOnly || performanceMode === 'profile')) throw Error('Prepared performance is reserved for the two validation cohorts.');
const performanceBuildRunId = performanceOnly ? randomUUID() : null;
const distributionOnly = args.includes('--distribution-only');
const queueLayoutOnly = args.includes('--queue-layout-only');
const dictationOnly = args.includes('--dictation-only');
const dictationLocaleOnly = args.includes('--dictation-locale-only');
const timelineOnly = args.includes('--timeline-only');
const waveformOnly = args.includes('--waveform-only');
const sessionStatusOnly = args.includes('--session-status-only');
const lazyHistoryOnly = args.includes('--lazy-history-only');
const projectCreateOnly = args.includes('--project-create-only');
const confirmationOnly = args.includes('--pending-confirmation-only');
const viewedImageOnly = args.includes('--viewed-image-only');
const historyReferenceOnly = args.includes('--history-reference-only');
const navigationOnly = args.includes('--navigation-only');
const pushOnly = args.includes('--push-only');
const questionHistoryOnly = args.includes('--question-history-only');
const questionAnswerOnly = args.includes('--question-answer-only');
const attachmentsOnly = args.includes('--attachments-only');
const composerSendOnly = args.includes('--composer-send-only');
const storageRecoveryOnly = args.includes('--storage-recovery-only');
const composerReferenceOnly = args.includes('--composer-reference-only');
const desktopLaunchOnly = args.includes('--desktop-launch-only');
const csharpServer = projectCreateOnly || pushLiveOnly || args.includes('--csharp-server');
if (pushLiveOnly && process.env.GITHUB_ACTIONS === 'true') throw Error('Live push diagnostics are local only; hosted CI must use synthetic sources.');
const featureProfile = impactSelection ? null : uiFeatureProfile(args);
const legacyOut = path.join(root, impactSelection ? 'artifacts/ui-impact' : desktopLaunchOnly ? 'artifacts/ui-desktop-launch' : performanceOnly ? 'artifacts/performance-' + performanceOutput : dictationLocaleOnly ? 'artifacts/ui-dictation-locale' : storageRecoveryOnly ? 'artifacts/ui-storage-recovery' : distributionOnly ? 'artifacts/ui-distribution' : projectCreateOnly ? 'artifacts/ui-project-create' : confirmationOnly ? 'artifacts/ui-pending-confirmation' : lazyHistoryOnly ? 'artifacts/ui-lazy-history' : waveformOnly ? 'artifacts/ui-waveform' : sessionStatusOnly ? 'artifacts/ui-session-status' : viewedImageOnly ? 'artifacts/ui-viewed-image' : questionAnswerOnly ? 'artifacts/ui-question-answer' : questionHistoryOnly ? 'artifacts/ui-question-history' : pushLiveOnly ? 'artifacts/ui-push-live' : pushOnly ? 'artifacts/ui-push' : navigationOnly ? 'artifacts/ui-navigation' : historyReferenceOnly ? 'artifacts/ui-history-reference' : composerSendOnly ? 'artifacts/ui-composer-send' : composerReferenceOnly ? 'artifacts/ui-composer-reference' : queueLayoutOnly ? 'artifacts/ui-queue-layout' : dictationOnly ? 'artifacts/ui-dictation' : timelineOnly ? 'artifacts/ui-timeline' : attachmentsOnly ? 'artifacts/ui-attachments' : 'artifacts/ui');
const out=evidenceArg<0?(csharpServer?path.join(path.dirname(legacyOut),'csharp-'+path.basename(legacyOut)):legacyOut):await (await import('./impact-artifacts.mjs')).ownedNativeEvidenceDirectory(root,args[evidenceArg+1]);
if (preparedPerformance) {
  if (path.basename(out) !== `performance-${performanceMode}-artifacts`) throw Error('Prepared performance requires its exact owned cohort directory.');
  await (await import('./impact-acceptance-host.mjs')).assertOwnedRun(root, path.dirname(out), process.ppid, true);
}
const sharedStage = await sharedNativeStage(root, out, args);
await mkdir(out,{recursive:true});
await unlink(path.join(out, 'adb-scope.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
await unlink(path.join(out, 'feature-regressions.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: false, status: 'running', startedAt: new Date().toISOString() }, null, 2));
const adb = path.join(env.ANDROID_HOME, 'platform-tools', win ? 'adb.exe' : 'adb');
const serialArg = args.indexOf('--serial');
if (distributionOnly && serialArg >= 0) throw Error('Distribution diagnostics use only the isolated test-owned emulator.');
const upgradeArg = args.indexOf('--upgrade-from');
const upgradeApk = upgradeArg >= 0 ? path.resolve(args[upgradeArg + 1] || '') : undefined;
const upgradeFixture = Boolean(impactSelection && csharpServer && upgradeApk);
if (composerSendOnly && (serialArg >= 0 || upgradeApk)) throw Error('Composer send diagnostics use only the current APK, production shared queue and test-owned emulator.');
if (storageRecoveryOnly && (serialArg >= 0 || upgradeApk)) throw Error('Storage recovery diagnostics use only the current APK, production claim path and test-owned emulator.');
if (distributionOnly && upgradeApk) throw Error('Use the full suite for signed distribution upgrades.');
if (dictationLocaleOnly && (serialArg >= 0 || upgradeApk)) throw Error('Dictation locale diagnostics use only the current APK and isolated test-owned emulator.');
const baselineTestArg = args.indexOf('--baseline-test-apk');
const baselineTestApk = baselineTestArg >= 0 ? path.resolve(args[baselineTestArg + 1] || '') : undefined;
if (questionAnswerOnly && (serialArg >= 0 || upgradeApk)) throw Error('Question-answer diagnostics use only the current APK and test-owned emulator.');
if (baselineTestApk && (!upgradeApk || !args[baselineTestArg + 1] || !await exists(baselineTestApk))) throw new Error('--baseline-test-apk requires --upgrade-from and an existing matching instrumentation APK.');
const modernBaseline = args.includes('--baseline-modern-ui');
if (queueLayoutOnly && upgradeApk) throw new Error('Queue layout diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (timelineOnly && upgradeApk) throw new Error('Timeline diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (waveformOnly && upgradeApk) throw new Error('Waveform diagnostics use the current APK; run signed upgrades separately.');
if (sessionStatusOnly && upgradeApk && serialArg >= 0) throw new Error('Status upgrade diagnostics use only the isolated test-owned emulator.');
if (lazyHistoryOnly && serialArg >= 0) throw new Error('Lazy history diagnostics use only the isolated test-owned emulator.');
if (projectCreateOnly && serialArg >= 0) throw new Error('Project creation diagnostics use only the isolated test-owned emulator.');
if (confirmationOnly && (serialArg >= 0 || upgradeApk)) throw new Error('Pending confirmation diagnostics use only the current APK and isolated test-owned emulator.');
if (viewedImageOnly && upgradeApk) throw new Error('Viewed image diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (attachmentsOnly && upgradeApk) throw new Error('Attachment diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (composerReferenceOnly && upgradeApk) throw new Error('Composer reference diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (historyReferenceOnly && upgradeApk) throw new Error('History reference diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (navigationOnly && upgradeApk) throw new Error('Navigation diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (pushOnly && upgradeApk) throw new Error('Push diagnostics use the current APK; run the full suite separately for signed upgrades.');
if (questionHistoryOnly && upgradeApk) throw new Error('Question history diagnostics use the current APK; run the signed upgrade separately.');
if (pushLiveOnly && upgradeApk) throw new Error('Live FCM diagnostics use the current APK and a configured Bridge fixture.');
if (waveformOnly && serialArg >= 0) throw new Error('Long waveform diagnostics require the test-owned no-audio emulator; never clear a paired phone.');
if (upgradeApk && (!args[upgradeArg + 1] || !await exists(upgradeApk))) throw new Error('--upgrade-from requires an existing signed baseline APK.');
const serial = serialArg >= 0 ? args[serialArg + 1] : ownedAndroidSerial;
if (!serial) throw new Error('--serial requires an existing emulator/device identifier.');
let ownedEmulator, sharedScope, backend, csharpRuntime;
let reverseInstalled = false;
let backendIsCSharp = false;
let backendAdmin;
let nativeFixture;
const instrumentationOutputs = [];
const instrumentationFiles = [];
let buildEvidence;
let performanceArtifacts;
let adbConnection = [];
const packageName = 'dev.codex.mobile.debug';
const featureBaseline = await loadFeatureBaseline(root);
const featureRecords = [];
const interruption = new AbortController();
const interrupt = signal => interruption.abort(Error(`UI validation interrupted by ${signal}`));
function adbText(args, timeout) {
  interruption.signal.throwIfAborted();
  return runAdb(args, timeout);
}
function runAdb(args, timeout = 30000) {
  if (serialArg < 0 && !adbConnection.length) throw Error('No owned ADB transport is available; do not start the default server during pre-device failure recovery.');
  const result = spawnSync(adb, [...adbConnection, '-s', serial, ...args], { encoding: 'utf8', env, windowsHide: true, timeout });
  if (result.status !== 0) {
    const failure = new Error(`ADB ${args[0]} failed (${result.error?.code || result.signal || result.status}): ${(result.stderr || result.error?.message || '').replaceAll(enrollmentSecret || '__unused__', '[redacted]').slice(0, 300)}`);
    failure.output = result.stdout || '';
    failure.diagnosticStderr = (result.stderr || '').replaceAll(enrollmentSecret || '__unused__', '[redacted]').slice(0, 2048);
    // Do not retain arguments: an instrumentation enrollment flag can be secret.
    failure.transport = { status: result.status, signal: result.signal, code: result.error?.code ?? null, timeoutMs: timeout };
    throw failure;
  }
  return result.stdout;
}
function detachSharedNativeDevice() {
  if (!sharedScope) return;
  sharedScope = null;
  try {
    runAdb(['shell', 'am', 'force-stop', packageName]);
    runAdb(['shell', 'am', 'force-stop', packageName + '.test']);
  } finally {
    if (reverseInstalled) {
      reverseInstalled = false;
      runAdb(['reverse', '--remove', 'tcp:8788']);
    }
  }
}
async function checkWithoutFixtureTransport(check) {
  adbText(['reverse', '--remove', 'tcp:8788']);
  reverseInstalled = false;
  try {
    return await check();
  } finally {
    if (!interruption.signal.aborted) {
      adbText(['reverse', 'tcp:8788', 'tcp:8788']);
      reverseInstalled = true;
    }
  }
}
function gradle(tasks) {
  interruption.signal.throwIfAborted();
  const cwd = path.join(root, 'apps/android');
  const [command, flags] = gradleInvocation(tasks, env);
  run(command, flags, { cwd, env });
}
// A selected method may be followed immediately by a baseline restore.
const scenarioFrames = new Map([
  ['ComposerPredictionScenarioTest#sendsSuggestionFromTheCardWithThePreviousTurnSettings', ['composer-suggestion-single.png']],
  ['ComposerPredictionScenarioTest#suggestionScrollsWithTheReplyAndRemainsAvailableAtTheEnd', ['composer-suggestion-compact.png']],
  ['ComposerPredictionScenarioTest#suggestionArrivalPreservesTheCurrentReadingPosition', ['composer-suggestion-loading.png']],
  ['QuickServerPickerLayoutScenarioTest#russianPickerKeepsCompactRowsAndCollapsibleLocalDates',
    ['quick-search-pc.png', 'quick-search-result.png', 'quick-chat.png', 'quick-menu.png', 'quick-copy.png', 'quick-switched.png']],
  ['AppUpdateScenarioTest#preloadsVerifiesDefersAndUsesTheVerifiedCopyOffline',
    ['app-update-ready.png', 'app-update-settings.png']],
  ['ScheduledTasksScenarioTest#scheduledTasksStayOnTheirPcAndOpenTheExactRun',
    ['scheduled-groups.png', 'scheduled-expanded.png', 'scheduled-detail.png', 'scheduled-tasks.png']],
  ['ScheduledTasksScenarioTest#singlePcOffersCreationAndEditsOnlyWhenSupported', ['scheduled-create.png']],
  ['CompactWorkScenarioTest#oneRowOpensTheOriginalStepsAndBothAgentsWithoutEagerReads',
    ['history-compact.png', 'history-expanded.png']],
  ['ProjectCreationScenarioTest#folderAndCurrentChatMenuCreateDistinctEmptyChatsInTheSameProject', ['project-create-folder.png']],
  ['ProjectCreationScenarioTest#projectlessFolderAndCurrentChatMenuCreateDistinctEmptyChatsWithoutProjectMembership', ['project-create-projectless-folder.png']],
]);
async function instrumentation(className, extra = [], evidenceName = className, expectedTests = 1) {
  const started = Date.now();
  let output;
  try {
    output = adbText(['shell', 'am', 'instrument', '-w', '-r', '-e', 'class', `dev.codex.mobile.${className}`, ...extra, `${packageName}.test/androidx.test.runner.AndroidJUnitRunner`], Math.max(180000, expectedTests * 15000));
  } catch (failure) {
    // Capture partial status before teardown; a transport failure must not leave
    // the previous run's passing instrumentation file in place.
    await writeFile(path.join(out, `${evidenceName}.txt`), (failure.output || '').replaceAll(enrollmentSecret || '__unused__', '[redacted]'));
    await writeFile(path.join(out, `${evidenceName}-transport.json`), JSON.stringify({ ...failure.transport, elapsedMs: Date.now() - started, checkedAt: new Date().toISOString() }, null, 2));
    throw failure;
  }
  // Synthetic one-use enrollment is never written to artifacts by this runner.
  await writeFile(path.join(out, `${evidenceName}.txt`), output.replaceAll(enrollmentSecret || '__unused__', '[redacted]'));
  instrumentationFiles.push(evidenceName+'.txt');
  instrumentationOutputs.push(output);
  featureRecords.push(...instrumentationEvidence(output));
  if (!output.includes(`OK (${expectedTests} test${expectedTests === 1 ? '' : 's'})`) || /FAILURES!!!|INSTRUMENTATION_FAILED/.test(output)) {
    if (className.startsWith('ComposerFeedbackScenarioTest')) for (const name of ['wave-first-frame.png', 'wave-silent.png', 'wave-silent-repeat.png', 'wave-voice.png', 'wave-reset.png']) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Keep the actual assertion when capture was not reached. */ }
    }
    if (className === 'PermanentPairingScenarioTest') {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/pairing-refresh-diagnostic.txt`, path.join(out, 'pairing-refresh-diagnostic.txt')]); } catch { /* Keep the original assertion. */ }
    }
    if (className === 'SessionBoundaryScenarioTest') {
      for (const scenario of ['commit', 'retry', 'revocation']) for (const extension of ['txt', 'png']) {
        const name = `session-boundary-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Keep the actual assertion when this scenario did not fail. */ }
      }
    }
    if (className === 'TimelineOwnershipScenarioTest') {
      for (const scenario of ['revoke', 'admission']) for (const extension of ['txt', 'png']) {
        const name = `timeline-owner-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion. */ }
      }
    }
    if (className === 'ReadingOwnershipScenarioTest') {
      for (const scenario of ['revoke', 'media']) for (const extension of ['txt', 'png']) {
        const name = `reading-owner-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion. */ }
      }
    }
    if (className === 'ObservationOwnershipScenarioTest') {
      for (const extension of ['txt', 'png']) {
        const name = `observation-owner-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion. */ }
      }
    }
    if (className === 'DispatchOwnershipScenarioTest') {
      for (const scenario of ['command', 'mutation']) for (const extension of ['txt', 'png']) {
        const name = `dispatch-owner-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion. */ }
      }
    }
    if (className === 'ApplicationOwnershipScenarioTest') {
      for (const scenario of ['answer', 'viewmodel', 'read-loop', 'automatic-recovery']) for (const extension of ['txt', 'png']) {
        const name = `application-owner-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion before teardown. */ }
      }
    }
    if (className === 'ChildUiPortsScenarioTest') {
      for (const scenario of ['voice', 'media', 'push']) for (const extension of ['txt', 'png']) {
        const name = `child-ui-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion before teardown. */ }
      }
    }
    if (className === 'AttachmentOwnershipScenarioTest') {
      for (const scenario of ['cancel', 'slots', 'save', 'preview', 'new-preview']) for (const extension of ['txt', 'png']) {
        const name = `attachment-owner-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion. */ }
      }
      for (const state of ['error', 'ready']) for (const suffix of ['.png', '-frame.txt']) {
        const name = `attachment-owner-save-${state}${suffix}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve a frame-admission failure before teardown. */ }
      }
    }
    if (className === 'SessionStatusSummaryLocaleTest') {
      for (const name of ['session-status-countdown-failure.txt', 'session-status-countdown-failure.png', 'session-status-menu-ru.png', 'session-status-details-ru.png', 'session-status-reset-pending-ru.png', 'session-status-reset-unknown-ru.png', 'session-status-quarters-failure.png', 'session-status-quarters-diagnostic.txt']) {
        try { adbText(['pull', '/sdcard/Android/data/' + packageName + '/files/' + name, path.join(out, name)]); } catch { /* Keep the original native assertion. */ }
      }
    }
    if (className === 'DictationOwnershipScenarioTest') {
      for (const scenario of ['mic', 'transcript']) for (const extension of ['txt', 'png']) {
        const name = `voice-owner-${scenario}-failure.${extension}`;
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Preserve the actual assertion. */ }
      }
    }
    if (className.split('#')[0] === 'CompactWorkScenarioTest') {
      const name = 'history-compact-failure.png';
      try { adbText(['pull', '/sdcard/Android/data/' + packageName + '/files/' + name, path.join(out, name)]); } catch { /* Preserve the original assertion. */ }
    }
    if (className === 'HistoryReferenceScenarioTest') {
      for (const name of ['conversation-one-problem.png', 'conversation-two-problems.png', 'conversation-window-diagnostic.txt', 'conversation-window-hierarchy.xml']) {
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* Keep the original test failure when a frame was not reached. */ }
      }
    }
    console.error(output.replaceAll(enrollmentSecret || '__unused__', '[redacted]').slice(-12000));
    throw new Error(`${className} failed. See ${path.relative(root, out)}/${evidenceName}.txt`);
  }
  for (const [method, names] of scenarioFrames) {
    if (method !== className && !method.startsWith(className + '#')) continue;
    for (const name of names)
      adbText(['pull', '/sdcard/Android/data/' + packageName + '/files/' + name, path.join(out, name)]);
  }
  console.log(`PASS ${className} (${Date.now() - started} ms)`);
  return Date.now() - started;
}
async function questionAnswerJourney(selection = 'QuestionAnswerScenarioTest', extra = []) {
  adbText(['shell', 'am', 'force-stop', packageName]);
  const fixtureMs = await instrumentation('QuestionAnswerFixtureTest');
  adbText(['shell', 'am', 'force-stop', packageName]);
  return fixtureMs + await instrumentation(selection, extra);
}
const rateWindowBoundaries = [];
async function attachmentOwnershipJourney() {
  const elapsed = await instrumentation('AttachmentOwnershipScenarioTest', [], 'AttachmentOwnershipScenarioTest', 5);
  for (const name of ['attachment-owner-save-error.png', 'attachment-owner-save-ready.png', 'attachment-owner-save-error-frame.txt', 'attachment-owner-save-ready-frame.txt'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  return elapsed;
}
async function dictationLocaleJourney() {
  await instrumentation('PresentationLocaleScenarioTest', [], 'PresentationLocaleScenarioTest', 3);
  try { return await instrumentation('DictationLocaleScenarioTest', [], 'DictationLocaleScenarioTest', 3); }
  finally {
    // Keep the original assertion; only synthetic stage/count metadata and frames.
    for (const locale of ['ru-RU', 'en-US', 'de-DE']) for (const stage of ['retry', 'done', 'failure']) for (const extension of ['txt', 'png']) {
      const name = `dictation-locale-${locale}-${stage}.${extension}`;
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch { /* A failed journey may not reach every capture. */ }
    }
  }
}
async function dictationOwnershipJourney() {
  const elapsed = await instrumentation('DictationOwnershipScenarioTest', [], 'DictationOwnershipScenarioTest', 2);
  for (const name of ['voice-owner-waiting.png', 'voice-owner-transcript-ready.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  return elapsed;
}
async function instrumentationSuite(suite) {
  const { nativeSelection } = await import('./impact-selectors.mjs');
  const tests = await nativeSelection(root, [suite]);
  const offset = featureRecords.length;
  const elapsed = await instrumentation(suite, [], suite, tests.length);
  const passed = new Set(featureRecords.slice(offset)
    .filter(record => record.suite === 'dev.codex.mobile.' + suite && record.status === 'passed')
    .map(record => record.test));
  const missing = tests.find(test => !passed.has(test.test));
  if (missing) throw Error('Missing Android instrumentation pass: ' + missing.id);
  return elapsed;
}
async function applicationOwnershipJourney() {
  const elapsed = await instrumentationSuite('ApplicationOwnershipScenarioTest');
  for (const name of ['application-owner-answer-pending.png', 'application-owner-viewmodel-retired.png', 'application-owner-read-loop.png', 'application-owner-automatic-recovery.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  return elapsed;
}
async function childUiPortsJourney() {
  const elapsed = await instrumentation('ChildUiPortsScenarioTest', [], 'ChildUiPortsScenarioTest', 3);
  for (const name of ['child-ui-voice-actions.png', 'child-ui-media-preview.png', 'child-ui-push-actions.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  return elapsed;
}
async function waitDeviceRateWindow(cohort) {
  // Independent workflows and MainActivity fixture starts share a real phone
  // budget. End the preceding cohort before opening a fresh window.
  adbText(['shell', 'am', 'force-stop', packageName]);
  const started = performance.now();
  const synthetic = backendIsCSharp && serialArg < 0 && !pushLiveOnly;
  if (synthetic) {
    await advanceCSharpAcceptanceRateWindow(backend, backendAdmin);
  } else {
    console.log(`Waiting one device rate window ${cohort}.`);
    await delay(60000, undefined, { signal: interruption.signal });
  }
  const elapsedMs = Math.round(performance.now() - started);
  rateWindowBoundaries.push({ cohort, mode: synthetic ? 'fixture-clock' : 'wall-clock', elapsedMs });
  if (synthetic) console.log(`Advanced one fixture device rate window ${cohort} (${elapsedMs} ms).`);
}
async function composerSendJourney(stateDir) {
  const documentFixture = path.join(out, 'mobile-composer-probe.txt');
  await writeFile(documentFixture, Buffer.concat([Buffer.from('Synthetic large attachment for the native composer UI check.\n'), Buffer.alloc(3 * 1024 * 1024, 65)]));
  adbText(['push', documentFixture, '/sdcard/Download/mobile-composer-probe.txt']);
  const secondDocumentFixture = path.join(out, 'mobile-composer-second.txt');
  await writeFile(secondDocumentFixture, 'Second synthetic file chosen in the same native picker interaction.\n');
  adbText(['push', secondDocumentFixture, '/sdcard/Download/mobile-composer-second.txt']);
  const composerMs = await instrumentation('ComposerScenarioTest', ['-e', 'recordedDictation', serialArg < 0 ? 'true' : 'false']);
  const uploadState = JSON.parse(await readFile(path.join(stateDir, 'uploads.json'), 'utf8'));
  const largeUpload = Object.values(uploadState.entries).find(row => row.data.name === 'mobile-composer-probe.txt' && row.retained);
  if (!largeUpload || !largeUpload.digest || !((await readFile(largeUpload.data.path)).equals(await readFile(documentFixture)))) throw new Error('Native large attachment was not delivered and retained byte-for-byte.');
  return composerMs;
}
async function storageRecoveryJourney(stateDir) {
  const boundary = path.resolve(root, '.local') + path.sep, directory = path.resolve(stateDir);
  if (!directory.startsWith(boundary) || !path.basename(directory).startsWith('ui-bff-')) throw Error('Storage fault must stay inside runner-owned state.');
  const blocker = path.join(directory, 'queue-claims.json.tmp');
  await mkdir(blocker); // EISDIR at the real private-file writer, before owner dispatch.
  let refusedMs;
  try {
    refusedMs = await instrumentation('QueueStorageRecoveryScenarioTest#refusedClaimRetainsOriginalAndDraftAcrossRecreation', [], 'QueueStorageRefused');
    const journal = JSON.parse(await readFile(path.join(directory, 'operations.json'), 'utf8'));
    const refused = Object.values(journal.rows).filter(row => row.failure?.code === 'queue_storage_unavailable');
    if (refused.length !== 1) throw Error('The native test did not reach exactly one durable pre-owner storage refusal.');
  } finally {
    // Only the exact empty directory created above; never a recursive delete.
    await rmdir(blocker);
  }
  const repairedMs = await instrumentation('QueueStorageRecoveryScenarioTest#explicitFreshIntentAfterRepairDeliversOnceAndKeepsNeighbour', [], 'QueueStorageRepaired');
  const journal = JSON.parse(await readFile(path.join(directory, 'operations.json'), 'utf8'));
  const refusals = Object.values(journal.rows).filter(row => row.failure?.code === 'queue_storage_unavailable');
  if (refusals.length !== 1) throw Error('Repair must preserve the original durable refusal and use a fresh intent.');
  await waitDeviceRateWindow('before native attachment admission recovery');
  const attachmentAdmission = await attachmentAdmissionJourney(stateDir);
  await waitDeviceRateWindow('before native disk capacity retry');
  const capacityRecovery = await storageCapacityJourney(stateDir);
  return { refusedMs, repairedMs, attachmentAdmission, capacityRecovery, fault: 'actual queue-claims.json.tmp directory', owner: 'synthetic', productionClaimWriter: true };
}
async function storageCapacityJourney(stateDir) {
  const directory = path.resolve(stateDir), boundary = path.resolve(root, '.local') + path.sep;
  if (!directory.startsWith(boundary) || !path.basename(directory).startsWith('ui-bff-')) throw Error('Capacity fixture must stay in runner-owned state.');
  const result = {};
  for (const mode of ['low', 'outage']) {
    const nonce = randomUUID(), control = path.join(directory, 'capacity-fixture.json');
    await writeFile(control, JSON.stringify({ nonce, mode }), { mode: 0o600 });
    try {
      const method = mode === 'low' ? 'lowSpaceAfterFirstChunkRequiresExplicitRetryAndKeepsTheOriginal' : 'probeOutageAfterFirstChunkRequiresExplicitRetryAndKeepsTheOriginal';
      const elapsedMs = await instrumentation(`StorageCapacityRecoveryScenarioTest#${method}`, [], `StorageCapacity-${mode}`);
      const evidence = JSON.parse(await readFile(path.join(directory, 'capacity-fault-evidence.json'), 'utf8'));
      const uploads = JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8'));
      const original = Object.values(uploads.entries).find(row => row.data.name === `capacity-${mode}.bin`);
      if (evidence.nonce !== nonce || evidence.mode !== mode || evidence.failures !== (mode === 'low' ? 1 : 4) || evidence.savedPrefixBytes !== 512 * 1024 || evidence.savedPrefixSha256 !== createHash('sha256').update(Buffer.alloc(512 * 1024, 73)).digest('hex') || !original || original.data.id !== evidence.originalId || !((await readFile(original.data.path)).equals(Buffer.alloc(1024 * 1024, 73)))) throw Error('Native capacity recovery did not preserve its exact partial original and byte-complete identity.');
      result[mode] = { elapsedMs, refusedAttempts: evidence.failures, originalIdentityPreserved: true, originalBytesExact: true };
    } finally { await unlink(control); }
  }
  return result;
}
async function attachmentAdmissionJourney(stateDir) {
  const directory = path.resolve(stateDir), boundary = path.resolve(root, '.local') + path.sep;
  if (!directory.startsWith(boundary) || !path.basename(directory).startsWith('ui-bff-')) throw Error('Attachment fault must stay in runner-owned state.');
  const preparedMs = await instrumentation('AttachmentAdmissionRecoveryScenarioTest#prepareUploadedDraftWithoutSending', [], 'AttachmentAdmissionPrepared');
  const blocker = path.join(directory, 'uploads.json.tmp'); await mkdir(blocker);
  let refusedMs;
  try {
    refusedMs = await instrumentation('AttachmentAdmissionRecoveryScenarioTest#failedPinBeforeDispatchKeepsTheUploadedDraftEditableAcrossRecreation', [], 'AttachmentAdmissionRefused');
    const rows = Object.values(JSON.parse(await readFile(path.join(directory, 'operations.json'), 'utf8')).rows);
    if (rows.filter(row => row.failure?.code === 'attachment_admission_failed').length !== 1) throw Error('Native attachment admission did not reach its exact durable refusal.');
  } finally { await rmdir(blocker); }
  const repairedMs = await instrumentation('AttachmentAdmissionRecoveryScenarioTest#repairedStorageAcceptsANewExplicitIntentAndDeliversTheSameFileOnce', [], 'AttachmentAdmissionRepaired');
  const data = JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8'));
  const original = Object.values(data.entries).find(row => row.data.name === 'native-admission.txt');
  if (!original || !(original.retained || original.pins?.length) || !((await readFile(original.data.path)).equals(Buffer.from('Synthetic attachment admission bytes.\n')))) throw Error('Native attachment recovery lost the exact protected original bytes.');
  return { preparedMs, refusedMs, repairedMs, actualMetadataFileFault: true, originalBytesExact: true };
}
let enrollmentSecret = '';
async function startFixture(runtime, stateDir, current, signedUpgrade = false) {
  const log = await open(path.join(out, 'bff.log'), signedUpgrade ? 'a' : 'w');
  try {
    interruption.signal.throwIfAborted();
    backend = current
      ? startCSharpAcceptanceHost(runtime, stateDir, env, log.fd, { lazy: lazyHistoryOnly, confirmation: confirmationOnly, livePush: pushLiveOnly, signedUpgrade })
      : spawn(process.execPath, storageRecoveryOnly || featureProfile === 'full'
        ? ['dist/scripts/storage-recovery-bff.js']
        : ['dist/legacy/services/bff/main.js', '--mock', '--mock-shared-queue', ...(upgradeFixture ? ['--hosted'] : []), ...(lazyHistoryOnly ? ['--mock-lazy-history'] : []), ...(confirmationOnly ? ['--mock-confirmation'] : [])],
      { cwd: root, env: { ...env, CODEX_MOBILE_PORT: '8788', CODEX_MOBILE_STATE: stateDir }, windowsHide: true, stdio: [upgradeFixture ? 'pipe' : 'ignore', log.fd, log.fd] });
    backendIsCSharp = current;
  } finally { await log.close(); }
  const startedAt = Date.now();
  while (Date.now() - startedAt < 30000) {
    interruption.signal.throwIfAborted();
    if (backend.exitCode != null) throw new Error('Isolated BFF exited; inspect the fixture log.');
    try {
      const admin = JSON.parse(await readFile(path.join(stateDir, 'admin.json'), 'utf8'));
      if (admin.port === 8788 && (!(current || upgradeFixture) || admin.pid === backend.pid)
          && (await fetch('http://127.0.0.1:8788/healthz', { signal: AbortSignal.timeout(1500) })).ok) {
        console.log(`Isolated ${current ? 'C#' : 'reference'} fixture ready (${Date.now() - startedAt} ms).`);
        backendAdmin = admin;
        return admin;
      }
    } catch {}
    await delay(100, undefined, { signal: interruption.signal });
  }
  throw new Error('Isolated BFF fixture readiness exceeded 30 seconds.');
}
async function stopFixture() {
  const owned = backend;
  backend = null;
  backendAdmin = null;
  if (!owned) return;
  if (backendIsCSharp || upgradeFixture) {
    await stopCSharpAcceptanceHost(owned, { evidenceDirectory: out });
  } else if (owned.exitCode === null && owned.signalCode === null) {
    await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(Error('The owned reference fixture did not stop.')), 10000);
      owned.once('close', () => { clearTimeout(timer); resolve(); });
      owned.kill();
    });
  }
}
async function pullLauncherEvidence() {
  const text = instrumentationOutputs.join('\n');
  for (const name of new Set([...text.matchAll(/launcherAnrEvidence=(launcher-anr-\d+-[a-z-]+\.png)/g)].map(match => match[1])))
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
}
process.on('SIGINT', interrupt);
process.on('SIGTERM', interrupt);
const stopSharedWatch = sharedStage ? watchSharedNativeAbort(error => interruption.abort(error)) : null;
try {
  const prepared = preparedApk ? await (await import('./impact-build.mjs')).requirePreparedImpactApk(root) : null;
  interruption.signal.throwIfAborted();
  // Build before booting the emulator to keep peak CI memory bounded.
  csharpRuntime = csharpServer ? await prepareCSharpAcceptanceHost({
    runDirectory: evidenceArg >= 0 ? path.dirname(out) : undefined,
  }) : null;
  interruption.signal.throwIfAborted();
  if (!prepared) {if (!performanceReadingOnly) await (await import('./impact-secured-apk.mjs')).buildSecuredApk(root);gradle(['assemblePreviewAndroidTest']);}
  if (performanceOnly) {
    const variant = performanceMode === 'profile' ? 'Profile' : 'Benchmark';
    gradle([`:app:assemble${variant}`, `:performance:assemble${variant}`, ':app:performanceConfiguration',
      `-PcodexPerformanceRunId=${performanceBuildRunId}`, `-PcodexPerformanceMode=${performanceMode}`,
      ...(performanceMode === 'before' ? ['-PcodexPerformanceUnoptimized=true'] : [])]);
  }
  const distribution = await inspectDistributionApk(path.join(root, distributionPaths.apk), { baseline: upgradeApk, env });
  const instrumentationApkSha256 = createHash('sha256').update(await readFile(path.join(root, distributionPaths.testApk))).digest('hex');
  if (prepared && (distribution.sha256 !== prepared.apkSha256 || instrumentationApkSha256 !== prepared.testsSha256))
    throw Error('Prepared APK/test bytes changed before native execution.');
  buildEvidence = {
    featureSourceSha256: await featureSourceDigest(root),
    validationInputs: await validationInputs(root, performanceOnly ? 'performance' : csharpServer ? 'android-dotnet' : 'android-reference'),
    instrumentationApkSha256,
    candidateApkSha256: distribution.sha256,
    distribution,
    sourceRevision: spawnSync('git', ['rev-parse', 'HEAD'], { cwd: root, encoding: 'utf8', windowsHide: true }).stdout.trim(),
    sourceDirty: Boolean(spawnSync('git', ['status', '--porcelain'], { cwd: root, encoding: 'utf8', windowsHide: true }).stdout.trim()),
    originalRuntimeObserved: false,
    serverRuntime: csharpServer ? 'dotnet' : 'node-reference',
    upstreamSource: 'synthetic-reference',
  };
  if (performanceOnly) performanceArtifacts = await inspectPerformanceArtifacts({ mode: performanceMode, buildRunId: performanceBuildRunId, out, buildEvidence, env });
  interruption.signal.throwIfAborted();
  if (serialArg < 0) {
    if (sharedStage) sharedScope = await requestSharedNativeTransport(sharedStage, interruption.signal);
    else ownedEmulator = await startOwnedAndroidEmulator({ env, out, signal: interruption.signal });
    const scope = sharedScope ?? ownedEmulator.scope;
    Object.assign(env, ownedAdbEnvironment(scope.port));
    adbConnection = ownedAdbConnection(scope.port);
    if (sharedScope) {
      assertOwnedAndroidDevice(adbText, serial);
      if (adbText(['shell', 'getprop', 'ro.kernel.qemu']).trim() !== '1')
        throw Error('Shared Android transport is not an emulator.');
      console.log('Attached to the validation runner’s owned Android emulator.');
    }
    await writeFile(path.join(out, 'adb-scope.json'), JSON.stringify({
      passed: true, serial, serverSocket: env.ADB_SERVER_SOCKET, ownedServerPid: scope.adbServerPid, automaticDiscovery: false,
      ...(sharedScope ? { sharedEmulator: sharedScope } : {}),
    }, null, 2));
  } else {
    const deadline = Date.now() + 150000;
    while (true) {
      interruption.signal.throwIfAborted();
      try { if (adbText(['shell', 'getprop', 'sys.boot_completed'], 3000).trim() === '1') break; } catch {}
      if (Date.now() > deadline) throw Error('Emulator boot exceeded 150 seconds.');
      await delay(2000, undefined, { signal: interruption.signal });
    }
  }
  adbText(['shell', 'input', 'keyevent', '82']);
  if (upgradeApk && ownedEmulator) {
    // Android can retain a package identity and signer after uninstalling it
    // for the active user. Include those records before seeding the baseline.
    const packages = new Set(adbText(['shell', 'pm', 'list', 'packages', '-u', packageName])
      .split('\n').map(line => line.trim()));
    for (const target of [packageName, packageName + '.test']) {
      if (packages.has('package:' + target) && adbText(['uninstall', target]).trim() !== 'Success')
        throw Error('Could not reset the owned APK upgrade package ' + target);
    }
  }
  adbText(['install', '-r', ...(upgradeApk ? ['-d'] : []), '-t', upgradeApk || path.join(root, distributionPaths.apk)], 60000);
  adbText(['install', '-r', '-t', baselineTestApk || path.join(root, distributionPaths.testApk)], 60000);
  if (sharedScope) {
    for (const target of [packageName, packageName + '.test']) {
      if (adbText(['shell', 'pm', 'clear', target]).trim() !== 'Success')
        throw Error('Could not reset Android package ' + target);
    }
    adbText(['shell', 'rm', '-f', '/sdcard/Download/mobile-composer-probe.txt', '/sdcard/Download/mobile-composer-second.txt']);
    adbText(['logcat', '-c']);
  } else {
    adbText(['shell', 'pm', 'clear', packageName]);
  }
  // One synthetic identity per run; repeated diagnostics must not accumulate
  // enrolled devices in the same fixture and exhaust the real device ceiling.
  nativeFixture = await createNativeFixture(root);
  const stateDir = nativeFixture.directory;
  const admin = await startFixture(csharpRuntime, stateDir, csharpServer && !upgradeFixture);
  const enrollment = await fetch('http://127.0.0.1:8788/internal/pair', { method: 'POST', headers: { 'x-pc-admin': admin.token } });
  if (!enrollment.ok) throw new Error('PC enrollment failed.');
  enrollmentSecret = (await enrollment.json()).secret;
  adbText(['reverse', 'tcp:8788', 'tcp:8788']);
  reverseInstalled = true;
  adbText(['shell', 'am', 'force-stop', packageName]);
  const cold = adbText(['shell', 'am', 'start', '-W', '-n', `${packageName}/dev.codex.mobile.MainActivity`]);
  await writeFile(path.join(out, 'cold-start.txt'), cold);
  const baselineColdMs = Number(cold.match(/TotalTime:\s*(\d+)/)?.[1]);
  const baselineFlags = ['-e', 'baseline', upgradeApk && !modernBaseline ? 'true' : 'false'];
  const vertical = 'VerticalScenarioTest#pairingPriorityRecentTailOlderAndBackgroundRecovery';
  const verticalMs = await instrumentation(vertical, [...baselineFlags, '-e', 'serverUrl', 'http://127.0.0.1:8788', '-e', 'registrationSecret', enrollmentSecret], 'VerticalScenarioTest');
  enrollmentSecret = '';
  if (performanceOnly) await instrumentation('PerformancePreparationScenarioTest');
  if(impactSelection){
    if(upgradeApk){
      adbText(['shell','am','force-stop',packageName]);
      if(upgradeFixture){
        // Establish stored state with the historical fixture, then test the
        // installed candidate exclusively against the current HTTP contract.
        await stopFixture();
        await startFixture(csharpRuntime, stateDir, true, true);
        buildEvidence.upgradeBaselineRuntime = 'node-reference';
      }
      adbText(['install','-r','-t',path.join(root,distributionPaths.apk)],60000);
      adbText(['install','-r','-t',path.join(root,distributionPaths.testApk)],60000);
    }
    adbText(['shell','pm','grant',packageName,'android.permission.POST_NOTIFICATIONS']);
    adbText(['shell','pm','grant',packageName,'android.permission.RECORD_AUDIO']);
    // Vertical proves restoration at an older anchor. The established restore
    // journey returns to the current turn before freezing the independent baseline.
    const processRestore = 'ProcessRestoreTest#processDeathThenCurrentSnapshotRecovery';
    adbText(['shell', 'am', 'force-stop', packageName]);
    await instrumentation(processRestore, [], 'ImpactBaselinePreparation-ProcessRestoreTest');
    const remainingTests = impactSelection.filter(test => test.id !== vertical && test.id !== processRestore);
    if (remainingTests.length) await runSelectedNative(remainingTests,{
      stop:async()=>{adbText(['shell','am','force-stop',packageName]);},
      capture:()=>instrumentation('ImpactBaselineScenarioTest#captureBaseline',['-e','ownedImpactBaseline','true'],'ImpactBaselineScenarioTest#captureBaseline',1),
      restore:id=>instrumentation('ImpactBaselineScenarioTest#restoreBaseline',['-e','ownedImpactBaseline','true'],'ImpactBaselineScenarioTest#restoreBaseline-'+id,1),
      run:async selected=>{
        if (selected.suite === 'OfflineScenarioTest') return checkWithoutFixtureTransport(() => instrumentation(selected.id));
        if (selected.suite === 'QuestionAnswerScenarioTest') return questionAnswerJourney(selected.id, ['-e', 'forceQuestionReadCredentialRollover', 'true']);
        // The encrypted baseline restores the phone, not the server's per-device
        // budget. Give creation journeys and the notification round-trip a fresh rate window.
        // Each journey still exercises all creates, reads and sends under the real limit.
        if (selected.suite === 'ProjectCreationScenarioTest' ||
            selected.id === 'PushNotificationScenarioTest#encryptedEventShowsNativeNoticeOnceAndTapOpensItsPairedChat') {
          await waitDeviceRateWindow('before ' + selected.id);
          await instrumentation(selected.id);
          return;
        }
        const extra = ['QuestionScenarioTest', 'ComposerScenarioTest', 'QueueScenarioTest'].includes(selected.suite) ? ['-e', 'recordedDictation', 'true'] : [];
        await instrumentation(selected.id, extra);
      }
    });
    const records=featureRecords;
    for(const selected of impactSelection)if(!records.some(x=>x.suite==='dev.codex.mobile.'+selected.suite&&x.test===selected.test&&x.status==='passed'))throw Error('Missing/failed selected native test '+selected.id);
    if(records.some(x=>x.status!=='passed'))throw Error('Skipped or failed impact native check');
    if(await featureSourceDigest(root)!==buildEvidence.featureSourceSha256)throw Error('Source changed during impact native tests');
    const result={passed:true,scope:'Selected impact tests with encrypted baseline restoration; not a full UI or performance pass',records,rawFiles:instrumentationFiles,selected:impactSelection.map(x=>x.id),rateWindowBoundaries,verticalMs,upgradeChecked:Boolean(upgradeApk),...buildEvidence};
    await writeFile(path.join(out,'result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));
  } else if (performanceOnly) {
    console.log(JSON.stringify(await runAndroidPerformance({ mode: performanceMode, out, env, adbText, buildEvidence, artifactEvidence: performanceArtifacts, preparationRecords: featureRecords, readingOnly: performanceReadingOnly }), null, 2));
  } else if (distributionOnly) {
    const distributionMs = await instrumentationSuite('DistributionScenarioTest');
    const result = { passed: true, scope: 'Installed distribution flags and transport policy only; not full acceptance', distributionMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    console.log(JSON.stringify(result, null, 2));
  } else if (confirmationOnly) {
    const confirmationMs = await instrumentation('PendingConfirmationScenarioTest');
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/pending-confirmation.png`, path.join(out, 'pending-confirmation.png')]);
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: 'Existing native question form and explicit confirmation over authenticated synthetic BFF HTTP; no new production APK code', confirmationMs, verticalMs, ...buildEvidence }, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  } else if (questionAnswerOnly) {
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.RECORD_AUDIO']);
    const questionMs = await instrumentation('QuestionScenarioTest', ['-e', 'recordedDictation', 'true']);
    const questionAnswerMs = await questionAnswerJourney(undefined, ['-e', 'forceQuestionReadCredentialRollover', 'true']);
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/question-read-auth-diagnostic.txt`, path.join(out, 'question-read-auth-diagnostic.txt')]);
    if (!(await readFile(path.join(out, 'question-read-auth-diagnostic.txt'), 'utf8')).includes('credentialChanged=true')) throw Error('The source read did not exercise actual credential rollover recovery.');
    const questionHistoryMs = await instrumentation('QuestionHistoryScenarioTest', ['-e', 'historyAlreadyAnswered', 'true']);
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: 'Native question skip/answer/history/relaunch and independent HTTP source verification across actual access-token rollover; synthetic BFF, not full acceptance', questionMs, questionAnswerMs, questionHistoryMs, verticalMs, ...buildEvidence }, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  } else if (questionHistoryOnly) {
    const questionHistoryMs = await instrumentation('QuestionHistoryScenarioTest');
    for (const name of ['question-history-pending.png', 'question-history-answered.png', 'question-history-details.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Production native question card, exact authenticated answer, readable history and relaunch; synthetic source, not original runtime parity', questionHistoryMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    console.log(JSON.stringify(result, null, 2));
  } else if (pushLiveOnly) {
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.POST_NOTIFICATIONS']);
    const pushMs = await instrumentation('LivePushScenarioTest', ['-e', 'livePush', 'true']);
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/live-push-notification.png`, path.join(out, 'live-push-notification.png')]);
    const launcherAnrRecoveries = new Set([...instrumentationOutputs.join('\n').matchAll(/launcherAnrEvidence=(launcher-anr-\d+-[a-z-]+\.png)/g)].map(match => match[1])).size;
    const result = { passed: true, scope: 'REAL Worker/D1/Google FCM transport, background native receipt and tap; synthetic completion/input source, not physical phone or Desktop observation', pushMs, verticalMs, launcherAnrRecoveries, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (pushOnly) {
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.POST_NOTIFICATIONS']);
    const pushMs = await instrumentationSuite('PushNotificationScenarioTest');
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/native-push-notification.png`, path.join(out, 'native-push-notification.png')]);
    const result = { passed: true, scope: 'Native notification rendering, dedupe and paired chat routing only; synthetic payload, no FCM transport', pushMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (navigationOnly) {
    await waitDeviceRateWindow('before project navigation acceptance');
    const navigationActivityMs = await instrumentationSuite('NavigationActivityScenarioTest');
    for (const name of ['chat-project-search.png', 'chat-projects.png', 'chat-project-history.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Project search, navigation and paging diagnostic; not full upgrade acceptance', navigationActivityMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (historyReferenceOnly) {
    const observationOwnershipMs = await instrumentation('ObservationOwnershipScenarioTest');
    const readingOwnershipMs = await instrumentation('ReadingOwnershipScenarioTest', [], 'ReadingOwnershipScenarioTest', 2);
    const historyMs = await instrumentationSuite('HistoryReferenceScenarioTest');
    await instrumentationSuite('HistorySelectionScenarioTest');
    await waitDeviceRateWindow('after fixture Activity observation');
    const desktopHistoryMs = await instrumentation('DesktopHistoryScenarioTest');
    const timelineMs = await instrumentationSuite('TimelineScenarioTest');
    const viewedImageMs = await instrumentation('ViewedImageScenarioTest');
    const historyPagingMs = await instrumentation('HistoryPagingScenarioTest');
    await waitDeviceRateWindow('before child navigation acceptance');
    await instrumentation('SubagentsRegressionTest');
    const subagentsMs = await instrumentation('SubagentsScenarioTest');
    await instrumentation('LiveWorkRegressionTest');
    const liveWorkMs = await instrumentation('LiveWorkScenarioTest');
    for (const name of ['desktop-history-collapsed.png', 'desktop-history-group-expanded.png', 'desktop-history-command.png', 'desktop-history-restored.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    for (const name of ['history-reference-images.png', 'history-reference-answer.png', 'history-reference-collapsed.png', 'history-reference-expanded.png', 'history-reference-user-link-dark.png', 'history-reference-user-link-light.png', 'history-disclosure-before.png', 'history-disclosure-downward.png', 'history-disclosure-collapsed.png', 'history-disclosure-window-before.png', 'history-disclosure-window-after.png', 'history-top-loading.png', 'history-top-retry.png', 'history-reader-tail-before.png', 'history-reader-tail-after.png', 'history-quiet-polling.png', 'history-quiet-agent-running.png', 'history-initial-connection.png', 'history-group-pending.png', 'history-group-loaded.png', 'conversation-one-problem.png', 'conversation-two-problems.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Native observation/reading ownership, history, Desktop hierarchy, timeline, image/paging, child navigation and live work; not original runtime parity', observationOwnershipMs, readingOwnershipMs, historyMs, desktopHistoryMs, timelineMs, viewedImageMs, historyPagingMs, subagentsMs, liveWorkMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    console.log(JSON.stringify(result, null, 2));
  } else if (storageRecoveryOnly) {
    await instrumentation('EncryptedStoreConcurrencyTest', [], 'EncryptedStoreConcurrencyTest', 3);
    await waitDeviceRateWindow('before isolated native storage recovery');
    const storageRecovery = await storageRecoveryJourney(stateDir);
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: 'Native HTTP queue recovery after actual private-file refusal, retained rich original/draft/neighbour, recreation and one explicit repaired send; synthetic owner, not live Codex', storageRecovery, verticalMs, ...buildEvidence }, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  } else if (composerSendOnly) {
    const attachmentOwnershipMs = await attachmentOwnershipJourney();
    await waitDeviceRateWindow('before isolated composer send acceptance');
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.RECORD_AUDIO']);
    const composerMs = await composerSendJourney(stateDir);
    const reopenedMs = await instrumentation('LaunchReadyScenarioTest');
    await pullLauncherEvidence();
    for (const name of ['chat-ready-to-send.png', 'chat-markdown-dark.png', 'chat-markdown-light.png', 'settings-version.png', 'chat-drawer.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: 'Native attachment ownership/Keystore recovery, SAF multi-file chunk upload above two MiB, byte-exact retention, send/history/recreation and recorded dictation over synthetic authenticated BFF; not full upgrade or acoustic acceptance', attachmentOwnershipMs, composerMs, reopenedMs, verticalMs, nativeLargeFileUpload: true, nativeLargeFileBytesExact: true, ...buildEvidence }, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  } else if (desktopLaunchOnly) {
    const desktopLaunchMs = await instrumentation('DesktopLaunchScenarioTest');
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: 'Native explicit desktop activation controls and read-only recovery over synthetic UI state; not closed real Desktop or full acceptance', desktopLaunchMs, ...buildEvidence }, null, 2));
  } else if (composerReferenceOnly) {
    const sessionBoundaryMs = await instrumentation('SessionBoundaryScenarioTest', [], 'SessionBoundaryScenarioTest', 3);
    const dispatchOwnershipMs = await instrumentationSuite('DispatchOwnershipScenarioTest');
    const applicationOwnershipMs = await applicationOwnershipJourney();
    const childUiPortsMs = await childUiPortsJourney();
    const permanentPairingMs = await instrumentation('PermanentPairingScenarioTest', [], 'PermanentPairingScenarioTest', 2);
    for (let index = 1; index <= 3; index++) await instrumentation('PermanentPairingScenarioTest', [], `PermanentPairingRepeat${index}`, 2);
    const composerReferenceMs = await instrumentationSuite('ComposerReferenceScenarioTest');
    await instrumentationSuite('ComposerFeedbackScenarioTest');
    await instrumentationSuite('ComposerLocaleScenarioTest');
    for (const name of ['composer-add-ru.png', 'composer-add-en.png', 'composer-add-de.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    for (const name of ['goal-create-editor.png', 'goal-created-paused.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/composer-goal-joined.png`, path.join(out, 'composer-goal-joined.png')]);
    for (const name of ['composer-reference-idle.png', 'composer-reference-selection.png', 'composer-reference-settings.png', 'composer-reference-plugin-error.png', 'composer-reference-queue.png', 'composer-reference-queue-preview.png', 'composer-reference-queue-actions.png', 'composer-reference-queue-edit.png', 'composer-reference-original-compact.png', 'composer-reference-original-expanded.png', 'composer-reference-original-menu.png', 'composer-reference-speed.png', 'composer-reference-small-window.png', 'composer-reference-permission.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Native composer interaction, application/session/write ownership and permanent-pairing diagnostic; not original runtime parity or full acceptance', codexSource: 'synthetic in-memory API', sessionBoundaryMs, dispatchOwnershipMs, applicationOwnershipMs, childUiPortsMs, permanentPairingMs, composerReferenceMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (dictationLocaleOnly) {
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.RECORD_AUDIO']);
    const dictationLocaleMs = await dictationLocaleJourney();
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: 'Native RU/EN/fallback voice state/recovery/retained transcript actions with controlled PCM/API; synthetic source, not acoustic or full acceptance', dictationLocaleMs, verticalMs, ...buildEvidence }, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  } else if (dictationOnly) {
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.RECORD_AUDIO']);
    const dictationOwnershipMs = await dictationOwnershipJourney();
    await dictationLocaleJourney();
    const dictationRecoveryMs = await instrumentation('DictationRecoveryScenarioTest', [], 'DictationRecoveryScenarioTest', 2);
    const dictationMs = await instrumentation('DictationScenarioTest');
    let dictationBackgroundMs = null;
    if (!upgradeApk) {
      adbText(['shell', 'pm', 'grant', packageName, 'android.permission.POST_NOTIFICATIONS']);
      dictationBackgroundMs = await instrumentation('DictationBackgroundScenarioTest');
    }
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/dictation-recording.png`, path.join(out, 'dictation-recording.png')]);
    const result = { passed: true, scope: 'Dictation capture, recovery, and ownership diagnostic', codexSource: 'synthetic mock', dictationMs, dictationBackgroundMs, dictationRecoveryMs, dictationOwnershipMs, verticalMs, baselineApk: Boolean(upgradeApk), ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (attachmentsOnly) {
    const imagePreviewMs = await instrumentation('ImagePreviewScenarioTest', [], 'ImagePreviewScenarioTest', 2);
    const markdownPreviewMs = await instrumentationSuite('MarkdownFilePreviewScenarioTest');
    const attachmentsMs = await instrumentation('MessageAttachmentsScenarioTest');
    for (const name of ['message-file-image-preview.png', 'message-image-rotated.png', 'message-attachments.png', 'message-image-preview.png', 'message-attachment-only.png', 'message-attachment-missing.png', 'message-file-reader.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Historical attachment diagnostic only; not full acceptance', codexSource: 'synthetic mock', attachmentsMs, imagePreviewMs, markdownPreviewMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (waveformOnly) {
    const quietWaveformMs = await instrumentation('ComposerFeedbackScenarioTest#measuredQuietVoiceChangesWaveformPixelsAndNewCaptureStartsSilent', [], 'QuietWaveformScenarioTest');
    const waveformMs = await instrumentation('LongWaveformScenarioTest', [], 'LongWaveformScenarioTest', 2);
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.RECORD_AUDIO']);
    const silenceCaptureMs = await instrumentation('LongAudioRecordScenarioTest');
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/dictation-silence-stopped.png`, path.join(out, 'dictation-silence-stopped.png')]);
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: 'Quiet/reset and long waveform pixels, completed-state notice and actual AudioRecord virtual silence; no physical microphone acceptance', quietWaveformMs, waveformMs, silenceCaptureMs, ...buildEvidence }, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  } else if (sessionStatusOnly || lazyHistoryOnly || projectCreateOnly) {
    const upgradeEvidence = {};
    if (upgradeApk) {
      upgradeEvidence.baselineOfflineMs = await checkWithoutFixtureTransport(() => instrumentation('OfflineScenarioTest', baselineFlags, 'BaselineOfflineScenarioTest'));
      adbText(['install', '-r', '-t', path.join(root, distributionPaths.apk)], 60000);
      if (baselineTestApk) adbText(['install', '-r', '-t', path.join(root, distributionPaths.testApk)], 60000);
      adbText(['logcat', '-c']);
      adbText(['shell', 'am', 'force-stop', packageName]);
      const candidateCold = adbText(['shell', 'am', 'start', '-W', '-n', `${packageName}/dev.codex.mobile.MainActivity`]);
      upgradeEvidence.coldStartTotalMs = Number(candidateCold.match(/TotalTime:\s*(\d+)/)?.[1]);
      await writeFile(path.join(out, 'restored-start.txt'), candidateCold);
      upgradeEvidence.processRestoreMs = await instrumentation('ProcessRestoreTest');
      upgradeEvidence.candidateOfflineMs = await checkWithoutFixtureTransport(() => instrumentation('OfflineScenarioTest', [], 'CandidateOfflineScenarioTest'));
      adbText(['shell', 'am', 'force-stop', packageName]);
      await instrumentation('ProcessRestoreTest', [], 'AfterCandidateOfflineRestoreTest');
    }
    let sessionStatusMs, localeMs, lazyHistoryMs, projectCreateMs, timelineOwnershipMs;
    if (projectCreateOnly) {
      projectCreateMs = await instrumentation('ProjectCreationScenarioTest', [], 'ProjectCreationScenarioTest', 2);
      await waitDeviceRateWindow('before independent chat rename acceptance');
      await instrumentation('ChatRenameScenarioTest');
      for (const name of ['chat-rename-dialog.png', 'chat-renamed.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
      await waitDeviceRateWindow('before independent chat branching acceptance');
      await instrumentation('MessageBranchScenarioTest');
      for (const name of ['message-branch-action.png', 'message-branch-result.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
      for (const name of ['project-create-empty.png', 'project-create-menu.png', 'project-create-menu-result.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    } else if (lazyHistoryOnly) {
      timelineOwnershipMs = await instrumentation('TimelineOwnershipScenarioTest', [], 'TimelineOwnershipScenarioTest', 2);
      lazyHistoryMs = await instrumentation('LazyHistoryScenarioTest', [], 'LazyHistoryScenarioTest', 2);
      for (const name of ['lazy-history-closed.png', 'lazy-history-command.png', 'lazy-history-reopened.png', 'lazy-history-image.png', 'lazy-history-requests.json', 'active-history-closed.png', 'active-history-expanded.png', 'active-history-tools.png', 'active-history-error-detail.png', 'active-history-single.png', 'active-history-requests.json']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    } else {
      sessionStatusMs = await instrumentation('SessionStatusScenarioTest');
      localeMs = await instrumentation('SessionStatusSummaryLocaleTest');
      for (const name of ['session-status-menu.png', 'session-status-details.png', 'session-status-unknown-context.png', 'session-status-menu-ru.png', 'session-status-details-ru.png', 'session-status-reset-pending-ru.png', 'session-status-reset-unknown-ru.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    }
    const launcherAnrRecoveries = new Set([...instrumentationOutputs.join('\n').matchAll(/launcherAnrEvidence=(launcher-anr-\d+-[a-z-]+\.png)/g)].map(match => match[1])).size;
    await writeFile(path.join(out, 'result.json'), JSON.stringify({ passed: true, scope: projectCreateOnly ? 'Native project and No project folder/menu drafts, zero creation before Send, first-message delivery and independent draft retention over authenticated synthetic BFF HTTP' : lazyHistoryOnly ? 'Advertised lazy history protocol, owner cancellation, nested HTTP requests/cache, asynchronous window anchors, command/media identities; synthetic source' : 'Native status menu/details and Russian large-font countdown; synthetic source, authenticated BFF HTTP; not original runtime parity', sessionStatusMs, localeMs, lazyHistoryMs, projectCreateMs, timelineOwnershipMs, upgradeFromBaseline: Boolean(upgradeApk), launcherAnrRecoveries, ...upgradeEvidence, ...buildEvidence }, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  } else if (viewedImageOnly) {
    const viewedImageMs = await instrumentation('ViewedImageScenarioTest');
    for (const name of ['viewed-image-expanded.png', 'viewed-image-preview.png', 'viewed-image-unavailable.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Native viewed image expansion/thumbnail/preview/error; authenticated BFF HTTP, synthetic source', viewedImageMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (timelineOnly) {
    const timelineMs = await instrumentationSuite('TimelineScenarioTest');
    const historyPagingMs = await instrumentation('HistoryPagingScenarioTest');
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/history-top-paging.png`, path.join(out, 'history-top-paging.png')]);
    for (const name of ['ordered-timeline.png', 'older-command-detail.png', 'older-command-before-click.png', 'older-command-diagnostic.txt'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Ordered timeline diagnostic only; not full acceptance', codexSource: 'synthetic mock', timelineMs, historyPagingMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else if (queueLayoutOnly) {
    if (serialArg < 0) adbText(['shell', 'pm', 'grant', packageName, 'android.permission.RECORD_AUDIO']);
    const queueLayoutMs = await instrumentation('QueueLayoutScenarioTest', [], 'QueueLayoutScenarioTest', 3);
    await waitDeviceRateWindow('after queue-layout fixture observation');
    for (const name of ['queue-narrow-native.png', 'queue-narrow-recovery.png'])
      adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const queueMs = await instrumentation('QueueScenarioTest', ['-e', 'recordedDictation', serialArg < 0 ? 'true' : 'false']);
    for (const name of ['mobile-queue.png', 'mobile-queue-keyboard.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
    const result = { passed: true, scope: 'Queue layout diagnostic only; not full acceptance', codexSource: 'synthetic mock', queueLayoutMs, queueMs, verticalMs, ...buildEvidence };
    await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
    await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
    console.log(JSON.stringify(result, null, 2));
  } else {
  const offlineMs = await checkWithoutFixtureTransport(() => instrumentation('OfflineScenarioTest', baselineFlags, upgradeApk ? 'BaselineOfflineScenarioTest' : 'OfflineScenarioTest'));
  // Reinstall with the same persisted signing key: private state must survive.
  adbText(['install', '-r', '-t', path.join(root, distributionPaths.apk)], 60000);
  if (baselineTestApk) adbText(['install', '-r', '-t', path.join(root, distributionPaths.testApk)], 60000);
  adbText(['logcat', '-c']);
  adbText(['shell', 'am', 'force-stop', packageName]);
  const upgradedCold = adbText(['shell', 'am', 'start', '-W', '-n', `${packageName}/dev.codex.mobile.MainActivity`]);
  const coldMs = upgradeApk ? Number(upgradedCold.match(/TotalTime:\s*(\d+)/)?.[1]) : baselineColdMs;
  await writeFile(path.join(out, 'restored-start.txt'), upgradedCold);
  const restoredMs = await instrumentation('ProcessRestoreTest');
  let candidateOfflineMs = null;
  if (upgradeApk) {
    candidateOfflineMs = await checkWithoutFixtureTransport(() => instrumentation('OfflineScenarioTest', [], 'CandidateOfflineScenarioTest'));
    adbText(['shell', 'am', 'force-stop', packageName]);
    await instrumentation('ProcessRestoreTest', [], 'AfterCandidateOfflineRestoreTest');
  }
  // During a signed upgrade, old instrumentation prepares only the baseline
  // persistence/offline evidence. Rich queue acceptance must execute against
  // the installed candidate and its matching fixture classes.
  if (featureProfile === 'full') {
    await instrumentationSuite('DistributionScenarioTest');
    await instrumentation('QueueCompatibilityScenarioTest', [], 'QueueCompatibilityScenarioTest', 18);
  }
  let audioRecordMs = null, dictationMs = null, dictationRecoveryMs = null, dictationBackgroundMs = null;
  if (serialArg < 0) {
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.RECORD_AUDIO']);
    audioRecordMs = await instrumentation('AudioRecordSmokeTest');
    await instrumentation('LongAudioRecordScenarioTest');
    await instrumentation('LongWaveformScenarioTest', [], 'LongWaveformScenarioTest', 2);
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/dictation-silence-stopped.png`, path.join(out, 'dictation-silence-stopped.png')]);
    dictationRecoveryMs = await instrumentation('DictationRecoveryScenarioTest', [], 'DictationRecoveryScenarioTest', 2);
    dictationMs = await instrumentation('DictationScenarioTest');
    adbText(['shell', 'pm', 'grant', packageName, 'android.permission.POST_NOTIFICATIONS']);
    dictationBackgroundMs = await instrumentation('DictationBackgroundScenarioTest');
    await dictationLocaleJourney();
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/dictation-recording.png`, path.join(out, 'dictation-recording.png')]);
  }
  const headerMs = await instrumentation('HeaderRegressionTest');
  const sessionStatusMs = await instrumentation('SessionStatusScenarioTest');
  await instrumentation('SessionStatusSummaryLocaleTest');
  for (const name of ['session-status-menu.png', 'session-status-details.png', 'session-status-unknown-context.png', 'session-status-menu-ru.png', 'session-status-details-ru.png', 'session-status-reset-pending-ru.png', 'session-status-reset-unknown-ru.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const encryptedStoreMs = await instrumentation('EncryptedStoreConcurrencyTest', [], 'EncryptedStoreConcurrencyTest', 3);
  adbText(['shell', 'pm', 'grant', packageName, 'android.permission.POST_NOTIFICATIONS']);
  await waitDeviceRateWindow('before full notification acceptance');
  await instrumentationSuite('PushNotificationScenarioTest');
  adbText(['pull', `/sdcard/Android/data/${packageName}/files/native-push-notification.png`, path.join(out, 'native-push-notification.png')]);
  // Notification routing repeatedly reopens chats on the same paired device.
  // Keep the independent model-picker read within its own device budget.
  await waitDeviceRateWindow('before retained chat appearance acceptance');
  const remoteAppearanceMs = await instrumentation('RemoteAppearanceRegressionTest');
  await waitDeviceRateWindow('before project navigation acceptance');
  const navigationActivityMs = await instrumentationSuite('NavigationActivityScenarioTest');
  for (const name of ['navigation-activity-closed-work.png', 'navigation-activity-before-terminal.png', 'navigation-activity-after-terminal.png', 'navigation-activity-diagnostic.txt'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  await waitDeviceRateWindow('before history reference acceptance');
  await instrumentationSuite('CompactWorkScenarioTest');
  await instrumentationSuite('HistoryDesktopActivityScenarioTest');
  for (const name of ['history-running.png', 'history-steps.png', 'history-completed.png', 'history-summary.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const historyReferenceMs = await instrumentationSuite('HistoryReferenceScenarioTest');
  await instrumentationSuite('HistorySelectionScenarioTest');
  await waitDeviceRateWindow('after fixture Activity observation');
  const desktopHistoryMs = await instrumentation('DesktopHistoryScenarioTest');
  for (const name of ['desktop-history-collapsed.png', 'desktop-history-group-expanded.png', 'desktop-history-command.png', 'desktop-history-restored.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  for (const name of ['history-reference-images.png', 'history-reference-answer.png', 'history-reference-collapsed.png', 'history-reference-expanded.png', 'history-reference-user-link-dark.png', 'history-reference-user-link-light.png', 'history-disclosure-before.png', 'history-disclosure-downward.png', 'history-disclosure-collapsed.png', 'history-disclosure-window-before.png', 'history-disclosure-window-after.png', 'history-top-loading.png', 'history-top-retry.png', 'history-reader-tail-before.png', 'history-reader-tail-after.png', 'history-quiet-polling.png', 'history-quiet-agent-running.png', 'history-initial-connection.png', 'history-group-pending.png', 'history-group-loaded.png', 'conversation-one-problem.png', 'conversation-two-problems.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const timelineMs = await instrumentationSuite('TimelineScenarioTest');
  const viewedImageMs = await instrumentation('ViewedImageScenarioTest');
  for (const name of ['viewed-image-expanded.png', 'viewed-image-preview.png', 'viewed-image-unavailable.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const historyPagingMs = await instrumentation('HistoryPagingScenarioTest');
  await instrumentation('ChatSessionCopyScenarioTest', [], 'ChatSessionCopyScenarioTest', 2);
  await waitDeviceRateWindow('before historical media downloads');
  await instrumentationSuite('MessageMediaDownloadScenarioTest');
  adbText(['pull', `/sdcard/Android/data/${packageName}/files/history-top-paging.png`, path.join(out, 'history-top-paging.png')]);
  for (const name of ['ordered-timeline.png', 'older-command-detail.png', 'older-command-before-click.png', 'older-command-diagnostic.txt'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  await waitDeviceRateWindow('before child navigation acceptance');
  const subagentsRegressionMs = await instrumentation('SubagentsRegressionTest');
  const subagentsMs = await instrumentation('SubagentsScenarioTest');
  const liveWorkRegressionMs = await instrumentation('LiveWorkRegressionTest');
  const liveWorkMs = await instrumentation('LiveWorkScenarioTest');
  await waitDeviceRateWindow('before question acceptance');
  const questionMs = await instrumentation('QuestionScenarioTest', ['-e', 'recordedDictation', serialArg < 0 ? 'true' : 'false']);
  const questionAnswerMs = await questionAnswerJourney();
  const questionHistoryMs = await instrumentation('QuestionHistoryScenarioTest', ['-e', 'historyAlreadyAnswered', 'true']);
  for (const name of ['question-history-pending.png', 'question-history-answered.png', 'question-history-details.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const imagePreviewMs = await instrumentation('ImagePreviewScenarioTest', [], 'ImagePreviewScenarioTest', 2);
  await instrumentationSuite('MarkdownFilePreviewScenarioTest');
  await waitDeviceRateWindow('after questions and image fixtures before attachment acceptance');
  const attachmentsMs = await instrumentation('MessageAttachmentsScenarioTest');
  for (const name of ['message-file-image-preview.png', 'message-image-rotated.png', 'message-attachments.png', 'message-image-preview.png', 'message-attachment-only.png', 'message-attachment-missing.png', 'message-file-reader.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const queueLayoutMs = await instrumentation('QueueLayoutScenarioTest', [], 'QueueLayoutScenarioTest', 3);
  await waitDeviceRateWindow('after queue-layout fixture observation');
  for (const name of ['queue-narrow-native.png', 'queue-narrow-recovery.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const queueMs = await instrumentation('QueueScenarioTest', ['-e', 'recordedDictation', serialArg < 0 ? 'true' : 'false']);
  // Queue assertions make direct authenticated reads on the same device. Let
  // that synthetic burst expire before the independent send/history scenario.
  // Keep the real rate limit enabled; do not turn a 429 into a passing send.
  await waitDeviceRateWindow('before composer send acceptance');
  const storageRecovery = await storageRecoveryJourney(stateDir);
  await waitDeviceRateWindow('after storage recovery before composer send');
  const composerMs = await composerSendJourney(stateDir);
  await pullLauncherEvidence();
  for (const name of ['chat-active-work.png', 'chat-quick-switcher.png', 'chat-completed-work.png', 'chat-projects.png', 'chat-project-search.png', 'chat-project-history.png', 'chat-expanded-keyboard.png', 'chat-light.png', 'chat-dark.png', 'chat-light-system-bars.txt', 'chat-dark-system-bars.txt', 'chat-drawer.png', 'chat-ready-to-send.png', 'chat-markdown-dark.png', 'chat-markdown-light.png', 'settings-version.png', ...(serialArg < 0 ? ['chat-dictation.png', 'chat-after-dictation.png'] : [])])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  const reopenedMs = await instrumentation('LaunchReadyScenarioTest');
  const permanentPairingMs = await instrumentation('PermanentPairingScenarioTest', [], 'PermanentPairingScenarioTest', 2);
  const sessionBoundaryMs = await instrumentation('SessionBoundaryScenarioTest', [], 'SessionBoundaryScenarioTest', 3);
  const dispatchOwnershipMs = await instrumentationSuite('DispatchOwnershipScenarioTest');
  const applicationOwnershipMs = await applicationOwnershipJourney();
  const childUiPortsMs = await childUiPortsJourney();
  const desktopLaunchMs = await instrumentation('DesktopLaunchScenarioTest');
  const attachmentOwnershipMs = await attachmentOwnershipJourney();
  const dictationOwnershipMs = await dictationOwnershipJourney();
  const timelineOwnershipMs = await instrumentation('TimelineOwnershipScenarioTest', [], 'TimelineOwnershipScenarioTest', 2);
  const readingOwnershipMs = await instrumentation('ReadingOwnershipScenarioTest', [], 'ReadingOwnershipScenarioTest', 2);
  const observationOwnershipMs = await instrumentation('ObservationOwnershipScenarioTest');
  for (const name of ['pairing-refresh-failure.png', 'pairing-recovered.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  await waitDeviceRateWindow('before composer reference and goal acceptance');
  const composerReferenceMs = await instrumentationSuite('ComposerReferenceScenarioTest');
  await instrumentationSuite('ComposerFeedbackScenarioTest');
  await instrumentationSuite('ComposerLocaleScenarioTest');
  for (const name of ['composer-add-ru.png', 'composer-add-en.png', 'composer-add-de.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  for (const name of ['goal-create-editor.png', 'goal-created-paused.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  adbText(['pull', `/sdcard/Android/data/${packageName}/files/composer-goal-joined.png`, path.join(out, 'composer-goal-joined.png')]);
  for (const name of ['composer-reference-idle.png', 'composer-reference-selection.png', 'composer-reference-settings.png', 'composer-reference-plugin-error.png', 'composer-reference-queue.png', 'composer-reference-queue-preview.png', 'composer-reference-queue-actions.png', 'composer-reference-queue-edit.png', 'composer-reference-original-compact.png', 'composer-reference-original-expanded.png', 'composer-reference-original-menu.png', 'composer-reference-speed.png', 'composer-reference-small-window.png', 'composer-reference-permission.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  for (const name of ['mobile-queue.png', 'mobile-queue-keyboard.png', 'live-work.png', 'remote-compact.png', 'remote-question.png', 'remote-command-detail.png', 'subagents-list.png', 'subagent-conversation.png', 'subagent-parent-return.png', 'subagent-nested.png']) adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  adbText(['pull', `/sdcard/Android/data/${packageName}/files/conversation.png`, path.join(out, 'conversation.png')]);
  await waitDeviceRateWindow('before saved server, settings and complete history acceptance');
  for (const suite of ['PushNotificationOverviewScenarioTest', 'ServerConnectionsScenarioTest',
    'QuickServerPickerScenarioTest', 'QuickServerPickerLayoutScenarioTest', 'ChatStatusScenarioTest',
    'AppUpdateScenarioTest', 'CompleteHistoryScenarioTest']) {
    await instrumentationSuite(suite);
  }
  await instrumentationSuite('ScheduledTasksScenarioTest');
  await instrumentationSuite('VisualizationPreviewScenarioTest');
  for (const name of ['quick-all.png', 'quick-pc.png', 'quick-chat.png', 'quick-menu.png', 'quick-copy.png', 'quick-switched.png'])
    adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]);
  await writeFile(path.join(out, 'logcat.txt'), adbText(['logcat', '-d', '-t', '1500'], 15000));
  const candidateLogcat = adbText(['logcat', '-d', '-s', 'AtomicFile:E', '*:S'], 15000);
  await writeFile(path.join(out, 'private-state-logcat.txt'), candidateLogcat);
  if (/AtomicFile.*Failed to rename .*dev\.codex\.mobile\.debug.*private-state-v1\.bin/.test(candidateLogcat))
    throw new Error('Encrypted private-state write failed. See artifacts/ui/logcat.txt.');
  const verticalOutput = await readFile(path.join(out, 'VerticalScenarioTest.txt'), 'utf8');
  const composerOutput = await readFile(path.join(out, 'ComposerScenarioTest.txt'), 'utf8');
  await writeFile(path.join(out, 'emulator-profile.json'), JSON.stringify({ renderer, emulatorCores, memoryRequestedMiB: 2048, partitionRequestedMiB: 1536, platform: process.platform }, null, 2));
  const report = { passed: true, ciFunctional, functionalTestsPassed: true, target: serialArg < 0 ? 'API 35 x86_64 Android Emulator' : 'Explicit existing device', actualComposeUi: true, realBffHttp: true, codexSource: 'synthetic mock', coldStartTotalMs: coldMs, chatOpenMs: Number(verticalOutput.match(/chatOpenMs=(\d+)/)?.[1]), backgroundRecoveryMs: Number(verticalOutput.match(/backgroundRecoveryMs=(\d+)/)?.[1]), verticalTestMs: verticalMs, transportLossTestMs: offlineMs, processRestoreTestMs: restoredMs, signedReinstallPreservedState: true, physicalWifiVpnSwitch: false, screenshotBytes: (await stat(path.join(out, 'conversation.png'))).size };
  Object.assign(report, { upgradeFromBaseline: Boolean(upgradeApk), baselineColdStartTotalMs: upgradeApk ? baselineColdMs : null, candidateTransportLossTestMs: candidateOfflineMs, headerRegressionTestMs: headerMs, sessionStatusMs, navigationActivityTestMs: navigationActivityMs, composerTestMs: composerMs, reopenedConversationTestMs: reopenedMs, audioRecordTestMs: audioRecordMs, dictationTestMs: dictationMs, dictationTransport: serialArg < 0 ? 'Actual AudioRecord virtual capture and BFF HTTP with synthetic transcription' : 'Not exercised automatically', actualAcousticRecognition: false });
  Object.assign(report, { remoteAppearanceTestMs: remoteAppearanceMs, questionTestMs: questionMs, multipleFilesSelectedInOnePicker: true, nativeLargeFileUpload: true, nativeLargeFileBytesExact: true });
  Object.assign(report, { subagentsRegressionTestMs: subagentsRegressionMs, subagentsTestMs: subagentsMs, encryptedStoreConcurrencyTestMs: encryptedStoreMs, privateStateRenameErrors: 0 });
  Object.assign(report, { liveWorkRegressionMs, liveWorkMs, persistentQuestionSkip: true, questionDictation: serialArg < 0, questionAnswerMs, questionHistoryMs });
  Object.assign(report, { historyReferenceTestMs: historyReferenceMs, desktopHistoryMs, timelineTestMs: timelineMs, viewedImageMs, historyPagingMs, sourceOrderedEvents: true, historicalToolDetails: true, eventChildReturn: true });
  Object.assign(report, { historicalAttachmentsTestMs: attachmentsMs, nativeHistoricalImagePreview: true, explicitReadOnlyFileExport: true, temporaryGrantCleanup: true });
  Object.assign(report, { queueLayoutTestMs: queueLayoutMs, queueTestMs: queueMs, storageRecovery, activeQueueRetained: true, queueEditReorderRemove: true });
  Object.assign(report, { dictationBackgroundTestMs: dictationBackgroundMs, dictationRecoveryTestMs: dictationRecoveryMs, dictationRecoverySource: serialArg < 0 ? 'Actual AudioRecord and controlled API failure/retry' : 'Not exercised automatically' });
  Object.assign(report, buildEvidence, { composerReferenceTestMs: composerReferenceMs, permanentPairingTestMs: permanentPairingMs, sessionBoundaryTestMs: sessionBoundaryMs, dispatchOwnershipTestMs: dispatchOwnershipMs, applicationOwnershipTestMs: applicationOwnershipMs, childUiPortsTestMs: childUiPortsMs, desktopLaunchTestMs: desktopLaunchMs, attachmentOwnershipTestMs: attachmentOwnershipMs, dictationOwnershipTestMs: dictationOwnershipMs, timelineOwnershipTestMs: timelineOwnershipMs, readingOwnershipTestMs: readingOwnershipMs, observationOwnershipTestMs: observationOwnershipMs });
  report.launcherAnrRecoveries = new Set([...instrumentationOutputs.join('\n').matchAll(/launcherAnrEvidence=(launcher-anr-\d+-[a-z-]+\.png)/g)].map(match => match[1])).size;
  await writeFile(path.join(out, 'result.json'), JSON.stringify(report, null, 2));
  console.log(JSON.stringify(report, null, 2));
  await unlink(path.join(out, 'failure.json')).catch(error => { if (error.code !== 'ENOENT') throw error; });
  }
  const scopedResult=JSON.parse(await readFile(path.join(out,'result.json'),'utf8'));
  if (scopedResult.passed) {
    const raw = scopedResult.rawFiles ? {} : { records: featureRecords, rawFiles: instrumentationFiles };
    await writeFile(path.join(out, 'result.json'), JSON.stringify({
      ...scopedResult, ...raw, rateWindowBoundaries,
      ...(sharedScope ? { sharedEmulator: sharedScope } : {}),
      rateLimitCooldownMs: rateWindowBoundaries.reduce((sum, boundary) => sum + boundary.elapsedMs, 0),
    }, null, 2));
  }
  // A functional pass is not an accepted receipt until the owned C# host drains.
  // Retire the handle before awaiting so finally cannot replay a failed shutdown.
  detachSharedNativeDevice();
  if (csharpServer) await stopFixture();
  if (featureProfile) {
    if (await featureSourceDigest(root) !== buildEvidence.featureSourceSha256) throw Error('Feature source inputs changed during UI verification. Rerun against frozen inputs.');
    const result = JSON.parse(await readFile(path.join(out, 'result.json'), 'utf8'));
    if (!result.passed) throw Error('The UI result is not accepted.');
    const gate = requireFeatureEvidence(featureBaseline, 'ui', featureRecords, featureProfile);
    await writeFile(path.join(out, 'feature-regressions.json'), JSON.stringify({ ...gate, profile: featureProfile, records: featureRecords, baselineSha256: featureDigest(featureBaseline), ...buildEvidence }, null, 2));
  }
  if (scopedResult.passed && csharpServer && serialArg < 0 && !pushLiveOnly) {
    try {
      const disposed = await nativeFixture.disposeAfterAcceptance();
      if (disposed) console.log(`Disposed owned native fixture (${disposed.files} files, ${disposed.bytes} bytes).`);
    } catch (error) {
      console.warn(`Could not dispose native fixture ${path.basename(nativeFixture.directory)}: ${error.code ?? error.message}`);
    }
  }
} catch (error) {
  const measured = JSON.parse(await readFile(path.join(out, 'result.json'), 'utf8'));
  const cause = interruption.signal.reason ?? error;
  const failure = JSON.stringify({
    ...(measured.functionalTestsPassed ? measured : {}),
    ...(nativeFixture ? { fixtureDirectory: path.relative(root, nativeFixture.directory) } : {}),
    passed: false, message: cause.message, checkedAt: new Date().toISOString(),
  }, null, 2);
  await writeFile(path.join(out, 'failure.json'), failure);
  await writeFile(path.join(out, 'result.json'), failure);
  if (interruption.signal.aborted) throw cause;
  if (ownedEmulator && await exists(path.join(out, 'emulator.log'))) console.error((await readFile(path.join(out, 'emulator.log'), 'utf8')).split(/\r?\n/).slice(-90).join('\n'));
  try {
    try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/question-read-auth-diagnostic.txt`, path.join(out, 'question-read-auth-diagnostic.txt')]); } catch { /* Preserve the actual failure when this stage was not reached. */ }
    await pullLauncherEvidence();
    if (projectCreateOnly) for (const name of ['project-create-send-diagnostic.txt', 'project-create-send-failure.png']) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {}
    }
    {
      for (const name of ['question-history-pending.png', 'question-history-reopened.png', 'question-history-answered.png', 'question-history-details.png', 'question-history-diagnostic.txt', 'question-history-failure.png', 'question-history-hierarchy.xml']) {
        try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {}
      }
    }
    if (pushLiveOnly) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/live-push-notification.png`, path.join(out, 'live-push-notification.png')]); } catch {}
    }
    for (const name of ['navigation-activity-closed-work.png', 'navigation-activity-before-terminal.png', 'navigation-activity-after-terminal.png', 'navigation-activity-failure.png', 'navigation-activity-diagnostic.txt']) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {}
    }
    for (const name of ['composer-reference-idle.png', 'composer-reference-selection.png', 'composer-reference-settings.png', 'composer-reference-direct-failure.png', 'composer-reference-catalog-failure.png', 'composer-reference-queue-failure.png', 'composer-reference-plugin-error-failure.png', 'composer-reference-original-rows-failure.png']) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {}
    }
    for (const name of ['message-file-image-preview.png', 'message-image-rotated.png', 'message-attachments.png', 'message-image-preview.png', 'message-attachment-only.png', 'message-attachment-missing.png', 'message-file-reader.png', 'message-image-failure.png', 'message-image-diagnostic.txt', 'message-attachments-failure.png', 'message-attachments-diagnostic.txt', 'message-attachments-hierarchy.xml']) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {}
    }
    for (const name of ['history-paging-failure.png', 'session-status-failure.png', 'session-status-diagnostic.txt', 'file-picker-failure.png', 'file-picker-failure.xml', 'chat-send-failure.png', 'chat-send-diagnostic.txt']) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {}
    }
    for (const name of ['queue-narrow-native.png', 'queue-narrow-recovery.png', 'ordered-timeline.png', 'older-command-detail.png', 'older-command-before-click.png', 'older-command-failure.png', 'older-command-diagnostic.txt', 'mobile-queue.png', 'mobile-queue-keyboard.png', 'live-work.png', 'remote-compact.png', 'remote-question.png', 'remote-command-detail.png', 'subagents-list.png', 'subagent-conversation.png', 'subagent-parent-return.png', 'subagent-nested.png']) { try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {} }
    for (const name of ['chat-active-work.png', 'chat-quick-switcher.png', 'chat-completed-work.png', 'chat-projects.png', 'chat-project-search.png', 'chat-project-history.png', 'chat-expanded-keyboard.png', 'chat-light.png', 'chat-dark.png', 'chat-light-system-bars.txt', 'chat-dark-system-bars.txt', 'chat-drawer.png', 'chat-before-dictation.png', 'chat-dictation.png', 'chat-after-dictation.png', 'chat-after-dictation-failure.png', 'chat-ready-to-send.png', 'chat-markdown-dark.png', 'chat-markdown-light.png']) {
      try { adbText(['pull', `/sdcard/Android/data/${packageName}/files/${name}`, path.join(out, name)]); } catch {}
    }
    const logcat = adbText(['logcat', '-d', '-t', '1500'], 15000);
    await writeFile(path.join(out, 'failure-logcat.txt'), logcat.replaceAll(enrollmentSecret || '__unused__', '[redacted]'));
    interruption.signal.throwIfAborted();
    const shot = spawnSync(adb, [...adbConnection, '-s', serial, 'exec-out', 'screencap', '-p'], { env, windowsHide: true, maxBuffer: 16 * 1024 * 1024 });
    if (shot.status === 0) await writeFile(path.join(out, 'failure.png'), shot.stdout);
  } catch {}
  throw interruption.signal.reason ?? error;
} finally {
  try {
    try {
      if (sharedScope) detachSharedNativeDevice();
      else if (!ownedEmulator && reverseInstalled) {
        try { runAdb(['reverse', '--remove', 'tcp:8788']); } catch {}
      }
    } finally {
      await stopFixture();
    }
  } finally {
    try {
      await ownedEmulator?.close();
    } finally {
      await csharpRuntime?.dispose?.().catch(error => console.warn('Could not dispose standalone acceptance package: ' + error.message));
      process.off('SIGINT', interrupt);
      process.off('SIGTERM', interrupt);
      stopSharedWatch?.();
      if (sharedStage && process.connected) process.disconnect();
    }
  }
}
