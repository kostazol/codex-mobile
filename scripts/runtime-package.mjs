import { cp, copyFile, mkdir } from 'node:fs/promises';
import path from 'node:path';
import { root, win, run, exists } from './bootstrap.mjs';
import { prepareLegacyReference } from './legacy-reference.mjs';
import { pushConfigPath } from './push-config.mjs';

/** Frozen compatibility/rollback test package. Not the supported PC application. */
export async function stageBffRuntime(release) {
  const reference = await prepareLegacyReference();
  await mkdir(release, { recursive: true });
  await cp(path.join(reference.output, 'services'), path.join(release, 'dist/services'), { recursive: true });
  await cp(path.join(reference.output, 'contracts'), path.join(release, 'dist/contracts'), { recursive: true });
  await mkdir(path.join(release, 'config'), { recursive: true });
  await copyFile(await pushConfigPath(root), path.join(release, 'config/push-public.json'));
  for (const file of ['package.json', 'package-lock.json']) await copyFile(path.join(root, file), path.join(release, file));
  const node = path.join(release, win ? 'node.exe' : 'node');
  await copyFile(process.execPath, node);
  const candidates = [path.join(path.dirname(process.execPath), 'node_modules/npm/bin/npm-cli.js'), path.resolve(path.dirname(process.execPath), '../lib/node_modules/npm/bin/npm-cli.js')];
  let npm;
  for (const file of candidates) if (await exists(file)) { npm = file; break; }
  if (!npm) throw Error('npm next to the selected Node is required to assemble locked runtime dependencies.');
  run(process.execPath, [npm, 'ci', '--omit=dev', '--ignore-scripts', '--no-audit', '--no-fund'], { cwd: release, stdio: 'pipe' });
  return node;
}
