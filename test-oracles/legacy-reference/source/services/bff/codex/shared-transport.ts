import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { randomBytes, timingSafeEqual } from 'node:crypto';
import { createServer } from 'node:http';
import type { Duplex } from 'node:stream';

/** This private endpoint is for trusted local native clients, never for the phone. */
export function validateSharedUrl(value: string): string {
  if (!/^ws:\/\/127\.0\.0\.1:[1-9]\d{3,4}\/[a-f0-9]{64}$/.test(value))
    throw new Error('Shared app-server requires a literal loopback URL with a private capability.');
  const url = new URL(value);
  if (Number(url.port) > 65535 || Number(url.port) < 1024) throw new Error('Invalid shared app-server port.');
  return value;
}

/** Raw WebSocket bridge to the existing daemon. No thread or daemon lifecycle RPC. */
export async function createSharedGateway(executable: string, options: {
  port?: number; token?: string;
  proxyFactory?: () => ChildProcessWithoutNullStreams;
} = {}) {
  const token = options.token ?? randomBytes(32).toString('hex');
  if (!/^[a-f0-9]{64}$/.test(token)) throw new Error('Invalid gateway capability.');
  const spawnProxy = options.proxyFactory ?? (() => spawn(executable, ['app-server', 'proxy'], {
    windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'],
  }));
  const connections = new Map<Duplex, () => void>();
  const server = createServer((_request, response) => { response.writeHead(404); response.end(); });
  server.headersTimeout = 5000; server.requestTimeout = 5000;
  server.on('clientError', (_error, socket) => socket.destroy());
  server.on('upgrade', (request, socket, head) => {
    const supplied = Buffer.from(request.url ?? ''); const expected = Buffer.from('/' + token);
    const allowed = supplied.length === expected.length && timingSafeEqual(supplied, expected);
    if (!allowed || request.headers.origin !== undefined || request.method !== 'GET' ||
        request.headers.host !== `127.0.0.1:${port}` || request.headers.upgrade?.toLowerCase() !== 'websocket' ||
        request.headers['sec-websocket-version'] !== '13' ||
        typeof request.headers['sec-websocket-key'] !== 'string' ||
        !/^[A-Za-z0-9+/]{22}==$/.test(request.headers['sec-websocket-key'])) {
      socket.end('HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n'); return;
    }
    if (connections.size >= 16) { socket.end('HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n'); return; }
    let child: ChildProcessWithoutNullStreams;
    try { child = spawnProxy(); } catch { socket.destroy(); return; }
    let closed = false;
    const cleanup = () => {
      if (closed) return; closed = true; clearTimeout(deadline); connections.delete(socket);
      socket.destroy(); child.stdin.destroy(); child.stdout.destroy(); child.stderr.destroy(); child.kill();
    };
    const deadline = setTimeout(cleanup, 5000);
    connections.set(socket, cleanup);
    socket.on('error', cleanup); socket.on('end', cleanup); socket.on('close', cleanup);
    child.on('error', cleanup); child.on('exit', cleanup);
    child.stdin.on('error', cleanup); child.stdout.on('error', cleanup);
    child.stderr.on('data', () => {}); // Do not log upstream private diagnostics.
    child.stdout.once('data', () => clearTimeout(deadline));
    child.stdout.pipe(socket);
    // Rebuild the handshake: the private capability never reaches app-server logs.
    child.stdin.write(`GET / HTTP/1.1\r\nHost: localhost\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: ${request.headers['sec-websocket-key']}\r\n\r\n`);
    if (head.length) child.stdin.write(head);
    socket.pipe(child.stdin);
  });
  await new Promise<void>((resolve, reject) => { server.once('error', reject); server.listen(options.port ?? 0, '127.0.0.1', () => { server.off('error', reject); resolve(); }); });
  const port = (server.address() as { port: number }).port;
  return {
    port, url: validateSharedUrl(`ws://127.0.0.1:${port}/${token}`),
    close: async () => { for (const cleanup of connections.values()) cleanup(); await new Promise<void>((resolve, reject) => server.close(error => error ? reject(error) : resolve())); },
  };
}
