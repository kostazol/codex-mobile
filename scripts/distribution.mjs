import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { createReadStream } from 'node:fs';
import { lstat } from 'node:fs/promises';
import path from 'node:path';
import { environment, root, win } from './bootstrap.mjs';

export const distributionPackage = 'dev.codex.mobile.debug';
export const distributionPaths = Object.freeze({
  apk: 'apps/android/app/build/outputs/apk/preview/app-preview.apk',
  testApk: 'apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk',
  unitResults: 'apps/android/app/build/test-results/testPreviewUnitTest',
});

export function parseDistributionMetadata(badging, manifest, signature) {
  const header = badging.split(/\r?\n/).find(line => line.startsWith('package: '));
  const fields = Object.fromEntries([...(header || '').matchAll(/([A-Za-z]+)='([^']*)'/g)].map(match => [match[1], match[2]]));
  if (!fields.name || !/^\d{1,10}$/.test(fields.versionCode || '') || !fields.versionName || fields.split) throw Error('Expected a versioned standalone APK.');
  const lines = manifest.split(/\r?\n/), start = lines.findIndex(line => /^\s*E: application(?:\s|$)/.test(line));
  if (start < 0) throw Error('APK application manifest is missing.');
  const attributesAt = index => {
    const attributes = [];
    for (const line of lines.slice(index + 1)) { if (/^\s*E: /.test(line)) break; attributes.push(line); }
    return attributes;
  };
  const flag = (name, fallback, attributes = attributesAt(start)) => {
    const line = attributes.find(value => value.includes(`:${name}(`));
    if (!line) return fallback;
    const value = /=(true|false)(?:\s|$)/.exec(line)?.[1];
    if (!value) throw Error(`Invalid APK ${name} flag.`);
    return value === 'true';
  };
  const profileable = lines.flatMap((line, index) => /^\s*E: profileable(?:\s|$)/.test(line) ? [index] : []);
  if (profileable.length > 1) throw Error('Ambiguous APK shell profiling declaration.');
  const signers = [...signature.matchAll(/^Signer #\d+ certificate SHA-256 digest:\s*([a-f0-9]{64})\s*$/gmi)].map(match => match[1].toLowerCase());
  if (signers.length !== 1) throw Error('Expected one verified distribution signing identity.');
  const pushConfiguration = lines.flatMap((line, index) => {
    if (!/^\s*E: meta-data(?:\s|$)/.test(line)) return [];
    const attributes = attributesAt(index);
    if (!attributes.some(attribute => /:name\([^)]*\)="dev\.codex\.mobile\.PUSH_CONFIGURATION"/.test(attribute))) return [];
    const mode = attributes.map(attribute => /:value\([^)]*\)="(configured|neutral)"/.exec(attribute)?.[1]).find(Boolean);
    if (!mode) throw Error('Invalid APK Push configuration metadata.');
    return [mode];
  });
  if (pushConfiguration.length > 1) throw Error('Ambiguous APK Push configuration metadata.');
  return { packageName: fields.name, versionCode: Number(fields.versionCode), versionName: fields.versionName,
    signerSha256: signers[0], debuggable: flag('debuggable', false), testOnly: flag('testOnly', false),
    allowBackup: flag('allowBackup', true), cleartextByDefault: flag('usesCleartextTraffic', true),
    profileableByShell: profileable.length ? flag('shell', false, attributesAt(profileable[0])) : false,
    ...(pushConfiguration.length ? { ownerPushConfigured: pushConfiguration[0] === 'configured' } : {}) };
}

export function requireDistribution(metadata, baseline, { allowShellProfiling = false } = {}) {
  if (metadata.packageName !== distributionPackage) throw Error('Distribution application ID would break the installed app identity.');
  if (metadata.debuggable || metadata.testOnly || metadata.allowBackup || metadata.cleartextByDefault) throw Error('Distribution must disable debugging, testOnly, backup and global cleartext traffic.');
  if (metadata.profileableByShell && !allowShellProfiling) throw Error('Distribution must disable shell profiling.');
  if (baseline && (baseline.packageName !== metadata.packageName || baseline.signerSha256 !== metadata.signerSha256 || metadata.versionCode < baseline.versionCode)) throw Error('Distribution cannot upgrade the selected baseline identity/signature/version.');
}

export async function inspectDistributionApk(file, { baseline, env, allowShellProfiling = false } = {}) {
  env ??= await environment();
  const buildTools = path.join(env.ANDROID_HOME, 'build-tools', '36.0.0');
  const execute = (binary, args) => {
    const result = spawnSync(binary, args, { cwd: root, env, encoding: 'utf8', windowsHide: true, shell: false, timeout: 120000, maxBuffer: 2 * 1024 * 1024 });
    if (result.status !== 0 || result.error) throw Error(`APK inspection failed: ${(result.error?.message || result.stderr || result.stdout).slice(0, 300)}`);
    return result.stdout;
  };
  async function inspect(input) {
    const apk = path.resolve(input), before = await lstat(apk);
    if (!before.isFile() || before.isSymbolicLink() || !before.size || !apk.endsWith('.apk')) throw Error('Expected a nonempty regular APK file.');
    const aapt = path.join(buildTools, win ? 'aapt2.exe' : 'aapt2');
    const signed = execute(path.join(env.JAVA_HOME, 'bin', win ? 'java.exe' : 'java'), ['-jar', path.join(buildTools, 'lib', 'apksigner.jar'), 'verify', '--print-certs', apk]);
    const metadata = parseDistributionMetadata(execute(aapt, ['dump', 'badging', apk]), execute(aapt, ['dump', 'xmltree', apk, '--file', 'AndroidManifest.xml']), signed);
    const hash = createHash('sha256'); for await (const bytes of createReadStream(apk)) hash.update(bytes);
    const after = await lstat(apk);
    if (['size', 'mtimeMs', 'ctimeMs', 'dev', 'ino'].some(key => before[key] !== after[key])) throw Error('APK changed during inspection.');
    return { ...metadata, sha256: hash.digest('hex') };
  }
  const candidate = await inspect(file), previous = baseline ? await inspect(baseline) : undefined;
  requireDistribution(candidate, previous, { allowShellProfiling });
  return { ...candidate, ...(previous ? { baseline: previous } : {}) };
}
