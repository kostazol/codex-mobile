import { copyFile, mkdir, mkdtemp, readdir, readFile, rename, rm, stat, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { digest, exists, root, run, win } from '../bootstrap.mjs';
import { dotnetEnvironment, pinnedDotnet } from '../dotnet-sdk.mjs';
import { assertReleasePath, assertReleaseTree } from '../release-paths.mjs';
import { bridgeAppServerCompatibility, bridgeSetupBuildReceipt, bridgeSetupName, isBridgeReleaseTag, readAppServerCompatibility } from '../delivery-bridge.mjs';
import { featureSourceDigest } from '../feature-inventory.mjs';
import { git, stable } from '../impact-util.mjs';
import { pushConfigPath } from '../push-config.mjs';
import { readDeliveryConfig } from '../delivery-config.mjs';

const sources = path.dirname(fileURLToPath(import.meta.url));
const runtime = 'win-x64';
const requiredScripts = ['install.ps1', 'desktop.ps1', 'firewall.ps1', 'prerequisites.ps1', 'shutdown.ps1', 'app-server-cache.ps1', 'update.ps1'];
const outputRoot = path.join(root, 'artifacts/windows-installer');
const executableName = bridgeSetupName;
const applications = [
  ['apps/desktop/windows/CodexMobile.Bridge.csproj', 'app', 'CodexMobileBridge'],
  ['apps/desktop/cli/CodexMobile.Bridge.Cli.csproj', 'app', 'CodexMobileBridge.Cli'],
  ['scripts/windows-installer/launcher/SharedDesktopLauncher.csproj', 'shared-launcher', 'SharedDesktopLauncher'],
  ['scripts/windows-installer/inspector/CodexMobileSetupInspector.csproj', 'setup-inspector', 'CodexMobileSetupInspector'],
  ['server/CodexMobile.Server/CodexMobile.Server.csproj', 'runtime', 'CodexMobile.Server'],
];

export function windowsInstallerArguments(args) {
  if (!args.length) return {};
  if (args.length === 2 && args[0] === '--version') return { version: args[1] };
  throw Error('Use windows-installer [--version <Bridge version>].');
}

export async function buildWindowsInstaller({ version } = {}) {
  if (!win || process.arch !== 'x64') throw Error('Build Codex Mobile Setup on Windows x64.');
  if (version === undefined) {
    const gradle = await readFile(path.join(root, 'apps/android/app/build.gradle.kts'), 'utf8');
    const productVersion = /^\s*versionName = "([0-9]+\.[0-9]+\.[0-9]+)"\s*$/m.exec(gradle)?.[1];
    if (!productVersion) throw Error('Provide the Bridge release version.');
    version = productVersion;
  }
  if (typeof version !== 'string' || !isBridgeReleaseTag(`v${version}`))
    throw Error('Invalid Bridge release version.');
  const [release, preview = '0'] = version.split('-preview.');
  // The numeric Windows resource uses 16-bit fields. Product version retains the complete release identifier.
  const fileVersion = [...release.split('.'), preview].map(part => Math.min(Number(part), 65535)).join('.');
  for (const script of requiredScripts) if (!await exists(path.join(sources, script))) throw Error(`Missing installer script ${script}.`);
  const windows = process.env.SystemRoot || 'C:\\Windows';
  const framework = path.join(windows, 'Microsoft.NET/Framework64/v4.0.30319');
  const compiler = path.join(framework, 'csc.exe');
  if (!await exists(compiler)) throw Error('The Windows .NET Framework 4.x compiler is required to build Setup.');
  const dotnet = await pinnedDotnet();
  const env = dotnetEnvironment(dotnet);
  const delivery = await readDeliveryConfig(root);
  const appServer = await readAppServerCompatibility(root);
  const updateChannel = delivery.repository ? { schema: 1, repository: delivery.repository, private: delivery.private } : null;
  const source = git(root, ['rev-parse', 'HEAD']).trim();
  const sourceSha256 = await featureSourceDigest(root);
  const sourceClean = !git(root, ['status', '--porcelain', '--untracked-files=all']).trim();
  await assertReleasePath(outputRoot);
  await mkdir(outputRoot, { recursive: true });
  const build = await mkdtemp(path.join(outputRoot, 'build-'));
  const destination = path.join(outputRoot, path.basename(build).replace(/^build-/, 'setup-'));
  const artifactsPath = path.join(build, 'dotnet');
  const sourcePathMap = `${root}=/_`;
  // The installed launcher can stay online across Setup releases when its files match.
  // Map the random artifacts directory before its enclosing source directory.
  const pathMapPrefix = directory => directory.replace(/[,=]/g, '$&$&');
  const launcherPathMap = `${pathMapPrefix(artifactsPath)}=/_/setup-build,${pathMapPrefix(root)}=/_`
    .replace(/[%,;]/g, character => `%${character.charCodeAt(0).toString(16)}`);
  const publish = (project, output, pathMap) => run(dotnet, ['publish', project, '-c', 'Release', '--runtime', runtime,
    '--self-contained', 'false', '--artifacts-path', artifactsPath, '--output', output,
    `-p:PathMap=${pathMap}`, '-p:EnableSourceLink=false', '-p:EnableSourceControlManagerQueries=false'], { env });
  try {
    const payload = path.join(build, 'payload');
    const zip = path.join(build, 'payload.zip');
    const output = path.join(build, 'output');
    await mkdir(payload, { recursive: true });
    await mkdir(output);
    for (const script of requiredScripts) await copyFile(path.join(sources, script), path.join(payload, script));
    await copyFile(await pushConfigPath(root), path.join(payload, 'push-public.json'));
    const ownerPushConfigured = Object.values(JSON.parse((await readFile(path.join(payload, 'push-public.json'), 'utf8'))
      .replace(/^\uFEFF/, ''))).some(value => value !== '');
    if (updateChannel?.private === false && ownerPushConfigured) throw Error('Public Bridge Setup cannot bundle an owner Push configuration.');
    await copyFile(path.join(root, 'docs/windows-installer.md'), path.join(payload, 'README.md'));
    // The CLI starts the tray by its sibling executable path, as in desktop-build.
    for (const [project, directory, name] of applications) {
      const output = path.join(payload, directory);
      publish(project, output, directory === 'shared-launcher' ? launcherPathMap : sourcePathMap);
      const config = JSON.parse(await readFile(path.join(output, `${name}.runtimeconfig.json`), 'utf8')).runtimeOptions;
      if (!await exists(path.join(output, `${name}.exe`)) || config?.includedFrameworks ||
          !(config?.framework || config?.frameworks?.length)) {
        throw Error(`${name} did not publish as a framework-dependent Windows application.`);
      }
    }
    const russian = await stat(path.join(payload, 'app/ru/CodexMobileBridge.resources.dll'));
    if (!russian.isFile() || russian.size === 0) throw Error('Windows Bridge Russian resources were not published.');
    if (!/^1\r?\n?$/.test(await readFile(path.join(payload, 'app/add-phone.version'), 'utf8'))) {
      throw Error('The Windows Bridge did not publish the supported Add phone marker.');
    }
    await writeFile(path.join(payload, 'app/bridge-release.version'), `${version}\n`, { flag: 'wx' });
    await writeFile(path.join(payload, 'app', bridgeAppServerCompatibility), stable(appServer) + '\n', { flag: 'wx' });
    if (updateChannel) await writeFile(path.join(payload, 'app/bridge-update-channel.json'), stable(updateChannel) + '\n', { flag: 'wx' });
    await assertReleaseTree(payload);
    const tar = path.join(windows, 'System32/tar.exe');
    run(tar, ['-acf', zip, '-C', payload, ...await readdir(payload)]);
    const executable = path.join(output, executableName);
    const versionSource = path.join(build, 'SetupVersion.cs');
    await writeFile(versionSource, `using System.Reflection;\n[assembly: AssemblyFileVersion("${fileVersion}")]\n[assembly: AssemblyInformationalVersion("${version}")]\n`, { flag: 'wx' });
    run(compiler, ['/nologo', '/target:exe', '/platform:x64', '/optimize+', '/warnaserror+', '/codepage:65001', `/out:${executable}`,
      `/reference:${path.join(framework, 'System.IO.Compression.dll')}`, `/reference:${path.join(framework, 'System.IO.Compression.FileSystem.dll')}`,
      `/reference:${path.join(framework, 'System.Drawing.dll')}`, `/reference:${path.join(framework, 'System.Windows.Forms.dll')}`,
      `/win32manifest:${path.join(sources, 'bootstrap/app.manifest')}`,
      `/win32icon:${path.join(root, 'apps/desktop/windows/Assets/codex-mobile.ico')}`,
      `/resource:${zip},CodexMobileSetup.Payload.zip`, path.join(sources, 'bootstrap/Program.cs'), versionSource]);
    if ((await readdir(output)).length !== 1 || !await exists(executable)) throw Error('Setup compilation did not produce one executable.');
    const powershell = path.join(windows, 'System32/WindowsPowerShell/v1.0/powershell.exe');
    const properties = JSON.parse(run(powershell, ['-NoProfile', '-NonInteractive', '-Command',
      '$v = [Diagnostics.FileVersionInfo]::GetVersionInfo($env:CODEX_MOBILE_SETUP_PATH); ' +
      '@{ file = $v.FileVersion; product = $v.ProductVersion } | ConvertTo-Json -Compress'], {
      env: { ...env, CODEX_MOBILE_SETUP_PATH: executable }, stdio: ['ignore', 'pipe', 'inherit'], encoding: 'utf8',
    }).stdout);
    if (properties.file !== fileVersion || properties.product !== version) throw Error('Setup version properties did not match the Bridge release.');
    const sha256 = await digest(executable);
    const sizeBytes = (await stat(executable)).size;
    run(executable, ['-ValidateOnly'], { env });
    if (await digest(executable) !== sha256) throw Error('Setup changed during validation.');
    const exactSource = sourceClean && !git(root, ['status', '--porcelain', '--untracked-files=all']).trim()
      && git(root, ['rev-parse', 'HEAD']).trim() === source && await featureSourceDigest(root) === sourceSha256;
    await writeFile(`${executable}.sha256`, `${sha256}  ${executableName}\n`, { flag: 'wx' });
    await writeFile(path.join(output, bridgeSetupBuildReceipt), stable({ schema: 1, kind: 'codex-mobile-bridge-setup-build',
      platform: runtime, source, sourceSha256, sourceClean: exactSource, setupValidated: true, version, name: executableName, sha256, sizeBytes,
      updateChannel, appServer, ownerPushConfigured, sourcePathsNormalized: true }), { flag: 'wx' });
    await assertReleasePath(destination);
    await rename(output, destination);
    const result = { executable: path.join(destination, executableName), sha256, buildReceipt: path.join(destination, bridgeSetupBuildReceipt) };
    console.log(`Setup: ${result.executable}\nSHA-256: ${sha256}\nBuild receipt: ${result.buildReceipt}`);
    return result;
  } finally {
    await assertReleasePath(build);
    await rm(build, { recursive: true, force: true });
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  await buildWindowsInstaller(windowsInstallerArguments(process.argv.slice(2)));
}
