import path from 'node:path';
import { mkdir, readFile } from 'node:fs/promises';
import type { BranchRequest, CommandResult, ThreadSummary } from '../../contracts/types.js';
import { HttpError, revision, type BranchHooks } from './domain.js';
import { writePrivateFile } from './private-file.js';
import { JournalArchive } from './journal-archive.js';

type Row = { hash: string; dispatched: boolean; result: CommandResult; failure?: { status: number; code: string; message: string } };
/** Durable branch admission, dispatch intent and destination checkpoints. */
export class BranchJournal {
  private rows: Record<string, Row> = Object.create(null);
  private ready?: Promise<void>;
  private gate = Promise.resolve();
  private running = new Map<string, Promise<CommandResult>>();
  private settlements = new Map<string, Row>();
  private archived = false;
  private archive: JournalArchive;
  constructor(private directory: string, private write: typeof writePrivateFile = writePrivateFile, archive?: JournalArchive) { this.archive = archive ?? new JournalArchive(directory, 'branches'); }
  private initialize() { return this.ready ??= (async () => {
    await mkdir(this.directory, { recursive: true, mode: 0o700 });
    try { const data = JSON.parse(await readFile(path.join(this.directory, 'branches.json'), 'utf8')); if ((data.schema !== 1 && !(data.schema === 2 && data.archive === 1)) || !data.rows || typeof data.rows !== 'object' || Array.isArray(data.rows)) throw Error('Invalid branch journal'); this.rows = data.rows; this.archived = data.schema === 2; if (this.archived) await this.archive.verify(); }
    catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
  })().catch(() => { this.ready = undefined; throw this.unavailable(); }); }
  private serialize<T>(work: () => Promise<T>): Promise<T> { const task = this.gate.then(work); this.gate = task.then(() => {}, () => {}); return task; }
  private async commit(key: string, row: Row) {
    const immutable = structuredClone(row), next = { ...this.rows, [key]: immutable };
    let hot = next, archived = this.archived;
    try {
      // Keep the committing row hot until its snapshot is durable; a new fork
      // is not yet in running, and perform() needs this row for its checkpoints.
      const cold = Object.keys(this.rows).filter(candidate => candidate !== key && !this.running.has(candidate) && !this.settlements.has(candidate)).slice(0, Math.max(0, Object.keys(next).length - 256));
      if (cold.length) {
        await this.archive.put(Object.fromEntries(cold.map(key => [key, next[key]!])), archived); archived = true;
        const remove = new Set(cold); hot = Object.fromEntries(Object.entries(next).filter(([key]) => !remove.has(key)));
      }
      await this.write(path.join(this.directory, 'branches.json'), JSON.stringify({ schema: archived ? 2 : 1, ...(archived ? { archive: 1 } : {}), rows: hot }));
    }
    catch { throw new HttpError(503, 'branch_storage_unavailable', 'The PC could not save this fork operation. Check disk storage and retry the same operation.', true); }
    this.rows = hot; this.archived = archived;
  }
  private unavailable() { return new HttpError(503, 'branch_storage_unavailable', 'The PC could not verify the fork journal. Check disk storage and retry this same operation.', true); }
  private async lookup(key: string) {
    try { return this.rows[key] ?? (this.archived ? await this.archive.get<Row>(key) : undefined); }
    catch { throw this.unavailable(); }
  }
  async close() { await this.archive.close(); }
  private async settle(key: string, row: Row) {
    this.settlements.set(key, structuredClone(row));
    await this.commit(key, row); this.settlements.delete(key);
  }
  private result(row: Row): CommandResult {
    if (row.failure) throw new HttpError(row.failure.status, row.failure.code, row.failure.message);
    return structuredClone(row.result);
  }
  private async perform(key: string, work: (hooks: BranchHooks, known?: ThreadSummary) => Promise<ThreadSummary>) {
    try {
      const known = this.rows[key]!.result.thread;
      const thread = await work({
        dispatch: () => this.serialize(async () => {
          const row = this.rows[key]!;
          if (row.dispatched) throw new HttpError(409, 'branch_already_dispatched', 'This fork was already dispatched.');
          await this.commit(key, { ...row, dispatched: true });
        }),
        created: thread => this.serialize(async () => {
          const row = this.rows[key]!;
          await this.settle(key, { ...row, result: { ...row.result, thread } });
        }),
      }, known ? structuredClone(known) : undefined);
      await this.serialize(async () => {
        const row = this.rows[key]!;
        await this.settle(key, { ...row, result: { ...row.result, status: 'accepted', thread } });
      });
    } catch (error) {
      // Storage errors must not become accepted/unknown owner outcomes.
      if (error instanceof HttpError && error.code === 'branch_storage_unavailable') throw error;
      const row = this.rows[key]!;
      if (error instanceof HttpError && (!row.dispatched || !row.result.thread && ['command_rejected', 'session_in_use'].includes(error.code))) {
        await this.serialize(() => this.settle(key, { ...this.rows[key]!, failure: { status: error.status, code: error.code, message: error.message } }));
        throw error;
      }
      // An unknown creation never repeats. A durable destination only resumes
      // its readback/setup path, as in the existing branch protocol.
    }
    return this.result(this.rows[key]!);
  }
  async execute(scope: string, epoch: string, sourceId: string, request: BranchRequest, work: (hooks: BranchHooks, known?: ThreadSummary) => Promise<ThreadSummary>, assertCurrent?: () => void | Promise<void>): Promise<CommandResult> {
    await this.initialize();
    const key = revision({ scope, operationId: request.operationId }), hash = revision({ epoch, sourceId, request });
    const admitted = await this.serialize(async (): Promise<{ row?: Row; task?: Promise<CommandResult> }> => {
      const old = await this.lookup(key);
      if (assertCurrent) await assertCurrent();
      if (old && old.hash !== hash) throw new HttpError(409, 'operation_conflict', 'This operation ID belongs to another branch request.');
      const active = this.running.get(key); if (active) return { task: active };
      const pending = this.settlements.get(key); if (pending) await this.settle(key, pending);
      const row = await this.lookup(key);
      if (assertCurrent) await assertCurrent();
      if (row?.failure || row?.result.status === 'accepted' || row?.dispatched && !row.result.thread) return { row };
      if (!row) {
        await this.commit(key, { hash, dispatched: false, result: { operationId: request.operationId, action: 'branch', status: 'uncertain' } });
      } else if (!this.rows[key]) await this.commit(key, row);
      const task = Promise.resolve().then(() => this.perform(key, work)).finally(() => { if (this.running.get(key) === task) this.running.delete(key); });
      this.running.set(key, task); return { task };
    });
    return admitted.task ?? this.result(admitted.row!);
  }
}
