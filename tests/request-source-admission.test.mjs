import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdtemp, readFile, rm, stat } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setImmediate } from 'node:timers/promises';
import test from 'node:test';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { BranchJournal } from '../dist/legacy/services/bff/branch.js';
import { CommandJournal } from '../dist/legacy/services/bff/composer.js';
import { HttpError } from '../dist/legacy/services/bff/domain.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';
import { StorageCapacity } from '../dist/legacy/services/bff/storage-capacity.js';
import { DesktopCodex } from '../dist/legacy/services/bff/codex/desktop-adapter.js';
import { ServerCodex } from '../dist/legacy/services/bff/codex/session-adapter.js';

test('stop connect and fallback answer retain the source across Desktop owner routing', async () => {
  for (const action of ['stop', 'connectSession', 'answer']) {
    let currentSource = 'old-source';
    const calls = [];
    const session = Object.create(ServerCodex.prototype);
    session.identity = async () => currentSource;
    session.start = async () => {};
    session.writable = async () => {};
    session.questions = async () => { calls.push('questions'); throw Error('Unexpected question read'); };
    session.rpc = { sessionCommand: async method => { calls.push(method); throw Error('Unexpected mutation'); } };
    const desktop = Object.create(DesktopCodex.prototype);
    desktop.sessions = session;
    desktop.route = async () => { currentSource = 'new-source'; return 'session'; };
    const result = action === 'answer'
      ? desktop.answer('chat', { questionId: 'question', turnId: 'turn', answer: 'yes' }, async () => {}, 'old-source')
      : desktop[action]('chat', 'old-source');
    await assert.rejects(result, { status: 409, code: 'source_changed' });
    assert.deepEqual(calls, []);
  }
});

test('session resume checks the captured source after loading writable metadata', async () => {
  let epoch = 'old-source';
  const session = Object.create(ServerCodex.prototype);
  session.identity = async () => epoch;
  session.start = async () => {};
  session.writable = async () => { epoch = 'new-source'; };
  session.rpc = { sessionCommand: async () => { throw Error('Unexpected resume'); } };
  await assert.rejects(session.connectSession('chat', 'old-source'), { status: 409, code: 'source_changed' });
});

test('fallback send rejects a source change during the final session read', async () => {
  let epoch = 'old-source';
  const session = Object.create(ServerCodex.prototype);
  session.identity = async () => epoch;
  session.prepare = async () => epoch;
  session.submission = async () => ({ model: 'model', effort: null, input: [] });
  session.session = async () => {
    epoch = 'new-source';
    return { turnId: 'turn', settings: { model: 'model', effort: null }, thread: {} };
  };
  session.rpc = { sessionCommand: async () => { throw Error('Unexpected dispatch'); } };
  await assert.rejects(session.send('chat', { text: 'Synthetic answer' }, [], 'old-source'), { status: 409, code: 'source_changed' });
});

test('a request admitted before an account switch cannot dispatch or reserve a command', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-mobile-source-admission-'));
  const adapter = new MockCodex();
  const { app, auth } = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  let entered, release;
  const parsing = new Promise(resolve => { entered = resolve; });
  const resume = new Promise(resolve => { release = resolve; });
  let delayed;
  try {
    app.addHook('preParsing', async (request, _reply, stream) => {
      if (request.url === '/v1/threads/chat-01/messages') {
        entered();
        await resume;
      }
      return stream;
    });
    const { secret } = await auth.enrollment();
    const pair = await app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic', operationId: randomUUID() } });
    assert.equal(pair.statusCode, 200);
    const headers = { authorization: 'Bearer ' + pair.json().accessToken };
    const payload = { operationId: randomUUID(), text: 'Synthetic message', model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'now' };
    delayed = app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload }).then(response => response);
    await parsing;
    adapter.epoch = 'mock-account-v2';
    assert.equal((await app.inject({ url: '/v1/session', headers })).statusCode, 200);
    release();
    const refused = await delayed;
    assert.equal(refused.statusCode, 409);
    assert.equal(refused.json().error, 'source_changed');
    assert.equal(adapter.sent.length, 0);
    await assert.rejects(stat(join(directory, 'operations.json')), { code: 'ENOENT' });
    assert.equal((await app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload })).statusCode, 200);
    assert.equal(adapter.sent.length, 1);
  } finally {
    release();
    await delayed?.catch(() => {});
    await app.close();
    await rm(directory, { recursive: true, force: true });
  }
});

test('fallback queue refuses a stale HTTP edit after waiting for its writer', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-mobile-fallback-admission-'));
  const adapter = new MockCodex(false);
  const { app, auth, queue } = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  let begin, release, handlerReady;
  const entered = new Promise(resolve => { begin = resolve; });
  const held = new Promise(resolve => { release = resolve; });
  const ready = new Promise(resolve => { handlerReady = resolve; });
  let blocker, stale;
  try {
    app.addHook('preHandler', async request => {
      if (request.method === 'POST' && request.url === '/v1/threads/chat-01/queue') handlerReady();
    });
    const { secret } = await auth.enrollment();
    const pair = await app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic', operationId: randomUUID() } });
    assert.equal(pair.statusCode, 200);
    const session = pair.json(), headers = { authorization: 'Bearer ' + session.accessToken };
    const scope = session.accountEpoch + ':' + session.deviceId;
    const message = { operationId: randomUUID(), text: 'Original', model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'queue' };
    await queue.enqueue(scope, 'chat-01', message, []);
    const page = await queue.page(scope, 'chat-01');
    const file = join(directory, 'mobile-queue.json');
    const before = await readFile(file, 'utf8');
    const commit = queue.commit.bind(queue);
    queue.commit = async data => { begin(); await held; await commit(data); };
    blocker = queue.pauseThread(scope, 'unrelated');
    await entered;
    const payload = { operationId: randomUUID(), action: 'edit', itemId: message.operationId, text: 'Stale edit', expectedRevision: page.revision };
    stale = app.inject({ method: 'POST', url: '/v1/threads/chat-01/queue', headers, payload }).then(response => response);
    await ready;
    await setImmediate();
    adapter.epoch = 'new-source-without-another-http-request';
    release();
    await blocker;
    const refused = await stale;
    assert.equal(refused.statusCode, 409);
    assert.equal(refused.json().error, 'source_changed');
    const saved = JSON.parse(await readFile(file, 'utf8'));
    assert.deepEqual(saved.rows, JSON.parse(before).rows);
    assert.deepEqual(saved.receipts, JSON.parse(before).receipts);
  } finally {
    release();
    await Promise.allSettled([blocker, stale]);
    await app.close();
    await rm(directory, { recursive: true, force: true });
  }
});

test('an upload chunk waiting for storage cannot write after an account switch', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-mobile-chunk-admission-'));
  const adapter = new MockCodex();
  const capacity = new StorageCapacity(directory, { reserveBytes: 0 });
  const { app, auth } = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false, storageCapacity: capacity });
  let begin, release;
  const entered = new Promise(resolve => { begin = resolve; });
  const held = new Promise(resolve => { release = resolve; });
  let stale;
  try {
    const { secret } = await auth.enrollment();
    const pair = await app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic', operationId: randomUUID() } });
    assert.equal(pair.statusCode, 200);
    const headers = { authorization: 'Bearer ' + pair.json().accessToken };
    const payload = { operationId: randomUUID(), name: 'test.txt', mimeType: 'text/plain', size: 3 };
    const start = () => app.inject({ method: 'POST', url: '/v1/attachment-transfers', headers, payload });
    assert.equal((await start()).json().offset, 0);
    const write = capacity.withWrite.bind(capacity);
    capacity.withWrite = (size, work) => write(size, async () => { begin(); await held; return work(); });
    const chunk = () => app.inject({ method: 'POST', url: '/v1/attachment-transfers/' + payload.operationId + '/chunks',
      headers, payload: { offset: 0, dataBase64: 'YWJj' } });
    stale = chunk().then(response => response);
    await entered;
    adapter.epoch = 'new-source-without-another-http-request';
    release();
    const refused = await stale;
    assert.equal(refused.statusCode, 409);
    assert.equal(refused.json().error, 'source_changed');
    assert.equal((await start()).json().offset, 0);
    assert.equal((await chunk()).json().offset, 3);
  } finally {
    release();
    await stale;
    await app.close();
    await rm(directory, { recursive: true, force: true });
  }
});

for (const kind of ['operations', 'branches']) {
  test(`the ${kind} journal rejects a stale source after waiting for admission`, async () => {
    const directory = await mkdtemp(join(tmpdir(), 'codex-mobile-journal-admission-'));
    let begin, release;
    const entered = new Promise(resolve => { begin = resolve; });
    const held = new Promise(resolve => { release = resolve; });
    let firstWrite = true, currentSource = 'A';
    const write = async (file, bytes) => {
      if (firstWrite) {
        firstWrite = false;
        begin();
        await held;
      }
      await writePrivateFile(file, bytes);
    };
    const journal = kind === 'operations' ? new CommandJournal(directory, write) : new BranchJournal(directory, write);
    const sent = [];
    const run = (operationId, source) => {
      const assertCurrent = () => {
        if (source !== currentSource) throw new HttpError(409, 'source_changed', 'Synthetic source change.');
      };
      return kind === 'operations'
        ? journal.execute('synthetic-scope', operationId, { operationId }, 'send', async () => { sent.push(operationId); return 'send'; }, assertCurrent)
        : journal.execute('synthetic-scope', source, 'parent', { operationId, turnId: 'turn', messageId: 'message' }, async hooks => {
          const destination = { id: 'child-' + operationId, title: 'Synthetic', phase: 'idle', updatedAt: 0, queued: false, project: null };
          await hooks.dispatch();
          sent.push(operationId);
          await hooks.created(destination);
          return destination;
        }, assertCurrent);
    };
    const first = run('first', 'A');
    let stale;
    try {
      await entered;
      stale = run('stale', 'A');
      const refused = assert.rejects(stale, { status: 409, code: 'source_changed' });
      currentSource = 'B';
      release();
      await first;
      await refused;
      assert.deepEqual(sent, ['first']);
      const saved = JSON.parse(await readFile(join(directory, kind + '.json'), 'utf8'));
      assert.deepEqual(Object.values(saved.rows).map(row => row.result.operationId), ['first']);
      assert.equal((await run('stale', 'B')).status, 'accepted');
    } finally {
      release();
      await Promise.allSettled([first, stale]);
      await journal.close();
      await rm(directory, { recursive: true, force: true });
    }
  });
}
