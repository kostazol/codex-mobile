import { createHash } from 'node:crypto';
import type { DictationRequest, DictationResult } from '../../contracts/types.js';
import { HttpError } from './domain.js';

export const DICTATION = { audioBytes: 1_920_044, textBytes: 16_384, responseBytes: 65_536, durationMs: 60_000, ttlMs: 300_000, timeoutMs: 45_000, entries: 64 } as const;
export const audioBase64Limit = Math.ceil(DICTATION.audioBytes / 3) * 4;
/** The Android recorder emits one canonical PCM16/mono/16kHz WAV, never a PC path. */
export function decodeDictation(input: DictationRequest): Buffer {
  const value = input.audioBase64;
  if (typeof value !== 'string' || value.length > audioBase64Limit || value.length % 4 !== 0 || !/^[A-Za-z0-9+/]*={0,2}$/.test(value)) throw new HttpError(400, 'invalid_audio', 'Record up to sixty seconds of audio and try again.');
  const audio = Buffer.from(value, 'base64');
  if (audio.toString('base64') !== value || audio.length < 8044 || audio.length > DICTATION.audioBytes || (audio.length - 44) % 2 !== 0 ||
    audio.toString('ascii', 0, 4) !== 'RIFF' || audio.readUInt32LE(4) !== audio.length - 8 || audio.toString('ascii', 8, 16) !== 'WAVEfmt ' ||
    audio.readUInt32LE(16) !== 16 || audio.readUInt16LE(20) !== 1 || audio.readUInt16LE(22) !== 1 || audio.readUInt32LE(24) !== 16000 ||
    audio.readUInt32LE(28) !== 32000 || audio.readUInt16LE(32) !== 2 || audio.readUInt16LE(34) !== 16 || audio.toString('ascii', 36, 40) !== 'data' || audio.readUInt32LE(40) !== audio.length - 44)
    throw new HttpError(400, 'invalid_audio', 'The recording must be mono PCM16 WAV at 16 kHz, between 0.25 and 60 seconds.');
  if (input.language !== undefined && !/^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8}){0,3}$/.test(input.language)) throw new HttpError(400, 'invalid_language', 'Choose a supported recording language.');
  return audio;
}

interface Receipt { scope: string; hash: string; expires: number; result?: DictationResult; task?: Promise<DictationResult>; controller?: AbortController; callers: number }
/** Volatile receipts retain only hashes and bounded text; audio never reaches disk. */
export class DictationCache {
  private entries = new Map<string, Receipt>();
  private running = new Map<string, number>();
  constructor(private now: () => number = Date.now) {}
  prune() { for (const [key, entry] of this.entries) if (!entry.task && entry.expires <= this.now()) this.entries.delete(key); }
  clear(scope?: string) { for (const [key, entry] of this.entries) if (scope === undefined || entry.scope === scope) { entry.controller?.abort(); this.entries.delete(key); } }
  private subscribe(entry: Receipt, signal: AbortSignal): Promise<DictationResult> {
    entry.callers++;
    return new Promise((resolve, reject) => {
      let finished = false;
      const release = () => {
        if (finished) return false; finished = true; signal.removeEventListener('abort', abort); entry.callers--;
        if (entry.callers === 0 && entry.task) entry.controller?.abort();
        return true;
      };
      const abort = () => { if (release()) reject(new HttpError(499, 'dictation_cancelled', 'Dictation was cancelled.', true)); };
      signal.addEventListener('abort', abort, { once: true });
      entry.task!.then(value => { if (release()) resolve(value); }, error => { if (release()) reject(error); });
      if (signal.aborted) abort();
    });
  }
  async execute(scope: string, input: DictationRequest, signal: AbortSignal, work: (audio: Buffer, signal: AbortSignal) => Promise<string>): Promise<DictationResult> {
    signal.throwIfAborted(); this.prune();
    const audio = decodeDictation(input);
    const key = JSON.stringify([scope, input.operationId]);
    const hash = createHash('sha256').update(audio).update('\0').update(input.language ?? '').digest('hex');
    let entry = this.entries.get(key);
    if (entry && entry.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This dictation ID belongs to a different recording.');
    if (entry?.result) return entry.result;
    if (entry?.task) return this.subscribe(entry, signal);
    if ((this.running.get(scope) ?? 0) >= 1 || [...this.running.values()].reduce((sum, n) => sum + n, 0) >= 2) throw new HttpError(429, 'dictation_busy', 'Another recording is being transcribed. Retry when it finishes.', true);
    if (!entry && this.entries.size >= DICTATION.entries) throw new HttpError(429, 'dictation_busy', 'The recent dictation cache is full. Retry in a few minutes.', true);
    entry ??= { scope, hash, expires: this.now() + DICTATION.ttlMs, callers: 0 }; this.entries.set(key, entry);
    const receipt = entry, controller = new AbortController(); receipt.controller = controller;
    const combined = AbortSignal.any([controller.signal, AbortSignal.timeout(DICTATION.timeoutMs)]);
    this.running.set(scope, (this.running.get(scope) ?? 0) + 1);
    const task = Promise.resolve().then(async () => {
      try {
        combined.throwIfAborted(); const text = await work(audio, combined); combined.throwIfAborted();
        if (typeof text !== 'string' || Buffer.byteLength(text) > DICTATION.textBytes) throw new HttpError(502, 'dictation_response_invalid', 'The transcription response exceeded its text limit.');
        const result = { operationId: input.operationId, text };
        if (Buffer.byteLength(JSON.stringify(result)) > DICTATION.responseBytes) throw new HttpError(502, 'dictation_response_invalid', 'The encoded transcription response exceeded its limit.');
        if (this.entries.get(key) === receipt) { receipt.result = result; receipt.expires = this.now() + DICTATION.ttlMs; }
        return result;
      } catch (error) {
        if (combined.aborted) throw new HttpError(combined.reason?.name === 'TimeoutError' ? 504 : 499, combined.reason?.name === 'TimeoutError' ? 'dictation_timeout' : 'dictation_cancelled', combined.reason?.name === 'TimeoutError' ? 'Transcription timed out. Retry this recording explicitly.' : 'Dictation was cancelled.', true);
        throw error;
      } finally {
        receipt.task = undefined; receipt.controller = undefined;
        const count = (this.running.get(scope) ?? 1) - 1; if (count) this.running.set(scope, count); else this.running.delete(scope);
      }
    });
    receipt.task = task; return this.subscribe(receipt, signal);
  }
}
