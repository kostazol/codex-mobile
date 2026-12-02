import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { HttpError } from '../domain.js';

const execute = promisify(execFile);
/** Opt-in provider bootstrap. Never restart/update/install/stop the shared daemon. */
export async function ensureLocalDaemon(executable: string, signal: AbortSignal, invoke: typeof execute = execute, phase: (value: string) => void = () => {}) {
  const options = { encoding: 'utf8' as const, windowsHide: true, timeout: 10000, maxBuffer: 32768, signal };
  let version: string;
  phase('daemon-version');
  const failed = (step: string, error: unknown) => { const code = (error as NodeJS.ErrnoException)?.code; phase(`${step}/${typeof code === 'number' ? `exit-${code}` : typeof code === 'string' && /^(ENOENT|EACCES|EPERM|ABORT_ERR|ETIMEDOUT|ERR_CHILD_PROCESS_STDIO_MAXBUFFER)$/.test(code) ? code : 'failed'}`); };
  try { version = (await invoke(executable, ['--version'], options)).stdout.trim(); }
  catch (error) { failed('daemon-version', error); throw new HttpError(503, 'codex_unavailable', 'The configured Codex provider is not available.', true); }
  if (version !== 'codex-cli 0.166.0') throw new HttpError(503, 'codex_version_unsupported', 'Managed daemon startup requires the audited Codex 0.166.0 executable.');
  phase('daemon-start');
  try { signal.throwIfAborted(); await invoke(executable, ['app-server', 'daemon', 'start'], options); }
  catch (error) { failed('daemon-start', error); throw new HttpError(503, 'codex_unavailable', 'The local Codex daemon could not be started. Reconnection will retry.', true); }
}
