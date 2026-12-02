import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, readFile, writeFile, rm } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { tmpdir } from 'node:os';
import { pinnedDotnet, dotnetEnvironment } from '../scripts/dotnet-sdk.mjs';
import { root, win } from '../scripts/bootstrap.mjs';

test('the SDK launcher suppresses persistent PATH setup even if the parent enables it', () => {
  const module = new URL('../scripts/dotnet-sdk.mjs', import.meta.url).href;
  const child = spawnSync(process.execPath, ['--input-type=module', '-e',
    `const { dotnetEnvironment } = await import(${JSON.stringify(module)}); console.log(dotnetEnvironment().DOTNET_ADD_GLOBAL_TOOLS_TO_PATH);`],
    { cwd: root, env: { ...process.env, DOTNET_ADD_GLOBAL_TOOLS_TO_PATH: '1' }, encoding: 'utf8', windowsHide: true });
  assert.equal(child.status, 0, child.stderr);
  assert.equal(child.stdout.trim(), '0');
});

test('a stale managed SDK cannot redirect framework dependent children away from the selected global SDK', { timeout: 90000 }, async () => {
  const directory = await mkdtemp(path.join(tmpdir(), 'dotnet-selection-'));
  try {
    const dotnet = await pinnedDotnet(), lock = JSON.parse(await readFile(path.join(root, 'scripts/desktop-tools.lock.json'), 'utf8'));
    assert.ok(path.isAbsolute(dotnet), 'The canonical build SDK is available as an absolute executable');
    const project = path.join(directory, 'Probe.csproj'), output = path.join(directory, 'output');
    await writeFile(project, `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><RuntimeFrameworkVersion>${lock.runtimeVersion}</RuntimeFrameworkVersion></PropertyGroup></Project>`);
    await writeFile(path.join(directory, 'Program.cs'), 'System.Console.WriteLine(System.Environment.Version);');
    const built = spawnSync(dotnet, ['publish', project, '--configuration', 'Release', '--self-contained', 'false', '--configfile', path.join(root, 'NuGet.Config'), '--output', output],
      { cwd: root, env: dotnetEnvironment(dotnet), encoding: 'utf8', windowsHide: true, timeout: 60000 });
    assert.equal(built.status, 0, 'The owned FDD probe must build before the SDK fallback check');
    const tools = path.join(directory, 'tools'), stale = path.join(tools, 'dotnet', win ? 'dotnet.exe' : 'dotnet');
    await mkdir(path.dirname(stale), { recursive: true }); await writeFile(stale, 'Synthetic old SDK probe; never executed');
    const module = new URL('../scripts/dotnet-sdk.mjs', import.meta.url).href;
    const script = path.join(directory, 'fallback.mjs');
    await writeFile(script, `import cp from 'node:child_process';
import {syncBuiltinESMExports} from 'node:module';
import path from 'node:path';
const original=cp.spawnSync;
cp.spawnSync=(exe,args,options)=>exe===${JSON.stringify(stale)}?{status:0,stdout:'10.0.401\\n',stderr:''}:original(exe,args,options);
syncBuiltinESMExports();
const {pinnedDotnet,dotnetEnvironment}=await import(${JSON.stringify(module)});
const selected=await pinnedDotnet();
const environment=dotnetEnvironment(selected);
const child=original(${JSON.stringify(path.join(output, win ? 'Probe.exe' : 'Probe'))},[],{env:environment,encoding:'utf8',windowsHide:true,timeout:10000});
console.log(JSON.stringify({selected,childCode:child.status,version:child.stdout.trim(),runtimeRoot:environment.DOTNET_ROOT}));
`);
    const result = spawnSync(process.execPath, [script], { cwd: root, env: { ...process.env, CODEX_MOBILE_TOOLS: tools, PATH: path.dirname(dotnet) + path.delimiter + process.env.PATH }, encoding: 'utf8', windowsHide: true, timeout: 30000 });
    assert.equal(result.status, 0, 'The selection helper must execute before asserting host startup');
    const report = JSON.parse(result.stdout.trim());
    assert.equal(report.childCode, 0, 'A real framework-dependent child must start with the selected SDK runtime');
    assert.equal(report.version, lock.runtimeVersion); assert.equal(path.resolve(report.runtimeRoot), path.dirname(dotnet));
    assert.equal(path.resolve(report.selected), dotnet);
  } finally { await rm(directory, { recursive: true, force: true }); }
});
