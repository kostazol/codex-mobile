import test from 'node:test';
import assert from 'node:assert/strict';
import { inspectSecurityReceipt, inspectCatalogSecurityParent, securityValidUntil, buildWithSecurity } from '../scripts/security-delivery.mjs';
import { readFile, writeFile, mkdir, copyFile, access } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { root } from '../scripts/bootstrap.mjs';
import { privateSecurityDirectory, removeSecuritySnapshot, gitHistoryIdentity, gitInputFiles, securityInputDigest, catalogSecurityParent } from '../scripts/security-scans.mjs';

const now = Date.parse('2026-11-02T10:00:00Z');
const current = { sourceInputsSha256: 'a'.repeat(64), featureSourceSha256: 'b'.repeat(64), policySha256: 'c'.repeat(64), history: { sha256: 'd'.repeat(64), commits: 4 }, tools: { gitleaks: '8.30.1', opengrep: '1.33.1', ruleRevision: 'e'.repeat(40), ruleFiles: 327 } };
current.dotnetServicing = { sdkVersion: '10.0.403', runtimeVersion: '10.0.14' };
const servicing = () => ({ provider: 'Microsoft .NET release metadata', source: 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json', sdkVersion: '10.0.403', runtimeVersion: '10.0.14', metadataSha256: 'e'.repeat(64), supportPhase: 'active', eolDate: '2028-11-14', latestReleaseDate: '2026-10-25', securityRelease: true, archivesChecked: 2, components: ['Microsoft.NETCore.App', 'Microsoft.AspNetCore.App'], findings: [] });
const report = () => ({ schema: 1, passed: true, checkedAt: new Date(now).toISOString(), validUntil: new Date(now + 86400000).toISOString(), ...structuredClone(current), current: { accepted: 1, findings: [] }, historical: { accepted: 1, findings: [] }, sast: { scannedFiles: 4, accepted: 0, nonBlocking: 0, auditFindings: [], findings: [] }, packages: { npm: 3, maven: 3, nuget: 3 }, advisories: { accepted: 0, findings: [] }, dotnet: { provider: 'NuGet VulnerabilityInfo', source: 'https://api.nuget.org/v3/index.json', projects: 8, packages: 3, findings: [] }, dotnetServicing: servicing() });

test('security delivery refuses missing partial expired future or changed source history policy and tool receipts', () => {
  assert.equal(inspectSecurityReceipt(report(), current, now).passed, true);
  for (const value of [undefined, {}, { ...report(), passed: false }, { ...report(), checkedAt: new Date(now + 60000).toISOString() }, { ...report(), validUntil: new Date(now).toISOString() }, { ...report(), validUntil: new Date(now + 172800000).toISOString() }, { ...report(), current: { findings: [{}] } }, { ...report(), historical: undefined }, { ...report(), sast: { findings: [], scannedFiles: 0 } }, { ...report(), packages: { npm: 0, maven: 3 } }]) assert.throws(() => inspectSecurityReceipt(value, current, now));
  for (const field of ['sourceInputsSha256', 'featureSourceSha256', 'policySha256']) assert.throws(() => inspectSecurityReceipt(report(), { ...current, [field]: 'f'.repeat(64) }, now));
  for (const changed of [{ ...current, history: { ...current.history, commits: 5 } }, { ...current, history: { ...current.history, sha256: 'f'.repeat(64) } }, { ...current, tools: { ...current.tools, ruleRevision: 'f'.repeat(40) } }]) assert.throws(() => inspectSecurityReceipt(report(), changed, now));
});

test('security evidence expires at the earlier daily refresh or reviewed exception deadline', () => {
  const policy = { exceptions: [{ expires: '2026-11-02' }, { expires: '2027-01-01' }] };
  assert.equal(securityValidUntil(policy, now), '2026-11-02T23:59:59.999Z');
  assert.equal(securityValidUntil({ exceptions: [] }, now), '2026-11-03T10:00:00.000Z');
});

test('catalog security reuse accepts only an original current receipt with the policy deadline intact', () => {
  const original = report(), policy = { exceptions: [] };
  assert.equal(inspectCatalogSecurityParent(original, current, policy, now), original);
  assert.throws(() => inspectCatalogSecurityParent(original, current, { exceptions: [{ expires: '2026-11-02' }] }, now));
  assert.throws(() => inspectCatalogSecurityParent(original, current, policy, now + 86400000));
  const catalogReuse = { schema: 1, source: 'a'.repeat(40), publicSource: 'b'.repeat(40), parentReceiptSha256: 'c'.repeat(64), secretsCheckedAt: original.checkedAt };
  const refreshed = { ...original, catalogReuse };
  assert.equal(inspectSecurityReceipt(refreshed, current, now), refreshed);
  assert.throws(() => inspectCatalogSecurityParent(refreshed, current, policy, now));
  for (const change of [{ parentReceiptSha256: '' }, { secretsCheckedAt: new Date(now + 60000).toISOString() }, { schema: 2 }])
    assert.throws(() => inspectSecurityReceipt({ ...refreshed, catalogReuse: { ...catalogReuse, ...change } }, current, now));
});

test('catalog security reconstructs only the two exact generated commits and the previous clean input and history identity', async () => {
  const directory = await privateSecurityDirectory();
  const git = (...args) => {
    const result = spawnSync('git', ['-c', 'user.name=Security Test', '-c', 'user.email=security@example.invalid', '-c', 'commit.gpgsign=false', '-c', 'core.hooksPath=' + path.join(directory, 'no-hooks'), ...args], { cwd: directory, encoding: 'utf8', windowsHide: true });
    assert.equal(result.status, 0, 'Fixture Git command failed: ' + args[0]);
    return result.stdout.trim();
  };
  const hash = value => createHash('sha256').update(value).digest('hex');
  const catalog = 'compatibility/windows-shared.json', reportPath = 'docs/reference/shared-compatibility-bridge-0-11-145.md';
  const put = async (file, bytes) => {
    await mkdir(path.dirname(path.join(directory, file)), { recursive: true });
    await writeFile(path.join(directory, file), bytes);
  };
  try {
    git('init', '-q');
    await put('.gitattributes', catalog + ' text eol=crlf\n*.md text eol=lf\n');
    await put('package-lock.json', '{}\n');
    await put(catalog, '{"entries":[]}\r\n');
    git('add', '.'); git('commit', '-qm', 'candidate');
    const source = git('rev-parse', 'HEAD');
    const parent = { sourceInputsSha256: await securityInputDigest(directory, await gitInputFiles(directory)), history: gitHistoryIdentity(directory) };
    const evidence = '# Generated compatibility evidence\n', catalogText = '{"entries":[1]}\n';
    await put(reportPath, evidence); git('add', reportPath); git('commit', '-qm', 'evidence');
    const reportSource = git('rev-parse', 'HEAD');
    await put(catalog, catalogText.replaceAll('\n', '\r\n')); git('add', catalog); git('commit', '-qm', 'catalog');
    const publicSource = git('rev-parse', 'HEAD');
    const plan = { source: 'a'.repeat(40), publicationBase: source, publicSource, tag: 'v0.11.145', bridgeCompatibility: { publicSource, reportSource, reportPath, reportSha256: hash(evidence), catalogSha256: hash(catalogText) } };
    const files = await gitInputFiles(directory);
    const companionHistory = gitHistoryIdentity(directory);
    assert.deepEqual(await catalogSecurityParent(directory, files, plan), parent);
    assert.deepEqual(await catalogSecurityParent(directory, files, plan, directory, companionHistory), parent);
    await assert.rejects(catalogSecurityParent(directory, files, { ...plan, publicationBase: 'b'.repeat(40) }));
    await assert.rejects(catalogSecurityParent(directory, files, { ...plan, bridgeCompatibility: { ...plan.bridgeCompatibility, catalogSha256: 'f'.repeat(64) } }));
    // A changed but hidden input cannot qualify merely because Git status is clean.
    git('update-index', '--assume-unchanged', 'package-lock.json'); await put('package-lock.json', '{"changed":true}\n');
    assert.notEqual((await catalogSecurityParent(directory, files, plan)).sourceInputsSha256, parent.sourceInputsSha256);
    await put('package-lock.json', '{}\n'); git('update-index', '--no-assume-unchanged', 'package-lock.json');
    const extra = git('commit-tree', git('rev-parse', 'HEAD^{tree}'), '-p', source, '-m', 'unrelated reachable history');
    git('update-ref', 'refs/heads/extra', extra);
    assert.notDeepEqual((await catalogSecurityParent(directory, files, plan)).history, parent.history);
    await assert.rejects(catalogSecurityParent(directory, files, plan, directory, companionHistory));
    await put('package-lock.json', '{"dirty":true}\n');
    await assert.rejects(catalogSecurityParent(directory, files, plan));
    git('add', 'package-lock.json'); git('commit', '--amend', '--no-edit', '-q');
    const differentSource = git('rev-parse', 'HEAD');
    await assert.rejects(catalogSecurityParent(directory, files, { ...plan, publicSource: differentSource, bridgeCompatibility: { ...plan.bridgeCompatibility, publicSource: differentSource } }));
  } finally { await removeSecuritySnapshot(directory); }
});

test('APK delivery stops before build on failed security and refuses changed inputs during the build', async () => {
  const calls = [], accepted = report();
  const options = { check: async () => { calls.push('check'); return accepted; }, validate: async () => { calls.push('validate'); inspectSecurityReceipt(accepted, current, now); }, build: async () => { calls.push('build'); return { sha256: 'f'.repeat(64) }; } };
  assert.deepEqual(await buildWithSecurity(options), { artifact: { sha256: 'f'.repeat(64) }, security: accepted });
  assert.deepEqual(calls, ['check', 'validate', 'build', 'validate']);
  calls.length = 0;
  await assert.rejects(buildWithSecurity({ ...options, check: async () => ({ ...accepted, passed: false }) }));
  assert.deepEqual(calls, []);
  calls.length = 0;
  let validations = 0;
  await assert.rejects(buildWithSecurity({ ...options, validate: async () => { if (++validations === 2) throw Error('Synthetic source changed during build'); } }));
  assert.deepEqual(calls, ['check', 'build']);
});

test('security receipt rejects missing C# advisory evidence and unresolved NuGet findings', () => {
  for (const change of [{ dotnet: undefined }, { dotnet: { ...report().dotnet, findings: [{}] } }, { dotnet: { ...report().dotnet, projects: 0 } }, { packages: { npm: 3, maven: 3 } }])
    assert.throws(() => inspectSecurityReceipt({ ...report(), ...change }, current, now));
});

test('security receipt refuses missing or mismatched bundled-runtime servicing evidence', () => {
  const valid = report();
  assert.equal(inspectSecurityReceipt(valid, current, now).passed, true);
  for (const change of [{ dotnetServicing: undefined }, { dotnetServicing: { ...valid.dotnetServicing, runtimeVersion: '10.0.12' } },
    { dotnetServicing: { ...valid.dotnetServicing, components: [] } }, { dotnetServicing: { ...valid.dotnetServicing, metadataSha256: '' } },
    { dotnetServicing: { ...valid.dotnetServicing, archivesChecked: 0 } }, { dotnetServicing: { ...valid.dotnetServicing, securityRelease: undefined } }])
    assert.throws(() => inspectSecurityReceipt({ ...valid, ...change }, current, now));
});

test('real security and APK entry points invalidate earlier green evidence before a prerequisite failure without building', async () => {
  const directory = await privateSecurityDirectory();
  try {
    await mkdir(path.join(directory, 'scripts')); await mkdir(path.join(directory, 'artifacts'));
    const scripts = [
      'security.mjs', 'security-dotnet.mjs', 'security-dotnet-runtime.mjs', 'dotnet-sdk.mjs',
      'security-tools.mjs', 'security-tools.lock.json', 'security-scans.mjs', 'security-policy.mjs',
      'security-delivery.mjs', 'bootstrap.mjs', 'feature-admission.mjs', 'feature-baseline.mjs',
      'feature-inventory.mjs', 'validation-inputs.mjs', 'distribution.mjs', 'mobile.mjs', 'legacy-reference.mjs',
    ];
    for (const name of scripts) await copyFile(path.join(root, 'scripts', name), path.join(directory, 'scripts', name));
    for (const args of [['scripts/security.mjs'], ['scripts/mobile.mjs', 'apk']]) {
      await writeFile(path.join(directory, 'artifacts/security.json'), JSON.stringify(report()));
      const result = spawnSync(process.execPath, args, { cwd: directory, env: { ...process.env, CODEX_MOBILE_TOOLS: path.join(directory, 'missing-tools') }, encoding: 'utf8', windowsHide: true, timeout: 20000 });
      assert.equal(result.error, undefined); assert.equal(result.status, 1);
      const currentReport = JSON.parse(await readFile(path.join(directory, 'artifacts/security.json'), 'utf8'));
      assert.equal(currentReport.passed, false); assert.equal(currentReport.sourceInputsSha256, undefined);
      await assert.rejects(access(path.join(directory, 'apps/android/app/build')));
    }
  } finally { await removeSecuritySnapshot(directory); }
});
