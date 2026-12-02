import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, writeFile, readFile, readdir, symlink, rm, stat } from 'node:fs/promises';
import path from 'node:path';
import { tmpdir } from 'node:os';
import { prepareDesktopPreview } from '../scripts/desktop.mjs';
import { stageServerRuntime } from '../scripts/server-package.mjs';
import { assertReleasePath } from '../scripts/release-paths.mjs';

test('C# release preparation rejects linked roots before ACL or package mutations', async () => {
  const temporary = await mkdtemp(path.join(tmpdir(), 'codex-host-paths-'));
  try {
    for (const location of ['home', 'releases', 'descriptor', 'runtime']) {
      const workspace = path.join(temporary, location), local = path.join(workspace, '.local'), target = path.join(local, 'bff');
      const home = path.join(local, 'dotnet-windows-tray'); await mkdir(target, { recursive: true });
      const sentinel = path.join(target, 'devices.json'); await writeFile(sentinel, 'synthetic permanent device sentinel');
      await writeFile(path.join(local, 'server.config.json'), JSON.stringify({ codexPath: process.execPath }));
      const before = await stat(sentinel); let mutations = 0;
      const link = location === 'home' ? home : location === 'releases' ? path.join(home, 'releases') : location === 'descriptor' ? path.join(home, 'preview-launch.json') : path.join(workspace, 'runtime');
      if (location !== 'home') await mkdir(home, { recursive: true });
      if (location === 'descriptor' && process.platform !== 'win32') await symlink(sentinel, link);
      else await symlink(target, link, process.platform === 'win32' ? 'junction' : 'dir');
      await assert.rejects(assertReleasePath(link), /linked|symbolic/i);
      if (location === 'runtime') await assert.rejects(stageServerRuntime(link), /linked|symbolic/i);
      else if (process.platform === 'win32') await assert.rejects(prepareDesktopPreview({ workspace, runCommand: () => { mutations++; throw Error('Mutation before preflight'); } }), /linked|symbolic/i);
      assert.equal(mutations, 0); assert.equal(await readFile(sentinel, 'utf8'), 'synthetic permanent device sentinel');
      assert.deepEqual(await readdir(target), ['devices.json']); const after = await stat(sentinel); assert.equal(after.mode, before.mode); assert.equal(after.ino, before.ino);
    }
  } finally { await rm(temporary, { recursive: true, force: true }); }
});
