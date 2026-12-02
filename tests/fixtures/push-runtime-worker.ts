// LOCAL TEST ENTRY ONLY. Production worker.ts never imports this fake FCM peer.
import { PushRelay, type RelayDatabase } from '../../services/push-relay/relay.js';
import { FcmTransport } from '../../services/push-relay/fcm.js';
const delivered: { token: string; data: Record<string, string> }[] = [];
export default {
  async fetch(request: Request, env: { DB: RelayDatabase; TEST_ACCOUNT: string }) {
    if (new URL(request.url).pathname === '/synthetic-fcm') {
      const upstream: { url: string; body: string }[] = [];
      const http = (async (url, options) => {
        // Validate using workerd's actual Request implementation even though the
        // upstream is synthetic. Unsupported redirect modes must fail this test.
        new Request(String(url), options);
        upstream.push({ url: String(url), body: String(options?.body) });
        return Response.json(String(url).includes('oauth2') ? { access_token: 'synthetic-token', expires_in: 3600 } : { name: 'synthetic-message' });
      }) as typeof fetch;
      await new FcmTransport(env.TEST_ACCOUNT, http).send('synthetic-device', { kind: 'event', sealed: 'synthetic' });
      return Response.json(upstream);
    }
    if (new URL(request.url).pathname === '/synthetic-deliveries') return Response.json(delivered);
    return new PushRelay(env.DB, { async send(token, data) { delivered.push({ token, data }); return 'accepted'; } }).handle(request, 'loopback-test');
  },
};
