import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { currentNativeQueuePage } from './server-native-queue-fixtures.mjs';

// Real Fastify validation, native queue coordination, receipts and saved-row recovery.
// Native peers and messages are synthetic; no account, model or profile is used.
export async function writeLegacyChatApiFixtures(directory) {
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const { HttpError } = await import('../dist/legacy/services/bff/domain.js');
  const now = 1793836800000, op = '00000000-0000-4000-8000-000000000001';
  const base = { operationId: op, text: 'Message 🌍\ud800', model: null, effort: null, pluginIds: [], attachmentIds: [] };
  const initialNative = { schemaVersion: 1, threadId: 'chat', source: 'codex', canPause: false, paused: false, items: [{ id: 'native', message: { operationId: 'client', text: 'Queued', model: null, effort: null, pluginIds: [], attachmentIds: [] }, attachments: [], state: 'queued', error: null, createdAt: now - 1000, editable: true, canSendNow: true }], truncated: false, revision: 'native', observedAt: now };
  const messages = [base, { attachmentIds: [], pluginIds: [], effort: 'low', model: 'model', text: 'Ordered', operationId: op, delivery: 'queue', permission: 'read-only', mode: 'plan', extra: 'discard' },
    { ...base, operationId: 'URN:UUID:' + op }, { ...base, text: 42, model: false, effort: [null], pluginIds: 'plugin' },
    { ...base, text: ['Single'], model: [42], pluginIds: [true, 23] }, { ...base, model: ['model'] }, { ...base, effort: ['low'] }, { ...base, model: '🌍'.repeat(200) }, { ...base, model: '🌍'.repeat(201) },
    { ...base, text: '🌍'.repeat(16000) }, { ...base, text: '🌍'.repeat(16001) }, { ...base, text: '\ufeff\u2028' },
    { ...base, pluginIds: ['a', 'a'] }, { ...base, pluginIds: [1, '1'] }, { ...base, pluginIds: Array.from({ length: 9 }, (_, i) => '' + i) },
    { ...base, pluginIds: null }, { ...base, pluginIds: {} }, { ...base, attachmentIds: ['not-a-uuid'] }, { ...base, attachmentIds: [op] },
    { ...base, mode: ['plan'] }, { ...base, delivery: ['queue'] }, { ...base, permission: null }, { ...base, delivery: 'queue' }, { ...base, delivery: 'now' },
    { ...base, operationId: ' ' + op }, { ...base, operationId: op + ' ' }, {}, [], [base], Object.fromEntries(Object.entries(base).filter(([key]) => key !== 'effort'))];
  const configs = messages.map((body, i) => ({ name: 'message-wire-' + i, kind: 'message', body }));
  configs.push(...['known', 'unknown', 'generic'].map(error => ({ name: 'message-' + error, kind: 'message', error, body: base })),
    { name: 'queued-idle-sends', kind: 'message', body: { ...base, delivery: 'queue' }, enqueueAction: 'send' },
    { name: 'queued-active-waits', kind: 'message', body: { ...base, delivery: 'queue' } },
    ...['known', 'unknown', 'generic', 'waiting'].map(error => ({ name: 'queued-native-' + error, kind: 'message', error, body: { ...base, delivery: 'queue' } })));
  const mutation = { operationId: op, expectedRevision: '$current', action: 'edit', itemId: 'native', text: 'Edited' };
  const mutations = [mutation, { text: 'Ordered', itemId: 'native', action: 'edit', expectedRevision: '$current', operationId: op, extra: true },
    ...['move', 'remove', 'send_now'].map(action => ({ ...mutation, action, index: 0 })),
    { ...mutation, action: 'move', index: ['0'] }, { ...mutation, action: 'move', index: null }, { ...mutation, action: 'move', index: '0x0' },
    { ...mutation, action: 'move', index: 20 }, { ...mutation, action: 'move', index: -1 }, { ...mutation, action: 'move', index: 0.5 },
    { ...mutation, action: ['edit'] }, { ...mutation, itemId: null }, { ...mutation, itemId: [null] }, { ...mutation, itemId: ['native'] },
    { ...mutation, text: 42 }, { ...mutation, expectedRevision: ['stale'] }, { ...mutation, text: '🌍'.repeat(16000) },
    { ...mutation, itemId: '' }, { ...mutation, action: 'unsupported' },
    { ...mutation, text: '🌍'.repeat(16001) }, { ...mutation, itemId: '🌍'.repeat(128) }, { ...mutation, itemId: '🌍'.repeat(129) }];
  configs.push(...mutations.map((body, i) => ({ name: 'queue-wire-' + i, kind: 'queue', body })),
    ...['migrate', 'remove_saved', 'send_saved_now'].flatMap(action => [
      { name: 'saved-stale-revision-' + action, kind: 'queue', saved: true, body: { ...mutation, action, itemId: 'saved', expectedRevision: 'stale' } },
      { name: 'saved-missing-item-' + action, kind: 'queue', saved: true, body: { ...mutation, action, itemId: 'missing' } }
    ]),
    ...['edit', 'move', 'remove', 'send_now'].map(action => ({ name: 'native-action-preserves-saved-' + action, kind: 'queue', saved: true, body: { ...mutation, action, index: 0 } })),
    ...['edit', 'move'].map(action => ({ name: 'native-stale-preserves-saved-' + action, kind: 'queue', saved: true, body: { ...mutation, action, index: 0, expectedRevision: 'stale' } })),
    ...['migrate', 'send_saved_now', 'remove_saved'].map(action => ({ name: 'saved-native-source-' + action, kind: 'queue', saved: true, body: { ...mutation, action, itemId: 'saved' } })),
    ...[{ operationId: op }, { operationId: [op], extra: true }, { operationId: 'URN:UUID:' + op }, {}, { operationId: 42 }].map((body, i) => ({ name: 'stop-wire-' + i, kind: 'stop', body })),
    { name: 'native-stop-preserves-saved', kind: 'stop', saved: true, body: { operationId: op } });
  const rows = [], savedNow = Date.now;
  const failure = kind => { if (!kind) return; if (kind === 'generic') throw Error('Synthetic peer failure'); throw new HttpError(kind === 'unknown' ? 504 : 409, kind === 'unknown' ? 'command_outcome_unknown' : kind === 'waiting' ? 'queue_waiting' : 'command_rejected', 'Synthetic peer refusal'); };
  try {
    Date.now = () => now;
    for (const config of configs) {
      const home = path.join(directory, 'chat-http-' + rows.length); await mkdir(home, { recursive: true }); const calls = []; let page = structuredClone(initialNative);
      const adapter = new MockCodex(true); adapter.identity = async () => 'epoch'; adapter.capabilities.commands = true;
      adapter.capabilities.sessionConnect = true;
      adapter.send = async (id, request) => { calls.push({ method: 'send', id, request: structuredClone(request), idleOnly: false }); failure(config.error); return 'send'; };
      adapter.stop = async id => { calls.push({ method: 'stop', id }); failure(config.error); };
      adapter.readSharedQueue = async () => structuredClone(page);
      adapter.enqueueShared = async (id, request) => { calls.push({ method: 'enqueue', id, request: structuredClone(request) }); failure(config.error); return config.enqueueAction || 'queue'; };
      // Native revisions are opaque source observations. Ordered request hashes
      // are compared independently from the real durable command journal.
      adapter.mutateShared = async (id, request) => { calls.push({ method: 'mutate', id, request: structuredClone(request) }); failure(config.error); page.revision = 'mutated'; };
      // Claim here intentionally has no native original: it exercises route
      // delegation; durable private originals have their own comparative traces.
      adapter.sendSharedNow = async (id, itemId) => { calls.push({ method: 'claim', id, itemId }); failure(config.error); page.revision = 'claimed'; };
      adapter.reconcileShared = async () => 'unknown';
      const bff = await createBff({ adapter, stateDir: home, adminToken: 'synthetic-local-admin', maintenance: false, now: () => now });
      let normalized;
      bff.app.addHook('preHandler', async request => { if (request.method === 'POST') normalized = structuredClone(request.body); });
      try {
        const enrollment = await bff.auth.enrollment(); const session = await bff.auth.pair(enrollment.secret, 'Synthetic phone', randomUUID(), bff.identity()); const headers = { authorization: 'Bearer ' + session.accessToken };
        if (config.saved) await bff.queue.enqueue(bff.auth.identity.accountEpoch + ':' + session.deviceId, 'chat', { ...base, operationId: 'saved' }, []);
        const before = await bff.app.inject({ method: 'GET', url: '/v1/threads/chat/queue', headers }); const beforePage = JSON.parse(before.body);
        const body = structuredClone(config.body); if (body?.expectedRevision === '$current') body.expectedRevision = beforePage.revision;
        const url = '/v1/threads/chat/' + (config.kind === 'message' ? 'messages' : config.kind === 'queue' ? 'queue' : 'stop');
        const response = await bff.app.inject({ method: 'POST', url, headers, payload: body }); const responseBody = JSON.parse(response.body); const firstCalls = structuredClone(calls);
        const replay = await bff.app.inject({ method: 'POST', url, headers, payload: body }); const replayBody = JSON.parse(replay.body);
        const after = await bff.app.inject({ method: 'GET', url: '/v1/threads/chat/queue', headers });
        const conditional = await bff.app.inject({ method: 'GET', url: '/v1/threads/chat/queue', headers: { ...headers, 'if-none-match': after.headers.etag } });
        let hashes = []; try { const journal = JSON.parse(await readFile(path.join(home, 'operations.json'), 'utf8')); hashes = Object.values(journal.rows).map(row => row.hash); } catch (error) { if (error.code !== 'ENOENT') throw error; }
        const currentResponse = config.kind === 'queue' && response.statusCode === 200 ? currentNativeQueuePage(responseBody) : responseBody;
        const currentReplay = config.kind === 'queue' && replay.statusCode === 200 ? currentNativeQueuePage(replayBody) : replayBody;
        rows.push({ name: config.name, config, now, initialNative: currentNativeQueuePage(initialNative), raw: JSON.stringify(body), normalized,
          status: response.statusCode, response: currentResponse, replayStatus: replay.statusCode, replay: currentReplay,
          before: currentNativeQueuePage(beforePage), after: currentNativeQueuePage(after.json()), conditional: conditional.statusCode, firstCalls, calls, hashes });
      } finally { await bff.app.close(); }
    }
  } finally { Date.now = savedNow; }
  await writeFile(path.join(directory, 'chat-api-cases.json'), JSON.stringify(rows)); return rows.length;
}
