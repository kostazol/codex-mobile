import { spawn, spawnSync } from 'node:child_process';
import { mkdir, open } from 'node:fs/promises';
import { createServer } from 'node:net';
import { availableParallelism } from 'node:os';
import path from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { exists, run, win } from './bootstrap.mjs';

export const ownedAndroidSerial = 'emulator-5580';
export const androidEmulatorRenderer = win ? 'auto' : 'software';
export const androidEmulatorCores = Math.min(4, availableParallelism());
export const ownedPlayBuild = Object.freeze({
  api: '35',
  abi: 'x86_64',
  device: 'emu64xa',
  model: 'sdk_gphone64_x86_64',
  fingerprint: 'google/sdk_gphone64_x86_64/emu64xa:15/AE3A.240806.036/12592187:user/release-keys',
});

export function ownedAdbEnvironment(port) {
  return {
    ANDROID_ADB_SERVER_PORT: String(port), ADB_SERVER_SOCKET: 'tcp:127.0.0.1:' + port,
    ADB_EMU: '0', ADB_USB: '0', ADB_MDNS_AUTO_CONNECT: '',
  };
}

export function ownedAdbConnection(port) {
  return ['-H', '127.0.0.1', '-P', String(port)];
}

export function assertOwnedAndroidDevice(adb, serial) {
  const devices = adb(['devices']).split(/\r?\n/).slice(1)
    .map(line => line.trim().split(/\s+/)[0]).filter(Boolean);
  if (devices.length !== 1 || devices[0] !== serial)
    throw Error('Isolated ADB discovered an out-of-scope transport; stop before installing or clearing app data.');
}

async function spawnLogged(executable, args, env, file) {
  const log = await open(file, 'w');
  try {
    const child = spawn(executable, args, { env, windowsHide: true, stdio: ['ignore', log.fd, log.fd] });
    const task = { child };
    child.once('error', error => { task.error = error; });
    task.closed = new Promise(resolve => child.once('close', resolve));
    return task;
  } finally {
    await log.close();
  }
}

function alive(task) {
  return task && !task.error && task.child.exitCode === null && task.child.signalCode === null;
}

async function stopOwnedProcess(task, request) {
  if (!task) return;
  if (alive(task)) {
    try { request(); } catch { task.child.kill(); }
  }
  if (await Promise.race([task.closed.then(() => true), delay(5000, false, { ref: false })])) return;
  if (alive(task)) task.child.kill('SIGKILL');
  if (!await Promise.race([task.closed.then(() => true), delay(5000, false, { ref: false })]))
    throw Error('Owned Android process did not exit: ' + task.child.pid);
}

export async function startOwnedAndroidEmulator({ env: baseEnv, out, visible = false, signal }) {
  signal?.throwIfAborted();
  const reservation = createServer();
  await new Promise((resolve, reject) => {
    reservation.once('error', reject);
    reservation.listen(0, '127.0.0.1', resolve);
  });
  const port = reservation.address().port;
  await new Promise((resolve, reject) => reservation.close(error => error ? reject(error) : resolve()));
  const env = { ...baseEnv, ...ownedAdbEnvironment(port) };
  const serial = ownedAndroidSerial;
  const connection = ownedAdbConnection(port);
  const adb = path.join(env.ANDROID_HOME, 'platform-tools', win ? 'adb.exe' : 'adb');
  const emulator = path.join(env.ANDROID_HOME, 'emulator', win ? 'emulator.exe' : 'emulator');
  let server, device, closing;
  const command = (args, timeout = 30000) => {
    const result = spawnSync(adb, [...connection, '-s', serial, ...args], { env, encoding: 'utf8', windowsHide: true, timeout });
    if (result.status !== 0) throw Error('Owned ADB ' + args[0] + ' failed.', { cause: result.error });
    return result.stdout;
  };
  const close = () => closing ??= (async () => {
    try {
      await stopOwnedProcess(device, () => command(['emu', 'kill'], 5000));
    } finally {
      await stopOwnedProcess(server, () => command(['kill-server'], 5000));
    }
  })();
  try {
    signal?.throwIfAborted();
    // ADB on Windows requires a port-only listener. Clients use the explicit loopback address.
    server = await spawnLogged(adb, ['-L', 'tcp:' + port, '--one-device', serial, 'server', 'nodaemon'], env, path.join(out, 'adb-server.log'));
    await delay(250, undefined, { signal });
    if (!alive(server)) throw Error('Isolated ADB server failed; inspect adb-server.log.', { cause: server.error });
    // Verify that the listener actually accepts commands before starting QEMU.
    command(['devices'], 5000);
    for (let attempt = 1; ; attempt++) {
      signal?.throwIfAborted();
      const acceleration = spawnSync(emulator, ['-accel-check'], { encoding: 'utf8', env, windowsHide: true, timeout: 30000 });
      if (acceleration.status === 0) break;
      const detail = [acceleration.error?.code, acceleration.signal, acceleration.stdout?.trim(), acceleration.stderr?.trim()].filter(Boolean).join('\n');
      console.warn('Emulator acceleration probe ' + attempt + ' failed: ' + detail.slice(-2000));
      if (attempt === 3) throw Error('WHPX/KVM unavailable. Use the UI CI runner or --serial <authorized device>. No driver or virtualization setting was changed.');
      await delay(2000, undefined, { signal });
    }
    const avdName = 'codex-play-api35';
    const avdPath = path.join(env.ANDROID_AVD_HOME, avdName + '.avd');
    await mkdir(env.ANDROID_AVD_HOME, { recursive: true });
    if (!await exists(path.join(avdPath, 'config.ini'))) {
      const avdmanager = path.join(env.ANDROID_HOME, 'cmdline-tools/latest/bin', win ? 'avdmanager.bat' : 'avdmanager');
      const systemImage = 'google_apis_playstore';
      if (!await exists(path.join(env.ANDROID_HOME, 'system-images/android-35/google_apis_playstore/x86_64/package.xml')))
        throw Error('Run bootstrap --ui before starting the owned Play emulator.');
      const args = ['create', 'avd', '--name', avdName, '--package', 'system-images;android-35;' + systemImage + ';x86_64', '--device', 'pixel_2', '--path', avdPath];
      if (win) run(process.env.ComSpec || 'cmd.exe', ['/d', '/c', avdmanager, ...args], { env, input: 'no\n', stdio: ['pipe', 'inherit', 'inherit'] });
      else run(avdmanager, args, { env, input: 'no\n', stdio: ['pipe', 'inherit', 'inherit'] });
    }
    signal?.throwIfAborted();
    // The cold boot cannot save a Quick Boot snapshot. Disable its RAM file too.
    device = await spawnLogged(emulator, ['-avd', avdName, '-port', '5580', ...(visible ? [] : ['-no-window']), '-no-audio', '-no-boot-anim',
      '-no-snapshot', '-feature', '-QuickbootFileBacked', '-gpu', androidEmulatorRenderer, '-accel', 'on', '-memory', '2048',
      '-partition-size', '1536', '-cores', String(androidEmulatorCores), '-camera-back', 'none', '-camera-front', 'none'],
    env, path.join(out, 'emulator.log'));
    console.log('Booting isolated API 35 emulator.');
    const deadline = Date.now() + 150000;
    for (;;) {
      signal?.throwIfAborted();
      if (!alive(server)) throw Error('Isolated ADB server exited; inspect adb-server.log.', { cause: server.error });
      if (!alive(device)) throw Error('Emulator exited before boot; inspect emulator.log.', { cause: device.error });
      try { if (command(['shell', 'getprop', 'sys.boot_completed'], 3000).trim() === '1') break; } catch {}
      if (Date.now() > deadline) throw Error('Emulator boot exceeded 150 seconds.');
      await delay(2000, undefined, { signal });
    }
    const verify = () => {
      if (!alive(device)) throw Error('The owned Android emulator is unavailable.');
      if (!alive(server)) throw Error('The owned ADB server is unavailable.');
      assertOwnedAndroidDevice(command, serial);
    };
    verify();
    const properties = {
      api: 'ro.build.version.sdk', abi: 'ro.product.cpu.abi', device: 'ro.product.device',
      model: 'ro.product.model', fingerprint: 'ro.build.fingerprint',
    };
    for (const [key, property] of Object.entries(properties)) {
      if (command(['shell', 'getprop', property]).trim() !== ownedPlayBuild[key])
        throw Error('The owned Android emulator does not match the pinned Google Play image: ' + property);
    }
    return {
      scope: { port, serial, adbServerPid: server.child.pid, emulatorPid: device.child.pid },
      verify, close,
    };
  } catch (error) {
    try { await close(); } catch (cleanup) {
      throw new AggregateError([error, cleanup], 'Owned Android emulator startup and cleanup failed.');
    }
    throw error;
  }
}
