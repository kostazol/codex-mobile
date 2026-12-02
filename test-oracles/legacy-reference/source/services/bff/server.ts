import Fastify, { type FastifyRequest } from 'fastify';
import { timingSafeEqual } from 'node:crypto';
import type { Adapter, NativeQueueItem, QueueClaimHooks } from './domain.js';
import { HttpError, RetryBeforeDispatch, bytes, revision } from './domain.js';
import { Auth } from './auth.js';
import { TailCache } from './cache.js';
import { LazyHistory } from './lazy-history.js';
import { BranchJournal } from './branch.js';
import { LIMITS, type HistoryPage, type Identity, type ThreadPage } from '../../contracts/types.js';
import type { AnswerRequest, ComposerSpeedChange, DictationRequest, MessageRequest, QueueMutation, ThreadFilter, ResolvedAttachment, GoalMutation, CreateThreadRequest, BranchRequest } from '../../contracts/types.js';
import { AttachmentStore, CommandJournal, FILE_UPLOAD, type AttachmentPinOrigin } from './composer.js';
import { MobileQueue } from './queue.js';
import { SharedQueue, type SharedQueueHost } from './shared-queue.js';
import { QueueClaims } from './queue-claims.js';
import { AttachmentStorageError } from './attachment-storage.js';
import { StorageCapacity } from './storage-capacity.js';
import { StorageDiagnostics } from './storage-diagnostics.js';
import { audioBase64Limit, DictationCache } from './dictation.js';
import { MAX_HISTORICAL_MEDIA_BYTES, readHistoricalMedia } from './historical-media.js';
import path from 'node:path';
import { PushBridge } from './push.js';
import { PushObserver } from './push-observer.js';
import { registerAttachmentRoutes } from './attachment-routes.js';
import { registerChatRoutes } from './chat-routes.js';
import { registerPushRoutes } from './push-routes.js';
import { body, operationId, secret } from './route-schemas.js';
import { CommandExecution, type CommandContext } from './command-execution.js';

export async function createBff(options: { adapter: Adapter; stateDir: string; adminToken: string; now?: () => number; maintenance?: boolean; pushRelay?: string; pushFetch?: typeof fetch; storageCapacity?: StorageCapacity; uploadReserveBytes?: number; onShutdown?: () => void }) {
  const now = options.now || Date.now, adapter = options.adapter;
  const backgroundFailures = { seed: 0, identity: 0, queue: 0, cache: 0, storage: 0, push: 0 };
  const recordFailure = (task: keyof typeof backgroundFailures) => {
    backgroundFailures[task] = Math.min(Number.MAX_SAFE_INTEGER, backgroundFailures[task] + 1);
  };
  const auth = new Auth(options.stateDir, now);
  let initialSource: string | undefined;
  try { initialSource = await adapter.identity(); }
  catch (error) {
    // Source absence is a recoverable readiness condition, not loss of pairing.
    // Invalid executables/versions, storage and programming errors still fail.
    if (!(error instanceof HttpError) || error.status !== 503 || error.code === 'codex_version_unsupported') throw error;
    recordFailure('identity');
  }
  await auth.initialize(initialSource);
  const push = options.pushRelay ? new PushBridge(options.stateDir, options.pushRelay, auth.identity.serverId, id => auth.devices().some(device => device.id === id), options.pushFetch, now, () => recordFailure('push')) : undefined;
  await push?.initialize();
  let sourceEpoch = auth.sourceEpoch;
  const requestSources = new WeakMap<object, string>();
  const sourceChanged = () => new HttpError(409, 'source_changed', 'Codex changed while this request was running. Refresh and try again.', true);
  const requestEpoch = (request: FastifyRequest) => {
    const epoch = requestSources.get(request);
    if (epoch !== sourceEpoch) throw sourceChanged();
    return epoch;
  };
  const cache = new TailCache(adapter, now);
  const lazyHistory = new LazyHistory(adapter, () => sourceEpoch, { now });
  const commands = new CommandJournal(options.stateDir);
  const commandExecution = new CommandExecution(commands);
  const branches = new BranchJournal(options.stateDir);
  const capacity = options.storageCapacity ?? new StorageCapacity(options.stateDir, { reserveBytes: options.uploadReserveBytes });
  const storageDiagnostics = new StorageDiagnostics(options.stateDir);
  const storage = async () => ({ ...await storageDiagnostics.read(), disk: await capacity.snapshot() });
  const attachments = new AttachmentStore(options.stateDir, now, undefined, capacity);
  adapter.configureUploads?.(path.resolve(options.stateDir, 'uploads'));
  const dictation = new DictationCache(now);
  const app = Fastify({ logger: false, bodyLimit: 8192, requestTimeout: 15000, connectionTimeout: 15000, trustProxy: false, routerOptions: { maxParamLength: 512 } });
  const metrics = { requests: 0, responseBytes: 0, notModified: 0 };
  const listCache = new Map<string, { at: number; value: ThreadPage }>();
  const inFlight = new Map<string, Promise<any>>();
  const commandRequests = new WeakSet<object>();
  const commandSocketTimeout = async (request: FastifyRequest) => {
    // Route preHandler runs after authorization, body parsing and validation.
    // Owner settings plus dispatch may require multiple acknowledged requests.
    request.raw.socket?.setTimeout?.(55000); commandRequests.add(request.raw);
  };
  let mediaReads = 0;
  const shared = Boolean(adapter.capabilities.sharedQueue && adapter.readSharedQueue && adapter.enqueueShared && adapter.mutateShared);
  const capabilities = { ...adapter.capabilities, sharedQueue: shared, dictation: Boolean(adapter.capabilities.dictation && adapter.transcribe), ...(shared || adapter.queueReady && adapter.sendQueued ? { messageQueue: true, queueEditing: true } : {}) };
  capabilities.push = Boolean(push);
  const identity = (): Identity => ({ ...auth.identity, capabilities });
  async function coalesce<T>(key: string, work: () => Promise<T>): Promise<T> {
    const old = inFlight.get(key); if (old) return old;
    const result = work().finally(() => { if (inFlight.get(key) === result) inFlight.delete(key); }); inFlight.set(key, result); return result;
  }
  async function ensureAccount() {
    await coalesce('identity', async () => {
      const epoch = await adapter.identity();
      if (epoch !== sourceEpoch) {
        await queue.pauseAll();
        await push?.clearSource();
        await auth.setSourceEpoch(epoch);
        sourceEpoch = epoch; cache.clear(); lazyHistory.clear(); listCache.clear(); dictation.clear();
      }
    });
  }
  adapter.setAttachmentObserver?.(async (epoch, paths) => { await ensureAccount(); if (epoch === sourceEpoch) await attachments.retainObserved(auth.identity.accountEpoch, paths); });
  async function beforeAttachmentDispatch<T>(work: () => Promise<T>): Promise<T> {
    try { return await work(); }
    catch (error) {
      if (error instanceof HttpError) throw error;
      throw new HttpError(503, 'attachment_admission_failed', 'The PC could not verify or reserve the attachments before dispatch. No new message was sent. Check disk storage and retry explicitly.', true);
    }
  }
  async function afterAttachmentDispatch<T>(work: () => Promise<T>): Promise<T> {
    try { return await work(); }
    catch {
      // The owner has already run. A storage error cannot authorize a fresh send.
      throw new HttpError(504, 'command_outcome_unknown', 'Codex may have accepted the message, but the PC could not finish saving attachment retention. Refresh and review the same operation; do not resend it.', true);
    }
  }
  async function withAttachmentRetention<T>(boundary: string, id: string, message: MessageRequest, work: () => Promise<T>, origin?: AttachmentPinOrigin): Promise<T> {
    const reservation = await beforeAttachmentDispatch(() => attachments.pin(boundary, message.attachmentIds, id, message.operationId, origin));
    let result: T;
    try { result = await work(); }
    catch (error) {
      if (error instanceof HttpError && error.code !== 'command_outcome_unknown') {
        // A failed cleanup may conservatively keep its pin, but cannot erase a
        // definite source refusal. Durable proof can release that pin later.
        await attachments.unpin(boundary, id, message.operationId, reservation).catch(() => {});
      } else await afterAttachmentDispatch(async () => {
        await attachments.retain(boundary, message.attachmentIds);
        await attachments.unpin(boundary, id, message.operationId, reservation);
      });
      throw error;
    }
    await afterAttachmentDispatch(async () => {
      await attachments.retain(boundary, message.attachmentIds);
      await attachments.unpin(boundary, id, message.operationId, reservation);
    });
    return result;
  }
  const queue = new MobileQueue(options.stateDir, {
    authorized: async boundary => {
      await ensureAccount();
      return auth.devices().some(d => boundary === `${auth.identity.accountEpoch}:${d.id}`);
    },
    idle: async id => adapter.queueReady ? adapter.queueReady(id) : false,
    send: async (boundary, id, message) => {
      const epoch = sourceEpoch;
      const files = await beforeAttachmentDispatch(() => attachments.resolve(boundary, message.attachmentIds));
      await ensureAccount();
      if (epoch !== sourceEpoch) throw sourceChanged();
      if (!auth.devices().some(d => boundary === `${auth.identity.accountEpoch}:${d.id}`)) throw new HttpError(401, 'unauthorized', 'The queued device is no longer authorized.');
      // Authorization may have observed a new source after the worker selected
      // this row. Respect the persisted pause even for that already claimed row.
      if ((await queue.page(boundary, id)).paused) throw new HttpError(409, 'queue_waiting', 'The queue is paused. Resume it explicitly.');
      if (!adapter.sendQueued) throw new HttpError(501, 'not_supported', 'Queued dispatch is not available.');
      await withAttachmentRetention(boundary, id, message, () => adapter.sendQueued!(id, message, files, epoch));
      cache.invalidate(id); listCache.clear();
    },
  }, now);
  if (initialSource) {
    try { await ensureAccount(); } // Startup migration never revokes host credentials.
    catch (error) {
      if (!(error instanceof HttpError) || error.status !== 503 || error.code === 'codex_version_unsupported') throw error;
      initialSource = undefined; recordFailure('identity');
    }
  }
  const sharedQueue = new SharedQueue(queue, commands, new QueueClaims(options.stateDir));
  const enqueueShared = async (boundary: string, id: string, message: MessageRequest, files: ResolvedAttachment[], epoch: string, admit: () => Promise<void>, origin?: AttachmentPinOrigin) => {
    if (message.permission !== undefined && !adapter.capabilities.sessionConnect) throw new HttpError(409, 'permission_unavailable', 'Permission choices are not supported by this queue adapter. No message was queued.');
    const reservation = await beforeAttachmentDispatch(() => attachments.pin(boundary, message.attachmentIds, id, message.operationId, origin));
    let action: void | 'send' | 'steer' | 'queue';
    try { await admit(); action = await adapter.enqueueShared!(id, message, files, epoch); }
    catch (error) { if (error instanceof HttpError && error.code !== 'command_outcome_unknown') await attachments.unpin(boundary, id, message.operationId, reservation).catch(() => {}); throw error; }
    await afterAttachmentDispatch(async () => {
      await attachments.confirmPin(boundary, id, message.operationId, reservation);
      if (action === 'send' || action === 'steer') { await attachments.retain(boundary, message.attachmentIds); await attachments.unpin(boundary, id, message.operationId, reservation); }
    });
    return action ?? 'queue';
  };
  app.addHook('onRequest', async (request, reply) => {
    reply.header('cache-control', 'no-store').header('x-content-type-options', 'nosniff'); metrics.requests++;
    const pathname = request.url.split('?')[0];
    if (pathname?.startsWith('/internal/')) {
      const supplied = request.headers['x-pc-admin'];
      const expected = Buffer.from(options.adminToken), actual = Buffer.from(typeof supplied === 'string' ? supplied : '');
      if (!['127.0.0.1', '::1', '::ffff:127.0.0.1'].includes(request.ip) || actual.length !== expected.length || !timingSafeEqual(actual, expected)) throw new HttpError(401, 'unauthorized', 'PC authorization required.');
      if (!['/internal/storage', '/internal/readiness', '/internal/shutdown'].includes(pathname)) {
        await ensureAccount();
        requestSources.set(request, sourceEpoch);
      }
      return;
    }
    if (pathname === '/healthz') return;
    // Validated login bodies get credential-scoped admission in their handlers.
    // Do not let anonymous attempts exhaust a shared proxy's phone refreshes.
    if (pathname === '/v1/auth/pair' || pathname === '/v1/auth/refresh') return;
    const header = request.headers.authorization;
    const device = auth.authorize(header?.startsWith('Bearer ') ? header.slice(7) : undefined);
    // Chunks share a separate request bucket; large transfers must not starve
    // ordinary polling or require a new pairing. Every chunk still authenticates.
    auth.rate(pathname?.startsWith('/v1/attachment-transfers') ? `upload:${device}` : `device:${device}`, pathname?.startsWith('/v1/attachment-transfers') ? 1200 : 180);
    await ensureAccount();
    auth.authorize(header?.slice(7));
    requestSources.set(request, sourceEpoch);
    if (request.headers['x-mobile-api'] && request.headers['x-mobile-api'] !== '1') throw new HttpError(426, 'api_upgrade_required', 'This APK needs a compatible BFF API version.');
  });
  app.addHook('preHandler', async request => {
    if (!requestSources.has(request) || request.method === 'GET' || request.method === 'HEAD') return;
    // Reject requests that crossed a source change during body parsing before
    // they can reserve a command or write to an account-scoped store.
    await ensureAccount();
    requestEpoch(request);
    if (request.headers.authorization?.startsWith('Bearer ') && request.url.startsWith('/v1/'))
      auth.authorize(request.headers.authorization.slice(7));
  });
  app.addHook('preSerialization', async (request, reply, payload) => {
    if (reply.statusCode >= 200 && reply.statusCode < 300 && request.url.startsWith('/v1/') && request.headers.authorization?.startsWith('Bearer ')) {
      await ensureAccount(); auth.authorize(request.headers.authorization.slice(7));
      if (requestSources.get(request) !== sourceEpoch) throw sourceChanged();
    }
    return payload;
  });
  app.addHook('onSend', async (_request, reply, payload) => {
    if (reply.statusCode === 304) metrics.notModified++;
    if (typeof payload === 'string' || Buffer.isBuffer(payload)) metrics.responseBytes += Buffer.byteLength(payload);
    return payload;
  });
  app.addHook('onResponse', async request => {
    if (commandRequests.delete(request.raw)) request.raw.socket?.setTimeout?.(15000);
  });
  app.setErrorHandler((error, _request, reply) => {
    if (error instanceof HttpError) return reply.status(error.status).send({ error: error.code, message: error.message, retryable: error.retryable });
    if (error instanceof AttachmentStorageError) {
      const full = ['ENOSPC', 'EDQUOT'].includes((error.cause as NodeJS.ErrnoException)?.code || '');
      return reply.status(full ? 507 : 503).send({ error: full ? 'upload_disk_full' : 'attachment_storage_unavailable', message: error.message, retryable: true });
    }
    if ((error as NodeJS.ErrnoException)?.code === 'ENOSPC' || (error as NodeJS.ErrnoException)?.code === 'EDQUOT') return reply.status(507).send({ error: 'upload_disk_full', message: 'The PC disk has no space for this file. Free disk space and retry the upload. Existing attachments were kept.', retryable: true });
    const detail = typeof error === 'object' && error !== null ? error as { validation?: unknown; statusCode?: number } : {};
    if (detail.validation || detail.statusCode === 400) return reply.status(400).send({ error: 'invalid_request', message: 'Check the request fields.', retryable: false });
    if (detail.statusCode === 413) return reply.status(413).send({ error: 'body_too_large', message: 'Request exceeds the size limit.', retryable: false });
    return reply.status(500).send({ error: 'internal_error', message: 'The operation failed on the PC.', retryable: false });
  });
  app.get('/healthz', async () => ({ ok: true, apiVersion: 1 }));
  if (options.onShutdown) app.post('/internal/shutdown', { schema: { body: body({}) } }, async (_request, reply) => {
    reply.raw.once('finish', () => { if (!closing) options.onShutdown!(); });
    return reply.code(202).send({ stopping: true });
  });
  app.post('/internal/pair', async () => auth.enrollment());
  app.get('/internal/devices', async () => ({ devices: auth.devices() }));
  app.get('/internal/storage', async () => ({ apiVersion: 1, storage: await storage() }));
  app.get('/internal/readiness', async (_request, reply) => {
    const [observedSource, indexes] = await coalesce('readiness', () => Promise.all([
      adapter.identity().catch(() => null),
      storageDiagnostics.read().catch(() => null),
    ]));
    const source = observedSource === null ? 'unavailable' : observedSource === sourceEpoch ? 'ready' : 'changed';
    const storageReady = Boolean(indexes?.journals.operations.available && indexes.journals.branches.available &&
      indexes.uploads.available && indexes.queueClaims.available);
    const ready = source === 'ready' && storageReady && !closing;
    return reply.code(ready ? 200 : 503).send({
      apiVersion: 1, ready, source, storage: storageReady ? 'ready' : 'unavailable',
      storageScope: 'metadata-indexes', backgroundFailures: { ...backgroundFailures },
      ...(adapter.sourceHealth ? { connection: adapter.sourceHealth() } : {}),
    });
  });
  app.post('/internal/storage/maintain', { schema: { body: body({}) } }, async () => maintainStorage());
  app.post<{ Body: { deviceId: string } }>('/internal/revoke', { schema: { body: body({ deviceId: { type: 'string', format: 'uuid' } }) } }, async request => { dictation.clear(`${auth.identity.accountEpoch}:${request.body.deviceId}`); await auth.revoke(request.body.deviceId); return { revoked: true }; });
  app.post<{ Body: { secret: string; deviceName: string; operationId: string } }>('/v1/auth/pair', { schema: { body: body({ secret, deviceName: { type: 'string', minLength: 1, maxLength: 80 }, operationId }) } }, async request => {
    auth.admitLogin(request.ip, { kind: 'pair', ...request.body });
    await ensureAccount(); requestSources.set(request, sourceEpoch);
    return auth.pair(request.body.secret, request.body.deviceName, request.body.operationId, identity());
  });
  app.post<{ Body: { refreshToken: string; operationId: string } }>('/v1/auth/refresh', { schema: { body: body({ refreshToken: secret, operationId }) } }, async request => {
    auth.admitLogin(request.ip, { kind: 'refresh', ...request.body });
    await ensureAccount(); requestSources.set(request, sourceEpoch);
    return auth.refresh(request.body.refreshToken, request.body.operationId, identity());
  });
  app.post('/v1/auth/logout', async (request, reply) => { const device = auth.authorize(request.headers.authorization?.slice(7)); dictation.clear(`${auth.identity.accountEpoch}:${device}`); await auth.revoke(device); return reply.status(204).send(); });
  app.get('/v1/session', async () => identity());
  const threadParams = body({ id: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' } });
  const scope = (header?: string) => `${auth.identity.accountEpoch}:${auth.authorize(header?.startsWith('Bearer ') ? header.slice(7) : undefined)}`;
  const requestScope = (request: FastifyRequest) => { requestEpoch(request); return scope(request.headers.authorization); };
  const captureCommandContext = (request: FastifyRequest): CommandContext => {
    const epoch = requestEpoch(request);
    const header = request.headers.authorization;
    const boundary = scope(header);
    const assertCurrent = () => { if (epoch !== sourceEpoch || scope(header) !== boundary) throw sourceChanged(); };
    const admit = async () => {
      // Observe the source without taking any stores' gates. Account
      // synchronization can itself wait for the fallback queue writer.
      if (await adapter.identity() !== epoch) throw sourceChanged();
      assertCurrent();
    };
    return { epoch, boundary, admit };
  };
  const sharedHost = (request: FastifyRequest, pcDeviceId?: string): SharedQueueHost => {
    const epoch = requestEpoch(request), header = request.headers.authorization;
    const boundary = pcDeviceId ? `${auth.identity.accountEpoch}:${pcDeviceId}` : scope(header);
    const assertCurrent = () => { if (epoch !== sourceEpoch || (pcDeviceId ? !auth.devices().some(d => `${auth.identity.accountEpoch}:${d.id}` === boundary) : scope(header) !== boundary)) throw sourceChanged(); };
    const admit = async () => {
      if (await adapter.identity() !== epoch) throw sourceChanged();
      assertCurrent();
    };
    const authorize = async () => { await ensureAccount(); assertCurrent(); };
    const guarded = (hooks: QueueClaimHooks) => ({ reserve: async (item: NativeQueueItem) => { await authorize(); await hooks.reserve(item); }, claimed: async (item?: NativeQueueItem) => { await hooks.claimed(item); await authorize(); }, replacing: async (item: NativeQueueItem) => { await authorize(); await hooks.replacing?.(item); } });
    return { authorize, assertCurrent: admit, sourceEpoch: epoch, allowLegacyRecovery: Boolean(pcDeviceId), read: id => adapter.readSharedQueue!(id), ...(adapter.reconcileShared ? { reconcile: async (id: string, items: NativeQueueItem[]) => { await authorize(); const evidence = await adapter.reconcileShared!(id, items, epoch); await authorize(); return evidence; } } : {}), mutate: async (id, input, hooks) => { await authorize(); await adapter.mutateShared!(id, input, epoch, hooks && guarded(hooks)); }, ...(adapter.sendSharedNow ? { claim: async (id: string, itemId: string, hooks: QueueClaimHooks) => {
      await authorize(); await adapter.sendSharedNow!(id, itemId, epoch, guarded(hooks));
    } } : {}), ...(adapter.recoverShared ? { recoverClaim: async (id: string, item: NativeQueueItem, immediate: boolean) => {
      await authorize(); const reservation = await beforeAttachmentDispatch(() => attachments.rearmPins(boundary, id, item.clientUserMessageId));
      await admit();
      await adapter.recoverShared!(id, item, immediate, epoch);
      await afterAttachmentDispatch(() => attachments.confirmPin(boundary, id, item.clientUserMessageId, reservation));
    } } : {}), recover: async (id, item, immediate) => {
      const files = await beforeAttachmentDispatch(() => attachments.resolve(boundary, item.message.attachmentIds)); await authorize();
      if (immediate) await adapter.send!(id, item.message, files, epoch);
      else await enqueueShared(boundary, id, item.message, files, epoch, admit);
    } };
  };
  // Explicit, authenticated PC maintenance of one paired device's saved claim.
  // This route never mints a phone token or blindly repeats an unknown command.
  const recoveryIdentity = { deviceId: { type: 'string', format: 'uuid' }, threadId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' } };
  app.post<{ Body: { deviceId: string; threadId: string } }>('/internal/queue/reconcile', { schema: { body: body(recoveryIdentity) } }, async request => {
    const { deviceId, threadId } = request.body, host = sharedHost(request, deviceId); await host.authorize();
    return sharedQueue.page(`${auth.identity.accountEpoch}:${deviceId}`, threadId, host);
  });
  app.post<{ Body: { deviceId: string; threadId: string; operationId: string; expectedRevision: string; itemId: string } }>('/internal/queue/restore', { preHandler: commandSocketTimeout, schema: { body: body({ ...recoveryIdentity, operationId, expectedRevision: { type: 'string', minLength: 1, maxLength: 128 }, itemId: { type: 'string', pattern: '^claimed-[a-zA-Z0-9_-]{1,120}$' } }) } }, async request => {
    const { deviceId, threadId, ...input } = request.body, host = sharedHost(request, deviceId); await host.authorize();
    return sharedQueue.mutate(`${auth.identity.accountEpoch}:${deviceId}`, threadId, { ...input, action: 'migrate' }, host);
  });
  app.post<{ Body: DictationRequest }>('/v1/dictation', {
    bodyLimit: 3 * 1024 * 1024,
    schema: { body: body({ operationId, audioBase64: { type: 'string', maxLength: audioBase64Limit }, language: { type: 'string', maxLength: 35 } }, ['language']) },
  }, async (request, reply) => {
    if (!capabilities.dictation || !adapter.transcribe) throw new HttpError(501, 'not_supported', 'Update the PC backend to use recorded dictation.');
    const boundary = requestScope(request), epoch = requestEpoch(request);
    const cancelled = new AbortController();
    const aborted = () => cancelled.abort();
    const closed = () => { if (!reply.raw.writableEnded) cancelled.abort(); };
    request.raw.once('aborted', aborted); reply.raw.once('close', closed);
    request.raw.socket?.setTimeout?.(55000);
    try {
      return await dictation.execute(boundary, request.body, cancelled.signal, async (audio, signal) => {
        await ensureAccount();
        if (boundary !== requestScope(request) || epoch !== sourceEpoch) throw sourceChanged();
        signal.throwIfAborted();
        const text = await adapter.transcribe!(audio, request.body.language, signal, epoch);
        await ensureAccount();
        if (boundary !== requestScope(request) || epoch !== sourceEpoch) throw sourceChanged();
        return text;
      });
    } finally { request.raw.off('aborted', aborted); reply.raw.off('close', closed); request.raw.socket?.setTimeout?.(15000); }
  });
  registerThreadActionRoutes();
  registerChatRoutes(app, adapter, commandExecution, captureCommandContext, commandSocketTimeout, () => listCache.clear());
  registerAttachmentRoutes(app, adapter, attachments, captureCommandContext, commandSocketTimeout);
  const cursorSchema = { type: 'object', additionalProperties: false, properties: { cursor: { type: 'string', minLength: 1, maxLength: 4096 } } };
  const conditional = async (request: { headers: Record<string, unknown> }, reply: any, value: { revision: string }) => {
    const etag = `"${value.revision}"`; reply.header('etag', etag);
    if (request.headers['if-none-match'] === etag) {
      // Empty 304 replies bypass preSerialization. Revalidate before telling a
      // device that its private saved content still belongs to this account.
      await ensureAccount();
      const header = request.headers.authorization;
      auth.authorize(typeof header === 'string' && header.startsWith('Bearer ') ? header.slice(7) : undefined);
      if (requestSources.get(request) !== sourceEpoch) throw sourceChanged();
      return reply.status(304).send();
    }
    return value;
  };
  registerObservationRoutes();
  app.post<{ Body: CreateThreadRequest }>('/v1/threads', {
    preValidation: async request => {
      if (request.body && typeof request.body === 'object' && Object.keys(request.body).some(key => !['operationId', 'projectId', 'fromThreadId'].includes(key))) throw new HttpError(400, 'invalid_creation', 'Unexpected chat creation fields.');
    },
    preHandler: commandSocketTimeout,
    schema: { body: body({ operationId, projectId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, fromThreadId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' } }, ['fromThreadId']) },
  }, async (request, reply) => {
    if (!capabilities.createThreads || !adapter.createThread) throw new HttpError(501, 'not_supported', 'Update the PC backend to create project chats.');
    const context = captureCommandContext(request), { boundary, epoch } = context;
    const authorize = async () => { await ensureAccount(); if (boundary !== requestScope(request) || epoch !== sourceEpoch) throw sourceChanged(); };
    const result = await commandExecution.run(context, request.body.operationId, { kind: 'create', epoch, ...request.body }, 'create', async () => {
      await authorize();
      const thread = await adapter.createThread!(request.body, epoch, authorize);
      if (thread.projectId !== request.body.projectId || !/^[a-zA-Z0-9_-]{1,128}$/.test(thread.id) || bytes(thread) > 8192) throw new HttpError(504, 'command_outcome_unknown', 'The server did not confirm the created project chat.');
      listCache.clear();
      return { action: 'create', thread };
    });
    return reply.code(201).send(result);
  });
  app.post<{ Params: { id: string }; Body: BranchRequest }>('/v1/threads/:id/branch', {
    preValidation: async request => { if (request.body && Object.keys(request.body).some(key => !['operationId', 'turnId', 'messageId'].includes(key))) throw new HttpError(400, 'invalid_branch', 'Unexpected branch fields.'); },
    preHandler: commandSocketTimeout,
    schema: { params: threadParams, body: body({ operationId, turnId: { type: 'string', minLength: 1, maxLength: 128, pattern: '^[a-zA-Z0-9_-]+$' }, messageId: { type: 'string', minLength: 1, maxLength: 512 } }) },
  }, async (request, reply) => {
    if (!capabilities.messageBranching || !adapter.branchThread) throw new HttpError(501, 'not_supported', 'Update the PC backend to branch from messages.');
    const { boundary, epoch, admit } = captureCommandContext(request);
    const authorize = async () => { await ensureAccount(); if (boundary !== requestScope(request) || epoch !== sourceEpoch) throw sourceChanged(); };
    const result = await branches.execute(boundary, epoch, request.params.id, request.body, async (hooks, known) => {
      await authorize();
      const thread = await adapter.branchThread!(request.params.id, request.body, epoch, {
        dispatch: async () => { await authorize(); await hooks.dispatch(); },
        created: hooks.created,
      }, known);
      await authorize(); listCache.clear(); return thread;
    }, admit);
    return reply.code(201).send(result);
  });
  app.get('/v1/diagnostics', async () => ({ apiVersion: 1, mobile: metrics, source: adapter.metrics, groupedHistory: lazyHistory.metrics, cache: { entries: cache.size, bytes: cache.totalBytes }, capabilities, storage: await storage() }));
  registerPushRoutes(app, auth, push, commandSocketTimeout, requestEpoch, async request => {
    const epoch = requestEpoch(request);
    // Full identity synchronization clears the push outbox through the same gate.
    if (await adapter.identity() !== epoch) throw sourceChanged();
  });
  app.get('/v1/events', async () => { throw new HttpError(501, 'not_supported', 'This version uses bounded foreground polling.'); });
  app.setNotFoundHandler((_request, reply) => reply.status(404).send({ error: 'not_found', message: 'This mobile API route does not exist.', retryable: false }));
  function registerThreadActionRoutes() {
    app.post<{ Params: { id: string } }>('/v1/threads/:id/connect', { preHandler: commandSocketTimeout, schema: { params: threadParams, body: body({}) } }, async request => {
      if (!adapter.connectSession || !adapter.capabilities.sessionConnect) throw new HttpError(501, 'not_supported', 'Session connection is unavailable.');
      const boundary = requestScope(request), epoch = requestEpoch(request);
      await coalesce(`connect:${epoch}:${request.params.id}`, () => adapter.connectSession!(request.params.id, epoch));
      await ensureAccount();
      if (epoch !== sourceEpoch || boundary !== requestScope(request)) throw sourceChanged();
      return { connected: true };
    });
    app.get<{ Params: { id: string } }>('/v1/threads/:id/status', { schema: { params: threadParams, querystring: body({}) } }, async request => {
      if (!adapter.sessionStatus) throw new HttpError(501, 'not_supported', 'Update the PC backend to view context and usage limits.');
      const value = await adapter.sessionStatus(request.params.id);
      if (value.threadId !== request.params.id || bytes(value) > 16384) throw new HttpError(502, 'source_budget_exceeded', 'The session status exceeded its bounded response contract.');
      return value;
    });
    app.get<{ Params: { id: string } }>('/v1/threads/:id/composer', { schema: { params: threadParams } }, async request => {
      if (!adapter.composer) throw new HttpError(501, 'not_supported', 'Update the PC backend to use the composer.');
      const result = await adapter.composer(request.params.id);
      if (bytes(result) > 131072) throw new HttpError(502, 'source_budget_exceeded', 'Composer options exceeded their response budget.');
      return { ...result, ...(adapter.capabilities.attachments ? { fileUpload: FILE_UPLOAD } : {}) };
    });
    const nullableId = { type: ['string', 'null'], maxLength: 200 };
    app.post<{ Params: { id: string }; Body: ComposerSpeedChange }>('/v1/threads/:id/composer/speed', {
      preHandler: commandSocketTimeout,
      preValidation: async request => {
        const value = request.body;
        // Reject extra setting fields before Fastify's default AJV removes them.
        if (value && typeof value === 'object' && (Object.keys(value).some(key => !['operationId', 'model', 'effort', 'tier', 'expected'].includes(key)) || value.expected && typeof value.expected === 'object' && Object.keys(value.expected).some(key => !['model', 'effort', 'tier'].includes(key)))) throw new HttpError(400, 'invalid_speed_change', 'Only speed, model and reasoning settings can be changed here.');
      },
      bodyLimit: 4096,
      schema: { params: threadParams, body: body({ operationId, model: { type: 'string', minLength: 1, maxLength: 200 }, effort: nullableId, tier: nullableId,
        expected: body({ model: { type: 'string', minLength: 1, maxLength: 200 }, effort: nullableId, tier: nullableId }) }) },
    }, async request => {
      if (!adapter.changeSpeed) throw new HttpError(501, 'not_supported', 'Update the PC backend to change speed.');
      const context = captureCommandContext(request);
      return commandExecution.run(context, request.body.operationId, { thread: request.params.id, kind: 'speed', ...request.body }, 'settings', async () => {
        await context.admit();
        await adapter.changeSpeed!(request.params.id, request.body, context.epoch);
        return 'settings';
      });
    });
    app.get<{ Params: { id: string } }>('/v1/threads/:id/goal', { schema: { params: threadParams } }, async request => {
      if (!adapter.goal) throw new HttpError(501, 'not_supported', 'Update the backend to manage goals.');
      const boundary = requestScope(request);
      const value = await adapter.goal(request.params.id);
      await ensureAccount();
      if (boundary !== requestScope(request)) throw sourceChanged();
      if (bytes(value) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'Goal exceeds the response budget.');
      return value;
    });
    app.post<{ Params: { id: string }; Body: GoalMutation }>('/v1/threads/:id/goal', {
      preHandler: commandSocketTimeout, bodyLimit: 65536,
      preValidation: async request => {
        const value = request.body;
        if (value && typeof value === 'object' && (Object.keys(value).some(key => !['operationId', 'expectedRevision', 'action', 'objective'].includes(key)) || !['edit', 'create'].includes(value.action) && Object.hasOwn(value, 'objective'))) throw new HttpError(400, 'invalid_goal', 'Unexpected goal fields.');
        if (['edit', 'create'].includes(value?.action) && (typeof value.objective !== 'string' || !value.objective.trim() || Buffer.byteLength(value.objective) > 16000)) throw new HttpError(400, 'invalid_goal', 'Enter a goal of at most 16000 UTF-8 bytes.');
      },
      schema: { params: threadParams, body: body({ operationId, expectedRevision: { type: 'string', minLength: 1, maxLength: 128 }, action: { enum: ['create', 'edit', 'pause', 'resume', 'remove'] }, objective: { type: 'string', minLength: 1, maxLength: 16000 } }, ['objective']) },
    }, async request => {
      if (!adapter.mutateGoal) throw new HttpError(501, 'not_supported', 'Goal controls are unavailable.');
      const context = captureCommandContext(request);
      return commandExecution.run(context, request.body.operationId, { thread: request.params.id, kind: 'goal', ...request.body }, 'settings', async () => {
        await context.admit();
        await adapter.mutateGoal!(request.params.id, request.body, context.epoch);
        return 'settings';
      });
    });
    app.get<{ Params: { id: string } }>('/v1/threads/:id/queue', { schema: { params: threadParams } }, async (request, reply) => {
      if (!capabilities.messageQueue) throw new HttpError(501, 'not_supported', 'Update the PC backend to use the mobile queue.');
      const boundary = requestScope(request);
      return conditional(request, reply, shared ? await sharedQueue.page(boundary, request.params.id, sharedHost(request)) : await queue.page(boundary, request.params.id));
    });
    app.post<{ Params: { id: string }; Body: QueueMutation }>('/v1/threads/:id/queue', {
      preHandler: commandSocketTimeout,
      bodyLimit: 131072,
      schema: { params: threadParams, body: body({ operationId, expectedRevision: { type: 'string', minLength: 1, maxLength: 128 }, action: { enum: ['remove', 'move', 'edit', 'pause', 'resume', 'send_now', 'migrate', 'remove_saved', 'send_saved_now'] }, itemId: { type: ['string', 'null'], minLength: 1, maxLength: 128 }, text: { type: 'string', maxLength: 16000 }, index: { type: 'integer', minimum: 0, maximum: 19 } }, ['text', 'index', 'itemId']) },
    }, async request => {
      if (!capabilities.messageQueue) throw new HttpError(501, 'not_supported', 'Update the PC backend to use the mobile queue.');
      if (request.body.action !== 'pause' && request.body.action !== 'resume' && typeof request.body.itemId !== 'string') throw new HttpError(400, 'invalid_request', 'This queue action requires a message identity.');
      if (shared) return sharedQueue.mutate(requestScope(request), request.params.id, request.body, sharedHost(request));
      if (request.body.action === 'send_now') {
        const itemId = request.body.itemId;
        if (!adapter.send || !adapter.capabilities.commands) throw new HttpError(501, 'not_supported', 'Sending is unavailable.');
        const context = captureCommandContext(request), { boundary, epoch, admit } = context, id = request.params.id;
        const result = await commandExecution.run(context, request.body.operationId, { kind: 'mobile-queue-send-now', threadId: id, ...request.body }, 'queue', async () => {
          await queue.recover(boundary, id, itemId, async item => {
            const files = await beforeAttachmentDispatch(() => attachments.resolve(boundary, item.message.attachmentIds));
            await ensureAccount();
            if (requestScope(request) !== boundary || sourceEpoch !== epoch) throw sourceChanged();
            if (!adapter.send) throw new HttpError(501, 'not_supported', 'Sending is unavailable.');
            await withAttachmentRetention(boundary, id, item.message, async () => { await admit(); await adapter.send!(id, item.message, files, epoch); });
          }, request.body.expectedRevision, admit);
          return 'queue';
        });
        if (result.status !== 'accepted') throw new HttpError(504, 'command_outcome_unknown', 'Queued delivery could not be confirmed. Check this chat in Desktop before sending again.');
        cache.invalidate(id); listCache.clear(); return queue.page(boundary, id);
      }
      if (!['remove', 'move', 'edit', 'pause', 'resume'].includes(request.body.action)) throw new HttpError(501, 'not_supported', 'Update the PC backend to use the shared queue.');
      const { boundary, admit } = captureCommandContext(request);
      return queue.mutate(boundary, request.params.id, request.body, admit);
    });
    app.post<{ Params: { id: string }; Body: AnswerRequest }>('/v1/threads/:id/questions/respond', {
      preHandler: commandSocketTimeout,
      bodyLimit: 32768,
      schema: { params: threadParams, body: body({ operationId, questionId: { type: 'string', minLength: 1, maxLength: 512 }, turnId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, answer: { type: 'string', minLength: 1, maxLength: 4000 } }) },
    }, async request => {
      if (!adapter.answer || !adapter.capabilities.questions) throw new HttpError(501, 'not_supported', 'Update the PC backend to answer questions.');
      const context = captureCommandContext(request);
      const result = await commandExecution.run(context, request.body.operationId, { thread: request.params.id, kind: 'answer', ...request.body }, 'answer', async () => {
        await context.admit();
        await adapter.answer!(request.params.id, request.body, context.admit, context.epoch);
        return 'answer';
      });
      if (result.status === 'accepted') { cache.invalidate(request.params.id); listCache.clear(); }
      return result;
    });
    app.post<{ Params: { id: string }; Body: MessageRequest }>('/v1/threads/:id/messages', {
      preHandler: commandSocketTimeout,
      bodyLimit: 131072,
      schema: { params: threadParams, body: body({ operationId, text: { type: 'string', maxLength: 16000 }, model: nullableId, effort: nullableId, mode: { enum: ['default', 'plan'] }, delivery: { enum: ['queue', 'now'] }, permission: { enum: ['default', 'auto-review', 'read-only', 'full-access'] }, pluginIds: { type: 'array', uniqueItems: true, maxItems: 8, items: { type: 'string', minLength: 1, maxLength: 200 } }, attachmentIds: { type: 'array', uniqueItems: true, maxItems: 8, items: { type: 'string', format: 'uuid' } } }, ['mode', 'delivery', 'permission']) },
    }, async request => {
      if (!adapter.send || !adapter.capabilities.commands) throw new HttpError(501, 'not_supported', 'Sending is not supported by this backend.');
      if (!request.body.text.trim() && !request.body.attachmentIds.length) throw new HttpError(400, 'empty_message', 'Write a message or attach a file.');
      const context = captureCommandContext(request), { boundary, epoch, admit } = context;
      const payload = { thread: request.params.id, kind: 'message', ...request.body };
      const origin = { operationId: request.body.operationId, payloadHash: revision(payload) };
      const result = await commandExecution.run(context, request.body.operationId, payload, request.body.delivery === 'queue' ? 'queue' : 'send', async () => {
        const files = await beforeAttachmentDispatch(() => attachments.resolve(boundary, request.body.attachmentIds));
        await ensureAccount(); requestScope(request);
        if (epoch !== sourceEpoch) throw sourceChanged();
        if (request.body.delivery === 'queue') {
          if (!capabilities.messageQueue) throw new HttpError(501, 'not_supported', 'Update the PC backend to queue follow-ups.');
          if (shared) return enqueueShared(boundary, request.params.id, request.body, files, epoch, admit, origin);
          const idle = await adapter.queueReady!(request.params.id); // Validate without resuming it.
          await ensureAccount(); requestScope(request);
          if (epoch !== sourceEpoch) throw sourceChanged();
          if (idle) {
            try {
              const sent = await queue.dispatchIfEmpty(boundary, request.params.id, () => withAttachmentRetention(boundary, request.params.id, request.body,
                async () => { await admit(); await adapter.sendQueued!(request.params.id, request.body, files, epoch); }, origin), admit);
              if (sent) return 'send';
            } catch (error) {
              // Only a proven pre-dispatch busy refusal may fall back to waiting.
              // A lost acknowledgement must never enqueue a duplicate instruction.
              if (!(error instanceof HttpError && error.code === 'queue_waiting')) throw error;
            }
          }
          await queue.enqueue(boundary, request.params.id, request.body, files.map(({ path: _path, ...file }) => file), admit);
          return 'queue';
        }
        return withAttachmentRetention(boundary, request.params.id, request.body, async () => { await admit(); return adapter.send!(request.params.id, request.body, files, epoch); }, origin);
      });
      if (result.status === 'accepted' && result.action !== 'queue') { cache.invalidate(request.params.id); listCache.clear(); }
      return result;
    });
    app.post<{ Params: { id: string }; Body: { turnId: string } }>('/v1/threads/:id/retry-turn', {
      preHandler: commandSocketTimeout, schema: { params: threadParams, body: body({ turnId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' } }) }
    }, async request => {
      const context = captureCommandContext(request);
      if (!adapter.prepareTurnRetry) throw new HttpError(501, 'not_supported', 'Retry is unavailable for this session.');
      const { epoch } = context, id = request.params.id, turnId = request.body.turnId;
      const intent = { thread: id, turnId, kind: 'retry_turn' };
      const journalScope = epoch + ':turn-retry', operationId = revision(intent);
      const replay = async () => {
        const receipt = await commandExecution.replayTurnRetry(context, journalScope, operationId, intent);
        await context.admit();
        return receipt;
      };
      const existing = await replay();
      if (existing) return existing;
      let dispatch;
      try { dispatch = await adapter.prepareTurnRetry(id, turnId, epoch); }
      catch (error) {
        // Another device may have dispatched while we were reading the latest turn.
        const concurrent = await replay();
        if (concurrent) return concurrent;
        throw error;
      }
      // All paired devices share one durable retry admission for this failed turn.
      const result = await commandExecution.run(context, operationId, intent, 'retry_turn', async () => {
        try {
          await ensureAccount(); requestScope(request);
          if (epoch !== sourceEpoch) throw sourceChanged();
        } catch (error) {
          throw RetryBeforeDispatch.from(error);
        }
        await dispatch();
        return 'retry_turn';
      }, journalScope);
      if (result.status === 'accepted') { cache.invalidate(id); listCache.clear(); }
      return result;
    });
    app.post<{ Params: { id: string }; Body: { operationId: string } }>('/v1/threads/:id/stop', { preHandler: commandSocketTimeout, schema: { params: threadParams, body: body({ operationId }) } }, async request => {
      if (!adapter.stop || !adapter.capabilities.commands) throw new HttpError(501, 'not_supported', 'Stopping is not supported by this backend.');
      const context = captureCommandContext(request);
      const result = await commandExecution.run(context, request.body.operationId, { thread: request.params.id, kind: 'stop' }, 'stop', async () => {
        await context.admit();
        if (!shared) await queue.pauseThread(context.boundary, request.params.id, context.admit);
        await context.admit();
        await adapter.stop!(request.params.id, context.epoch); return 'stop';
      });
      if (result.status === 'accepted') { cache.invalidate(request.params.id); listCache.clear(); }
      return result;
    });
  }

  function registerObservationRoutes() {
    const projectQuery = { ...cursorSchema, properties: { ...cursorSchema.properties, q: { type: 'string', maxLength: 160 } } };
    app.get<{ Querystring: { cursor?: string; q?: string } }>('/v1/projects', { schema: { querystring: projectQuery } }, async (request, reply) => {
      if (!adapter.projects) throw new HttpError(501, 'not_supported', 'Projects are not supported by this backend.');
      const query = request.query.q?.trim() || '';
      const value = await coalesce(`projects:${JSON.stringify([sourceEpoch, request.query.cursor || '', query])}`, () => adapter.projects!(request.query.cursor, query));
      if (bytes(value) > LIMITS.listBytes) throw new HttpError(502, 'source_budget_exceeded', 'Project list exceeded its response budget.');
      return conditional(request, reply, value);
    });
    app.get<{ Params: { id: string }; Querystring: { cursor?: string } }>('/v1/threads/:id/subagents', { schema: { params: threadParams, querystring: cursorSchema } }, async (request, reply) => {
      if (!adapter.subagents || !adapter.capabilities.subagents) throw new HttpError(501, 'not_supported', 'Update the PC backend to view subagents.');
      const { id } = request.params, { cursor } = request.query;
      const value = await coalesce(`subagents:${JSON.stringify([sourceEpoch, id, cursor || ''])}`, () => adapter.subagents!(id, cursor));
      if (value.agents.length > 20 || bytes(value) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'Subagents exceeded their mobile response budget.');
      return conditional(request, reply, value);
    });
    app.get<{ Params: { id: string }; Querystring: { view?: string } }>('/v1/threads/:id/activity', { schema: { params: threadParams, querystring: body({ view: { const: 'compact' } }, ['view']) } }, async (request, reply) => {
      if (!adapter.activity) throw new HttpError(501, 'not_supported', 'Activity summaries are not supported by this backend.');
      const source = await coalesce(`activity:${sourceEpoch}:${request.params.id}`, () => adapter.activity!(request.params.id));
      const compact = { ...source, items: [], truncated: false };
      const value = request.query.view === 'compact' ? { ...compact, revision: revision({ ...compact, revision: undefined, observedAt: undefined }) } : source;
      if (value.items.length > 20 || bytes(value) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'Activity exceeded its response budget.');
      return conditional(request, reply, value);
    });
    app.get<{ Params: { id: string; turnId: string }; Querystring: { cursor?: string; view?: string } }>('/v1/threads/:id/turns/:turnId/events', { schema: { params: body({ id: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, turnId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' } }), querystring: { ...cursorSchema, properties: { ...cursorSchema.properties, view: { enum: ['grouped', 'desktop'] } } } } }, async (request, reply) => {
      if (!adapter.events || !adapter.capabilities.timeline) throw new HttpError(501, 'not_supported', 'Update the PC backend to view ordered turn events.');
      const { id, turnId } = request.params, { cursor } = request.query;
      const value = await coalesce(`timeline:${JSON.stringify([sourceEpoch, id, turnId, cursor || '', request.query.view || ''])}`, () => request.query.view ? lazyHistory.outline(id, turnId, cursor, request.query.view === 'desktop') : adapter.events!(id, turnId, cursor));
      if (value.events.length > 60 || bytes(value) > 131072) throw new HttpError(502, 'source_budget_exceeded', 'Turn events exceeded their mobile response budget.');
      return conditional(request, reply, value);
    });
    app.get<{ Params: { id: string; turnId: string; groupId: string }; Querystring: { cursor?: string } }>('/v1/threads/:id/turns/:turnId/groups/:groupId', {
      schema: { params: body({ id: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, turnId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, groupId: { type: 'string', pattern: '^[a-f0-9]{64}$' } }), querystring: cursorSchema },
    }, async (request, reply) => {
      if (!adapter.events || !adapter.capabilities.timeline) throw new HttpError(501, 'not_supported', 'Grouped history is unavailable.');
      const { id, turnId, groupId } = request.params, { cursor } = request.query;
      const value = await coalesce(`history-group:${JSON.stringify([sourceEpoch, id, turnId, groupId, cursor || ''])}`, () => lazyHistory.group(id, turnId, groupId, cursor));
      if (value.events.length > 512 || bytes(value) > 131072) throw new HttpError(502, 'source_budget_exceeded', 'This group exceeded its response budget.');
      return conditional(request, reply, value);
    });
    app.get<{ Params: { id: string }; Querystring: { turnId: string; itemId: string } }>('/v1/threads/:id/activity/detail', { schema: { params: threadParams, querystring: body({ turnId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, itemId: { type: 'string', minLength: 1, maxLength: 512 } }) } }, async (request, reply) => {
      if (!adapter.activityDetail || !adapter.capabilities.activityDetails) throw new HttpError(501, 'not_supported', 'Update the PC backend to view activity details.');
      const { id } = request.params, { turnId, itemId } = request.query;
      const value = await coalesce(`detail:${JSON.stringify([sourceEpoch, id, turnId, itemId])}`, () => adapter.activityDetail!(id, turnId, itemId));
      if (bytes(value) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'Activity detail exceeded its response budget.');
      return conditional(request, reply, value);
    });
    app.get<{ Params: { id: string; turnId: string; itemId: string; attachmentId: string } }>('/v1/threads/:id/turns/:turnId/items/:itemId/attachments/:attachmentId', {
      schema: { params: body({ id: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, turnId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, itemId: { type: 'string', minLength: 1, maxLength: 512 }, attachmentId: { type: 'string', pattern: '^[a-f0-9]{64}$' } }), querystring: body({}) },
    }, async (request, reply) => {
      if (request.url.includes('?')) throw new HttpError(400, 'invalid_request', 'Attachment reads do not accept path, URL or other query parameters.');
      if (!adapter.historicalAttachment || !adapter.capabilities.historicalAttachments) throw new HttpError(501, 'not_supported', 'Update the PC backend to open message attachments.');
      const boundary = requestScope(request), epoch = requestEpoch(request);
      const verify = async () => { await ensureAccount(); if (requestScope(request) !== boundary || sourceEpoch !== epoch) throw sourceChanged(); };
      if (mediaReads >= 2) throw new HttpError(429, 'attachment_busy', 'Two attachments are already loading. Try again shortly.', true);
      mediaReads++;
      try {
        await verify(); const { id, turnId, itemId, attachmentId } = request.params;
        const source = await adapter.historicalAttachment(id, turnId, itemId, attachmentId);
        await verify();
        const media = await readHistoricalMedia(source, { uploadsDirectory: path.join(options.stateDir, 'uploads') });
        if (media.data.length > MAX_HISTORICAL_MEDIA_BYTES) throw new HttpError(413, 'attachment_too_large', 'This attachment exceeds the 8 MiB viewing limit.');
        // Buffer responses bypass preSerialization, so final authorization is explicit.
        await verify();
        return reply.header('content-type', media.mimeType).header('content-length', media.data.length).header('content-disposition', `${media.mimeType.startsWith('image/') ? 'inline' : 'attachment'}; filename*=UTF-8''${encodeURIComponent(media.name).replace(/'/g, '%27')}`).send(media.data);
      } finally { mediaReads--; }
    });
    app.get<{ Params: { id: string } }>('/v1/threads/:id/questions', { schema: { params: threadParams } }, async (request, reply) => {
      if (!adapter.questions || !adapter.capabilities.questions) throw new HttpError(501, 'not_supported', 'Update the PC backend to view questions.');
      const value = await coalesce(`questions:${sourceEpoch}:${request.params.id}`, () => adapter.questions!(request.params.id));
      if (value.questions.length > 12 || bytes(value) > 65536) throw new HttpError(502, 'source_budget_exceeded', 'Questions exceeded their mobile response budget.');
      return conditional(request, reply, value);
    });
    const listQuery = { ...cursorSchema, properties: { ...cursorSchema.properties, projectId: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' }, projectless: { type: 'boolean', const: true } } };
    app.get<{ Querystring: { cursor?: string } & ThreadFilter }>('/v1/threads', { schema: { querystring: listQuery } }, async (request, reply) => {
      if (request.query.projectId && request.query.projectless) throw new HttpError(400, 'invalid_filter', 'Choose a project or projectless chats, not both.');
      const epoch = requestEpoch(request);
      const cursor = request.query.cursor, filter: ThreadFilter = { ...(request.query.projectId ? { projectId: request.query.projectId } : {}), ...(request.query.projectless ? { projectless: true } : {}) }, key = `${epoch}:${JSON.stringify(filter)}:${cursor || ''}`;
      const old = listCache.get(key);
      const value = old && now() - old.at < 2000 ? old.value : await coalesce(`list:${key}`, async () => {
        const source = await adapter.list(cursor, filter);
        const ids = new Set(source.priority.map(t => t.id));
        const data = { priority: source.priority, recent: source.recent.filter(t => !ids.has(t.id)), nextCursor: source.nextCursor, activityCoverage: adapter.capabilities.activityCoverage };
        const value: ThreadPage = { schemaVersion: 1, ...data, revision: revision(data), observedAt: now() };
        if (bytes(value) > LIMITS.listBytes) throw new HttpError(502, 'source_budget_exceeded', 'Chat list exceeded its byte budget.');
        if (listCache.size >= 8) listCache.delete(listCache.keys().next().value!);
        if (epoch === sourceEpoch) listCache.set(key, { value, at: now() }); return value;
      });
      return conditional(request, reply, value);
    });
    app.get<{ Params: { id: string }; Querystring: { cursor?: string; view?: string } }>('/v1/threads/:id/turns', { schema: { querystring: { ...cursorSchema, properties: { ...cursorSchema.properties, view: { enum: ['grouped', 'desktop'] } } }, params: body({ id: { type: 'string', pattern: '^[a-zA-Z0-9_-]{1,128}$' } }) } }, async (request, reply) => {
      const { id } = request.params, { cursor } = request.query;
      const value: HistoryPage = request.query.view
        ? await coalesce(`grouped-history:${JSON.stringify([sourceEpoch, id, cursor || '', request.query.view])}`, () => lazyHistory.history(id, cursor, request.query.view === 'desktop'))
        : cursor ? await coalesce(`history:${sourceEpoch}:${id}:${cursor}`, () => adapter.history(id, cursor)) : await cache.get(id);
      if (bytes(value) > LIMITS.historyBytes || value.turns.length > LIMITS.page) throw new HttpError(502, 'source_budget_exceeded', 'History exceeded the mobile response budget.');
      return conditional(request, reply, value);
    });
  }

  let closing = false, lastIdentity = initialSource ? now() : 0, timer: NodeJS.Timeout | undefined;
  let maintenanceTick: Promise<void> | undefined, seed: Promise<unknown> | undefined;
  if (options.maintenance !== false) {
    // Seed metadata independently of any phone. Heavy history never blocks the list.
    seed = ensureAccount().then(() => adapter.list()).catch(() => recordFailure('seed'));
    timer = setInterval(() => {
      if (closing || maintenanceTick) return;
      let phase: 'identity' | 'queue' | 'cache' = 'identity';
      maintenanceTick = (async () => {
        if (now() - lastIdentity >= 10000) {
          await ensureAccount(); lastIdentity = now();
        }
        phase = 'queue';
        if (!shared && !closing) await queue.tick(() => !closing);
        phase = 'cache';
        if (!closing) await cache.maintain(adapter.observed());
      })().catch(() => recordFailure(phase))
        .finally(() => { maintenanceTick = undefined; });
    }, 2000); timer.unref();
  }
  let storageMaintenance: Promise<{ examined: number; released: number; retained: number }> | undefined;
  async function maintainStorage() {
    if (closing) throw new HttpError(503, 'server_closing', 'The PC backend is stopping. Try again after it starts.', true);
    if (storageMaintenance) return storageMaintenance;
    const work = (async () => {
      dictation.prune();
      const refused = await attachments.reconcileRefusedPins((boundary, origin) => commands.isRefused(boundary, origin.operationId, origin.payloadHash));
      const confirmed = shared ? await attachments.reconcileConfirmedPins(async (boundary, id, clientId) => {
        await ensureAccount(); const epoch = sourceEpoch;
        if (!boundary.startsWith(auth.identity.accountEpoch + ':')) return 'unknown';
        const value = await adapter.readSharedQueue!(id), claims = await sharedQueue.claims.clientIds(id);
        if (value.items.some(item => item.message.operationId === clientId) || claims.includes(clientId)) return 'queued';
        if (value.truncated || !adapter.reconcileShared || await adapter.queueReady?.(id) !== true) return 'unknown';
        const evidence = await adapter.reconcileShared(id, [{ id: clientId, clientUserMessageId: clientId, input: [] }], epoch);
        await ensureAccount();
        return epoch === sourceEpoch && await adapter.queueReady?.(id) === true ? evidence : 'unknown';
      }) : { examined: 0, released: 0, retained: 0 };
      await attachments.expire();
      return { examined: refused.examined + confirmed.examined, released: refused.released + confirmed.released, retained: confirmed.retained };
    })();
    storageMaintenance = work;
    try { return await work; }
    catch (error) { recordFailure('storage'); throw error; }
    finally { if (storageMaintenance === work) storageMaintenance = undefined; }
  }
  const uploadSweep = options.maintenance === false ? undefined : setInterval(() => { void maintainStorage().catch(() => {}); }, 60000);
  uploadSweep?.unref();
  const pushObserver = push && options.maintenance !== false ? new PushObserver(adapter, push, now, () => recordFailure('push'), sourceEpoch) : undefined;
  pushObserver?.start();
  let pushDrain: Promise<void> | undefined;
  app.addHook('preClose', async () => {
    closing = true;
    if (timer) clearInterval(timer); if (uploadSweep) clearInterval(uploadSweep);
    dictation.clear();
    pushDrain = pushObserver?.close();
  });
  app.addHook('onClose', async () => {
    await Promise.allSettled([seed, maintenanceTick, storageMaintenance, pushDrain]);
    cache.clear(); lazyHistory.clear(); dictation.clear();
    try { await adapter.close(); } finally { await Promise.all([commands.close(), branches.close(), storageDiagnostics.close()]); }
  });
  return { app, auth, cache, metrics, identity, queue, push };
}
