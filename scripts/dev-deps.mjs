import { readFile, readdir } from 'node:fs/promises';
import path from 'node:path';
import { SaxesParser } from 'saxes';

// Only reviewed public coordinates may leave the workspace. New names are
// inventoried locally until their public source has been established.
const npmPublic = new Set([
  '@fission-ai/openspec', '@types/node', '@types/ws', 'ajv', 'typescript', 'wrangler', 'saxes',
  'fastify', 'stream-json', 'ws', 'cross-spawn',
]);
const mavenPublic = new Set([
  'com.android.tools.build:gradle', 'org.jetbrains.kotlin:kotlin-gradle-plugin', 'org.jetbrains.kotlin:kotlin-stdlib',
  'com.google.firebase:firebase-messaging', 'com.journeyapps:zxing-android-embedded', 'com.google.zxing:core',
  'androidx.work:work-runtime-ktx', 'androidx.concurrent:concurrent-futures-ktx', 'androidx.compose:compose-bom',
  'androidx.activity:activity-compose', 'androidx.lifecycle:lifecycle-viewmodel-compose', 'androidx.lifecycle:lifecycle-runtime-compose',
  'androidx.compose.ui:ui', 'androidx.compose.material3:material3', 'org.jetbrains.kotlinx:kotlinx-serialization-json',
  'com.squareup.okhttp3:okhttp', 'org.commonmark:commonmark', 'org.commonmark:commonmark-ext-gfm-tables', 'junit:junit',
  'org.jetbrains.kotlinx:kotlinx-coroutines-test', 'androidx.test.ext:junit', 'androidx.test:runner',
  'androidx.test.espresso:espresso-core', 'androidx.test.uiautomator:uiautomator', 'androidx.compose.ui:ui-test-junit4',
  'androidx.compose.ui:ui-test-manifest', 'androidx.compose.ui:ui-tooling', 'androidx.benchmark:benchmark-macro-junit4',
  'com.squareup.wire:wire-runtime', 'com.squareup.wire:wire-runtime-jvm', 'com.android.tools.build:builder',
]);
const nugetPublic = new Set([
  'microsoft.extensions.timeprovider.testing', 'xunit.v3', 'microsoft.testing.extensions.trxreport',
  'microsoft.aspnetcore.mvc.testing', 'microsoft.data.sqlite.core', 'sqlitepclraw.bundle_e_sqlite3', 'qrcoder',
]);
const npmManual = new Set(['typescript', '@types/node', '@types/ws', 'fastify', 'stream-json', 'ws', 'cross-spawn']);
const mavenManual = new Set(['com.android.tools.build:gradle', 'com.android.tools.build:builder', 'org.jetbrains.kotlin:kotlin-gradle-plugin',
  'org.jetbrains.kotlin:kotlin-stdlib', 'androidx.compose:compose-bom', 'androidx.benchmark:benchmark-macro-junit4',
  'com.squareup.wire:wire-runtime', 'com.squareup.wire:wire-runtime-jvm']);
const nugetManual = new Set(['microsoft.aspnetcore.mvc.testing', 'microsoft.data.sqlite.core', 'sqlitepclraw.bundle_e_sqlite3']);
const appGradle = 'apps/android/app/build.gradle.kts';
const rootGradle = 'apps/android/build.gradle.kts';
const performanceGradle = 'apps/android/performance/build.gradle.kts';
const performancePolicy = 'contracts/performance-policy.json';
const androidLock = 'scripts/toolchain.lock.json';
const dotnetLock = 'scripts/desktop-tools.lock.json';
const securityLock = 'scripts/security-tools.lock.json';
const verificationFile = 'apps/android/gradle/verification-metadata.xml';

// Stable numeric releases only; compare component-wise (Maven / NuGet can have
// four components, and Temurin includes a numeric build suffix).
function numericVersion(version) {
  if (typeof version !== 'string') return null;
  const match = /^(?:v)?(\d+(?:\.\d+){0,3})(?:\+(\d+))?$/.exec(version);
  if (!match) return null;
  const parts = match[1].split('.').map(Number);
  while (parts.length < 4) parts.push(0);
  parts.push(Number(match[2] ?? 0));
  return parts.every(Number.isSafeInteger) ? parts : null;
}
function compareVersions(left, right) {
  const a = numericVersion(left), b = numericVersion(right);
  for (let index = 0; index < a.length; index++) if (a[index] !== b[index]) return a[index] - b[index];
  return 0;
}
function candidates(current, versions) {
  const base = numericVersion(current);
  if (!base) return { status: 'uncomparable' };
  const newer = [...new Set(versions)].filter(version => numericVersion(version) && compareVersions(version, current) > 0)
    .sort(compareVersions);
  return { status: 'checked', sameMajor: newer.filter(version => numericVersion(version)[0] === base[0]).at(-1) ?? null,
    newerMajor: newer.filter(version => numericVersion(version)[0] > base[0]).at(-1) ?? null };
}

// This XML reader retains only selected elements/text, never resolves DTDs or
// includes. Maven metadata and project declarations come from separate sources.
function scanXml(text, handlers) {
  const parser = new SaxesParser({ xmlns: false });
  parser.on('error', () => { throw Error('Invalid dependency XML'); });
  parser.on('doctype', () => { throw Error('Unsupported dependency XML declaration'); });
  for (const [event, handler] of Object.entries(handlers)) parser.on(event, handler);
  parser.write(text).close();
}
function xmlComponents(text) {
  const components = new Map();
  scanXml(text, { opentag: tag => {
    if (tag.name !== 'component') return;
    const { group, name, version } = tag.attributes;
    if (!group || !name || !version) return;
    const key = `${group}:${name}`;
    if (!components.has(key)) components.set(key, new Set());
    components.get(key).add(version);
  } });
  return components;
}
function mavenVersions(text) {
  const stack = [], versions = [];
  let value = '';
  const insideVersion = () => stack.join('/') === 'metadata/versioning/versions/version';
  scanXml(text, {
    opentag: tag => { stack.push(tag.name); if (insideVersion()) value = ''; },
    text: text => { if (insideVersion()) value += text; },
    closetag: () => { if (insideVersion()) versions.push(value.trim()); stack.pop(); },
  });
  if (!versions.length) throw Error('Empty Maven versions');
  return versions;
}
async function projectFiles(root, directory) {
  const entries = await readdir(path.join(root, directory), { withFileTypes: true });
  const files = [];
  for (const entry of entries) {
    if (entry.isDirectory() && !['bin', 'obj', 'artifacts', '.local', '.git', 'node_modules'].includes(entry.name)) {
      files.push(...await projectFiles(root, `${directory}/${entry.name}`));
    } else if (entry.isFile() && entry.name.endsWith('.csproj')) files.push(`${directory}/${entry.name}`);
  }
  return files.sort();
}
function nugetReferences(text) {
  const references = [];
  let current = null, versionText = null;
  scanXml(text, {
    opentag: tag => {
      if (tag.name === 'PackageReference') current = { name: tag.attributes.Include ?? tag.attributes.Update, version: tag.attributes.Version };
      if (current && tag.name === 'Version') versionText = '';
    },
    text: text => { if (versionText !== null) versionText += text; },
    closetag: tag => {
      if (current && tag.name === 'Version') { current.version = versionText.trim(); versionText = null; }
      if (current && tag.name === 'PackageReference') { if (current.name) references.push(current); current = null; }
    },
  });
  return references;
}

async function inventory(root) {
  const read = file => readFile(path.join(root, file), 'utf8');
  const json = async file => JSON.parse(await read(file));
  const rows = new Map();
  function add(ecosystem, name, current, source, extras = {}) {
    const key = JSON.stringify([ecosystem, name, current ?? null, extras.variant ?? null, extras.alias ?? null, extras.resolution ?? null, extras.declared ?? null, extras.managedBy ?? null]);
    const row = rows.get(key) ?? { ecosystem, name, current: current ?? null, sources: [], ...extras };
    if (!row.sources.includes(source)) row.sources.push(source);
    rows.set(key, row);
  }
  const npm = await json('package.json');
  for (const [name, declared] of Object.entries({ ...npm.dependencies, ...npm.devDependencies, ...npm.optionalDependencies })) {
    const alias = /^npm:(.+)@([^@]+)$/.exec(declared);
    const packageName = alias?.[1] ?? name;
    add('npm', packageName, alias?.[2] ?? declared, 'package.json', {
      ...(alias ? { alias: name } : {}), ...((alias || npmManual.has(packageName)) ? { review: 'coordinated' } : {}),
    });
  }
  const visitOverrides = value => {
    for (const [name, entry] of Object.entries(value ?? {})) {
      if (typeof entry === 'string') add('npm', name, entry, 'package.json#overrides', { review: 'coordinated' });
      else if (entry && typeof entry === 'object') visitOverrides(entry);
    }
  };
  visitOverrides(npm.overrides);

  const verified = xmlComponents(await read(verificationFile));
  const policy = await json(performancePolicy);
  const addMaven = (name, version, source, extra = {}) => add('maven', name, version, source, {
    ...(mavenManual.has(name) ? { review: 'coordinated' } : {}), ...extra,
  });
  const rootBuild = await read(rootGradle);
  for (const [, plugin, version] of rootBuild.matchAll(/\bid\("([^"]+)"\)\s+version\s+"([^"]+)"/g)) {
    if (plugin === 'com.android.application' || plugin === 'com.android.test') addMaven('com.android.tools.build:gradle', version, rootGradle);
    else if (plugin.startsWith('org.jetbrains.kotlin.')) addMaven('org.jetbrains.kotlin:kotlin-gradle-plugin', version, rootGradle);
    else add('gradle-plugin', plugin, version, rootGradle, { review: 'manual' });
  }
  for (const file of [appGradle, performanceGradle]) {
    const build = await read(file);
    // Current Kotlin DSL uses literal dependency calls plus the separately
    // declared performance policy. A missing version denotes BOM management.
    const coordinates = /\b(?:implementation|testImplementation|androidTestImplementation|debugImplementation|platform|api)\("([\w.\-]+:[\w.\-]+)(?::([^"$]+))?"\)/g;
    for (const [, name, version] of build.matchAll(coordinates)) {
      if (version) addMaven(name, version, file);
      else addMaven(name, null, file, { managedBy: 'androidx.compose:compose-bom', review: 'coordinated',
        verifiedVersions: [...(verified.get(name) ?? [])].sort() });
    }
  }
  addMaven('androidx.benchmark:benchmark-macro-junit4', policy.benchmarkVersion, performancePolicy);
  for (const name of ['com.squareup.wire:wire-runtime', 'com.squareup.wire:wire-runtime-jvm']) addMaven(name, policy.wireRuntimeVersion, performancePolicy);

  for (const directory of ['server', 'apps/desktop', 'scripts/windows-installer']) {
    for (const file of await projectFiles(root, directory)) {
      const lockFile = path.posix.join(path.posix.dirname(file), 'packages.lock.json');
      const lock = await json(lockFile).catch(error => { if (error.code === 'ENOENT') return null; throw error; });
      for (const reference of nugetReferences(await read(file))) {
        const normalized = reference.name.toLowerCase();
        const resolved = [...new Set(Object.values(lock?.dependencies ?? {}).flatMap(target => Object.entries(target)
          .filter(([name, value]) => name.toLowerCase() === normalized && value.type === 'Direct' && numericVersion(value.resolved))
          .map(([, value]) => value.resolved)))];
        const settings = { ...(nugetManual.has(normalized) ? { review: 'coordinated' } : {}),
          resolution: resolved.length ? 'locked' : 'declared-only' };
        if (resolved.length) for (const version of resolved) {
          const detail = version === reference.version ? settings : { ...settings, declared: reference.version };
          add('nuget', reference.name, version, file, detail);
          add('nuget', reference.name, version, lockFile, detail);
        }
        else add('nuget', reference.name, reference.version, file, settings);
      }
    }
  }

  const android = await json(androidLock);
  const dotnet = await json(dotnetLock);
  const security = await json(securityLock);
  const legacy = await json('contracts/legacy-reference.json');
  function tool(name, version, source, extra = {}) { add('toolchain', name, version, source, { review: 'coordinated', ...extra }); }
  for (const line of (await read('scripts/node-bootstrap.lock')).split(/\r?\n/)) {
    const match = /^(windows|linux)\s+(\S+)\s+\S+\s+[a-f0-9]{64}$/.exec(line);
    if (match) tool('node', match[2], 'scripts/node-bootstrap.lock', { variant: match[1] });
  }
  if (npm.engines?.node) tool('node', npm.engines.node, 'package.json#engines');
  tool('gradle', android.gradle.version, androidLock);
  const wrapper = /gradle-([^/\r\n]+)-bin\.zip/.exec(await read('apps/android/gradle/wrapper/gradle-wrapper.properties'));
  if (wrapper) tool('gradle', wrapper[1], 'apps/android/gradle/wrapper/gradle-wrapper.properties');
  for (const [platform, entry] of Object.entries(android.jdk)) tool('jdk', entry.version, androidLock, { variant: platform });
  for (const [platform, entry] of Object.entries(android.commandLineTools)) tool('android-command-line-tools', entry.version, androidLock, { variant: platform });
  for (const entry of android.sdk) tool(entry.id, entry.version, androidLock, entry.os ? { variant: entry.os } : {});
  for (const entry of [android.referenceImage, android.playReferenceImage]) tool(entry.id, entry.version, androidLock);
  for (const component of android.nativeArtifactInspection.components) addMaven(`${component.group}:${component.name}`, component.version, androidLock);
  tool('r8', android.nativeArtifactInspection.compilerVersion, androidLock);
  tool('dotnet-sdk', dotnet.version, dotnetLock);
  tool('dotnet-sdk', (await json('global.json')).sdk.version, 'global.json');
  tool('dotnet-runtime', dotnet.runtimeVersion, dotnetLock);
  tool('gitleaks', security.gitleaks.version, securityLock);
  tool('opengrep', security.opengrep.version, securityLock, { review: 'migration', reviewReason: '2.x replaces the Python CLI and Windows download format; verify binary hashes, flags, rule and coverage parity on Windows and Linux.' });
  tool('security-rules', security.rules.revision, securityLock, { review: 'manual' });
  tool('frozen-oracle', legacy.revision, 'contracts/legacy-reference.json', { review: 'frozen' });
  return [...rows.values()].map(row => ({ ...row, sources: row.sources.sort() })).sort((a, b) =>
    `${a.ecosystem}:${a.name}:${a.variant ?? ''}:${a.alias ?? ''}:${a.current ?? ''}`.localeCompare(`${b.ecosystem}:${b.name}:${b.variant ?? ''}:${b.alias ?? ''}:${b.current ?? ''}`));
}

const timeoutMs = 5000;
const maximumResponseBytes = 6 * 1024 * 1024;
async function boundedMetadata(url, accept = 'application/json') {
  const response = await fetch(url, { method: 'GET', redirect: 'error', credentials: 'omit', signal: AbortSignal.timeout(timeoutMs),
    headers: { accept, 'user-agent': 'dependency-version-report/1' } });
  if (!response.ok || !response.body) {
    await response.body?.cancel();
    throw Error('Registry response unavailable');
  }
  if (Number(response.headers.get('content-length')) > maximumResponseBytes) {
    await response.body.cancel();
    throw Error('Metadata exceeds the response limit');
  }
  const reader = response.body.getReader(), chunks = [];
  let length = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      length += value.byteLength;
      if (length > maximumResponseBytes) throw Error('Metadata exceeds the response limit');
      chunks.push(Buffer.from(value));
    }
  } finally { await reader.cancel(); reader.releaseLock(); }
  return Buffer.concat(chunks).toString('utf8');
}
function mavenEndpoint(name) {
  const [group, artifact] = name.split(':');
  const host = /^(?:androidx\.|com\.android\.|com\.google\.firebase$)/.test(group)
    ? 'https://dl.google.com/dl/android/maven2' : 'https://repo.maven.apache.org/maven2';
  return `${host}/${group.replaceAll('.', '/')}/${artifact}/maven-metadata.xml`;
}
function lookupFor(row) {
  const { ecosystem, name, variant } = row;
  if (ecosystem === 'npm' && npmPublic.has(name)) return {
    url: `https://registry.npmjs.org/${encodeURIComponent(name)}`, accept: 'application/vnd.npm.install-v1+json',
    versions: text => Object.entries(JSON.parse(text).versions).filter(([, value]) => !value.deprecated).map(([version]) => version),
  };
  if (ecosystem === 'maven' && mavenPublic.has(name)) return { url: mavenEndpoint(name), accept: 'application/xml', versions: mavenVersions };
  if (ecosystem === 'nuget' && nugetPublic.has(name.toLowerCase())) return {
    url: `https://api.nuget.org/v3-flatcontainer/${name.toLowerCase()}/index.json`, versions: text => JSON.parse(text).versions,
  };
  if (ecosystem !== 'toolchain') return null;
  if (name === 'node') return { url: 'https://nodejs.org/dist/index.json', versions: text => JSON.parse(text).map(row => row.version.replace(/^v/, '')) };
  if (name === 'gradle') return { url: 'https://services.gradle.org/versions/all', versions: text => JSON.parse(text).filter(row => !row.snapshot && !row.nightly && !row.broken).map(row => row.version) };
  if (name === 'dotnet-sdk' || name === 'dotnet-runtime') return {
    url: 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json',
    versions: text => JSON.parse(text)['releases-index'].map(row => row[name === 'dotnet-sdk' ? 'latest-sdk' : 'latest-runtime']),
  };
  if (name === 'r8') return { url: mavenEndpoint('com.android.tools:r8'), accept: 'application/xml', versions: mavenVersions };
  if (name === 'jdk' && ['windows', 'linux'].includes(variant) && numericVersion(row.current)?.[0] === 21) return {
    url: `https://api.adoptium.net/v3/assets/latest/21/hotspot?architecture=x64&image_type=jdk&os=${variant}&vendor=eclipse`,
    versions: text => JSON.parse(text).map(row => row.version.semver), coverage: 'current JDK feature line only',
  };
  if (name === 'gitleaks' || name === 'opengrep') {
    const repository = name === 'gitleaks' ? 'gitleaks/gitleaks' : 'opengrep/opengrep';
    return { url: `https://api.github.com/repos/${repository}/releases?per_page=30`,
      versions: text => JSON.parse(text).filter(row => !row.draft && !row.prerelease).map(row => row.tag_name.replace(/^v/, '')),
      coverage: 'recent 30 releases' };
  }
  return null;
}

/** Read only checked-in declarations; online mode performs a bounded anonymous
 * GET of version metadata for reviewed public package names. No package manager
 * is invoked, no registry credentials/config are read and no files are changed. */
export async function dependencyReport(root, { online = false } = {}) {
  const dependencies = await inventory(root);
  const downloaded = new Map();
  async function inspect(row) {
    if (online !== true) return { status: 'offline' };
    if (!row.current || row.managedBy) return { status: 'managed' };
    if (!numericVersion(row.current)) return { status: 'manual-review' };
    const lookup = lookupFor(row);
    if (!lookup) return { status: 'manual-lookup' };
    const { url, accept, versions, coverage } = lookup;
    const registry = new URL(url).hostname;
    try {
      if (!downloaded.has(url)) downloaded.set(url, boundedMetadata(url, accept));
      const found = versions(await downloaded.get(url));
      if (!Array.isArray(found) || !found.some(version => numericVersion(version))) throw Error('No stable version metadata');
      return { ...candidates(row.current, found), registry, ...(coverage ? { coverage } : {}) };
    } catch { return { status: 'unavailable', registry }; }
  }
  // Avoid a request burst. Each registry read has its own hard deadline and byte
  // ceiling; sharing identical metadata also avoids per-alias/repeated queries.
  for (let start = 0; start < dependencies.length; start += 6) {
    await Promise.all(dependencies.slice(start, start + 6).map(async row => { row.update = await inspect(row); }));
  }
  const summary = Object.create(null);
  for (const row of dependencies) summary[row.update.status] = (summary[row.update.status] ?? 0) + 1;
  return { schema: 1, online: online === true,
    policy: 'Same-major and newer-major releases are candidates for review. Coordinated pins require their existing lock and verification procedures.',
    summary, migrationRequired: dependencies.filter(row => row.review === 'migration').map(row => row.name), dependencies };
}
