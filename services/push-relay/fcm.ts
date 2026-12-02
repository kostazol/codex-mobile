import { createPrivateKey, sign } from 'node:crypto';
import type { PushTransport } from './relay.js';

type Account = { project_id: string; client_email: string; private_key: string };
export class FcmFailure extends Error {
  readonly rejected: boolean;
  constructor(readonly stage: 'authorization' | 'delivery', readonly status: number,
    rejected = false, options?: ErrorOptions) { super(`Firebase ${stage} failed`, options); this.rejected = stage === 'authorization' || rejected; }
}
const encode = (value: unknown) => Buffer.from(JSON.stringify(value)).toString('base64url');
/** Only this service holds the Firebase sending credential; never APK or customer BFF. */
export class FcmTransport implements PushTransport {
  private account: Account;
  private cached?: { value: string; until: number };
  private loading?: Promise<string>;
  // WorkerGlobalScope.fetch rejects a service instance as its receiver. An
  // arrow calls the native global correctly; Node and injected fakes hid this.
  constructor(accountJson: string, private http: typeof fetch = (input, init) => fetch(input, init), private now = Date.now) {
    const value = JSON.parse(accountJson);
    if (!/^[a-z][a-z0-9-]{4,61}[a-z0-9]$/.test(value.project_id) || !/^[^@\s]+@[^@\s]+\.iam\.gserviceaccount\.com$/.test(value.client_email) || typeof value.private_key !== 'string') throw Error('Invalid Firebase service configuration');
    this.account = { project_id: value.project_id, client_email: value.client_email, private_key: value.private_key };
    if (createPrivateKey(value.private_key).asymmetricKeyType !== 'rsa') throw Error('Expected RSA Firebase credential');
  }
  private async json(response: Response) {
    const reader = response.body?.getReader(); if (!reader) throw Error('Empty upstream response');
    let data = Buffer.alloc(0);
    try { for (;;) { const next = await reader.read(); if (next.done) break; if (data.length + next.value.length > 16_384) throw Error('Upstream response limit'); data = Buffer.concat([data, next.value]); } }
    finally { await reader.cancel().catch(() => {}); }
    return JSON.parse(data.toString());
  }
  private async accessToken(): Promise<string> {
    if (this.cached && this.cached.until > this.now()) return this.cached.value;
    return this.loading ??= this.authorize().finally(() => { this.loading = undefined; });
  }
  private async authorize() {
    const seconds = Math.floor(this.now() / 1000);
    const header = encode({ alg: 'RS256', typ: 'JWT' });
    const claim = encode({ iss: this.account.client_email, scope: 'https://www.googleapis.com/auth/firebase.messaging', aud: 'https://oauth2.googleapis.com/token', iat: seconds, exp: seconds + 3600 });
    const body = `${header}.${claim}`;
    const assertion = `${body}.${sign('RSA-SHA256', Buffer.from(body), this.account.private_key).toString('base64url')}`;
    // workerd supports manual/follow only. Refuse redirects explicitly so the
    // signed assertion can never be forwarded to a Location supplied upstream.
    const response = await this.http('https://oauth2.googleapis.com/token', { method: 'POST', redirect: 'manual', signal: AbortSignal.timeout(10_000), headers: { 'content-type': 'application/x-www-form-urlencoded' }, body: new URLSearchParams({ grant_type: 'urn:ietf:params:oauth:grant-type:jwt-bearer', assertion }) });
    if (response.status >= 300 && response.status < 400) throw new FcmFailure('authorization', response.status);
    const result = await this.json(response);
    if (!response.ok || typeof result.access_token !== 'string' || result.access_token.length > 8192 || !Number.isFinite(result.expires_in)) throw new FcmFailure('authorization', response.status);
    this.cached = { value: result.access_token, until: this.now() + Math.max(0, Math.min(result.expires_in - 60, 3540)) * 1000 };
    return result.access_token as string;
  }
  async send(token: string, data: Record<string, string>): Promise<'accepted' | 'invalid' | 'retry'> {
    let access: string;
    try { access = await this.accessToken(); }
    catch (error) {
      // OAuth cannot have dispatched this event. Preserve this distinction even
      // for timeouts, malformed JSON and bounded response-reader failures.
      if (error instanceof FcmFailure) throw error;
      throw new FcmFailure('authorization', 0, true, { cause: error });
    }
    const response = await this.http(`https://fcm.googleapis.com/v1/projects/${this.account.project_id}/messages:send`, {
      method: 'POST', redirect: 'manual', signal: AbortSignal.timeout(10_000),
      headers: { authorization: `Bearer ${access}`, 'content-type': 'application/json' },
      // Data-only: Android validates/decrypts before showing a native notification.
      body: JSON.stringify({ message: { token, data, android: { priority: 'HIGH', ttl: data.kind === 'enrollment' ? '600s' : '3600s' } } }),
    });
    if (response.status >= 300 && response.status < 400) throw new FcmFailure('delivery', response.status, true);
    if (response.status === 401) this.cached = undefined;
    let result: any;
    try { result = await this.json(response); }
    catch (error) {
      // A non-success HTTP status is a definite rejection even if its body is
      // unreadable. A malformed success can have been accepted and stays unknown.
      if (!response.ok) throw new FcmFailure('delivery', response.status, true, { cause: error });
      throw error;
    }
    if (response.ok && typeof result?.name === 'string') return 'accepted';
    const details = Array.isArray(result?.error?.details) ? result.error.details : [];
    if (details.some((value: any) => value && value['@type'] === 'type.googleapis.com/google.firebase.fcm.v1.FcmError' && value.errorCode === 'UNREGISTERED')) return 'invalid';
    if ([401, 429, 500, 503].includes(response.status)) return 'retry';
    // Configuration and payload failures are not proof of an invalid phone token.
    throw new FcmFailure('delivery', response.status, !response.ok);
  }
}
