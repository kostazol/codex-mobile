import { createHash, createPublicKey, sign, randomUUID, type KeyObject } from 'node:crypto';

export type PublicKey = { kty: 'EC'; crv: 'P-256'; x: string; y: string };
export type Envelope = { v: 1; publicKey: PublicKey; issuedAt: number; requestId: string; action: string; payload: unknown; signature: string };
export const digest = (value: string) => createHash('sha256').update(value).digest('hex');
export function publicJwk(key: KeyObject): PublicKey {
  const jwk = (key.type === 'private' ? createPublicKey(key) : key).export({ format: 'jwk' });
  if (jwk.kty !== 'EC' || jwk.crv !== 'P-256' || !jwk.x || !jwk.y) throw Error('Unsupported signing key');
  return { kty: 'EC', crv: 'P-256', x: jwk.x, y: jwk.y };
}
export function publicIdentity(key: KeyObject | PublicKey) {
  const jwk = 'export' in key ? publicJwk(key) : key;
  return digest(`P-256:${jwk.x}:${jwk.y}`);
}
function signingBytes(value: Omit<Envelope, 'signature'>) {
  return Buffer.from(`codex-mobile-push-v1\n${publicIdentity(value.publicKey)}\n${value.issuedAt}\n${value.requestId}\n${value.action}\n${JSON.stringify(value.payload)}`);
}
export function signedEnvelope(key: KeyObject, action: string, payload: unknown, now = Date.now(), requestId: string = randomUUID()): Envelope {
  const value = { v: 1 as const, publicKey: publicJwk(key), issuedAt: now, requestId, action, payload };
  return { ...value, signature: sign('sha256', signingBytes(value), { key, dsaEncoding: 'ieee-p1363' }).toString('base64url') };
}
export async function verifyEnvelope(value: Envelope, now: number): Promise<string | null> {
  try {
    if (value.v !== 1 || !Number.isSafeInteger(value.issuedAt) || Math.abs(now - value.issuedAt) > 120_000 ||
      !/^[a-zA-Z0-9_-]{16,80}$/.test(value.requestId) || !['register', 'confirm', 'send', 'revoke', 'status'].includes(value.action) ||
      Object.keys(value).sort().join() !== 'action,issuedAt,payload,publicKey,requestId,signature,v' ||
      Object.keys(value.publicKey).sort().join() !== 'crv,kty,x,y' || value.publicKey.kty !== 'EC' || value.publicKey.crv !== 'P-256' ||
      !/^[A-Za-z0-9_-]{43}$/.test(value.publicKey.x) || !/^[A-Za-z0-9_-]{43}$/.test(value.publicKey.y) ||
      !/^[A-Za-z0-9_-]{86}$/.test(value.signature)) return null;
    // Use the native Web Crypto API: workerd's Node verify wrapper does not
    // accept the Node KeyObject/dsaEncoding combination that works on the PC.
    const key = await crypto.subtle.importKey('jwk', value.publicKey, { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify']);
    const valid = await crypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, key, Uint8Array.from(Buffer.from(value.signature, 'base64url')), Uint8Array.from(signingBytes(value)));
    return valid ? publicIdentity(value.publicKey) : null;
  } catch { return null; }
}
