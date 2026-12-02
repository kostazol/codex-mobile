import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { randomUUID } from 'node:crypto';

export async function writeLegacyAnswerFixtures(directory) {
  const { validateAnswer, answerText } = await import('../dist/legacy/services/bff/codex/questions.js');
  const { pendingConfirmation } = await import('../dist/legacy/services/bff/codex/pending-inputs.js');
  const { RealCodex } = await import('../dist/legacy/services/bff/codex/adapter.js');
  const { ServerCodex } = await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const { createBff } = await import('../dist/legacy/services/bff/server.js');
  const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const { HttpError, revision } = await import('../dist/legacy/services/bff/domain.js');
  const operationId = '00000000-0000-4000-8000-000000000001';
  const question = { id: 'question', turnId: 'turn', question: 'Choose "one" 🌍', options: ['A', 'B'], answer: null };
  const page = { schemaVersion: 1, threadId: 'chat', questions: [question], canAnswer: true, truncated: false, unavailableReason: null, revision: 'fixture', observedAt: 1767225600000 };
  const pure = [];
  const pureInputs = [
    { name: 'exact-choice', answer: 'A' }, { name: 'free-text', answer: 'My own reply' }, { name: 'linebreak', answer: 'A\nB' },
    { name: 'empty', answer: '' }, { name: 'whitespace', answer: '\u00a0\ufeff\u2028' }, { name: 'c1-is-content', answer: '\u0085' },
    { name: 'legacy-mongolian-is-content', answer: '\u180e' }, { name: 'max-ascii', answer: 'x'.repeat(4000) }, { name: 'ascii-overflow', answer: 'x'.repeat(4001) },
    { name: 'max-astral', answer: '🌍'.repeat(2000) }, { name: 'utf16-overflow', answer: '🌍'.repeat(2001) },
    { name: 'lone-utf16', answer: '\ud800\udfff\ud800' }, { name: 'missing', answer: 'A', questionId: 'missing' },
    { name: 'wrong-turn', answer: 'A', turnId: 'other' }, { name: 'already-answered', answer: 'B', previous: 'A' },
    { name: 'readonly', answer: 'A', canAnswer: false }, { name: 'readonly-reason', answer: 'A', canAnswer: false, reason: 'Synthetic unavailable.' },
    { name: 'readonly-empty-reason', answer: 'A', canAnswer: false, reason: '' }, { name: 'question-utf16', answer: 'Reply', question: 'Which\ud800?' }
  ];
  for (const input of pureInputs) {
    const actualPage = { ...page, questions: [{ ...question, answer: input.previous ?? null, question: input.question ?? question.question }], canAnswer: input.canAnswer ?? true, unavailableReason: input.reason ?? null };
    const request = { operationId, questionId: input.questionId || 'question', turnId: input.turnId || 'turn', answer: input.answer }; let result;
    try { const selected = validateAnswer(actualPage, request); result = { expectedText: answerText(selected, request.answer) }; }
    catch (error) { if (!error.code) throw error; result = { error: { code: error.code, status: error.status } }; }
    pure.push({ name: input.name, page: actualPage, request, ...result });
  }
  await writeFile(path.join(directory, 'question-reply-cases.json'), JSON.stringify(pure));
  const epoch = revision({ type: 'chatgpt', id: 'workspace-one', email: 'same@example.invalid' });
  const inputs = [
    { name: 'allow' }, { name: 'decline', answer: 'Decline' }, { name: 'numeric-zero-id', requestId: 0 },
    { name: 'string-id', requestId: 'request-42' }, { name: 'utf16-request-id', requestId: 'request\ud800' },
    { name: 'empty-string-request-id', requestId: '' }, { name: 'fractional-id', requestId: 1.25 },
    { name: 'free-text-refused', answer: 'yes' }, { name: 'remembered-refused', answer: 'Always allow' },
    { name: 'trimmed-choice-refused', answer: 'Allow once ' }, { name: 'wrong-turn', turnId: 'other' },
    { name: 'changed-owner', owner: 'replacement' }, { name: 'changed-content', changedMessage: true }, { name: 'removed-before-send', removed: true },
    { name: 'field-form', fields: true }, { name: 'verification-form', verification: true }, { name: 'source-changed', wrongEpoch: true },
    { name: 'readonly-child', child: true }, { name: 'lost-ack', lostAck: true }, { name: 'known-refusal', refused: true },
    { name: 'request-still-present', afterPresent: true }, { name: 'owner-changed-after', afterOwner: 'replacement' },
    { name: 'readback-unavailable', afterError: true }, { name: 'other-utf16-request-remains', afterOtherId: 'request\ud800' },
    { name: 'ordinary-desktop', ordinary: true, answer: 'My answer' }, { name: 'ordinary-session', ordinary: true, mode: 'session', answer: '🌍\ud800' },
    { name: 'ordinary-wrong-turn', ordinary: true, turnId: 'other' }, { name: 'ordinary-answered', ordinary: true, previous: 'A' },
    { name: 'ordinary-readonly', ordinary: true, canAnswer: false }, { name: 'ordinary-empty', ordinary: true, answer: ' ' }
  ];
  const rows = [];
  for (const input of inputs) {
    const native = { id: Object.hasOwn(input, 'requestId') ? input.requestId : 42, method: 'mcpServer/elicitation/request', params: { threadId: 'chat', turnId: 'turn', serverName: 'synthetic', mode: 'form', message: 'Allow the synthetic tool?', requestedSchema: { type: 'object', properties: {}, additionalProperties: false }, _meta: { codex_approval_kind: 'mcp_tool_call', tool_title: 'Synthetic tool', tool_params_display: [{ name: 'Target', value: 'Synthetic' }] } } };
    const live = structuredClone(native); if (input.changedMessage) live.params.message = 'Changed content'; if (input.fields) live.params.requestedSchema.properties = { field: { type: 'string' } }; if (input.verification) live.params.mode = 'userVerification';
    const metadata = { id: 'chat', ...(input.child ? { source: { subAgent: {} } } : {}) };
    const request = { operationId, questionId: input.ordinary ? 'question' : pendingConfirmation('chat', epoch, 'owner', native).id, turnId: input.turnId || 'turn', answer: input.answer ?? 'Allow once' };
    const actualPage = { ...page, questions: [{ ...question, answer: input.previous ?? null }], canAnswer: input.canAnswer ?? true };
    const source = input.mode === 'session' ? new ServerCodex('synthetic-not-started') : new RealCodex('synthetic-not-started'); source.start = async () => {}; source.epoch = epoch; source.identity = async () => epoch;
    const calls = [], replies = [], sends = []; let pendingReads = 0, admissions = 0;
    source.rpc.request = async (method, params) => { calls.push({ method, params }); if (method === 'thread/read') return { thread: metadata }; throw Error('Unexpected answer source read'); };
    source.questions = async () => actualPage;
    source.send = async (id, message, attachments, expectedEpoch) => { sends.push({ id, message, attachments, epoch: expectedEpoch }); };
    if (!input.mode) {
      source.status.pendingInputs = async (_id, fresh) => { if (!fresh) throw Error('Consent must read fresh pending input.'); pendingReads++; if (pendingReads > 1 && input.afterError) throw new HttpError(503, 'desktop_state_unavailable', 'Synthetic readback unavailable.'); return { owner: pendingReads > 1 ? input.afterOwner || input.owner || 'owner' : input.owner || 'owner', requests: pendingReads > 1 ? Object.hasOwn(input, 'afterOtherId') ? [{ id: input.afterOtherId }] : input.afterPresent ? [live] : [] : input.removed ? [] : [live], isCurrent: () => true }; };
      source.status.replyMcpElicitation = async (owner, id, requestId, response) => { replies.push({ owner, id, requestId, response }); if (input.lostAck) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement.'); if (input.refused) throw new HttpError(422, 'command_rejected', 'Synthetic known refusal.'); };
    }
    let result;
    try { await source.answer('chat', request, async () => { admissions++; }, input.wrongEpoch ? 'former' : epoch); result = { accepted: true }; }
    catch (error) { if (!error.code) throw error; result = { error: { code: error.code, status: error.status } }; }
    finally { await source.close(); }
    rows.push({ ...input, request, metadata, pending: input.removed ? [] : [live], page: actualPage, epoch, calls, replies, sends, pendingReads, admissions, ...result });
  }
  await writeFile(path.join(directory, 'native-answer-cases.json'), JSON.stringify(rows));
  const valid = { operationId, questionId: 'question', turnId: 'turn', answer: 'A' };
  const bodies = [valid, { answer: 'A', turnId: 'turn', questionId: 'question', operationId }, { ...valid, extra: true }, { ...valid, operationId: 'URN:UUID:' + operationId }, { ...valid, questionId: 42, turnId: true, answer: ['A'] }, { ...valid, answer: null }, { ...valid, answer: '' }, { ...valid, answer: '🌍'.repeat(4000) }, { ...valid, questionId: '🌍'.repeat(512) }, { ...valid, questionId: '🌍'.repeat(513) }, { ...valid, operationId: 'bad' }, { ...valid, turnId: 'a.b' }, { ...valid, operationId: ' ' + operationId + ' ' }, { ...valid, operationId: 'URN:UUID:' + operationId + ' ' }, { ...valid, operationId: '{' + operationId + '}' }];
  const http = [];
  for (const body of bodies) {
    const adapter = new MockCodex(false); const delivered = []; adapter.identity = async () => 'epoch'; adapter.answer = async (id, request, admit, epoch) => { await admit(); delivered.push({ id, request, epoch }); };
    const stateDir = path.join(directory, 'answer-http-' + http.length); await mkdir(stateDir, { recursive: true }); const bff = await createBff({ adapter, stateDir, adminToken: 'synthetic-local-admin', maintenance: false });
    try {
      const enroll = await bff.auth.enrollment(); const session = await bff.auth.pair(enroll.secret, 'Synthetic phone', randomUUID(), bff.identity());
      const response = await bff.app.inject({ method: 'POST', url: '/v1/threads/chat/questions/respond', headers: { authorization: 'Bearer ' + session.accessToken }, payload: body });
      http.push({ raw: JSON.stringify(body), status: response.statusCode, response: JSON.parse(response.body), delivered, ...(delivered.length ? { payloadHash: revision({ thread: 'chat', kind: 'answer', ...delivered[0].request }) } : {}) });
    } finally { await bff.app.close(); }
  }
  await writeFile(path.join(directory, 'answer-http-cases.json'), JSON.stringify(http));
}
