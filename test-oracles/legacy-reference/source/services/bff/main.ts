import path from 'node:path';
import { readFile, unlink } from 'node:fs/promises';
import { randomBytes } from 'node:crypto';
import { createBff } from './server.js';
import { MockCodex } from './mock.js';
import { DesktopCodex } from './codex/desktop-adapter.js';
import { validateSharedUrl } from './codex/shared-transport.js';
import { uploadReserveBytes } from './storage-capacity.js';
import { acquireBffState } from './state-lease.js';
import { secureStateDirectory } from './host-platform.js';
import { writePrivateFile } from './private-file.js';
import { requestShutdown } from './stop.js';

const mock = process.argv.includes('--mock');
const stateDir = path.resolve(process.env.CODEX_MOBILE_STATE || `.local/${mock ? 'mock-bff' : 'bff'}`);
try {
  if (process.argv.includes('--stop')) await requestShutdown(stateDir);
  else await run();
} catch (error) {
  const code = (error as NodeJS.ErrnoException)?.code;
  if (code === 'storage_in_use') console.error('A BFF or snapshot already owns this state directory, or its ownership record needs inspection.');
  else if (code === 'invalid_upload_reserve') console.error('CODEX_MOBILE_UPLOAD_RESERVE_BYTES must be a safe integer of at least one MiB.');
  else console.error('BFF startup or stop failed. Check private configuration, source availability, storage and the instance lease. Persistent data was preserved.');
  process.exitCode = 1;
}

async function run() {
  const sharedCandidate = process.argv.includes('--shared-transport-candidate');
  if (mock && sharedCandidate) throw new Error('Shared transport candidate requires the real source.');
  const sharedUrl = sharedCandidate ? validateSharedUrl(JSON.parse(await readFile('.local/shared-transport/endpoint.json', 'utf8')).url) : undefined;
  const port = Number(process.env.CODEX_MOBILE_PORT || 8787);
  if (!Number.isInteger(port) || port < 1024 || port > 65535) throw new Error('Choose CODEX_MOBILE_PORT between 1024 and 65535.');
  let reserveBytes: number;
  try { reserveBytes = uploadReserveBytes(process.env.CODEX_MOBILE_UPLOAD_RESERVE_BYTES); }
  catch { throw Object.assign(Error('Invalid upload reserve.'), { code: 'invalid_upload_reserve' }); }
  let executable = process.env.CODEX_MOBILE_CODEX_PATH;
  if (!mock && !executable) {
    const configFile = process.env.CODEX_MOBILE_CONFIG || '.local/server.config.json';
    try { const config = JSON.parse(await readFile(configFile, 'utf8')); executable = config.sessionServerPath || config.codexPath; }
    catch (error) { if (process.env.CODEX_MOBILE_CONFIG || (error as NodeJS.ErrnoException).code !== 'ENOENT') throw new Error('Cannot read the configured BFF source settings.'); }
  }
  if (!mock && !executable) throw new Error('Set CODEX_MOBILE_CODEX_PATH to the audited Codex executable. Use --mock only for synthetic development data.');
  const pushConfig = JSON.parse(await readFile('config/push-public.json', 'utf8'));
  const pushRelay = mock ? undefined : process.env.CODEX_MOBILE_PUSH_RELAY || pushConfig.relayOrigin || undefined;
  await secureStateDirectory(stateDir);
  const releaseState = await acquireBffState(stateDir, port);
  const adminFile = path.join(stateDir, 'admin.json'), adminToken = randomBytes(32).toString('base64url');
  let backend: Awaited<ReturnType<typeof createBff>> | undefined, closing = false, stopping: Promise<void> | undefined;
  const adapter = mock ? new MockCodex(process.argv.includes('--mock-shared-queue'), process.argv.includes('--mock-lazy-history'), process.argv.includes('--mock-confirmation')) : new DesktopCodex(executable!, undefined, sharedUrl);
  async function closeState() {
    if (backend) await backend.app.close(); else await adapter.close();
    await unlink(adminFile).catch(error => { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; });
    await releaseState();
  }
  function close() {
    if (stopping) return stopping;
    closing = true;
    const deadline = setTimeout(() => { console.error('BFF shutdown exceeded its drain deadline; durable operation recovery is required.'); process.exit(1); }, 65000);
    deadline.unref();
    stopping = startup.catch(() => {}).then(closeState).finally(() => { clearTimeout(deadline); process.off('SIGINT', stop); process.off('SIGTERM', stop); process.stdin.off('end', stop); if (process.argv.includes('--hosted')) process.stdin.destroy(); });
    return stopping;
  }
  function stop() { void close().catch(() => { console.error('BFF shutdown could not complete; persistent state was preserved.'); process.exit(1); }); }
  const startup = (async () => {
    backend = await createBff({ adapter, stateDir, adminToken, pushRelay, uploadReserveBytes: reserveBytes, onShutdown: stop });
    if (closing) return;
    await backend.app.listen({ host: '127.0.0.1', port });
    await writePrivateFile(adminFile, JSON.stringify({ port, token: adminToken, pid: process.pid }));
  })();
  process.once('SIGINT', stop); process.once('SIGTERM', stop);
  if (process.argv.includes('--hosted')) { process.stdin.once('end', stop); process.stdin.resume(); }
  try { await startup; }
  catch (error) { await close(); throw error; }
  if (!closing) console.log(`Codex Mobile BFF (${mock ? 'synthetic mock' : 'session server'}) listening on loopback port ${port}. Authentication is required.`);
}
