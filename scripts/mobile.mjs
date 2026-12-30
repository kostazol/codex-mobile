import {checkUiProfiles} from './feature-admission.mjs';
import { compileTooling } from './legacy-reference.mjs';
import { spawnSync } from 'node:child_process';
import { createServer } from 'node:net';
import { mkdir, readdir, writeFile, rm } from 'node:fs/promises';
import path from 'node:path';
import { bootstrap, bootstrapReferenceImage, digest, environment, exists, root, run, toolsRoot, win } from './bootstrap.mjs';
import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { loadFeatureBaseline, requireFeatureEvidence, readJvmEvidence, featureSourceDigest } from './feature-baseline.mjs';
import { distributionPaths, inspectDistributionApk } from './distribution.mjs';
import { bootstrapSecurityTools, verifySecurityTools } from './security-tools.mjs';

async function queueFixtures(compile = false) {
  if (compile) await compileTooling();
  run(process.execPath, ['dist/scripts/queue-compatibility.js']);
  run(process.execPath, ['dist/scripts/goal-compatibility.js']);
  run(process.execPath, ['dist/scripts/branch-compatibility.js']);
}
async function checkJvmFeatures(expectedSource) {
  if (expectedSource !== await featureSourceDigest(root)) throw Error('Feature inputs changed during JVM verification. Rerun against frozen inputs.');
  const baseline = await loadFeatureBaseline(root);
  requireFeatureEvidence(baseline, 'jvm', await readJvmEvidence(path.join(root, distributionPaths.unitResults)));
  await mkdir(path.join(root, 'artifacts'), { recursive: true });
  const { writeJvmAcceptanceEvidence } = await import('./server-acceptance-evidence.mjs');
  await writeJvmAcceptanceEvidence(root, expectedSource);
}

const [command = 'doctor', ...args] = process.argv.slice(2);
const ui = args.includes('--ui');
// Security negative controls copy this entry point without the workspace
// manifest. They must reach the normal fail-closed security check.
const manifestFile = path.join(root, 'package.json');
const pinnedNode = await exists(manifestFile) ? JSON.parse(await readFile(manifestFile, 'utf8')).engines?.node : undefined;
if (pinnedNode && /^24\.\d+\.\d+$/.test(pinnedNode) && process.versions.node !== pinnedNode) {
  const local = path.join(toolsRoot, 'node', pinnedNode, win ? 'node.exe' : 'bin/node');
  if (path.resolve(local) === process.execPath || !await exists(local)) throw Error('Run scripts/mobile.ps1 bootstrap or bash scripts/mobile.sh bootstrap to install Node ' + pinnedNode);
  const child = spawnSync(local, process.argv.slice(1), { stdio: 'inherit', windowsHide: true });
  if (child.error) throw child.error;
  process.exit(child.status ?? 1);
}
process.env.PATH = path.dirname(process.execPath) + path.delimiter + process.env.PATH;
process.env.npm_config_cache ??= path.join(toolsRoot, 'npm-cache');
async function doctor() {
  const env = await environment();
  const checks = [];
  const check = (name, ok, remedy) => checks.push({ name, ok, remedy: ok ? null : remedy });
  check('Node ' + pinnedNode, process.versions.node === pinnedNode, 'Run bootstrap; it installs a private pinned Node if necessary.');
  check('JDK 17/21 (not stale JAVA_HOME)', Boolean(env.JAVA_HOME), 'Run bootstrap; global JDK 25 is not used with Gradle 9.8.1.');
  for (const [name, relative] of [['Android API 37.1', 'platforms/android-37.1/android.jar'], ['Build tools 36.0.0', `build-tools/36.0.0/aapt2${win ? '.exe' : ''}`], ['ADB', `platform-tools/adb${win ? '.exe' : ''}`], ['Command-line tools', `cmdline-tools/latest/bin/sdkmanager${win ? '.bat' : ''}`]])
    check(name, await exists(path.join(env.ANDROID_HOME, relative)), 'Run bootstrap. Existing SDKs are reused only when the required packages exist.');
  const wrapper = path.join(root, 'apps/android/gradle/wrapper/gradle-wrapper.jar');
  check('Gradle Wrapper SHA-256', await exists(wrapper) && await digest(wrapper) === '3b8a25775a69158b5ad2b1d17a80a88dc7b40a352a73eb27d06c612a7ce68e98', 'Restore the tracked, verified Gradle 9.8.1 wrapper JAR; do not install global Gradle.');
  check('Local OpenSpec', await exists(path.join(root, 'node_modules/@fission-ai/openspec/bin/openspec.js')), 'Run bootstrap or npm ci.');
  try { await verifySecurityTools(); check('Pinned security binaries and rules', true, ''); }
  catch { check('Pinned security binaries and rules', false, 'Run security-bootstrap; altered tools must be preserved and moved aside explicitly.'); }
  if (ui) {
    check('Managed Android 35 Google Play image',
      await exists(path.join(env.ANDROID_HOME, 'system-images/android-35/google_apis_playstore/x86_64/package.xml')),
      'Run bootstrap --ui to install the pinned Google Play image.');
    const emulator = path.join(env.ANDROID_HOME, 'emulator', win ? 'emulator.exe' : 'emulator');
    const result = spawnSync(emulator, ['-accel-check'], { encoding: 'utf8', env, windowsHide: true });
    check('Emulator acceleration', result.status === 0, 'Run bootstrap --ui. If WHPX/KVM is unavailable, use the provided Linux CI UI job or an authorized physical device. No drivers/virtualization are changed automatically.');
    console.log((result.stdout || result.stderr || result.error?.message || '').trim());
  }
  const portFree = await new Promise(resolve => { const server = createServer(); server.once('error', () => resolve(false)); server.listen(8787, '127.0.0.1', () => server.close(() => resolve(true))); });
  console.log(`BFF port 8787: ${portFree ? 'available' : 'occupied; server-run uses isolated preview port 8790'}`);
  for (const c of checks) console.log(`${c.ok ? 'OK' : 'FAIL'} ${c.name}${c.remedy ? ': ' + c.remedy : ''}`);
  await mkdir(path.join(root, 'artifacts'), { recursive: true });
  await writeFile(path.join(root, 'artifacts/doctor.json'), JSON.stringify({ platform: process.platform, node: process.versions.node, checks }, null, 2));
  if (checks.some(c => !c.ok)) process.exitCode = 1;
}
async function gradle(tasks) {
  const env = await environment();
  if (!env.JAVA_HOME) throw new Error('JDK 17/21 missing. Run bootstrap then doctor.');
  const cwd = path.join(root, 'apps/android');
  const signing = path.join(root, '.local/signing');
  await mkdir(signing, { recursive: true });
  if (!await exists(path.join(signing, 'debug.keystore'))) run(path.join(env.JAVA_HOME, 'bin', win ? 'keytool.exe' : 'keytool'), ['-genkeypair', '-keystore', path.join(signing, 'debug.keystore'), '-storepass', 'android', '-keypass', 'android', '-alias', 'androiddebugkey', '-dname', 'CN=Android Debug,O=Android,C=US', '-keyalg', 'RSA', '-keysize', '2048', '-validity', '10000'], { env });
  if (win) run(process.env.ComSpec || 'cmd.exe', ['/d', '/c', 'gradlew.bat', '--no-daemon', '--console=plain', '-Pkotlin.incremental=false', ...tasks], { cwd, env });
  else run('bash', ['gradlew', '--no-daemon', '--console=plain', '-Pkotlin.incremental=false', ...tasks], { cwd, env });
}
try {
  switch (command) {
    case 'dev': await (await import('./dev.mjs')).dev(root, args); break;
    case 'push-relay': run(process.execPath, ['scripts/push-relay.mjs', ...args]); break;
    case 'push-client-config': {
      const { configurePushClient } = await import('./push-client-config.mjs');
      console.log(JSON.stringify(await configurePushClient(root, args)));
      break;
    }
    case 'ci-plan': {
      if (args.length || process.env.GITHUB_ACTIONS !== 'true') throw Error('ci-plan is only for the GitHub Actions workflow.');
      const { writeCiImpactPlan } = await import('./impact-ci.mjs');
      await writeCiImpactPlan(root);
      break;
    }
    case 'bootstrap':
      if (args.includes('--ci')) {
        if (args.length !== 1 || process.env.GITHUB_ACTIONS !== 'true') throw Error('bootstrap --ci is only for the GitHub Actions workflow.');
        const client = process.env.NEEDS_EMULATOR;
        if (!['true','false'].includes(client)) throw Error('Missing ci-plan client selection');
        await bootstrap(client === 'true');
        // Security audits the pinned .NET dependencies even for a client-only plan.
        const { bootstrapDotnet } = await import('./dotnet-sdk.mjs');
        await bootstrapDotnet();
        break;
      }
      if (args.includes('--desktop')) { const { bootstrapDesktop } = await import('./desktop.mjs'); await bootstrapDesktop(); break; }
      if (args.includes('--service')) throw Error('The Node Windows service is retired. Use bootstrap --desktop for Windows Bridge or server-build for the portable C# server.');
      await bootstrap(ui);
      if (args.includes('--performance')) {
        await gradle([':performance:assembleBenchmark', ':performance:assembleProfile']);
        const { nativeArtifactTools } = await import('./native-artifact-tools.mjs');
        await nativeArtifactTools();
      }
      await doctor(); break;
    case 'security-bootstrap': await bootstrapSecurityTools(); break;
    case 'security': run(process.execPath, ['scripts/security.mjs', ...args]); break;
    case 'reference-bootstrap':
      if (args.some(arg => arg !== '--google-play')) throw new Error('reference-bootstrap accepts only --google-play.');
      await bootstrapReferenceImage(args.includes('--google-play')); break;
    case 'reference-runtime': run(process.execPath, ['scripts/original-runtime.mjs', ...args]); break;
    case 'doctor': if (args.includes('--desktop')) { const { desktopCommand } = await import('./desktop.mjs'); await desktopCommand('doctor'); } else if (args.includes('--service')) { const { serviceCommand } = await import('./service.mjs'); await serviceCommand(['status']); } else await doctor(); break;
    case 'desktop-build':
    case 'desktop-test': { const { desktopCommand } = await import('./desktop.mjs'); await desktopCommand(command === 'desktop-build' ? 'build' : 'test'); break; }
    case 'desktop-lock': { const { desktopCommand } = await import('./desktop.mjs'); await desktopCommand('lock'); break; }
    case 'desktop-cli': { const { desktopCli } = await import('./desktop.mjs'); await desktopCli(args); break; }
    case 'windows-installer': {
      const { buildWindowsInstaller, windowsInstallerArguments } = await import('./windows-installer/build.mjs');
      await buildWindowsInstaller(windowsInstallerArguments(args)); break;
    }
    case 'server-macos-package': {
      const { packageMacServer } = await import('./server-macos-package.mjs');
      console.log(JSON.stringify(await packageMacServer(args), null, 2)); break;
    }
    case 'server-scaffold':
    case 'server-lock':
    case 'server-build':
    case 'server-backup':
    case 'server-relay':
    case 'server-relay-prepare':
    case 'server-relay-freeze-plan':
    case 'server-relay-state-prepare':
    case 'server-relay-rollback-prepare':
    case 'server-relay-rollback-check':
    case 'server-test':
    case 'server-cutover-check':
    case 'server-solution':
    case 'server-fixtures':
    case 'server-fixture-cleanup':
    case 'server-preview-check':
    case 'server-native-check':
    case 'server-run': { const { serverCommand } = await import('./server.mjs'); await serverCommand(command.slice('server-'.length), args); break; }
    case 'desktop-prepare': {
      const { desktopCommand, prepareDesktopPreview } = await import('./desktop.mjs');
      await desktopCommand('build'); await prepareDesktopPreview(); break;
    }
    case 'service': {
      const { serviceCommand } = await import('./service.mjs');
      await serviceCommand(args); break;
    }
    case 'reference': {
      const { runAndroidReference } = await import('./android-reference.mjs');
      const report = await runAndroidReference(args);
      console.log(`Verified static package inventory: ${report.comparison}; ${report.packages.length} APKs; ${report.packageName} ${report.versionName} (${report.versionCode}). Runtime not observed; UI equivalence unverified.`);
      break;
    }
    case 'composer-acceptance': {
      const { runComposerAcceptance } = await import('./composer-acceptance.mjs');
      const report = await runComposerAcceptance(args);
      console.log(report.passed ? 'Recorded composer reference acceptance: PASS' : `Composer acceptance BLOCKED:\n${report.problems.join('\n')}`);
      if (!report.passed && !report.initialized) process.exitCode = 1;
      break;
    }
    case 'apk': {
      const { ensureCurrentSecurityReceipt, requireCurrentSecurityReceipt, writeSecurityReport } = await import('./security.mjs');
      const { buildWithSecurity } = await import('./security-delivery.mjs');
      const { artifact: report, security } = await buildWithSecurity({ check: ensureCurrentSecurityReceipt, validate: requireCurrentSecurityReceipt,
        build: async () => { await gradle(['assemblePreview']); return inspectDistributionApk(path.join(root, distributionPaths.apk)); } });
      await writeSecurityReport({ ...security, distribution: { sha256: report.sha256, packageName: report.packageName, signerSha256: report.signerSha256 } });
      await mkdir(path.join(root, 'artifacts'), { recursive: true });
      await writeFile(path.join(root, 'artifacts/apk-distribution.json'), JSON.stringify(report, null, 2));
      console.log(JSON.stringify(report)); break;
    }
    case 'inspect-apk': console.log(JSON.stringify(await inspectDistributionApk(args[0], { baseline: args[1] }), null, 2)); break;
    case 'android-test': { await rm(path.join(root, 'artifacts/features-jvm.json'), { force: true }); await queueFixtures(true); const source = await featureSourceDigest(root); await gradle(['testPreviewUnitTest', 'lintPreview']); await checkJvmFeatures(source); break; }
    case 'queue-fixtures': await queueFixtures(true); break;
    case 'validation': { const {impactCommand}=await import('./impact-validation.mjs'); await impactCommand(root,args); break; }
    case 'recheck': { const {impactCommand}=await import('./impact-validation.mjs'); if(!args.length)throw Error('Specify server, apk, all or a feature module'); await impactCommand(root,['run','--module',args[0],...args.slice(1)],{force:true});break; }
    case 'deliver': { const {deliveryCommand}=await import('./delivery.mjs'); await deliveryCommand(root,args);break; }
    case 'feature-check': {
      if(!args.length){const {impactCommand}=await import('./impact-validation.mjs');await impactCommand(root,['admit']);break;}
      if(args[0]==='--full')args.shift();
      if (args.length > 1 || args.length === 1 && !['--ci-native', '--ci-performance'].includes(args[0])) throw Error('Invalid feature-check arguments');
      console.log(JSON.stringify(await checkUiProfiles(root, args[0]?.slice(2)))); break;
    }
    case 'android-lock': await gradle(['--write-verification-metadata', 'sha256', 'testPreviewUnitTest', 'lintPreview', 'assemblePreview']); break;
    case 'performance-lock': await gradle(['--write-verification-metadata', 'sha256', ':performance:assembleBenchmark', ':performance:assembleProfile']); break;
    case 'performance': {
      const { parsePerformanceMode } = await import('./android-performance.mjs');
      parsePerformanceMode(['--performance-only', ...args]);
      await queueFixtures(true);
      run(process.execPath, ['scripts/ui.mjs', '--performance-only', ...args], { env: await environment() });
      break;
    }
    case 'release-validate': { if(args.includes('--full')){const {releaseValidation}=await import('./release-validation.mjs');await releaseValidation(root,args.filter(x=>x!=='--full'));}else{const {impactCommand}=await import('./impact-validation.mjs');await impactCommand(root,[...(args[0]==='--status'?['status']:['run']),...args.filter(x=>x!=='--status')]);}break; }
    case 'verify':
      if(!args.includes('--full')&&!args.includes('--bff-only')){const {impactCommand}=await import('./impact-validation.mjs');await impactCommand(root,['run',...args]);break;}
      await rm(path.join(root, 'artifacts/server-aggregate.json'), { force: true });
      await compileTooling();
      let aggregateSource, aggregateRunId;
      {
        const baseline = await loadFeatureBaseline(root), runId = randomUUID(), evidence = path.join(root, 'artifacts/features-node.json'), source = await featureSourceDigest(root);
        await mkdir(path.join(root, 'artifacts'), { recursive: true });
        run(process.execPath, ['--test', '--test-concurrency=4', '--test-reporter=tap', '--test-reporter-destination=stdout', '--test-reporter=./scripts/feature-reporter.mjs', `--test-reporter-destination=${path.join(root, 'artifacts/features-node-reporter.txt')}`, ...(await readdir(path.join(root, 'dist/tests'))).filter(f => f.endsWith('.test.js')).map(f => `dist/tests/${f}`), ...(await readdir(path.join(root, 'tests'))).filter(f => f.endsWith('.test.mjs')).map(f => `tests/${f}`)], { env: { ...process.env, CODEX_MOBILE_FEATURE_RUN: runId, CODEX_MOBILE_FEATURE_EVIDENCE: evidence } });
        const report = JSON.parse(await readFile(evidence, 'utf8')); if (report.runId !== runId) throw Error('Stale Node feature receipt');
        if (source !== await featureSourceDigest(root)) throw Error('Feature inputs changed during Node verification. Rerun against frozen inputs.');
        requireFeatureEvidence(baseline, 'node', report.records);
        aggregateSource = source; aggregateRunId = runId;
      }
      run(process.execPath, ['node_modules/@fission-ai/openspec/bin/openspec.js', 'validate', '--all', '--strict', '--no-interactive'], { env: { ...process.env, OPENSPEC_TELEMETRY: '0' } });
      await queueFixtures();
      {
        const { writeServerAggregateEvidence } = await import('./server-acceptance-evidence.mjs');
        await writeServerAggregateEvidence(root, aggregateSource, aggregateRunId);
      }
      if (!args.includes('--bff-only')) {
        await rm(path.join(root, 'artifacts/features-jvm.json'), { force: true });
        const source = await featureSourceDigest(root); await gradle(['testPreviewUnitTest', 'lintPreview']); await checkJvmFeatures(source);
        const { runSecurityGate } = await import('./security.mjs'); if (!(await runSecurityGate()).passed) throw Error('Security gate found unreviewed issues.');
      }
      break;
    case 'bff':
      { const { serverCommand } = await import('./server.mjs'); await serverCommand('run', args); break; }
    case 'pair':
    case 'devices':
    case 'revoke':
    case 'storage-status':
    case 'push-status':
    case 'bff-readiness':
    case 'storage-maintain':
      { const { pcAdministration } = await import('./pc-admin.mjs');
        const result = await pcAdministration(command === 'storage-status' ? 'storage' : command === 'push-status' ? 'push' : command === 'bff-readiness' ? 'readiness' : command, args);
        console.log(JSON.stringify(result.body, null, 2)); if (result.status < 200 || result.status >= 300) process.exitCode = 1; break; }
    case 'storage-backup':
      { const { serverCommand } = await import('./server.mjs'); await serverCommand('backup', args); break; }
    case 'ui':
      await compileTooling();
      await queueFixtures();
      run(process.execPath, ['scripts/ui.mjs', ...args], { env: await environment() }); break;
    case 'ui-baseline': run(process.execPath, ['scripts/ui-baseline.mjs', ...args]); break;
    default: throw new Error(`Unknown command ${command}. Use dev context|check|register|contracts|deps, validation plan|explain|run|admit|status, recheck server|apk|all|<feature>, deliver preflight|retain|begin|prepare|publish|status|server-ready, release-validate [--full], bootstrap [--ui] [--performance], doctor [--ui], security-bootstrap, security, reference-bootstrap, reference, reference-runtime, composer-acceptance, verify, apk, inspect-apk <candidate.apk> [baseline.apk], feature-check, performance [--measure-unoptimized|--collect-baseline], performance-lock, bff, server-preview-check, pair, revoke, storage-status, storage-backup, storage-maintain or ui.`);
  }
} catch (error) { console.error(error.message); process.exitCode = 1; }
