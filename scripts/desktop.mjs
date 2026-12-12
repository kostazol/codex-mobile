import { readFile, writeFile, mkdir, rename, cp } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import os from 'node:os';
import { stageServerRuntime } from './server-package.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';
import { root, toolsRoot, win, run, exists } from './bootstrap.mjs';
import { pinnedDotnet as desktopDotnet, dotnetEnvironment as desktopEnvironment, bootstrapDotnet as bootstrapDesktop } from './dotnet-sdk.mjs';
export { desktopDotnet, desktopEnvironment, bootstrapDesktop };
const project = path.join(root, 'apps/desktop');
export async function desktopCli(args) {
  const descriptor = JSON.parse(await readFile(path.join(root, '.local/dotnet-windows-tray/preview-launch.json'), 'utf8'));
  if (!descriptor.cli || !await exists(descriptor.cli)) throw Error('Prepare the current C# tray package with desktop-prepare first.');
  run(descriptor.cli, args.includes('--settings') ? args : ['--settings', descriptor.settings, ...args]);
}
export async function desktopCommand(command) {
  const dotnet = await desktopDotnet(), env = desktopEnvironment(dotnet);
  await mkdir(path.join(toolsRoot, 'dotnet-home'), { recursive: true });
  if (command === 'doctor') { const lock = JSON.parse(await readFile(path.join(root, 'scripts/desktop-tools.lock.json'), 'utf8')); console.log(`Pinned .NET ${lock.version} available; desktop acceptance remains local.`); return; }
  if (command === 'lock') {
    for (const [file, rid] of [
      ['windows/CodexMobile.Bridge.csproj', ['--runtime', 'win-x64']],
      ['windows-tests/BridgeWindow.Tests.csproj', ['--runtime', 'win-x64']],
      ['cli/CodexMobile.Bridge.Cli.csproj', []], ['tests/CodexMobile.Host.Tests.csproj', []]
    ])
      run(dotnet, ['restore', file, ...rid, '--force-evaluate', '-p:RestoreLockedMode=false'], { cwd: project, env });
    return;
  }
  if (command === 'test') {
    run(dotnet, ['run', '--project', 'tests/CodexMobile.Host.Tests.csproj', '--configuration', 'Release'], { cwd: project, env }); return;
  }
  if (command === 'build') {
    for (const file of ['windows/CodexMobile.Bridge.csproj', 'cli/CodexMobile.Bridge.Cli.csproj'])
      run(dotnet, ['publish', file, '--configuration', 'Release', '--runtime', 'win-x64', '--self-contained', 'false', '--output', path.join(root, 'artifacts/windows-host/app')], { cwd: project, env }); return;
  }
  throw Error('Use desktop-build or desktop-test.');
}

export async function prepareDesktopPreview({ workspace = root, runCommand = run } = {}) {
  if (!win) throw Error('The tray preview runs on Windows only; portable host tests also run on Linux.');
  const home = path.join(workspace, '.local/dotnet-windows-tray');
  const release = path.join(home, 'releases', randomUUID());
  const protectedDirectories = [path.join(workspace, '.local/bff'), path.join(workspace, '.local/windows-tray/preview-state'), path.join(workspace, '.local/dotnet-preview/state')];
  for (const target of [home, release, path.join(home, 'preview-launch.json')]) await assertReleasePath(target, protectedDirectories);
  await assertReleaseTree(path.join(workspace, 'artifacts/windows-host/app'));
  const config = JSON.parse(await readFile(path.join(workspace, '.local/server.config.json'), 'utf8'));
  const executable = config.sessionServerPath || config.codexPath;
  if (typeof executable !== 'string' || !path.isAbsolute(executable) || !await exists(executable)) throw Error('An audited absolute Codex executable is required.');
  await mkdir(home, { recursive: true });
  const owner = spawnSync('whoami', ['/user', '/fo', 'csv', '/nh'], { encoding: 'utf8', windowsHide: true }).stdout?.match(/S-1-5-[\d-]+/)?.[0];
  if (!owner) throw Error('Cannot determine the private preview owner.');
  runCommand('icacls', [home, '/inheritance:r', '/grant:r', `*${owner}:(OI)(CI)F`, '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F'], { stdio: 'pipe' });
  await cp(path.join(workspace, 'artifacts/windows-host/app'), path.join(release, 'app'), { recursive: true });
  await stageServerRuntime(path.join(release, 'runtime'));
  const { pushConfigPath } = await import('./push-config.mjs');
  const push = JSON.parse(await readFile(await pushConfigPath(workspace), 'utf8'));
  const settings = { schema: 2, preview: true, profileId: 'dotnet-preview', port: 8792,
    stateDirectory: path.join(home, 'preview-state'), runtimeDirectory: path.join(release, 'runtime'),
    protectedStateDirectory: path.join(workspace, '.local/bff'), protectedPort: 8787,
    protectedStateDirectories: [path.join(workspace, '.local/windows-tray/preview-state'), path.join(workspace, '.local/dotnet-preview/state')],
    nativeEnabled: true, startDaemon: true, pushRelay: push.relayOrigin || null,
    codexExecutable: executable, codexHome: process.env.CODEX_HOME || path.join(os.homedir(), '.codex') };
  const settingsFile = path.join(release, 'preview.json'); await writeFile(settingsFile, JSON.stringify(settings, null, 2), { flag: 'wx', mode: 0o600 });
  const launch = { executable: path.join(release, 'app/CodexMobileBridge.exe'), cli: path.join(release, 'app/CodexMobileBridge.Cli.exe'), settings: settingsFile };
  await assertReleasePath(path.join(home, 'preview-launch.json'), protectedDirectories);
  await writeFile(path.join(home, 'preview-launch.json'), JSON.stringify(launch, null, 2), { mode: 0o600 });
  console.log('Isolated C# preview prepared. Port 8792; existing 8787/8789 state, server, proxy and startup were not changed.');
  return launch;
}
