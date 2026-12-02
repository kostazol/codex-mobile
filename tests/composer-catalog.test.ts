import test from 'node:test';
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { Ajv } from 'ajv';
import { composerSchema } from '../contracts/schemas.js';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { ReadRpc } from '#legacy-bff/codex/rpc';
import type { MessageRequest } from '../contracts/types.js';

function fixture() {
  const adapter = new RealCodex('unused-test-executable'), calls: string[] = [], commands: any[] = [];
  let account = 'account-a', plugins: () => Promise<any> = async () => ({ marketplaces: [] });
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'synthetic-owner', settings: { model: 'synthetic-model', reasoningEffort: 'high', resumeState: 'resumed' }, mode: 'plan' });
  adapter.status.command = async (_owner, _method, params) => { commands.push(params); };
  adapter.rpc.request = async (method, params: any = {}) => {
    calls.push(method);
    if (method === 'account/read') return { account: { id: account, type: 'chatgpt' } };
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'thread/turns/list') return { data: [] };
    if (method === 'model/list') return { data: [{ model: 'synthetic-model', displayName: 'Synthetic model', supportedReasoningEfforts: [{ reasoningEffort: 'low' }, { reasoningEffort: 'high' }], defaultReasoningEffort: 'low' }] };
    if (method === 'plugin/installed') return plugins();
    throw Error('Unexpected synthetic read');
  };
  const message = (pluginIds: string[] = []): MessageRequest => ({ operationId: randomUUID(), text: 'Synthetic message', model: 'synthetic-model', effort: 'high', pluginIds, attachmentIds: [] });
  return { adapter, calls, commands, message, setPlugins(value: typeof plugins) { plugins = value; }, changeAccount() { account = 'account-b'; } };
}

test('a failed plugin catalog preserves live model choices and plugin-free owner sending', async () => {
  const f = fixture(); f.setPlugins(async () => { throw Error('Private plugin diagnostic C:\\private\\token'); });
  try {
    const options: any = await f.adapter.composer('synthetic');
    assert.deepEqual(options.models.map((value: any) => value.id), ['synthetic-model']);
    assert.deepEqual(options.models[0].efforts, ['low', 'high']);
    assert.equal(options.selectedModel, 'synthetic-model'); assert.equal(options.selectedEffort, 'high'); assert.equal(options.canSend, true);
    assert.equal(options.pluginsAvailable, false); assert.deepEqual(options.plugins, []);
    assert.match(options.pluginsUnavailableReason, /plugin/i); assert.doesNotMatch(JSON.stringify(options), /Private|token|C:\\/);
    assert.equal(new Ajv().validate(composerSchema, options), true);
    await f.adapter.send('synthetic', f.message(), []);
    assert.equal(f.commands.length, 1);
    assert.equal(f.commands[0].turnStart.request.model, 'synthetic-model'); assert.equal(f.commands[0].turnStart.request.effort, 'high');
    assert.equal('collaborationMode' in f.commands[0].turnStart.request, false);
    await assert.rejects(f.adapter.send('synthetic', f.message(['selected-plugin']), []), (error: any) => error.code === 'plugin_catalog_unavailable');
    assert.equal(f.commands.length, 1, 'A selected plugin must never be silently dropped');
  } finally { await f.adapter.close(); }
});

test('unavailable and genuinely empty plugin catalogs remain distinguishable', async () => {
  const f = fixture();
  try {
    const options: any = await f.adapter.composer('synthetic');
    assert.equal(options.pluginsAvailable, true); assert.equal(options.pluginsUnavailableReason, null); assert.deepEqual(options.plugins, []);
    const legacy = { ...options }; delete legacy.pluginsAvailable; delete legacy.pluginsUnavailableReason;
    assert.equal(new Ajv().validate(composerSchema, legacy), true, 'Old BFF composer responses remain valid');
  } finally { await f.adapter.close(); }
  const malformed = fixture(); malformed.setPlugins(async () => ({ marketplaces: [{ plugins: 'invalid-shape' }] }));
  try {
    const options: any = await malformed.adapter.composer('synthetic');
    assert.equal(options.pluginsAvailable, false); assert.equal(options.models.length, 1);
  } finally { await malformed.adapter.close(); }
});

test('source-reported marketplace load failures do not masquerade as a complete empty catalog', async () => {
  const f = fixture();
  f.setPlugins(async () => ({ marketplaces: [], marketplaceLoadErrors: [{ message: 'Private upstream error', marketplacePath: 'C:\\private\\marketplace' }] }));
  try {
    const options: any = await f.adapter.composer('synthetic');
    assert.equal(options.pluginsAvailable, false); assert.equal(options.models.length, 1); assert.equal(options.canSend, true);
    assert.doesNotMatch(JSON.stringify(options), /Private|marketplacePath|C:\\/);
    await f.adapter.send('synthetic', f.message(), []); assert.equal(f.commands.length, 1);
  } finally { await f.adapter.close(); }
});

test('plugin recovery retries independently without repeatedly loading the successful model catalog', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: 100000 });
  const f = fixture(); f.setPlugins(async () => { throw Error('Synthetic unavailable'); });
  try {
    await f.adapter.identity();
    const pages = await Promise.all([f.adapter.composer('one'), f.adapter.composer('two')]);
    assert.ok(pages.every((value: any) => value.pluginsAvailable === false));
    assert.equal(f.calls.filter(value => value === 'model/list').length, 1);
    assert.equal(f.calls.filter(value => value === 'plugin/installed').length, 1);
    f.setPlugins(async () => ({ marketplaces: [{ plugins: [{ id: 'recovered-plugin', name: 'Recovered plugin', installed: true, enabled: true }] }] }));
    t.mock.timers.setTime(105001);
    const recovered: any = await f.adapter.composer('one');
    assert.equal(recovered.pluginsAvailable, true); assert.equal(recovered.plugins[0].id, 'recovered-plugin');
    assert.equal(f.calls.filter(value => value === 'model/list').length, 1);
    assert.equal(f.calls.filter(value => value === 'plugin/installed').length, 2);
    f.changeAccount(); await f.adapter.identity(); await f.adapter.composer('one');
    assert.equal(f.calls.filter(value => value === 'model/list').length, 2);
    assert.equal(f.calls.filter(value => value === 'plugin/installed').length, 3);
  } finally { await f.adapter.close(); }
});

test('a slow installed-plugin read times out before the composer transport deadline', async t => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const rpc = new ReadRpc('unused-test-executable');
  // Exercise the real request/deadline path without spawning or contacting Codex.
  (rpc as any).child = { stdin: { writable: true, write() {} } };
  let outcome: any;
  const request = rpc.request('plugin/installed').catch(error => { outcome = error; });
  t.mock.timers.tick(3001); await Promise.resolve();
  assert.equal(outcome?.code, 'codex_timeout');
  await request;
  assert.equal((rpc as any).pending.size, 0, 'Timed-out optional reads must release their pending slot');
});
