import { randomUUID } from 'node:crypto';
import { link, mkdir, open, readFile, unlink } from 'node:fs/promises';
import path from 'node:path';
import { assertReleasePath } from './release-paths.mjs';

// Publish only complete bytes. A concurrent writer can win the destination
// name, but cannot be replaced. The temporary file lives on the same volume.
export async function writeImmutable(root, target, bytes, mismatch, { write = (file, data) => file.writeFile(data) } = {}) {
  const protect = file => assertReleasePath(file, [path.join(root, '.local/bff')]);
  const expected = Buffer.isBuffer(bytes) ? bytes : Buffer.from(bytes);
  const existing = async () => {
    await protect(target);
    if (!(await readFile(target)).equals(expected)) throw Error(mismatch);
  };
  try { return await existing(); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
  await mkdir(path.dirname(target), { recursive: true });
  const temporary = path.join(path.dirname(target), '.pending-' + randomUUID());
  await protect(temporary);
  const handle = await open(temporary, 'wx', 0o600);
  try {
    try {
      await write(handle, expected);
      await handle.sync();
    } finally { await handle.close(); }
    if (!(await readFile(temporary)).equals(expected)) throw Error('Incomplete staged release file');
    await protect(target);
    try { await link(temporary, target); }
    catch (error) {
      if (error.code !== 'EEXIST') throw error;
      await existing();
    }
  } finally { await unlink(temporary); }
}
