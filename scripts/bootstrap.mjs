import { createHash } from 'node:crypto';
import { createReadStream, createWriteStream } from 'node:fs';
import { access, copyFile, mkdir, mkdtemp, readFile, readdir, rename, rm, writeFile, stat, unlink } from 'node:fs/promises';
import path from 'node:path';
import { spawn, spawnSync } from 'node:child_process';
import { pipeline } from 'node:stream/promises';
import { fileURLToPath } from 'node:url';

export const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
export const win = process.platform === 'win32';
export const toolsRoot = path.resolve(process.env.CODEX_MOBILE_TOOLS || path.join(root, '.tools'));
export const exists = async p => { try { await access(p); return true; } catch { return false; } };
export function run(exe, args, options = {}) {
  const result = spawnSync(exe, args, { cwd: root, stdio: 'inherit', windowsHide: true, ...options });
  if (result.error) throw result.error;
  if (result.status !== 0) throw new Error(`${path.basename(exe)} exited ${result.status}`);
  return result;
}
export async function digest(file, algorithm = 'sha256') {
  const hash = createHash(algorithm);
  for await (const chunk of createReadStream(file)) hash.update(chunk);
  return hash.digest('hex');
}
async function rangeDownload(url, part) {
  const curl = win ? 'curl.exe' : 'curl';
  const head = spawnSync(curl, ['--head', '--location', '--silent', '--show-error', '--max-time', '30', url], { encoding: 'utf8', windowsHide: true });
  const sizes = [...(head.stdout || '').matchAll(/content-length:\s*(\d+)/gi)];
  const size = Number(sizes.at(-1)?.[1]);
  if (head.status !== 0 || !Number.isSafeInteger(size) || size < 1) throw new Error('Cannot determine pinned archive size');
  const chunkSize = 8 * 1024 * 1024;
  const chunks = Array.from({ length: Math.ceil(size / chunkSize) }, (_, i) => ({ start: i * chunkSize, end: Math.min((i + 1) * chunkSize, size) - 1, file: `${part}.${i}` }));
  let index = 0;
  await Promise.all(Array.from({ length: Math.min(4, chunks.length) }, async () => {
    while (index < chunks.length) {
      const c = chunks[index++];
      if (await exists(c.file) && (await stat(c.file)).size === c.end - c.start + 1) continue;
      await new Promise((resolve, reject) => {
        const child = spawn(curl, ['--fail', '--location', '--silent', '--show-error', '--connect-timeout', '20', '--max-time', '180', '--range', `${c.start}-${c.end}`, '--output', c.file, url], { windowsHide: true, stdio: ['ignore', 'ignore', 'inherit'] });
        child.on('error', reject); child.on('exit', code => code === 0 ? resolve() : reject(new Error(`Range download exited ${code}`)));
      });
      if ((await stat(c.file)).size !== c.end - c.start + 1) throw new Error('Download server ignored byte range');
    }
  }));
  await assembleChunks(chunks.map(c => c.file), part);
  for (const c of chunks) await unlink(c.file);
}
export async function assembleChunks(files, destination) {
  async function* bytes() { for (const file of files) yield* createReadStream(file); }
  await pipeline(bytes(), createWriteStream(destination));
}
export async function download(item, downloads = path.join(toolsRoot, 'downloads')) {
  await mkdir(downloads, { recursive: true });
  const cacheFile = item.cacheFile || path.basename(new URL(item.url).pathname);
  if (!/^[A-Za-z0-9][A-Za-z0-9._+-]*$/.test(cacheFile) || cacheFile === '.' || cacheFile === '..') throw new Error('Invalid managed download cache filename');
  const file = path.join(downloads, cacheFile);
  const algorithm = item.algorithm || 'sha256';
  const maxBytes = item.maxDownloadBytes;
  if (maxBytes !== undefined && (!Number.isSafeInteger(maxBytes) || maxBytes < 1)) throw new Error('Invalid managed download size bound');
  if (await exists(file) && (maxBytes === undefined || (await stat(file)).size <= maxBytes) && await digest(file, algorithm) === item.checksum) return file;
  console.log(`Download ${path.basename(file)}`);
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      const part = `${file}.part`;
      if (maxBytes === undefined) await rangeDownload(item.url, part);
      else {
        run(win ? 'curl.exe' : 'curl', ['--fail', '--location', '--silent', '--show-error',
          '--connect-timeout', '20', '--max-time', '180', '--max-filesize', String(maxBytes),
          '--output', part, item.url]);
        if ((await stat(part)).size > maxBytes) throw new Error('Managed download exceeds its size bound');
      }
      if (await digest(part, algorithm) !== item.checksum) throw new Error(`Integrity mismatch: ${path.basename(file)}`);
      await rename(part, file);
      return file;
    } catch (error) { if (attempt === 2) throw error; console.warn(`Download retry ${attempt + 1}: ${error.message}`); }
  }
}
export async function installArchive(item, destination, { retainDownload = true } = {}) {
  const target = path.resolve(destination);
  if (!target.startsWith(toolsRoot + path.sep)) throw new Error('Tool move escaped its managed directory');
  const stampPath = path.join(target, '.codex-mobile-integrity.json');
  if (await exists(stampPath)) {
    const stamp = JSON.parse(await readFile(stampPath, 'utf8'));
    if (stamp.checksum !== item.checksum) throw new Error(`Pinned tool changed at ${destination}; move it aside explicitly before bootstrap.`);
    return;
  }
  if (await exists(destination)) throw new Error(`Refusing to overwrite unmanaged tool directory: ${destination}`);
  await mkdir(toolsRoot, { recursive: true });
  const stage = await mkdtemp(path.join(toolsRoot, 'stage-'));
  try {
    const archive = await download(item, retainDownload ? undefined : path.join(stage, 'download'));
    const unpacked = path.join(stage, 'unpacked');
    await mkdir(unpacked);
    // Linux ZIP uses unzip to preserve executable permissions required by SDK tools.
    if (!win && archive.endsWith('.zip')) run('unzip', ['-q', archive, '-d', unpacked]);
    else run('tar', ['-xf', archive, '-C', unpacked]);
    const dirs = (await readdir(unpacked, { withFileTypes: true })).filter(d => d.isDirectory() && d.name !== '__MACOSX');
    if (dirs.length !== 1) throw new Error(`Expected one archive root for ${item.url}`);
    const source = path.join(unpacked, dirs[0].name);
    await writeFile(path.join(source, '.codex-mobile-integrity.json'), JSON.stringify(item, null, 2));
    await mkdir(path.dirname(target), { recursive: true });
    await rename(source, target);
  } finally {
    await rm(stage, { recursive: true, force: true, maxRetries: 3 });
  }
}
// The Android 37.1 archive contains source.properties only. Older SDK local
// scanners cannot parse its decimal API level without repository metadata.
export async function registerCompilePlatform(sdk) {
  const folder = path.join(sdk, 'platforms/android-37.1');
  const metadata = path.join(folder, 'package.xml');
  if (await exists(metadata)) return;
  const props = await readFile(path.join(folder, 'source.properties'), 'utf8');
  for (const value of ['AndroidVersion.ApiLevel=37.1', 'Pkg.Revision=1', 'AndroidVersion.ExtensionLevel=23', 'Layoutlib.Api=15'])
    if (!props.split(/\r?\n/).includes(value)) throw Error('Unexpected Android compile platform revision');
  await writeFile(metadata, `<?xml version="1.0" encoding="UTF-8"?>
<r:repository xmlns:r="http://schemas.android.com/repository/android/common/02" xmlns:sdk="http://schemas.android.com/sdk/android/repo/repository2/03" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <localPackage path="platforms;android-37.1" obsolete="false">
    <type-details xsi:type="sdk:platformDetailsType"><api-level>37.1</api-level><extension-level>23</extension-level><base-extension>true</base-extension><layoutlib api="15"/></type-details>
    <revision><major>1</major></revision><display-name>Android SDK Platform 37.1</display-name>
  </localPackage>
</r:repository>`, { flag: 'wx' });
}
async function registerGenericSdkPackage(destination, id, version, label) {
  const metadata = path.join(destination, 'package.xml');
  if (await exists(metadata)) return;
  const parts = version.split('.').map(Number);
  if (parts.some(n => !Number.isSafeInteger(n))) throw new Error('Invalid pinned SDK revision');
  // Official archives may contain only source.properties. Recent SDK tools no
  // longer discover emulator packages from that legacy file. Register the exact
  // downloaded revision, without asking sdkmanager to install an unpinned latest.
  await writeFile(metadata, `<?xml version="1.0" encoding="UTF-8"?>
<r:repository xmlns:r="http://schemas.android.com/repository/android/common/02" xmlns:g="http://schemas.android.com/repository/android/generic/02" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <localPackage path="${id}" obsolete="false"><type-details xsi:type="g:genericDetailsType"/>
    <revision><major>${parts[0]}</major><minor>${parts[1] || 0}</minor><micro>${parts[2] || 0}</micro></revision>
    <display-name>${label}</display-name>
  </localPackage>
</r:repository>`);
}
function javaAt(home) {
  const binary = home ? path.join(home, 'bin', win ? 'java.exe' : 'java') : 'java';
  const result = spawnSync(binary, ['-XshowSettings:properties', '-version'], { encoding: 'utf8', windowsHide: true });
  const output = (result.stdout || '') + (result.stderr || '');
  const version = output.match(/java.version = ([^\r\n]+)/)?.[1]?.trim();
  const actualHome = output.match(/java.home = ([^\r\n]+)/)?.[1]?.trim();
  return result.status === 0 && /^(17|21)\./.test(version || '') ? { home: actualHome, version } : undefined;
}
export async function environment() {
  const file = path.join(root, '.local', 'tool-env.json');
  const state = await exists(file) ? JSON.parse(await readFile(file, 'utf8')) : {};
  const java = javaAt(state.javaHome) || javaAt(process.env.JAVA_HOME) || javaAt(path.join(toolsRoot, 'jdk')) || javaAt();
  const sdk = state.androidHome || process.env.ANDROID_HOME || path.join(toolsRoot, 'android-sdk');
  return { ...process.env, JAVA_HOME: java?.home || '', ANDROID_HOME: sdk, ANDROID_SDK_ROOT: sdk,
    GRADLE_USER_HOME: process.env.CODEX_MOBILE_GRADLE_HOME || path.join(toolsRoot, 'gradle-cache'),
    ANDROID_AVD_HOME: path.join(toolsRoot, 'avd'), ANDROID_USER_HOME: path.join(toolsRoot, 'android-user'),
    PATH: [path.dirname(process.execPath), java?.home && path.join(java.home, 'bin'), path.join(sdk, 'platform-tools'), process.env.PATH].filter(Boolean).join(path.delimiter) };
}
export async function bootstrapReferenceImage(playStore = false) {
  const env = await environment();
  const sdk = path.resolve(env.ANDROID_HOME);
  if (!sdk.startsWith(toolsRoot + path.sep)) throw new Error('Reference images require the project-managed SDK. Run bootstrap --ui first.');
  if (!await exists(path.join(sdk, 'emulator', win ? 'emulator.exe' : 'emulator'))) throw new Error('Run bootstrap --ui before adding a reference image.');
  const lock = JSON.parse(await readFile(path.join(root, 'scripts/toolchain.lock.json'), 'utf8'));
  const selected = playStore ? lock.playReferenceImage : lock.referenceImage;
  await installArchive(selected, path.join(sdk, selected.destination), { retainDownload: false });
  console.log(`Verified optional reference image: ${selected.id} revision ${selected.version}. ARM translation and original-app runtime still require a separate launch check.`);
}
export async function bootstrap(ui = false) {
  if (!['win32', 'linux'].includes(process.platform) || process.arch !== 'x64') throw new Error('Pinned bootstrap supports Windows/Linux x86_64. No system changes were made.');
  const lock = JSON.parse(await readFile(path.join(root, 'scripts', 'toolchain.lock.json'), 'utf8'));
  const os = win ? 'windows' : 'linux';
  let java = javaAt(process.env.JAVA_HOME) || javaAt() || javaAt(path.join(toolsRoot, 'jdk'));
  if (!java) { await installArchive(lock.jdk[os], path.join(toolsRoot, 'jdk')); java = javaAt(path.join(toolsRoot, 'jdk')); }
  if (!java) throw new Error('JDK 17/21 failed validation. Check the downloaded JDK and java -version.');
  let sdk;
  for (const candidate of [process.env.ANDROID_HOME, process.env.LOCALAPPDATA && path.join(process.env.LOCALAPPDATA, 'Android', 'Sdk')].filter(Boolean)) {
    if (await exists(path.join(candidate, 'platforms', 'android-37.1', 'android.jar')) &&
        await exists(path.join(candidate, 'build-tools', '36.0.0', win ? 'aapt2.exe' : 'aapt2')) &&
        await exists(path.join(candidate, 'cmdline-tools', 'latest', 'bin', win ? 'sdkmanager.bat' : 'sdkmanager')) && !ui) { sdk = candidate; break; }
  }
  if (!sdk) {
    sdk = path.join(toolsRoot, 'android-sdk');
    await installArchive(lock.commandLineTools[os], path.join(sdk, 'cmdline-tools', 'latest'));
    const packages = lock.sdk.filter(p => (!p.os || p.os === os) && (ui || !p.ui));
    if (ui) packages.push(lock.playReferenceImage);
    for (const pkg of packages) {
      const destination = path.join(sdk, pkg.destination);
      const retainDownload = pkg.id !== 'emulator' && pkg !== lock.playReferenceImage;
      await installArchive(pkg, destination, { retainDownload });
      if (pkg.id === 'platforms;android-37.1') await registerCompilePlatform(sdk);
      if (pkg.id === 'emulator') await registerGenericSdkPackage(destination, pkg.id, pkg.version, 'Android Emulator');
    }
  }
  await mkdir(path.join(root, '.local'), { recursive: true });
  await writeFile(path.join(root, '.local', 'tool-env.json'), JSON.stringify({ javaHome: java.home, androidHome: sdk }, null, 2));
  const env = await environment();
  // Prefill the wrapper's distribution cache with an upstream-hash-verified
  // archive. Range downloads also work on networks that stall large transfers.
  const gradleKey = BigInt('0x' + createHash('md5').update(lock.gradle.url).digest('hex')).toString(36);
  const gradleDir = path.join(env.GRADLE_USER_HOME, 'wrapper/dists', `gradle-${lock.gradle.version}-bin`, gradleKey);
  const gradleArchive = path.join(gradleDir, `gradle-${lock.gradle.version}-bin.zip`);
  if (!await exists(gradleArchive + '.ok')) {
    await mkdir(gradleDir, { recursive: true });
    await copyFile(await download(lock.gradle), gradleArchive);
  }
  const manager = path.join(sdk, 'cmdline-tools', 'latest', 'bin', win ? 'sdkmanager.bat' : 'sdkmanager');
  // Standard SDK licenses are accepted only by this explicitly requested install.
  if (win) run(process.env.ComSpec || 'cmd.exe', ['/d', '/c', manager, '--licenses'], { env, input: 'y\n'.repeat(100), stdio: ['pipe', 'inherit', 'inherit'] });
  else run(manager, ['--licenses'], { env, input: 'y\n'.repeat(100), stdio: ['pipe', 'inherit', 'inherit'] });
  console.log(`Validated JDK ${java.version}; SDK API 36 / build-tools 36.0.0. Environment is process-local.`);
  const npm = win ? path.join(path.dirname(process.execPath), 'node_modules/npm/bin/npm-cli.js') : path.resolve(path.dirname(process.execPath), '../lib/node_modules/npm/bin/npm-cli.js');
  // package-lock also pins Wrangler/workerd for the public push service. Keep
  // installation project-local; its optional native packages need no global CLI.
  if (await exists(npm)) run(process.execPath, [npm, 'ci', '--no-audit', '--no-fund', '--ignore-scripts'], { env });
  else if (win) run(process.env.ComSpec || 'cmd.exe', ['/d', '/c', 'npm.cmd', 'ci', '--no-audit', '--no-fund', '--ignore-scripts'], { env });
  else run('npm', ['ci', '--no-audit', '--no-fund', '--ignore-scripts'], { env });
  await (await import('./security-tools.mjs')).bootstrapSecurityTools();
}
