import type { FastifyInstance, FastifyRequest } from 'fastify';
import { MAX_ATTACHMENT_BYTES, UPLOAD_CHUNK_BYTES, type AttachmentStore } from './composer.js';
import { HttpError, type Adapter } from './domain.js';
import { body, operationId } from './route-schemas.js';
import type { CommandContext } from './command-execution.js';

export function registerAttachmentRoutes(app: FastifyInstance, adapter: Pick<Adapter, 'capabilities'>, attachments: AttachmentStore, context: (request: FastifyRequest) => CommandContext, commandSocketTimeout: (request: FastifyRequest) => Promise<void>) {
  app.post<{ Body: { operationId: string; name: string; mimeType: string; dataBase64: string } }>('/v1/attachments', {
    bodyLimit: 3 * 1024 * 1024,
    schema: { body: body({ operationId, name: { type: 'string', minLength: 1, maxLength: 160 }, mimeType: { type: 'string', pattern: '^[a-zA-Z0-9.+-]+/[a-zA-Z0-9.+-]+$', maxLength: 120 }, dataBase64: { type: 'string', minLength: 4, maxLength: Math.ceil(MAX_ATTACHMENT_BYTES / 3) * 4 } }) },
  }, async request => {
    if (!adapter.capabilities.attachments) throw new HttpError(501, 'not_supported', 'Attachments are not supported by this backend.');
    const { boundary, admit } = context(request);
    return attachments.upload(boundary, request.body, admit);
  });
  const transferParams = body({ operationId });
  const transferAvailable = () => { if (!adapter.capabilities.attachments) throw new HttpError(501, 'not_supported', 'Attachments are not supported by this backend.'); };
  app.post<{ Body: { operationId: string; name: string; mimeType: string; size: number | null } }>('/v1/attachment-transfers', {
    schema: { body: body({ operationId, name: { type: 'string', minLength: 1, maxLength: 160 }, mimeType: { type: 'string', pattern: '^[a-zA-Z0-9.+-]+/[a-zA-Z0-9.+-]+$', maxLength: 120 }, size: { type: ['integer', 'null'], minimum: 1, maximum: Number.MAX_SAFE_INTEGER } }) },
  }, async request => {
    transferAvailable();
    const { boundary, admit } = context(request);
    return attachments.begin(boundary, request.body, admit);
  });
  app.post<{ Params: { operationId: string }; Body: { offset: number; dataBase64: string } }>('/v1/attachment-transfers/:operationId/chunks', {
    bodyLimit: 1024 * 1024,
    schema: { params: transferParams, body: body({ offset: { type: 'integer', minimum: 0, maximum: Number.MAX_SAFE_INTEGER - UPLOAD_CHUNK_BYTES }, dataBase64: { type: 'string', minLength: 4, maxLength: Math.ceil(UPLOAD_CHUNK_BYTES / 3) * 4 } }) },
  }, async request => {
    transferAvailable();
    const { boundary, admit } = context(request);
    return attachments.append(boundary, request.params.operationId, request.body.offset, request.body.dataBase64, admit);
  });
  app.post<{ Params: { operationId: string }; Body: { size: number; sha256: string } }>('/v1/attachment-transfers/:operationId/complete', {
    preHandler: commandSocketTimeout,
    schema: { params: transferParams, body: body({ size: { type: 'integer', minimum: 1, maximum: Number.MAX_SAFE_INTEGER }, sha256: { type: 'string', pattern: '^[a-f0-9]{64}$' } }) },
  }, async request => {
    transferAvailable();
    const { boundary, admit } = context(request);
    return attachments.complete(boundary, request.params.operationId, request.body.size, request.body.sha256, admit);
  });
  app.post<{ Params: { operationId: string } }>('/v1/attachment-transfers/:operationId/cancel', {
    schema: { params: transferParams, body: body({}) },
  }, async request => {
    const { boundary, admit } = context(request);
    return attachments.cancel(boundary, request.params.operationId, admit);
  });
}
