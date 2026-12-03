import { lstat, mkdir, mkdtemp, readdir, rmdir, unlink } from 'node:fs/promises';
import path from 'node:path';
import { assertReleasePath } from './release-paths.mjs';

const identity = ({ dev, ino }) => `${dev}:${ino}`;
const inspect = file => lstat(file, { bigint: true });

async function inventory(directory) {
  const entries = [];
  let visited = 0;
  async function visit(file, depth) {
    if (depth > 32 || ++visited > 16384) throw Error('Scratch inventory exceeded its bounds.');
    await assertReleasePath(file);
    const info = await inspect(file);
    if (info.isDirectory()) {
      for (const name of await readdir(file)) await visit(path.join(file, name), depth + 1);
    } else if (!info.isFile() || info.nlink !== 1n) {
      throw Error('Unexpected scratch entry.');
    }
    entries.push({ file, identity: identity(info), directory: info.isDirectory(), bytes: Number(info.size) });
  }
  await visit(directory, 0);
  return entries;
}

/** Only the caller that created the scratch tree holds its disposal closure. */
export async function createOwnedScratchTree(parent, prefix, protectedDirectories = []) {
  if (!/^[a-z0-9-]+-$/.test(prefix)) throw Error('Invalid scratch prefix.');
  await assertReleasePath(parent);
  await mkdir(parent, { recursive: true, mode: 0o700 });
  await assertReleasePath(parent);
  // libuv's Windows mkdtemp needs an extended-length path near MAX_PATH.
  // Keep the canonical path for ownership checks and the evidence manifest.
  const createdPath = await mkdtemp(path.toNamespacedPath(path.join(parent, prefix)));
  const directory = path.join(parent, path.basename(createdPath));
  await assertReleasePath(directory, protectedDirectories);
  const created = await inspect(directory);
  if (!created.isDirectory()) throw Error('Scratch creation did not return a directory.');
  const owner = identity(created);
  const assertOwner = async () => {
    await assertReleasePath(directory, protectedDirectories);
    if (identity(await inspect(directory)) !== owner) throw Error('Scratch ownership changed.');
  };
  return {
    directory,
    async dispose() {
      await assertOwner();
      let files = 0, bytes = 0;
      for (const entry of await inventory(directory)) {
        await assertOwner();
        await assertReleasePath(entry.file);
        const current = await inspect(entry.file);
        if (identity(current) !== entry.identity || current.isDirectory() !== entry.directory
            || (!entry.directory && (!current.isFile() || current.nlink !== 1n)))
          throw Error('Scratch ownership changed.');
        if (entry.directory) await rmdir(entry.file);
        else {
          await unlink(entry.file);
          files++;
          bytes += entry.bytes;
        }
      }
      return { files, bytes };
    },
  };
}
