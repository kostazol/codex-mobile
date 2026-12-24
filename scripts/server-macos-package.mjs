import { createReadStream, createWriteStream } from 'node:fs';
import { copyFile, mkdir, mkdtemp, open, readdir, rename, rm, stat, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { pipeline } from 'node:stream/promises';
import { createGzip } from 'node:zlib';
import { digest, exists, root } from './bootstrap.mjs';
import { featureSourceDigest } from './feature-inventory.mjs';
import { git } from './impact-util.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';
import { stageServerRuntime } from './server-package.mjs';

const runtime = 'osx-arm64';
const executableFiles = new Set(['start.sh', 'runtime/CodexMobile.Server', 'runtime/createdump']);
const payloadFiles = new Map([
  ['start.sh', 'scripts/macos-server/start.sh'],
  ['README.md', 'docs/macos-server.md'],
  ['LICENSE.md', 'LICENSE.md'],
  ['THIRD_PARTY_NOTICES.md', 'THIRD_PARTY_NOTICES.md'],
]);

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

export async function packageMacServer(args) {
  const [flag, version] = args;
  if (args.length !== 2 || flag !== '--version' || version.length > 35
      || !/^\d+\.\d+\.\d+(?:-[a-z0-9]+(?:[.-][a-z0-9]+)*)?$/.test(version))
    throw Error('Use server-macos-package --version <version>.');
  const name = `codex-mobile-server-${version}-macos-arm64`;
  const archiveName = name + '.tar.gz';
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
    const sourceInputs = await featureSourceDigest(root);
    const executable = await stageServerRuntime(target, { runtime });
    for (const binary of [executable, path.join(target, 'libcoreclr.dylib'), path.join(target, 'libe_sqlite3.dylib')])
      await requireArm64MachO(binary);
    for (const [file, input] of payloadFiles) await copyFile(path.join(root, input), path.join(payload, file));
    await writeFile(path.join(payload, 'build.json'), JSON.stringify({ version, runtime, source, sourceInputs }, null, 2) + '\n', { flag: 'wx' });
    await assertReleaseTree(payload);
    await mkdir(output);
    const archive = path.join(output, archiveName);
    await pipeline(tarStream(payload, name), createGzip(), createWriteStream(archive, { flags: 'wx' }));
    if (git(root, ['rev-parse', 'HEAD']).trim() !== source || await featureSourceDigest(root) !== sourceInputs)
      throw Error('Source changed during macOS packaging. Rebuild against frozen inputs.');
    const sha256 = await digest(archive);
    const checksumName = archiveName + '.sha256';
    await writeFile(path.join(output, checksumName), `${sha256}  ${archiveName}\n`, { flag: 'wx' });
    await mkdir(artifacts, { recursive: true });
    await assertReleasePath(destination);
    if (await exists(destination)) throw Error('Refusing to overwrite an existing macOS release.');
    await rename(output, destination);
    return { version, runtime, source, sourceInputs, archive: path.join(destination, archiveName),
      checksum: path.join(destination, checksumName), sha256 };
  } finally {
    await assertReleasePath(work);
    await rm(work, { recursive: true, force: true });
  }
}
