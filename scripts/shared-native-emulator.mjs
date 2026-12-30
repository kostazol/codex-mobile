import { spawn } from 'node:child_process';
import { closeSync, openSync } from 'node:fs';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { assertOwnedRun } from './impact-acceptance-host.mjs';
import { ownedAndroidSerial, startOwnedAndroidEmulator } from './owned-android-emulator.mjs';
import { assertReleasePath } from './release-paths.mjs';

const envKey = 'CODEX_MOBILE_SHARED_NATIVE_EMULATOR';
const requestKind = 'shared-native-emulator-request';
const readyKind = 'shared-native-emulator-ready';
const abortKind = 'shared-native-emulator-abort';
const profiles = new Map([
  ['composer', '--composer-send-only'],
  ['queue', '--queue-layout-only'],
  ['storage-recovery', '--storage-recovery-only'],
  ['lazy', '--lazy-history-only'],
  ['confirmations', '--pending-confirmation-only'],
  ['questions', '--question-answer-only'],
]);
const selectedNativeStages = new Set(['native-apk', 'native-server', 'native-smoke']);

function profileFlag(id) {
  const profile = /^native-(?:server-)?([a-z-]+)$/.exec(id)?.[1];
  return profiles.get(profile);
}

export function canShareNativeEmulator(stage) {
  if (stage.dotnet !== true || stage._upgrade?.upgradeFrom) return false;
  if (selectedNativeStages.has(stage.id))
    return stage.kind === 'native' && stage.args === undefined && Array.isArray(stage.tests) && stage.tests.length > 0;
  const flag = profileFlag(stage.id);
  return Boolean(flag && stage.kind === 'legacy-ui' &&
    stage.args?.length === 2 && stage.args[0] === flag && stage.args[1] === '--csharp-server');
}

export async function sharedNativeStage(root, out, args) {
  const stage = process.env[envKey];
  if (stage === undefined) return null;
  const directory = path.dirname(out);
  const selected = selectedNativeStages.has(stage);
  const selectionFile = path.join(directory, stage + '-selection.json');
  const offset = selected ? 2 : 1;
  const matchingProfile = selected
    ? args[0] === '--impact-selection' && args[1] && path.resolve(args[1]) === selectionFile
    : Boolean(profileFlag(stage) && args[0] === profileFlag(stage));
  if (!matchingProfile || !process.send || !process.connected || process.env.GITHUB_ACTIONS === 'true' ||
      path.basename(out) !== stage + '-artifacts' || args.length !== offset + 4 ||
      args[offset] !== '--csharp-server' || args[offset + 1] !== '--prepared-apk' ||
      args[offset + 2] !== '--evidence-dir' || !args[offset + 3] || path.resolve(args[offset + 3]) !== out)
    throw Error('Shared emulator requires the exact current owned native profile.');
  await assertOwnedRun(root, directory, process.ppid, true);
  if (selected) await assertReleasePath(selectionFile, [path.join(root, '.local/bff')]);
  return stage;
}

export function assertNoSharedNativeReverse(adb) {
  if (adb(['reverse', '--list']).trim()) throw Error('Shared emulator retained an unexpected fixture transport.');
}

/** Reset both packages and transient UI between independent current-APK profiles. */
export function resetSharedNativeDevice(adb, packageName) {
  adb(['shell', 'cmd', 'statusbar', 'collapse']);
  adb(['shell', 'input', 'keyevent', 'KEYCODE_HOME']);
  for (const target of [packageName, packageName + '.test']) {
    if (adb(['shell', 'pm', 'clear', target]).trim() !== 'Success')
      throw Error('Could not reset Android package ' + target);
  }
  adb(['shell', 'rm', '-f', '/sdcard/Download/mobile-composer-probe.txt', '/sdcard/Download/mobile-composer-second.txt']);
  adb(['logcat', '-c']);
}

export function watchSharedNativeAbort(abort) {
  const receive = message => {
    if (message?.kind === abortKind) abort(Error('Shared Android profile interrupted.'));
  };
  const disconnect = () => abort(Error('Shared Android emulator owner disconnected.'));
  process.on('message', receive);
  process.on('disconnect', disconnect);
  return () => {
    process.off('message', receive);
    process.off('disconnect', disconnect);
  };
}

export async function requestSharedNativeTransport(stage, signal) {
  signal.throwIfAborted();
  const { promise, resolve, reject } = Promise.withResolvers();
  const onAbort = () => reject(signal.reason);
  const receive = message => {
    if (message?.kind !== readyKind || message.stage !== stage) return;
    if (message.failed) reject(Error('Shared emulator startup failed; inspect shared-native-emulator logs.'));
    else resolve(message.scope);
  };
  process.on('message', receive);
  signal.addEventListener('abort', onAbort, { once: true });
  try {
    process.send({ kind: requestKind, stage }, error => { if (error) reject(error); });
    const scope = await promise;
    if (scope?.ownerPid !== process.ppid || scope.serial !== ownedAndroidSerial ||
        !Number.isInteger(scope.port) || scope.port < 1024 || scope.port > 65535 ||
        !Number.isInteger(scope.adbServerPid) || scope.adbServerPid <= 0 ||
        !Number.isInteger(scope.emulatorPid) || scope.emulatorPid <= 0)
      throw Error('Invalid shared emulator transport.');
    if (new Set([scope.ownerPid, scope.adbServerPid, scope.emulatorPid]).size !== 3)
      throw Error('Shared emulator processes must have separate identities.');
    for (const pid of [scope.adbServerPid, scope.emulatorPid]) process.kill(pid, 0);
    return scope;
  } finally {
    process.off('message', receive);
    signal.removeEventListener('abort', onAbort);
  }
}

export function createSharedNativeEmulator(root, runDirectory, { signal, start = startOwnedAndroidEmulator } = {}) {
  const logs = path.join(runDirectory, 'shared-native-emulator');
  let emulator, active, closing, boot;
  const metadata = {};
  const release = lease => {
    if (active === lease) active = null;
    lease.resolve();
  };
  return {
    signal,
    async open({ artifactDir, workerEnvironment, workerSignal }) {
      if (closing || active) throw Error('Shared emulator is closing or already has a native worker.');
      const stage = path.basename(artifactDir).replace(/-artifacts$/, '');
      if ((!profileFlag(stage) && !selectedNativeStages.has(stage)) || artifactDir !== path.join(runDirectory, stage + '-artifacts'))
        throw Error('Shared emulator requires its exact owned stage evidence path.');
      const lease = Promise.withResolvers();
      const bootSignal = AbortSignal.any([signal, workerSignal].filter(Boolean));
      active = lease;
      try {
        bootSignal.throwIfAborted();
        await assertOwnedRun(root, runDirectory, process.pid, true);
        await assertReleasePath(artifactDir, [path.join(root, '.local/bff')]);
        if (!emulator) {
          if (boot !== undefined) throw Error('Shared emulator startup already failed.');
          await assertReleasePath(logs, [path.join(root, '.local/bff')]);
          await mkdir(logs);
          boot = performance.now();
          metadata.bootStartedAt = new Date().toISOString();
          emulator = await start({ env: workerEnvironment, out: logs, signal: bootSignal });
          metadata.readyAt = new Date().toISOString();
          metadata.bootElapsedMs = Math.round(performance.now() - boot);
          metadata.scope = { ...emulator.scope, ownerPid: process.pid };
        }
        bootSignal.throwIfAborted();
        emulator.verify();
        return { scope: metadata.scope, release: () => release(lease) };
      } catch (error) {
        release(lease);
        throw error;
      }
    },
    close() {
      closing ??= (async () => {
        await active?.promise;
        if (boot === undefined) return;
        const shutdown = performance.now();
        metadata.closeStartedAt = new Date().toISOString();
        try {
          await emulator?.close();
          metadata.closed = Boolean(emulator);
        } finally {
          metadata.closedAt = new Date().toISOString();
          metadata.closeElapsedMs = Math.round(performance.now() - shutdown);
          await writeFile(path.join(logs, 'summary.json'), JSON.stringify(metadata, null, 2), { flag: 'wx' });
        }
      })();
      return closing;
    },
  };
}

export async function executeSharedNative(args, { root, log, env, controller, stage, artifactDir }) {
  const fd = openSync(log, 'w');
  try {
    const child = spawn(process.execPath, args, {
      cwd: root, env: { ...env, [envKey]: stage }, windowsHide: true, stdio: ['ignore', fd, fd, 'ipc'],
    });
    let failure, task, lease;
    const send = message => {
      if (child.connected) child.send(message, error => { failure ??= error || undefined; });
    };
    const onAbort = () => send({ kind: abortKind });
    const signal = controller.signal;
    const worker = new AbortController();
    const exited = new Promise(resolve => {
      child.once('error', error => { failure ??= error; });
      child.once('close', status => {
        worker.abort(Error('Native profile exited.'));
        resolve(status);
      });
    });
    child.on('message', message => {
      if (message?.kind !== requestKind || message.stage !== stage || task) return;
      task = (async () => {
        try {
          lease = await controller.open({ artifactDir, workerEnvironment: env, workerSignal: worker.signal });
          send({ kind: readyKind, stage, scope: lease.scope });
        } catch (error) {
          failure ??= error;
          send({ kind: readyKind, stage, failed: true });
        }
      })();
    });
    signal?.addEventListener('abort', onAbort, { once: true });
    if (signal?.aborted) onAbort();
    try {
      const status = await exited;
      await task;
      if (failure || status !== 0 || !lease)
        throw Error('Check failed; inspect ' + path.relative(root, log), { cause: failure });
    } finally {
      signal?.removeEventListener('abort', onAbort);
      lease?.release();
    }
  } finally {
    closeSync(fd);
  }
}
