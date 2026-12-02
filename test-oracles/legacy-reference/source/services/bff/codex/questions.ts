import type { AnswerRequest, MessageQuestion, Question, QuestionPage, QuestionReply } from '../../../contracts/types.js';
import { bytes, clip, HttpError, revision } from '../domain.js';
type Native = Record<string, any>;
const opening = '<send_user_message_question_reply>', closing = '</send_user_message_question_reply>';
export const questionId = (item: string, index: number) => JSON.stringify(['request_user_input_async', item, index]);
/** Exact native receipt only. Prose, code examples and damaged envelopes stay literal. */
export function questionReplies(raw: string): QuestionReply[] | undefined {
  const separator = '\n## My request:\n', offset = raw.lastIndexOf(separator);
  const text = (offset < 0 ? raw : raw.slice(offset + separator.length)).trim();
  if (!text.startsWith(opening) || !text.endsWith(closing) || Buffer.byteLength(text) > 65536) return;
  try {
    const decoded = JSON.parse(text.slice(opening.length, -closing.length));
    const rows = Array.isArray(decoded) ? decoded : [decoded];
    if (!rows.length || rows.length > 12) return;
    const replies: QuestionReply[] = [];
    for (const row of rows) {
      if (typeof row?.questionItemId !== 'string' || row.questionItemId.length > 512 || typeof row.question !== 'string' || typeof row.answer !== 'string') return;
      const identity = JSON.parse(row.questionItemId);
      if (!Array.isArray(identity) || identity.length !== 3 || identity[0] !== 'request_user_input_async' || typeof identity[1] !== 'string' || !identity[1] || !Number.isInteger(identity[2]) || identity[2] < 0) return;
      const question = clip(row.question, 2048), answer = clip(row.answer, 16000);
      replies.push({ questionId: row.questionItemId, question: question.text, answer: answer.text, truncated: question.truncated || answer.truncated });
    }
    return replies;
  } catch { return; }
}
export function messageQuestions(item: Native): MessageQuestion[] | undefined {
  if (item.type !== 'agentMessage' || typeof item.id !== 'string' || !Array.isArray(item.questions) || !item.questions.length) return;
  const result: MessageQuestion[] = [];
  for (const [index, source] of item.questions.slice(0, 12).entries()) {
    if (typeof source?.title !== 'string' || !Array.isArray(source.options ?? []) || (source.options ?? []).some((value: unknown) => typeof value !== 'string')) continue;
    const id = questionId(item.id, index); if (id.length > 512) continue;
    const title = clip(source.title, 2048), choices = (source.options ?? []).slice(0, 12).map((value: string) => clip(value, 512));
    result.push({ id, question: title.text, options: choices.map((value: { text: string }) => value.text), truncated: title.truncated || source.options?.length > 12 || choices.some((value: { truncated: boolean }) => value.truncated) });
  }
  return result.length ? result : undefined;
}
/** The original async tool publishes agent-message questions and ordinary user replies. */
export function projectQuestions(threadId: string, turns: Native[], canAnswer: boolean, unavailableReason: string | null, scanTruncated = false): QuestionPage {
  const questions = new Map<string, Question>(); let truncated = false;
  // Desktop's pending-question indicator belongs to its latest active turn.
  // Historical unanswered forms remain transcript content, not pending input.
  const active = turns.findLast(turn => turn.status === 'inProgress');
  const sourceItems: Native[] = active?.items || [];
  for (const item of sourceItems) {
    if (item.type === 'agentMessage' && typeof item.id === 'string' && Array.isArray(item.questions)) {
      for (const [index, source] of item.questions.entries()) {
        const sourceOptions = source?.options ?? [];
        if (typeof source?.title !== 'string' || !Array.isArray(sourceOptions) || sourceOptions.some((o: unknown) => typeof o !== 'string')) { truncated = true; continue; }
        const title = clip(source.title, 2048), options = sourceOptions.slice(0, 12).map((value: string) => clip(value, 512));
        truncated ||= title.truncated || sourceOptions.length > 12 || options.some((value: { truncated: boolean }) => value.truncated);
        const id = questionId(item.id, index);
        if (id.length > 512 || typeof active!.id !== 'string' || active!.id.length > 128) { truncated = true; continue; }
        questions.set(id, { id, turnId: active!.id, question: title.text, options: options.map((value: { text: string }) => value.text), answer: null });
      }
    }
  }
  // Summary replies may be merged before their full question item. Resolve IDs
  // after gathering forms, as the Desktop transcript's answer index does.
  for (const item of sourceItems) {
    if (item.type !== 'userMessage' && !(item.type === 'steeringUserMessage' && item.status === 'accepted')) continue;
    const content = item.type === 'userMessage' ? item.content : item.input;
    const raw = (Array.isArray(content) ? content : []).filter((p: Native) => p.type === 'text' && typeof p.text === 'string').map((p: Native) => p.text).join('\n');
    // Desktop can prepend ambient context before this exact native separator.
    const separator = '\n## My request:\n', offset = raw.lastIndexOf(separator);
    const text = (offset < 0 ? raw : raw.slice(offset + separator.length)).trim();
    if (!text.startsWith(opening) || !text.endsWith(closing) || Buffer.byteLength(text) > 65536) continue;
    try {
      const decoded = JSON.parse(text.slice(opening.length, -closing.length));
      for (const answer of Array.isArray(decoded) ? decoded : [decoded]) {
        const question = questions.get(answer?.questionItemId);
        if (question && typeof answer.answer === 'string') question.answer = clip(answer.answer, 16000).text;
      }
    } catch { /* Ordinary user text is not a question receipt. */ }
  }
  truncated ||= questions.size > 12;
  const items = [...questions.values()].slice(-12);
  const data = { schemaVersion: 1 as const, threadId, questions: items, truncated: truncated || scanTruncated, canAnswer: canAnswer && !truncated, unavailableReason: truncated ? 'Some source questions exceed the mobile limits. Answer them in Codex Desktop.' : unavailableReason };
  const result = { ...data, revision: revision(data), observedAt: Date.now() };
  if (bytes(result) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'Questions exceeded their mobile response budget.');
  return result;
}
export function validateAnswer(page: QuestionPage, request: AnswerRequest): Question {
  if (!request.answer.trim() || request.answer.length > 4000) throw new HttpError(400, 'invalid_answer', 'Enter an answer of up to 4000 characters.');
  const question = page.questions.find(q => q.id === request.questionId);
  if (!question) throw new HttpError(404, 'question_unavailable', 'This question is no longer in the current reading window. Refresh the chat.');
  if (question.turnId !== request.turnId) throw new HttpError(409, 'question_changed', 'This question changed. Refresh it before answering.');
  if (question.answer !== null) throw new HttpError(409, 'question_already_answered', 'This question already has an answer. Refresh the chat.');
  if (!page.canAnswer) throw new HttpError(409, 'desktop_owner_unavailable', page.unavailableReason || 'Open this chat in Codex Desktop before answering.');
  return question;
}
export function answerText(question: Question, answer: string): string {
  return `${opening}\n${JSON.stringify([{ questionItemId: question.id, question: question.question, answer }])}\n${closing}`;
}
