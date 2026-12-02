import test from 'node:test';
import assert from 'node:assert/strict';
import { projectMessage } from '#legacy-bff/codex/message-attachments';
import { projectTurn } from '#legacy-bff/codex/history-adapter';
import { projectTimeline } from '#legacy-bff/codex/timeline';
import { answerText, questionId } from '#legacy-bff/codex/questions';
import { bytes, page } from '#legacy-bff/domain';
import { LIMITS } from '../contracts/types.js';

const form = { id: 'source-question', type: 'agentMessage', text: '', questions: [{ title: 'Which verification?', options: ['Smoke test', 'Full tests'] }, { title: 'Any notes?', options: [] }] };
const replies = [{ questionItemId: questionId(form.id, 0), question: 'Which verification?', answer: 'Smoke test' }, { questionItemId: questionId(form.id, 1), question: 'Any notes?', answer: 'Check [the docs](https://example.com).' }];
const receipt = '<send_user_message_question_reply>\n' + JSON.stringify(replies) + '\n</send_user_message_question_reply>';

test('history preserves source question identity and choices instead of an empty agent message', () => {
  const summary = projectTurn({ id: 'turn', status: 'inProgress', items: [form] });
  const message: any = summary.messages[0];
  assert.equal(message.questions?.length, 2);
  assert.equal(message.questions[0].id, questionId(form.id, 0));
  assert.deepEqual(message.questions[0].options, ['Smoke test', 'Full tests']);
  assert.equal(message.questions[0].truncated, false);
});

test('native generated question text is shown once while independent agent prose is preserved', () => {
  const one = { ...form, questions: [form.questions[0]], text: 'Which verification?\n- Smoke test\n- Full tests' };
  assert.equal(projectMessage(one, 'fallback').text, '');
  assert.equal(projectMessage({ ...one, text: 'Before we continue, please choose.' }, 'fallback').text, 'Before we continue, please choose.');
});

test('batched Desktop and accepted Mobile replies display human answers with exact question links', () => {
  for (const item of [
    { id: 'reply', type: 'userMessage', content: [{ type: 'text', text: 'Synthetic ambient context\n## My request:\n' + receipt }] },
    { id: 'optimistic', serverUserMessageId: 'reply', type: 'steeringUserMessage', status: 'accepted', input: [{ type: 'text', text: receipt }] },
  ]) {
    const message: any = projectMessage(item, 'fallback', 8192);
    assert.equal(message.text, 'Smoke test\n\nCheck [the docs](https://example.com).');
    assert.equal(message.questionReplies?.length, 2);
    assert.equal(message.questionReplies[0].questionId, questionId(form.id, 0));
    assert.ok(!JSON.stringify(message).includes('send_user_message_question_reply'));
  }
});

test('timeline keeps the source question and its later answer in order across turns', () => {
  const page: any = projectTimeline('chat', 'turn', [{ item: form }, { item: { id: 'reply', type: 'userMessage', content: [{ type: 'text', text: receipt }] } }], null);
  assert.deepEqual(page.events.map((event: any) => event.id), ['source-question', 'reply']);
  assert.equal(page.events[0].message.questions?.[0].id, page.events[1].message.questionReplies?.[0].questionId);
});

test('ordinary code, malformed wrappers and mixed prose are never reinterpreted as receipts', () => {
  for (const text of ['```json\n' + receipt + '\n```', 'Example: ' + receipt, '<send_user_message_question_reply>not JSON</send_user_message_question_reply>', '<send_user_message_question_reply>[{"answer":"unrelated"}]</send_user_message_question_reply>']) {
    const message: any = projectMessage({ id: 'literal', type: 'userMessage', content: [{ type: 'text', text }] }, 'fallback', 8192);
    assert.equal(message.text, text); assert.equal(message.questionReplies, undefined);
  }
});

test('single native answer parser remains compatible with exact pending-question receipts', () => {
  const text = answerText({ id: questionId(form.id, 0), turnId: 'turn', question: 'Which verification?', options: [], answer: null }, 'Done');
  assert.equal(projectMessage({ id: 'reply', type: 'userMessage', content: [{ type: 'text', text }] }, 'fallback').text, 'Done');
});

test('large question metadata stays within history/timeline budgets without losing source event identities', () => {
  const rows = Array.from({ length: 30 }, (_, index) => ({ id: `form-${index}`, type: 'agentMessage', questions: Array.from({ length: 12 }, () => ({ title: 'q'.repeat(2048), options: Array(12).fill('o'.repeat(512)) })) }));
  const timeline = projectTimeline('chat', 'turn', rows, null);
  assert.equal(timeline.events.length, rows.length);
  assert.ok(bytes(timeline) <= 131072); assert.equal(timeline.truncated, true);
  const turns = Array.from({ length: 10 }, (_, index) => projectTurn({ id: `turn-${index}`, status: 'completed', items: rows.slice(0, 4) }));
  const history = page('chat', turns, null);
  assert.equal(history.turns.length, 10); assert.ok(bytes(history) <= LIMITS.historyBytes); assert.equal(history.truncated, true);
});
