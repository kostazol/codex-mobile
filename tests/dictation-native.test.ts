import test from 'node:test';
import assert from 'node:assert/strict';
import { transcribeNative, type DictationAuth } from '#legacy-bff/codex/dictation';
import { ReadRpc } from '#legacy-bff/codex/rpc';
import { HttpError } from '#legacy-bff/domain';

const token = (account = 'synthetic-account') => `fixture.${Buffer.from(JSON.stringify({ exp: Math.floor(Date.now() / 1000) + 3600, 'https://api.openai.com/auth': { chatgpt_account_id: account } })).toString('base64url')}.fixture`;
const auth = (): DictationAuth => ({ account: { account: { type: 'chatgpt' }, workspaceRouting: { chatgptAccountId: 'synthetic-account', backendOrigin: 'https://chatgpt.com', accountRoutingOverride: 'NO_CONSTRAINT' } }, requirements: { requirements: null }, auth: { authMethod: 'chatgpt', authToken: token() } });
const signal = () => new AbortController().signal;

test('native dictation uses audited multipart endpoint and PC authorization only', async () => {
  let calls = 0, verified = 0;
  const fixture = auth(), audio = Buffer.from('synthetic canonical WAV supplied by validated route');
  const fetcher = (async (url: URL | RequestInfo, init?: RequestInit) => {
    calls++; assert.equal(String(url), 'https://chatgpt.com/backend-api/transcribe'); assert.equal(init?.method, 'POST'); assert.equal(init?.redirect, 'error');
    const headers = new Headers(init?.headers); assert.equal(headers.get('Authorization'), `Bearer ${fixture.auth.authToken}`); assert.equal(headers.get('ChatGPT-Account-Id'), 'synthetic-account');
    const body = init?.body as Buffer; assert.ok(body.includes(audio)); assert.ok(body.includes('filename="codex.wav"')); assert.ok(body.includes('Content-Type: audio/wav')); assert.ok(body.includes('name="language"\r\n\r\nen-US'));
    assert.ok(!body.includes('name="model"')); assert.ok(!body.includes(fixture.auth.authToken));
    return new Response(JSON.stringify({ text: 'Synthetic native transcript.', asset_pointer: 'must not leave PC' }));
  }) as typeof fetch;
  assert.equal(await transcribeNative(audio, 'en-US', signal(), async () => fixture, async () => { verified++; }, fetcher), 'Synthetic native transcript.');
  assert.equal(calls, 1); assert.equal(verified, 2);
  await assert.rejects(new ReadRpc('unused').request('getAuthStatus', { includeToken: true }), (error: any) => error.code === 'rpc_forbidden');
});

test('native dictation rejects unsafe routing, mismatched accounts and managed network requirements before upload', async () => {
  const fixtures = [auth(), auth(), auth(), auth(), auth()];
  fixtures[0]!.account.workspaceRouting.backendOrigin = 'https://attacker.invalid';
  fixtures[1]!.auth.authToken = token('other-account');
  fixtures[2]!.requirements.requirements = { application: { network: { proxy: 'do not bypass' } } };
  fixtures[3]!.auth.authMethod = 'apikey';
  fixtures[4]!.account.workspaceRouting.backendOrigin = 'https://chatgpt.com:444';
  for (const fixture of fixtures) {
    await assert.rejects(transcribeNative(Buffer.alloc(0), undefined, signal(), async () => fixture, async () => {}, (async () => { assert.fail('must not upload'); }) as typeof fetch));
  }
});

test('native dictation bounds response and errors, never retries upload or returns revoked text', async () => {
  for (const response of [new Response('private service details', { status: 500 }), new Response(JSON.stringify({ text: 'x'.repeat(16385) })), new Response('x'.repeat(65537)), new Response('malformed')]) {
    let calls = 0;
    await assert.rejects(transcribeNative(Buffer.alloc(0), undefined, signal(), async () => auth(), async () => {}, (async () => { calls++; return response; }) as typeof fetch), (error: any) => error instanceof HttpError && !error.message.includes('private service details'));
    assert.equal(calls, 1);
  }
  let checks = 0;
  await assert.rejects(transcribeNative(Buffer.alloc(0), undefined, signal(), async () => auth(), async () => { if (++checks === 2) throw new HttpError(401, 'unauthorized', 'Account changed.'); }, (async () => new Response(JSON.stringify({ text: 'Must not return.' }))) as typeof fetch), (error: any) => error.code === 'unauthorized');
});
