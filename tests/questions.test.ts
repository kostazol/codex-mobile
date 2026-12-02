import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { answerText, projectQuestions, questionId, validateAnswer } from '#legacy-bff/codex/questions';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { HttpError } from '#legacy-bff/domain';
import { CommandJournal } from '#legacy-bff/composer';
import { Ajv } from 'ajv';
import { questionPageSchema } from '../contracts/schemas.js';

test('historical unanswered forms stop being pending when their turn ends', () => {
  const page = projectQuestions('synthetic', [
    { id: 'old', status: 'completed', items: [{ type: 'agentMessage', id: 'old-question', questions: [{ title: 'Old question' }] }] },
    { id: 'current', status: 'inProgress', items: [{ type: 'agentMessage', id: 'current-question', questions: [{ title: 'Current question' }] }] },
  ], true, null);
  assert.deepEqual(page.questions.map(question => question.turnId), ['current']);
  assert.equal(projectQuestions('synthetic', [{ id: 'old', status: 'interrupted', items: [{ type: 'agentMessage', id: 'old-question', questions: [{ title: 'Old question' }] }] }], true, null).questions.length, 0);
});

test('question receipts merged from turn summary still resolve a later acquired form', () => {
  const id = questionId('form', 0), reply = answerText({ id, turnId: 'active', question: 'Choose', options: [], answer: null }, 'Done');
  const page = projectQuestions('synthetic', [{ id: 'active', status: 'inProgress', items: [
    { type: 'userMessage', id: 'reply', content: [{ type: 'text', text: reply }] },
    { type: 'agentMessage', id: 'form', questions: [{ title: 'Choose' }] },
  ] }], true, null);
  assert.equal(page.questions[0]!.answer, 'Done');
});

test('question discovery uses the owner active turn, reads its tail receipts and ignores old forms', async () => {
  const adapter = new RealCodex('unused'), itemReads: string[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', activeTurnId: 'active', settings: { resumeState: 'resumed' } });
  adapter.rpc.request = async (method, params: any) => {
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'thread/turns/list') return { data: [{ id: 'active', status: 'interrupted', items: [] }, { id: 'old', status: 'completed', items: [{ type: 'agentMessage', id: 'old-form', questions: [{ title: 'Old' }] }] }] };
    if (method === 'thread/items/list') {
      itemReads.push(params.turnId);
      return params.sortDirection === 'asc' ? { data: [{ item: { type: 'agentMessage', id: 'form', questions: [{ title: 'Choose' }] } }], nextCursor: 'middle' } : { data: [{ item: { type: 'steeringUserMessage', id: 'reply', status: 'accepted', input: [{ type: 'text', text: answerText({ id: questionId('form', 0), turnId: 'active', question: 'Choose', options: [], answer: null }, 'Done') }] } }, { item: { type: 'agentMessage', id: 'form', questions: [{ title: 'Choose' }] } }] };
    }
    throw new Error('Unexpected read');
  };
  try {
    const page = await adapter.questions('synthetic');
    assert.equal(page.canAnswer, true); assert.equal(page.questions.length, 1); assert.equal(page.questions[0]!.answer, 'Done');
    assert.deepEqual(itemReads, ['active', 'active']);
    assert.equal(page.truncated, false);
  } finally { await adapter.close(); }
});

test('an omitted middle cannot resurrect an old unanswered form, while a tail form remains current', async () => {
  const adapter = new RealCodex('unused');
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', activeTurnId: 'active', settings: { resumeState: 'resumed' } });
  adapter.rpc.request = async (method, params: any) => {
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'thread/turns/list') return { data: [{ id: 'active', status: 'interrupted', items: [] }] };
    if (method === 'thread/items/list') return params.sortDirection === 'asc'
      ? { data: [{ item: { type: 'agentMessage', id: 'head-form', questions: [{ title: 'May have been answered in omitted middle' }] } }], nextCursor: 'middle' }
      : { data: [{ item: { type: 'agentMessage', id: 'tail-form', questions: [{ title: 'Current tail question' }] } }] };
    throw new Error('Unexpected read');
  };
  try {
    const page = await adapter.questions('synthetic');
    assert.deepEqual(page.questions.map(question => question.question), ['Current tail question']);
    assert.equal(page.truncated, true); assert.equal(page.canAnswer, true);
  } finally { await adapter.close(); }
});

test('async questions have authenticated bounded read and durable response routes', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-questions-'));
  const adapter = new MockCodex(), bff = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    assert.equal((await bff.app.inject('/v1/threads/chat-01/questions')).statusCode, 401);
    const enrollment = await bff.auth.enrollment(), session = await bff.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), bff.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` }, url = '/v1/threads/chat-01/questions';
    const read = await bff.app.inject({ url, headers }); assert.equal(read.statusCode, 200);
    const first = read.json(); assert.equal(first.canAnswer, true); assert.equal(first.questions.length, 1);
    assert.equal(new Ajv().validate(questionPageSchema, first), true);
    assert.equal((await bff.app.inject({ url, headers: { ...headers, 'if-none-match': read.headers.etag! } })).statusCode, 304);
    const question = first.questions[0];
    const payload = { operationId: randomUUID(), questionId: question.id, turnId: question.turnId, answer: question.options[0] };
    const answer = await bff.app.inject({ method: 'POST', url: url + '/respond', headers, payload });
    assert.equal(answer.statusCode, 200); assert.equal(answer.json().status, 'accepted'); assert.equal(answer.json().action, 'answer');
    assert.deepEqual((await bff.app.inject({ method: 'POST', url: url + '/respond', headers, payload })).json(), answer.json());
    assert.equal(adapter.sent.length, 1);
    const answered = (await bff.app.inject({ url, headers })).json(); assert.equal(answered.questions[0].answer, payload.answer);
    assert.equal((await bff.app.inject({ method: 'POST', url: url + '/respond', headers, payload: { ...payload, operationId: randomUUID() } })).json().error, 'question_already_answered');
    assert.equal((await bff.app.inject({ method: 'POST', url: url + '/respond', headers, payload: { ...payload, operationId: randomUUID(), questionId: 'missing' } })).json().error, 'question_unavailable');
    assert.equal((await bff.app.inject({ method: 'POST', url: url + '/respond', headers, payload: { ...payload, operationId: randomUUID(), answer: ' '.repeat(4) } })).json().error, 'invalid_answer');
    assert.equal((await bff.app.inject({ method: 'POST', url: url + '/respond', headers, payload: { ...payload, answer: 'changed' } })).statusCode, 409);
  } finally { await bff.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-questions-'))); await rm(directory, { recursive: true }); }
});

test('async question projection uses source metadata and accepted structured replies only', () => {
  const id = questionId('source-item', 0), turns: any[] = [{ id: 'turn-a', status: 'inProgress', items: [
    { type: 'reasoning', content: ['PRIVATE'], summary: ['Not a question'] },
    { type: 'agentMessage', id: 'source-item', questions: [{ title: 'Choose a path', options: ['One', 'Two'] }, { title: 'Freeform' }] },
  ] }];
  const first = projectQuestions('synthetic', turns, true, null);
  assert.equal(first.questions.length, 2); assert.deepEqual(first.questions[1]!.options, []); assert.ok(!JSON.stringify(first).includes('PRIVATE'));
  turns[0].items.push({ type: 'userMessage', content: [{ type: 'text', text: 'Synthetic ambient context\n## My request:\n' + answerText(first.questions[0]!, 'My answer') }] });
  const answered = projectQuestions('synthetic', turns, true, null); assert.equal(answered.questions[0]!.answer, 'My answer');
  assert.throws(() => validateAnswer(first, { operationId: randomUUID(), questionId: id, turnId: 'other', answer: 'One' }), (e: any) => e.code === 'question_changed');
  const large = projectQuestions('synthetic', [{ id: 'turn', status: 'inProgress', items: [{ type: 'agentMessage', id: 'item', questions: [{ title: 'x'.repeat(3000), options: ['One'] }] }] }], true, null);
  assert.equal(large.truncated, true); assert.equal(large.canAnswer, false);
});

test('question replies inherit owner mode and retain uncertain receipts across restart', async () => {
  const adapter = new RealCodex('unused'), commands: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'plan', activeTurnId: 'turn', settings: { model: 'synthetic', reasoningEffort: 'medium', resumeState: 'resumed' } });
  adapter.status.command = async (_owner, _method, params) => { commands.push(params); };
  adapter.rpc.request = async (method, params: any) => {
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: 'inProgress', items: [{ type: 'agentMessage', id: 'question', questions: [{ title: 'Choose', options: ['One'] }] }] }] };
    if (method === 'thread/items/list') return { data: [] };
    if (method === 'account/read') return { account: { id: 'synthetic', type: 'chatgpt' } };
    if (method === 'model/list') return { data: [{ model: 'synthetic', supportedReasoningEfforts: [{ reasoningEffort: 'medium' }] }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    throw new Error('Unexpected method');
  };
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-questions-'));
  try {
    const request = { operationId: randomUUID(), questionId: questionId('question', 0), turnId: 'turn', answer: 'One' };
    await adapter.answer('synthetic', request);
    assert.ok(commands[0].turnStart.request.input[0].text.startsWith('<send_user_message_question_reply>'));
    assert.ok(!Object.hasOwn(commands[0].turnStart.request, 'collaborationMode'));
    let calls = 0;
    const work = async (): Promise<'answer'> => { calls++; throw new HttpError(504, 'command_outcome_unknown', 'Synthetic'); };
    assert.equal((await new CommandJournal(directory).execute('scope', request.operationId, request, 'answer', work)).status, 'uncertain');
    assert.equal((await new CommandJournal(directory).execute('scope', request.operationId, request, 'answer', work)).status, 'uncertain'); assert.equal(calls, 1);
  } finally { await adapter.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-questions-'))); await rm(directory, { recursive: true }); }
});

test('question discovery reads bounded source items omitted from turn summaries and caches the projection', async () => {
  const adapter = new RealCodex('unused'); const calls: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', settings: { resumeState: 'resumed' } });
  adapter.rpc.request = async (method, params: any) => {
    calls.push({ method, params });
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: 'inProgress', items: [{ id: 'request', type: 'userMessage', content: [] }] }], nextCursor: 'older' };
    if (method === 'thread/items/list') return { data: [{ item: { id: 'actual-question', type: 'agentMessage', questions: [{ title: 'Source question', options: ['One', 'Two'] }] } }], nextCursor: 'more-items' };
    throw new Error('Unexpected read');
  };
  try {
    const first = await adapter.questions('synthetic');
    assert.equal(first.questions.length, 1); assert.equal(first.canAnswer, true); assert.equal(first.truncated, false);
    assert.equal(first.questions[0]!.question, 'Source question');
    const before = calls.length; assert.deepEqual(await adapter.questions('synthetic'), first); assert.equal(calls.length, before);
    const source = calls.find(c => c.method === 'thread/items/list'); assert.equal(source.params.limit, 30); assert.equal(source.params.sortDirection, 'asc');
    assert.ok(calls.every(c => !['thread/resume', 'thread/start'].includes(c.method)));
  } finally { await adapter.close(); }
});

test('answer keeps its original account boundary through the final send preparation', async () => {
  const adapter = new RealCodex('unused'); let writes = 0, identities = 0;
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.identity = async () => ++identities <= 2 ? 'old-account' : 'changed-account';
  adapter.questions = async id => projectQuestions(id, [{ id: 'turn', status: 'inProgress', items: [{ type: 'agentMessage', id: 'question', questions: [{ title: 'Choose', options: ['One'] }] }] }], true, null);
  adapter.status.ownerSettings = async () => ({ owner: 'owner', mode: 'default', activeTurnId: 'turn', settings: { model: 'synthetic', reasoningEffort: 'medium', resumeState: 'resumed' } });
  adapter.status.command = async () => { writes++; };
  adapter.rpc.request = async (method, params: any) => method === 'thread/read' ? { thread: { id: params.threadId } } : method === 'model/list' ? { data: [{ model: 'synthetic', supportedReasoningEfforts: [{ reasoningEffort: 'medium' }] }] } : { marketplaces: [] };
  try {
    await assert.rejects(adapter.answer('synthetic', { operationId: randomUUID(), questionId: questionId('question', 0), turnId: 'turn', answer: 'One' }), (error: any) => error.code === 'source_changed');
    assert.equal(writes, 0);
  } finally { await adapter.close(); }
});
