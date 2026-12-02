import test from 'node:test';
import assert from 'node:assert/strict';
import { ReadRpc } from '#legacy-bff/codex/rpc';
import { revision } from '#legacy-bff/domain';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import { LocalAccountSource, localChatgptCredential } from '#legacy-bff/codex/local-account';
import { mkdtemp, writeFile, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';

const credentials = (id: string, token = id) => ({ account: { account: { type: 'chatgpt', email: 'same@example.invalid' }, workspaceRouting: { chatgptAccountId: id } }, auth: { authMethod: 'chatgpt', authToken: `fixture.${Buffer.from(JSON.stringify({ exp: Date.now() / 1000 + 3600, 'https://api.openai.com/auth': { chatgpt_account_id: id } })).toString('base64url')}.${token}` }, requirements: { requirements: null } });
test('local account synchronization replaces stale daemon auth once without replaying session commands', async () => {
  const rpc = new ReadRpc('unused', undefined, 'proxy'), native: any = rpc;
  native.ready = Promise.resolve();
  let current = credentials('old'), disk = credentials('new'), stamp = 'new-file', logins = 0, forced = 0;
  native.accountSource = { revision: async () => stamp, credentials: async (refresh: boolean) => { if (refresh) forced++; return { value: disk, revision: stamp }; }, close() {} };
  native.dispatch = async (method: string, params: any) => {
    if (method === 'account/read') return current.account;
    if (method === 'getAuthStatus') return current.auth;
    assert.equal(method, 'account/login/start'); assert.equal(params.type, 'chatgptAuthTokens');
    assert.equal(params.chatgptAccountId, disk.account.workspaceRouting.chatgptAccountId);
    assert.equal(params.accessToken, disk.auth.authToken); current = disk; logins++; return { type: 'chatgptAuthTokens' };
  };
  await Promise.all(Array.from({ length: 5 }, () => native.synchronizeAccount()));
  assert.equal(logins, 1); assert.equal(current.account.workspaceRouting.chatgptAccountId, 'new');
  await native.synchronizeAccount(); assert.equal(logins, 1);
  disk = credentials('new', 'expired-refresh'); native.accountRefreshAfter = 0;
  await native.synchronizeAccount(); assert.equal(forced, 1, 'Quota/dictation must refresh before native tokens expire even without a new auth file'); assert.equal(logins, 2);
  disk = credentials('new', 'rotated'); stamp = 'rotated-file';
  await native.synchronizeAccount(); assert.equal(logins, 3, 'Same-account re-login must replace a revoked old credential too');
  rpc.close();
});

test('account epoch includes the selected workspace even when the email is unchanged', async () => {
  const adapter = new ServerCodex('unused'); (adapter as any).ready = Promise.resolve();
  let selected = 'first';
  adapter.rpc.request = async () => credentials(selected).account;
  const first = await adapter.identity(); selected = 'second'; const second = await adapter.identity();
  assert.notEqual(first, second, 'A same-email workspace/account switch must invalidate source-scoped state');
  assert.notEqual(first, revision({ type: 'chatgpt', email: 'same@example.invalid' }));
  await adapter.close();
});

test('account synchronization rejects racing or invalid credentials and never reads local credentials for a remote server', async () => {
  const rpc = new ReadRpc('unused', undefined, 'proxy'), native: any = rpc; native.ready = Promise.resolve();
  let stamp = 'first', writes = 0;
  native.accountSource = { revision: async () => stamp, credentials: async () => { stamp = 'changed'; return { value: credentials('new'), revision: 'first' }; }, close() {} };
  native.dispatch = async () => { writes++; return { authToken: credentials('old').auth.authToken }; };
  await assert.rejects(rpc.synchronizeAccount(), { code: 'source_changed' }); assert.equal(writes, 1);
  const invalid = credentials('new'); invalid.account.workspaceRouting.chatgptAccountId = 'different';
  assert.throws(() => localChatgptCredential(invalid), { code: 'codex_auth_unavailable' });
  rpc.close();
  const remote = new ReadRpc('unused', 'ws://127.0.0.1:55555'), remoteNative: any = remote; remoteNative.ready = Promise.resolve();
  remoteNative.accountSource = { revision: async () => { assert.fail('Remote account authority belongs to that server'); }, close() {} };
  await remote.synchronizeAccount(); remote.close();
});

test('native external-token refresh stays on the PC and rejects a different account during a running request', async () => {
  const rpc = new ReadRpc('unused', undefined, 'proxy'), native: any = rpc, replies: any[] = [];
  let source = credentials('current'), refreshes = 0;
  native.accountSource = { revision: async () => 'file', credentials: async (refresh: boolean) => { assert.equal(refresh, true); refreshes++; return { value: source, revision: 'file' }; }, close() {} };
  native.write = (line: string) => replies.push(JSON.parse(line));
  await native.refreshLocalAccount(51, 'current');
  assert.equal(replies[0].id, 51); assert.equal(replies[0].result.accessToken, source.auth.authToken);
  source = credentials('different'); await native.refreshLocalAccount(52, 'current');
  assert.equal(replies[1].id, 52); assert.ok(replies[1].error); assert.ok(!JSON.stringify(replies[1]).includes(source.auth.authToken)); assert.equal(refreshes, 2);
  rpc.close();
});

test('one native refresh broadcast cannot rotate the managed credential independently in two proxy clients', async () => {
  let refreshes = 0; const replies: any[] = [];
  const source = { revision: async () => 'same-file', credentials: async () => { refreshes++; await new Promise(resolve => setTimeout(resolve, 5)); return { value: credentials('current'), revision: 'same-file' }; }, close() {} };
  const first: any = new ReadRpc('same-native-daemon', undefined, 'proxy'), second: any = new ReadRpc('same-native-daemon', undefined, 'proxy');
  for (const client of [first, second]) { client.accountSource = source; client.write = (line: string) => replies.push(JSON.parse(line)); }
  await Promise.all([first.refreshLocalAccount('synthetic-refresh', 'current'), second.refreshLocalAccount('synthetic-refresh', 'current')]);
  assert.equal(refreshes, 1); assert.equal(replies.length, 2); assert.equal(replies[0].result.accessToken, replies[1].result.accessToken);
  first.close(); second.close();
});

test('managed native credential reader reloads only its own read-only process after disk login changes', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-account-source-')), file = path.join(directory, 'auth.json');
  let created = 0, closed = 0, starts = 0, refreshes = 0;
  const source = new LocalAccountSource(() => { const id = ++created; return { start: async () => { starts++; }, dictationAuth: async () => credentials(String(id)), request: async (method, params) => { assert.equal(method, 'account/read'); assert.deepEqual(params, { refreshToken: true }); refreshes++; }, close: () => { closed++; } }; }, file);
  try {
    await writeFile(file, 'first synthetic login');
    assert.equal((await source.credentials()).value.account.workspaceRouting.chatgptAccountId, '1');
    await Promise.all([source.credentials(), source.credentials()]); assert.equal(created, 1);
    await writeFile(file, 'second synthetic login');
    assert.equal((await source.credentials(true)).value.account.workspaceRouting.chatgptAccountId, '2');
    assert.equal(created, 2); assert.equal(closed, 1); assert.equal(refreshes, 1); assert.equal(starts, 4);
    await writeFile(file, Buffer.alloc(256 * 1024 + 1)); await assert.rejects(source.revision(), { code: 'codex_auth_unavailable' });
  } finally { source.close(); await rm(directory, { recursive: true }); }
});
