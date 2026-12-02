/** Immutable compatibility fixture from e950af6 services/bff/composer.ts.
 * Extracted CommandJournal SHA-256: 94b4db497e9f89996442466108ada8dc9646d8b2627901a50411cb4625f5cb38. Do not update with the new implementation.
 * This prior schema-one reader must reject archive-dependent snapshots, never replay them.
 */
import path from 'node:path';
import { mkdir, readFile } from 'node:fs/promises';
import type { CommandResult } from '../../contracts/types.js';
import { HttpError, revision } from '#legacy-bff/domain';
import { writePrivateFile } from '#legacy-bff/private-file';
type Outcome = { hash: string; result: CommandResult; diagnostic?: HttpError['diagnostic']; failure?: { status: number; code: string; message: string; retryable?: boolean } };
/** Durable reservation is written before dispatch. Unknown outcomes never replay. */
export class LegacyCommandJournal {
  private rows: Record<string, Outcome> = Object.create(null);
  private ready?: Promise<void>;
  private gate = Promise.resolve();
  private running = new Map<string, Promise<CommandResult>>();
  private settlements = new Map<string, Outcome>();
  constructor(private directory: string, private write: typeof writePrivateFile = writePrivateFile) {}
  private initialize() {
    return this.ready ??= (async () => {
      await mkdir(this.directory, { recursive: true, mode: 0o700 });
      try { const data = JSON.parse(await readFile(path.join(this.directory, 'operations.json'), 'utf8')); if (data.schema !== 1) throw new Error('Unsupported operation journal schema.'); this.rows = data.rows; }
      catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
    })();
  }
  private async save(rows: Record<string, Outcome>) {
    const file = path.join(this.directory, 'operations.json');
    await this.write(file, JSON.stringify({ schema: 1, rows }));
  }
  private serialize<T>(work: () => Promise<T>): Promise<T> {
    const result = this.gate.then(work); this.gate = result.then(() => {}, () => {}); return result;
  }
  private async commit(key: string, row: Outcome) {
    const next = { ...this.rows, [key]: row };
    try { await this.save(next); }
    catch { throw new HttpError(503, 'operation_storage_unavailable', 'The PC could not save the operation. Retry this same operation after checking disk storage.', true); }
    this.rows = next;
  }
  private result(row: Outcome): CommandResult {
    if (row.failure) throw new HttpError(row.failure.status, row.failure.code, row.failure.message, row.failure.retryable ?? false);
    return row.result;
  }
  private async settle(key: string, row: Outcome) {
    // Retain a known owner outcome for persistence-only retries. It must not
    // leak into another operation's snapshot or acknowledge an unsaved result.
    this.settlements.set(key, row);
    await this.commit(key, row);
    this.settlements.delete(key);
  }
  private async perform(key: string, reservation: Outcome, operationId: string, work: () => Promise<CommandResult['action'] | Pick<CommandResult, 'action' | 'thread'>>) {
    let outcome: Outcome;
    try {
      const performed = await work();
      outcome = { ...reservation, result: { operationId, status: 'accepted', ...(typeof performed === 'string' ? { action: performed } : performed) } };
    } catch (error) {
      if (error instanceof HttpError && error.code !== 'command_outcome_unknown') {
        outcome = { ...reservation, failure: { status: error.status, code: error.code, message: error.message, retryable: error.retryable } };
      } else if (error instanceof HttpError && error.diagnostic) outcome = { ...reservation, diagnostic: error.diagnostic };
      else return reservation.result; // The durable unknown result never redispatches.
    }
    // Storage failures are outside the owner catch. They cannot be swallowed
    // as though the owner had durably accepted or rejected the command.
    await this.serialize(() => this.settle(key, outcome));
    return this.result(outcome);
  }
  async execute(scope: string, operationId: string, payload: unknown, action: CommandResult['action'], work: () => Promise<CommandResult['action'] | Pick<CommandResult, 'action' | 'thread'>>): Promise<CommandResult> {
    await this.initialize();
    const key = revision({ scope, operationId }), hash = revision(payload);
    const admitted = await this.serialize(async (): Promise<{ row?: Outcome; task?: Promise<CommandResult> }> => {
      const row = this.rows[key];
      if (row && row.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This operation ID belongs to a different request.');
      const active = this.running.get(key); if (active) return { task: active };
      const pending = this.settlements.get(key);
      if (pending) { await this.settle(key, pending); return { row: pending }; }
      if (row) return { row };
      if (Object.keys(this.rows).length >= 10000) throw new HttpError(507, 'operation_storage_full', 'The PC operation journal is full. No message was sent.');
      const reservation: Outcome = { hash, result: { operationId, status: 'uncertain', action } };
      await this.commit(key, reservation);
      const task = Promise.resolve().then(() => this.perform(key, reservation, operationId, work)).finally(() => {
        if (this.running.get(key) === task) this.running.delete(key);
      });
      this.running.set(key, task);
      return { task };
    });
    return admitted.task ? admitted.task : this.result(admitted.row!);
  }
  /** Only exact, source-scoped queue receipts may settle an old unknown command. */
  async reconcileQueue(scope: string, operationId: string, payload: unknown) {
    await this.initialize(); const key = revision({ scope, operationId });
    return this.serialize(async () => {
      const row = this.settlements.get(key) ?? this.rows[key];
      if (!row || row.result.action !== 'queue' || row.failure || this.running.has(key)) return false;
      if (row.hash !== revision(payload)) throw new HttpError(409, 'operation_conflict', 'This operation ID belongs to a different request.');
      if (row.result.status !== 'accepted' || this.settlements.has(key)) await this.settle(key, { ...row, result: { ...row.result, status: 'accepted' } });
      return true;
    });
  }
}

