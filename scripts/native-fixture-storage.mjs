import { lstat, readFile } from 'node:fs/promises';
import path from 'node:path';
import { createOwnedScratchTree } from './owned-scratch-tree.mjs';
import { assertReleasePath } from './release-paths.mjs';

async function present(file) {
  try { await lstat(file); return true; }
  catch (error) { if (error.code === 'ENOENT') return false; throw error; }
}

export async function createNativeFixture(workspace) {
  const local = path.resolve(workspace, '.local');
  const scratch = await createOwnedScratchTree(local, 'ui-bff-', [path.join(local, 'bff')]);
  return {
    directory: scratch.directory,
    async disposeAfterAcceptance() {
      await assertReleasePath(scratch.directory);
      for (const name of ['.retain', 'instance.lock', 'admin.json', 'push-v1.json']) {
        if (await present(path.join(scratch.directory, name))) return null;
      }
      const evidenceFile = path.join(scratch.directory, 'source-fixture-evidence.json');
      await assertReleasePath(evidenceFile);
      const info = await lstat(evidenceFile);
      if (!info.isFile() || info.size > 4096) throw Error('Invalid native source fixture evidence.');
      const evidence = JSON.parse(await readFile(evidenceFile, 'utf8'));
      if (evidence.runtime !== 'synthetic-node-reference' || evidence.httpApi !== false
          || !Number.isSafeInteger(evidence.historyReads) || evidence.historyReads < 0
          || !Number.isSafeInteger(evidence.sent) || evidence.sent < 0)
        throw Error('Only the synthetic native source fixture may be disposed.');
      return scratch.dispose();
    },
  };
}
