import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { currentNativeQueuePage } from './server-native-queue-fixtures.mjs';

// Exercise the unchanged trusted-PC routes, including old unbound claims. All
// credentials and native messages are generated solely for these private tests.
export async function writeLegacyPcQueueFixtures(directory) {
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const { revision, HttpError } = await import('../dist/legacy/services/bff/domain.js');
  const now = 1793836800000, operationId = '00000000-0000-4000-8000-000000000011';
  const originalOperation = '00000000-0000-4000-8000-000000000012';
  const native = { id: 'original', clientUserMessageId: 'original-client\ud800', input: [{ type: 'text', text: 'Original 🌍\ud800' }, { type: 'image', localPath: 'synthetic-original.png', src: 'data:image/png;base64,AQID' }], opaque: { preserve: true } };
  const initial = { schemaVersion: 1, threadId: 'chat', source: 'codex', canPause: false, paused: false, items: [{ id: 'native', message: { operationId: 'client', text: 'Queued', model: null, effort: null, pluginIds: [], attachmentIds: [] }, attachments: [], state: 'queued', error: null, createdAt: now - 1000, editable: true, canSendNow: true }], truncated: false, revision: 'native', observedAt: now };
  const configs = [
    { name: 'pc-reconcile-unbound-absent', evidence: 'absent' },
    ...['unknown', 'queued', 'delivered'].map(evidence => ({ name: 'pc-reconcile-unbound-' + evidence, evidence })),
    { name: 'pc-reconcile-expired-phone', expired: true, bearer: 'expired', evidence: 'absent' },
    { name: 'pc-reconcile-unrelated-bearer', bearer: 'unrelated', evidence: 'absent' },
    { name: 'pc-reconcile-missing-admin', admin: false },
    { name: 'pc-reconcile-phone-only', admin: false, bearer: 'valid' },
    { name: 'pc-reconcile-wrong-admin', admin: 'wrong' },
    { name: 'pc-reconcile-remote-peer', remote: true },
    { name: 'pc-reconcile-revoked-device', revoked: true },
    { name: 'pc-reconcile-unknown-device', body: { deviceId: '00000000-0000-4000-8000-000000000099' } },
    { name: 'pc-reconcile-uuid-urn', deviceUrn: true },
    { name: 'pc-reconcile-coerced-arrays', arrays: true, evidence: 'absent' },
    { name: 'pc-reconcile-removed-fields', extra: true, evidence: 'absent' },
    ...[{ deviceId: 'bad' }, { threadId: '' }, { threadId: '../chat' }, { threadId: 'x'.repeat(129) }, { deviceId: null }, { threadId: false }].map((body, i) => ({ name: 'pc-reconcile-invalid-' + i, body })),
    { name: 'pc-reconcile-other-source-retained', otherSource: true, evidence: 'absent' },
    { name: 'pc-restore-original-rich-input', restore: true, evidence: 'absent' },
    { name: 'pc-restore-expired-phone', restore: true, expired: true, bearer: 'expired', evidence: 'absent' },
    { name: 'pc-restore-unrelated-bearer', restore: true, bearer: 'unrelated', evidence: 'absent' },
    { name: 'pc-restore-unknown-not-replayed', restore: true, evidence: 'unknown' },
    { name: 'pc-restore-lost-acknowledgement', restore: true, evidence: 'absent', error: 'unknown' },
    { name: 'pc-restore-confirmed-refusal', restore: true, evidence: 'absent', error: 'refused' },
    { name: 'pc-restore-stale-revision', restore: true, evidence: 'absent', body: { expectedRevision: 'stale' } },
    { name: 'pc-restore-invalid-item', restore: true, body: { itemId: 'native' } },
    { name: 'pc-restore-coerced-arrays', restore: true, evidence: 'absent', arrays: true },
    { name: 'pc-restore-ordered-intent', restore: true, evidence: 'absent', reverse: true, extra: true },
    { name: 'pc-reconcile-exact-body-limit', evidence: 'absent', padding: 8192 },
    { name: 'pc-reconcile-over-body-limit', padding: 8193 },
    { name: 'pc-reconcile-duplicate-member-last-value', evidence: 'absent', duplicate: true },
  ];
  const rows = [], savedNow = Date.now; let currentNow = now;
  try {
    Date.now = () => currentNow;
    for (const config of configs) {
      currentNow = now;
      const home = path.join(directory, 'pc-queue-' + rows.length); await mkdir(home, { recursive: true }); const calls = [];
      const adapter = new MockCodex(true); adapter.identity = async () => 'epoch'; adapter.capabilities.commands = true;
      adapter.readSharedQueue = async id => ({ ...structuredClone(initial), threadId: id });
      adapter.reconcileShared = async () => config.evidence || 'unknown';
      adapter.recoverShared = async (id, original, immediate) => {
        calls.push({ method: 'recover', id, original: structuredClone(original), immediate });
        if (config.error) throw new HttpError(config.error === 'unknown' ? 504 : 409, config.error === 'unknown' ? 'command_outcome_unknown' : 'command_rejected', 'Synthetic peer refusal');
      };
      const bff = await createBff({ adapter, stateDir: home, adminToken: 'synthetic-local-admin', maintenance: false, now: () => currentNow });
      let normalized;
      bff.app.addHook('preHandler', async request => { if (request.url.startsWith('/internal/queue/')) normalized = structuredClone(request.body); });
      try {
        const enrollment = await bff.auth.enrollment(); const session = await bff.auth.pair(enrollment.secret, 'Synthetic PC recovery phone', randomUUID(), bff.identity());
        const scope = bff.auth.identity.accountEpoch + ':' + session.deviceId;
        const claim = { scope, threadId: 'chat', operationId: originalOperation, native, stage: 'uncertain', createdAt: now - 61000, ...(config.otherSource ? { sourceEpoch: 'other-source' } : {}) };
        await writeFile(path.join(home, 'queue-claims.json'), JSON.stringify({ schema: 1, rows: { [revision({ scope, operationId: originalOperation })]: claim }, receipts: [] }));
        // Restore acts on an explicit, freshly observed PC page. Reconcile
        // vectors start from the original unbound snapshot instead.
        const before = config.restore ? (await bff.app.inject({ method: 'POST', url: '/internal/queue/reconcile', headers: { 'x-pc-admin': 'synthetic-local-admin' }, payload: { deviceId: session.deviceId, threadId: 'chat' } })).json() : null;
        if (config.revoked) await bff.auth.revoke(session.deviceId);
        const devices = JSON.parse(await readFile(path.join(home, 'devices.json'), 'utf8'));
        // Both runtimes observe an expired real synthetic phone credential;
        // trusted-PC maintenance remains independent of that access lifetime.
        if (config.expired) currentNow += 300001;
        const claims = JSON.parse(await readFile(path.join(home, 'queue-claims.json'), 'utf8'));
        let body = { deviceId: config.deviceUrn ? 'URN:UUID:' + session.deviceId : session.deviceId, threadId: 'chat', ...(config.restore ? { operationId, expectedRevision: before.revision, itemId: 'claimed-' + originalOperation } : {}), ...config.body };
        if (config.extra) body.extra = { discarded: true };
        if (config.arrays) for (const key of Object.keys(body)) body[key] = [body[key]];
        if (config.reverse) body = Object.fromEntries(Object.entries(body).reverse());
        let raw = JSON.stringify(body);
        if (config.duplicate) raw = '{"threadId":"invalid/path",' + raw.slice(1);
        if (config.padding) raw += ' '.repeat(config.padding - Buffer.byteLength(raw));
        const headers = { 'content-type': 'application/json', ...(config.admin === false ? {} : { 'x-pc-admin': config.admin === 'wrong' ? 'wrong' : 'synthetic-local-admin' }), ...(config.bearer ? { authorization: 'Bearer ' + (config.bearer === 'unrelated' ? 'synthetic-unrelated-access' : session.accessToken) } : {}) };
        const url = '/internal/queue/' + (config.restore ? 'restore' : 'reconcile');
        const request = { method: 'POST', url, headers, payload: raw, ...(config.remote ? { remoteAddress: '192.0.2.1' } : {}) };
        const response = await bff.app.inject(request), firstCalls = structuredClone(calls), replay = await bff.app.inject(request);
        let hashes = []; try { hashes = Object.values(JSON.parse(await readFile(path.join(home, 'operations.json'), 'utf8')).rows).map(value => value.hash); } catch (error) { if (error.code !== 'ENOENT') throw error; }
        const responseBody = response.json(), replayBody = replay.json();
        const currentResponse = response.statusCode === 200 ? currentNativeQueuePage(responseBody) : responseBody;
        const currentReplay = replay.statusCode === 200 ? currentNativeQueuePage(replayBody) : replayBody;
        rows.push({ name: config.name, config, now: currentNow, devices, claims, raw, normalized, ...(headers.authorization ? { bearer: headers.authorization.slice(7) } : {}),
          status: response.statusCode, response: currentResponse, replayStatus: replay.statusCode, replay: currentReplay, firstCalls, calls, hashes });
      } finally { await bff.app.close(); }
    }
  } finally { Date.now = savedNow; }
  await writeFile(path.join(directory, 'pc-queue-cases.json'), JSON.stringify(rows)); return rows.length;
}
