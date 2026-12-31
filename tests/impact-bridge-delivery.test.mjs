import assert from 'node:assert/strict';
import { readFileSync, writeFileSync } from 'node:fs';
import { link, lstat, mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import {
  bridgeAppServerCompatibility, bridgeReleaseManifest, bridgeSetupBuildReceipt, bridgeSetupName,
  freezeBridgeSetup, publishBridgeUpdateIndex, verifyFrozenBridgeSetup
} from '../scripts/delivery-bridge.mjs';
import { compareVersion } from '../scripts/delivery-bridge-compatibility.mjs';
import { macServerBuildReceipt, macServerName, writeMacServerReceipt } from '../scripts/delivery-macos.mjs';
import { deliveryCommand, prepareDelivery, publishDelivery, retainDelivery } from '../scripts/delivery.mjs';
import { preflightRelease, readCandidate, retainedTags } from '../scripts/delivery-candidate.mjs';
import { freezeReleaseNotes } from '../scripts/delivery-notes.mjs';
import { readDeliveryConfig } from '../scripts/delivery-config.mjs';
import { beginDeliveryRequest, bindDeliveryCandidate, completeDeliveryTarget, readDeliveryRequest } from '../scripts/delivery-timeline.mjs';
import { distributionPaths } from '../scripts/distribution.mjs';
import { impactDirectory, safeImpactDirectory } from '../scripts/impact-proof.mjs';
import { hash, stable } from '../scripts/impact-util.mjs';

const source = 'a'.repeat(40);
const sourceSha256 = 'c'.repeat(64);
const tag = 'v0.11.99-preview.1';
const repository = 'owner/preview';
const updateRef = 'refs/heads/bridge-updates';
const executableBytes = Buffer.from('synthetic Bridge executable');
const notesText = '# Русский\n\n## Изменения\n- В Bridge восстановлено уведомление о завершении работы.\n\n# English\n\n## Changes\n- Restored Bridge completion notifications.\n';

async function writeNotes(root, body = notesText) {
  const file = path.join(root, 'release-notes.md');
  await writeFile(file, body);
  return file;
}

async function setupFixture(t, releaseTag = tag) {
  const root = await mkdtemp(path.join(tmpdir(), 'codex-bridge-delivery-'));
  t.after(() => rm(root, { recursive: true, force: true }));
  const buildDirectory = path.join(root, 'artifacts/windows-installer/setup-fixture');
  await mkdir(buildDirectory, { recursive: true });
  const executable = path.join(buildDirectory, bridgeSetupName);
  await writeFile(executable, executableBytes);
  const sha256 = hash(executableBytes);
  await writeFile(executable + '.sha256', sha256 + '  ' + bridgeSetupName + '\n');
  const receiptPath = path.join(buildDirectory, bridgeSetupBuildReceipt);
  const receipt = { schema: 1, kind: 'codex-mobile-bridge-setup-build', platform: 'win-x64', source, sourceSha256,
    sourceClean: true, setupValidated: true, name: bridgeSetupName, version: releaseTag.slice(1), sha256, sizeBytes: executableBytes.length };
  await writeFile(receiptPath, JSON.stringify(receipt));
  const directory = await safeImpactDirectory(root);
  return { root, directory, executable, receiptPath, receipt };
}

test('Bridge freeze binds clean admitted source and freezes the exact manifest consumed by Windows', async t => {
  const { root, directory, executable, receiptPath, receipt } = await setupFixture(t);
  const candidate = { source, sourceSha256, tag };
  const version = tag.slice(1);
  const frozen = await freezeBridgeSetup(root, directory, receiptPath, candidate);
  assert.deepEqual(await freezeBridgeSetup(root, directory, receiptPath, candidate), frozen);
  assert.deepEqual(await verifyFrozenBridgeSetup(root, directory, frozen, candidate), frozen.assets);
  const manifest = frozen.assets.find(asset => asset.name === bridgeReleaseManifest);
  assert.deepEqual(JSON.parse(await readFile(path.join(root, manifest.file), 'utf8')), {
    schema: 1, kind: 'codex-mobile-bridge-release', platform: 'win-x64', version, tag, source,
    asset: { name: bridgeSetupName, sha256: receipt.sha256, sizeBytes: executableBytes.length }
  });
  await assert.rejects(() => freezeBridgeSetup(root, directory, receiptPath, { ...candidate, sourceSha256: 'e'.repeat(64) }), /admitted clean source/);
  await assert.rejects(() => freezeBridgeSetup(root, directory, receiptPath, { ...candidate, tag: 'v0.11.99-preview.2' }), /version differs/);
  await writeFile(receiptPath, JSON.stringify({ ...receipt, sourceClean: false }));
  await assert.rejects(() => freezeBridgeSetup(root, directory, receiptPath, candidate), /admitted clean source/);
  await writeFile(receiptPath, JSON.stringify({ ...receipt, setupValidated: false }));
  await assert.rejects(() => freezeBridgeSetup(root, directory, receiptPath, candidate), /executable validation/);
  await writeFile(receiptPath, JSON.stringify(receipt));
  await writeFile(executable, Buffer.alloc(executableBytes.length));
  await assert.rejects(() => freezeBridgeSetup(root, directory, receiptPath, candidate), /checksum changed/);
  await writeFile(path.join(root, manifest.file), Buffer.alloc(manifest.sizeBytes));
  await assert.rejects(() => verifyFrozenBridgeSetup(root, directory, frozen, candidate), /Frozen Bridge asset changed/);
});

test('a Bridge release verifies its embedded App Server pin and advertises only the installer', async t => {
  const { root, directory, receiptPath, receipt } = await setupFixture(t);
  const appServer = { schema: 1, version: '0.173.0', sha256: 'a'.repeat(64) };
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config', bridgeAppServerCompatibility), JSON.stringify(appServer));
  const candidate = { source, sourceSha256, tag };
  await writeFile(receiptPath, JSON.stringify({ ...receipt, appServer: { ...appServer, version: '0.172.0' } }));
  await assert.rejects(() => freezeBridgeSetup(root, directory, receiptPath, candidate), /compatibility differs from source/);
  await writeFile(receiptPath, JSON.stringify({ ...receipt, appServer }));
  const frozen = await freezeBridgeSetup(root, directory, receiptPath, candidate);
  assert.deepEqual(await verifyFrozenBridgeSetup(root, directory, frozen, candidate), frozen.assets);
  assert.deepEqual(frozen.appServer, appServer);
  assert.deepEqual(frozen.assets.map(asset => asset.name), [bridgeSetupName, bridgeSetupName + '.sha256', bridgeReleaseManifest]);
  const manifest = frozen.assets.find(asset => asset.name === bridgeReleaseManifest);
  assert.equal(Object.hasOwn(JSON.parse(await readFile(path.join(root, manifest.file), 'utf8')), 'appServer'), false);
  await assert.rejects(() => lstat(path.join(root, path.dirname(manifest.file), bridgeAppServerCompatibility)), { code: 'ENOENT' });
  await assert.rejects(() => verifyFrozenBridgeSetup(root, directory, { ...frozen, appServer: { ...appServer, sha256: 'b'.repeat(64) } }, candidate), /compatibility differs from source/);
});

test('the frozen Bridge verifier still checks historical App Server sidecar bytes', async t => {
  const { root, directory, receiptPath } = await setupFixture(t);
  const appServer = { schema: 1, version: '0.173.0', sha256: 'a'.repeat(64) };
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config', bridgeAppServerCompatibility), JSON.stringify(appServer));
  const candidate = { source, sourceSha256, tag };
  const frozen = await freezeBridgeSetup(root, directory, receiptPath, candidate);
  const manifest = frozen.assets.find(asset => asset.name === bridgeReleaseManifest);
  const releaseBytes = await readFile(path.join(root, manifest.file));
  const nativeBytes = Buffer.from(stable(appServer) + '\n');
  const historical = path.join(path.dirname(path.join(root, manifest.file)), '..', hash(Buffer.concat([releaseBytes, nativeBytes])));
  await mkdir(historical);
  const assets = [];
  for (const asset of [...frozen.assets, { name: bridgeAppServerCompatibility, sha256: hash(nativeBytes), sizeBytes: nativeBytes.length }]) {
    const file = path.join(historical, asset.name);
    await writeFile(file, asset.file ? await readFile(path.join(root, asset.file)) : nativeBytes);
    assets.push({ ...asset, file: path.relative(root, file).split(path.sep).join('/') });
  }
  const bridge = { ...frozen, appServer, assets };
  assert.deepEqual(await verifyFrozenBridgeSetup(root, directory, bridge, candidate), assets);
  const nativeFile = path.join(historical, bridgeAppServerCompatibility);
  const tampered = (await readFile(nativeFile, 'utf8')).replace('0.173.0', '0.174.0');
  await writeFile(nativeFile, tampered);
  await assert.rejects(() => verifyFrozenBridgeSetup(root, directory, bridge, candidate), /Frozen Bridge asset changed/);
});

async function publicationFixture(t, { bridgeRequested, includeApk = true, privateChannel = true, ownerPushConfigured = false }) {
  const { root, directory, receiptPath, receipt } = await setupFixture(t);
  const apk = Buffer.from('synthetic APK');
  const distribution = { versionName: '0.11.99', versionCode: 99, sha256: hash(apk), ownerPushConfigured };
  const name = 'codex-mobile-' + distribution.versionName + '.apk';
  const file = `${impactDirectory}/delivery/${distribution.sha256}/${name}`;
  await mkdir(path.dirname(path.join(root, file)), { recursive: true });
  await writeFile(path.join(root, file), apk);
  await writeFile(path.join(root, file) + '.sha256', `${distribution.sha256}  ${name}\n`);
  if (!privateChannel && bridgeRequested) await writeFile(receiptPath, JSON.stringify({ ...receipt,
    updateChannel: { schema: 1, repository, private: false }, ownerPushConfigured: false, sourcePathsNormalized: true }));
  const bridge = bridgeRequested ? await freezeBridgeSetup(root, directory, receiptPath, { source, sourceSha256, tag, repository, private: privateChannel }) : null;
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify({ schema: 1, repository, private: privateChannel }));
  await writeFile(path.join(directory, 'published-baseline.json'), JSON.stringify({ apkSha256: '0'.repeat(64), versionCode: 98 }));
  const admissionPath = `${impactDirectory}/test-admission.json`;
  const admissionBytes = Buffer.from(JSON.stringify({ sourceSha256, proofs: [{ stage: 'synthetic' }] }));
  await writeFile(path.join(root, admissionPath), admissionBytes);
  const targets = includeApk ? (bridge ? ['apk', 'bridge', 'server'] : ['apk']) : ['bridge'];
  const request = await beginDeliveryRequest(root, { targets });
  const notes = await freezeReleaseNotes(root, await writeNotes(root));
  await bindDeliveryCandidate(root, { source, sourceSha256, tag, apkSha256: includeApk ? distribution.sha256 : null,
    ...(bridge ? { bridgeSha256: bridge.sha256 } : {}), notesSha256: notes.sha256 });
  const plan = { requestId: request.id, source, tag, repository, private: privateChannel, admission: { file: admissionPath, sha256: hash(admissionBytes) },
    distribution: includeApk ? distribution : null, asset: includeApk ? { name, file, sha256: distribution.sha256 } : null,
    notes, ...(bridge ? { bridge } : {}) };
  const validate = async () => includeApk ? distribution : null;
  return { root, plan, validate };
}

function syntheticGit({ alreadyTagged = false, releaseTag = tag, publicationRepository = repository, tagSource = source,
  publicSource = source, head = source, main = source } = {}) {
  const pushes = [];
  const calls = [];
  const invoke = (_, args) => {
    calls.push(args);
    if (args[0] === 'rev-parse') {
      if (args[1] === 'HEAD') return head;
      return source;
    }
    if (args[0] === 'remote') return 'https://github.com/' + publicationRepository + '.git';
    if (args[0] === 'ls-remote') {
      if (args.includes('refs/heads/main')) return main + '\trefs/heads/main\n';
      return alreadyTagged ? tagSource + '\trefs/tags/' + releaseTag + '^{}\n' : '';
    }
    if (args[0] === 'merge') {
      assert.deepEqual(args, ['merge', '--ff-only', publicSource]);
      head = publicSource;
      return '';
    }
    if (args[0] === 'push') {
      pushes.push(args);
      const ref = args.find(arg => arg.endsWith(':refs/heads/main'));
      assert.ok(ref);
      main = ref.slice(0, -':refs/heads/main'.length);
      if (args.includes('refs/tags/' + releaseTag)) alreadyTagged = true;
    }
    else assert.ok(['status', 'merge-base', 'tag'].includes(args[0]), args.join(' '));
    return '';
  };
  return { invoke, pushes, calls, head: () => head, main: () => main };
}

function syntheticRelease({ corrupt = false, corruptAsset = bridgeSetupName, visibility = 'PRIVATE', nameWithOwner = repository,
  ignoresNotes = false, changesBodyOnDownload = false, releaseTag = tag, onPublish,
  partialCreateCount, partialUploadCount, omittedDigest, changesReleaseIdentityOnDownload = false } = {}) {
  const assets = new Map();
  const calls = [], uploads = [], downloads = [];
  let created = false;
  let releaseId = 'synthetic-release-id';
  let draft = true;
  let body = '';
  let prerelease = false;
  let latest = false;
  let title = '';
  const readNotes = args => { if (!ignoresNotes) body = readFileSync(args[args.indexOf('--notes-file') + 1], 'utf8'); };
  const upload = (files, count) => {
    for (const file of files.slice(0, count)) {
      const name = path.basename(file);
      assert.equal(assets.has(name), false, 'An uploaded asset cannot be replaced');
      assets.set(name, readFileSync(file));
    }
  };
  const invoke = (_, args) => {
    calls.push(args[1]);
    if (args[0] === 'repo') return JSON.stringify({ nameWithOwner, visibility });
    switch (args[1]) {
      case 'list': return JSON.stringify(created ? [{ tagName: releaseTag, isDraft: draft }] : []);
      case 'create':
        assert.equal(created, false);
        created = true;
        readNotes(args);
        prerelease = args.includes('--prerelease');
        title = args[args.indexOf('--title') + 1];
        upload(args.slice(args.indexOf('--notes-file') + 2), partialCreateCount);
        if (partialCreateCount !== undefined) throw Error('Synthetic interrupted release create');
        return '';
      case 'upload': {
        assert.equal(draft && created, true);
        assert.ok(!args.includes('--clobber'));
        const files = args.slice(args.indexOf('--repo') + 2);
        uploads.push(files.map(file => path.basename(file)));
        upload(files, partialUploadCount);
        if (partialUploadCount !== undefined) {
          partialUploadCount = undefined;
          throw Error('Synthetic interrupted release upload');
        }
        return '';
      }
      case 'view':
        if (args[2] === '--repo') assert.ok(latest && !draft && !prerelease, 'A stable release must become latest');
        assert.ok(created, 'Remote release must exist');
        return JSON.stringify({ id: releaseId, tagName: releaseTag, isDraft: draft, isPrerelease: prerelease, name: title, body, url: 'https://github.com/' + nameWithOwner + '/releases/tag/' + releaseTag,
          assets: [...assets].map(([name, bytes]) => ({ name, id: 'asset-' + name, size: bytes.length, state: 'uploaded', digest: name === omittedDigest ? undefined : 'sha256:' + hash(bytes) })) });
      case 'download': {
        const names = args.flatMap((arg, index) => arg === '--pattern' ? [args[index + 1]] : []);
        downloads.push(names);
        for (const name of names) if (assets.has(name)) {
          const bytes = assets.get(name);
          writeFileSync(path.join(args[args.indexOf('--dir') + 1], name), corrupt && name === corruptAsset ? Buffer.alloc(bytes.length) : bytes);
        }
        if (changesBodyOnDownload) body = 'changed concurrently';
        if (changesReleaseIdentityOnDownload) releaseId = 'replacement-release-id';
        return '';
      }
      case 'edit':
        if (args.includes('--notes-file')) readNotes(args);
        if (args.includes('--draft=false')) {
          onPublish?.();
          draft = false;
        }
        if (args.includes('--latest')) latest = true;
        return '';
      default: assert.fail(args.join(' '));
    }
  };
  return { invoke, assets, calls, uploads, downloads, body: () => body, draft: () => draft,
    channel: () => ({ prerelease, latest, title }),
    replaceBody: value => { body = value; }, replaceIdentity: () => { releaseId = 'replacement-release-id'; }, stopCorrupting: () => { corrupt = false; } };
}

function syntheticUpdatePublication(remote) {
  return async (root, plan, { checkRequest }) => {
    assert.equal(remote.draft(), false, 'A draft cannot be used for Bridge updates');
    await checkRequest();
    const manifest = plan.bridge.assets.find(asset => asset.name === bridgeReleaseManifest);
    assert.deepEqual(await readFile(path.join(root, manifest.file)), remote.assets.get(bridgeReleaseManifest));
    return { ref: updateRef, source: '7'.repeat(40), tag: plan.tag, sha256: manifest.sha256 };
  };
}

function syntheticUpdateBranch() {
  let head = null, text, parent = null, pending = null, visible = true;
  const commits = new Map(), pushes = [], requests = [];
  const git = (_, args, { input } = {}) => {
    switch (args[0]) {
      case 'ls-remote':
        assert.deepEqual(args, ['ls-remote', '--refs', 'origin', updateRef]);
        return head ? head + '\t' + updateRef + '\n' : '';
      case 'fetch':
        assert.deepEqual(args, ['fetch', '--no-tags', '--no-write-fetch-head', '--refmap=', 'origin', updateRef]);
        assert.ok(head);
        return '';
      case 'ls-tree':
        assert.deepEqual(args, ['ls-tree', '-z', head]);
        return '100644 blob ' + 'b'.repeat(40) + '\t' + bridgeReleaseManifest + '\0';
      case 'cat-file':
        assert.deepEqual(args, ['cat-file', '-s', head + ':' + bridgeReleaseManifest]);
        return String(Buffer.byteLength(commits.get(head)));
      case 'show':
        assert.deepEqual(args, ['show', head + ':' + bridgeReleaseManifest]);
        return commits.get(head);
      case 'hash-object':
        assert.deepEqual(args, ['hash-object', '-w', '--stdin', '--no-filters']);
        text = input;
        return 'b'.repeat(40);
      case 'mktree':
        assert.deepEqual(args, ['mktree', '-z']);
        assert.equal(input, '100644 blob ' + 'b'.repeat(40) + '\t' + bridgeReleaseManifest + '\0');
        return 'c'.repeat(40);
      case 'commit-tree':
        assert.deepEqual(args.slice(0, head ? 4 : 2), ['commit-tree', 'c'.repeat(40), ...(head ? ['-p', head] : [])]);
        pending = hash(text + (head ?? '')).slice(0, 40);
        parent = head;
        commits.set(pending, text);
        return pending;
      case 'push':
        assert.deepEqual(args, ['push', 'origin', pending + ':' + updateRef]);
        assert.equal(parent, head);
        head = pending;
        pushes.push(head);
        return '';
      default: assert.fail(args.join(' '));
    }
  };
  const fetcher = async (url, options) => {
    assert.equal(options.redirect, 'error');
    assert.equal(url, `https://raw.githubusercontent.com/${repository}/bridge-updates/${bridgeReleaseManifest}?commit=${head}`);
    requests.push(url);
    return visible ? new Response(commits.get(head)) : new Response(null, { status: 404 });
  };
  return { git, fetcher, pushes, requests, show: () => commits.get(head), visible: value => { visible = value; } };
}

test('public Bridge index publishes exact manifest bytes, resumes an incomplete readback and never rolls back the version', async t => {
  const { root, directory, receiptPath, receipt } = await setupFixture(t);
  const channel = { schema: 1, repository, private: false };
  async function releasePlan(releaseTag, producer = source) {
    await writeFile(receiptPath, stable({ ...receipt, version: releaseTag.slice(1), source: producer,
      updateChannel: channel, ownerPushConfigured: false, sourcePathsNormalized: true }));
    const plan = { ...channel, source: producer, sourceSha256, tag: releaseTag };
    return { ...plan, bridge: await freezeBridgeSetup(root, directory, receiptPath, plan) };
  }
  const preview = await releasePlan(tag);
  const stableRelease = await releasePlan('v0.11.99');
  const conflicting = await releasePlan(stableRelease.tag, '6'.repeat(40));
  const index = syntheticUpdateBranch();
  const options = { repositoryGit: index.git, compareVersion, checkRequest: async () => {},
    fetcher: index.fetcher, wait: async () => {} };

  index.visible(false);
  await assert.rejects(publishBridgeUpdateIndex(root, preview, options), /not visible/);
  assert.equal(index.pushes.length, 1, 'The release and index branch can survive a readback failure');
  assert.equal(index.requests.length, 6);
  index.visible(true);
  const first = await publishBridgeUpdateIndex(root, preview, options);
  assert.equal(first.source, index.pushes[0]);
  assert.equal(first.tag, preview.tag);
  const frozen = preview.bridge.assets.find(asset => asset.name === bridgeReleaseManifest);
  assert.equal(index.show(), await readFile(path.join(root, frozen.file), 'utf8'));
  assert.equal(first.sha256, frozen.sha256);
  assert.equal(index.pushes.length, 1, 'An exact retry must not push another commit');

  const newer = await publishBridgeUpdateIndex(root, stableRelease, options);
  assert.equal(index.pushes.length, 2);
  assert.equal(newer.tag, stableRelease.tag);
  assert.deepEqual(await publishBridgeUpdateIndex(root, preview, options), newer);
  await assert.rejects(publishBridgeUpdateIndex(root, conflicting, options), /different bytes for this version/);
  assert.equal(index.pushes.length, 2, 'An older or conflicting release must not replace the live update');
});

test('joint publication checks every draft asset and keeps installed-server readiness independent', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true });
  const remote = syntheticRelease();
  const git = syntheticGit();
  const result = await publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke });
  assert.equal(remote.assets.size, 5);
  assert.deepEqual(remote.channel(), { prerelease: true, latest: false, title: 'Codex Mobile 0.11.99 preview' });
  assert.equal(result.isPrerelease, true);
  assert.deepEqual(remote.calls, ['view', 'list', 'create', 'view', 'download', 'view', 'edit', 'view']);
  assert.equal(remote.body(), notesText);
  assert.equal(result.notesSha256, plan.notes.sha256);
  assert.deepEqual(result.timing.pendingTargets, ['server']);
  assert.equal(result.bridgeSha256, plan.bridge.sha256);
  const request = await readDeliveryRequest(root, plan.requestId);
  assert.equal(request.completions.bridge.bridgeSha256, plan.bridge.sha256);
  assert.equal(request.completions.apk.apkSha256, result.apkSha256);
  assert.equal(request.readyAt, null);
  assert.ok(git.pushes[0].includes('refs/tags/' + tag));
});

test('a new active request invalidates earlier APK, Bridge, macOS and source publication plans', async t => {
  for (const target of ['apk', 'bridge', 'macos', 'source']) await t.test(target, async t => {
    let root, plan, options, remote, git;
    if (target === 'apk' || target === 'bridge') {
      const fixture = await publicationFixture(t, { bridgeRequested: target === 'bridge', includeApk: target === 'apk' });
      ({ root, plan } = fixture);
      remote = syntheticRelease(); git = syntheticGit();
      options = { ownerAuthorized: true, validate: fixture.validate, remote: remote.invoke, repositoryGit: git.invoke };
    } else {
      const fixture = await macPublicationFixture(t, [target]);
      ({ root, options, remote, git } = fixture);
      plan = await prepareDelivery(root, target === 'source' ? {} : fixture.input, fixture.preparation);
    }
    const newRequest = await beginDeliveryRequest(root, { targets: target === 'source' ? ['apk'] : ['source'], newRequest: true });
    const before = [...git.calls];
    await assert.rejects(publishDelivery(root, plan, options), /active request/);
    assert.deepEqual(git.calls, before);
    assert.deepEqual(remote.calls, []);
    assert.deepEqual(git.pushes, []);
    assert.equal((await readDeliveryRequest(root)).id, newRequest.id);
    assert.equal((await readDeliveryRequest(root)).candidate, null);
  });
});

test('request replacement while preparing or verifying publication cannot bind or publish the stale plan', async t => {
  const { root, request, input, preparation } = await macPublicationFixture(t, ['apk']);
  const original = await preparation.admit();
  const replacement = { ...preparation, admit: async () => {
    await beginDeliveryRequest(root, { targets: ['source'], newRequest: true });
    return original;
  } };
  await assert.rejects(prepareDelivery(root, { notesFile: input.notesFile }, replacement), /active request/);
  assert.equal((await readDeliveryRequest(root)).candidate, null);
  await assert.rejects(bindDeliveryCandidate(root, { source, sourceSha256 }, { requestId: request.id }), /active request/);

  const fixture = await publicationFixture(t, { bridgeRequested: false });
  const remote = syntheticRelease(), git = syntheticGit();
  await assert.rejects(publishDelivery(fixture.root, fixture.plan, {
    ownerAuthorized: true, remote: remote.invoke, repositoryGit: git.invoke,
    validate: async () => {
      await beginDeliveryRequest(fixture.root, { targets: ['source'], newRequest: true });
      return fixture.validate();
    }
  }), /active request/);
  assert.deepEqual(remote.calls, []);
  assert.deepEqual(git.pushes, []);
  assert.equal((await readDeliveryRequest(fixture.root)).candidate, null);
});

test('the frozen APK request binds its exact release tag before any remote operation', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: false });
  const remote = syntheticRelease(), git = syntheticGit();
  await assert.rejects(publishDelivery(root, { ...plan, tag: 'v0.11.99-preview.2' }, {
    ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke,
  }), /Release tag differs from the frozen request/);
  assert.deepEqual(remote.calls, []);
  assert.deepEqual(git.pushes, []);
});

test('joint delivery defaults to a stable latest release and promotes the unchanged admitted APK', async t => {
  const releaseTag = 'v0.11.99';
  const { root, directory, receiptPath, receipt } = await setupFixture(t, releaseTag);
  const apk = Buffer.from('synthetic APK previously published as preview');
  const distribution = { versionName: '0.11.99', versionCode: 99, sha256: hash(apk), ownerPushConfigured: false };
  const apkPath = path.join(root, distributionPaths.apk);
  await mkdir(path.dirname(apkPath), { recursive: true });
  await writeFile(apkPath, apk);
  await writeFile(receiptPath, JSON.stringify({ ...receipt, updateChannel: { schema: 1, repository, private: false },
    ownerPushConfigured: false, sourcePathsNormalized: true }));
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify({ schema: 1, repository, private: false }));
  const baseline = path.join(directory, 'published-baseline.json');
  const publishedPreview = { tag, apkSha256: distribution.sha256, versionCode: distribution.versionCode };
  await writeFile(baseline, JSON.stringify(publishedPreview));
  await beginDeliveryRequest(root, { targets: ['apk', 'bridge'] });
  const git = syntheticGit({ releaseTag });
  const admission = { sourceSha256, distribution, proofs: [{ stage: 'synthetic' }] };
  const validate = async () => distribution;
  const input = { bridgeSetup: receiptPath, notesFile: await writeNotes(root) };
  const preparation = { admit: async () => admission, validate, repositoryGit: git.invoke };
  await assert.rejects(() => prepareDelivery(root, { ...input, tag: 'v0.11.100' }, preparation), /differs from APK versionName/);
  await assert.rejects(() => prepareDelivery(root, { ...input, tag }, preparation), /Setup version differs/);
  const plan = await prepareDelivery(root, input, preparation);
  assert.equal(plan.tag, releaseTag);
  const remote = syntheticRelease({ releaseTag, visibility: 'PUBLIC' });
  const options = { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke,
    updateBridgeIndex: syntheticUpdatePublication(remote) };
  await assert.rejects(() => publishDelivery(root, { ...plan, tag: 'v0.11.100' }, options), /differs from APK versionName/);
  await writeFile(baseline, JSON.stringify({ ...publishedPreview, apkSha256: hash('other APK') }));
  await assert.rejects(() => publishDelivery(root, plan, options), /greater versionCode/);
  await writeFile(baseline, JSON.stringify({ ...publishedPreview, versionCode: 100 }));
  await assert.rejects(() => publishDelivery(root, plan, options), /versionCode differs/);
  assert.deepEqual(git.pushes, []);
  await writeFile(baseline, JSON.stringify(publishedPreview));
  const result = await publishDelivery(root, plan, options);
  assert.equal(result.tag, releaseTag);
  assert.equal(result.isPrerelease, false);
  assert.equal(result.apkSha256, distribution.sha256);
  assert.equal(result.versionCode, distribution.versionCode);
  assert.deepEqual(remote.channel(), { prerelease: false, latest: true, title: 'Codex Mobile 0.11.99' });
  assert.equal(remote.assets.size, 5);
  assert.deepEqual(result.timing.pendingTargets, []);
  assert.ok(git.pushes[0].includes('refs/tags/' + releaseTag));
  const retryGit = syntheticGit({ releaseTag, alreadyTagged: true });
  const retry = await publishDelivery(root, plan, { ...options, repositoryGit: retryGit.invoke });
  assert.equal(retry.isPrerelease, false);
  assert.equal(remote.calls.filter(call => call === 'create').length, 1);
  assert.equal(remote.calls.filter(call => call === 'edit').length, 1);
});

async function macPublicationFixture(t, targets) {
  const version = '0.11.99';
  const releaseTag = 'v' + version;
  const { root, directory, receiptPath, receipt } = await setupFixture(t, releaseTag);
  const channel = { schema: 1, repository, private: false };
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify(channel));
  await writeFile(receiptPath, JSON.stringify({ ...receipt, updateChannel: channel, ownerPushConfigured: false, sourcePathsNormalized: true }));
  await writeFile(path.join(directory, 'published-baseline.json'), JSON.stringify({ apkSha256: '0'.repeat(64), versionCode: 98 }));
  const apk = Buffer.from('synthetic admitted APK');
  const apkPath = path.join(root, distributionPaths.apk);
  await mkdir(path.dirname(apkPath), { recursive: true });
  await writeFile(apkPath, apk);
  const distribution = { versionName: version, versionCode: 99, sha256: hash(apk), ownerPushConfigured: false };
  const admission = { producer: source, sourceSha256, distribution, proofs: [{ stage: 'apk-build',
    reference: { id: hash('build execution') }, collection: { distribution, testsSha256: hash('instrumentation') } }] };
  const name = macServerName(version);
  const build = path.join(root, 'artifacts', name);
  const installer = Buffer.from('synthetic installer');
  const archive = Buffer.from('synthetic archive');
  await mkdir(build);
  await writeFile(path.join(build, name + '.pkg'), installer);
  await writeFile(path.join(build, name + '.tar.gz'), archive);
  await writeMacServerReceipt(build, { version, source, sourceInputs: sourceSha256, sourceClean: true, runtime: 'osx-arm64' },
    hash(installer), hash(archive));
  const macosBuild = path.join(build, macServerBuildReceipt);
  const input = { macosBuild, notesFile: await writeNotes(root), ...(targets.includes('bridge') ? { bridgeSetup: receiptPath } : {}) };
  const git = syntheticGit({ releaseTag });
  const validate = async (_, accepted) => accepted.distribution;
  const preparation = { admit: async () => admission, validate, repositoryGit: git.invoke };
  const request = targets.length ? await beginDeliveryRequest(root, { targets }) : null;
  const remote = syntheticRelease({ releaseTag, visibility: 'PUBLIC' });
  const options = { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke,
    updateBridgeIndex: syntheticUpdatePublication(remote) };
  return { root, name, releaseTag, request, input, preparation, options, remote, git, receiptPath };
}

async function retainedFixture(t) {
  const fixture = await macPublicationFixture(t, []);
  const { root, releaseTag, receiptPath, preparation, input } = fixture;
  const targets = ['apk', 'bridge', 'macos'];
  const admission = await preparation.admit();
  await writeFile(path.join(root, impactDirectory, 'admission.json'), stable(admission));
  const retain = { targets, tag: releaseTag, bridgeSetup: receiptPath, macosBuild: input.macosBuild };
  const saved = await retainDelivery(root, retain, preparation);
  assert.deepEqual(await retainDelivery(root, retain, preparation), saved);
  assert.deepEqual(await retainedTags(root), [releaseTag]);
  assert.equal(await readDeliveryRequest(root), null);
  assert.equal(fixture.remote.calls.length, 0);
  return { ...fixture, admission, targets, retain };
}

test('publish later automatically selects the verified set without the build folders or a new test execution', async t => {
  const { root, releaseTag, targets, input, preparation, options, remote, receiptPath, admission } = await retainedFixture(t);
  await rm(receiptPath);
  await rm(input.macosBuild);
  const request = await beginDeliveryRequest(root, { targets });
  const plan = await prepareDelivery(root, { notesFile: input.notesFile }, { ...preparation,
    admit: async (_, { retainedBuild }) => {
      assert.equal(retainedBuild.executionId, admission.proofs[0].reference.id);
      assert.equal(retainedBuild.testsSha256, hash('instrumentation'));
      return admission;
    } });
  assert.equal(plan.tag, releaseTag);
  assert.equal(plan.requestId, request.id);
  await assert.rejects(publishDelivery(root, plan, { ...options, ownerAuthorized: false }), /authorization/);
  assert.equal(remote.calls.length, 0);
  const result = await publishDelivery(root, plan, options);
  assert.equal(remote.assets.size, 9);
  assert.deepEqual(result.timing.pendingTargets, []);
  assert.equal(result.apkSha256, admission.distribution.sha256);
});

test('admitted release links advance main but the stable tag remains on the tested producer', async t => {
  const { root, releaseTag, input, targets, admission, preparation, options } = await retainedFixture(t);
  const head = 'd'.repeat(40);
  const git = syntheticGit({ head, releaseTag });
  let diff = 'docs/windows-installer.md\0';
  const repositoryGit = (dir, args) => args[0] === 'diff' ? diff : git.invoke(dir, args);
  const settings = { ...preparation, repositoryGit, admit: async () => ({ ...admission, producer: head }) };
  const args = { tag: releaseTag, notesFile: input.notesFile };
  await beginDeliveryRequest(root, { targets });
  for (const file of ['docs/windows-installer.md', 'server/Changed.cs', 'apps/android/app/build.gradle.kts']) {
    diff = file + '\0';
    await assert.rejects(prepareDelivery(root, args, settings), /allowlist/);
  }
  diff = 'README.md\0docs/handoff.md\0';
  const plan = await prepareDelivery(root, args, settings);
  assert.equal(plan.publicationBase, head);
  assert.equal(plan.source, source);
  const result = await publishDelivery(root, plan, { ...options, repositoryGit });
  assert.equal(git.main(), head);
  assert.ok(git.calls.some(call => call[0] === 'tag' && call[2] === releaseTag && call[3] === source));
  assert.equal(result.publicSource, head);
  assert.equal(result.source, source);
});

test('retained Android tests, package bytes and local record cannot be silently replaced', async t => {
  const { root, releaseTag, targets, input, preparation, admission } = await retainedFixture(t);
  await beginDeliveryRequest(root, { targets });
  const args = { tag: releaseTag, notesFile: input.notesFile };
  const changed = structuredClone(admission);
  changed.proofs[0].collection.testsSha256 = hash('different tests');
  await assert.rejects(prepareDelivery(root, args, { ...preparation, admit: async () => changed }), /APK pair/);
  const candidate = await readCandidate(root, releaseTag);
  await writeFile(path.join(root, candidate.bridge.assets[0].file), 'changed');
  await assert.rejects(prepareDelivery(root, args, preparation), /Setup|Bridge|installer/);
  const record = path.join(root, impactDirectory, 'candidates', releaseTag + '.json');
  await writeFile(record, stable({ candidate, sha256: hash('different') }));
  await assert.rejects(prepareDelivery(root, args, preparation), /record changed/);
});

test('local preflight catches an installed Bridge, occupied tag and old APK code before building', async t => {
  const { root, releaseTag } = await macPublicationFixture(t, []);
  const settings = { localAppData: root, repositoryGit: () => '' };
  const options = { targets: ['apk', 'bridge', 'macos'], tag: releaseTag };
  const version = path.join(root, 'CodexMobile/Windows/app/bridge-release.version');
  await mkdir(path.dirname(version), { recursive: true });
  await writeFile(version, '0.11.99');
  await assert.rejects(preflightRelease(root, options, settings), /is installed/);
  await assert.rejects(preflightRelease(root, options, { ...settings, repositoryGit: () => releaseTag }), /already exists/);
  await writeFile(version, '0.11.98');
  const gradle = path.join(root, 'apps/android/app/build.gradle.kts');
  await writeFile(gradle, '  versionName = "0.11.99"\n  versionCode = 98');
  await assert.rejects(preflightRelease(root, options, settings), /greater versionCode/);
  await writeFile(gradle, '  versionName = "0.11.99"\n  versionCode = 99');
  assert.equal((await preflightRelease(root, options, settings)).availableLocally, true);
  assert.equal(await readDeliveryRequest(root), null);
});

test('invalid release notes stop before the admission is collected', async t => {
  const { root, releaseTag, preparation } = await macPublicationFixture(t, ['apk']);
  const notesFile = await writeNotes(root, 'Wrong headings');
  await assert.rejects(prepareDelivery(root, { tag: releaseTag, notesFile },
    { ...preparation, admit: () => assert.fail('Unexpected admission') }), /Release notes/);
});

test('stable Android, Windows and macOS publication freezes and verifies all nine assets and can be retried', async t => {
  const { root, name, releaseTag, request, input, preparation, options, remote } =
    await macPublicationFixture(t, ['apk', 'bridge', 'macos']);
  await assert.rejects(() => prepareDelivery(root, { ...input, macosBuild: undefined }, preparation), /--macos-build/);
  await assert.rejects(() => prepareDelivery(root, { ...input, bridgeSetup: undefined }, preparation), /--bridge-setup/);
  await assert.rejects(() => prepareDelivery(root, input, { ...preparation, validate: async () => null }), /APK/);
  const plan = await prepareDelivery(root, input, preparation);
  assert.equal(plan.tag, releaseTag);
  assert.equal(plan.requestId, request.id);
  assert.equal((await readDeliveryRequest(root)).candidate.macosSha256, plan.macos.sha256);
  const result = await publishDelivery(root, plan, options);
  assert.deepEqual(remote.channel(), { prerelease: false, latest: true, title: 'Codex Mobile 0.11.99' });
  const macNames = ['.pkg', '.pkg.sha256', '.tar.gz', '.tar.gz.sha256'].map(suffix => name + suffix);
  assert.deepEqual([...remote.assets.keys()], [plan.asset.name, plan.asset.name + '.sha256',
    bridgeSetupName, bridgeSetupName + '.sha256', bridgeReleaseManifest, ...macNames]);
  assert.deepEqual(result.macosAssets, macNames.map(name => ({ name, sha256: hash(remote.assets.get(name)), sizeBytes: remote.assets.get(name).length })));
  assert.equal(result.macosSha256, plan.macos.sha256);
  assert.deepEqual(result.timing.pendingTargets, []);
  assert.equal((await readDeliveryRequest(root)).completions.macos.macosSha256, plan.macos.sha256);
  const retry = syntheticGit({ alreadyTagged: true, releaseTag });
  await publishDelivery(root, plan, { ...options, repositoryGit: retry.invoke });
  assert.equal(remote.calls.filter(call => call === 'create').length, 1);
  assert.equal(remote.calls.filter(call => call === 'edit').length, 1);
  remote.assets.delete(name + '.pkg.sha256');
  await assert.rejects(() => publishDelivery(root, plan, options), /Remote release assets differ/);
  assert.deepEqual(remote.uploads, [], 'Published release assets must never be repaired in place');
});

test('an interrupted joint draft resumes only missing assets after verifying every existing byte', async t => {
  const { root, releaseTag, input, preparation, options, git } = await macPublicationFixture(t, ['apk', 'bridge', 'macos']);
  const plan = await prepareDelivery(root, input, preparation);
  const remote = syntheticRelease({ releaseTag, visibility: 'PUBLIC', partialCreateCount: 3, partialUploadCount: 2 });
  const publication = { ...options, remote: remote.invoke, updateBridgeIndex: syntheticUpdatePublication(remote) };
  const names = [plan.asset.name, plan.asset.name + '.sha256', ...plan.bridge.assets.map(asset => asset.name), ...plan.macos.assets.map(asset => asset.name)];
  await assert.rejects(publishDelivery(root, plan, publication), /interrupted release create/);
  assert.deepEqual([...remote.assets.keys()], names.slice(0, 3));
  const first = new Map(remote.assets);
  assert.ok((await readDeliveryRequest(root, plan.requestId)).events.some(event => event.type === 'remote-release-observed' && event.releaseId === 'synthetic-release-id'));
  await assert.rejects(publishDelivery(root, plan, publication), /interrupted release upload/);
  assert.deepEqual(remote.downloads, [names.slice(0, 3)]);
  assert.deepEqual(remote.uploads, [names.slice(3)]);
  assert.deepEqual([...remote.assets.keys()], names.slice(0, 5));
  assert.deepEqual((await readDeliveryRequest(root, plan.requestId)).completions, {});
  assert.equal(remote.draft(), true);
  const result = await publishDelivery(root, plan, publication);
  assert.deepEqual(remote.downloads, [names.slice(0, 3), names.slice(0, 5), names]);
  assert.deepEqual(remote.uploads, [names.slice(3), names.slice(5)]);
  assert.deepEqual([...remote.assets.keys()], names);
  for (const [name, bytes] of first) assert.deepEqual(remote.assets.get(name), bytes);
  assert.equal(remote.calls.filter(call => call === 'create').length, 1);
  assert.equal(git.calls.filter(args => args[0] === 'tag' && args[1] === '-a').length, 1);
  assert.equal(remote.draft(), false);
  assert.deepEqual(result.timing.pendingTargets, []);
});

test('an existing empty draft can recover without creating another release', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: false });
  const remote = syntheticRelease({ partialCreateCount: 0 }), git = syntheticGit();
  const publication = { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke };
  await assert.rejects(publishDelivery(root, plan, publication), /interrupted release create/);
  assert.equal(remote.assets.size, 0);
  await publishDelivery(root, plan, publication);
  assert.deepEqual(remote.uploads, [[plan.asset.name, plan.asset.name + '.sha256']]);
  assert.equal(remote.calls.filter(call => call === 'create').length, 1);
  assert.equal(remote.draft(), false);
});

test('draft recovery rejects foreign, changed, unreadable or replaced existing assets and unverified tags before mutation', async t => {
  const cases = ['foreign asset', 'changed checksum', 'unreadable bytes', 'changed release identity', 'replaced release', 'foreign tag', 'missing tag'];
  for (const scenario of cases) await t.test(scenario, async t => {
    const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true });
    const checksum = plan.asset.name + '.sha256';
    const remote = syntheticRelease({ partialCreateCount: 2, omittedDigest: checksum,
      corrupt: scenario === 'unreadable bytes', corruptAsset: checksum,
      changesReleaseIdentityOnDownload: scenario === 'changed release identity' });
    const git = syntheticGit();
    const publication = { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke };
    await assert.rejects(publishDelivery(root, plan, publication), /interrupted release create/);
    let expected = /Remote release assets differ/;
    if (scenario === 'foreign asset') remote.assets.set('foreign.zip', Buffer.from('foreign bytes'));
    if (scenario === 'changed checksum') {
      remote.assets.set(checksum, Buffer.alloc(remote.assets.get(checksum).length)); expected = /Downloaded release differs/;
    }
    if (scenario === 'unreadable bytes') expected = /Downloaded release differs/;
    if (scenario === 'changed release identity' || scenario === 'replaced release') {
      expected = /Remote release identity changed/;
      if (scenario === 'replaced release') remote.replaceIdentity();
    }
    let retryGit = git;
    if (scenario === 'foreign tag') {
      retryGit = syntheticGit({ alreadyTagged: true, tagSource: 'f'.repeat(40) }); expected = /Release tag belongs to another source/;
    }
    if (scenario === 'missing tag') {
      retryGit = syntheticGit(); expected = /Existing remote release has no verified source tag/;
    }
    const priorPushes = retryGit.pushes.length;
    await assert.rejects(publishDelivery(root, plan, { ...publication, repositoryGit: retryGit.invoke }), expected);
    assert.deepEqual(remote.uploads, []);
    assert.equal(retryGit.pushes.length, priorPushes);
    assert.equal(remote.draft(), true);
    assert.deepEqual((await readDeliveryRequest(root, plan.requestId)).completions, {});
  });
});

test('joint preparation refuses to replace a linked APK checksum when repeated', async t => {
  const { root, input, preparation } = await macPublicationFixture(t, ['apk', 'bridge', 'macos']);
  const first = await prepareDelivery(root, input, preparation);
  const again = await prepareDelivery(root, input, preparation);
  assert.deepEqual(again.asset, first.asset);
  const sidecar = path.join(root, first.asset.file + '.sha256');
  const other = path.join(root, 'keep');
  await writeFile(other, 'unchanged');
  await rm(sidecar);
  await link(other, sidecar);
  await assert.rejects(() => prepareDelivery(root, input, preparation), /linked files/);
  assert.equal(await readFile(other, 'utf8'), 'unchanged');
});

test('shared server publication ships Windows and macOS without adding the APK used by validation', async t => {
  const { root, name, input, preparation, options, remote } = await macPublicationFixture(t, ['bridge', 'macos']);
  const plan = await prepareDelivery(root, input, preparation);
  assert.equal(plan.distribution, null);
  const result = await publishDelivery(root, plan, options);
  assert.deepEqual([...remote.assets.keys()], [bridgeSetupName, bridgeSetupName + '.sha256', bridgeReleaseManifest,
    name + '.pkg', name + '.pkg.sha256', name + '.tar.gz', name + '.tar.gz.sha256']);
  assert.deepEqual(result.timing.pendingTargets, []);
  assert.equal(result.versionCode, 98);
});

test('macOS-only publication keeps the admitted APK private and retains the published Android baseline', async t => {
  const { root, releaseTag, input, preparation, options, remote, receiptPath } = await macPublicationFixture(t, ['macos']);
  await assert.rejects(() => prepareDelivery(root, { ...input, bridgeSetup: receiptPath }, preparation), /Windows installer must match the requested targets/);
  await assert.rejects(() => prepareDelivery(root, { ...input, macosBuild: undefined }, preparation), /--macos-build/);
  const plan = await prepareDelivery(root, input, preparation);
  assert.equal(plan.tag, releaseTag);
  assert.equal(plan.distribution, null);
  assert.equal(plan.asset, null);
  assert.equal(plan.bridge, undefined);
  const result = await publishDelivery(root, plan, options);
  assert.deepEqual([...remote.assets.keys()], plan.macos.assets.map(asset => asset.name));
  assert.equal(remote.assets.size, 4);
  assert.deepEqual(remote.channel(), { prerelease: false, latest: true, title: 'Codex Mobile Server for macOS 0.11.99' });
  assert.equal(result.apkSha256, '0'.repeat(64));
  assert.equal(result.versionCode, 98);
  assert.deepEqual(result.timing.pendingTargets, []);
  assert.equal(result.timing.deliveryCommandMs, result.deliveryCommandMs);
  assert.deepEqual(Object.keys((await readDeliveryRequest(root)).completions), ['macos']);
});

test('validation artifacts and extra receipts cannot expand a source-only publication', async t => {
  const { root, receiptPath, preparation, options, remote } = await macPublicationFixture(t, ['source']);
  await assert.rejects(() => prepareDelivery(root, { bridgeSetup: receiptPath }, preparation), /Windows installer must match/);
  const plan = await prepareDelivery(root, {}, preparation);
  assert.equal(plan.tag, null);
  assert.equal(plan.distribution, null);
  await publishDelivery(root, plan, options);
  assert.deepEqual(remote.calls, ['view']);
  assert.equal(remote.assets.size, 0);
});

test('macOS receipts cannot expand an existing request or be supplied at publication time', async t => {
  const { root, input, preparation } = await macPublicationFixture(t, ['apk', 'bridge']);
  await assert.rejects(() => prepareDelivery(root, { ...input, macosBuild: undefined }, { ...preparation, validate: async () => null }), /APK must match/);
  await assert.rejects(() => prepareDelivery(root, input, preparation), /requested targets/);
  await assert.rejects(() => deliveryCommand(root, ['publish', '--macos-build', input.macosBuild]), /belongs to deliver prepare/);
});

test('missing or changed macOS plans, files and checksums block publication before any push', async t => {
  const { root, input, preparation, options, remote, git } = await macPublicationFixture(t, ['macos']);
  const plan = await prepareDelivery(root, input, preparation);
  const { macos } = plan;
  await assert.rejects(() => publishDelivery(root, { ...plan, requestId: undefined, macos: undefined }, options), /active request/);
  await assert.rejects(() => publishDelivery(root, { ...plan, macos: undefined }, options), /requested targets/);
  await assert.rejects(() => publishDelivery(root, { ...plan, macos: { ...macos, sha256: hash('other') } }, options), /frozen request/);
  await assert.rejects(() => publishDelivery(root, { ...plan, macos: { ...macos, assets: macos.assets.slice(1) } }, options), /macOS/);
  for (const asset of macos.assets) {
    const file = path.join(root, asset.file);
    const original = await readFile(file);
    await writeFile(file, Buffer.alloc(original.length));
    await assert.rejects(() => publishDelivery(root, plan, options), /macOS asset changed/);
    await writeFile(file, original);
  }
  assert.deepEqual(git.pushes, []);
  assert.deepEqual(remote.calls, []);
});

test('a corrupt macOS archive download leaves the draft unpublished and server readiness independent', async t => {
  const { root, name, releaseTag, input, preparation, options } = await macPublicationFixture(t, ['macos', 'server']);
  const plan = await prepareDelivery(root, input, preparation);
  const remote = syntheticRelease({ releaseTag, visibility: 'PUBLIC', corrupt: true, corruptAsset: name + '.tar.gz' });
  const publication = { ...options, remote: remote.invoke };
  await assert.rejects(() => publishDelivery(root, plan, publication), /Downloaded release differs/);
  assert.ok(remote.draft());
  assert.deepEqual((await readDeliveryRequest(root)).completions, {});
  remote.stopCorrupting();
  const result = await publishDelivery(root, plan, { ...publication, repositoryGit: syntheticGit({ releaseTag, alreadyTagged: true }).invoke });
  assert.deepEqual(result.timing.pendingTargets, ['server']);
  assert.equal(result.timing.readyAt, null);
});

test('Bridge-only delivery defaults to the stable Setup version and requires an explicit experimental tag', async t => {
  const releaseTag = 'v0.11.99';
  const { root, receiptPath, receipt } = await setupFixture(t, releaseTag);
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify({ schema: 1, repository, private: true }));
  await beginDeliveryRequest(root, { targets: ['bridge'] });
  const git = syntheticGit({ releaseTag });
  const input = { bridgeSetup: receiptPath, notesFile: await writeNotes(root) };
  const preparation = { admit: async () => ({ sourceSha256, proofs: [] }), validate: async () => null, repositoryGit: git.invoke };
  const stablePlan = await prepareDelivery(root, input, preparation);
  assert.equal(stablePlan.tag, releaseTag);
  await writeFile(receiptPath, JSON.stringify({ ...receipt, version: tag.slice(1) }));
  await assert.rejects(() => prepareDelivery(root, input, preparation), /Setup version differs/);
  const previewPlan = await prepareDelivery(root, { ...input, tag }, preparation);
  assert.equal(previewPlan.tag, tag);
});

test('Bridge download mismatch leaves the private release draft with no completed targets', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true });
  const remote = syntheticRelease({ corrupt: true });
  const git = syntheticGit();
  await assert.rejects(() => publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke }), /Downloaded release differs/);
  assert.ok(!remote.calls.includes('edit'));
  assert.deepEqual((await readDeliveryRequest(root, plan.requestId)).completions, {});
});

test('APK-only publication still uploads exactly its two existing assets', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: false });
  const remote = syntheticRelease();
  const git = syntheticGit({ alreadyTagged: true });
  const result = await publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke });
  assert.deepEqual([...remote.assets.keys()], [plan.asset.name, plan.asset.name + '.sha256']);
  assert.deepEqual(result.timing.pendingTargets, []);
  assert.ok(!git.pushes[0].includes('refs/tags/' + tag));
});

test('release preparation requires substantive bilingual notes and freezes the exact body', async t => {
  const { root, receiptPath } = await setupFixture(t);
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify({ schema: 1, repository, private: true }));
  const admission = { sourceSha256, proofs: ['specs', 'node', 'security'].map(stage => ({ stage })) };
  const git = syntheticGit();
  const options = { admit: async () => admission, validate: async () => null, repositoryGit: git.invoke };
  const prepare = notesFile => prepareDelivery(root, { tag, bridgeSetup: receiptPath, notesFile }, options);
  await assert.rejects(() => prepare(), /--notes-file/);
  const generic = await writeNotes(root, 'Selected impact validation passed. specs, node, security.\nPublic preview.\n');
  await assert.rejects(() => prepare(generic), /# Русский/);
  const placeholder = await writeNotes(root, notesText.replace('Restored Bridge completion notifications.', 'TODO'));
  await assert.rejects(() => prepare(placeholder), /concrete content in ## Changes under # English/);
  const versionOnly = await writeNotes(root, notesText.replace('Restored Bridge completion notifications.', 'Codex Mobile 0.11.99 preview (build 99)'));
  await assert.rejects(() => prepare(versionOnly), /concrete content in ## Changes under # English/);
  const stageOnly = await writeNotes(root, notesText.replace('Restored Bridge completion notifications.', 'specs, node, security'));
  await assert.rejects(() => prepare(stageOnly), /concrete content in ## Changes under # English/);
  for (const heading of ['## Проверки', '## Validation', '### Test results']) {
    const report = await writeNotes(root, notesText + `\n${heading}\n- All tests passed.\n`);
    await assert.rejects(() => prepare(report), /omit validation reports/);
  }
  const snippetOnly = await writeNotes(root, notesText.replace('- Restored Bridge completion notifications.', '```md\n- Restored Bridge completion notifications.\n```'));
  await assert.rejects(() => prepare(snippetOnly), /concrete content in ## Changes under # English/);
  const hidden = await writeNotes(root, notesText.replace('# English', '<!-- # English'));
  await assert.rejects(() => prepare(hidden), /# English/);
  const partial = await writeNotes(root, notesText.replace('## Изменения', '## Другое'));
  await assert.rejects(() => prepare(partial), /## Изменения/);
  const original = await writeNotes(root, notesText.replace(/\n/g, '\r\n'));
  const plan = await prepare(original);
  await writeFile(original, 'changed after preparation');
  assert.equal(await readFile(path.join(root, plan.notes.file), 'utf8'), notesText);
  assert.equal(plan.notes.sha256, hash(notesText));
  assert.equal((await readDeliveryRequest(root, plan.requestId)).candidate.notesSha256, plan.notes.sha256);
});

test('missing or modified frozen notes prevent source push and release operations', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true });
  const remote = syntheticRelease();
  const git = syntheticGit();
  const options = { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke };
  await assert.rejects(() => publishDelivery(root, { ...plan, notes: undefined }, options), /frozen release notes/);
  const replacement = await freezeReleaseNotes(root, await writeNotes(root, notesText.replace('Restored', 'Replaced')));
  await assert.rejects(() => publishDelivery(root, { ...plan, notes: replacement }, options), /frozen delivery request/);
  const frozen = path.join(root, plan.notes.file);
  await writeFile(frozen, notesText.replace('Restored', 'Replaced'));
  await assert.rejects(() => publishDelivery(root, plan, options), /Frozen release notes changed/);
  assert.deepEqual(remote.calls, []);
  assert.deepEqual(git.pushes, []);
});

test('changing only release notes retains server and source readiness and requires matching asset readback', async t => {
  const { root } = await setupFixture(t);
  const request = await beginDeliveryRequest(root, { targets: ['apk', 'bridge', 'macos', 'server', 'source'] });
  const candidate = { source, sourceSha256, apkSha256: hash('apk'), bridgeSha256: hash('bridge'), macosSha256: hash('macos'), notesSha256: hash('first notes') };
  await bindDeliveryCandidate(root, candidate);
  const result = { passed: true, source, finishedAt: new Date().toISOString(), apkSha256: candidate.apkSha256, bridgeSha256: candidate.bridgeSha256,
    macosSha256: candidate.macosSha256, notesSha256: candidate.notesSha256 };
  for (const target of ['apk', 'bridge', 'macos', 'server']) await completeDeliveryTarget(root, request.id, target, result);
  const previous = await readDeliveryRequest(root, request.id);
  const revised = { ...candidate, notesSha256: hash('revised notes') };
  await bindDeliveryCandidate(root, revised, { requestId: request.id });
  let current = await readDeliveryRequest(root, request.id);
  assert.deepEqual(current.completions, { server: previous.completions.server });
  await completeDeliveryTarget(root, request.id, 'source', result);
  await bindDeliveryCandidate(root, candidate, { requestId: request.id });
  current = await readDeliveryRequest(root, request.id);
  assert.deepEqual(Object.keys(current.completions).sort(), ['server', 'source']);
  await assert.rejects(() => completeDeliveryTarget(root, request.id, 'apk', { ...result, notesSha256: revised.notesSha256 }), /description readback differs/);
  await assert.rejects(() => completeDeliveryTarget(root, request.id, 'bridge', { ...result, notesSha256: revised.notesSha256 }), /description readback differs/);
  await assert.rejects(() => completeDeliveryTarget(root, request.id, 'macos', { ...result, notesSha256: revised.notesSha256 }), /description readback differs/);
  await assert.rejects(() => completeDeliveryTarget(root, request.id, 'macos', { ...result, macosSha256: hash('other') }), /macOS target differs/);
  await completeDeliveryTarget(root, request.id, 'apk', result);
  await bindDeliveryCandidate(root, { ...candidate, sourceSha256: hash('changed source') }, { requestId: request.id });
  assert.deepEqual((await readDeliveryRequest(root, request.id)).completions, {});
});

test('draft release notes must match the frozen body before publishing', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true });
  const remote = syntheticRelease({ ignoresNotes: true });
  const git = syntheticGit();
  await assert.rejects(() => publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke }), /Remote release description differs/);
  assert.ok(remote.draft());
  assert.ok(!remote.calls.includes('download'));
  assert.deepEqual((await readDeliveryRequest(root, plan.requestId)).completions, {});
});

test('release description changed during draft asset readback prevents publication', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true });
  const remote = syntheticRelease({ changesBodyOnDownload: true });
  const git = syntheticGit();
  await assert.rejects(() => publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke }), /description changed during readback/);
  assert.ok(remote.draft());
  assert.ok(!remote.calls.includes('edit'));
  assert.deepEqual((await readDeliveryRequest(root, plan.requestId)).completions, {});
});

test('a draft retry repairs generic notes before publishing while a published description is preserved', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true });
  const remote = syntheticRelease({ corrupt: true });
  const git = syntheticGit();
  const options = { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke };
  await assert.rejects(() => publishDelivery(root, plan, options), /Downloaded release differs/);
  assert.ok(remote.draft());
  remote.replaceBody('Selected impact validation passed. Public preview.');
  remote.stopCorrupting();
  const retryGit = syntheticGit({ alreadyTagged: true });
  await publishDelivery(root, plan, { ...options, repositoryGit: retryGit.invoke });
  assert.equal(remote.body(), notesText);
  assert.equal(remote.draft(), false);

  remote.replaceBody('Owner-edited published notes');
  const publishedGit = syntheticGit({ alreadyTagged: true });
  const previousCalls = remote.calls.length;
  await assert.rejects(() => publishDelivery(root, plan, { ...options, repositoryGit: publishedGit.invoke }), /Published release description differs/);
  assert.equal(remote.body(), 'Owner-edited published notes');
  assert.deepEqual(remote.calls.slice(previousCalls), ['view', 'list', 'view']);
  assert.deepEqual(publishedGit.pushes, []);
});

test('source-only delivery does not require or generate release notes', async t => {
  const { root, directory } = await setupFixture(t);
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify({ schema: 1, repository, private: true }));
  await writeFile(path.join(directory, 'published-baseline.json'), JSON.stringify({ apkSha256: '0'.repeat(64), versionCode: 98 }));
  await beginDeliveryRequest(root, { targets: ['source'] });
  const git = syntheticGit();
  const validate = async () => null;
  const plan = await prepareDelivery(root, {}, { admit: async () => ({ sourceSha256, proofs: [] }), validate, repositoryGit: git.invoke });
  assert.equal(plan.notes, undefined);
  const remote = syntheticRelease();
  const result = await publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke });
  assert.equal(result.notesSha256, undefined);
  assert.deepEqual(remote.calls, ['view']);
  assert.deepEqual(git.pushes, [['push', 'origin', source + ':refs/heads/main']]);
});

test('Bridge-only publication completes the release target and retains the prior APK identity', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true, includeApk: false });
  const remote = syntheticRelease();
  const git = syntheticGit();
  const result = await publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke });
  assert.deepEqual([...remote.assets.keys()], [bridgeSetupName, bridgeSetupName + '.sha256', bridgeReleaseManifest]);
  assert.deepEqual(result.timing.pendingTargets, []);
  assert.equal(result.apkSha256, '0'.repeat(64));
  assert.equal(result.versionCode, 98);
  assert.ok(Number.isInteger(result.timing.deliveryCommandMs));
});

const catalogRepository = 'kostazol/codex-mobile';
const catalogPublicSource = 'b'.repeat(40);

test('a retained public Setup supplies its original private qualification files and rejects changed evidence', async t => {
  const tag = 'v0.11.99', targets = ['bridge'];
  const { root, directory, receiptPath, receipt } = await setupFixture(t, tag);
  const channel = { schema: 1, repository: catalogRepository, private: false };
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), stable(channel));
  await writeFile(receiptPath, stable({ ...receipt, updateChannel: channel,
    ownerPushConfigured: false, sourcePathsNormalized: true }));
  const admission = { source, producer: source, sourceSha256, proofs: [] };
  await writeFile(path.join(directory, 'admission.json'), stable(admission));
  const bridgeActivation = '.local/activation.json', bridgeAcceptance = '.local/qualification.json';
  await writeFile(path.join(root, bridgeActivation), '{"activation":true}');
  await writeFile(path.join(root, bridgeAcceptance), '{"acceptance":true}');
  const repositoryGit = syntheticGit({ publicationRepository: catalogRepository, releaseTag: tag }).invoke;
  const verify = (_, options) => {
    assert.equal(options.activationFile, bridgeActivation);
    assert.equal(options.acceptanceFile, bridgeAcceptance);
    return { publicSource: catalogPublicSource };
  };
  const settings = { repositoryGit, qualify: verify, prepareCompatibility: verify, validate: async () => null, admit: async () => admission };
  await retainDelivery(root, { tag, targets, bridgeSetup: receiptPath, bridgeActivation, bridgeAcceptance }, settings);
  await beginDeliveryRequest(root, { targets });
  const args = { tag, notesFile: await writeNotes(root) };
  const plan = await prepareDelivery(root, args, settings);
  assert.equal(plan.publicSource, catalogPublicSource);
  assert.ok(!JSON.stringify(plan).includes(bridgeAcceptance));
  await writeFile(path.join(root, bridgeAcceptance), '{}');
  await assert.rejects(prepareDelivery(root, args, settings), /qualification evidence changed/);
});

test('public Bridge publication requires a prepared compatibility companion and keeps the release private until catalog readback', async t => {
  const releaseTag = 'v0.11.99';
  const { root, directory, receiptPath, receipt } = await setupFixture(t, releaseTag);
  const channel = { schema: 1, repository: catalogRepository, private: false };
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify(channel));
  await writeFile(receiptPath, JSON.stringify({ ...receipt, updateChannel: channel,
    ownerPushConfigured: false, sourcePathsNormalized: true }));
  await writeFile(path.join(directory, 'published-baseline.json'), JSON.stringify({ apkSha256: '0'.repeat(64), versionCode: 98 }));
  const request = await beginDeliveryRequest(root, { targets: ['bridge'] });
  const notesFile = await writeNotes(root);
  const admission = { sourceSha256, proofs: [{ stage: 'synthetic' }] };
  const reportSource = 'd'.repeat(40);
  const reportPath = 'docs/reference/bridge-compatibility-v0.11.99.md';
  const companion = {
    publicSource: catalogPublicSource, reportSource, catalogSha256: hash('catalog'), reportSha256: hash('report'),
    reportPath, rows: [{
      platform: 'win-x64', mode: 'shared', bridgeVersion: '0.11.99', desktopVersion: '26.1218.6710.0',
      appServerVersion: '0.180.0', appServerSha256: '1'.repeat(64), status: 'verified', verifiedOn: '2026-12-28',
      evidence: 'https://github.com/' + catalogRepository + '/blob/' + reportSource + '/' + reportPath
    }]
  };
  const git = syntheticGit({ publicationRepository: catalogRepository, publicSource: catalogPublicSource, releaseTag });
  let catalogReadback = false;
  const remote = syntheticRelease({ visibility: 'PUBLIC', nameWithOwner: catalogRepository, releaseTag,
    onPublish: () => assert.ok(catalogReadback, 'The release became visible before catalog readback') });
  const securityReport = { passed: true };
  const validation = [];
  const validate = async (targetRoot, raw, options) => {
    assert.equal(targetRoot, root);
    assert.deepEqual(raw, admission);
    validation.push(options?.securityReport ?? null);
    return null;
  };
  const prepareCompatibility = async (targetRoot, options) => {
    assert.equal(targetRoot, root);
    assert.equal(options.source, source);
    assert.equal(options.sourceSha256, sourceSha256);
    assert.equal(options.tag, releaseTag);
    assert.equal(options.repository, catalogRepository);
    assert.equal(options.bridge.sha256, receipt.sha256);
    return companion;
  };
  const plan = await prepareDelivery(root, { tag: releaseTag, bridgeSetup: receiptPath, notesFile }, {
    admit: async () => admission, validate, repositoryGit: git.invoke, prepareCompatibility
  });
  assert.equal(plan.source, source);
  assert.equal(plan.publicSource, catalogPublicSource);
  assert.deepEqual(plan.bridgeCompatibility, companion);
  assert.equal(git.head(), source, 'Preparing the release should preserve the artifact source checkout');
  const prepared = (await readDeliveryRequest(root, request.id)).candidate;
  assert.equal(prepared.source, source);
  assert.equal(prepared.publicSource, catalogPublicSource);
  assert.equal(prepared.compatibilitySha256, hash(stable(companion)));

  let securityRefreshes = 0, securityReady = false, indexReadback = false;
  const updateIndex = syntheticUpdatePublication(remote);
  const options = {
    ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke,
    verifyCompatibility: async (targetRoot, actualPlan) => {
      assert.equal(targetRoot, root);
      assert.equal(actualPlan.source, source);
    },
    refreshCompatibilitySecurity: async () => {
      assert.equal(git.head(), catalogPublicSource, 'Security should verify the actual catalog companion');
      securityRefreshes++;
      if (!securityReady) throw Error('Synthetic catalog security check failed');
      return securityReport;
    },
    readbackCompatibility: async (targetRoot, actualPlan) => {
      assert.equal(targetRoot, root);
      assert.deepEqual(actualPlan.bridgeCompatibility, companion);
      assert.equal(git.main(), catalogPublicSource, 'The companion should already be present on main');
      if (!catalogReadback) throw Error('Synthetic public catalog unavailable');
    },
    updateBridgeIndex: async (...args) => {
      const readback = await updateIndex(...args);
      if (!indexReadback) throw Error('Synthetic update index unavailable');
      return readback;
    }
  };
  await assert.rejects(() => publishDelivery(root, { ...plan, bridgeCompatibility: undefined }, options), /compatibility|catalog/i);
  assert.deepEqual(git.pushes, []);
  await assert.rejects(() => publishDelivery(root, {
    ...plan, bridgeCompatibility: { ...companion, catalogSha256: hash('tampered catalog') }
  }, options), /compatibility|catalog/i);
  assert.deepEqual(git.pushes, []);
  await assert.rejects(() => publishDelivery(root, plan, options), /catalog security check failed/);
  assert.deepEqual(git.pushes, [], 'Failed catalog security must prevent source and release publication');
  assert.ok(!remote.calls.includes('create'));
  securityReady = true;
  await assert.rejects(() => publishDelivery(root, plan, options), /public catalog unavailable/);
  assert.ok(remote.draft());
  assert.equal((await readDeliveryRequest(root, request.id)).completions.bridge, undefined);
  assert.equal(git.head(), catalogPublicSource);
  assert.ok(git.pushes.some(args => args.includes(catalogPublicSource + ':refs/heads/main') &&
    args.includes('refs/tags/' + releaseTag)));
  assert.ok(git.calls.some(args => args[0] === 'tag' && args[1] === '-a' && args[2] === releaseTag && args[3] === source));

  catalogReadback = true;
  await assert.rejects(() => publishDelivery(root, plan, options), /update index unavailable/);
  assert.equal(remote.draft(), false);
  assert.equal((await readDeliveryRequest(root, request.id)).completions.bridge, undefined,
    'A published release still needs a visible static channel');
  indexReadback = true;
  const completed = await publishDelivery(root, plan, options);
  assert.equal(completed.source, source, 'The release artifact source must stay bound to the tag');
  assert.equal(completed.publicSource, catalogPublicSource, 'The published main commit should include the catalog');
  const baseline = JSON.parse(await readFile(path.join(directory, 'published-baseline.json'), 'utf8'));
  assert.equal(baseline.source, catalogPublicSource, 'The next release starts from the published catalog companion');
  assert.equal(git.main(), catalogPublicSource);
  assert.equal(remote.draft(), false);
  assert.equal(git.calls.filter(args => args[0] === 'merge').length, 1, 'A draft retry must reuse the prepared companion');
  assert.equal(git.calls.filter(args => args[0] === 'tag' && args[1] === '-a').length, 1);
  assert.ok(securityRefreshes >= 1);
  assert.ok(validation.includes(securityReport), 'The admitted release must use a current security report for the catalog commit');
  assert.equal(remote.calls.filter(call => call === 'create').length, 1);
  assert.equal(remote.calls.filter(call => call === 'edit').length, 1);
  assert.equal(completed.bridgeUpdateIndex.tag, releaseTag);
  assert.equal(completed.bridgeUpdateIndex.sha256, hash(remote.assets.get(bridgeReleaseManifest)));
  assert.deepEqual(completed.timing.pendingTargets, []);
  assert.equal((await readDeliveryRequest(root, request.id)).completions.bridge.bridgeSha256, plan.bridge.sha256);
});

test('a Bridge request retains an admitted APK as validation evidence without publishing it', async t => {
  for (const targets of [['bridge'], ['bridge', 'server']]) {
    await t.test(targets.join(', '), async t => {
      const { root, directory, receiptPath } = await setupFixture(t);
      const apk = Buffer.from('APK used only for validation');
      const distribution = { versionName: '0.11.99', versionCode: 98, sha256: hash(apk), ownerPushConfigured: false };
      const apkPath = path.join(root, distributionPaths.apk);
      await mkdir(path.dirname(apkPath), { recursive: true });
      await writeFile(apkPath, apk);
      await mkdir(path.join(root, 'config'));
      await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify({ schema: 1, repository, private: true }));
      await writeFile(path.join(directory, 'published-baseline.json'), JSON.stringify({ apkSha256: '0'.repeat(64), versionCode: 98 }));
      const admission = { sourceSha256, distribution, proofs: [{ stage: 'apk-build' }] };
      const validated = [];
      const validate = async (_, accepted) => {
        validated.push(accepted);
        assert.deepEqual(await readFile(apkPath), apk);
        return accepted.distribution;
      };
      const request = await beginDeliveryRequest(root, { targets });
      const git = syntheticGit();
      const plan = await prepareDelivery(root, { tag, bridgeSetup: receiptPath, notesFile: await writeNotes(root) }, {
        admit: async () => admission, validate, repositoryGit: git.invoke
      });
      assert.equal(plan.requestId, request.id);
      assert.equal(plan.distribution, null);
      assert.equal(plan.asset, null);
      assert.deepEqual(JSON.parse(await readFile(path.join(root, plan.admission.file), 'utf8')), admission);
      assert.equal((await readDeliveryRequest(root, request.id)).candidate.apkSha256, null);
      await assert.rejects(() => lstat(path.join(directory, 'delivery', distribution.sha256)), { code: 'ENOENT' });

      const remote = syntheticRelease();
      const options = { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke };
      await assert.rejects(() => publishDelivery(root, { ...plan, distribution }, options), /differs from the requested publication/);
      assert.deepEqual(remote.calls, []);
      const result = await publishDelivery(root, plan, options);
      assert.deepEqual(validated, [admission, admission, admission]);
      assert.deepEqual([...remote.assets.keys()], [bridgeSetupName, bridgeSetupName + '.sha256', bridgeReleaseManifest]);
      assert.deepEqual(result.timing.pendingTargets, targets.filter(target => target !== 'bridge'));
      assert.equal(result.apkSha256, '0'.repeat(64));
      assert.equal(result.versionCode, 98);
    });
  }
});

test('public publication requires the exact configured GitHub identity and visibility', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true, privateChannel: false });
  const git = syntheticGit();
  for (const mismatch of [{ visibility: 'PRIVATE' }, { visibility: 'INTERNAL' }, { visibility: 'PUBLIC', nameWithOwner: 'other/preview' }]) {
    const remote = syntheticRelease(mismatch);
    await assert.rejects(() => publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke }), /identity or visibility differs/);
    assert.deepEqual(remote.calls, ['view']);
  }
  assert.deepEqual(git.pushes, []);
  const remote = syntheticRelease({ visibility: 'PUBLIC' });
  const published = await publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke,
    updateBridgeIndex: syntheticUpdatePublication(remote) });
  assert.equal(published.state, 'published');
  assert.equal(remote.assets.size, 5);
});

test('public APK and Setup reject bundled owner Push or missing path evidence', async t => {
  const { root, plan, validate } = await publicationFixture(t, { bridgeRequested: true, privateChannel: false, ownerPushConfigured: true });
  const remote = syntheticRelease({ visibility: 'PUBLIC' });
  const git = syntheticGit();
  await assert.rejects(() => publishDelivery(root, plan, { ownerAuthorized: true, validate, remote: remote.invoke, repositoryGit: git.invoke }), /neutral bundled Push/);
  assert.equal(remote.calls.length, 0);
  const directory = await safeImpactDirectory(root);
  for (const bridge of [{ ...plan.bridge, ownerPushConfigured: true }, { ...plan.bridge, sourcePathsNormalized: undefined }]) {
    await assert.rejects(() => verifyFrozenBridgeSetup(root, directory, bridge, plan), /neutral Push configuration and normalized source paths/);
  }
  assert.deepEqual(git.pushes, []);
});

test('delivery overlay is explicit and the neutral source does not select a repository', async t => {
  const { root } = await setupFixture(t);
  await mkdir(path.join(root, 'config'));
  await writeFile(path.join(root, 'config/delivery.json'), JSON.stringify({ schema: 1, repository: '', private: true }));
  const overlay = path.join(root, '.local', 'delivery-owner.json');
  await writeFile(overlay, JSON.stringify({ schema: 1, repository, private: false }));
  assert.equal((await readDeliveryConfig(root, { environment: {} })).repository, '');
  await assert.rejects(() => readDeliveryConfig(root, { requireRepository: true, environment: {} }), /explicit delivery repository/);
  await assert.rejects(() => readDeliveryConfig(root, { environment: { CODEX_MOBILE_DELIVERY_CONFIG: 'relative.json' } }), /absolute/);
  assert.deepEqual(await readDeliveryConfig(root, { requireRepository: true, environment: { CODEX_MOBILE_DELIVERY_CONFIG: overlay } }),
    { schema: 1, repository, private: false });
});
