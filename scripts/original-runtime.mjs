import { spawn, spawnSync } from 'node:child_process';
import { mkdir, readFile, realpath, open, writeFile, unlink } from 'node:fs/promises';
import { createServer } from 'node:net';
import { setTimeout as delay } from 'node:timers/promises';
import path from 'node:path';
import { parseArgs } from 'node:util';
import { environment, exists, root, run, win } from './bootstrap.mjs';
import { inspectAndroidReference } from './android-reference.mjs';

// Compatibility probe only. It never signs in, opens a remote chat or sends a
// prompt. Capture files can contain private content if this AVD was signed in by
// its owner, so keep them in .local and never publish them as CI artifacts.
const { values } = parseArgs({ options: { 'package-dir': { type: 'string' }, output: { type: 'string' }, 'settle-seconds': { type: 'string', default: '30' }, interactive: { type: 'boolean', default: false }, 'display-size': { type: 'string' }, 'google-play': { type: 'boolean', default: false } } });
if (!values['package-dir'] || !values.output) throw new Error('Required: --package-dir DIRECTORY --output NEW-DIRECTORY-UNDER-.local');
if (values.interactive && !values['google-play']) throw new Error('Original-app login requires --google-play. The Google APIs image has a LicenseChecker stub, not a working Play Store.');
const settleSeconds = Number(values['settle-seconds']);
if (!/^\d+$/.test(values['settle-seconds']) || !Number.isInteger(settleSeconds) || settleSeconds < 1 || settleSeconds > 120) throw new Error('--settle-seconds must be 1–120.');
const displaySize = values['display-size']?.match(/^(\d{3,4})x(\d{3,4})$/)?.slice(1).map(Number);
if (values['display-size'] !== undefined && (!displaySize || displaySize.some(n => n < 240 || n > 4096))) throw new Error('--display-size must be WIDTHxHEIGHT, each 240–4096 pixels. It does not set density or font scale.');
const out = path.resolve(values.output), local = await realpath(path.join(root, '.local'));
if (await exists(out) || path.dirname(out) === out) throw new Error('Choose a new output directory. Existing evidence is never overwritten.');
const parent = await realpath(path.dirname(out));
if (parent !== local && !parent.startsWith(local + path.sep)) throw new Error('Runtime evidence must remain under .local. Its parent must exist.');
await mkdir(out);
const env = await environment(), emulatorPort = values['google-play'] ? 5584 : 5582;
const serial = `emulator-${emulatorPort}`, avdName = values['google-play'] ? 'codex-original-play-api35' : 'codex-original-api35';
const adb = path.join(env.ANDROID_HOME, 'platform-tools', win ? 'adb.exe' : 'adb');
const emulatorBin = path.join(env.ANDROID_HOME, 'emulator', win ? 'emulator.exe' : 'emulator');
const lock = JSON.parse(await readFile(path.join(root, 'scripts/toolchain.lock.json'), 'utf8'));
const imageSpec = values['google-play'] ? lock.playReferenceImage : lock.referenceImage;
const image = path.join(env.ANDROID_HOME, imageSpec.destination);
const stamp = JSON.parse(await readFile(path.join(image, '.codex-mobile-integrity.json'), 'utf8'));
if (stamp.checksum !== imageSpec.checksum) throw new Error('Run reference-bootstrap with the same --google-play option for the pinned image.');
const packageDir = await realpath(values['package-dir']);
const baseline = JSON.parse(await readFile(path.join(root, 'docs/reference/chatgpt-android.json'), 'utf8'));
const inspected = await inspectAndroidReference({ packageDir, baseline });
await writeFile(path.join(out, 'package.json'), JSON.stringify(inspected, null, 2));
if (inspected.comparison !== 'unchanged') throw new Error('APK differs from the recorded reference; inspect and record it before runtime observation.');
let emulator, adbServer, adbPort, ownedLock;
const lockPath = path.join(env.ANDROID_AVD_HOME, `${avdName}.probe.lock`);
const result = { startedAt: new Date().toISOString(), versionName: inspected.versionName, packageInventorySha256: inspected.inventorySha256,
  image: imageSpec.id, imageRevision: imageSpec.version, installed: false, processRunning: null,
  settleSeconds, interactive: values.interactive, remoteComposerObserved: false, uiEquivalence: 'unverified' };
function adbRun(args, timeout = 30000, binary = false) {
  const r = spawnSync(adb, ['-P', String(adbPort), '-s', serial, ...args], { env, encoding: binary ? undefined : 'utf8', windowsHide: true, timeout, maxBuffer: 16 * 1024 * 1024 });
  if (r.error || r.status !== 0) throw new Error(`ADB ${args[0]} failed: ${String(r.stderr || r.error?.message || '').slice(0, 350)}`);
  return r.stdout;
}
async function freePort(port) {
  const server = createServer();
  await new Promise((resolve, reject) => { server.once('error', reject); server.listen(port, '127.0.0.1', resolve); });
  const assigned = server.address().port;
  await new Promise(resolve => server.close(resolve));
  return assigned;
}
try {
  await mkdir(env.ANDROID_AVD_HOME, { recursive: true });
  ownedLock = await open(lockPath, 'wx');
  await ownedLock.writeFile(String(process.pid));
  await freePort(emulatorPort); await freePort(emulatorPort + 1);
  if (spawnSync(emulatorBin, ['-accel-check'], { env, windowsHide: true }).status !== 0) throw new Error('Acceleration unavailable. No driver or system setting was changed.');
  const avdPath = path.join(env.ANDROID_AVD_HOME, `${avdName}.avd`);
  if (!await exists(path.join(avdPath, 'config.ini'))) {
    const manager = path.join(env.ANDROID_HOME, 'cmdline-tools/latest/bin', win ? 'avdmanager.bat' : 'avdmanager');
    const args = ['create', 'avd', '--name', avdName, '--package', imageSpec.id, '--device', 'pixel_2', '--path', avdPath];
    if (win) run(process.env.ComSpec || 'cmd.exe', ['/d', '/c', manager, ...args], { env, input: 'no\n', stdio: ['pipe', 'inherit', 'inherit'] });
    else run(manager, args, { env, input: 'no\n', stdio: ['pipe', 'inherit', 'inherit'] });
  }
  const config = await readFile(path.join(avdPath, 'config.ini'), 'utf8');
  const imageDir = config.match(/^image\.sysdir\.1\s*=\s*(.+)$/m)?.[1].trim().replaceAll('\\', '/').replace(/\/$/, '');
  if (imageDir !== imageSpec.destination) throw new Error('Existing reference AVD points to a different image. Nothing was reset.');
  // avdmanager's Pixel 2 profile disables host typing by default. Correct only
  // this owned, stopped reference AVD; never reset app data to repair input.
  const settings = { 'hw.keyboard': 'yes', 'hw.keyboard.lid': 'no',
    ...(displaySize ? { 'hw.lcd.width': String(displaySize[0]), 'hw.lcd.height': String(displaySize[1]), 'showDeviceFrame': 'no' } : {}) };
  await writeFile(path.join(out, 'avd-config-before.ini'), config);
  let nextConfig = config;
  for (const [key, value] of Object.entries(settings)) {
    const pattern = new RegExp(`^${key.replaceAll('.', '\\.')}\\s*=.*$`, 'm');
    nextConfig = pattern.test(nextConfig) ? nextConfig.replace(pattern, `${key} = ${value}`) : `${nextConfig.trimEnd()}\n${key} = ${value}\n`;
  }
  if (nextConfig !== config) await writeFile(path.join(avdPath, 'config.ini'), nextConfig);
  result.avdSettings = settings;
  adbPort = await freePort(0);
  env.ANDROID_ADB_SERVER_PORT = String(adbPort);
  env.ADB_SERVER_SOCKET = `tcp:127.0.0.1:${adbPort}`;
  const adbLog = await open(path.join(out, 'adb.log'), 'w');
  adbServer = spawn(adb, ['-L', `tcp:${adbPort}`, '--one-device', serial, 'server', 'nodaemon'], { env, windowsHide: true, stdio: ['ignore', adbLog.fd, adbLog.fd] });
  await adbLog.close(); await delay(300);
  if (adbServer.exitCode != null) throw new Error('Isolated ADB exited.');
  const emulatorLog = await open(path.join(out, 'emulator.log'), 'w');
  emulator = spawn(emulatorBin, ['-avd', avdName, '-port', String(emulatorPort), ...(values.interactive ? [] : ['-no-window']),
    '-no-audio', '-no-boot-anim', '-no-snapshot', '-feature', '-QuickbootFileBacked', '-gpu', win ? 'auto' : 'software',
    '-accel', 'on', '-memory', '2048', '-partition-size', '1536', '-cores', '4', '-camera-back', 'none', '-camera-front', 'none'],
  { env, windowsHide: true, stdio: ['ignore', emulatorLog.fd, emulatorLog.fd] });
  await emulatorLog.close();
  console.log('Booting separate original-app AVD.');
  const deadline = Date.now() + 150000;
  while (true) {
    if (emulator.exitCode != null || adbServer.exitCode != null) throw new Error('Reference emulator/ADB exited before boot.');
    try { if (adbRun(['shell', 'getprop', 'sys.boot_completed'], 3000).trim() === '1') break; } catch {}
    if (Date.now() > deadline) throw new Error('Reference boot exceeded 150 seconds.');
    await delay(2000);
  }
  result.device = Object.fromEntries(['ro.product.cpu.abilist', 'ro.dalvik.vm.native.bridge', 'ro.build.version.sdk', 'ro.build.fingerprint', 'persist.sys.locale'].map(key => [key, adbRun(['shell', 'getprop', key]).trim()]));
  result.playStore = adbRun(['shell', 'dumpsys', 'package', 'com.android.vending']).split(/\r?\n/).map(line => line.trim()).filter(line => /^(codePath|versionName|versionCode)=/.test(line));
  if (values['google-play'] && (!result.playStore.length || result.playStore.some(line => /LicenseChecker/.test(line)))) throw new Error('The selected reference image lacks a full Play Store; do not ask the owner to retry login.');
  if (values.interactive) adbRun(['shell', 'settings', 'put', 'secure', 'show_ime_with_hard_keyboard', '1']);
  result.display = { size: adbRun(['shell', 'wm', 'size']).trim(), density: adbRun(['shell', 'wm', 'density']).trim(), fontScale: adbRun(['shell', 'settings', 'get', 'system', 'font_scale']).trim(), ime: adbRun(['shell', 'settings', 'get', 'secure', 'default_input_method']).trim() };
  adbRun(['shell', 'input', 'keyevent', '82']);
  const installed = adbRun(['install-multiple', '-r', ...inspected.packages.map(entry => path.join(packageDir, entry.file))], 120000);
  await writeFile(path.join(out, 'install.txt'), installed);
  if (!installed.includes('Success')) throw new Error('Reference installation did not report success.');
  result.installed = true;
  const component = adbRun(['shell', 'cmd', 'package', 'resolve-activity', '--brief', '-a', 'android.intent.action.MAIN', '-c', 'android.intent.category.LAUNCHER', baseline.packageName]).trim().split(/\r?\n/).at(-1);
  if (!/^com\.openai\.chatgpt\/[A-Za-z0-9_.$]+$/.test(component)) throw new Error('No verified original launcher component.');
  result.launcher = component;
  await writeFile(path.join(out, 'launch.txt'), adbRun(['shell', 'am', 'start', '-W', '-n', component], 60000));
  if (values.interactive) {
    // The owner enters credentials directly. Do not capture screenshots, UI
    // hierarchies or app logs while an authentication form may be visible.
    await writeFile(path.join(out, 'control.json'), JSON.stringify({ serial, adbPort, avdName, launcher: component, ownerPid: process.pid, display: result.display, avdSettings: result.avdSettings, playStore: result.playStore }, null, 2));
    console.log('Original app window is open for its owner. No automatic authentication capture. Close the emulator window to stop this runner.');
    await new Promise(resolve => {
      const done = () => { process.off('SIGINT', done); process.off('SIGTERM', done); emulator.off('exit', done); resolve(); };
      process.once('SIGINT', done); process.once('SIGTERM', done); emulator.once('exit', done);
      if (emulator.exitCode != null) done();
    });
  } else {
  await delay(settleSeconds * 1000);
  try { result.processRunning = Boolean(adbRun(['shell', 'pidof', baseline.packageName]).trim()); } catch {}
  await writeFile(path.join(out, 'screen.png'), adbRun(['exec-out', 'screencap', '-p'], 15000, true));
  try { adbRun(['shell', 'uiautomator', 'dump', '/sdcard/original-reference.xml'], 15000); await writeFile(path.join(out, 'screen.xml'), adbRun(['shell', 'cat', '/sdcard/original-reference.xml'])); } catch (error) { result.hierarchyError = error.message; }
  await writeFile(path.join(out, 'logcat.txt'), adbRun(['logcat', '-d', '-t', '1200'], 15000));
  console.log(`Original installed=${result.installed}, processRunning=${result.processRunning}. Inspect private screenshot; no Remote UI equivalence established.`);
  }
} catch (error) { result.failure = error.message; throw error;
} finally {
  if (emulator) { try { adbRun(['emu', 'kill'], 5000); } catch { emulator.kill(); } }
  adbServer?.kill();
  if (ownedLock) { await ownedLock.close(); await unlink(lockPath); }
  result.finishedAt = new Date().toISOString();
  await writeFile(path.join(out, 'result.json'), JSON.stringify(result, null, 2));
}
