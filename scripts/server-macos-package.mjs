import { createReadStream, createWriteStream } from 'node:fs';
import { copyFile, mkdir, mkdtemp, open, readFile, readdir, rename, rm, stat, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { pipeline } from 'node:stream/promises';
import { createGzip } from 'node:zlib';
import { digest, exists, root } from './bootstrap.mjs';
import { featureSourceDigest } from './feature-inventory.mjs';
import { git } from './impact-util.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';
import { stageServerRuntime } from './server-package.mjs';
import { buildMacInstaller, executableFiles } from './macos-installer.mjs';
import { isMacServerBuildVersion, macServerBuildReceipt, macServerName, writeMacServerReceipt } from './delivery-macos.mjs';

const runtime = 'osx-arm64';
const contents = 'Codex Mobile.app/Contents';
const payloadFiles = new Map([
  ['start.sh', 'scripts/macos-server/start.sh'],
  [contents + '/MacOS/CodexMobile', 'scripts/macos-server/launch.sh'],
  [contents + '/Resources/Bridge.js', 'scripts/macos-server/Bridge.js'],
  ['README.md', 'docs/macos-server.md'],
  ['LICENSE.md', 'LICENSE.md'],
  ['THIRD_PARTY_NOTICES.md', 'THIRD_PARTY_NOTICES.md'],
]);

async function stageMacLaunchers(payload, version) {
  if (!isMacServerBuildVersion(version)) throw Error('Invalid macOS app version.');
  for (const [file, input] of payloadFiles) {
    const destination = path.join(payload, file);
    await mkdir(path.dirname(destination), { recursive: true });
    await copyFile(path.join(root, input), destination);
  }
  const plist = await readFile(path.join(root, 'scripts/macos-server/Info.plist'), 'utf8');
  await writeFile(path.join(payload, contents, 'Info.plist'), plist.replaceAll('__VERSION__', version.split('-')[0]), { flag: 'wx' });
}

// USTAR records give the macOS launchers Unix permissions even when built on Windows.
const tarBlock = 512;
function tarHeader(name, size, mode, directory) {
  const header = Buffer.alloc(tarBlock);
  const base = path.posix.basename(name);
  const prefix = path.posix.dirname(name);
  const octal = (value, width) => value.toString(8).padStart(width - 1, '0') + '\0';
  if (!/^[\x20-\x7e]+$/.test(name) || base.length > 100 || prefix.length > 155 || size >= 8 ** 11)
    throw Error('A macOS release entry exceeds USTAR limits.');
  header.write(base, 0, 'ascii');
  header.write(octal(mode, 8), 100, 'ascii');
  header.write(octal(0, 8), 108, 'ascii');
  header.write(octal(0, 8), 116, 'ascii');
  header.write(octal(size, 12), 124, 'ascii');
  header.write(octal(0, 12), 136, 'ascii');
  header.fill(0x20, 148, 156);
  header.write(directory ? '5' : '0', 156, 'ascii');
  header.write('ustar\0' + '00', 257, 'ascii');
  if (prefix !== '.') header.write(prefix, 345, 'ascii');
  header.write(octal(header.reduce((sum, byte) => sum + byte, 0), 7), 148, 'ascii');
  return header;
}

async function* tarEntries(directory, folder, relative = '') {
  yield tarHeader(folder, 0, 0o755, true);
  const entries = await readdir(directory, { withFileTypes: true });
  entries.sort((left, right) => left.name.localeCompare(right.name, 'en'));
  for (const entry of entries) {
    const file = path.join(directory, entry.name);
    const archiveName = folder + '/' + entry.name;
    const relativeName = relative + entry.name;
    if (entry.isDirectory()) yield* tarEntries(file, archiveName, relativeName + '/');
    else {
      if (!entry.isFile()) throw Error('Unexpected non-file in macOS release.');
      const { size } = await stat(file);
      yield tarHeader(archiveName, size, executableFiles.has(relativeName) ? 0o755 : 0o644, false);
      yield* createReadStream(file);
      const padding = (tarBlock - size % tarBlock) % tarBlock;
      if (padding) yield Buffer.alloc(padding);
    }
  }
}

async function* tarStream(directory, folder) {
  yield* tarEntries(directory, folder);
  yield Buffer.alloc(2 * tarBlock);
}

async function requireArm64MachO(file) {
  const descriptor = await open(file, 'r');
  try {
    const bytes = Buffer.alloc(8);
    const { bytesRead } = await descriptor.read(bytes);
    if (bytesRead !== bytes.length || bytes.readUInt32LE(0) !== 0xfeedfacf || bytes.readUInt32LE(4) !== 0x0100000c)
      throw Error(`Invalid Apple Silicon binary: ${path.basename(file)}`);
  } finally { await descriptor.close(); }
}

async function requireExternalDotnet(directory) {
  const config = JSON.parse(await readFile(path.join(directory, 'CodexMobile.Server.runtimeconfig.json'), 'utf8'));
  const deps = JSON.parse(await readFile(path.join(directory, 'CodexMobile.Server.deps.json'), 'utf8'));
  const options = config.runtimeOptions;
  const frameworks = options?.frameworks;
  if (!Array.isArray(frameworks) || frameworks.length !== 2 || options.includedFrameworks || options.rollForward
      || !['Microsoft.NETCore.App', 'Microsoft.AspNetCore.App'].every(name => frameworks.some(row => row.name === name && row.version === '10.0.0'))
      || !deps.runtimeTarget?.name?.endsWith('/' + runtime) || Object.keys(deps.libraries ?? {}).some(name => name.startsWith('runtimepack.')))
    throw Error('The macOS server requires separate .NET and ASP.NET Core 10 runtimes.');
  for (const file of ['libcoreclr.dylib', 'libhostfxr.dylib', 'libhostpolicy.dylib', 'System.Private.CoreLib.dll', 'createdump'])
    if (await exists(path.join(directory, file))) throw Error('The macOS server archive must omit the .NET runtime.');
  return frameworks;
}

export async function packageMacServer(args) {
  const [flag, version] = args;
  if (args.length !== 2 || flag !== '--version' || !isMacServerBuildVersion(version))
    throw Error('Use server-macos-package --version x.y.z or x.y.z-macos-preview.N.');
  const name = macServerName(version);
  const archiveName = name + '.tar.gz';
  const packageName = name + '.pkg';
  const artifacts = path.join(root, 'artifacts');
  const destination = path.join(artifacts, name);
  const scratch = path.join(root, '.local', 'macos-server-builds');
  await assertReleasePath(destination);
  if (await exists(destination)) throw Error('Refusing to overwrite an existing macOS release.');
  await assertReleasePath(scratch);
  await mkdir(scratch, { recursive: true });
  const work = await mkdtemp(path.join(scratch, 'package-'));
  try {
    const payload = path.join(work, 'payload');
    const output = path.join(work, 'output');
    const target = path.join(payload, 'runtime');
    const source = git(root, ['rev-parse', 'HEAD']).trim();
    const clean = () => !git(root, ['status', '--porcelain', '--untracked-files=all']).trim();
    const initiallyClean = clean();
    const sourceInputs = await featureSourceDigest(root);
    const executable = await stageServerRuntime(target, { runtime, selfContained: false });
    const frameworks = await requireExternalDotnet(target);
    for (const binary of [executable, path.join(target, 'libe_sqlite3.dylib')])
      await requireArm64MachO(binary);
    await stageMacLaunchers(payload, version);
    await writeFile(path.join(payload, 'build.json'), JSON.stringify({ version, runtime, source, sourceInputs, frameworks }, null, 2) + '\n', { flag: 'wx' });
    await assertReleaseTree(payload);
    await mkdir(output);
    const archive = path.join(output, archiveName);
    await pipeline(tarStream(payload, name), createGzip(), createWriteStream(archive, { flags: 'wx' }));
    const installer = path.join(output, packageName);
    const installedPackage = await buildMacInstaller(payload, installer, version, work);
    if (git(root, ['rev-parse', 'HEAD']).trim() !== source || await featureSourceDigest(root) !== sourceInputs)
      throw Error('Source changed during macOS packaging. Rebuild against frozen inputs.');
    const sha256 = await digest(archive);
    const installerSha256 = installedPackage.sha256;
    const sourceClean = initiallyClean && clean();
    await writeMacServerReceipt(output, { version, runtime, source, sourceInputs, sourceClean }, installerSha256, sha256);
    await mkdir(artifacts, { recursive: true });
    await assertReleasePath(destination);
    if (await exists(destination)) throw Error('Refusing to overwrite an existing macOS release.');
    await rename(output, destination);
    return { version, runtime, source, sourceInputs, sourceClean, buildReceipt: path.join(destination, macServerBuildReceipt),
      archive: path.join(destination, archiveName), checksum: path.join(destination, archiveName + '.sha256'),
      sha256, installer: path.join(destination, packageName),
      installerChecksum: path.join(destination, packageName + '.sha256'), installerSha256,
      installerIdentifier: installedPackage.identifier, installerReceiptVersion: installedPackage.packageVersion };
  } finally {
    await assertReleasePath(work);
    await rm(work, { recursive: true, force: true });
  }
}
