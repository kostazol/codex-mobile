import { readFile } from 'node:fs/promises';
import path from 'node:path';

/** Local service-manager bridge; token never appears in arguments or output. */
export async function requestShutdown(stateDir: string) {
  const admin = JSON.parse(await readFile(path.join(stateDir, 'admin.json'), 'utf8'));
  if (!Number.isInteger(admin.port) || admin.port < 1024 || admin.port > 65535 || typeof admin.token !== 'string' || !/^[a-zA-Z0-9_-]{43}$/.test(admin.token)) throw new Error('Invalid local administration state.');
  const response = await fetch(`http://127.0.0.1:${admin.port}/internal/shutdown`, {
    method: 'POST', headers: { 'x-pc-admin': admin.token, 'content-type': 'application/json' }, body: '{}', signal: AbortSignal.timeout(10000), redirect: 'error',
  });
  if (response.status !== 202) throw new Error(`PC shutdown was not accepted (${response.status}).`);
}
