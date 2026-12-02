import { lstat, mkdir, mkdtemp, readFile, readdir, rename, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { impactDirectory, readJson } from './impact-proof.mjs';
import { hash, stable } from './impact-util.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';

const attemptId = /^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/;
const packageName = 'acceptance-host';
const dllName = 'CodexMobile.AcceptanceHost.dll';
const required = [dllName, 'CodexMobile.AcceptanceHost.deps.json', 'CodexMobile.AcceptanceHost.runtimeconfig.json'];
const protectedState = root => [path.resolve(root, '.local/bff')];
const absent = error => { if (error.code === 'ENOENT') return null; throw error; };

export async function assertOwnedRun(root, directory, ownerPid, running) {
  const attempt = path.basename(directory);
  const base = path.resolve(root, impactDirectory, 'runs');
  if (!attemptId.test(attempt) || path.dirname(directory) !== base) {
    throw Error('Validation worker requires an exact impact run directory.');
  }
  const lock = path.resolve(root, '.local/validation-runner.lock');
  const execution = path.resolve(root, impactDirectory, 'execution.json');
  for (const target of [directory, lock, execution]) await assertReleasePath(target, protectedState(root));
  const receipt = await readJson(execution);
  if (await readFile(lock, 'utf8') !== String(ownerPid) || receipt.attempt !== attempt
      || running && receipt.state !== 'running') {
    throw Error('Validation worker requires the current owned impact run.');
  }
}

async function runtimeFiles(directory) {
  await assertReleaseTree(directory);
  const entries = [];
  async function visit(folder) {
    for (const name of (await readdir(folder)).sort()) {
      const target = path.join(folder, name);
      const info = await lstat(target);
      if (info.isDirectory()) await visit(target);
      else {
        const file = path.relative(directory, target).replaceAll('\\', '/');
        entries.push({ file, bytes: info.size, sha256: hash(await readFile(target)) });
      }
    }
  }
  await visit(directory);
  if (required.some(name => !entries.some(entry => entry.file === name && entry.bytes > 0))) {
    throw Error('C# acceptance publish did not produce its required runtime files.');
  }
  return entries;
}

export async function prepareImpactAcceptanceHost(root, runDirectory, { fingerprint, publish }) {
  const startedAt = performance.now();
  await assertOwnedRun(root, runDirectory, process.ppid, true);
  const directory = path.join(runDirectory, packageName);
  await assertReleasePath(directory, protectedState(root));
  const runtime = path.join(directory, 'runtime');
  const identity = await fingerprint();
  if (await lstat(directory).catch(absent)) {
    const manifestPath = path.join(directory, 'manifest.json');
    await assertReleasePath(manifestPath, protectedState(root));
    const manifest = await readJson(manifestPath);
    if (manifest.schema !== 1 || manifest.attempt !== path.basename(runDirectory) || manifest.identity !== identity
        || stable(manifest.files) !== stable(await runtimeFiles(runtime))) {
      throw Error('C# acceptance package inputs or runtime bytes changed during validation.');
    }
    console.log(`Reused C# acceptance host (${Math.round(performance.now() - startedAt)} ms).`);
  } else {
    const staging = await mkdtemp(path.join(runDirectory, 'acceptance-build-'));
    try {
      const output = path.join(staging, 'runtime');
      await mkdir(output);
      await publish(output);
      const files = await runtimeFiles(output);
      if (await fingerprint() !== identity) throw Error('C# acceptance inputs changed during publish.');
      await writeFile(path.join(staging, 'manifest.json'), stable({
        schema: 1, attempt: path.basename(runDirectory), identity, files,
      }), { flag: 'wx' });
      await assertOwnedRun(root, runDirectory, process.ppid, true);
      await assertReleasePath(directory, protectedState(root));
      await rename(staging, directory);
    } finally {
      if (await lstat(staging).catch(absent)) {
        await assertReleaseTree(staging);
        await rm(staging, { recursive: true, force: true });
      }
    }
    console.log(`Built C# acceptance host (${Math.round(performance.now() - startedAt)} ms).`);
  }
  return path.join(runtime, dllName);
}

export async function removeImpactAcceptanceHost(root, runDirectory) {
  const directory = path.join(runDirectory, packageName);
  if (!await lstat(directory).catch(absent)) return;
  await assertOwnedRun(root, runDirectory, process.pid, false);
  await assertReleaseTree(directory);
  const manifest = await readJson(path.join(directory, 'manifest.json'));
  if (manifest.schema !== 1 || manifest.attempt !== path.basename(runDirectory)) {
    throw Error('Refusing to remove an unowned C# acceptance package.');
  }
  await rm(directory, { recursive: true, force: true });
}
