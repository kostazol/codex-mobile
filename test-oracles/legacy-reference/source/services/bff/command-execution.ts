import type { CommandJournal } from './composer.js';

export interface CommandContext {
  readonly epoch: string;
  readonly boundary: string;
  readonly admit: () => Promise<void>;
}

type JournalInput = Parameters<CommandJournal['execute']>;

/** Connects the captured account to durable admission without an HTTP request. */
export class CommandExecution {
  constructor(private readonly journal: CommandJournal) {}

  run(context: CommandContext, operationId: string, payload: unknown,
    action: JournalInput[3], work: JournalInput[4], journalScope = context.boundary) {
    return this.journal.execute(journalScope, operationId, payload, action, work, context.admit);
  }

  replayTurnRetry(context: CommandContext, journalScope: string, operationId: string, payload: unknown) {
    return this.journal.replayTurnRetry(journalScope, operationId, payload, context.admit);
  }
  confirmRename(context: CommandContext, operationId: string, payload: { kind: 'rename'; epoch: string; thread: string; name: string }) {
    return this.journal.confirmRename(context.boundary, operationId, payload, context.admit);
  }
}
