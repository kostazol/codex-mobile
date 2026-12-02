import net from 'node:net';
import { randomUUID } from 'node:crypto';
import type { Phase, ThreadSummary } from '../../../contracts/types.js';
import { StatusFrames } from './stream.js';
import { HttpError } from '../domain.js';
import { permissionFields, permissionPath } from './permissions.js';
import { collaborationFields, collaborationPath } from './collaboration-settings.js';
import { tokenUsageFields, usagePath } from './usage.js';
import { pendingInputFields } from './pending-inputs.js';
import { ReconnectBackoff } from '../reconnect-backoff.js';
import { desktopIpcEndpoint } from '../host-platform.js';

type Native = Record<string, any>;
interface Interest { thread: ThreadSummary; owner?: string; revision?: number; summary?: Native; retryAt: number; attempts: number }
const safeKeys = new Set(['resumeState', 'threadRuntimeStatus', 'requests', 'turns', 'turnHistory', 'latestCollaborationMode', 'latestThreadSettings', 'currentPermissions', 'latestTokenUsageInfo']);
function speedSettings(state: Native | null | undefined): Native {
  const value = state?.serviceTier;
  return value === null || typeof value === 'string' && value.length <= 200 ? { serviceTier: value === 'default' ? null : value } : {};
}
function summary(state: Native): Native {
  return { latestTokenUsageInfo: tokenUsageFields(state.latestTokenUsageInfo), resumeState: state.resumeState, threadRuntimeStatus: { type: state.threadRuntimeStatus?.type },
    turnHistory: { history: { entitiesByKey: Object.fromEntries(Object.entries(state.turnHistory?.history?.entitiesByKey ?? {}).map(([key, value]) => [key, { turnId: (value as Native)?.turnId, status: (value as Native)?.status }])) } },
    requests: (state.requests || []).map(pendingInputFields), turns: (state.turns || []).map((t: Native) => ({ turnId: t.turnId, status: t.status })), latestCollaborationMode: collaborationFields(state.latestCollaborationMode) ?? { mode: state.latestCollaborationMode?.mode }, latestThreadSettings: { ...speedSettings(state.latestThreadSettings), ...permissionFields(state.latestThreadSettings) }, currentPermissions: permissionFields(state.currentPermissions) };
}
export function phase(state?: Native): Phase {
  if (!state || state.resumeState !== 'resumed') return 'unknown';
  if (state.requests?.length || ['waiting', 'systemError'].includes(state.threadRuntimeStatus?.type) || state.turns?.at(-1)?.status === 'failed') return 'waiting';
  if (state.threadRuntimeStatus?.type === 'active' || state.turns?.some((t: Native) => t.status === 'inProgress')) return 'running';
  if (state.threadRuntimeStatus?.type === 'idle' || state.turns?.at(-1)?.status === 'completed') return 'idle';
  return 'unknown';
}
/** Keep only status fields; discard all native transcript bodies after parsing. */
export function patchStatus(state: Native, patches: Native[]): Native {
  const next = structuredClone(state);
  for (const patch of patches) {
    const parts = patch.path;
    if (!Array.isArray(parts) || parts.some(p => ['__proto__', 'prototype', 'constructor'].includes(String(p)))) throw new Error('Unsafe IPC path');
    if (parts.length === 0) throw new Error('IPC root replacement requires a snapshot');
    if (!safeKeys.has(parts[0])) continue;
    if (parts[0] === 'latestTokenUsageInfo' && !usagePath(parts.slice(1))) continue;
    if (parts[0] === 'turnHistory') {
      if (parts[1] !== 'history' || parts[2] !== 'entitiesByKey') {
        if (parts.length <= 2) throw new Error('History replacement requires a fresh snapshot');
        continue;
      }
      if (parts.length <= 3) throw new Error('History map replacement requires a fresh snapshot');
      if (parts.length > 4 && !(parts.length === 5 && ['turnId', 'status'].includes(parts[4]))) continue;
    }
    if (parts[0] === 'turns' && parts.length > 2 && !['status', 'turnId'].includes(parts[2])) continue;
    if (parts[0] === 'requests' && parts.length > 2) {
      // Any changed detail requires a fresh canonical snapshot before approval.
      if (next.requests?.[parts[1]]) next.requests[parts[1]] = {};
      continue;
    }
    if (parts[0] === 'threadRuntimeStatus' && parts.length > 1 && parts[1] !== 'type') continue;
    if (parts[0] === 'latestCollaborationMode' && !collaborationPath(parts.slice(1))) continue;
    if (parts[0] === 'latestThreadSettings' && !(parts.length === 1 || parts.length === 2 && parts[1] === 'serviceTier' || permissionPath(parts.slice(1)))) continue;
    if (parts[0] === 'currentPermissions' && !permissionPath(parts.slice(1))) continue;
    let value = patch.value;
    if (parts[0] === 'turnHistory' && parts.length === 4) value = value && { turnId: value.turnId, status: value.status };
    // Fragment values can precede their path in native JSON. Do not interpret a
    // selectively parsed object as a complete replacement policy: refollow for
    // a full snapshot. Scalar patches and whole settings snapshots are complete.
    if (parts.length > 1 && (parts[0] === 'currentPermissions' || parts[0] === 'latestThreadSettings' && permissionPath(parts.slice(1))) && value !== null && typeof value === 'object') throw new Error('Permission fragment requires a fresh snapshot');
    if (parts.length === 1 && parts[0] === 'turns') value = (value || []).map((t: Native) => ({ turnId: t.turnId, status: t.status }));
    if (parts.length === 2 && parts[0] === 'turns') value = value && { turnId: value.turnId, status: value.status };
    if (parts.length === 1 && parts[0] === 'requests') value = (value || []).map(() => ({}));
    if (parts.length === 2 && parts[0] === 'requests') value = {};
    if (parts.length === 1 && parts[0] === 'threadRuntimeStatus') value = { type: value?.type };
    if (parts[0] === 'latestCollaborationMode' && parts.length > 1 && value !== null && typeof value === 'object') throw Error('Collaboration fragment requires a fresh snapshot');
    if (parts.length === 1 && parts[0] === 'latestCollaborationMode') value = collaborationFields(value) ?? { mode: value?.mode };
    if (parts.length === 1 && parts[0] === 'latestThreadSettings') value = { ...speedSettings(value), ...permissionFields(value) };
    if (parts.length === 1 && parts[0] === 'currentPermissions') value = permissionFields(value);
    if (parts.length === 2 && parts[0] === 'latestThreadSettings' && parts[1] === 'serviceTier' && patch.op !== 'remove' && value !== null && (typeof value !== 'string' || value.length > 200)) throw new Error('Invalid service tier');
    let target: any = next;
    for (const part of parts.slice(0, -1)) { if (target?.[part] === undefined) throw new Error('Missing status parent'); target = target[part]; }
    const key = parts.at(-1);
    if (!['add', 'replace', 'remove'].includes(patch.op)) throw new Error('Unknown IPC operation');
    if (Array.isArray(target) && key !== 'length') {
      const index = Number(key); if (!Number.isInteger(index) || index < 0 || index > target.length) throw new Error('Invalid status index');
      if (patch.op === 'remove') target.splice(index, 1); else if (patch.op === 'add') target.splice(index, 0, value); else target[index] = value;
    } else if (patch.op === 'remove') delete target[key]; else target[key] = value;
  }
  next.latestTokenUsageInfo = tokenUsageFields(next.latestTokenUsageInfo);
  if (next.currentPermissions) next.currentPermissions = permissionFields(next.currentPermissions);
  if (next.latestThreadSettings) next.latestThreadSettings = { ...speedSettings(next.latestThreadSettings), ...permissionFields(next.latestThreadSettings) };
  return next;
}
export class DesktopStatus {
  onPushState?: (thread: ThreadSummary, previous: Native | undefined, current: Native | undefined) => void;
  constructor(private endpoint?: net.NetConnectOpts) {}
  private socket?: net.Socket;
  private clientId = 'initializing-client';
  private pending = new Map<string, { resolve: (value: Native) => void; reject: (error: Error) => void; timer: NodeJS.Timeout; method: string }>();
  private interests = new Map<string, Interest>();
  available = false;
  bytesReceived = 0;
  lastFailure: string | null = null;
  projectionPeakBytes = 0;
  private connecting?: Promise<void>;
  private retry = new ReconnectBackoff();
  private generation = 0;
  private closed = false;
  connect(): Promise<void> {
    if (this.available || this.closed) return Promise.resolve();
    if (this.connecting) return this.connecting;
    if (!this.retry.allowed()) return Promise.resolve();
    const task = this.connectOnce().finally(() => { if (this.connecting === task) this.connecting = undefined; });
    this.connecting = task; return task;
  }
  private async connectOnce() {
    const generation = ++this.generation;
    const current = () => !this.closed && generation === this.generation;
    const endpoint = desktopIpcEndpoint();
    const socket = this.endpoint ? net.connect(this.endpoint) : net.connect(endpoint); this.socket = socket;
    const frames = new StatusFrames(value => { if (current()) this.receive(value); }, requestId => this.pending.get(requestId)?.method === 'thread-follower-remove-queued-message');
    const disconnected = () => {
      if (!current()) return;
      this.generation++; this.retry.failed(); this.socket = undefined; this.disconnected(); socket.destroy();
    };
    void (async () => {
      try {
        for await (const data of socket) { if (!current()) break; this.bytesReceived += data.length; await frames.feed(data); if (current()) this.projectionPeakBytes = frames.projectionPeakBytes; }
      } catch (error) { if (current()) { this.lastFailure = error instanceof Error && error.message.startsWith('frame-budget:') ? error.message : `handler:${error instanceof Error ? error.name : 'unknown'}`; disconnected(); } }
    })();
    socket.on('error', () => { if (current()) { this.lastFailure ||= 'socket-error'; disconnected(); } }); socket.on('close', disconnected);
    try {
      await new Promise<void>((resolve, reject) => {
        const done = (error?: Error) => { clearTimeout(timer); socket.off('connect', connected); socket.off('error', failed); socket.off('close', failed); error ? reject(error) : resolve(); };
        const connected = () => done(), failed = () => done(new Error('IPC unavailable'));
        const timer = setTimeout(failed, 1500); socket.once('connect', connected); socket.once('error', failed); socket.once('close', failed);
      });
      if (!current()) return;
      const result = await this.request('initialize', { clientType: 'codex-mobile-observer' }, 0);
      if (result.resultType !== 'success' || typeof result.result?.clientId !== 'string') throw new Error('IPC handshake rejected');
      if (!current()) return;
      this.clientId = result.result.clientId; this.available = true; this.retry.reset(); this.lastFailure = null;
      for (const entry of this.interests.values()) void this.follow(entry);
    } catch { disconnected(); }
  }
  private disconnected() {
    this.available = false; this.clientId = 'initializing-client';
    for (const entry of this.interests.values()) { entry.summary = undefined; entry.owner = undefined; entry.revision = undefined; entry.attempts = 0; entry.retryAt = 0; entry.thread.phase = 'unknown'; }
    for (const p of this.pending.values()) { clearTimeout(p.timer); p.reject(new Error('IPC disconnected')); } this.pending.clear();
  }
  private send(message: Native) {
    if (!this.socket?.writable) throw new Error('IPC unavailable');
    const body = Buffer.from(JSON.stringify(message)), header = Buffer.alloc(4); header.writeUInt32LE(body.length);
    this.socket.write(Buffer.concat([header, body]));
  }
  private request(method: string, params: Native, version = 1, targetClientId?: string, timeoutMs = 1500): Promise<Native> {
    if (this.pending.size >= 16) return Promise.reject(new HttpError(503, 'source_busy', 'Too many Desktop requests are pending.'));
    return new Promise((resolve, reject) => {
      const requestId = randomUUID();
      const timer = setTimeout(() => { this.pending.delete(requestId); reject(new Error('IPC request timeout')); }, timeoutMs + 300);
      this.pending.set(requestId, { resolve, reject, timer, method });
      try { this.send({ type: 'request', requestId, sourceClientId: this.clientId, version, method, params, timeoutMs, ...(targetClientId ? { targetClientId } : {}) }); }
      catch (error) { clearTimeout(timer); this.pending.delete(requestId); reject(error); }
    });
  }
  async ownerSettings(id: string): Promise<{ owner: string; settings: Native; mode: string; activeTurnId?: string }> {
    if (!this.available) throw new HttpError(503, 'desktop_unavailable', 'Open Codex Desktop and retry.');
    let owner: string | undefined;
    try {
      const discovered = await this.request('thread-owner-discovery', { hostId: 'local', conversationId: id });
      if (discovered.resultType !== 'success' || typeof discovered.handledByClientId !== 'string') throw new Error('No owner');
      owner = discovered.handledByClientId;
      const response = await this.request('thread-follower-read-model-settings', { conversationId: id }, 1, owner, 4000);
      if (response.resultType !== 'success' || !response.result?.settings) throw new Error('No settings');
      const entry = this.interests.get(id);
      const current = entry?.owner === owner ? entry.summary : undefined;
      if (entry && !current) void this.follow(entry);
      return { owner, settings: { ...response.result.settings, ...speedSettings(current?.latestThreadSettings), collaborationModeObservation: collaborationFields(current?.latestCollaborationMode), permissionObservation: current ? { current: current.currentPermissions, latest: current.latestThreadSettings } : undefined }, mode: current?.latestCollaborationMode?.mode || 'default', activeTurnId: current?.turns?.findLast((t: Native) => t.status === 'inProgress')?.turnId };
    } catch { if (owner) throw new HttpError(503, 'desktop_state_unavailable', 'The current session connection could not be confirmed. Refresh before sending.', true); throw new HttpError(409, 'desktop_owner_unavailable', 'No active session connection was found.'); }
  }
  /** Read only the current coordinator's selected pending fields, not saved history. */
  async pendingInputs(id: string, fresh = false): Promise<{ owner: string; revision?: number; requests: Native[]; phase: Phase; turnActive: boolean; isCurrent: () => boolean }> {
    const owner = await this.ownerSettings(id), entry = this.interests.get(id);
    if (owner.settings.resumeState !== 'resumed') throw new HttpError(409, 'desktop_state_unavailable', 'The session is not ready for a response.', true);
    if (!entry) return { owner: owner.owner, requests: [], phase: 'unknown', turnActive: false, isCurrent: () => false };
    if (fresh || entry.summary?.requests?.some((request: Native) => !request.method)) {
      entry.summary = undefined; entry.retryAt = 0; entry.attempts = 0;
      await this.follow(entry);
    }
    const deadline = Date.now() + 2500;
    while (this.available && this.interests.get(id) === entry && !entry.summary && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 25));
    if (!this.available || this.interests.get(id) !== entry || entry.owner !== owner.owner || !entry.summary || entry.summary.resumeState !== 'resumed') throw new HttpError(503, 'desktop_state_unavailable', 'The current pending request could not be read. Refresh and retry.', true);
    const snapshot = entry.summary;
    return { owner: owner.owner, revision: entry.revision, requests: snapshot.requests ?? [], phase: phase(snapshot),
      turnActive: snapshot.threadRuntimeStatus?.type === 'active' || Boolean(snapshot.turns?.some((turn: Native) => turn.status === 'inProgress')),
      isCurrent: () => this.available && this.interests.get(id) === entry && entry.owner === owner.owner && entry.summary === snapshot };
  }
  async replyMcpElicitation(owner: string, id: string, requestId: string | number, response: { action: 'accept' | 'decline'; content: {} | null; _meta: null }) {
    const method = 'thread-follower-submit-mcp-server-elicitation-response';
    let result: Native;
    try { result = await this.request(method, { conversationId: id, requestId, response }, 1, owner, 10000); }
    catch { throw new HttpError(504, 'command_outcome_unknown', 'The confirmation response could not be confirmed. Refresh before retrying.'); }
    if (result.resultType === 'error') throw new HttpError(422, 'command_rejected', 'The session rejected this confirmation. Refresh the request before responding.');
    if (result.method !== method || result.resultType !== 'success' || result.result?.ok !== true) throw new HttpError(504, 'command_outcome_unknown', 'The session did not acknowledge this confirmation. Refresh before retrying.');
  }
  async command(owner: string, method: 'thread-follower-start-turn' | 'thread-follower-interrupt-turn', params: Native) {
    let diagnostic: HttpError['diagnostic'] = 'owner_transport';
    try {
      const response = await this.request(method, params, method === 'thread-follower-start-turn' ? 2 : 4, owner, 10000);
      diagnostic = response.resultType === 'error' ? 'owner_error' : 'owner_ack_invalid';
      // These exact audited Desktop errors occur before its app-server request.
      // All other owner errors may follow dispatch and must remain uncertain.
      if (method === 'thread-follower-start-turn' && response.method === method && response.resultType === 'error') {
        if (response.error === 'User-message admission is unavailable on this app-server transport') throw new HttpError(422, 'command_rejected', 'Desktop rejected this message before sending. Update the PC backend and try again.');
        if (response.error === 'An earlier turn submission is not yet confirmed') throw new HttpError(422, 'command_rejected', 'Desktop rejected this message before sending because an earlier submission is unresolved. Check that submission in Desktop first.');
      }
      if (response.resultType !== 'success' || response.method !== method) throw new Error('Owner did not acknowledge');
      if (method === 'thread-follower-start-turn' && typeof response.result?.result?.turn?.id !== 'string') throw new Error('Missing acknowledged turn');
      if (method === 'thread-follower-interrupt-turn' && (response.result?.ok !== true || response.result?.goalPauseError != null || typeof params.expectedTurnId !== 'string' || response.result?.interruptedTurnId !== params.expectedTurnId)) throw new Error('Stop was not fully acknowledged');
    } catch (error) {
      if (error instanceof HttpError && error.code === 'command_rejected') throw error;
      const unknown = new HttpError(504, 'command_outcome_unknown', 'Delivery could not be confirmed. Check the chat in Desktop before sending again.');
      unknown.diagnostic = diagnostic; throw unknown;
    }
  }
  async updateQueueSettings(owner: string, id: string, settings: Native, expectedEffort: string | null) {
    let response: Native;
    try { response = await this.request('thread-follower-update-thread-settings', { conversationId: id, threadSettings: settings, condition: { ifEffortEquals: expectedEffort } }, 2, owner, 10000); }
    catch { throw new HttpError(504, 'command_outcome_unknown', 'The shared queue model selection could not be confirmed. Review the chat settings.'); }
    if (response.resultType !== 'success') throw new HttpError(504, 'command_outcome_unknown', 'The shared queue model selection could not be confirmed. Review the chat settings.');
    if (response.result?.applied !== true) throw new HttpError(409, 'queue_conflict', 'The chat settings changed. Refresh before queueing.');
  }
  /** Owner px/jCe merges these two values into its current collaboration mode. */
  async updateModelSettings(owner: string, id: string, settings: { model: string; effort: string }, expected: { model: string; effort: string | null }) {
    return this.updateComposerSettings(owner, id, settings, expected);
  }
  /** Partial next-turn update: omission preserves speed; explicit null clears it. */
  async updateComposerSettings(owner: string, id: string, settings: { model: string; effort: string | null; serviceTier?: string | null }, expected: { model: string; effort: string | null }) {
    let response: Native;
    try {
      response = await this.request('thread-follower-update-thread-settings', {
        conversationId: id, threadSettings: { model: settings.model, effort: settings.effort, ...(Object.hasOwn(settings, 'serviceTier') ? { serviceTier: settings.serviceTier } : {}) },
        condition: { ifModelEquals: expected.model, ifEffortEquals: expected.effort },
      }, 2, owner, 10000);
    } catch { throw new HttpError(504, 'command_outcome_unknown', 'The model setting change could not be confirmed. Check this chat in Desktop before retrying.'); }
    if (response.resultType !== 'success' || response.method !== 'thread-follower-update-thread-settings' || typeof response.result?.applied !== 'boolean') throw new HttpError(504, 'command_outcome_unknown', 'The model setting change could not be confirmed. Check this chat in Desktop before retrying.');
    if (!response.result.applied) throw new HttpError(409, 'composer_settings_conflict', 'The chat model or reasoning setting changed. Refresh before sending. No message was sent.');
  }
  async claimQueued(owner: string, id: string, itemId: string): Promise<Native | null> {
    try {
      const response = await this.request('thread-follower-remove-queued-message', { conversationId: id, messageId: itemId }, 1, owner, 10000);
      if (response.resultType !== 'success' || response.method !== 'thread-follower-remove-queued-message' || !Object.hasOwn(response.result || {}, 'removed')) throw Error('Unconfirmed claim');
      return response.result.removed;
    } catch { throw new HttpError(504, 'command_outcome_unknown', 'The Desktop queue claim could not be confirmed. Check the queue before retrying.'); }
  }
  async setQueued(owner: string, id: string, messages: Native[], discardedMessageIds: string[] = []) {
    try {
      const response = await this.request('thread-follower-set-queued-follow-ups-state', { conversationId: id, state: { [id]: messages }, discardedMessageIds }, 1, owner, 10000);
      if (response.resultType !== 'success' || response.method !== 'thread-follower-set-queued-follow-ups-state' || response.result?.ok !== true) throw Error('Unconfirmed queue change');
    } catch { throw new HttpError(504, 'command_outcome_unknown', 'The queue change could not be confirmed. Refresh and review before retrying.'); }
  }
  async steerClaimed(owner: string, id: string, removed: Native) {
    try {
      const item = removed.serverSubmission;
      const response = await this.request('thread-follower-steer-turn', { conversationId: id, input: item.input, clientUserMessageId: item.clientUserMessageId, restoreMessage: { ...removed.message, serverQueuedMessageId: item.id }, attachments: [] }, 1, owner, 10000);
      if (response.resultType !== 'success' || response.method !== 'thread-follower-steer-turn' || typeof response.result?.result?.turnId !== 'string') throw Error('Unconfirmed steering');
    } catch { throw new HttpError(504, 'command_outcome_unknown', 'Queued delivery could not be confirmed. Check the chat before sending again.'); }
  }
  track(thread: ThreadSummary) {
    const old = this.interests.get(thread.id);
    if (old) { old.thread.title = thread.title; old.thread.updatedAt = thread.updatedAt; return; }
    if (this.interests.size >= 32) return;
    const entry: Interest = { thread: { ...thread }, retryAt: 0, attempts: 0 }; this.interests.set(thread.id, entry);
    void this.follow(entry);
  }
  private async follow(entry: Interest) {
    if (!this.available || entry.retryAt > Date.now() || entry.attempts >= 3) return;
    const generation = this.generation;
    entry.retryAt = Date.now() + 3000; entry.attempts++;
    try {
      const reply = await this.request('thread-owner-discovery', { hostId: 'local', conversationId: entry.thread.id });
      if (generation !== this.generation || !this.available || this.interests.get(entry.thread.id) !== entry || reply.resultType !== 'success') return;
      entry.owner = reply.handledByClientId;
      this.send({ type: 'broadcast', sourceClientId: this.clientId, method: 'thread-stream-following-changed', version: 1, params: { hostId: 'local', conversationId: entry.thread.id, following: true }, targetClientIds: [entry.owner] });
    } catch { if (generation === this.generation) entry.thread.phase = 'unknown'; }
  }
  private receive(message: Native) {
    if (message.type === 'response') { const p = this.pending.get(message.requestId); if (p) { clearTimeout(p.timer); this.pending.delete(message.requestId); p.resolve(message); } return; }
    if (message.type === 'client-discovery-request') { this.send({ type: 'client-discovery-response', requestId: message.requestId, response: { canHandle: false } }); return; }
    if (message.type !== 'broadcast') return;
    const params = message.params; if (!params || params.hostId !== 'local') return;
    if (this.onPushState && !this.interests.has(params.conversationId) && /^[a-zA-Z0-9_-]{1,128}$/.test(params.conversationId ?? '') && message.method === 'thread-stream-state-changed' && message.version === 11) {
      if (this.interests.size >= 32) { const idle = [...this.interests.values()].find(value => value.thread.phase === 'idle' && !value.thread.queued); if (idle) this.unwatch(idle.thread.id); }
      this.track({ id: params.conversationId, title: 'Chat', updatedAt: Date.now(), phase: 'unknown', queued: false, project: null });
    }
    const entry = this.interests.get(params.conversationId); if (!entry) return;
    if (entry.owner && message.sourceClientId !== entry.owner) { entry.thread.phase = 'unknown'; entry.summary = undefined; void this.follow(entry); return; }
    if (message.method === 'thread-queued-followups-changed' && message.version === 2) { entry.thread.queued = Boolean(params.messages?.length); return; }
    if (message.method !== 'thread-stream-state-changed') return;
    if (message.version !== 11) { entry.summary = undefined; entry.thread.phase = 'unknown'; return; }
    const change = params.change;
    const previous = entry.summary;
    try {
      if (change.type === 'snapshot') { entry.summary = summary(change.conversationState); entry.revision = change.revision; entry.attempts = 0; }
      else if (change.type === 'patches' && change.baseRevision === entry.revision && entry.summary) { entry.summary = patchStatus(entry.summary, change.patches); entry.revision = change.revision; }
      else { entry.summary = undefined; void this.follow(entry); }
      entry.thread.phase = phase(entry.summary);
    } catch { entry.summary = undefined; entry.thread.phase = 'unknown'; void this.follow(entry); }
    this.onPushState?.(entry.thread, previous, entry.summary);
  }
  observed() { return [...this.interests.values()].map(e => ({ ...e.thread })); }
  /** A delayed push must still refer to this live subscription's idle state. */
  isCurrentPushState(id: string, state: unknown) {
    const entry = this.interests.get(id);
    return this.available && entry?.summary === state && entry?.thread.phase === 'idle';
  }
  async tokenUsage(thread: ThreadSummary) {
    this.track(thread);
    const entry = this.interests.get(thread.id);
    if (entry && !entry.summary) await this.follow(entry);
    const deadline = Date.now() + 700;
    while (this.available && entry && !entry.summary && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 25));
    return tokenUsageFields(entry?.summary?.latestTokenUsageInfo);
  }
  /** Retry a read-only subscription after a dropped connection or a late owner. */
  refreshPushSubscriptions() {
    if (!this.onPushState || !this.available) return;
    for (const entry of this.interests.values()) if (!entry.summary && entry.retryAt <= Date.now()) {
      if (entry.attempts >= 3) {
        if (entry.retryAt + 60000 > Date.now()) continue;
        entry.attempts = 0;
      }
      void this.follow(entry);
    }
  }
  unwatch(id: string) {
    const entry = this.interests.get(id); this.interests.delete(id);
    if (entry?.owner && this.available) try { this.send({ type: 'broadcast', sourceClientId: this.clientId, method: 'thread-stream-following-changed', version: 1, params: { hostId: 'local', conversationId: id, following: false }, targetClientIds: [entry.owner] }); } catch {}
  }
  close() { if (this.closed) return; this.closed = true; this.generation++; for (const id of this.interests.keys()) this.unwatch(id); this.socket?.destroy(); this.socket = undefined; this.disconnected(); }
}
