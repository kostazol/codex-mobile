import { FcmTransport } from './fcm.js';
import { PushRelay, type RelayDatabase } from './relay.js';

type Env = { DB: RelayDatabase; FIREBASE_SERVICE_ACCOUNT?: string; PUSH_ENABLED?: string };
let transport: FcmTransport | undefined, credential: string | undefined;
function relay(env: Env) {
  if (env.PUSH_ENABLED !== 'true' || !env.FIREBASE_SERVICE_ACCOUNT) return null;
  if (!transport || credential !== env.FIREBASE_SERVICE_ACCOUNT) {
    transport = new FcmTransport(env.FIREBASE_SERVICE_ACCOUNT); credential = env.FIREBASE_SERVICE_ACCOUNT;
  }
  return new PushRelay(env.DB, transport);
}
export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    try {
      const instance = relay(env);
      if (!instance) return Response.json({ error: 'push_unconfigured' }, { status: 503, headers: { 'cache-control': 'no-store' } });
      // Cloudflare overwrites this header on public ingress. Never accept X-Forwarded-For.
      const ip = request.headers.get('cf-connecting-ip');
      if (!ip) return Response.json({ error: 'ingress_required' }, { status: 403 });
      return instance.handle(request, ip);
    } catch { return Response.json({ error: 'service_unavailable' }, { status: 503 }); }
  },
  async scheduled(_event: unknown, env: Env): Promise<void> { await relay(env)?.sweep(); },
};
