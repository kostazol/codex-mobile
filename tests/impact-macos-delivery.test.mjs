import assert from 'node:assert/strict';
import { link, mkdir, mkdtemp, readFile, realpath, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import {
  defaultMacReleaseTag, freezeMacServer, macServerBuildReceipt, macServerName, verifyFrozenMacServer, writeMacServerReceipt
} from '../scripts/delivery-macos.mjs';
import { safeImpactDirectory } from '../scripts/impact-proof.mjs';
import { hash } from '../scripts/impact-util.mjs';

const plan = {
  tag: 'v0.11.135', source: 'a'.repeat(40), sourceSha256: 'b'.repeat(64), repository: 'owner/mobile', private: false
};

async function fixture(t, version = plan.tag.slice(1)) {
  const root = await realpath(await mkdtemp(path.join(tmpdir(), 'codex-macos-delivery-')));
  t.after(() => rm(root, { recursive: true, force: true }));
  const directory = await safeImpactDirectory(root);
  const name = macServerName(version);
  const build = path.join(root, 'artifacts', name);
  await mkdir(build, { recursive: true });
  const installer = Buffer.from('synthetic Apple installer');
  const archive = Buffer.from('synthetic portable archive');
  await writeFile(path.join(build, name + '.pkg'), installer);
  await writeFile(path.join(build, name + '.tar.gz'), archive);
  await writeMacServerReceipt(build, {
    version, runtime: 'osx-arm64', source: plan.source, sourceInputs: plan.sourceSha256, sourceClean: true
  }, hash(installer), hash(archive));
  const receiptPath = path.join(build, macServerBuildReceipt);
  const receipt = JSON.parse(await readFile(receiptPath, 'utf8'));
  return { root, directory, build, name, receiptPath, receipt,
    freeze: (candidate = plan) => freezeMacServer(root, directory, receiptPath, candidate),
    verify: (macos, candidate = plan) => verifyFrozenMacServer(root, directory, macos, candidate) };
}

test('macOS freezes the installer and portable archive with canonical checksums and a local-only receipt', async t => {
  const { root, build, name, receiptPath, freeze, verify } = await fixture(t);
  assert.equal(await defaultMacReleaseTag(root, path.relative(root, receiptPath)), plan.tag);
  const frozen = await freeze();
  assert.deepEqual(await freeze(), frozen);
  assert.deepEqual(frozen.assets.map(asset => asset.name), ['.pkg', '.pkg.sha256', '.tar.gz', '.tar.gz.sha256'].map(suffix => name + suffix));
  for (const asset of frozen.assets) {
    const bytes = await readFile(path.join(root, asset.file));
    assert.deepEqual(bytes, await readFile(path.join(build, asset.name)));
    assert.equal(hash(bytes), asset.sha256);
    assert.equal(bytes.length, asset.sizeBytes);
    if (!asset.name.endsWith('.sha256')) assert.equal(await readFile(path.join(build, asset.name + '.sha256'), 'utf8'),
      asset.sha256 + '  ' + asset.name + '\n');
  }
  await writeFile(path.join(build, name + '.pkg'), 'replaced original');
  assert.deepEqual(await verify(frozen), frozen.assets);
});

test('macOS preparation requires a stable version, clean admitted inputs and a local receipt for the right runtime', async t => {
  const { root, directory, receiptPath, receipt, freeze } = await fixture(t);
  const invalidPath = path.join(root, macServerBuildReceipt);
  await writeFile(invalidPath, JSON.stringify(receipt));
  await assert.rejects(() => freezeMacServer(root, directory, invalidPath, plan), /from this checkout/);
  await assert.rejects(() => freeze({ ...plan, tag: 'v0.11.136' }), /version differs/);
  await assert.rejects(() => freeze({ ...plan, tag: plan.tag + '-preview.1' }), /release identity/);
  for (const change of [{ sourceClean: false }, { source: 'd'.repeat(40) }, { sourceInputs: 'c'.repeat(64) }]) {
    await writeFile(receiptPath, JSON.stringify({ ...receipt, ...change }));
    await assert.rejects(() => freeze(), /admitted clean source/);
  }
  for (const change of [{ runtime: 'osx-x64' }, { version: '0.11.136' }, { kind: 'other' }]) {
    await writeFile(receiptPath, JSON.stringify({ ...receipt, ...change }));
    await assert.rejects(() => freeze(), /build identity/);
  }
});

test('the macOS preview packager can still write its sidecars without qualifying as a stable release', async t => {
  const { root, receiptPath, receipt, freeze } = await fixture(t, '0.11.121-macos-preview.2');
  assert.equal(receipt.assets.length, 4);
  await assert.rejects(() => defaultMacReleaseTag(root, receiptPath), /stable macOS/);
  await assert.rejects(() => freeze(), /stable macOS/);
});

test('macOS rejects changed package bytes, linked files and receipts accepting noncanonical checksums', async t => {
  const { root, build, receiptPath, receipt, freeze } = await fixture(t);
  for (const asset of receipt.assets) {
    const file = path.join(build, asset.name);
    const bytes = await readFile(file);
    const changed = Buffer.alloc(bytes.length);
    await writeFile(file, changed);
    await assert.rejects(() => freeze(), /asset changed/);
    if (asset.name.endsWith('.sha256')) {
      const forged = structuredClone(receipt);
      forged.assets.find(row => row.name === asset.name).sha256 = hash(changed);
      await writeFile(receiptPath, JSON.stringify(forged));
      await assert.rejects(() => freeze(), /checksum record/);
      await writeFile(receiptPath, JSON.stringify(receipt));
    }
    await writeFile(file, bytes);
  }
  await link(path.join(build, receipt.assets[0].name), path.join(root, 'linked.pkg'));
  await assert.rejects(() => freeze(), /linked/);
});

test('the macOS manifest binds the source, channel, four canonical paths and their frozen bytes', async t => {
  const { root, freeze, verify } = await fixture(t);
  const frozen = await freeze();
  for (const change of [{ private: true }, { repository: 'owner/other' }, { source: 'f'.repeat(40) }, { sourceSha256: 'e'.repeat(64) }])
    await assert.rejects(() => verify(frozen, { ...plan, ...change }), /release identity changed/);
  await assert.rejects(() => verify({ ...frozen, assets: frozen.assets.slice(0, 3) }), /asset count/);
  await assert.rejects(() => verify({ ...frozen, sha256: '0'.repeat(64) }), /release identity changed/);
  const redirected = structuredClone(frozen);
  redirected.assets[0].file = '../wrong.pkg';
  await assert.rejects(() => verify(redirected), /asset path/);
  for (const asset of frozen.assets) {
    const file = path.join(root, asset.file);
    const bytes = await readFile(file);
    await writeFile(file, Buffer.alloc(bytes.length));
    await assert.rejects(() => verify(frozen), /asset changed/);
    await assert.rejects(() => freeze(), /asset changed/);
    await writeFile(file, bytes);
  }
});
