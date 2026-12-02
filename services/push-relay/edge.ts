/** Transport only. All protocol, storage, rates and FCM behavior live in C#. */
export type RelayEdgeEnv = { RELAY_ORIGIN?: string; RELAY_GATEWAY_KEY?: string };
const reply = (error: string, status: number) => Response.json({ error }, {
  status, headers: { 'cache-control': 'no-store', 'x-content-type-options': 'nosniff' },
});

export async function forwardRelay(request: Request, env: RelayEdgeEnv, send: typeof fetch = fetch): Promise<Response> {
  let upstream: Response | undefined;
  try {
    const key = env.RELAY_GATEWAY_KEY;
    let target: URL;
    try { target = new URL(env.RELAY_ORIGIN || ''); } catch { return reply('push_unconfigured', 503); }
    if (target.protocol !== 'https:' || target.username || target.password || target.pathname !== '/'
        || target.search || target.hash || !key || !/^[a-f0-9]{64}$/.test(key)) return reply('push_unconfigured', 503);
    // Cloudflare supplies this at public ingress. Never forward caller proxy/key headers.
    const peer = request.headers.get('cf-connecting-ip');
    if (!peer) return reply('ingress_required', 403);
    const source = new URL(request.url);
    // Assign path/query without resolving attacker-controlled //host as a new origin.
    target.pathname = source.pathname; target.search = source.search;
    const headers = new Headers({ 'x-codex-relay-key': key, 'x-codex-relay-ip': peer });
    if (request.headers.has('origin')) headers.set('origin', request.headers.get('origin')!);
    if (request.headers.has('content-type')) headers.set('content-type', request.headers.get('content-type')!);
    upstream = await send(target, { method: request.method, headers,
      body: request.body, redirect: 'manual', signal: AbortSignal.timeout(22000) });
    if (upstream.status >= 300 && upstream.status < 400
        || !/^application\/json(?:\s*;|$)/i.test(upstream.headers.get('content-type') || '')) {
      await upstream.body?.cancel(); return reply('service_unavailable', 503);
    }
    const reader = upstream.body?.getReader();
    const chunks: Uint8Array[] = []; let size = 0;
    if (reader) {
      try {
        while (true) {
          const chunk = await reader.read(); if (chunk.done) break;
          size += chunk.value.byteLength;
          if (size > 4096) { await reader.cancel(); return reply('service_unavailable', 503); }
          chunks.push(chunk.value);
        }
      } finally { reader.releaseLock(); }
    }
    const bytes = new Uint8Array(size); let offset = 0;
    for (const chunk of chunks) { bytes.set(chunk, offset); offset += chunk.byteLength; }
    // No retries, JSON parsing, receipts, tokens, signing or notification decisions here.
    return new Response(bytes, { status: upstream.status, headers: {
      'content-type': 'application/json', 'cache-control': 'no-store', 'x-content-type-options': 'nosniff',
    } });
  } catch {
    await upstream?.body?.cancel().catch(() => {});
    return reply('service_unavailable', 503);
  }
}

export default { fetch: (request: Request, env: RelayEdgeEnv) => forwardRelay(request, env) };
