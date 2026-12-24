import { readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import path from 'node:path';

export const dotnetServicingSource = 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json';
const components = ['Microsoft.NETCore.App', 'Microsoft.AspNetCore.App'];
export const bundledDotnetTargets = Object.freeze(['win-x64', 'linux-x64', 'osx-arm64']);
const stable = value => typeof value === 'string' && /^10\.0\.\d+$/.test(value);
const failure = () => Error('Security .NET servicing or bundled runtime evidence is incomplete or outdated.');
const day = value => typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)
  && Number.isFinite(Date.parse(value)) && new Date(value).toISOString().slice(0, 10) === value;

/** Current vendor servicing, separately from NuGet PackageReference advisories. */
export function reviewDotnetServicing(metadata, lock, now = Date.now()) {
  if (!Number.isFinite(now) || metadata?.['channel-version'] !== '10.0' || metadata['release-type'] !== 'lts'
      || !['active', 'maintenance'].includes(metadata['support-phase']) || !day(metadata['eol-date'])
      || Date.parse(metadata['eol-date'] + 'T23:59:59.999Z') <= now || !day(metadata['latest-release-date'])
      || Date.parse(metadata['latest-release-date']) > now || !stable(lock?.version) || !stable(lock.runtimeVersion)
      || metadata['latest-sdk'] !== lock.version || metadata['latest-runtime'] !== lock.runtimeVersion
      || metadata['latest-release'] !== lock.runtimeVersion || !Array.isArray(metadata.releases)) throw failure();
  const release = metadata.releases.find(row => row?.['release-version'] === metadata['latest-release']);
  if (!release || release['release-date'] !== metadata['latest-release-date'] || typeof release.security !== 'boolean'
      || metadata['latest-release-security'] !== release.security || (release.sdks !== undefined && !Array.isArray(release.sdks))
      || release.runtime?.version !== lock.runtimeVersion || release['aspnetcore-runtime']?.version !== lock.runtimeVersion) throw failure();
  const sdk = [release.sdk, ...(release.sdks ?? [])].find(row => row?.version === lock.version);
  if (sdk?.['runtime-version'] !== lock.runtimeVersion || !Array.isArray(sdk.files)) throw failure();
  for (const [name, rid, suffix] of [['windows', 'win-x64', 'zip'], ['linux', 'linux-x64', 'tar.gz']]) {
    const url = `https://builds.dotnet.microsoft.com/dotnet/Sdk/${lock.version}/dotnet-sdk-${lock.version}-${rid}.${suffix}`;
    const file = sdk.files.find(row => row?.rid === rid && row.url === url);
    if (!file || !/^[a-f0-9]{128}$/.test(file.hash) || lock[name]?.algorithm !== 'sha512'
        || lock[name].url !== url || lock[name].checksum !== file.hash) throw failure();
  }
  return { provider: 'Microsoft .NET release metadata', source: dotnetServicingSource, sdkVersion: lock.version, runtimeVersion: lock.runtimeVersion,
    supportPhase: metadata['support-phase'], eolDate: metadata['eol-date'], latestReleaseDate: metadata['latest-release-date'],
    securityRelease: release.security, archivesChecked: 2, components: [...components], findings: [] };
}

export async function auditDotnetServicing(tree, { request = fetch, now = Date.now() } = {}) {
  try {
    const lock = JSON.parse(await readFile(path.join(tree, 'scripts/desktop-tools.lock.json'), 'utf8'));
    const projectSdk = JSON.parse(await readFile(path.join(tree, 'global.json'), 'utf8'));
    if (projectSdk.sdk?.version !== lock.version || projectSdk.sdk.rollForward !== 'disable' || projectSdk.sdk.allowPrerelease !== false) throw failure();
    const response = await request(dotnetServicingSource, { redirect: 'error', signal: AbortSignal.timeout(20000), headers: { 'cache-control': 'no-cache' } });
    if (response.status !== 200 || response.redirected || !/^application\/json(?:\s*;|$)/i.test(response.headers.get('content-type') || '')) throw failure();
    const reader = response.body?.getReader(); if (!reader) throw failure();
    const parts = []; let size = 0;
    try {
      for (;;) {
        const { done, value } = await reader.read(); if (done) break;
        size += value.byteLength; if (size > 8 * 1024 * 1024) throw failure(); parts.push(value);
      }
    } finally { await reader.cancel().catch(() => {}); reader.releaseLock(); }
    const bytes = Buffer.concat(parts);
    const metadata = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
    return { ...reviewDotnetServicing(metadata, lock, now), metadataSha256: createHash('sha256').update(bytes).digest('hex') };
  } catch { throw failure(); }
}

/** Validate what publish actually included, not just the SDK chosen for build. */
export function reviewBundledDotnetRuntime(config, deps, lock, runtime) {
  const frameworks = config?.runtimeOptions?.includedFrameworks;
  const libraries = deps?.libraries;
  if (!bundledDotnetTargets.includes(runtime) || !stable(lock?.version) || !stable(lock.runtimeVersion)
      || config?.runtimeOptions?.framework !== undefined || config?.runtimeOptions?.frameworks !== undefined
      || !Array.isArray(frameworks) || frameworks.length !== components.length
      || !libraries || Array.isArray(libraries) || typeof deps.runtimeTarget?.name !== 'string'
      || !deps.runtimeTarget.name.endsWith('/' + runtime) || !deps.targets?.[deps.runtimeTarget.name]) throw failure();
  for (const name of components) if (frameworks.filter(row => row?.name === name && row.version === lock.runtimeVersion).length !== 1) throw failure();
  const packs = Object.keys(libraries).filter(name => name.startsWith('runtimepack.'));
  if (packs.length !== components.length) throw failure();
  for (const name of components) {
    const key = `runtimepack.${name}.Runtime.${runtime}/${lock.runtimeVersion}`;
    if (!packs.includes(key) || libraries[key].type !== 'runtimepack' || !deps.targets[deps.runtimeTarget.name][key]) throw failure();
  }
  return { schema: 1, sdkVersion: lock.version, runtimeVersion: lock.runtimeVersion, target: runtime,
    components: [...components], policySha256: createHash('sha256').update(JSON.stringify(lock)).digest('hex') };
}

export async function inspectBundledDotnetRuntime(directory, lock, runtime) {
  try {
    const config = JSON.parse(await readFile(path.join(directory, 'CodexMobile.Server.runtimeconfig.json'), 'utf8'));
    const deps = JSON.parse(await readFile(path.join(directory, 'CodexMobile.Server.deps.json'), 'utf8'));
    return reviewBundledDotnetRuntime(config, deps, lock, runtime);
  } catch { throw failure(); }
}
