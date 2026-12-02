import { randomBytes, randomUUID, createHash } from 'node:crypto';
import { mkdir, readFile } from 'node:fs/promises';
import path from 'node:path';
import { LIMITS, type Identity, type Session } from '../../contracts/types.js';
import { HttpError } from './domain.js';
import { writePrivateFile } from './private-file.js';
const hash = (s: string) => createHash('sha256').update(s).digest('hex');
const token = () => randomBytes(32).toString('base64url');
// API v1 requires a numeric expiry. This valid date is a compatibility sentinel,
// never an authorization deadline; the hashed device credential has no expiry.
const PERMANENT_DEVICE_EXPIRY = 253402300799999;
interface Device { id: string; name: string; accessHash: string; refreshHash: string; accessExpiresAt: number; refreshExpiresAt: number; revoked: boolean }
interface Data { schema: 1; serverId: string; accountEpoch: string; sourceEpoch?: string; devices: Device[]; enrollments: { hash: string; expiresAt: number }[] }
type LoginInput = { kind: 'pair'; secret: string; deviceName: string; operationId: string } | { kind: 'refresh'; refreshToken: string; operationId: string };

function decodeAuthState(json: string): Data {
  const state = JSON.parse(json) as Partial<Data> | null;
  if (state?.schema !== 1) throw new Error('Unsupported authentication state schema; preserve the file and migrate explicitly.');
  const identifier = (value: unknown) => typeof value === 'string' && value.length > 0;
  const digest = (value: unknown) => typeof value === 'string' && /^[0-9a-f]{64}$/.test(value);
  const timestamp = (value: unknown) => typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
  if (!identifier(state.serverId) || !identifier(state.accountEpoch) ||
      (state.sourceEpoch !== undefined && !identifier(state.sourceEpoch)) ||
      !Array.isArray(state.devices) || !state.devices.every(device => device &&
        identifier(device.id) && typeof device.name === 'string' && typeof device.revoked === 'boolean' &&
        digest(device.accessHash) && digest(device.refreshHash) &&
        timestamp(device.accessExpiresAt) && timestamp(device.refreshExpiresAt)) ||
      !Array.isArray(state.enrollments) || !state.enrollments.every(enrollment =>
        enrollment && digest(enrollment.hash) && timestamp(enrollment.expiresAt))) {
    throw new Error('Invalid authentication state; preserve the file and restore it explicitly.');
  }
  return state as Data;
}

export class Auth {
  private data!: Data;
  private gate: Promise<unknown> = Promise.resolve();
  private replies = new Map<string, { requestHash: string; expiresAt: number; session: Session }>();
  private limits = new Map<string, { count: number; until: number }>();
  private denied = new Set<string>();
  constructor(private directory: string, private now = Date.now, private write: typeof writePrivateFile = writePrivateFile) {}
  async initialize(epoch?: string) {
    await mkdir(this.directory, { recursive: true, mode: 0o700 });
    try {
      this.data = decodeAuthState(await readFile(path.join(this.directory, 'devices.json'), 'utf8'));
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
      this.data = { schema: 1, serverId: randomUUID(), accountEpoch: randomUUID(), ...(epoch ? { sourceEpoch: epoch } : {}), devices: [], enrollments: [] };
    }
    // accountEpoch is the legacy wire name for the stable host pairing namespace.
    // Preserve existing values/tokens on upgrade; it no longer follows Codex login.
    for (const device of this.data.devices) if (!device.revoked) device.refreshExpiresAt = PERMANENT_DEVICE_EXPIRY;
    await this.save();
  }
  get identity() { return { apiVersion: 1 as const, serverId: this.data.serverId, accountEpoch: this.data.accountEpoch }; }
  get sourceEpoch() { return this.data.sourceEpoch ?? this.data.accountEpoch; }
  private async save(next: Data = this.data) {
    const destination = path.join(this.directory, 'devices.json');
    try { await this.write(destination, JSON.stringify(next)); }
    catch { throw new HttpError(503, 'auth_storage_unavailable', 'The PC could not save device authorization. Check disk storage and retry. Existing pairing keys were kept.', true); }
    this.data = next;
  }
  private serial<T>(fn: () => Promise<T>): Promise<T> {
    const work = this.gate.then(fn); this.gate = work.catch(() => {}); return work;
  }
  async setSourceEpoch(epoch: string) {
    return this.serial(async () => {
      if (this.data.sourceEpoch !== epoch) {
        await this.save({ ...this.data, sourceEpoch: epoch });
      }
    });
  }
  rate(key: string, max = 10) {
    const now = this.now();
    for (const [k, v] of this.limits) if (v.until <= now) this.limits.delete(k);
    const current = this.limits.get(key) || { count: 0, until: now + 60000 };
    current.count++; this.limits.set(key, current);
    if (current.count > max) throw new HttpError(429, 'rate_limited', 'Wait one minute before retrying.', true);
  }
  /** Unknown credentials consume only their socket peer's failed-login budget.
   * A proxy may represent every phone; valid credentials must never share that
   * anonymous budget or trust an attacker-supplied forwarding header. */
  admitLogin(peer: string, input: LoginInput) {
    const failed = () => this.rate(`login-failed:${peer}`);
    const requestHash = hash(input.kind === 'pair' ? JSON.stringify([input.secret, input.deviceName]) : input.refreshToken);
    let prior: Session | undefined;
    try { prior = this.cached(`${input.kind}:${input.operationId}`, requestHash); }
    catch (error) { failed(); throw error; }
    if (prior) { this.rate(`login-device:${prior.deviceId}`); return; }
    if (input.kind === 'refresh') {
      const device = this.data.devices.find(d => d.refreshHash === requestHash);
      if (!device) { failed(); throw new HttpError(401, 'refresh_invalid', 'The server does not recognize this device credential.'); }
      if (device.revoked || this.denied.has(device.id)) throw new HttpError(401, 'device_revoked', 'This device was explicitly revoked. Pair again to restore access.');
      this.rate(`login-device:${device.id}`);
    } else {
      const key = hash(input.secret);
      if (!this.data.enrollments.some(e => e.hash === key && e.expiresAt > this.now())) {
        failed(); throw new HttpError(401, 'enrollment_invalid', 'Registration secret is invalid, used or expired.');
      }
      this.rate(`login-enrollment:${key}`);
    }
  }
  async enrollment() {
    return this.serial(async () => {
      const secret = token(); const expiresAt = this.now() + LIMITS.enrollMs;
      const enrollments = [...this.data.enrollments.filter(e => e.expiresAt > this.now()).slice(-3), { hash: hash(secret), expiresAt }];
      await this.save({ ...this.data, enrollments }); return { secret, expiresAt };
    });
  }
  authorize(access: string | undefined) {
    if (!access) throw new HttpError(401, 'unauthorized', 'A valid device access token is required.');
    const key = hash(access);
    const device = this.data.devices.find(d => d.accessHash === key);
    if (!device) throw new HttpError(401, 'unauthorized', 'A valid device access token is required.');
    if (device.revoked || this.denied.has(device.id)) throw new HttpError(401, 'device_revoked', 'This device was explicitly revoked. Pair again to restore access.');
    if (device.accessExpiresAt <= this.now()) throw new HttpError(401, 'access_expired', 'Refresh the device access token.');
    return device.id;
  }
  private cached(op: string, requestHash: string) {
    for (const [k, v] of this.replies) if (v.expiresAt <= this.now()) this.replies.delete(k);
    const value = this.replies.get(op);
    if (value && value.requestHash !== requestHash) throw new HttpError(409, 'operation_conflict', 'Operation ID was already used with different input.');
    if (value && this.data.devices.some(d => d.id === value.session.deviceId && !d.revoked && !this.denied.has(d.id) && d.accessHash === hash(value.session.accessToken) && d.accessExpiresAt > this.now())) return value.session;
    return undefined;
  }
  private issue(device: Device, refreshToken: string, identity: Identity) {
    const accessToken = token();
    device.accessHash = hash(accessToken); device.accessExpiresAt = this.now() + LIMITS.accessMs;
    const session: Session = { ...identity, deviceId: device.id, accessToken, refreshToken, accessExpiresAt: device.accessExpiresAt, refreshExpiresAt: device.refreshExpiresAt };
    return session;
  }
  private remember(op: string, requestHash: string, session: Session) {
    if (this.replies.size >= 256) this.replies.delete(this.replies.keys().next().value!);
    this.replies.set(op, { session, requestHash, expiresAt: this.now() + 30000 });
  }
  async pair(secret: string, name: string, operationId: string, identity: Identity) {
    return this.serial(async () => {
      const requestHash = hash(JSON.stringify([secret, name])); const key = `pair:${operationId}`;
      const prior = this.cached(key, requestHash); if (prior) return prior;
      const index = this.data.enrollments.findIndex(e => e.hash === hash(secret) && e.expiresAt > this.now());
      if (index < 0) throw new HttpError(401, 'enrollment_invalid', 'Registration secret is invalid, used or expired.');
      const next = structuredClone(this.data);
      next.devices = next.devices.filter(d => !d.revoked);
      if (next.devices.length >= 32) throw new HttpError(409, 'device_limit', 'Revoke an unused device on the PC first.');
      next.enrollments.splice(index, 1);
      const refreshToken = token();
      const device: Device = { id: randomUUID(), name, revoked: false, accessHash: '', refreshHash: hash(refreshToken), accessExpiresAt: 0, refreshExpiresAt: PERMANENT_DEVICE_EXPIRY };
      next.devices.push(device); const session = this.issue(device, refreshToken, identity);
      await this.save(next); this.remember(key, requestHash, session); return session;
    });
  }
  async refresh(refreshToken: string, operationId: string, identity: Identity) {
    return this.serial(async () => {
      const key = `refresh:${operationId}`, requestHash = hash(refreshToken);
      const prior = this.cached(key, requestHash); if (prior) return prior;
      const next = structuredClone(this.data), device = next.devices.find(d => d.refreshHash === requestHash);
      if (!device) throw new HttpError(401, 'refresh_invalid', 'The server does not recognize this device credential.');
      if (device.revoked || this.denied.has(device.id)) throw new HttpError(401, 'device_revoked', 'This device was explicitly revoked. Pair again to restore access.');
      const session = this.issue(device, refreshToken, identity);
      await this.save(next); this.remember(key, requestHash, session); return session;
    });
  }
  devices() { return this.data.devices.filter(d => !d.revoked && !this.denied.has(d.id)).map(d => ({ id: d.id, name: d.name, expiresAt: d.refreshExpiresAt })); }
  async revoke(id: string) {
    return this.serial(async () => {
      const next = structuredClone(this.data), device = next.devices.find(d => d.id === id);
      if (device) { this.denied.add(id); device.revoked = true; }
      await this.save(next); this.denied.delete(id);
    });
  }
}
