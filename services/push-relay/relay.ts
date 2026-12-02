import { randomBytes, timingSafeEqual } from 'node:crypto';
import { digest, verifyEnvelope, type Envelope } from './protocol.js';
import { FcmFailure } from './fcm.js';

// D1's small prepared-statement surface also runs against SQLite in the tests.
export interface RelayDatabase {
  prepare(sql: string): { bind(...args: (string | number | null)[]): { first<T>(): Promise<T | null>; run(): Promise<unknown> } };
}
export interface PushTransport { send(token: string, data: Record<string, string>): Promise<'accepted' | 'invalid' | 'retry'> }
class RelayError extends Error { constructor(readonly status: number, readonly code: string) { super(code); } }
type Binding = { id: string; host: string; token: string; updated: number };
const idPattern = /^[A-Za-z0-9_-]{1,128}$/;
const object = (x: unknown): x is Record<string, unknown> => x !== null && typeof x === 'object' && !Array.isArray(x);
function fields(value: unknown, keys: string[]): asserts value is Record<string, string> {
  if (!object(value) || Object.keys(value).sort().join() !== keys.sort().join() || Object.values(value).some(v => typeof v !== 'string')) throw new RelayError(400, 'invalid_payload');
}
function requireValue(ok: unknown) { if (!ok) throw new RelayError(400, 'invalid_payload'); }
function response(status: number, value: unknown) { return Response.json(value, { status, headers: { 'cache-control': 'no-store', 'x-content-type-options': 'nosniff' } }); }
export class PushRelay {
  constructor(private db: RelayDatabase, private transport: PushTransport, private now = Date.now) {}
  private query(sql: string, ...args: (string | number | null)[]) { return this.db.prepare(sql).bind(...args); }
  private async rate(key: string, maximum: number, window: number) {
    const until = Math.floor(this.now() / window) * window + window;
    const row = await this.query('INSERT INTO limits(id,count,expires) VALUES (?,1,?) ON CONFLICT(id) DO UPDATE SET count=count+1 RETURNING count', digest(`${key}:${until}`), until).first<{ count: number }>();
    if (!row || row.count > maximum) throw new RelayError(429, 'rate_limited');
  }
  async handle(request: Request, peer: string): Promise<Response> {
    try {
      const pathname = new URL(request.url).pathname;
      if (request.method === 'GET' && pathname === '/healthz') return response(200, { ok: true, protocol: 1 });
      if (request.method !== 'POST' || pathname !== '/v1/push') return response(404, { error: 'not_found' });
      if (request.headers.has('origin')) throw new RelayError(403, 'browser_not_allowed');
      // Peer comes only from the platform-injected CF-Connecting-IP in the worker.
      await this.rate(`ip:${peer}`, 60, 60_000);
      if (Number(request.headers.get('content-length')) > 8192) throw new RelayError(413, 'body_too_large');
      const reader = request.body?.getReader(); if (!reader) throw new RelayError(400, 'invalid_request');
      let data = Buffer.alloc(0);
      try { for (;;) { const part = await reader.read(); if (part.done) break; if (data.length + part.value.byteLength > 8192) throw new RelayError(413, 'body_too_large'); data = Buffer.concat([data, part.value]); } }
      finally { await reader.cancel().catch(() => {}); }
      let envelope: Envelope; try { envelope = JSON.parse(data.toString('utf8')); } catch { throw new RelayError(400, 'invalid_request'); }
      const host = await verifyEnvelope(envelope!, this.now()); if (!host) throw new RelayError(401, 'invalid_signature');
      await this.rate(`host:${host}`, 1000, 86_400_000);
      const fresh = await this.query('INSERT INTO requests(id,expires) VALUES (?,?) ON CONFLICT(id) DO NOTHING RETURNING id', digest(`${host}:${envelope!.requestId}`), this.now() + 600_000).first();
      if (!fresh) throw new RelayError(409, 'request_replayed');
      const payload = envelope!.payload;
      switch (envelope!.action) {
        case 'register': return await this.register(host, peer, payload);
        case 'confirm': return await this.confirm(host, payload);
        case 'send': return await this.send(host, payload);
        case 'status': {
          fields(payload, ['bindingId']); requireValue(/^[a-f0-9]{64}$/.test(payload.bindingId!));
          const row = await this.binding(host, payload.bindingId!);
          return response(200, { active: Boolean(row) });
        }
        case 'revoke': {
          fields(payload, ['bindingId']); requireValue(/^[a-f0-9]{64}$/.test(payload.bindingId!));
          await this.query('DELETE FROM bindings WHERE id=? AND host=?', payload.bindingId!, host).run();
          await this.query('DELETE FROM challenges WHERE id=? AND host=?', payload.bindingId!, host).run();
          return response(200, { revoked: true });
        }
        default: throw new RelayError(400, 'invalid_action');
      }
    } catch (error) {
      // Never reflect FCM tokens, encrypted bodies, key material or upstream errors.
      // These fixed stages/statuses are safe operational diagnostics, unlike the
      // Google response body, which may contain a device token or credential data.
      if (error instanceof FcmFailure) return response(503, { error: `firebase_${error.stage}_unavailable`, upstreamStatus: error.status });
      if (error instanceof TypeError && /Illegal invocation/i.test(error.message)) return response(503, { error: 'runtime_invocation_failure' });
      if (error instanceof Error && /D1_ERROR/.test(error.message)) return response(503, { error: 'storage_unavailable' });
      if (!(error instanceof RelayError)) {
        // Function frames only: never log the exception message, request body,
        // credentials or Google response. Useful with an explicit Wrangler tail.
        const frames = error instanceof Error ? error.stack?.split('\n').filter(line => /^\s+at [A-Za-z]/.test(line)).slice(0, 5) : [];
        console.error(JSON.stringify({ event: 'push_runtime_failure', type: error instanceof TypeError ? 'TypeError' : error instanceof SyntaxError ? 'SyntaxError' : 'Error', frames }));
      }
      return response(error instanceof RelayError ? error.status : 503, { error: error instanceof RelayError ? error.code : 'temporarily_unavailable' });
    }
  }
  private async binding(host: string, id: string) {
    return this.query('SELECT * FROM bindings WHERE id=? AND host=? AND updated>?', id, host, this.now() - 90 * 86_400_000).first<Binding>();
  }
  private async register(host: string, peer: string, payload: unknown) {
    fields(payload, ['deviceId', 'token']); requireValue(idPattern.test(payload.deviceId!) && /^[A-Za-z0-9_:\-]{32,2048}$/.test(payload.token!));
    await this.rate(`enroll-token:${digest(payload.token!)}`, 3, 3_600_000);
    await this.rate(`enroll-ip:${peer}`, 10, 3_600_000);
    await this.rate('enroll-global', 2000, 86_400_000);
    const bindingId = digest(`${host}:${payload.deviceId}`), challenge = randomBytes(32).toString('base64url');
    // Pending enrollment cannot replace a working token until phone possession is proven.
    const count = await this.query('SELECT COUNT(*) AS n FROM bindings WHERE host=?', host).first<{ n: number }>();
    if ((count?.n ?? 0) >= 32 && !await this.binding(host, bindingId)) throw new RelayError(429, 'device_limit');
    await this.query('INSERT INTO challenges(id,host,token,proof,expires) VALUES (?,?,?,?,?) ON CONFLICT(id) DO UPDATE SET token=excluded.token,proof=excluded.proof,expires=excluded.expires', bindingId, host, payload.token!, digest(challenge), this.now() + 600_000).run();
    const result = await this.transport.send(payload.token!, { kind: 'enrollment', bindingId, hostId: host, challenge });
    if (result !== 'accepted') throw new RelayError(result === 'invalid' ? 410 : 503, result === 'invalid' ? 'token_invalid' : 'delivery_retry');
    return response(202, { bindingId, expiresAt: this.now() + 600_000 });
  }
  private async confirm(host: string, payload: unknown) {
    fields(payload, ['bindingId', 'challenge']); requireValue(/^[a-f0-9]{64}$/.test(payload.bindingId!) && payload.challenge!.length <= 128);
    const row = await this.query('SELECT token,proof FROM challenges WHERE id=? AND host=? AND expires>?', payload.bindingId!, host, this.now()).first<{ token: string; proof: string }>();
    if (!row || !timingSafeEqual(Buffer.from(row.proof), Buffer.from(digest(payload.challenge!)))) throw new RelayError(403, 'challenge_invalid');
    // The conditional INSERT also protects a concurrent replacement/revoke of this challenge.
    const result = await this.query('INSERT INTO bindings(id,host,token,updated) SELECT id,host,token,? FROM challenges WHERE id=? AND host=? AND proof=? AND expires>? AND (EXISTS(SELECT 1 FROM bindings WHERE id=?) OR (SELECT COUNT(*) FROM bindings WHERE host=?)<32) ON CONFLICT(id) DO UPDATE SET token=excluded.token,updated=excluded.updated RETURNING id', this.now(), payload.bindingId!, host, row.proof, this.now(), payload.bindingId!, host).first();
    if (!result) throw new RelayError(403, 'challenge_invalid');
    await this.query('DELETE FROM challenges WHERE id=? AND proof=?', payload.bindingId!, row.proof).run();
    return response(200, { active: true });
  }
  private async send(host: string, payload: unknown) {
    fields(payload, ['bindingId', 'eventId', 'sealed']);
    requireValue(/^[a-f0-9]{64}$/.test(payload.bindingId!) && idPattern.test(payload.eventId!) && /^[A-Za-z0-9_-]{40,3000}$/.test(payload.sealed!));
    const binding = await this.binding(host, payload.bindingId!); if (!binding) throw new RelayError(403, 'binding_unconfirmed');
    const id = digest(`${binding.id}:${payload.eventId}`), hash = digest(payload.sealed!);
    const previous = await this.query('SELECT digest,state FROM deliveries WHERE id=?', id).first<{ digest: string; state: string }>();
    if (previous) {
      if (previous.digest !== hash) throw new RelayError(409, 'event_conflict');
      return response(previous.state === 'accepted' ? 200 : 202, { delivery: previous.state });
    }
    await this.rate(`device:${binding.id}`, 200, 86_400_000);
    await this.rate('send-global', 10_000, 86_400_000);
    const claim = await this.query("INSERT INTO deliveries(id,digest,state,expires) VALUES (?,?,'uncertain',?) ON CONFLICT(id) DO NOTHING RETURNING id", id, hash, this.now() + 2 * 86_400_000).first();
    if (!claim) {
      const concurrent = await this.query('SELECT digest,state FROM deliveries WHERE id=?', id).first<{ digest: string; state: string }>();
      if (concurrent && concurrent.digest !== hash) throw new RelayError(409, 'event_conflict');
      return response(202, { delivery: concurrent?.state ?? 'uncertain' });
    }
    // Reserve durably BEFORE FCM. An unknown acknowledgement is never resent by relay.
    let result: 'accepted' | 'invalid' | 'retry';
    try { result = await this.transport.send(binding.token, { kind: 'event', bindingId: binding.id, eventId: payload.eventId!, sealed: payload.sealed! }); }
    catch (error) {
      // OAuth failed before dispatch, or FCM explicitly rejected the request.
      // Unknown outcomes after dispatch retain their durable reservation.
      if (error instanceof FcmFailure && error.rejected) await this.query('DELETE FROM deliveries WHERE id=?', id).run();
      throw error;
    }
    if (result === 'invalid') {
      // UNREGISTERED is known non-delivery. A confirmed replacement token may
      // retry this exact event, while accepted/unknown events remain reserved.
      await this.query('DELETE FROM deliveries WHERE id=?', id).run();
      await this.query('DELETE FROM bindings WHERE id=? AND token=?', binding.id, binding.token).run();
      throw new RelayError(410, 'token_invalid');
    }
    if (result === 'retry') {
      // Only an explicit upstream rejection can release the claim for bounded caller retry.
      await this.query('DELETE FROM deliveries WHERE id=?', id).run();
      throw new RelayError(503, 'delivery_retry');
    }
    await this.query("UPDATE deliveries SET state='accepted' WHERE id=?", id).run();
    await this.query('UPDATE bindings SET updated=? WHERE id=? AND token=?', this.now(), binding.id, binding.token).run();
    return response(200, { delivery: 'accepted' });
  }
  async sweep() {
    for (const table of ['challenges', 'requests', 'deliveries', 'limits']) await this.query(`DELETE FROM ${table} WHERE expires<=?`, this.now()).run();
    await this.query('DELETE FROM bindings WHERE updated<=?', this.now() - 90 * 86_400_000).run();
  }
}
