import { lstat, mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { validDeliveryRepository } from './delivery-config.mjs';
import { hash, stable } from './impact-util.mjs';
import { assertReleasePath } from './release-paths.mjs';

export const macServerBuildReceipt = 'macos-build.json';
export const macServerName = version => `codex-mobile-server-${version}-macos-arm64`;
export const isMacServerBuildVersion = version => typeof version === 'string' && version.length <= 35
  && /^\d+\.\d+\.\d+(?:-macos-preview\.\d+)?$/.test(version);
const ensure = (ok, message) => { if (!ok) throw Error(message); };
const releasePath = (root, file) => assertReleasePath(file, [path.join(root, '.local/bff')]);
const relative = (root, file) => path.relative(root, file).split(path.sep).join('/');
const stableVersion = version => typeof version === 'string' && version === version.trim()
  && /^(?:0|[1-9]\d{0,4})(?:\.(?:0|[1-9]\d{0,4})){2}$/.test(version);
const digest = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
const byteLimit = 128 * 1024 * 1024;
const checksum = (name, sha256) => Buffer.from(`${sha256}  ${name}\n`);

// Generate the two sidecars and a local receipt only after the package checks have passed.
export async function writeMacServerReceipt(directory, { version, runtime, source, sourceInputs, sourceClean }, installerSha256, archiveSha256) {
  ensure(isMacServerBuildVersion(version) && runtime === 'osx-arm64' && digest(installerSha256) && digest(archiveSha256),
    'Invalid macOS package identity');
  await assertReleasePath(directory);
  const assets = [];
  const base = macServerName(version);
  for (const [name, sha256] of [[base + '.pkg', installerSha256], [base + '.tar.gz', archiveSha256]]) {
    const file = path.join(directory, name);
    await assertReleasePath(file);
    const info = await lstat(file);
    ensure(info.isFile() && info.size > 0, 'Missing macOS package');
    const bytes = checksum(name, sha256);
    await writeFile(file + '.sha256', bytes, { flag: 'wx' });
    assets.push({ name, sha256, sizeBytes: info.size },
      { name: name + '.sha256', sha256: hash(bytes), sizeBytes: bytes.length });
  }
  const receipt = { schema: 1, kind: 'codex-mobile-macos-build', version, runtime, source, sourceInputs, sourceClean, assets };
  await writeFile(path.join(directory, macServerBuildReceipt), JSON.stringify(receipt, null, 2) + '\n', { flag: 'wx' });
}

async function readReceipt(root, macosBuild) {
  const file = path.resolve(root, macosBuild);
  const directory = path.dirname(file);
  const version = /^codex-mobile-server-([0-9.]+)-macos-arm64$/.exec(path.basename(directory))?.[1];
  ensure(stableVersion(version) && relative(root, file) === `artifacts/${macServerName(version)}/${macServerBuildReceipt}`,
    'Provide a stable macOS build receipt from this checkout');
  await releasePath(root, file);
  const info = await lstat(file);
  ensure(info.isFile() && info.size <= 4096, 'Invalid macOS build receipt size');
  const receipt = JSON.parse(await readFile(file, 'utf8'));
  ensure(receipt?.schema === 1 && receipt.kind === 'codex-mobile-macos-build'
    && receipt.version === version && receipt.runtime === 'osx-arm64', 'Invalid macOS build identity');
  return { directory, receipt };
}

export async function defaultMacReleaseTag(root, macosBuild) {
  return 'v' + (await readReceipt(root, macosBuild)).receipt.version;
}

function releaseVersion(plan) {
  const { tag, source, sourceSha256, repository } = plan;
  ensure(typeof tag === 'string' && tag.startsWith('v') && stableVersion(tag.slice(1))
    && typeof source === 'string' && /^[a-f0-9]{40}$/.test(source) && digest(sourceSha256)
    && validDeliveryRepository(repository) && typeof plan.private === 'boolean', 'Invalid macOS release identity');
  return tag.slice(1);
}

function manifest(plan, entries) {
  const version = releaseVersion(plan);
  ensure(Array.isArray(entries) && entries.length === 4, 'Invalid macOS asset count');
  const assets = [];
  for (const suffix of ['.pkg', '.tar.gz']) {
    const name = macServerName(version) + suffix;
    const binary = entries[assets.length];
    const sidecar = entries[assets.length + 1];
    ensure(binary?.name === name && digest(binary.sha256) && Number.isSafeInteger(binary.sizeBytes)
      && binary.sizeBytes > 0 && binary.sizeBytes <= byteLimit, 'Invalid macOS package record');
    const bytes = checksum(name, binary.sha256);
    ensure(sidecar?.name === name + '.sha256' && sidecar.sha256 === hash(bytes) && sidecar.sizeBytes === bytes.length,
      'Invalid macOS checksum record');
    assets.push({ name, sha256: binary.sha256, sizeBytes: binary.sizeBytes },
      { name: sidecar.name, sha256: sidecar.sha256, sizeBytes: sidecar.sizeBytes });
  }
  const sha256 = hash(stable({ schema: 1, kind: 'codex-mobile-macos-release', version, runtime: 'osx-arm64',
    source: plan.source, sourceInputs: plan.sourceSha256, repository: plan.repository, private: plan.private, assets }));
  return { sha256, assets };
}

async function checkedBytes(root, file, asset) {
  await releasePath(root, file);
  const info = await lstat(file);
  ensure(info.isFile() && info.size === asset.sizeBytes, 'macOS asset size changed: ' + asset.name);
  const bytes = await readFile(file);
  ensure(bytes.length === asset.sizeBytes && hash(bytes) === asset.sha256, 'macOS asset changed: ' + asset.name);
  return bytes;
}

export async function freezeMacServer(root, directory, macosBuild, plan) {
  const { directory: build, receipt } = await readReceipt(root, macosBuild);
  ensure(receipt.sourceClean === true && receipt.source === plan.source && receipt.sourceInputs === plan.sourceSha256,
    'macOS server was not built from the admitted clean source');
  ensure(receipt.version === releaseVersion(plan), 'macOS version differs from the release tag');
  const { sha256, assets } = manifest(plan, receipt.assets);
  const destination = path.join(directory, 'delivery', 'macos', sha256);
  await releasePath(root, destination);
  await mkdir(destination, { recursive: true });
  for (const asset of assets) {
    const bytes = await checkedBytes(root, path.join(build, asset.name), asset);
    const file = path.join(destination, asset.name);
    await releasePath(root, file);
    try { await writeFile(file, bytes, { flag: 'wx' }); }
    catch (error) {
      if (error.code !== 'EEXIST') throw error;
      await checkedBytes(root, file, asset);
    }
    asset.file = relative(root, file);
  }
  return { sha256, assets };
}

export async function verifyFrozenMacServer(root, directory, macos, plan) {
  const { sha256, assets } = manifest(plan, macos?.assets);
  ensure(macos.sha256 === sha256, 'Frozen macOS release identity changed');
  for (const [index, asset] of assets.entries()) {
    const file = path.join(directory, 'delivery', 'macos', sha256, asset.name);
    asset.file = relative(root, file);
    ensure(macos.assets[index].file === asset.file, 'Invalid frozen macOS asset path');
    await checkedBytes(root, file, asset);
  }
  return assets;
}
