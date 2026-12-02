import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtemp, mkdir, writeFile, readFile, rm, access } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { inspectAndroidReference, parseReferenceArguments, runAndroidReference } from '../scripts/android-reference.mjs';

const signer = 'b24f4bfbb3cf293f938703b9d87027c1102cc36dc4fa206910e08927db40473c';
const otherSigner = 'a'.repeat(64);
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
function badging(splitId = null, overrides = {}) {
  const { packageName = 'com.openai.chatgpt', versionCode = '2629319', versionName = splitId ? undefined : '1.2026.293' } = overrides;
  return `package: name='${packageName}' versionCode='${versionCode}'${versionName === undefined ? '' : ` versionName='${versionName}'`}${splitId ? ` split='${splitId}'` : ''}\n` +
    (splitId === 'config.arm64_v8a' ? "native-code: 'arm64-v8a'\n" : '') +
    (splitId === 'config.en' ? "locales: '--_--' 'en'\n" : '') +
    (splitId === 'config.mdpi' ? "densities: '160'\n" : '');
}
async function fixture(work) {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-reference-test-'));
  const packageDir = path.join(directory, 'packages'); await mkdir(packageDir);
  const contents = new Map([['base.apk', 'synthetic base'], ['arm.apk', 'synthetic arm'], ['en.apk', 'synthetic locale'], ['mdpi.apk', 'synthetic density']]);
  const metadata = new Map([['base.apk', badging()], ['arm.apk', badging('config.arm64_v8a')], ['en.apk', badging('config.en')], ['mdpi.apk', badging('config.mdpi')]]);
  for (const [file, bytes] of contents) await writeFile(path.join(packageDir, file), bytes);
  const baseline = { schema: 1, packageName: 'com.openai.chatgpt', acceptedSignerSha256: [signer.toUpperCase()], versionCode: '2629319', versionName: '1.2026.293', packages: [...contents].map(([file, bytes]) => ({ file, sha256: sha(bytes) })) };
  const calls = [];
  const tools = {
    async verifySignature(file) { calls.push(['verify', path.basename(file)]); return `Signer #1 certificate SHA-256 digest: ${signer}\n`; },
    async dumpBadging(file) { calls.push(['badging', path.basename(file)]); return metadata.get(path.basename(file)); },
  };
  try { await work({ directory, packageDir, baseline, contents, metadata, tools, calls }); }
  finally { assert.ok(directory.startsWith(path.join(os.tmpdir(), 'codex-reference-test-'))); await rm(directory, { recursive: true, force: true }); }
}
const inspect = f => inspectAndroidReference({ packageDir: f.packageDir, baseline: f.baseline }, f.tools);

test('verified inventory checks every split, captures configuration, and never implies runtime or UI parity', () => fixture(async f => {
  const report = await inspect(f);
  assert.equal(report.verified, true); assert.equal(report.comparison, 'unchanged');
  assert.equal(report.packageName, 'com.openai.chatgpt'); assert.equal(report.versionCode, '2629319'); assert.equal(report.versionName, '1.2026.293');
  assert.equal(report.runtimeObserved, false); assert.equal(report.uiEquivalence, 'unverified');
  assert.equal(f.calls.length, 8);
  assert.deepEqual(report.packages.map(entry => entry.file), ['arm.apk', 'base.apk', 'en.apk', 'mdpi.apk']);
  assert.equal(report.packages.find(entry => entry.file === 'base.apk').splitId, null);
  assert.deepEqual(report.packages.find(entry => entry.file === 'arm.apk').abis, ['arm64-v8a']);
  assert.deepEqual(report.packages.find(entry => entry.file === 'en.apk').locales, ['--_--', 'en']);
  assert.deepEqual(report.packages.find(entry => entry.file === 'mdpi.apk').densities, ['160']);
  assert.match(report.inventorySha256, /^[a-f0-9]{64}$/);
  const again = await inspectAndroidReference({ packageDir: f.packageDir, baseline: { ...f.baseline, packages: [...f.baseline.packages].reverse() } }, f.tools);
  assert.equal(again.inventorySha256, report.inventorySha256);
}));

test('changed signed bytes are a changed candidate, never an accepted UI baseline', () => fixture(async f => {
  await writeFile(path.join(f.packageDir, 'en.apk'), 'different signed candidate bytes');
  const report = await inspect(f);
  assert.equal(report.comparison, 'changed'); assert.deepEqual(report.modified, ['en.apk']);
  assert.equal(report.packages.find(entry => entry.file === 'en.apk').sha256, sha('different signed candidate bytes'));
  assert.equal(report.runtimeObserved, false); assert.equal(report.uiEquivalence, 'unverified');
  assert.equal(f.baseline.packages.find(entry => entry.file === 'en.apk').sha256, sha('synthetic locale'));
}));

test('added and removed split files are explicit inventory differences', () => fixture(async f => {
  await rm(path.join(f.packageDir, 'en.apk')); await writeFile(path.join(f.packageDir, 'fr.apk'), 'synthetic french');
  f.metadata.set('fr.apk', badging('config.fr'));
  const report = await inspect(f);
  assert.equal(report.comparison, 'changed'); assert.deepEqual(report.added, ['fr.apk']); assert.deepEqual(report.removed, ['en.apk']);
}));

test('a wrong signer on any split rejects the entire inspection', () => fixture(async f => {
  f.tools.verifySignature = async file => `Signer #1 certificate SHA-256 digest: ${path.basename(file) === 'mdpi.apk' ? otherSigner : signer}\n`;
  await assert.rejects(inspect(f), /signer|publisher/i);
}));

test('split signer sets must agree even when both publishers are trusted by a reviewed baseline', () => fixture(async f => {
  f.baseline.acceptedSignerSha256.push(otherSigner);
  f.tools.verifySignature = async file => `Signer #1 certificate SHA-256 digest: ${path.basename(file) === 'en.apk' ? otherSigner : signer}\n`;
  await assert.rejects(inspect(f), /signer|publisher/i);
}));

test('unverified APK or missing certificate output cannot produce a verified inventory', () => fixture(async f => {
  f.tools.verifySignature = async () => { throw new Error('APK signature verification failed'); };
  await assert.rejects(inspect(f), /signature/i);
  f.tools.verifySignature = async () => `Source Stamp Signer certificate SHA-256 digest: ${signer}\n`;
  await assert.rejects(inspect(f), /signer|certificate/i);
}));

test('wrong package identity or split version is rejected while omitted split versionName is supported', () => fixture(async f => {
  for (const override of [{packageName:'com.example.other'}, {versionCode:'2629320'}, {versionName:'different'}]) {
    f.metadata.set('en.apk', badging('config.en', override));
    await assert.rejects(inspect(f), /package|version/i);
  }
  f.metadata.set('en.apk', badging('config.en'));
  assert.equal((await inspect(f)).verified, true);
}));

test('exactly one base and unique nonempty split IDs are required', () => fixture(async f => {
  f.metadata.set('base.apk', badging('config.base')); await assert.rejects(inspect(f), /base/i);
  f.metadata.set('base.apk', badging()); f.metadata.set('en.apk', badging()); await assert.rejects(inspect(f), /base/i);
  f.metadata.set('en.apk', badging('config.arm64_v8a')); await assert.rejects(inspect(f), /duplicate.*split|split.*duplicate/i);
}));

test('malformed baseline trust or path-bearing file keys fail before any verifier is called', () => fixture(async f => {
  for (const baseline of [
    {...f.baseline, schema:2}, {...f.baseline, packageName:'com.example.other'}, {...f.baseline, acceptedSignerSha256:[]},
    {...f.baseline, acceptedSignerSha256:['not-a-fingerprint']}, {...f.baseline, packages:[{file:'../base.apk',sha256:sha('x')}]},
    {...f.baseline, packages:[{file:'base.apk',sha256:'bad'}]}, {...f.baseline, packages:[f.baseline.packages[0],f.baseline.packages[0]]},
  ]) await assert.rejects(inspectAndroidReference({packageDir:f.packageDir,baseline}, f.tools), /baseline|fingerprint|package/i);
  assert.equal(f.calls.length, 0);
}));

test('an APK replaced while verification runs fails instead of publishing mixed evidence', () => fixture(async f => {
  const verify = f.tools.verifySignature;
  f.tools.verifySignature = async file => { const result = await verify(file); await writeFile(file, 'changed during verification, longer than before'); return result; };
  await assert.rejects(inspect(f), /changed|modified/i);
}));

test('CLI rejects unknown, duplicate, missing and nonlocal path arguments', () => {
  const valid = ['--package-dir','packages','--baseline','baseline.json','--output','.local/reference.json'];
  assert.deepEqual(parseReferenceArguments(valid), {packageDir:'packages',baseline:'baseline.json',output:'.local/reference.json'});
  for (const args of [[], [...valid,'--install'], [...valid,'--output','other.json'], ['--package-dir'], ['--package-dir','https://example.test/apks','--baseline','b.json','--output','o.json'], ['--package-dir','\\\\server\\share','--baseline','b.json','--output','o.json']]) {
    assert.throws(() => parseReferenceArguments(args), /argument|option|path|required|local/i);
  }
});

test('CLI writes only its output and never changes input APKs or the trust baseline', () => fixture(async f => {
  const baselineFile = path.join(f.directory, 'baseline.json'), output = path.join(f.directory, 'output', 'report.json');
  const bytes = JSON.stringify(f.baseline); await writeFile(baselineFile, bytes);
  const args = ['--package-dir',f.packageDir,'--baseline',baselineFile,'--output',output];
  const report = await runAndroidReference(args, {tools:f.tools});
  assert.deepEqual(JSON.parse(await readFile(output,'utf8')), report);
  assert.ok(Number.isFinite(Date.parse(report.inspectedAt)));
  const previousCalls = f.calls.length;
  await assert.rejects(runAndroidReference(args,{tools:f.tools}), /output.*exist/i);
  assert.equal(f.calls.length, previousCalls, 'An old report must be rejected before inspecting another candidate');
  assert.equal(await readFile(baselineFile,'utf8'), bytes);
  for(const [file, content] of f.contents) assert.equal(await readFile(path.join(f.packageDir,file),'utf8'),content);
  await assert.rejects(runAndroidReference([...args.slice(0,4),'--output',baselineFile],{tools:f.tools}), /output|baseline/i);
  await assert.rejects(runAndroidReference([...args.slice(0,4),'--output',path.join(f.packageDir,'report.json')],{tools:f.tools}), /output|input|package/i);
  f.tools.verifySignature = async () => { throw new Error('APK signature verification failed'); };
  const failed = path.join(f.directory,'failed.json');
  await assert.rejects(runAndroidReference([...args.slice(0,4),'--output',failed],{tools:f.tools}), /signature/i);
  await assert.rejects(access(failed));
}));
