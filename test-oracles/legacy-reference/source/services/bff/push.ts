import { createCipheriv, createPrivateKey, generateKeyPairSync, randomBytes, randomUUID, type KeyObject } from 'node:crypto';
import { mkdir, readFile, rename, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { digest, publicIdentity, signedEnvelope } from '../push-relay/protocol.js';
import { clip, HttpError } from './domain.js';

export type PushEvent = { kind: 'completed' | 'input' | 'test'; threadId: string | null; eventId: string; threadTitle?: string | null };
type Device = { token: string; key: string; bindingId: string; active: boolean; registeredAt: number; pendingUntil?: number };
type Outbox = { deviceId: string; bindingId: string; eventId: string; sealed: string; expiresAt: number; retryAt: number; attempts: number };
type State = { version: 1; relay: string; signingKey: string; devices: Record<string, Device>; outbox: Outbox[]; seen: Record<string, number> };
export function sealPush(key: string, bindingId: string, event: PushEvent, serverId: string, now: number) {
  const nonce = randomBytes(12), cipher = createCipheriv('aes-256-gcm', Buffer.from(key, 'base64url'), nonce);
  cipher.setAAD(Buffer.from(`codex-mobile-push-v1:${bindingId}:${event.eventId}`));
  const threadTitle = clip((event.threadTitle ?? '').replace(/[\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]/g, ' ').replace(/\s+/gu, ' ').trim(), 240).text || null;
  const plain = Buffer.from(JSON.stringify({ v: 1, kind: event.kind, threadId: event.threadId, eventId: event.eventId, threadTitle, occurredAt: now, serverId, expiresAt: now + 3_600_000 }));
  return Buffer.concat([nonce, cipher.update(plain), cipher.final(), cipher.getAuthTag()]).toString('base64url');
}
/** All user BFFs share the relay, but each has its own signing key and phone bindings. */
export class PushBridge {
  private state!: State;
  private key!: KeyObject;
  private gate: Promise<unknown> = Promise.resolve();
  private ticking = false;
  private file: string;
  lastError: string | null = null;
  constructor(private directory: string, readonly relay: string, private serverId: string, private authorized: (deviceId: string) => boolean, private http: typeof fetch = fetch, private now = Date.now, private onFailure: () => void = () => {}) {
    const url = new URL(relay);
    if (url.protocol !== 'https:' || url.username || url.password || url.pathname !== '/' || url.search || url.hash) throw Error('Push relay must be an HTTPS origin');
    this.file = path.join(directory, 'push-v1.json');
  }
  async initialize() {
    try { this.state = JSON.parse(await readFile(this.file, 'utf8')); }
    catch (error: any) {
      if (error.code !== 'ENOENT') throw error;
      const key = generateKeyPairSync('ec', { namedCurve: 'prime256v1' }).privateKey;
      this.state = { version: 1, relay: this.relay, signingKey: key.export({ type: 'pkcs8', format: 'pem' }).toString(), devices: {}, outbox: [], seen: {} };
      await this.save();
    }
    if (this.state.version !== 1 || this.state.relay !== this.relay) throw Error('Changing push relay requires explicit device re-enrollment');
    this.key = createPrivateKey(this.state.signingKey);
  }
  private serial<T>(work: () => Promise<T>) { const task = this.gate.then(work); this.gate = task.catch(() => {}); return task; }
  private async save() {
    await mkdir(this.directory, { recursive: true });
    await writeFile(this.file + '.tmp', JSON.stringify(this.state), { mode: 0o600 }); await rename(this.file + '.tmp', this.file);
  }
  async status(deviceId: string) {
    const device = this.state.devices[deviceId];
    return { configured: true, hostId: publicIdentity(this.key), bindingId: digest(`${publicIdentity(this.key)}:${deviceId}`), active: device?.active ?? false, registeredAt: device?.registeredAt ?? null, lastError: this.lastError };
  }
  hasTargets() { return Object.entries(this.state.devices).some(([id, device]) => device.active && this.authorized(id)); }
  private async call(action: string, payload: unknown) {
    const body = JSON.stringify(signedEnvelope(this.key, action, payload, this.now()));
    const result = await this.http(`${this.relay.replace(/\/$/, '')}/v1/push`, { method: 'POST', redirect: 'error', signal: AbortSignal.timeout(25_000), headers: { 'content-type': 'application/json' }, body });
    const reader = result.body?.getReader(); let bytes = Buffer.alloc(0);
    if (reader) try { for (;;) { const part = await reader.read(); if (part.done) break; if (bytes.length + part.value.length > 4096) throw Error('Relay response limit'); bytes = Buffer.concat([bytes, part.value]); } } finally { await reader.cancel().catch(() => {}); }
    const data = JSON.parse(bytes.toString());
    if (action === 'confirm' && result.status === 403 && data.error === 'challenge_invalid') throw new HttpError(409, 'push_challenge_stale', 'Notification challenge has expired or been replaced.');
    if (!result.ok) throw new HttpError(result.status === 410 ? 410 : 503, result.status === 410 ? 'push_token_invalid' : 'push_relay_unavailable', 'Push delivery is temporarily unavailable.', true);
    return data;
  }
  async register(deviceId: string, token: string, key: string, admit?: () => Promise<void>) {
    if (!/^[A-Za-z0-9_:\-]{32,2048}$/.test(token) || !/^[A-Za-z0-9_-]{43}$/.test(key) || Buffer.from(key, 'base64url').length !== 32) throw new HttpError(400, 'invalid_push_registration', 'Invalid notification registration.');
    return this.serial(async () => {
      if (admit) await admit();
      if (!this.authorized(deviceId)) throw new HttpError(401, 'device_revoked', 'Device revoked.');
      const prior = this.state.devices[deviceId];
      if (prior?.token === token && prior.key === key && (prior.active && this.now() - prior.registeredAt < 7 * 86_400_000 || !prior.active && (prior.pendingUntil ?? 0) > this.now())) return this.status(deviceId);
      const bindingId = digest(`${publicIdentity(this.key)}:${deviceId}`);
      this.state.devices[deviceId] = { token, key, bindingId, active: false, registeredAt: this.now() };
      if (prior && prior.key !== key) this.state.outbox = this.state.outbox.filter(row => row.deviceId !== deviceId);
      // Persist before sending challenge; the phone may receive it before HTTP returns.
      await this.save(); await this.call('register', { deviceId, token });
      // onNewToken can race manual enrollment. Keep the accepted proof until its
      // relay TTL expires; a duplicate request must not replace it on the phone.
      this.state.devices[deviceId]!.pendingUntil = this.now() + 600_000;
      await this.save(); return this.status(deviceId);
    });
  }
  async confirm(deviceId: string, bindingId: string, challenge: string, admit?: () => Promise<void>) {
    return this.serial(async () => {
      if (admit) await admit();
      const device = this.state.devices[deviceId];
      if (!this.authorized(deviceId) || !device || device.bindingId !== bindingId) throw new HttpError(403, 'push_binding_mismatch', 'Notification registration changed.');
      if (!/^[A-Za-z0-9_-]{43}$/.test(challenge)) throw new HttpError(400, 'invalid_challenge', 'Invalid notification challenge.');
      if (!device.active) {
        try { await this.call('confirm', { bindingId, challenge }); }
        catch (error) {
          // A delayed old proof is terminal, not a transport retry. Leave the
          // binding inactive and let Android process its next valid proof.
          if (error instanceof HttpError && error.code === 'push_challenge_stale') return this.status(deviceId);
          throw error;
        }
        device.active = true; device.registeredAt = this.now(); delete device.pendingUntil; await this.save();
      }
      return this.status(deviceId);
    });
  }
  async disable(deviceId: string, admit?: () => Promise<void>) {
    await this.serial(async () => {
      if (admit) await admit();
      const row = this.state.devices[deviceId];
      delete this.state.devices[deviceId];
      this.state.outbox = this.state.outbox.filter(item => item.deviceId !== deviceId);
      await this.save();
      // A later enrollment reuses the binding ID and must wait for this revoke.
      if (row) await this.call('revoke', { bindingId: row.bindingId }).catch(() => {
        this.lastError = 'relay_revoke_pending';
        this.onFailure();
      });
    });
  }
  async enqueue(event: PushEvent, onlyDevice?: string, admit?: () => Promise<void | boolean>) {
    return this.serial(async () => {
      if (admit && await admit() === false) return;
      for (const [key, expiry] of Object.entries(this.state.seen)) if (expiry < this.now()) delete this.state.seen[key];
      for (const [deviceId, device] of Object.entries(this.state.devices)) {
        if (!device.active || !this.authorized(deviceId) || onlyDevice && deviceId !== onlyDevice) continue;
        const id = digest(`${deviceId}:${event.eventId}`); if (this.state.seen[id]) continue;
        if (this.state.outbox.length >= 256 || Object.keys(this.state.seen).length >= 10_000) { this.lastError = 'push_outbox_full'; break; }
        this.state.seen[id] = this.now() + 2 * 86_400_000;
        this.state.outbox.push({ deviceId, bindingId: device.bindingId, eventId: event.eventId, sealed: sealPush(device.key, device.bindingId, event, this.serverId, this.now()), expiresAt: this.now() + 3_600_000, retryAt: 0, attempts: 0 });
      }
      await this.save();
    });
  }
  async tick(sourceCurrent?: () => Promise<boolean>) {
    if (this.ticking) return; this.ticking = true;
    try {
      const delivery = await this.serial(async () => {
        this.state.outbox = this.state.outbox.filter(item => item.expiresAt > this.now() && this.authorized(item.deviceId) && this.state.devices[item.deviceId]?.active);
        const next = this.state.outbox.find(item => item.retryAt <= this.now());
        if (next) { next.attempts++; next.retryAt = this.now() + Math.min(300_000, 5000 * 2 ** Math.min(next.attempts, 6)); }
        const device = next && this.state.devices[next.deviceId];
        await this.save();
        return next && device ? { row: next, device } : undefined;
      });
      if (!delivery) return;
      // Device records are replaced on registration and rows are replaced on
      // enqueue. The public binding ID survives both operations.
      const { row, device } = delivery;
      const isCurrent = () => this.state.devices[row.deviceId] === device && device.active &&
        this.authorized(row.deviceId) && this.state.outbox.includes(row);
      if ((sourceCurrent && !await sourceCurrent()) || !isCurrent()) return;
      let receipt: 'accepted' | 'uncertain';
      try {
        const result = await this.call('send', { bindingId: row.bindingId, eventId: row.eventId, sealed: row.sealed });
        if (!['accepted', 'uncertain'].includes(result.delivery)) throw Error('Unknown relay receipt');
        receipt = result.delivery;
      } catch (error) {
        await this.serial(async () => {
          if (!isCurrent()) return;
          this.onFailure();
          this.lastError = error instanceof HttpError ? error.code : 'push_relay_unavailable';
          if (this.lastError === 'push_token_invalid') {
            device.active = false;
            await this.save();
          }
        });
        return;
      }
      await this.serial(async () => {
        if (!this.state.outbox.includes(row)) return;
        const current = isCurrent();
        this.state.outbox = this.state.outbox.filter(item => item !== row);
        await this.save();
        if (!current) return;
        this.lastError = receipt === 'uncertain' ? 'delivery_uncertain' : null;
        if (this.lastError) this.onFailure();
      });
    } finally { this.ticking = false; }
  }
  async clearSource() { await this.serial(async () => { this.state.outbox = []; await this.save(); }); }
  async test(deviceId: string, admit?: () => Promise<void>) {
    await this.enqueue({ kind: 'test', threadId: null, eventId: randomUUID() }, deviceId, async () => {
      if (admit) await admit();
      if (!this.state.devices[deviceId]?.active) throw new HttpError(409, 'push_unconfirmed', 'Confirm notification registration first.');
    });
    await this.tick(admit && (async () => {
      await admit();
      return true;
    }));
    return { queued: true };
  }
}
