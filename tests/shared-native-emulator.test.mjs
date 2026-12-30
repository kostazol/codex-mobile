import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdir, readFile, realpath, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { createOwnedScratchTree } from '../scripts/owned-scratch-tree.mjs';
import { assertNoSharedNativeReverse, canShareNativeEmulator, createSharedNativeEmulator, executeSharedNative, resetSharedNativeDevice } from '../scripts/shared-native-emulator.mjs';

const id = '11111111-1111-4111-8111-111111111111';

async function fixture(t) {
  const scratch = await createOwnedScratchTree(await realpath(tmpdir()), 'codex-shared-emulator-test-');
  t.after(() => scratch.dispose());
  const root = scratch.directory;
  const impact = path.join(root, '.local/impact-validation');
  const run = path.join(impact, 'runs', id);
  await mkdir(run, { recursive: true });
  await writeFile(path.join(root, '.local/validation-runner.lock'), String(process.pid));
  await writeFile(path.join(impact, 'execution.json'), JSON.stringify({ attempt: id, state: 'running' }));
  return { root, run, stage: name => path.join(run, name + '-artifacts') };
}

test('shared Android transport selects only the reviewed prepared C# profiles', () => {
  for (const prefix of ['native-', 'native-server-']) {
    for (const [name, flag] of [
      ['composer', '--composer-send-only'], ['queue', '--queue-layout-only'], ['storage-recovery', '--storage-recovery-only'],
      ['lazy', '--lazy-history-only'], ['confirmations', '--pending-confirmation-only'], ['questions', '--question-answer-only'],
    ]) {
      const stage = { id: prefix + name, kind: 'legacy-ui', dotnet: true, args: [flag, '--csharp-server'] };
      assert.equal(canShareNativeEmulator(stage), true);
      assert.equal(canShareNativeEmulator({ ...stage, args: [...stage.args, '--serial', 'emulator-5580'] }), false);
      assert.equal(canShareNativeEmulator({ ...stage, dotnet: false }), false);
      assert.equal(canShareNativeEmulator({ ...stage, kind: 'native' }), false);
      assert.equal(canShareNativeEmulator({ ...stage, _upgrade: { upgradeFrom: 'baseline.apk' } }), false);
    }
  }
  for (const id of ['native-apk', 'native-server', 'native-smoke']) {
    const stage = { id, kind: 'native', dotnet: true, tests: [{ id: 'DistributionScenarioTest#installedDistributionDeclaresItsPushConfiguration' }] };
    assert.equal(canShareNativeEmulator(stage), true);
    assert.equal(canShareNativeEmulator({ ...stage, tests: [] }), false);
    assert.equal(canShareNativeEmulator({ ...stage, dotnet: false }), false);
    assert.equal(canShareNativeEmulator({ ...stage, args: ['--serial', 'emulator-5580'] }), false);
    assert.equal(canShareNativeEmulator({ ...stage, kind: 'legacy-ui' }), false);
    assert.equal(canShareNativeEmulator({ ...stage, _upgrade: { upgradeFrom: 'baseline.apk' } }), false);
  }
  for (const id of ['native-apk', 'native-lazy', 'live-fcm', 'performance-before', 'native-questions', 'native-full', 'native-projects'])
    assert.equal(canShareNativeEmulator({ id, kind: 'legacy-ui', dotnet: true, args: ['--queue-layout-only', '--csharp-server'] }), false);
});

test('shared native profiles refuse a stale fixture mapping and reset both packages before enrolling again', () => {
  const packageName = 'dev.codex.mobile.debug';
  const commands = [];
  const adb = args => {
    commands.push(args);
    return args[2] === 'clear' ? 'Success\n' : '';
  };
  assert.throws(() => assertNoSharedNativeReverse(() => 'emulator-5580 tcp:8788 tcp:8788'), /unexpected fixture transport/);
  assertNoSharedNativeReverse(adb);
  resetSharedNativeDevice(adb, packageName);
  assert.deepEqual(commands, [
    ['reverse', '--list'], ['shell', 'cmd', 'statusbar', 'collapse'], ['shell', 'input', 'keyevent', 'KEYCODE_HOME'],
    ['shell', 'pm', 'clear', packageName], ['shell', 'pm', 'clear', packageName + '.test'],
    ['shell', 'rm', '-f', '/sdcard/Download/mobile-composer-probe.txt', '/sdcard/Download/mobile-composer-second.txt'], ['logcat', '-c'],
  ]);
  assert.throws(() => resetSharedNativeDevice(args => args[3] === packageName ? 'Success\n' : '', packageName), /Could not reset Android package/);
});

test('shared emulator keeps one owned process pair and drains the active lease before closing', async t => {
  const f = await fixture(t);
  const events = [];
  const scope = { port: 53188, serial: 'emulator-5580', adbServerPid: 112, emulatorPid: 115 };
  const group = createSharedNativeEmulator(f.root, f.run, {
    async start({ out, signal }) {
      assert.equal(out, path.join(f.run, 'shared-native-emulator'));
      assert.equal(signal.aborted, false);
      events.push('boot');
      return { scope, verify: () => events.push('verify'), close: async () => { events.push('close'); } };
    },
  });
  const selected = { artifactDir: f.stage('native-apk') };
  const questions = { artifactDir: f.stage('native-questions') };
  await assert.rejects(group.open({ artifactDir: f.stage('native-full') }), /exact owned stage/);
  assert.deepEqual(events, []);
  const first = await group.open(selected);
  await assert.rejects(group.open(questions), /already has/);
  first.release();
  const second = await group.open(questions);
  assert.deepEqual(first.scope, { ...scope, ownerPid: process.pid });
  assert.deepEqual(second.scope, first.scope);
  const closed = group.close();
  assert.equal(group.close(), closed);
  assert.deepEqual(events, ['boot', 'verify', 'verify']);
  await assert.rejects(group.open(selected), /closing/);
  second.release();
  await closed;
  assert.deepEqual(events, ['boot', 'verify', 'verify', 'close']);
  const summary = JSON.parse(await readFile(path.join(f.run, 'shared-native-emulator/summary.json'), 'utf8'));
  assert.equal(summary.closed, true);
  assert.deepEqual(summary.scope, first.scope);
  assert.ok(summary.readyAt && summary.closedAt && summary.bootElapsedMs >= 0 && summary.closeElapsedMs >= 0);
});

test('shared emulator startup failure releases the lease and retains failure evidence', async t => {
  const f = await fixture(t);
  const group = createSharedNativeEmulator(f.root, f.run, {
    start: async () => { throw Error('synthetic boot failure'); },
  });
  const queue = { artifactDir: f.stage('native-server-queue') };
  await assert.rejects(group.open(queue), /synthetic boot failure/);
  await assert.rejects(group.open(queue), /already failed/);
  await group.close();
  const summary = JSON.parse(await readFile(path.join(f.run, 'shared-native-emulator/summary.json'), 'utf8'));
  assert.equal(summary.closed, false);
  assert.equal(summary.readyAt, undefined);
});

test('shared child admits only the exact stage-owned selection or profile invocation', async t => {
  const f = await fixture(t);
  const selected = 'native-apk';
  const selection = path.join(f.run, selected + '-selection.json');
  await writeFile(selection, JSON.stringify({ schema: 1, tests: [{ id: 'DistributionScenarioTest#installedDistributionDeclaresItsPushConfiguration' }] }));
  const profile = 'native-lazy';
  const flags = stage => ['--csharp-server', '--prepared-apk', '--evidence-dir', f.stage(stage)];
  const selectedArgs = ['--impact-selection', selection, ...flags(selected)];
  for (const [label, stage, args, accepted, ci = 'false'] of [
    ['selection', selected, selectedArgs, true],
    ['wrong-selection', selected, ['--impact-selection', path.join(f.run, 'native-server-selection.json'), ...flags(selected)], false],
    ['upgrade', selected, [...selectedArgs, '--upgrade-from', 'baseline.apk'], false],
    ['ci', selected, selectedArgs, false, 'true'],
    ['profile', profile, ['--lazy-history-only', ...flags(profile)], true],
    ['wrong-profile', profile, ['--question-answer-only', ...flags(profile)], false],
  ]) {
    const artifactDir = f.stage(stage);
    const log = path.join(f.run, label + '.log');
    const code = `
import { sharedNativeStage } from ${JSON.stringify(new URL('../scripts/shared-native-emulator.mjs', import.meta.url).href)};
const stage = await sharedNativeStage(${JSON.stringify(f.root)}, ${JSON.stringify(artifactDir)}, ${JSON.stringify(args)});
process.on('message', message => {
  if (message.kind === 'shared-native-emulator-ready') process.disconnect();
});
process.send({ kind: 'shared-native-emulator-request', stage });
`;
    let opens = 0;
    const run = executeSharedNative(['--input-type=module', '-e', code], {
      root: f.root, log, artifactDir, stage, env: { ...process.env, GITHUB_ACTIONS: ci },
      controller: { async open() { opens++; return { scope: {}, release() {} }; } },
    });
    if (accepted) await run;
    else {
      await assert.rejects(run, /Check failed/);
      assert.match(await readFile(log, 'utf8'), /exact current owned native profile/);
    }
    assert.equal(opens, accepted ? 1 : 0);
  }
});

test('native child requests the transport after preparation and releases it on failure', async t => {
  const f = await fixture(t);
  const stage = 'native-queue';
  const prepared = path.join(f.root, 'prepared');
  const log = path.join(f.run, stage + '.log');
  const artifactDir = f.stage(stage);
  const code = [
    "const fs = require('node:fs');",
    'const stage = process.env.CODEX_MOBILE_SHARED_NATIVE_EMULATOR;',
    "fs.writeFileSync(" + JSON.stringify(prepared) + ", 'ready');",
    "process.on('message', message => {",
    "  if (message.kind !== 'shared-native-emulator-ready' || message.stage !== stage) return;",
    '  process.exitCode = 7;',
    '  process.disconnect();',
    '});',
    "process.send({ kind: 'shared-native-emulator-request', stage });",
  ].join('\n');
  const events = [];
  const controller = {
    async open(options) {
      assert.equal(options.artifactDir, artifactDir);
      assert.equal(await readFile(prepared, 'utf8'), 'ready');
      events.push('open');
      return { scope: {}, release: () => events.push('release') };
    },
  };
  await assert.rejects(executeSharedNative(['-e', code], {
    root: f.root, log, env: process.env, controller, stage, artifactDir,
  }), /Check failed/);
  assert.deepEqual(events, ['open', 'release']);
});

test('the shared native controller forwards interruption and drains the child lease', async t => {
  const f = await fixture(t);
  const stage = 'native-queue';
  const log = path.join(f.run, stage + '.log');
  const interruption = new AbortController();
  const events = [];
  const code = `
process.on('message', message => {
  if (message.kind !== 'shared-native-emulator-abort') return;
  console.log('Received interruption');
  process.exitCode = 1;
  process.disconnect();
});
process.send({ kind: 'shared-native-emulator-request', stage: process.env.CODEX_MOBILE_SHARED_NATIVE_EMULATOR });
`;
  const controller = {
    signal: interruption.signal,
    async open() {
      events.push('open');
      interruption.abort(Error('Synthetic validation interruption.'));
      return { scope: {}, release: () => events.push('release') };
    },
  };
  await assert.rejects(executeSharedNative(['-e', code], {
    root: f.root, log, env: process.env, controller, stage, artifactDir: f.stage(stage),
  }), /Check failed/);
  assert.match(await readFile(log, 'utf8'), /Received interruption/);
  assert.deepEqual(events, ['open', 'release']);
});
