import { spawnSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { mkdir, lstat, readFile, writeFile, readdir, rename, open, opendir, unlink } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const repository = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const pending = new Map();
const sha = value => createHash('sha256').update(value).digest('hex');
const gitBlob = bytes => createHash('sha1').update(`blob ${bytes.length}\0`).update(bytes).digest('hex');
const compiler = path.join(repository, 'node_modules/typescript/bin/tsc');
const allowed = ['services/bff', 'contracts/types.ts', 'services/push-relay', 'tsconfig.json'];
const snapshotDirectory = 'test-oracles/legacy-reference';
const snapshotManifestSha256 = '10ea95ee3ed1785b4ecebf0a74f40e14579e91ca761decf30e21348b8c3005cc';
const unavailable = () => Error('Pinned legacy test revision is unavailable. Use a full Git clone or the verified offline snapshot; no network fetch is performed.');
function ownedPath(root, file) {
  const resolved = path.resolve(file), relative = path.relative(root, resolved);
  if (!relative || relative === '..' || relative.startsWith('..' + path.sep) || path.isAbsolute(relative)) throw Error('Legacy build path escaped its workspace.');
  return resolved;
}
function git(root, args, allowMissingRevision = false) {
  const result = spawnSync('git', ['--no-replace-objects', ...args], { cwd: root, windowsHide: true, maxBuffer: 32 * 1024 * 1024 });
  if (allowMissingRevision && !result.error && result.status === 1 && result.stdout.length === 0 && result.stderr.length === 0) return null;
  if (result.error || result.status !== 0) throw unavailable();
  return result.stdout;
}
async function plainDirectory(directory, create = true) {
  if (create) await mkdir(directory, { recursive: true });
  const info = await lstat(directory);
  if (!info.isDirectory() || info.isSymbolicLink()) throw Error('Linked legacy reference directories are forbidden.');
}
async function fileBytes(file, maximum) {
  const info = await lstat(file);
  if (!info.isFile() || info.isSymbolicLink()) throw Error('Linked legacy reference files are forbidden.');
  if (maximum === undefined) return readFile(file);
  if (info.size > maximum) throw Error('Legacy snapshot exceeds its file size bound.');
  const handle = await open(file, 'r');
  try {
    const bytes = Buffer.alloc(info.size + 1);
    let length = 0;
    while (length < bytes.length) {
      const { bytesRead } = await handle.read(bytes, length, bytes.length - length, length);
      if (bytesRead === 0) break;
      length += bytesRead;
    }
    if (length !== info.size) throw Error('Legacy snapshot file changed while reading.');
    return bytes.subarray(0, length);
  } finally { await handle.close(); }
}
async function outputFiles(directory, relative = '') {
  const result = [];
  for (const name of (await readdir(path.join(directory, relative))).sort()) {
    const item = path.join(relative, name), full = path.join(directory, item), info = await lstat(full);
    if (info.isSymbolicLink()) throw Error('Linked legacy build output is forbidden.');
    if (info.isDirectory()) result.push(...await outputFiles(directory, item));
    else if (info.isFile()) result.push({ path: item.replaceAll('\\', '/'), sha256: sha(await readFile(full)) });
    else throw Error('Unexpected legacy build output.');
  }
  return result;
}
async function referenceLock(root) {
  const lock = JSON.parse(await readFile(path.join(root, 'contracts/legacy-reference.json'), 'utf8'));
  if (lock.schema !== 1 || !/^[a-f0-9]{40}$/.test(lock.revision) || JSON.stringify(lock.paths) !== JSON.stringify(allowed)) throw Error('Invalid frozen legacy reference lock.');
  return lock;
}
function validateEntry(entry) {
  if (typeof entry.path !== 'string' || /[\\:\x00-\x1f]/.test(entry.path) || entry.path.split('/').some(part => !part || part === '.' || part === '..') ||
      !allowed.some(prefix => entry.path === prefix || entry.path.startsWith(prefix + '/')) || !/^100(?:644|755)$/.test(entry.mode) || !/^[a-f0-9]{40}$/.test(entry.oid)) {
    throw Error('Invalid or linked file in the pinned legacy reference.');
  }
  return entry;
}
function requireComplete(entries) {
  if (!entries.some(entry => entry.path === 'services/bff/main.ts') || !entries.some(entry => entry.path === 'contracts/types.ts') || !entries.some(entry => entry.path === 'tsconfig.json')) throw Error('Incomplete frozen legacy reference.');
}

async function verifySnapshotTree(source, entries) {
  const expectedFiles = new Set(entries.map(entry => entry.path));
  const expectedFolders = new Set();
  for (const file of expectedFiles) {
    const parts = file.split('/');
    for (let depth = 1; depth < parts.length; depth++) expectedFolders.add(parts.slice(0, depth).join('/'));
  }
  async function visit(directory, relative = '') {
    for await (const item of await opendir(directory)) {
      const name = relative ? `${relative}/${item.name}` : item.name;
      if (item.isDirectory() && expectedFolders.has(name)) await visit(path.join(directory, item.name), name);
      else if (!item.isFile() || !expectedFiles.delete(name)) throw Error('Unexpected files in the frozen legacy snapshot.');
    }
  }
  await visit(source);
  if (expectedFiles.size) throw Error('Incomplete frozen legacy snapshot.');
}

async function readSnapshot(root, lock) {
  const folder = path.join(root, snapshotDirectory), source = path.join(folder, 'source');
  let bytes;
  try {
    for (const directory of [path.join(root, 'test-oracles'), folder, source]) await plainDirectory(directory, false);
    bytes = await fileBytes(path.join(folder, 'manifest.json'), 64 * 1024);
  } catch (error) { if (error.code === 'ENOENT') throw unavailable(); throw error; }
  if (sha(bytes) !== snapshotManifestSha256) throw Error('Frozen legacy snapshot manifest was modified.');
  const manifest = JSON.parse(bytes.toString('utf8'));
  if (manifest.schema !== 1 || manifest.revision !== lock.revision) throw unavailable();
  if (!Array.isArray(manifest.files) || manifest.files.length > 128) throw Error('Invalid frozen legacy snapshot manifest.');
  const entries = manifest.files.map(validateEntry);
  requireComplete(entries);
  await verifySnapshotTree(source, entries);
  let totalBytes = 0;
  const blobs = new Map();
  for (const entry of entries) {
    if (!Number.isSafeInteger(entry.size) || entry.size < 0 || entry.size > 128 * 1024 || !/^[a-f0-9]{64}$/.test(entry.sha256) ||
        (totalBytes += entry.size) > 1024 * 1024) throw Error('Frozen legacy snapshot exceeds its content bounds.');
    const data = await fileBytes(ownedPath(source, path.join(source, entry.path)), entry.size);
    if (data.length !== entry.size || gitBlob(data) !== entry.oid || sha(data) !== entry.sha256) throw Error('Frozen legacy snapshot source was modified.');
    blobs.set(entry.path, data);
  }
  return { entries, blobs, totalBytes };
}

export async function verifyLegacySnapshot(workspace = repository) {
  const root = path.resolve(workspace), lock = await referenceLock(root);
  const snapshot = await readSnapshot(root, lock);
  return { revision: lock.revision, files: snapshot.entries.length, bytes: snapshot.totalBytes, manifestSha256: snapshotManifestSha256 };
}

async function prepare(root) {
  const lock = await referenceLock(root);
  const exact = git(root, ['rev-parse', '--verify', '--quiet', `${lock.revision}^{commit}`], true);
  let entries, blobs;
  if (exact === null) ({ entries, blobs } = await readSnapshot(root, lock));
  else {
    if (exact.toString().trim() !== lock.revision) throw Error('Legacy reference needs an exact commit.');
    entries = git(root, ['ls-tree', '-rz', lock.revision, '--', ...lock.paths]).toString().split('\0').filter(Boolean).map(value => {
      const match = /^(100(?:644|755)) blob ([a-f0-9]{40})\t(.+)$/.exec(value);
      if (!match) throw Error('Invalid or linked file in the pinned legacy reference.');
      return validateEntry({ mode: match[1], oid: match[2], path: match[3] });
    });
    requireComplete(entries);
  }
  const home = path.join(root, '.local/legacy-reference'), source = path.join(home, lock.revision, 'source'), output = path.join(root, 'dist/legacy');
  // Check each owned parent before writing; never follow a linked cache or dist.
  for (const relative of ['.local', '.local/legacy-reference', `.local/legacy-reference/${lock.revision}`, `.local/legacy-reference/${lock.revision}/source`, 'dist']) await plainDirectory(path.join(root, relative));
  let handle;
  const deadline = Date.now() + 120000;
  while (!handle) {
    try { handle = await open(path.join(home, 'build.lock'), 'wx'); }
    catch (error) {
      if (error.code !== 'EEXIST') throw Error('Cannot reserve legacy test preparation.');
      if (Date.now() >= deadline) throw Error('Another legacy test preparation still owns the build lock. Preserve and inspect stale locks.');
      await delay(50);
    }
  }
  try {
    for (const entry of entries) {
      const target = path.join(source, entry.path);
      let parent = source;
      for (const component of entry.path.split('/').slice(0, -1)) { parent = path.join(parent, component); await plainDirectory(parent); }
      let bytes;
      try { bytes = await fileBytes(target); }
      catch (error) {
        if (error.code !== 'ENOENT') throw error;
        bytes = blobs ? blobs.get(entry.path) : git(root, ['cat-file', 'blob', entry.oid]);
        await writeFile(target, bytes, { flag: 'wx' });
      }
      if (gitBlob(bytes) !== entry.oid) throw Error('Frozen legacy source cache was modified. Preserve it and inspect before rebuilding.');
    }
    const actualSources = (await outputFiles(source)).map(file => file.path).sort();
    if (JSON.stringify(actualSources) !== JSON.stringify(entries.map(entry => entry.path).sort())) throw Error('Unexpected files in the frozen legacy source cache.');
    const identity = sha(JSON.stringify(lock) + sha(await readFile(fileURLToPath(import.meta.url))) + sha(await readFile(compiler)) + sha(await readFile(path.join(repository, 'package-lock.json'))));
    let receipt;
    try {
      await plainDirectory(output);
      receipt = JSON.parse(await fileBytes(path.join(output, 'reference.json')));
    } catch (error) { if (error.code !== 'ENOENT') throw error; }
    if (receipt?.identity === identity) {
      const actual = (await outputFiles(output)).filter(file => file.path !== 'reference.json');
      if (JSON.stringify(actual) !== JSON.stringify(receipt.files)) throw Error('Frozen legacy compiled output was modified. Preserve it and inspect before rebuilding.');
      return { revision: lock.revision, source, output };
    }
    const stage = path.join(home, 'build-' + randomUUID()); await plainDirectory(stage);
    const original = JSON.parse(await readFile(path.join(source, 'tsconfig.json'), 'utf8'));
    const config = { compilerOptions: { ...original.compilerOptions, rootDir: source, outDir: stage, declaration: true, incremental: false }, include: [path.join(source, 'services/**/*.ts'), path.join(source, 'contracts/**/*.ts')] };
    const configFile = path.join(home, lock.revision, 'tsconfig.json');
    await writeFile(configFile, JSON.stringify(config));
    const build = spawnSync(process.execPath, [compiler, '-p', configFile], { cwd: root, windowsHide: true, encoding: 'utf8', timeout: 120000, maxBuffer: 4 * 1024 * 1024 });
    if (build.error || build.status !== 0) throw Error(`Frozen test oracle compilation failed: ${build.error?.message ?? build.stdout}`);
    const files = await outputFiles(stage);
    await writeFile(path.join(stage, 'reference.json'), JSON.stringify({ schema: 1, identity, revision: lock.revision, files }));
    // Both exact paths are inside this workspace; old generated output is retained.
    await rename(ownedPath(root, output), ownedPath(root, path.join(home, 'replaced-' + randomUUID())));
    await rename(ownedPath(root, stage), ownedPath(root, output));
    return { revision: lock.revision, source, output };
  } finally { await handle.close(); await unlink(path.join(home, 'build.lock')); }
}
/** Development/test preparation only. No production state, listeners or downloads. */
export async function prepareLegacyReference(workspace = repository) {
  const root = path.resolve(workspace);
  if (!pending.has(root)) pending.set(root, prepare(root).finally(() => pending.delete(root)));
  return pending.get(root);
}

export async function compileTooling() {
  await prepareLegacyReference();
  const result = spawnSync(process.execPath, [compiler, '-p', 'tsconfig.json'], { cwd: repository, windowsHide: true, stdio: 'inherit' });
  if (result.error || result.status !== 0) throw Error('TypeScript tooling compilation failed.');
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  if (process.argv.length !== 3 || process.argv[2] !== '--check-snapshot') throw Error('Use --check-snapshot to verify the offline legacy test oracle.');
  console.log(JSON.stringify(await verifyLegacySnapshot(), null, 2));
}
