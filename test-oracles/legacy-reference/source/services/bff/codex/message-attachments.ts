import { createHash } from 'node:crypto';
import path from 'node:path';
import os from 'node:os';
import type { HistoryAttachment, Message } from '../../../contracts/types.js';
import { clip } from '../domain.js';
import { parseDesktopAttachmentText } from './attachment-text.js';
import { isManagedClipboardPath } from '../historical-media.js';
import { workspaceLinks } from './workspace-links.js';
import { messageQuestions, questionReplies } from './questions.js';

type Native = Record<string, any>;
export interface SourceAttachment { descriptor: HistoryAttachment; workspaceLink?: boolean; imageView?: boolean; source: { type: 'file' | 'data' | 'unavailable'; value: string } }
export interface HistoricalMediaSource { attachment: SourceAttachment; cwd?: string }
export interface AttachmentContext { cwd?: string; uploadsDirectory?: string }
const imageTypes: Record<string, string> = { '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.gif': 'image/gif', '.webp': 'image/webp' };
export const safeAttachmentName = (value: string) => value.replace(/[\u0000-\u001f\u007f]/g, '').replace(/[/\\:]/g, '_').slice(0, 160) || 'attachment';
const basename = (value: string) => safeAttachmentName(path.win32.basename(value.replace(/\//g, '\\')));
const inlineEvidence = (content: Native[], context: AttachmentContext) => ({ inlineImageCount: content.filter(part => part.type === 'image' && typeof part.url === 'string' && /^data:image\/(png|jpeg|gif|webp);base64,/i.test(part.url)).length, otherAttachmentCount: content.filter(part => part.type !== 'text' && !(part.type === 'image' && typeof part.url === 'string' && /^data:image\/(png|jpeg|gif|webp);base64,/i.test(part.url))).length, isManagedClipboard: isManagedClipboardPath, isManagedUpload: (value: string) => managedUpload(value, context) });
function managedUpload(value: string, context: AttachmentContext) {
  if (!context.uploadsDirectory || /[\u0000-\u001f]/.test(value) || value.split(/[\\/]/).some(part => part === '.' || part === '..')) return false;
  const normalized = value.replace(/\\/g, '/'), root = path.resolve(context.uploadsDirectory).replace(/\\/g, '/').replace(/\/$/, '') + '/';
  const matches = process.platform === 'win32' ? normalized.toLowerCase().startsWith(root.toLowerCase()) : normalized.startsWith(root);
  return matches && /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}-[^/:]+$/i.test(normalized.slice(root.length));
}
export function managedTextAttachment(value: string, context: AttachmentContext = {}): boolean {
  if (!/^(?:[a-z]:[\\/]|\/[^/])/i.test(value) || /[\u0000-\u001f]/.test(value) || value.split(/[\\/]/).some(part => part === '.' || part === '..')) return false;
  if (managedUpload(value, context)) return true;
  const normalized = value.replace(/\\/g, '/'), uuid = '[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}';
  const home = (process.env.CODEX_HOME || path.join(os.homedir(), '.codex')).replace(/\\/g, '/');
  const project = context.cwd?.replace(/\\/g, '/').replace(/\/$/, '') + '/.codex-attachments/';
  const relative = normalized.toLowerCase().startsWith(home.toLowerCase() + '/attachments/') ? normalized.slice(home.length + '/attachments/'.length) : context.cwd && normalized.toLowerCase().startsWith(project.toLowerCase()) ? normalized.slice(project.length) : undefined;
  return Boolean(relative && new RegExp(`^${uuid}/(${uuid}/)?[^/:]+$`, 'i').test(relative));
}
function sourceItem(item: Native) {
  const accepted = item.type === 'steeringUserMessage' && item.status === 'accepted';
  return item.type === 'userMessage' || accepted ? { content: accepted ? item.input : item.content, id: item.id } : null;
}
/** Only native input structure authorizes a media reference; plain text never does. */
export function sourceAttachments(item: Native, context: AttachmentContext = {}): SourceAttachment[] {
  if (item.type === 'imageView' && typeof item.id === 'string' && item.id.length > 0 && item.id.length <= 512) {
    const value = typeof item.path === 'string' ? item.path : '';
    const local = /^(?:[a-z]:[\\/]|\/[^/])/i.test(value) && value.length <= 4096 && !/[\u0000-\u001f\u007f]/.test(value);
    const media = { type: local ? 'file' as const : 'unavailable' as const, value };
    const name = local ? basename(value) : 'Image';
    const id = createHash('sha256').update(JSON.stringify([item.id, 'imageView', media])).digest('hex');
    return [{ descriptor: { id, itemId: item.id, name, kind: 'image', mimeType: imageTypes[path.extname(name).toLowerCase()] || null,
      canOpen: local, unavailableReason: local ? null : 'This viewed image has no supported local source.', size: null }, imageView: true, source: media }];
  }
  if (item.type === 'agentMessage' && typeof item.id === 'string' && typeof item.text === 'string') return workspaceLinks(item.id, item.text, context.cwd);
  const source = sourceItem(item);
  if (!source || typeof source.id !== 'string' || !source.id || source.id.length > 512 || !Array.isArray(source.content)) return [];
  const result: SourceAttachment[] = [];
  for (const [index, part] of source.content.entries()) {
    let media: SourceAttachment['source'], name: string, kind: HistoryAttachment['kind'] = 'image', mimeType: string | null = null;
    if (part?.type === 'localImage' && typeof part.path === 'string') {
      const absolute = /^(?:[a-z]:[\\/]|\/[^/])/i.test(part.path) && !/[\u0000-\u001f]/.test(part.path);
      media = { type: absolute ? 'file' : 'unavailable', value: part.path }; name = absolute ? basename(part.path) : 'Image'; mimeType = imageTypes[path.extname(name).toLowerCase()] || null;
    } else if (part?.type === 'image') {
      const value = typeof part.url === 'string' ? part.url : typeof part.fileId === 'string' ? part.fileId : '';
      const match = /^data:(image\/(?:png|jpeg|gif|webp));base64,/i.exec(value);
      media = { type: match ? 'data' : 'unavailable', value }; mimeType = match?.[1]?.toLowerCase() || null;
      name = `Image ${result.length + 1}${mimeType ? '.' + (mimeType === 'image/jpeg' ? 'jpg' : mimeType.slice(6)) : ''}`;
    } else if (part?.type === 'mention' && typeof part.path === 'string' && typeof part.name === 'string' && source.content.some((text: Native) => text.type === 'text' && text.text === `Attached file: ${part.name}\n${part.path}`)) {
      // The Mobile writer emits this exact pair. Ordinary file mentions remain text.
      media = { type: 'file', value: part.path }; name = safeAttachmentName(part.name); kind = 'file';
    } else continue;
    const id = createHash('sha256').update(JSON.stringify([source.id, index, kind, media])).digest('hex');
    result.push({ descriptor: { id, itemId: source.id, name, kind, mimeType, canOpen: media.type !== 'unavailable', unavailableReason: media.type === 'unavailable' ? 'This image source cannot be opened by Mobile.' : null, size: null }, source: media });
  }
  const candidates = result.filter(value => value.source.type === 'file').map(value => ({ path: value.source.value, kind: value.descriptor.kind }));
  for (const [index, part] of source.content.entries()) if (part.type === 'text' && typeof part.text === 'string') {
    const parsed = parseDesktopAttachmentText(part.text, candidates, value => managedTextAttachment(value, context), inlineEvidence(source.content, context));
    for (const [fileIndex, file] of parsed.files.entries()) {
      const existing = result.find(value => value.source.value === file.path && value.descriptor.kind === file.kind);
      if (existing) { existing.descriptor.name = safeAttachmentName(file.name); continue; }
      if (file.kind === 'image') { const imageIndex = parsed.files.slice(0, fileIndex).filter(value => value.kind === 'image').length; const inline = result.filter(value => value.source.type === 'data')[imageIndex]; if (inline) inline.descriptor.name = safeAttachmentName(file.name); }
      if (file.kind !== 'file') continue;
      const media = { type: 'file' as const, value: file.path }, id = createHash('sha256').update(JSON.stringify([source.id, `desktop:${index}:${fileIndex}`, media])).digest('hex');
      result.push({ descriptor: { id, itemId: source.id, name: safeAttachmentName(file.name), kind: 'file', mimeType: null, canOpen: true, unavailableReason: null, size: null }, source: media });
    }
  }
  return result;
}
export function projectMessage(item: Native, fallbackId: string, limit = 2048, context: AttachmentContext = {}): Message {
  const source = sourceItem(item), user = Boolean(source);
  const content = Array.isArray(source?.content) ? source.content : [];
  const media = sourceAttachments(item, context);
  const candidates = media.filter(value => value.source.type === 'file').map(value => ({ path: value.source.value, kind: value.descriptor.kind }));
  const text = user ? content.filter((part: Native) => part.type === 'text' && typeof part.text === 'string' && !content.some((mention: Native) => mention.type === 'mention' && part.text === `Attached file: ${mention.name}\n${mention.path}` && media.some(value => value.descriptor.kind === 'file' && value.source.value === mention.path))).map((part: Native) => parseDesktopAttachmentText(part.text, candidates, value => managedTextAttachment(value, context), inlineEvidence(content, context)).text).join('\n') : String(item.text || '');
  const replies = user ? questionReplies(text) : undefined, questions = messageQuestions(item);
  const generatedQuestionText = questions?.map(question => [question.question, ...question.options.map(option => `- ${option}`)].join('\n')).join('\n\n');
  const displayText = generatedQuestionText && text.trim() === generatedQuestionText ? '' : text;
  const bounded = clip(replies ? replies.map(reply => reply.answer).join('\n\n') : displayText, limit);
  const attachments = media.slice(0, 8).map(value => value.descriptor), attachmentsTruncated = media.length > attachments.length;
  const unknownInput = content.some((part: Native) => !['text', 'localImage', 'image', 'mention'].includes(part.type));
  return { id: String(item.type === 'steeringUserMessage' && item.serverUserMessageId || item.id || fallbackId), role: user ? 'user' : 'assistant', ...(item.type === 'agentMessage' && typeof item.id === 'string' && item.id.length > 0 && item.id.length <= 512 ? { branchable: true } : {}), ...bounded, truncated: bounded.truncated || unknownInput || attachmentsTruncated || Boolean(questions && (questions.some(q => q.truncated) || item.questions.length > questions.length)) || Boolean(replies?.some(q => q.truncated)), ...(user || media.length ? { attachments, attachmentsTruncated } : {}), ...(questions ? { questions } : {}), ...(replies ? { questionReplies: replies } : {}) };
}

/** The exact authored suffix of an independently proven Desktop attachment prefix. */
export function primaryInputText(content: Native[], context: AttachmentContext = {}) {
  const raw = content[0]?.text;
  if (typeof raw !== 'string') return { text: '', prefix: '' };
  const media = sourceAttachments({ id: 'queue-edit', type: 'userMessage', content }, context);
  const candidates = media.filter(value => value.source.type === 'file').map(value => ({ path: value.source.value, kind: value.descriptor.kind }));
  const parsed = parseDesktopAttachmentText(raw, candidates, value => managedTextAttachment(value, context), inlineEvidence(content, context));
  return { text: parsed.text, prefix: parsed.stripped ? raw.slice(0, raw.length - parsed.text.length) : '' };
}
