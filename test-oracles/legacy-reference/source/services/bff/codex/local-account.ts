import { open } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import os from 'node:os';
import path from 'node:path';
import type { DictationAuth } from './dictation.js';
import { HttpError, bytes } from '../domain.js';

interface AuthReader { start(): Promise<void>; request(method: string, params: unknown): Promise<unknown>; dictationAuth(): Promise<DictationAuth>; close(): void }
/** Only a native managed-auth reader sees credentials. It never loads a thread. */
export class LocalAccountSource {
  private reader?: AuthReader;
  private stamp?: string;
  private gate = Promise.resolve();
  constructor(private create: () => AuthReader, private file = path.join(process.env.CODEX_HOME || path.join(os.homedir(), '.codex'), 'auth.json')) {}
  async revision() {
    let file;
    try {
      file = await open(this.file, 'r');
      if (!(await file.stat()).isFile()) throw Error('Not a credential file');
      const buffer = Buffer.alloc(256 * 1024 + 1); let size = 0;
      while (size < buffer.length) { const read = await file.read(buffer, size, buffer.length - size, null); if (!read.bytesRead) break; size += read.bytesRead; }
      if (size === buffer.length) throw Error('Credential file budget');
      return createHash('sha256').update(buffer.subarray(0, size)).digest('hex');
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code === 'ENOENT') return 'missing';
      throw new HttpError(503, 'codex_auth_unavailable', 'The current PC sign-in could not be checked. Retry.', true);
    } finally { await file?.close(); }
  }
  credentials(refresh = false): Promise<{ value: DictationAuth; revision: string }> {
    const task = this.gate.then(() => this.readCredentials(refresh));
    this.gate = task.then(() => {}, () => {}); return task;
  }
  private async readCredentials(refresh: boolean, retry = true): Promise<{ value: DictationAuth; revision: string }> {
    const stamp = await this.revision();
    if (!this.reader || stamp !== this.stamp) { this.close(); this.reader = this.create(); this.stamp = stamp; }
    await this.reader.start();
    if (refresh) await this.reader.request('account/read', { refreshToken: true });
    const value = await this.reader.dictationAuth();
    if (await this.revision() !== stamp) {
      if (retry) return this.readCredentials(false, false);
      throw new HttpError(409, 'source_changed', 'The PC sign-in changed during authorization. Retry.', true);
    }
    return { value, revision: stamp };
  }
  close() { this.reader?.close(); this.reader = undefined; this.stamp = undefined; }
}

/** Validate native routing and credential identity before native-to-native handoff. */
export function localChatgptCredential(value: DictationAuth) {
  if (bytes(value) > 1048576 || value.account.account?.type !== 'chatgpt' || !['chatgpt', 'chatgptAuthTokens'].includes(value.auth.authMethod) || typeof value.auth.authToken !== 'string') throw new HttpError(503, 'codex_account_missing', 'Sign in to ChatGPT on this PC and retry.', true);
  let claims;
  try { claims = JSON.parse(Buffer.from(value.auth.authToken.split('.')[1] ?? '', 'base64url').toString('utf8')); } catch { /* reject below */ }
  const accountId = value.account.workspaceRouting?.chatgptAccountId;
  if (typeof accountId !== 'string' || !accountId || accountId.length > 512 || claims?.['https://api.openai.com/auth']?.chatgpt_account_id !== accountId || !Number.isFinite(claims.exp) || claims.exp * 1000 <= Date.now()) throw new HttpError(503, 'codex_auth_unavailable', 'The current PC sign-in has no valid native credential. Retry.', true);
  return { expiresAt: claims.exp * 1000, login: { accessToken: value.auth.authToken, chatgptAccountId: accountId, ...(typeof value.account.account.planType === 'string' ? { chatgptPlanType: value.account.account.planType } : {}) } };
}
