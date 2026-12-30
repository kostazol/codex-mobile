import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { mkdtemp, rm, readdir, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { spawnSync } from 'node:child_process';
import { stageServerRuntime } from '../scripts/server-package.mjs';
import { pinnedDotnet, dotnetEnvironment } from '../scripts/dotnet-sdk.mjs';
import { root } from '../scripts/bootstrap.mjs';

// Package publication, SDK discovery and cleanup also use the outer budget.
test('the C# packaged server preserves hosted stop private shutdown and parent-loss recovery without Node', { timeout: 150000 }, async () => {
  const temporary = await mkdtemp(path.join(tmpdir(), 'codex-csharp-host-'));
  try {
    const runtime = path.join(temporary, 'runtime'); await stageServerRuntime(runtime);
    const files = await readdir(runtime); assert.ok(files.includes('CodexMobile.Server.dll'));
    assert.ok(!files.some(name => /^(node(?:\.exe)?|node_modules|dist|package(?:-lock)?\.json)$/.test(name)));
    const dotnet = await pinnedDotnet();
    const result = spawnSync(dotnet, ['run', '--project', 'apps/desktop/tests/CodexMobile.Host.Tests.csproj', '-c', 'Release', '--artifacts-path', path.join(temporary, 'host-build'), '--', '--runtime-only', runtime],
      { cwd: root, env: dotnetEnvironment(dotnet), encoding: 'utf8', windowsHide: true, timeout: 70000 });
    if (result.status !== 0) await writeFile(path.join(root, '.local/csharp-hosted-runtime-failure.log'), (result.stdout || '') + '\n' + (result.stderr || ''));
    assert.equal(result.status, 0, 'C# hosted runtime failed; inspect the local synthetic runner diagnostics.');
    for (const mode of ['stop', 'http', 'parent-loss', 'production', 'port-change']) assert.ok(result.stdout.split(/\r?\n/).includes('PASS C# owned runtime ' + mode + ' preserves state and releases its lease'));
    if (process.platform === 'win32') assert.ok(result.stdout.split(/\r?\n/).includes('PASS local Windows Bridge lists and revokes real isolated devices while Codex is waiting'));
    assert.doesNotMatch(result.stdout, /Desktop host: \d+ behavioral checks passed/);
  } finally { await rm(temporary, { recursive: true, force: true }); }
});
