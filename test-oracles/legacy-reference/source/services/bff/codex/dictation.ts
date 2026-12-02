import { randomUUID } from 'node:crypto';
import { DICTATION } from '../dictation.js';
import { bytes, HttpError } from '../domain.js';
type Native = Record<string, any>;
export interface DictationAuth { account: Native; requirements: Native; auth: Native }
/** Matches Desktop dmo + workspace routing. No URLs or credentials come from Android. */
export async function transcribeNative(audio: Buffer, language: string | undefined, signal: AbortSignal, acquire: () => Promise<DictationAuth>, verify: () => Promise<void>, fetcher: typeof fetch = fetch): Promise<string> {
  signal.throwIfAborted();
  const { account, requirements, auth } = await acquire(); signal.throwIfAborted();
  if (bytes({ account, requirements, auth }) > 1_048_576) throw new HttpError(502, 'dictation_auth_unavailable', 'Codex authentication exceeded its response limit.');
  if (!['chatgpt', 'chatgptAuthTokens'].includes(auth.authMethod) || typeof auth.authToken !== 'string' || account.account?.type !== 'chatgpt') throw new HttpError(503, 'dictation_auth_unavailable', 'Sign in to ChatGPT on the PC to use dictation.');
  let claims: Native;
  try { claims = JSON.parse(Buffer.from(auth.authToken.split('.')[1] ?? '', 'base64url').toString('utf8')); } catch { throw new HttpError(503, 'dictation_auth_unavailable', 'Codex could not provide a usable dictation session.'); }
  const identity = claims['https://api.openai.com/auth'], accountId = identity?.chatgpt_account_id ?? identity?.account_id;
  const routing = account.workspaceRouting;
  if (typeof accountId !== 'string' || !accountId || !Number.isFinite(claims.exp) || claims.exp * 1000 <= Date.now() || !routing || routing.chatgptAccountId !== accountId) throw new HttpError(503, 'dictation_auth_unavailable', 'Refresh the ChatGPT session on the PC and retry dictation.', true);
  let origin: URL;
  try { origin = new URL(routing.backendOrigin); } catch { throw new HttpError(503, 'dictation_routing_unavailable', 'Dictation is unavailable for this workspace routing.'); }
  if (origin.protocol !== 'https:' || origin.origin !== routing.backendOrigin || !['chatgpt.com', 'us.chatgpt.com', 'us-cr.chatgpt.com', 'gov.chatgpt.com'].includes(origin.hostname) || !['NO_CONSTRAINT', 'us', 'us_cr'].includes(routing.accountRoutingOverride) || !Object.hasOwn(requirements, 'requirements') || requirements.requirements?.application?.network != null)
    throw new HttpError(503, 'dictation_routing_unavailable', 'This workspace requires a dictation transport that Mobile does not yet support.');
  const boundary = `----codex-transcribe-${randomUUID()}`;
  const body = Buffer.concat([Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="file"; filename="codex.wav"\r\nContent-Type: audio/wav\r\n\r\n`), audio,
    Buffer.from(`\r\n${language ? `--${boundary}\r\nContent-Disposition: form-data; name="language"\r\n\r\n${language}\r\n` : ''}--${boundary}--\r\n`)]);
  const headers: Record<string, string> = { Authorization: `Bearer ${auth.authToken}`, 'ChatGPT-Account-Id': accountId, originator: 'Codex Desktop', 'User-Agent': 'Codex Mobile', 'Content-Type': `multipart/form-data; boundary=${boundary}` };
  if (routing.accountRoutingOverride !== 'NO_CONSTRAINT') headers['X-OpenAI-Account-Routing-Override'] = routing.accountRoutingOverride;
  if (identity.is_fedramp === true) headers['X-OpenAI-Fedramp'] = 'true';
  await verify(); signal.throwIfAborted();
  try {
    const response = await fetcher(new URL('/backend-api/transcribe', origin), { method: 'POST', headers, body, redirect: 'error', signal });
    if (!response.ok) {
      await response.body?.cancel();
      if ([401, 403].includes(response.status)) throw new HttpError(503, 'dictation_auth_unavailable', 'Refresh the ChatGPT session on the PC and retry dictation.', true);
      if (response.status === 429) throw new HttpError(429, 'dictation_busy', 'The transcription service is busy. Retry this recording explicitly.', true);
      throw new HttpError(502, 'dictation_failed', 'The transcription service could not finish. Retry this recording explicitly.', true);
    }
    const chunks: Uint8Array[] = []; let length = 0;
    if (!response.body) throw new HttpError(502, 'dictation_response_invalid', 'The transcription service returned no text.');
    const reader = response.body.getReader();
    try { for (;;) { const next = await reader.read(); if (next.done) break; length += next.value.length; if (length > DICTATION.responseBytes) throw new HttpError(502, 'dictation_response_invalid', 'The transcription response exceeded its limit.'); chunks.push(next.value); } }
    finally { await reader.cancel().catch(() => {}); reader.releaseLock(); }
    let result: Native;
    try { result = JSON.parse(Buffer.concat(chunks).toString('utf8')); } catch { throw new HttpError(502, 'dictation_response_invalid', 'The transcription service returned invalid text.'); }
    if (typeof result.text !== 'string' || Buffer.byteLength(result.text) > DICTATION.textBytes) throw new HttpError(502, 'dictation_response_invalid', 'The transcription response exceeded its text limit.');
    await verify(); signal.throwIfAborted(); return result.text;
  } catch (error) {
    if (error instanceof HttpError) throw error;
    signal.throwIfAborted(); throw new HttpError(502, 'dictation_failed', 'The PC could not reach the transcription service. Retry this recording explicitly.', true);
  }
}
