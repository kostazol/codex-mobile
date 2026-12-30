import assert from 'node:assert/strict';
import { mkdtemp, mkdir, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { createRequire } from 'node:module';
import path from 'node:path';
import test from 'node:test';
import { dependencyReport } from '../scripts/dev-deps.mjs';
import { root } from '../scripts/bootstrap.mjs';

const locate = (report, ecosystem, name, alias) => report.dependencies.find(row => row.ecosystem === ecosystem && row.name === name && row.alias === alias);

test('frozen Fastify fixtures keep the legacy coercion of a single null array element', () => {
  const fastify = createRequire(import.meta.resolve('fastify'));
  const compiler = createRequire(fastify.resolve('@fastify/ajv-compiler'));
  const Ajv = compiler('ajv');
  const check = new Ajv({ coerceTypes: 'array' }).compile({
    type: 'object', properties: { effort: { type: ['string', 'null'] } },
  });
  const value = { effort: [null] };
  assert.ok(check(value));
  assert.equal(value.effort, '');
});

test('offline development dependency report inventories pinned declarations without any registry request', async () => {
  const original = globalThis.fetch;
  globalThis.fetch = () => { throw Error('Offline report attempted network'); };
  try {
    const report = await dependencyReport(root);
    assert.equal(report.online, false);
    assert.ok(report.dependencies.every(row => row.update.status === 'offline'));
    for (const [ecosystem, name, alias] of [['npm', 'typescript', 'typescript-ast'], ['maven', 'com.android.tools.build:gradle'],
      ['maven', 'org.jetbrains.kotlin:kotlin-gradle-plugin'], ['maven', 'androidx.compose:compose-bom'], ['maven', 'com.squareup.wire:wire-runtime'],
      ['nuget', 'QRCoder'], ['toolchain', 'gradle'], ['toolchain', 'dotnet-sdk'], ['toolchain', 'node']]) {
      const row = locate(report, ecosystem, name, alias);
      assert.match(row.current, /^\d+(?:\.\d+)+$/);
      assert.ok(row.sources.length);
    }
    const compose = locate(report, 'maven', 'androidx.compose.ui:ui');
    assert.equal(compose.managedBy, 'androidx.compose:compose-bom');
    assert.equal(compose.current, null);
    assert.ok(compose.verifiedVersions.length);
    assert.equal(locate(report, 'toolchain', 'opengrep').review, 'migration');
    assert.deepEqual(report.migrationRequired, ['opengrep']);
    assert.equal(locate(report, 'toolchain', 'frozen-oracle').review, 'frozen');
  } finally { globalThis.fetch = original; }
});

async function scratch(t) {
  const directory = await mkdtemp(path.join(tmpdir(), 'dependency-report-'));
  t.after(() => rm(directory, { recursive: true, force: true }));
  const put = async (file, value) => {
    const target = path.join(directory, file);
    await mkdir(path.dirname(target), { recursive: true });
    await writeFile(target, typeof value === 'string' ? value : JSON.stringify(value));
  };
  await put('package.json', { devDependencies: { ajv: '8.21.0', 'saxes': '6.0.0', '@private/proposal': '1.0.0' } });
  await put('apps/android/build.gradle.kts', 'plugins { id("com.android.application") version "9.4.1" apply false }');
  await put('apps/android/app/build.gradle.kts', 'dependencies { implementation("com.google.firebase:firebase-messaging:26.0.3") }');
  await put('apps/android/performance/build.gradle.kts', 'dependencies {}');
  await put('apps/android/gradle/verification-metadata.xml', '<verification-metadata/>');
  await put('apps/android/gradle/wrapper/gradle-wrapper.properties', 'distributionUrl=https://services.gradle.org/distributions/gradle-9.8.1-bin.zip');
  await put('contracts/performance-policy.json', { benchmarkVersion: '1.5.0', wireRuntimeVersion: '6.4.7' });
  await put('server/example.csproj', `<Project><ItemGroup><PackageReference Include='QRCoder'><Version>1.10.0</Version></PackageReference></ItemGroup></Project>`);
  await put('server/packages.lock.json', { version: 1, dependencies: { 'net10.0': { QRCoder: { type: 'Direct', requested: '[1.10.0, )', resolved: '1.10.0' } } } });
  await put('apps/desktop/placeholder.txt', '');
  await put('scripts/windows-installer/placeholder.txt', '');
  await put('scripts/node-bootstrap.lock', `windows 24.24.0 https://nodejs.org/dist/node.zip ${'a'.repeat(64)}`);
  await put('scripts/toolchain.lock.json', { gradle: { version: '9.8.1' }, jdk: {}, commandLineTools: {}, sdk: [],
    nativeArtifactInspection: { components: [], compilerVersion: '9.4.24' }, referenceImage: { id: 'api-emulator', version: '9' }, playReferenceImage: { id: 'play-emulator', version: '9' } });
  await put('scripts/desktop-tools.lock.json', { version: '10.0.405', runtimeVersion: '10.0.16' });
  await put('global.json', { sdk: { version: '10.0.405' } });
  await put('scripts/security-tools.lock.json', { gitleaks: { version: '8.30.1' }, opengrep: { version: '1.33.1' }, rules: { revision: 'a'.repeat(40) } });
  await put('contracts/legacy-reference.json', { revision: 'b'.repeat(40) });
  return directory;
}

test('explicit online report compares stable versions numerically, uses public allowlists and bounds metadata', async t => {
  const directory = await scratch(t), calls = [];
  const original = globalThis.fetch;
  globalThis.fetch = async (url, options) => {
    calls.push({ url, options });
    const target = new URL(url);
    if (target.hostname === 'registry.npmjs.org' && target.pathname === '/ajv') return Response.json({ versions: {
      '8.21.1': {}, '8.100.0': {}, '8.200.0': { deprecated: 'unsupported' }, '8.300.0-rc.1': {}, '9.0.1': {},
    } });
    if (target.hostname === 'registry.npmjs.org' && target.pathname === '/saxes') return new Response('large', { headers: { 'content-length': String(8 * 1024 * 1024) } });
    if (target.pathname.endsWith('/firebase-messaging/maven-metadata.xml')) return new Response(`<metadata><versioning><versions><version>26.10.0</version><version>27.0.1-rc</version><version>27.0.0</version></versions></versioning></metadata>`);
    if (target.pathname.endsWith('/qrcoder/index.json')) return Response.json({ versions: ['1.10.1', '1.11.0', '2.0.0-beta'] });
    if (target.pathname.includes('/opengrep/')) return Response.json([{ tag_name: 'v2.2.0', draft: false, prerelease: false }, { tag_name: 'v3.0.0', prerelease: true }]);
    return new Response('', { status: 503 });
  };
  try {
    await dependencyReport(directory, { online: 'false' });
    assert.equal(calls.length, 0);
    const report = await dependencyReport(directory, { online: true });
    const ajv = locate(report, 'npm', 'ajv').update;
    assert.deepEqual(ajv, { status: 'checked', sameMajor: '8.100.0', newerMajor: '9.0.1', registry: 'registry.npmjs.org' });
    assert.equal(locate(report, 'npm', 'saxes').update.status, 'unavailable');
    assert.equal(locate(report, 'npm', '@private/proposal').update.status, 'manual-lookup');
    const firebase = locate(report, 'maven', 'com.google.firebase:firebase-messaging').update;
    assert.equal(firebase.sameMajor, '26.10.0'); assert.equal(firebase.newerMajor, '27.0.0');
    const qr = locate(report, 'nuget', 'QRCoder');
    assert.equal(qr.resolution, 'locked');
    const qrcode = qr.update;
    assert.equal(qrcode.sameMajor, '1.11.0'); assert.equal(qrcode.newerMajor, null);
    const opengrep = locate(report, 'toolchain', 'opengrep');
    assert.equal(opengrep.review, 'migration'); assert.equal(opengrep.update.newerMajor, '2.2.0');
    assert(calls.every(call => !/private|proposal/i.test(call.url)));
    assert(calls.every(call => call.options.method === 'GET' && call.options.redirect === 'error' && call.options.credentials === 'omit' && call.options.signal instanceof AbortSignal));
    assert.equal(calls.filter(call => call.url.includes('releases-index.json')).length, 1);
  } finally { globalThis.fetch = original; }
});
