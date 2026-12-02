import type { FastifyInstance, FastifyRequest } from 'fastify';
import type { RenameThreadRequest } from '../../contracts/types.js';
import { HttpError, type Adapter } from './domain.js';
import { body, operationId } from './route-schemas.js';
import type { CommandContext, CommandExecution } from './command-execution.js';

export function registerChatRoutes(app: FastifyInstance, adapter: Adapter, execution: CommandExecution,
  context: (request: FastifyRequest) => CommandContext, timeout: (request: FastifyRequest) => Promise<void>, invalidate: () => void) {
  app.post<{ Params: { id: string }; Body: RenameThreadRequest }>('/v1/threads/:id/name', {
    preHandler: timeout,
    preValidation: async request => {
      const value = request.body;
      if (!value || Object.keys(value).some(key => !['operationId', 'name'].includes(key)) ||
        typeof value.name !== 'string' || !value.name.trim() || value.name !== value.name.trim() ||
        /[\u0000-\u001f\u007f-\u009f\u2028\u2029]/u.test(value.name) || Buffer.byteLength(value.name) > 160)
        throw new HttpError(400, 'invalid_chat_name', 'Enter a shorter, non-empty, single-line chat name.');
    },
    schema: { params: body({ id: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' } }), body: body({ operationId, name: { type: 'string', minLength: 1, maxLength: 160 } }) },
  }, async request => {
    if (!adapter.capabilities.renameThreads || !adapter.renameThread) throw new HttpError(501, 'not_supported', 'Update the PC backend to rename chats.');
    const captured = context(request), id = request.params.id;
    const payload = { kind: 'rename' as const, epoch: captured.epoch, thread: id, ...request.body };
    let result = await execution.run(captured, request.body.operationId, payload, 'settings', async () => {
      await captured.admit();
      await adapter.renameThread!(id, request.body, captured.epoch, captured.admit);
      await captured.admit();
      invalidate();
      return 'settings';
    });
    if (result.status !== 'accepted' && adapter.threadName) {
      const name = await adapter.threadName(id);
      await captured.admit();
      if (name === request.body.name) {
        result = await execution.confirmRename(captured, request.body.operationId, payload);
        invalidate();
      }
    }
    return result;
  });
}
