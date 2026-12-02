import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { randomUUID } from 'node:crypto';

// Only the unchanged production adapter and HTTP host produce these expectations.
export async function writeLegacyRetryFixtures(directory) {
  const { RealCodex } = await import('../dist/legacy/services/bff/codex/adapter.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { HttpError } = await import('../dist/legacy/services/bff/domain.js');
  const baseTurn = { id: 'failed-turn', status: 'failed', error: { codexErrorInfo: 'serverOverloaded' } };
  const inputs = [
    { name: 'current-capacity' }, { name: 'declined-owner-settings', resumeState: 'paused' },
    { name: 'owner-active-id', ownerTurnId: 'active-turn' }, { name: 'no-latest-turn', latest: { data: [] } },
    { name: 'wrong-turn', latest: { data: [{ ...baseTurn, id: 'other' }] } },
    { name: 'limit-failure', latest: { data: [{ ...baseTurn, error: { codexErrorInfo: 'usageLimitExceeded' } }] } },
    { name: 'generic-failure', latest: { data: [{ ...baseTurn, error: {} }] } },
    { name: 'completed', latest: { data: [{ ...baseTurn, status: 'completed' }] } },
    { name: 'running', phase: 'running' }, { name: 'unknown', phase: 'unknown' },
    { name: 'active-turn', turnActive: true }, { name: 'pending-input', requests: [{ id: 42 }] },
    { name: 'other-owner', pendingOwner: 'replacement' }, { name: 'stale-observation', current: false },
    { name: 'child', child: true }, { name: 'stale-before-dispatch', next: { phase: 'running' } },
    { name: 'pending-before-dispatch', next: { requests: [{ id: 43 }] } },
    { name: 'changed-account', changeAccount: true }, { name: 'lost-ack', lostAck: true },
    { name: 'known-rejection', rejected: true }, { name: 'same-turn-with-unknown-extra-data', latest: { data: [{ ...baseTurn, private: 'not-mobile' }] } }
  ];
  const rows = [];
  for (const input of inputs) {
    const source = new RealCodex('synthetic-not-started'); source.start = async () => {}; source.epoch = 'epoch';
    const calls = []; const commands = []; let phase = 'prepare';
    const metadata = { id: 'chat', ...(input.child ? { source: { subAgent: {} } } : {}) };
    const latest = input.latest || { data: [baseTurn] }; const settings = { resumeState: input.resumeState || 'resumed' };
    source.identity = async () => input.changeAccount && phase === 'dispatch' ? 'changed' : 'epoch';
    source.rpc.request = async (method, params) => { calls.push({ method, params }); if (method === 'thread/read') return { thread: metadata }; if (method === 'thread/turns/list') return latest; throw Error('Unexpected retry read'); };
    source.status.ownerSettings = async () => ({ owner: 'owner', settings, activeTurnId: input.ownerTurnId || null });
    source.status.observed = () => [{ id: 'chat', phase: 'idle' }];
    source.status.pendingInputs = async (_id, fresh) => { if (!fresh) throw Error('A retry must require fresh pending input.'); const current = { ...input, ...(phase === 'dispatch' ? input.next : {}) }; return { owner: current.pendingOwner || 'owner', requests: current.requests || [], turnActive: !!current.turnActive, phase: current.phase || 'idle', isCurrent: () => current.current !== false }; };
    source.status.command = async (owner, method, params) => { commands.push({ owner, method, params }); if (input.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); if (input.rejected) throw new HttpError(422, 'command_rejected', 'Synthetic known rejection'); };
    let result;
    try { const dispatch = await source.prepareTurnRetry('chat', 'failed-turn', 'epoch'); phase = 'dispatch'; await dispatch(); result = { accepted: true }; }
    catch (error) { if (!error.code) throw error; result = { error: { code: error.code, status: error.status, beforeDispatch: error.retryBeforeDispatch === true || error.constructor.name === 'RetryBeforeDispatch', stage: phase } }; }
    finally { await source.close(); }
    rows.push({ ...input, metadata, latest, settings, calls, commands, ...result });
  }
  await writeFile(path.join(directory, 'native-retry-cases.json'), JSON.stringify(rows));
  const httpRows = [];
  for (const raw of ['{"turnId":"failed-turn"}', '{"turnId":42}', '{"turnId":true}', '{"turnId":["failed-turn"]}', '{"turnId":"failed-turn","extra":1}', '{}', '{"turnId":null}', '{"turnId":[]}', '{"turnId":["a","b"]}', '{"turnId":"a.b"}', '{"turnId":""}']) {
    const stateDir = path.join(directory, 'retry-http-' + httpRows.length); await mkdir(stateDir, { recursive: true });
    const adapter = new MockCodex(false); adapter.identity = async () => 'epoch'; const dispatched = [];
    adapter.prepareTurnRetry = async (id, turnId, epoch) => async () => { dispatched.push({ id, turnId, epoch }); };
    const bff = await createBff({ adapter, stateDir, adminToken: 'synthetic-local-admin', maintenance: false });
    try {
      const enrollment = await bff.auth.enrollment(); const session = await bff.auth.pair(enrollment.secret, 'Synthetic phone', randomUUID(), bff.identity());
      const response = await bff.app.inject({ method: 'POST', url: '/v1/threads/chat/retry-turn', headers: { authorization: 'Bearer ' + session.accessToken, 'content-type': 'application/json' }, payload: raw });
      httpRows.push({ raw, status: response.statusCode, body: JSON.parse(response.body), dispatched });
    } finally { await bff.app.close(); }
  }
  await writeFile(path.join(directory, 'retry-http-cases.json'), JSON.stringify(httpRows));
}
