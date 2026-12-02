import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { root, digest } from './bootstrap.mjs';
import { stageServerRuntime } from './server-package.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';
import { featureSourceDigest } from './feature-baseline.mjs';

export const relayDeploymentFiles = Object.freeze(['README.md', 'OPERATIONS.md', 'relay.env.example', 'nginx.conf.example', 'nginx-acme.conf.example',
  'codex-mobile-relay.service.example', 'codex-mobile-relay-nginx.service.example',
  'codex-mobile-relay-renew.service.example', 'codex-mobile-relay-renew.timer.example', 'relay-reload.sh']);

/** Local build only: no credential loading, cloud access, service install or deployment. */
export async function prepareRelayRelease(home = path.join(root, '.local/dotnet-relay-releases'), { workspace = root, publish = stageServerRuntime } = {}) {
  const id = randomUUID(), directory = path.join(home, id);
  await assertReleasePath(directory);
  const sourceInputs = await featureSourceDigest(workspace);
  await mkdir(directory, { recursive: true });
  await publish(path.join(directory, 'runtime'), { runtime: 'linux-x64' });
  for (const name of relayDeploymentFiles)
    await writeFile(path.join(directory, name), await readFile(path.join(workspace, 'deploy/push-relay', name)), { flag: 'wx', mode: 0o600 });
  await assertReleaseTree(directory);
  const files = [];
  async function visit(folder, prefix = '') {
    for (const entry of await readdir(folder, { withFileTypes: true })) {
      const relative = prefix + entry.name, file = path.join(folder, entry.name);
      if (entry.isDirectory()) await visit(file, relative + '/');
      else files.push({ path: relative, sha256: await digest(file) });
    }
  }
  await visit(directory); files.sort((a, b) => a.path.localeCompare(b.path, 'en'));
  if (sourceInputs !== await featureSourceDigest(workspace)) throw Error('Source changed while packaging the relay; prepare a new release.');
  const manifest = { schema: 1, id, target: 'linux-x64', selfContained: true, mode: '--push-relay', sourceInputs,
    createdAt: new Date().toISOString(), deploymentApproved: false, files };
  await writeFile(path.join(directory, 'manifest.json'), JSON.stringify(manifest, null, 2) + '\n', { flag: 'wx', mode: 0o600 });
  return { id, directory, target: manifest.target, sourceInputs, manifestSha256: await digest(path.join(directory, 'manifest.json')) };
}
