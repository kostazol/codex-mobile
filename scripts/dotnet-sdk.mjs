import { readFile, writeFile, mkdir, rename } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { root, toolsRoot, win, run, exists, download } from './bootstrap.mjs';

const sdkRoot = path.join(toolsRoot, 'dotnet');
export const dotnetEnvironment = executable => ({ ...process.env,
  ...(executable && path.isAbsolute(executable) ? { DOTNET_ROOT: path.dirname(executable), DOTNET_ROOT_X64: path.dirname(executable) } : {}),
  DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1', DOTNET_ADD_GLOBAL_TOOLS_TO_PATH: '0',
  DOTNET_CLI_HOME: path.join(toolsRoot, 'dotnet-home'), NUGET_PACKAGES: path.join(toolsRoot, 'nuget-cache') });
export async function pinnedDotnet() {
  const lock = JSON.parse(await readFile(path.join(root, 'scripts/desktop-tools.lock.json'), 'utf8'));
  const managed = path.join(sdkRoot, win ? 'dotnet.exe' : 'dotnet');
  for (const executable of [managed, 'dotnet']) {
    if (executable === managed && !await exists(managed)) continue;
    const env = dotnetEnvironment(executable);
    const result = spawnSync(executable, ['--version'], { cwd: root, env, encoding: 'utf8', windowsHide: true, timeout: 15000 });
    if (result.status !== 0 || result.stdout.trim() !== lock.version) continue;
    if (path.isAbsolute(executable)) return executable;
    // Resolve the selected global SDK's real host, so an unrelated old managed
    // directory cannot redirect FDD apphosts. Keep the supported global fallback.
    const listing = spawnSync(executable, ['--list-sdks'], { cwd: root, env, encoding: 'utf8', windowsHide: true, timeout: 15000 });
    if (listing.status !== 0) continue;
    const line = (listing.stdout || '').split(/\r?\n/).find(value => value.startsWith(lock.version + ' [') && value.endsWith(']'));
    const location = line?.slice(lock.version.length + 2, -1);
    if (!location || !path.isAbsolute(location) || path.basename(location).toLowerCase() !== 'sdk') continue;
    const selected = path.join(path.dirname(location), win ? 'dotnet.exe' : 'dotnet');
    if (await exists(selected)) return selected;
  }
  throw Error(`Pinned .NET SDK ${lock.version} missing. Run bootstrap --desktop.`);
}
export async function bootstrapDotnet() {
  try { await pinnedDotnet(); return; } catch {}
  if (process.arch !== 'x64' || !['win32', 'linux'].includes(process.platform)) throw Error('.NET tool bootstrap supports Windows/Linux x64 only.');
  if (await exists(sdkRoot)) throw Error('Refusing to replace an existing managed .NET SDK; inspect it explicitly.');
  const lock = JSON.parse(await readFile(path.join(root, 'scripts/desktop-tools.lock.json'), 'utf8'));
  const archive = await download(lock[win ? 'windows' : 'linux']);
  const stage = path.join(toolsRoot, 'stage-dotnet-' + randomUUID());
  await mkdir(stage, { recursive: true });
  run('tar', ['-xf', archive, '-C', stage]);
  if (!await exists(path.join(stage, 'sdk', lock.version))) throw Error('Pinned .NET archive has an unexpected layout.');
  await writeFile(path.join(stage, '.codex-mobile-integrity.json'), JSON.stringify(lock), { mode: 0o600 });
  await rename(stage, sdkRoot);
  await pinnedDotnet();
}
