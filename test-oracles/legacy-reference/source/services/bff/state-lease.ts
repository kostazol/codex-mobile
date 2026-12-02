import { lstat, mkdir, open, readFile, rmdir, unlink } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

export const stateRecoveryDirectory = '.instance-recovery';
const errorCode = (error: unknown) => (error as NodeJS.ErrnoException)?.code;
const inUse = (message = 'A BFF or snapshot already owns this state directory, or the ownership record needs inspection.') =>
  Object.assign(Error(message), { code: 'storage_in_use' });

export async function withStateLeaseGuard<T>(directory: string, work: () => Promise<T>): Promise<T> {
  const guard = path.join(directory, stateRecoveryDirectory);
  try { await mkdir(guard, { mode: 0o700 }); }
  catch (error) {
    if (errorCode(error) === 'EEXIST') throw inUse('State ownership guard .instance-recovery exists. See Offline private-state snapshots in docs/operations.md.');
    throw error;
  }
  try { return await work(); }
  finally { await rmdir(guard); }
}

/** Snapshot owners use the same exclusive file and never remove an existing lease. */
export async function acquireBffState(directory: string, port: number) {
  const file = path.join(directory, 'instance.lock');
  const record = JSON.stringify({ pid: process.pid, port, leaseId: randomUUID() });
  const claim = async () => {
    const handle = await open(file, 'wx', 0o600);
    try { await handle.writeFile(record); await handle.sync(); }
    finally { await handle.close(); }
  };
  await withStateLeaseGuard(directory, async () => {
    try { await claim(); return; }
    catch (error) { if (errorCode(error) !== 'EEXIST') throw error; }
    // A departing owner may remove its own file. Other starters and snapshot
    // owners cannot publish a replacement while this guard is held.
    const previous = await readOwner(file);
    if (previous) {
      if (previous.kind !== undefined || !Number.isSafeInteger(previous.pid) || previous.pid <= 0 ||
          !Number.isInteger(previous.port) || previous.port < 1024 || previous.port > 65535) throw inUse();
      try { process.kill(previous.pid, 0); throw inUse(); }
      catch (error) { if (errorCode(error) !== 'ESRCH') throw inUse(); }
      try { await unlink(file); }
      catch (error) { if (errorCode(error) !== 'ENOENT') throw error; }
    }
    try { await claim(); }
    catch (error) { if (errorCode(error) === 'EEXIST') throw inUse(); throw error; }
  });
  return async () => {
    if ((await readFile(file, 'utf8')) === record) await unlink(file);
  };
}

async function readOwner(file: string): Promise<{ pid: number; port: number; kind?: unknown } | undefined> {
  try {
    const info = await lstat(file);
    if (!info.isFile() || info.isSymbolicLink() || info.size > 1024) throw inUse();
    const value = JSON.parse(await readFile(file, 'utf8'));
    if (!value || typeof value !== 'object' || Array.isArray(value)) throw inUse();
    return value;
  } catch (error) {
    if (errorCode(error) === 'ENOENT') return;
    throw inUse();
  }
}
