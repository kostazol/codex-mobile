import { spawn, spawnSync, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { performance } from 'node:perf_hooks';
import WebSocket from 'ws';
import { Duplex } from 'node:stream';
import { HttpError } from '../domain.js';
import { validateSharedUrl } from './shared-transport.js';
import { LocalAccountSource, localChatgptCredential } from './local-account.js';
import type { DictationAuth } from './dictation.js';
import { ReconnectBackoff } from '../reconnect-backoff.js';
import { ensureLocalDaemon } from './managed-daemon.js';

const ALLOWED = new Set(['initialize', 'thread/list', 'thread/read', 'thread/goal/get', 'thread/turns/list', 'thread/items/list', 'thread/items/read', 'thread/queue/list', 'thread/loaded/list', 'project/list', 'project/read', 'account/read', 'account/rateLimits/read', 'model/list', 'plugin/installed']);
// A native server request is broadcast to its local clients. Reuse one refresh
// for that exact request instead of rotating the managed grant in each client.
const localAuthRefreshes = new Map<string, Promise<{ value: DictationAuth; revision: string }>>();
/** Only this class knows the app-server RPC names; there is no HTTP RPC passthrough. */
export class ReadRpc {
  private child?: ChildProcessWithoutNullStreams;
  private socket?: WebSocket;
  private nextId = 0;
  private buffered = '';
  private pending = new Map<number, { resolve: (v: any) => void; reject: (e: Error) => void; timer: NodeJS.Timeout; start: number; command: boolean; emptyThreadId?: string }>();
  onNotification?: (method: string, params: any) => void;
  onDisconnected?: () => void;
  private ready?: Promise<void>;
  private generation = 0;
  private closed = false;
  private retry = new ReconnectBackoff();
  private connectionAbort?: AbortController;
  phase = 'waiting';
  private accountSource?: LocalAccountSource;
  private accountStamp?: string;
  private accountRefreshAfter = 0;
  private accountSync?: Promise<void>;
  readonly metrics = { rpcBytes: 0, ipcBytes: 0, reads: 0, rpcMs: 0 };
  readonly methods: string[] = [];
  constructor(private executable: string, private sharedUrl?: string, private transport: 'stdio' | 'proxy' = 'stdio', private prepareDaemon = ensureLocalDaemon) {}
  start() {
    if (this.closed) return Promise.reject(this.disconnectedError());
    if (this.ready) return this.ready;
    if (!this.retry.allowed()) return Promise.reject(new HttpError(503, 'codex_unavailable', 'Waiting to reconnect to Codex.', true));
    const generation = ++this.generation;
    const current = () => !this.closed && this.generation === generation;
    const controller = new AbortController(); this.connectionAbort = controller;
    this.ready ??= (async () => {
      if (this.sharedUrl || this.transport === 'proxy') {
        if (!this.sharedUrl && process.env.CODEX_MOBILE_START_DAEMON === '1') {
          try { await this.prepareDaemon(this.executable, controller.signal, undefined, value => { if (current()) this.phase = value; }); }
          catch (error) {
            if (!(error instanceof HttpError) || error.code === 'codex_version_unsupported' || !current()) throw error;
            // A service manager may reject start while the existing shared
            // provider is reachable. Only an audited handshake admits it.
          }
        }
        if (!current()) throw this.disconnectedError();
        this.phase = 'proxy';
        if (this.sharedUrl) await this.connectShared(this.sharedUrl, current); else await this.connectProxy(current);
        if (!current()) throw this.disconnectedError();
        this.phase = 'handshake';
        const info = await this.request('initialize', { clientInfo: { name: 'codex-mobile-observer', version: '0.10.2' }, capabilities: { experimentalApi: true } });
        if (typeof info?.userAgent !== 'string' || !/\/0\.(?:165|166|167)\.0(?:\s|$)/.test(info.userAgent)) {
          this.close(); throw new HttpError(503, 'codex_version_unsupported', 'The shared app-server version has not been audited.');
        }
        if (!current()) throw this.disconnectedError();
        this.write(JSON.stringify({ method: 'initialized' }));
        this.retry.reset();
        this.phase = 'ready';
        return;
      }
      const check = spawnSync(this.executable, ['--version'], { encoding: 'utf8', windowsHide: true, timeout: 10000 });
      if (check.status !== 0 || !/^codex-cli (?:0\.164\.0(?:-alpha\.11\.1)?|0\.166\.0)\s*$/.test(check.stdout.trim()))
        throw new HttpError(503, 'codex_version_unsupported', 'Run the read-only capability audit for this Codex version before enabling the adapter.');
      const child = spawn(this.executable, ['app-server', '--listen', 'stdio://', '-c', 'analytics.enabled=false'], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
      this.child = child;
      child.stderr.on('data', () => {}); // Native diagnostics can contain private paths.
      child.stdout.setEncoding('utf8');
      child.stdout.on('data', (chunk: string) => {
        if (!current()) return;
        this.buffered += chunk;
        if (Buffer.byteLength(this.buffered) > 16 * 1024 * 1024) { this.disconnect(new HttpError(502, 'source_budget_exceeded', 'Codex response exceeded the local 16 MiB frame budget.')); return; }
        let end: number;
        while ((end = this.buffered.indexOf('\n')) >= 0) {
          const line = this.buffered.slice(0, end); this.buffered = this.buffered.slice(end + 1);
          if (!line.trim()) continue;
          if (current()) this.receive(line);
        }
      });
      child.on('error', () => { if (current()) this.disconnect(new HttpError(503, 'codex_unavailable', 'Cannot start the configured read-only Codex transport.', true)); });
      child.stdin.on('error', () => { if (current()) this.disconnect(this.disconnectedError()); });
      child.on('exit', () => { if (current()) this.disconnect(this.disconnectedError()); });
      await this.request('initialize', { clientInfo: { name: 'codex-mobile-observer', version: '0.1.0' }, capabilities: { experimentalApi: true } });
      if (!current()) throw this.disconnectedError();
      child.stdin.write(JSON.stringify({ method: 'initialized' }) + '\n');
      this.retry.reset();
    })().catch(error => { if (current()) this.disconnect(error); throw error; });
    return this.ready;
  }
  private receive(line: string) {
    try {
      const message = JSON.parse(line);
      // Server requests/notifications are not responses, even if an ID collides.
      if (message.method) {
        if (message.id !== undefined && message.method === 'account/chatgptAuthTokens/refresh' && this.accountSource) {
          void this.refreshLocalAccount(message.id, message.params?.previousAccountId); return;
        }
        this.onNotification?.(message.method, message.params); return;
      }
      const p = this.pending.get(message.id); if (!p) return;
      this.pending.delete(message.id); clearTimeout(p.timer);
      this.metrics.rpcBytes += Buffer.byteLength(line); this.metrics.rpcMs += performance.now() - p.start;
      // Native durable threads have no turns page until the first user message.
      // Normalize only that exact, request-scoped refusal; never hide read errors.
      if (p.emptyThreadId && message.error?.code === -32600 && message.error.message === `thread ${p.emptyThreadId} is not materialized yet; thread/turns/list is unavailable before first user message`) {
        p.resolve({ data: [], nextCursor: null }); return;
      }
      if (message.error) p.reject(p.command
        ? new HttpError(409, /already has an active writer/i.test(message.error.message || '') ? 'session_in_use' : 'command_rejected', /already has an active writer/i.test(message.error.message || '') ? 'This session is served by a different server connection. Both clients must use the same session server.' : 'The session server rejected the operation. Refresh the session before retrying.')
        : new HttpError(message.error.code === -32602 ? 400 : 503, 'codex_read_failed', 'Codex could not complete this read.', true));
      else p.resolve(message.result);
    } catch { this.disconnect(new HttpError(502, 'codex_protocol_error', 'Invalid app-server response.')); }
  }
  private async connectProxy(current: () => boolean) {
    const child = spawn(this.executable, ['app-server', 'proxy'], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
    this.child = child; child.stderr.on('data', () => {});
    // The native proxy carries a WebSocket handshake and frames, not JSONL.
    const stream = new Duplex({ read() { child.stdout.resume(); }, write(data, encoding, done) { child.stdin.write(data, encoding, done); }, destroy(error, done) { child.kill(); done(error); } });
    Object.assign(stream, { setNoDelay: () => stream, setKeepAlive: () => stream, setTimeout: () => stream });
    child.stdout.on('data', data => { if (!stream.push(data)) child.stdout.pause(); });
    child.stdout.on('end', () => stream.push(null));
    child.on('error', error => stream.destroy(error)); child.stdin.on('error', error => stream.destroy(error));
    child.on('exit', () => stream.destroy());
    const socket = new WebSocket('ws://localhost/', { createConnection: () => stream as any, maxPayload: 16 * 1024 * 1024, perMessageDeflate: false, handshakeTimeout: 5000 });
    this.socket = socket;
    socket.on('message', data => { if (current()) this.receive(data.toString()); });
    socket.on('close', () => { if (current()) this.disconnect(this.disconnectedError()); });
    socket.on('error', () => { if (current()) this.disconnect(this.disconnectedError()); });
    await this.waitForOpen(socket);
  }
  private async connectShared(url: string, current: () => boolean) {
    validateSharedUrl(url);
    const socket = new WebSocket(url, { maxPayload: 16 * 1024 * 1024, perMessageDeflate: false, handshakeTimeout: 5000 }); this.socket = socket;
    socket.addEventListener('message', event => {
      if (!current()) return;
      if (typeof event.data !== 'string' || Buffer.byteLength(event.data) > 16 * 1024 * 1024) {
        this.disconnect(new HttpError(502, 'source_budget_exceeded', 'Codex response exceeded the local frame budget.')); return;
      }
      this.receive(event.data);
    });
    const disconnected = () => { if (current()) this.disconnect(this.disconnectedError()); };
    socket.addEventListener('close', disconnected); socket.addEventListener('error', disconnected);
    await this.waitForOpen(socket);
  }
  private async waitForOpen(socket: WebSocket) {
    await new Promise<void>((resolve, reject) => {
      const cleanup = () => { clearTimeout(timer); socket.removeEventListener('open', opened); socket.removeEventListener('error', failed); socket.removeEventListener('close', failed); };
      const opened = () => { cleanup(); resolve(); };
      const failed = () => { cleanup(); reject(new HttpError(503, 'codex_unavailable', 'Cannot connect to the configured shared app-server.', true)); };
      const timer = setTimeout(() => { failed(); socket.terminate(); }, 5000);
      socket.addEventListener('open', opened); socket.addEventListener('error', failed); socket.addEventListener('close', failed);
    });
  }
  private write(line: string) { if (this.socket) this.socket.send(line); else this.child!.stdin.write(line + '\n'); }
  /** Local proxy follows this PC's explicit login; remote shared servers own theirs. */
  async synchronizeAccount(): Promise<void> {
    if (!this.ready || this.sharedUrl || this.transport !== 'proxy') return;
    if (this.accountSync) return this.accountSync;
    const source = this.accountSource ??= new LocalAccountSource(() => new ReadRpc(this.executable));
    const generation = this.generation;
    const verify = () => { if (this.closed || generation !== this.generation) throw this.disconnectedError(); };
    const task = (async () => {
      this.phase = 'account-sync';
      const stamp = await source.revision();
      verify();
      const refresh = stamp === this.accountStamp && Date.now() >= this.accountRefreshAfter;
      if (stamp === this.accountStamp && !refresh) { this.phase = 'ready'; return; }
      const snapshot = await source.credentials(refresh), validated = localChatgptCredential(snapshot.value), credential = validated.login;
      verify();
      const current = await this.dispatch('getAuthStatus', { includeToken: true, refreshToken: false });
      if (await source.revision() !== snapshot.revision) throw new HttpError(409, 'source_changed', 'The PC sign-in changed before synchronization. Retry.', true);
      verify();
      if (current.authToken !== credential.accessToken) {
        await this.dispatch('account/login/start', { type: 'chatgptAuthTokens', ...credential }, 12000, true);
        const confirmed = await this.dispatch('account/read', { refreshToken: false });
        if (confirmed.workspaceRouting?.chatgptAccountId !== credential.chatgptAccountId) throw new HttpError(503, 'codex_auth_unavailable', 'The native server has not confirmed the current PC sign-in. Retry.', true);
      }
      if (await source.revision() !== snapshot.revision) throw new HttpError(409, 'source_changed', 'The PC sign-in changed during synchronization. Retry.', true);
      verify();
      this.accountStamp = snapshot.revision;
      this.accountRefreshAfter = validated.expiresAt - 60000;
      this.phase = 'ready';
    })();
    this.accountSync = task;
    try { await task; } finally { if (this.accountSync === task) this.accountSync = undefined; }
  }
  private async refreshLocalAccount(id: string | number, previousAccountId?: string) {
    const generation = this.generation;
    const current = () => !this.closed && generation === this.generation;
    try {
      const source = this.accountSource!;
      const key = JSON.stringify([this.executable, id, previousAccountId]);
      let pending = localAuthRefreshes.get(key);
      if (!pending) {
        if (localAuthRefreshes.size >= 128) throw Error('Refresh request budget');
        pending = source.credentials(true); localAuthRefreshes.set(key, pending);
        const entry = pending;
        setTimeout(() => { if (localAuthRefreshes.get(key) === entry) localAuthRefreshes.delete(key); }, 10000).unref();
      }
      const { value, revision } = await pending, credential = localChatgptCredential(value).login;
      if (await source.revision() !== revision) throw Error('Sign-in changed during refresh');
      if (previousAccountId && previousAccountId !== credential.chatgptAccountId) throw Error('Account changed');
      if (!current()) return;
      this.write(JSON.stringify({ id, result: credential }));
    } catch { if (current()) try { this.write(JSON.stringify({ id, error: { code: -32000, message: 'PC sign-in changed or is unavailable; refresh the source before retrying.' } })); } catch {} }
  }
  request(method: string, params: unknown = {}): Promise<any> {
    if (!ALLOWED.has(method)) return Promise.reject(new HttpError(403, 'rpc_forbidden', 'This adapter only permits audited read methods.'));
    return this.dispatch(method, params);
  }
  /** Explicit session operations. Never exposed as a generic HTTP RPC method. */
  createThread(params: { projectId: string; cwd: string; runtimeWorkspaceRoots: string[] }): Promise<any> {
    return this.dispatch('thread/start', params, 12000, true);
  }
  /** Explicit history-bound creation only; no caller-provided settings or RPC. */
  forkThread(threadId: string, lastTurnId: string): Promise<any> {
    return this.dispatch('thread/fork', { threadId, lastTurnId, excludeTurns: true }, 12000, true);
  }
  /** Explicit creation and rename actions only. */
  setThreadName(threadId: string, name: string): Promise<any> {
    return this.dispatch('thread/name/set', { threadId, name }, 12000, true);
  }
  sessionCommand(method: 'thread/resume' | 'thread/settings/update' | 'turn/start' | 'turn/steer' | 'turn/interrupt', params: unknown): Promise<any> {
    return this.dispatch(method, params, 12000, true);
  }
  /** Audited explicit goal controls, not a generic HTTP RPC route. */
  goalCommand(operation: 'set' | 'clear', params: unknown): Promise<any> {
    return this.dispatch(`thread/goal/${operation}`, params, 12000, true);
  }
  /** Read-only permission limits; no config contents or generic HTTP RPC route. */
  permissionRequirements(): Promise<unknown> { return this.dispatch('configRequirements/read', {}, 3000); }
  /** Credentials are available only to the dedicated PC transcription transport. */
  async dictationAuth() {
    const [account, requirements, auth] = await Promise.all([
      this.request('account/read', { refreshToken: false }),
      this.dispatch('configRequirements/read', {}),
      this.dispatch('getAuthStatus', { includeToken: true, refreshToken: false }),
    ]);
    return { account, requirements, auth };
  }
  /** Audited per-item native queue operations, never a public RPC passthrough. */
  async queueCommand(operation: 'add' | 'update' | 'delete' | 'reorder' | 'start', params: unknown): Promise<any> {
    return this.dispatch(`thread/queue/${operation}`, params, 12000, true);
  }
  private dispatch(method: string, params: unknown, timeoutMs = ['plugin/installed', 'account/rateLimits/read'].includes(method) ? 3000 : 12000, command = false): Promise<any> {
    if (this.socket ? this.socket.readyState !== WebSocket.OPEN : !this.child?.stdin.writable) return Promise.reject(new HttpError(503, 'codex_disconnected', 'Read transport is not connected.', true));
    if (this.pending.size >= 16) return Promise.reject(new HttpError(503, 'source_busy', 'Too many local reads are pending.', true));
    this.methods.push(method); if (this.methods.length > 128) this.methods.shift();
    this.metrics.reads++;
    return new Promise((resolve, reject) => {
      const id = ++this.nextId;
      // Optional plugin discovery must finish before the phone's composer read
      // deadline; a missing plugin service cannot make model selection time out.
      const timer = setTimeout(() => { this.pending.delete(id); reject(command ? this.unknownCommand() : new HttpError(504, 'codex_timeout', 'Codex read timed out. Retry this operation.', true)); }, timeoutMs);
      const threadId = (params as { threadId?: unknown } | null)?.threadId;
      this.pending.set(id, { resolve, reject, timer, start: performance.now(), command,
        ...(!command && method === 'thread/turns/list' && typeof threadId === 'string' && /^[a-zA-Z0-9_-]{1,128}$/.test(threadId) ? { emptyThreadId: threadId } : {}) });
      try { this.write(JSON.stringify({ id, method, params })); }
      catch { this.pending.delete(id); clearTimeout(timer); reject(command ? this.unknownCommand() : new HttpError(503, 'codex_disconnected', 'The app-server transport closed.', true)); }
    });
  }
  private unknownCommand() { return new HttpError(504, 'command_outcome_unknown', 'The session operation could not be confirmed. Check delivery before retrying.'); }
  private disconnectedError() { return new HttpError(503, 'codex_disconnected', 'The Codex connection is unavailable. Reconnection is automatic; uncertain operations must be checked before retrying.', true); }
  private disposeTransport() {
    const socket = this.socket, child = this.child;
    this.connectionAbort?.abort(); this.connectionAbort = undefined;
    this.socket = undefined; this.child = undefined; this.buffered = '';
    this.accountSource?.close(); this.accountSource = undefined; this.accountStamp = undefined; this.accountSync = undefined; this.accountRefreshAfter = 0;
    socket?.terminate(); child?.stdin.end(); child?.kill();
  }
  private disconnect(error: Error) {
    this.generation++; this.ready = undefined; this.retry.failed();
    this.fail(error); this.disposeTransport(); this.onDisconnected?.();
  }
  private fail(error: Error) { for (const p of this.pending.values()) { clearTimeout(p.timer); p.reject(p.command ? this.unknownCommand() : error); } this.pending.clear(); }
  close() { if (this.closed) return; this.closed = true; this.generation++; this.ready = undefined; this.fail(this.disconnectedError()); this.disposeTransport(); this.onDisconnected?.(); }
}
