import { bytes, HttpError, type NativeQueueItem } from '../domain.js';
type Native = Record<string, any>;

/** Convert only known, losslessly representable original pending context.
 * Opaque IDE/restored context remains on the host and is never silently dropped.
 */
export function pendingInput(message: Native): NativeQueueItem {
  const c = message.context;
  const keys = new Set(['prompt', 'addedFiles', 'fileAttachments', 'imageAttachments', 'ideContext']);
  const fail = () => { throw new HttpError(409, 'queue_context_unavailable', 'This message contains context that cannot be sent immediately here. Keep it queued or use its original client.'); };
  if (!c || typeof c.prompt !== 'string' || Object.entries(c).some(([k, v]) => !keys.has(k) && v != null) || c.ideContext != null || c.addedFiles?.length) fail();
  const input: NativeQueueItem['input'] = [{ type: 'text', text: c.prompt, text_elements: [] }];
  for (const f of c.fileAttachments ?? []) {
    const path = f.fsPath ?? f.path;
    if (typeof path !== 'string' || !path || typeof f.label !== 'string') fail();
    input.push({ type: 'text', text: `Attached file: ${f.label}\n${path}`, text_elements: [] }, { type: 'mention', name: f.label, path });
  }
  for (const image of c.imageAttachments ?? []) {
    if (typeof image.localPath === 'string' && image.localPath) input.push({ type: 'localImage', path: image.localPath });
    else fail();
  }
  const value = { id: message.id, clientUserMessageId: message.id, input };
  if (bytes(value) > 262144) fail();
  return value;
}
export function pendingSendable(message: Native) { try { pendingInput(message); return true; } catch { return false; } }
