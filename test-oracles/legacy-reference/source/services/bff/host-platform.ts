import { chmod, mkdir } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import os from 'node:os';
import path from 'node:path';

/** OS-specific policy only; hosting/reconnect and application logic stay portable. */
export async function secureStateDirectory(directory: string) {
  await mkdir(directory, { recursive: true, mode: 0o700 });
  if (process.platform !== 'win32') { await chmod(directory, 0o700); return; }
  const sid = execFileSync('whoami', ['/user', '/fo', 'csv', '/nh'], { encoding: 'utf8', windowsHide: true }).match(/S-1-5-[\d-]+/)?.[0];
  if (!sid) throw new Error('Cannot resolve user SID for private BFF state.');
  execFileSync('icacls', [directory, '/inheritance:r', '/grant:r', `*${sid}:(OI)(CI)F`], { stdio: 'ignore', windowsHide: true });
}

export function desktopIpcEndpoint() {
  return process.platform === 'win32' ? '\\\\.\\pipe\\codex-ipc'
    : path.join(process.env.CODEX_HOME || path.join(os.homedir(), '.codex'), 'ipc', 'ipc.sock');
}
