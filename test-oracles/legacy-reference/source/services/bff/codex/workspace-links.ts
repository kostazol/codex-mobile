import path from 'node:path';
import { createHash } from 'node:crypto';
import type { SourceAttachment } from './message-attachments.js';

export function workspaceFilePath(target: string, cwd?: string): string | null {
  if (!cwd || !path.isAbsolute(cwd) || target.length > 4096 || /[\u0000-\u001f\u007f]/.test(target)) return null;
  let value: string;
  try { value = decodeURIComponent(target).replace(/(?:#L\d+(?:C\d+)?|:\d+(?::\d+)?)$/, ''); } catch { return null; }
  if (/^(?![a-z]:[\\/])[a-z][\w+.-]*:/i.test(value) || /^[\\/]{2}/.test(value)) return null;
  const file = path.resolve(cwd, value), relative = path.relative(path.resolve(cwd), file);
  if (!relative || relative.startsWith('..') || path.isAbsolute(relative) || relative.includes(':')) return null;
  if (relative.split(/[\\/]/).some(part => /^\.(git|ssh|aws|codex|local)$|^\.env(?:\.|$)|^(?:auth|credentials|secrets)(?:\.|$)|\.(?:pem|key|p12|pfx)$/i.test(part))) return null;
  return file;
}

/** Only published Markdown destinations are candidates; literal paths/code are not. */
export function workspaceLinks(itemId: string, text: string, cwd?: string): SourceAttachment[] {
  const visible = text.slice(0, 262144).replace(/```[\s\S]*?(?:```|$)/g, '').replace(/`+[^`]*`+/g, '');
  const links = [...visible.matchAll(/\[[^\]\n]+\]\((?:<([^>\n]+)>|((?:[^()\s]|\([^()\n]*\))+))\)/g)].slice(0, 16);
  const result: SourceAttachment[] = [];
  for (const match of links) {
    const target = match[1] || match[2]!;
    if (/^[a-z][\w+.-]*:\/\//i.test(target) || target.startsWith('#')) continue;
    const file = workspaceFilePath(target, cwd);
    const id = createHash('sha256').update(JSON.stringify([itemId, 'workspace-link', target])).digest('hex');
    if (result.some(row => row.descriptor.id === id)) continue;
    result.push({ workspaceLink: true, descriptor: { id, itemId, name: path.basename(file || target).slice(0, 160), kind: 'file', mimeType: null, canOpen: file !== null, unavailableReason: file ? null : 'This link is outside the session workspace or references protected local state.', linkTarget: target }, source: { type: file ? 'file' : 'unavailable', value: file || '' } });
  }
  return result;
}
