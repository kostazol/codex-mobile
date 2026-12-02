import type { QueuePage } from '../../../contracts/types.js';
import { bytes, clip, HttpError, revision } from '../domain.js';
import { projectMessage, primaryInputText, type AttachmentContext } from './message-attachments.js';
import { QUEUE_CONTEXT_BYTES } from './queue-media.js';
type Native = Record<string, any>;
export function queueSource(value: Native): Native[] {
  if (bytes(value) > QUEUE_CONTEXT_BYTES || !Array.isArray(value.data) || value.data.length > 20 || value.data.some((row: Native) => typeof row.id !== 'string' || !row.id.length || row.id.length > 128 || typeof row.clientUserMessageId !== 'string' || !Array.isArray(row.input))) throw new HttpError(502, 'source_budget_exceeded', 'The native queue exceeded its bounded source contract.');
  return value.data;
}
export function editableQueueInput(input: Native[]) {
  if (input[0]?.type !== 'text' || typeof input[0].text !== 'string' || input[0].text_elements?.length) return false;
  for (let n = 1; n < input.length; n++) {
    const part = input[n]!;
    if (part.type === 'localImage' || part.type === 'image') continue;
    const mention = input[n + 1];
    if (part.type === 'text' && !part.text_elements?.length && mention?.type === 'mention' && part.text === `Attached file: ${mention.name}\n${mention.path}`) { n++; continue; }
    return false;
  }
  return true;
}
export function editQueueInput(input: Native[], text: string, context: AttachmentContext = {}): Native[] {
  if (!editableQueueInput(input)) throw new HttpError(409, 'queue_edit_unavailable', 'This message has context that cannot be edited here.');
  return [{ ...input[0], text: primaryInputText(input, context).prefix + text }, ...input.slice(1)];
}
export function queuePreview(id: string, input: Native[], context: AttachmentContext = {}) {
  const message = projectMessage({ id, type: 'userMessage', content: input }, id, 4096, context);
  return { text: message.text, truncated: message.truncated, previewAttachments: message.attachments?.map(({ name, kind }) => ({ name, kind })) ?? [] };
}
export function projectSharedQueue(id: string, source: Native, canSendNow: boolean, unavailableReason: string | null, context: AttachmentContext = {}): QueuePage {
  const rows = queueSource(source);
  const items = rows.map(row => {
    const preview = queuePreview(row.id, row.input, context);
    const hidden = row.input.some((part: Native) => part.type !== 'text');
    return { id: row.id, message: { operationId: row.clientUserMessageId, text: preview.text || (hidden ? '[Attachment or rich input]' : ''), model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'queue' as const }, attachments: [], previewAttachments: preview.previewAttachments, state: 'queued' as const, error: null, createdAt: 0, editable: editableQueueInput(row.input) && !preview.truncated && preview.text === primaryInputText(row.input, context).text, canSendNow, sendNowUnavailableReason: canSendNow ? null : unavailableReason };
  });
  const value: QueuePage = { schemaVersion: 1, threadId: id, source: 'codex', canPause: false, paused: false, items, truncated: Boolean(source.nextCursor) || rows.some(row => clip(row.input.filter((part: Native) => part.type === 'text').map((part: Native) => part.text || '').join('\n'), 4096).truncated), revision: revision({ source, canSendNow, unavailableReason }), observedAt: Date.now() };
  let cap = 4096;
  while (bytes(value) > 65536 && cap > 128) { cap /= 2; value.truncated = true; value.items.forEach(item => { const clipped = clip(item.message.text, cap); item.message.text = clipped.text; if (clipped.truncated) item.editable = false; }); }
  if (bytes(value) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'The native queue exceeded its response budget.');
  return value;
}
