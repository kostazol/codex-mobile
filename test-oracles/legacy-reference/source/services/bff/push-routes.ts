import type { FastifyInstance, FastifyRequest } from 'fastify';
import type { Auth } from './auth.js';
import type { PushBridge } from './push.js';
import { HttpError } from './domain.js';
import { body } from './route-schemas.js';

export function registerPushRoutes(app: FastifyInstance, auth: Auth, push: PushBridge | undefined, commandSocketTimeout: (request: FastifyRequest) => Promise<void>, assertSource: (request: FastifyRequest) => void, verifySource: (request: FastifyRequest) => Promise<void>) {
  const pushDevice = (request: FastifyRequest) => { assertSource(request); if (!push) throw new HttpError(501, 'push_unconfigured', 'The notification service is not configured.'); return auth.authorize(request.headers.authorization?.slice(7)); };
  const pushFields = (allowed: string[]) => async (request: FastifyRequest) => {
    if (request.body && typeof request.body === 'object' && Object.keys(request.body).some(key => !allowed.includes(key))) throw new HttpError(400, 'invalid_push_registration', 'Unexpected notification fields.');
  };
  const admit = (request: FastifyRequest, deviceId: string) => async () => {
    await verifySource(request);
    if (pushDevice(request) !== deviceId) throw new HttpError(401, 'device_revoked', 'Device revoked.');
  };
  app.get('/v1/push', async request => { const id = pushDevice(request); return push!.status(id); });
  app.post<{ Body: { token: string; key: string } }>('/v1/push/register', { preValidation: pushFields(['token', 'key']), preHandler: commandSocketTimeout, schema: { body: body({ token: { type: 'string', minLength: 32, maxLength: 2048 }, key: { type: 'string', pattern: '^[A-Za-z0-9_-]{43}$' } }) } }, async request => { const id = pushDevice(request); auth.rate(`push-register:${id}`, 3); return push!.register(id, request.body.token, request.body.key, admit(request, id)); });
  app.post<{ Body: { bindingId: string; challenge: string } }>('/v1/push/confirm', { preValidation: pushFields(['bindingId', 'challenge']), preHandler: commandSocketTimeout, schema: { body: body({ bindingId: { type: 'string', pattern: '^[a-f0-9]{64}$' }, challenge: { type: 'string', pattern: '^[A-Za-z0-9_-]{43}$' } }) } }, async request => { const id = pushDevice(request); return push!.confirm(id, request.body.bindingId, request.body.challenge, admit(request, id)); });
  app.post('/v1/push/disable', { preValidation: pushFields([]), preHandler: commandSocketTimeout, schema: { body: body({}) } }, async request => { const id = pushDevice(request); await push!.disable(id, admit(request, id)); return { disabled: true }; });
  app.post('/v1/push/test', { preValidation: pushFields([]), preHandler: commandSocketTimeout, schema: { body: body({}) } }, async request => { const id = pushDevice(request); auth.rate(`push-test:${id}`, 2); return push!.test(id, admit(request, id)); });
}
