import { lstat, realpath, readdir } from 'node:fs/promises';
import path from 'node:path';

const normalized = value => process.platform === 'win32' ? path.resolve(value).toLowerCase() : path.resolve(value);
const overlaps = (left, right) => {
  const a = normalized(left), b = normalized(right);
  return a === b || a.startsWith(b + path.sep) || b.startsWith(a + path.sep);
};

/** Preflight before ACL/publish/copy/write, including links in existing ancestors. */
export async function assertReleasePath(target, protectedDirectories = []) {
  if (!path.isAbsolute(target) || /[\x00-\x1f\x7f]/.test(target)) throw Error('Release path must be absolute.');
  if (protectedDirectories.some(directory => overlaps(target, directory))) throw Error('Release path overlaps protected state.');
  for (let current = path.resolve(target); ; current = path.dirname(current)) {
    let info;
    try { info = await lstat(current); } catch (error) { if (error.code !== 'ENOENT') throw error; }
    if (info) {
      if (info.isSymbolicLink() || normalized(await realpath(current)) !== normalized(current)) throw Error('Release paths must not contain linked or symbolic entries.');
      if (info.isFile() && info.nlink !== 1) throw Error('Release paths must not contain linked files.');
    }
    if (path.dirname(current) === current) break;
  }
}

export async function assertReleaseTree(directory) {
  await assertReleasePath(directory);
  for (const item of await readdir(directory, { withFileTypes: true })) {
    const file = path.join(directory, item.name); await assertReleasePath(file);
    if (item.isDirectory()) await assertReleaseTree(file);
    else if (!item.isFile()) throw Error('Release must contain only ordinary files and directories.');
  }
}
