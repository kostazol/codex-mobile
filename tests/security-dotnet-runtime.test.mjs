import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, writeFile, rm } from 'node:fs/promises';
import path from 'node:path';
import { tmpdir } from 'node:os';
import { reviewDotnetServicing, auditDotnetServicing, reviewBundledDotnetRuntime, dotnetServicingSource } from '../scripts/security-dotnet-runtime.mjs';

const now = Date.parse('2026-11-06T12:00:00Z');
const sdk = '10.0.403', runtime = '10.0.14';
function fixture() {
  const url = (rid, suffix) => `https://builds.dotnet.microsoft.com/dotnet/Sdk/${sdk}/dotnet-sdk-${sdk}-${rid}.${suffix}`;
  const files = [{ rid: 'win-x64', url: url('win-x64', 'zip'), hash: 'a'.repeat(128) }, { rid: 'linux-x64', url: url('linux-x64', 'tar.gz'), hash: 'b'.repeat(128) }];
  const lock = { version: sdk, runtimeVersion: runtime, windows: { url: files[0].url, algorithm: 'sha512', checksum: files[0].hash }, linux: { url: files[1].url, algorithm: 'sha512', checksum: files[1].hash } };
  const metadata = { 'channel-version': '10.0', 'latest-sdk': sdk, 'latest-runtime': runtime, 'latest-release': runtime, 'latest-release-date': '2026-10-25', 'latest-release-security': true,
    'release-type': 'lts', 'support-phase': 'active', 'eol-date': '2028-11-14', releases: [{ 'release-version': runtime, 'release-date': '2026-10-25', security: true, runtime: { version: runtime }, 'aspnetcore-runtime': { version: runtime }, sdk: { version: sdk, 'runtime-version': runtime, files } }] };
  return { lock, metadata };
}

test('dotnet servicing requires current supported official SDK runtime and both exact archive hashes', () => {
  const { lock, metadata } = fixture(); const report = reviewDotnetServicing(metadata, lock, now);
  assert.deepEqual(report.components, ['Microsoft.NETCore.App', 'Microsoft.AspNetCore.App']); assert.equal(report.archivesChecked, 2);
  for (const mutate of [x => x['latest-sdk'] = '10.0.404', x => x['latest-runtime'] = '10.0.15', x => x['support-phase'] = 'eol',
    x => x['eol-date'] = '2026-01-01', x => x['latest-release-date'] = '2026-12-01', x => x.releases[0].sdk.files.pop(),
    x => x.releases[0].sdk.files[0].hash = 'c'.repeat(128), x => x.releases[0]['aspnetcore-runtime'].version = '10.0.12',
    x => x.releases[0].sdks = {}, x => x['latest-release-security'] = false]) {
    const bad = structuredClone(metadata); mutate(bad); assert.throws(() => reviewDotnetServicing(bad, lock, now), /Security \.NET/);
  }
  assert.throws(() => reviewDotnetServicing(metadata, { ...lock, runtimeVersion: '10.0.12' }, now), /Security \.NET/);
});

test('bundled dotnet inspection rejects old mixed missing foreign or framework-dependent runtime claims', () => {
  const { lock } = fixture(); const components = ['Microsoft.NETCore.App', 'Microsoft.AspNetCore.App'];
  const config = { runtimeOptions: { includedFrameworks: components.map(name => ({ name, version: runtime })) } };
  const target = '.NETCoreApp,Version=v10.0/linux-x64'; const packs = Object.fromEntries(components.map(name => [`runtimepack.${name}.Runtime.linux-x64/${runtime}`, { type: 'runtimepack' }]));
  const deps = { runtimeTarget: { name: target }, libraries: packs, targets: { [target]: structuredClone(packs) } };
  assert.equal(reviewBundledDotnetRuntime(config, deps, lock, 'linux-x64').runtimeVersion, runtime);
  for (const mutate of [x => x.runtimeOptions.includedFrameworks[0].version = '10.0.12', x => x.runtimeOptions.includedFrameworks.pop(),
    x => x.runtimeOptions.framework = { name: components[0], version: runtime }, x => x.runtimeOptions.includedFrameworks[1] = x.runtimeOptions.includedFrameworks[0]]) {
    const bad = structuredClone(config); mutate(bad); assert.throws(() => reviewBundledDotnetRuntime(bad, deps, lock, 'linux-x64'), /Security \.NET/);
  }
  const bad = structuredClone(deps); delete bad.targets[target][Object.keys(packs)[0]];
  assert.throws(() => reviewBundledDotnetRuntime(config, bad, lock, 'linux-x64'), /Security \.NET/);
  assert.throws(() => reviewBundledDotnetRuntime(undefined, undefined, lock, 'linux-x64'), /Security \.NET/);
  assert.throws(() => reviewBundledDotnetRuntime(config, deps, lock, 'win-x64'), /Security \.NET/);
});

test('dotnet servicing lookup is bounded fails closed and never reuses unavailable malformed or redirected metadata', async () => {
  const directory = await mkdtemp(path.join(tmpdir(), 'dotnet-servicing-'));
  try {
    const { lock, metadata } = fixture(); await mkdir(path.join(directory, 'scripts'));
    await writeFile(path.join(directory, 'scripts/desktop-tools.lock.json'), JSON.stringify(lock));
    await writeFile(path.join(directory, 'global.json'), JSON.stringify({ sdk: { version: sdk, rollForward: 'disable', allowPrerelease: false } }));
    const good = async (url, options) => { assert.equal(url, dotnetServicingSource); assert.equal(options.redirect, 'error'); return Response.json(metadata); };
    const report = await auditDotnetServicing(directory, { request: good, now }); assert.match(report.metadataSha256, /^[a-f0-9]{64}$/);
    for (const request of [async () => { throw Error('SYNTHETIC_PRIVATE_ERROR'); }, async () => Response.json({}, { status: 503 }),
      async () => new Response('private proxy page', { headers: { 'content-type': 'text/html' } }),
      async () => new Response('not-json', { headers: { 'content-type': 'application/json' } }),
      async () => new Response('x'.repeat(8 * 1024 * 1024 + 1), { headers: { 'content-type': 'application/json' } }),
      async () => new Response(new ReadableStream({ start(controller) { controller.error(Error('SYNTHETIC_PRIVATE_ERROR')); } }), { headers: { 'content-type': 'application/json' } }),
      async () => ({ status: 200, redirected: true, headers: new Headers({ 'content-type': 'application/json' }) })]) {
      await assert.rejects(auditDotnetServicing(directory, { request, now }), error => /Security \.NET/.test(error.message) && !error.message.includes('SYNTHETIC_PRIVATE_ERROR'));
    }
    await writeFile(path.join(directory, 'global.json'), JSON.stringify({ sdk: { version: sdk, rollForward: 'latestFeature', allowPrerelease: false } }));
    await assert.rejects(auditDotnetServicing(directory, { request: good, now }), /Security \.NET/);
  } finally { await rm(directory, { recursive: true, force: true }); }
});
