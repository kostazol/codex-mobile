import { lstat } from 'node:fs/promises';
import path from 'node:path';
import { assertReleasePath } from './release-paths.mjs';

export async function pushConfigPath(root) {
  const local = path.join(root, '.local/push-public.json');
  const info = await lstat(local).catch(error => {
    if (error.code !== 'ENOENT') throw error;
    return null;
  });
  if (!info) return path.join(root, 'config/push-public.json');
  await assertReleasePath(local, [path.join(root, '.local/bff')]);
  if (!info.isFile() || info.isSymbolicLink() || info.size > 16384) throw Error('Invalid local Push configuration file.');
  return local;
}
