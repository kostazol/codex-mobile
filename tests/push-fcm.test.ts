import test from 'node:test';
import assert from 'node:assert/strict';
import { generateKeyPairSync, verify } from 'node:crypto';
import { FcmTransport, FcmFailure } from '../services/push-relay/fcm.js';

test('default FCM transport does not call worker global fetch with the service object as receiver', async () => {
  const original = globalThis.fetch;
  const keys = generateKeyPairSync('rsa', { modulusLength: 2048 });
  globalThis.fetch = async function (this: unknown, url) {
    // WorkerGlobalScope.fetch performs this brand check; ordinary Node fetch
    // and injected arrow-function fakes do not, which hid the deployed failure.
    if (this != null && this !== globalThis) throw new TypeError('Illegal invocation');
    return Response.json(String(url).includes('oauth2') ? { access_token: 'synthetic', expires_in: 3600 } : { name: 'synthetic-message' });
  } as typeof fetch;
  try {
    const transport = new FcmTransport(JSON.stringify({ project_id: 'test-project', client_email: 'push@test-project.iam.gserviceaccount.com', private_key: keys.privateKey.export({ format: 'pem', type: 'pkcs8' }) }));
    assert.equal(await transport.send('synthetic-token', { kind: 'event', sealed: 'opaque' }), 'accepted');
  } finally { globalThis.fetch = original; }
});

test('FCM uses fixed OAuth/HTTP-v1 destinations, a signed narrow-scope JWT, cached token and data-only messages', async () => {
  const keys = generateKeyPairSync('rsa', { modulusLength: 2048 });
  const calls: string[] = [];
  const transport = new FcmTransport(JSON.stringify({ project_id: 'test-project', client_email: 'push@test-project.iam.gserviceaccount.com', private_key: keys.privateKey.export({ format: 'pem', type: 'pkcs8' }) }), (async (url, init) => {
    calls.push(String(url));
    assert.equal(init?.redirect, 'manual');
    if (String(url).includes('oauth2')) {
      const jwt = new URLSearchParams(String(init?.body)).get('assertion')!.split('.');
      assert.equal(verify('RSA-SHA256', Buffer.from(jwt.slice(0, 2).join('.')), keys.publicKey, Buffer.from(jwt[2]!, 'base64url')), true);
      const claim = JSON.parse(Buffer.from(jwt[1]!, 'base64url').toString());
      assert.equal(claim.scope, 'https://www.googleapis.com/auth/firebase.messaging');
      return Response.json({ access_token: 'synthetic', expires_in: 3600 });
    }
    assert.equal(url, 'https://fcm.googleapis.com/v1/projects/test-project/messages:send');
    const message = JSON.parse(String(init?.body)).message;
    assert.equal(message.notification, undefined);
    assert.equal(message.android.ttl, '3600s');
    assert.equal(message.data.sealed, 'opaque');
    return Response.json({ name: 'projects/test-project/messages/1' });
  }) as typeof fetch);
  assert.equal(await transport.send('synthetic-token', { kind: 'event', sealed: 'opaque' }), 'accepted');
  assert.equal(await transport.send('synthetic-token', { kind: 'event', sealed: 'opaque' }), 'accepted');
  assert.equal(calls.length, 3);
});

test('OAuth and FCM redirects fail closed without following or parsing the untrusted response', async () => {
  const keys = generateKeyPairSync('rsa', { modulusLength: 2048 });
  const account = JSON.stringify({ project_id: 'test-project', client_email: 'push@test-project.iam.gserviceaccount.com', private_key: keys.privateKey.export({ format: 'pem', type: 'pkcs8' }) });
  for (const stage of ['authorization', 'delivery'] as const) {
    let calls = 0;
    const sender = new FcmTransport(account, (async (_url, init) => {
      calls++; assert.equal(init?.redirect, 'manual');
      if (stage === 'delivery' && calls === 1) return Response.json({ access_token: 'synthetic', expires_in: 3600 });
      return new Response('not JSON, must not be read', { status: 307, headers: { location: 'https://untrusted.invalid/receive' } });
    }) as typeof fetch);
    await assert.rejects(sender.send('synthetic-device', { kind: 'test' }), (error: unknown) => error instanceof FcmFailure && error.stage === stage && error.status === 307 && error.rejected);
    assert.equal(calls, stage === 'authorization' ? 1 : 2);
  }
});

test('malformed OAuth is classified as known non-delivery and retains its bounded parser cause', async () => {
  const keys = generateKeyPairSync('rsa', { modulusLength: 2048 });
  const sender = new FcmTransport(JSON.stringify({ project_id: 'test-project', client_email: 'push@test-project.iam.gserviceaccount.com', private_key: keys.privateKey.export({ format: 'pem', type: 'pkcs8' }) }), (async () => new Response('not JSON')) as typeof fetch);
  await assert.rejects(sender.send('synthetic-device', { kind: 'test' }), (error: unknown) => error instanceof FcmFailure && error.stage === 'authorization' && error.status === 0 && error.rejected && error.cause instanceof SyntaxError);
});
