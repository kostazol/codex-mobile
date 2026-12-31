import { lstat, mkdir, readFile } from 'node:fs/promises';
import { setTimeout as delay } from 'node:timers/promises';
import { writeImmutable } from './impact-immutable.mjs';
import path from 'node:path';
import { git, hash, stable } from './impact-util.mjs';
import { assertReleasePath } from './release-paths.mjs';
import { validDeliveryRepository } from './delivery-config.mjs';

export const bridgeSetupName = 'CodexMobileSetup.exe';
export const bridgeSetupBuildReceipt = 'bridge-setup-build.json';
export const bridgeReleaseManifest = 'bridge-release.json';
export const bridgeAppServerCompatibility = 'app-server-compatibility.json';
export const bridgeSetupByteLimit = 128 * 1024 * 1024;
const updateBranch = 'bridge-updates';
const updateRef = 'refs/heads/' + updateBranch;
const updateManifestLimit = 4096;
export function isBridgeReleaseTag(tag) {
  if (typeof tag !== 'string' || tag !== tag.trim()) return false;
  const match = /^v[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}(?:-preview\.([0-9]{1,5}))?$/.exec(tag);
  return Boolean(match && (match[1] === undefined || Number(match[1]) > 0));
}
const sourceCommit = /^[a-f0-9]{40}$/;
const sha256 = /^[a-f0-9]{64}$/;
const checksum = digest => digest + '  ' + bridgeSetupName + '\n';
const ensure = (ok, message) => { if (!ok) throw Error(message); };
const releasePath = (root, file) => assertReleasePath(file, [path.join(root, '.local/bff')]);

export function appServerCompatibility(record) {
  ensure(record && Object.keys(record).sort().join(',') === 'schema,sha256,version' && record.schema === 1 &&
    typeof record.version === 'string' && /^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$/.test(record.version) &&
    record.version === record.version.trim() && typeof record.sha256 === 'string' && sha256.test(record.sha256) &&
    record.sha256.length === 64, 'Invalid App Server compatibility record');
  return record;
}

export async function readAppServerCompatibility(root) {
  const file = path.join(root, 'config', bridgeAppServerCompatibility);
  await releasePath(root, file);
  return appServerCompatibility(JSON.parse(await readFile(file, 'utf8')));
}

async function verifiedAppServerCompatibility(root, release) {
  if (!Object.hasOwn(release, 'appServer')) return null;
  const pinned = await readAppServerCompatibility(root);
  ensure(stable(appServerCompatibility(release.appServer)) === stable(pinned), 'Bridge Setup App Server compatibility differs from source');
  return pinned;
}

function requirePackagedChannel(record, plan) {
  if (Object.hasOwn(record, 'updateChannel') || plan.private === false) {
    const channel = record.updateChannel;
    ensure(channel?.schema === 1 && channel.repository === plan.repository && channel.private === plan.private,
      'Bridge Setup update channel differs from the release channel');
  }
  if (plan.private === false) ensure(record.ownerPushConfigured === false && record.sourcePathsNormalized === true,
    'Public Bridge Setup requires neutral Push configuration and normalized source paths');
}

function manifest({ source, tag, digest, sizeBytes }) {
  return {
    schema: 1, kind: 'codex-mobile-bridge-release', platform: 'win-x64', version: tag.slice(1), tag, source,
    asset: { name: bridgeSetupName, sha256: digest, sizeBytes }
  };
}

async function setupBytes(root, file, sizeBytes) {
  await releasePath(root, file);
  const info = await lstat(file);
  ensure(Number.isSafeInteger(sizeBytes) && sizeBytes > 0 && sizeBytes <= bridgeSetupByteLimit && info.isFile() && info.size === sizeBytes, 'Bridge Setup size differs from its receipt');
  const bytes = await readFile(file);
  ensure(bytes.length === sizeBytes, 'Bridge Setup changed while reading');
  return bytes;
}

async function writeFrozen(root, file, bytes) {
  await releasePath(root, file);
  await writeImmutable(root, file, bytes, 'Existing frozen Bridge asset differs');
}

async function readBridgeSetupReceipt(root, receiptFile) {
  const receiptPath = path.resolve(root, receiptFile);
  const relative = path.relative(root, receiptPath).split(path.sep).join('/');
  ensure(/^artifacts\/windows-installer\/setup-[A-Za-z0-9-]+\/bridge-setup-build\.json$/.test(relative), 'Provide a Windows installer build receipt from this checkout');
  await releasePath(root, receiptPath);
  ensure((await lstat(receiptPath)).size <= 4096, 'Bridge Setup build receipt is too large');
  const receipt = JSON.parse(await readFile(receiptPath, 'utf8'));
  return { receiptPath, receipt };
}

export async function defaultBridgeReleaseTag(root, receiptFile) {
  const { receipt } = await readBridgeSetupReceipt(root, receiptFile);
  ensure(isBridgeReleaseTag(`v${receipt.version}`), 'Invalid Bridge release version');
  return 'v' + receipt.version.split('-preview.')[0];
}

/** Freeze the existing installer build and the exact records distributed beside it. */
export async function freezeBridgeSetup(root, directory, receiptFile, plan) {
  const { source, sourceSha256, tag } = plan;
  ensure(isBridgeReleaseTag(tag) && sourceCommit.test(source) && sha256.test(sourceSha256), 'Invalid Bridge release identity');
  const { receiptPath, receipt } = await readBridgeSetupReceipt(root, receiptFile);
  ensure(receipt.schema === 1 && receipt.kind === 'codex-mobile-bridge-setup-build' && receipt.platform === 'win-x64'
    && receipt.sourceClean === true && receipt.source === source && receipt.sourceSha256 === sourceSha256
    && receipt.name === bridgeSetupName && sha256.test(receipt.sha256), 'Bridge Setup was not built from the admitted clean source');
  ensure(receipt.setupValidated === true, 'Bridge Setup did not pass its exact executable validation');
  ensure(receipt.version === tag.slice(1), 'Bridge Setup version differs from the release tag');
  requirePackagedChannel(receipt, plan);
  const setup = path.join(path.dirname(receiptPath), bridgeSetupName);
  const bytes = await setupBytes(root, setup, receipt.sizeBytes);
  const digest = hash(bytes);
  const checksumPath = setup + '.sha256';
  await releasePath(root, checksumPath);
  ensure(digest === receipt.sha256 && (await lstat(checksumPath)).size === Buffer.byteLength(checksum(digest))
    && await readFile(checksumPath, 'utf8') === checksum(digest), 'Bridge Setup or its checksum changed after build');
  const release = manifest({ source, tag, digest, sizeBytes: bytes.length });
  const releaseBytes = Buffer.from(stable(release) + '\n');
  const appServer = await verifiedAppServerCompatibility(root, receipt);
  const destination = path.join(directory, 'delivery', 'bridge', hash(releaseBytes));
  await releasePath(root, destination);
  await mkdir(destination, { recursive: true });
  const assets = [];
  // Older Bridge versions interpret an App Server sidecar as an update offer.
  const files = [[bridgeSetupName, bytes], [bridgeSetupName + '.sha256', Buffer.from(checksum(digest))], [bridgeReleaseManifest, releaseBytes]];
  for (const [name, content] of files) {
    const file = path.join(destination, name);
    await writeFrozen(root, file, content);
    assets.push({ name, file: path.relative(root, file).split(path.sep).join('/'), sha256: hash(content), sizeBytes: content.length });
  }
  return { sha256: digest, sizeBytes: bytes.length, assets, ...(appServer ? { appServer } : {}), ...(receipt.updateChannel ? { updateChannel: receipt.updateChannel,
    ownerPushConfigured: receipt.ownerPushConfigured, sourcePathsNormalized: receipt.sourcePathsNormalized } : {}) };
}

/** Check the plan against canonical paths, expected metadata and frozen bytes. */
export async function verifyFrozenBridgeSetup(root, directory, bridge, plan) {
  const { source, tag } = plan;
  ensure(isBridgeReleaseTag(tag) && sourceCommit.test(source) && sha256.test(bridge?.sha256), 'Invalid Bridge release identity');
  requirePackagedChannel(bridge, plan);
  const release = manifest({ source, tag, digest: bridge.sha256, sizeBytes: bridge.sizeBytes });
  const releaseBytes = Buffer.from(stable(release) + '\n');
  const appServer = await verifiedAppServerCompatibility(root, bridge);
  ensure(Array.isArray(bridge.assets), 'Invalid frozen Bridge assets');
  const historicalSidecar = bridge.assets.some(asset => asset?.name === bridgeAppServerCompatibility);
  ensure(!historicalSidecar || appServer, 'Invalid frozen Bridge App Server sidecar');
  const nativeBytes = historicalSidecar ? Buffer.from(stable(appServer) + '\n') : null;
  const destination = path.join(directory, 'delivery', 'bridge', hash(nativeBytes ? Buffer.concat([releaseBytes, nativeBytes]) : releaseBytes));
  const expected = [[bridgeSetupName, bridge.sha256, bridge.sizeBytes], [bridgeSetupName + '.sha256', hash(checksum(bridge.sha256)), Buffer.byteLength(checksum(bridge.sha256))], [bridgeReleaseManifest, hash(releaseBytes), releaseBytes.length]];
  if (nativeBytes) expected.push([bridgeAppServerCompatibility, hash(nativeBytes), nativeBytes.length]);
  ensure(bridge.assets.length === expected.length, 'Invalid frozen Bridge assets');
  for (const [name, digest, sizeBytes] of expected) {
    const file = path.join(destination, name);
    const asset = bridge.assets.find(value => value?.name === name);
    ensure(asset?.file === path.relative(root, file).split(path.sep).join('/') && asset.sha256 === digest && asset.sizeBytes === sizeBytes, 'Invalid frozen Bridge asset record');
    ensure(hash(await setupBytes(root, file, sizeBytes)) === digest, 'Frozen Bridge asset changed: ' + name);
  }
  return bridge.assets;
}

function readUpdateManifest(text) {
  let record;
  try { record = JSON.parse(text); }
  catch { throw Error('Invalid public Bridge update manifest'); }
  const asset = record?.asset;
  ensure(isBridgeReleaseTag(record?.tag) && typeof record.source === 'string' &&
    record.source.length === 40 && sourceCommit.test(record.source) &&
    typeof asset?.sha256 === 'string' && asset.sha256.length === 64 && sha256.test(asset.sha256) &&
    Number.isSafeInteger(asset.sizeBytes) &&
    asset.sizeBytes > 0 && asset.sizeBytes <= bridgeSetupByteLimit &&
    text === stable(manifest({ source: record.source, tag: record.tag, digest: asset.sha256, sizeBytes: asset.sizeBytes })) + '\n',
  'Invalid public Bridge update manifest');
  return record;
}

function readUpdateHead(root, repositoryGit) {
  const value = repositoryGit(root, ['ls-remote', '--refs', 'origin', updateRef]).trim();
  if (!value) return null;
  const [commit, ref, ...rest] = value.split('\t');
  ensure(sourceCommit.test(commit) && ref === updateRef && rest.length === 0, 'Invalid public Bridge update branch');
  return commit;
}

function fetchUpdateManifest(root, previous, repositoryGit) {
  repositoryGit(root, ['fetch', '--no-tags', '--no-write-fetch-head', '--refmap=', 'origin', updateRef]);
  const tree = repositoryGit(root, ['ls-tree', '-z', previous]).split('\0');
  ensure(tree.length === 2 && tree[1] === '' &&
    /^100644 blob [a-f0-9]{40}\tbridge-release\.json$/.test(tree[0]), 'Unexpected files on the public Bridge update branch');
  const file = previous + ':' + bridgeReleaseManifest;
  const size = Number(repositoryGit(root, ['cat-file', '-s', file]).trim());
  ensure(Number.isSafeInteger(size) && size > 0 && size <= updateManifestLimit, 'Invalid public Bridge update manifest size');
  return repositoryGit(root, ['show', file]);
}

function commitUpdateManifest(root, previous, text, tag, repositoryGit) {
  const blob = repositoryGit(root, ['hash-object', '-w', '--stdin', '--no-filters'], { input: text }).trim();
  ensure(sourceCommit.test(blob), 'Invalid public Bridge manifest blob');
  const tree = repositoryGit(root, ['mktree', '-z'], { input: '100644 blob ' + blob + '\t' + bridgeReleaseManifest + '\0' }).trim();
  ensure(sourceCommit.test(tree), 'Invalid public Bridge update tree');
  const env = { ...process.env, GIT_AUTHOR_NAME: 'Codex Mobile', GIT_AUTHOR_EMAIL: 'codex-mobile@example.invalid',
    GIT_COMMITTER_NAME: 'Codex Mobile', GIT_COMMITTER_EMAIL: 'codex-mobile@example.invalid' };
  const commit = repositoryGit(root, ['commit-tree', tree, ...(previous ? ['-p', previous] : []),
    '-m', 'Publish Bridge update ' + tag], { env }).trim();
  ensure(sourceCommit.test(commit), 'Invalid public Bridge update commit');
  return commit;
}

async function verifyPublicUpdateManifest(repository, commit, text, fetcher, wait) {
  const url = `https://raw.githubusercontent.com/${repository}/${updateBranch}/${bridgeReleaseManifest}?commit=${commit}`;
  const expected = Buffer.from(text);
  for (let attempt = 0; attempt < 6; attempt++) {
    try {
      const response = await fetcher(url, { headers: { 'Cache-Control': 'no-cache' }, redirect: 'error', signal: AbortSignal.timeout(8000) });
      if (response.ok && response.body && Number(response.headers.get('content-length')) <= expected.length) {
        const chunks = [];
        let size = 0;
        for await (const chunk of response.body) {
          size += chunk.length;
          ensure(size <= expected.length, 'Public Bridge update manifest exceeds its expected size');
          chunks.push(Buffer.from(chunk));
        }
        if (Buffer.concat(chunks).equals(expected)) return;
      } else await response.body?.cancel();
    } catch { /* A just-updated branch can take time to appear on the raw host. */ }
    if (attempt < 5) await wait(3000);
  }
  throw Error('Public Bridge update manifest is not visible; retry the same delivery');
}

/** Advertise a public, already verified release without modifying the source checkout or its index. */
export async function publishBridgeUpdateIndex(root, plan, {
  repositoryGit = git, compareVersion, checkRequest, fetcher = fetch, wait = delay
}) {
  ensure(plan.private === false && validDeliveryRepository(plan.repository), 'Bridge static update requires a public release');
  const asset = plan.bridge?.assets?.find(item => item.name === bridgeReleaseManifest);
  ensure(asset && asset.sizeBytes <= updateManifestLimit, 'Missing bounded frozen Bridge manifest');
  const file = path.join(root, asset.file);
  const text = (await setupBytes(root, file, asset.sizeBytes)).toString('utf8');
  ensure(hash(text) === asset.sha256, 'Frozen Bridge manifest changed');
  const candidate = readUpdateManifest(text);
  ensure(candidate.tag === plan.tag && candidate.source === plan.source &&
    candidate.asset.sha256 === plan.bridge.sha256 && candidate.asset.sizeBytes === plan.bridge.sizeBytes,
  'Bridge update manifest differs from the published release');

  const previous = readUpdateHead(root, repositoryGit);
  let commit = previous;
  let published = text;
  if (previous) {
    const currentText = fetchUpdateManifest(root, previous, repositoryGit);
    const current = readUpdateManifest(currentText);
    const order = compareVersion(candidate.version, current.version);
    if (order === 0) ensure(text === currentText, 'Public Bridge update already has different bytes for this version');
    if (order > 0) commit = null;
    else published = currentText;
  }
  if (!commit) {
    commit = commitUpdateManifest(root, previous, published, candidate.tag, repositoryGit);
    await checkRequest();
    // A concurrent branch update must be reconciled on the next attempt.
    repositoryGit(root, ['push', 'origin', commit + ':' + updateRef]);
  }
  ensure(readUpdateHead(root, repositoryGit) === commit, 'Public Bridge update branch changed; retry the same delivery');
  await verifyPublicUpdateManifest(plan.repository, commit, published, fetcher, wait);
  await checkRequest();
  ensure(readUpdateHead(root, repositoryGit) === commit, 'Public Bridge update branch changed; retry the same delivery');
  return { ref: updateRef, source: commit, tag: readUpdateManifest(published).tag, sha256: hash(published) };
}
