import { mkdir, readdir, mkdtemp, rm, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { tmpdir } from 'node:os';
import { root, run, exists, win } from './bootstrap.mjs';
import { pinnedDotnet, dotnetEnvironment } from './dotnet-sdk.mjs';
import { assertReleasePath } from './release-paths.mjs';
import { bundledDotnetTargets, inspectBundledDotnetRuntime } from './security-dotnet-runtime.mjs';

/** The same C# server used by console and platform hosts. RID packages include .NET by default. */
export async function stageServerRuntime(directory, { runtime = null, selfContained = runtime !== null } = {}) {
  if (runtime !== null && !bundledDotnetTargets.includes(runtime)) throw Error('Unsupported server runtime.');
  if (!path.isAbsolute(directory)) throw Error('Server release directory must be absolute.');
  await assertReleasePath(directory);
  await mkdir(directory, { recursive: true });
  if ((await readdir(directory)).length) throw Error('Refusing to overwrite an existing server release.');
  const build = await mkdtemp(path.join(tmpdir(), 'codex-server-build-'));
  try {
    const dotnet = await pinnedDotnet();
    run(dotnet, ['publish', 'server/CodexMobile.Server/CodexMobile.Server.csproj', '-c', 'Release',
      ...(runtime ? ['--runtime', runtime] : []), '--self-contained', String(selfContained),
      ...(runtime === 'osx-arm64' ? ['-p:DebugType=None', '-p:DebugSymbols=false'] : []),
      '--artifacts-path', build, '--output', directory], { cwd: root, env: dotnetEnvironment(dotnet) });
  } finally { await rm(build, { recursive: true, force: true }); }
  const executable = path.join(directory, (runtime ? runtime === 'win-x64' : win) ? 'CodexMobile.Server.exe' : 'CodexMobile.Server');
  if (!await exists(executable) || !await exists(path.join(directory, 'CodexMobile.Server.runtimeconfig.json'))) throw Error('Incomplete C# server release.');
  for (const file of ['node.exe', 'node', 'node_modules', 'dist', 'package.json'])
    if (await exists(path.join(directory, file))) throw Error('C# server release must not contain a Node backend.');
  if (selfContained) {
    const lock = JSON.parse(await readFile(path.join(root, 'scripts/desktop-tools.lock.json'), 'utf8'));
    const components = await inspectBundledDotnetRuntime(directory, lock, runtime);
    await writeFile(path.join(directory, 'runtime-components.json'), JSON.stringify(components, null, 2) + '\n', { flag: 'wx', mode: 0o600 });
  }
  return executable;
}
