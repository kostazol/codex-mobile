import { readFile } from 'node:fs/promises';
import path from 'node:path';

/** Loopback HTTP client only; all administration is implemented by the C# server. */
export async function pcAdministration(command, args = [], { state = process.env.CODEX_MOBILE_STATE || '.local/bff', fetch: request = globalThis.fetch } = {}) {
  if (!['pair', 'devices', 'revoke', 'storage', 'storage-maintain', 'readiness', 'push'].includes(command)
      || args.length !== (command === 'revoke' ? 1 : 0) || command === 'revoke' && (!args[0] || args[0].length > 128)) throw Error('Use pair, devices, storage, storage-maintain, readiness, push or revoke <deviceId>.');
  const admin = JSON.parse(await readFile(path.join(state, 'admin.json'), 'utf8'));
  if (!Number.isInteger(admin.port) || admin.port < 1024 || admin.port > 65535 || typeof admin.token !== 'string' || !admin.token.length) throw Error('Invalid private PC administration descriptor.');
  const body = command === 'revoke' ? { deviceId: args[0] } : command === 'storage-maintain' ? {} : undefined;
  const response = await request(`http://127.0.0.1:${admin.port}/internal/${command === 'storage-maintain' ? 'storage/maintain' : command}`, {
    method: ['devices', 'storage', 'readiness', 'push'].includes(command) ? 'GET' : 'POST', redirect: 'error',
    headers: { 'x-pc-admin': admin.token, ...(body ? { 'content-type': 'application/json' } : {}) },
    ...(body ? { body: JSON.stringify(body) } : {}), signal: AbortSignal.timeout(command === 'storage-maintain' ? 60000 : 5000)
  });
  if (!response.ok && !(command === 'readiness' && response.status === 503)) throw Error(`PC administration failed (${response.status}).`);
  return { status: response.status, body: await response.json() };
}
