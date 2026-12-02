import test from 'node:test';
import assert from 'node:assert/strict';
import { forwardRelay } from '../services/push-relay/edge.js';

const key = 'a'.repeat(64), env = { RELAY_ORIGIN: 'https://192.0.2.10:8443', RELAY_GATEWAY_KEY: key };
function incoming(path = '/v1/push', method = 'POST', origin?: string) {
  return new Request('https://push.example' + path, { method, headers: { 'cf-connecting-ip': '203.0.113.7',
    'x-codex-relay-key': 'caller-key', 'x-codex-relay-ip': '198.51.100.8', 'x-forwarded-for': '198.51.100.9',
    authorization: 'Bearer synthetic-client', cookie: 'synthetic-cookie', 'content-type': 'application/json', ...(origin === undefined ? {} : { origin }) },
  ...(method === 'GET' ? {} : { body: '{"v":1,"opaque":"exact original bytes"}' }) });
}
test('relay edge forwards exact opaque bytes to one fixed TLS origin and replaces all caller ingress authority', async () => {
  let calls = 0;
  const response = await forwardRelay(incoming('/v1/push?trace=opaque'), env, async (url, options) => {
    calls++; assert.equal(String(url), 'https://192.0.2.10:8443/v1/push?trace=opaque'); assert.equal(options?.redirect, 'manual');
    const headers = new Headers(options?.headers); assert.equal(headers.get('x-codex-relay-key'), key); assert.equal(headers.get('x-codex-relay-ip'), '203.0.113.7');
    for (const header of ['authorization', 'cookie', 'cf-connecting-ip', 'x-forwarded-for', 'host']) assert.equal(headers.get(header), null);
    assert.equal(await new Response(options?.body).text(), '{"v":1,"opaque":"exact original bytes"}');
    return new Response('{"unchanged":true}', { status: 202, headers: { 'content-type': 'application/json', 'x-private-upstream': 'not public', 'set-cookie': 'private' } });
  });
  assert.equal(calls, 1); assert.equal(response.status, 202); assert.equal(await response.text(), '{"unchanged":true}');
  assert.equal(response.headers.get('cache-control'), 'no-store'); assert.equal(response.headers.get('x-private-upstream'), null); assert.equal(response.headers.get('set-cookie'), null);
});
test('relay edge preserves browser origin denial and never resolves a caller path as another host', async () => {
  let calls = 0;
  const response = await forwardRelay(incoming('//evil.invalid/v1/push', 'POST', 'https://browser.invalid'), env, async (url, options) => {
    calls++; const target = new URL(String(url)); assert.equal(target.origin, 'https://192.0.2.10:8443'); assert.equal(target.pathname, '//evil.invalid/v1/push');
    assert.equal(new Headers(options?.headers).get('origin'), 'https://browser.invalid'); return Response.json({ error: 'browser_forbidden' }, { status: 403 });
  });
  assert.equal(calls, 1); assert.equal(response.status, 403);
});
test('relay edge refuses invalid configuration missing provider ingress and redirects without retrying or disclosing failures', async () => {
  let calls = 0; const never = async () => { calls++; throw Error('must not run'); };
  for (const bad of [{}, { ...env, RELAY_ORIGIN: 'http://192.0.2.10:8443' }, { ...env, RELAY_ORIGIN: 'https://user:private@origin.invalid' },
    { ...env, RELAY_ORIGIN: 'https://origin.invalid/path' }, { ...env, RELAY_GATEWAY_KEY: 'short' }]) {
    const response = await forwardRelay(incoming(), bad, never); assert.equal(response.status, 503); assert.equal((await response.json() as {error:string}).error,'push_unconfigured');
  }
  const noPeer = new Request('https://push.example/healthz'); assert.equal((await forwardRelay(noPeer, env, never)).status, 403); assert.equal(calls, 0);
  let redirects = 0;
  const redirected = await forwardRelay(incoming('/healthz', 'GET'), env, async (_url, options) => {
    redirects++; assert.equal(options?.body, null); return new Response('private redirect', { status: 307, headers: { location: 'https://evil.invalid' } });
  });
  assert.equal(redirected.status, 503); assert.equal(redirects, 1); assert.equal(redirected.headers.get('location'), null); assert.doesNotMatch(await redirected.text(), /evil|private redirect/);
  let failures = 0; const failed = await forwardRelay(incoming(), env, async () => { failures++; throw Error('synthetic secret upstream error'); });
  assert.equal(failures, 1); assert.equal(failed.status, 503); assert.doesNotMatch(await failed.text(), /synthetic secret/);
});
test('relay edge bounds upstream bytes and hides non-API error pages without touching signed request bytes', async () => {
  let calls = 0;
  for (const upstream of [new Response('private proxy error', { status: 502, headers: { 'content-type': 'text/html' } }),
    new Response('a'.repeat(4097), { headers: { 'content-type': 'application/json' } })]) {
    const response = await forwardRelay(incoming(), env, async () => { calls++; return upstream; });
    assert.equal(response.status, 503); assert.equal(await response.text(), '{"error":"service_unavailable"}');
  }
  assert.equal(calls, 2);
});
