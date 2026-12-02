import { QUEUE_CLAIM_BYTES } from './queue-media.js';
import { parser } from 'stream-json/parser.js';
import type { Duplex } from 'node:stream';
import { permissionPath } from './permissions.js';
import { collaborationPath } from './collaboration-settings.js';
import { usagePath } from './usage.js';
import { pendingInputPath } from './pending-inputs.js';
type Path = (string | number)[];
type Node = { path: Path; value: any; keep: boolean; index: number; key: string };
type Token = { name: string; value?: any };
const statusKeys = new Set(['resumeState', 'threadRuntimeStatus', 'requests', 'turns', 'turnHistory', 'latestCollaborationMode', 'latestThreadSettings', 'currentPermissions', 'latestTokenUsageInfo']);
function statePath(path: Path): boolean {
  if (!path.length) return true;
  if (!statusKeys.has(String(path[0]))) return false;
  if (path.length === 1) return true;
  if (path[0] === 'latestTokenUsageInfo') return usagePath(path.slice(1));
  if (path[0] === 'threadRuntimeStatus') return path.length === 2 && path[1] === 'type';
  if (path[0] === 'requests') return pendingInputPath(path);
  if (path[0] === 'turns') return path.length === 2 || path.length === 3 && ['turnId', 'status'].includes(String(path[2]));
  if (path[0] === 'turnHistory') return path[1] === 'history' && (path.length === 2 || path[2] === 'entitiesByKey' && (path.length <= 4 || path.length === 5 && ['turnId', 'status'].includes(String(path[4]))));
  if (path[0] === 'latestCollaborationMode') return collaborationPath(path.slice(1));
  if (path[0] === 'latestThreadSettings') return path.length === 2 && path[1] === 'serviceTier' || permissionPath(path.slice(1));
  if (path[0] === 'currentPermissions') return permissionPath(path.slice(1));
  return false;
}
function allowed(path: Path, claim = false): boolean {
  if (path.some(p => ['__proto__', 'constructor', 'prototype'].includes(String(p)) || typeof p === 'number' && p >= 4096)) return false;
  if (!path.length) return true;
  if (path.length === 1) return ['type', 'requestId', 'resultType', 'handledByClientId', 'sourceClientId', 'method', 'version', 'result', 'params', 'error'].includes(String(path[0]));
  if (path[0] === 'result') return claim && path[1] === 'removed' || path.length === 2 && ['clientId', 'settings', 'result', 'ok', 'interruptedTurnId', 'goalPauseError', 'applied'].includes(String(path[1])) || path.length === 3 && path[1] === 'settings' && ['model', 'reasoningEffort', 'resumeState', 'mode', 'threadSource', 'modelProvider'].includes(String(path[2])) || path[1] === 'result' && (path.length === 3 && ['turn', 'turnId'].includes(String(path[2])) || path.length === 4 && path[2] === 'turn' && ['id', 'status'].includes(String(path[3])));
  if (path[0] !== 'params') return false;
  if (path.length === 2) return ['hostId', 'conversationId', 'change', 'messages'].includes(String(path[1]));
  if (path[1] === 'messages') return path.length === 3;
  if (path[1] !== 'change') return false;
  if (path.length === 3) return ['type', 'revision', 'baseRevision', 'conversationState', 'patches'].includes(String(path[2]));
  if (path[2] === 'conversationState') return statePath(path.slice(3));
  if (path[2] !== 'patches') return false;
  if (path.length === 4) return true;
  if (path.length === 5) return ['op', 'path', 'value'].includes(String(path[4]));
  if (path[4] === 'path') return path.length === 6;
  if (path[4] !== 'value') return false;
  const relative = path.slice(5);
  // A patch value may replace a turn, an array of turns, or a status subtree.
  if (typeof relative[0] === 'number') return relative.length === 1 || relative.length === 2 && ['turnId', 'status'].includes(String(relative[1]));
  return relative.length === 1 && ['turnId', 'status', 'type', 'serviceTier'].includes(String(relative[0])) || statePath(relative) || permissionPath(relative) || collaborationPath(relative) || usagePath(relative) || relative.length === 1 && relative[0] === 'totalTokens';
}

/** Select fields while tokenizing. Huge native text strings are never packed. */
class StatusProjection {
  constructor(private claim: (requestId: string) => boolean) {}
  value: any;
  retainedBytes = 0;
  private stack: Node[] = [];
  private scalar?: { node: Node; text: string; number: boolean };
  private next(): Node {
    const parent = this.stack.at(-1);
    const path = parent ? [...parent.path, Array.isArray(parent.value) || parent.index >= 0 ? parent.index++ : parent.key] : [];
    if (path.length > 128) throw new Error('IPC nesting budget exceeded');
    return { path, value: undefined, keep: (parent?.keep ?? true) && allowed(path, this.value?.method === 'thread-follower-remove-queued-message' && this.claim(this.value?.requestId)), key: '', index: -1 };
  }
  private put(node: Node, value: any) {
    if (!node.keep) return;
    this.retainedBytes += typeof value === 'string' ? Buffer.byteLength(value) : 16;
    if (this.retainedBytes > (this.value?.method === 'thread-follower-remove-queued-message' && this.claim(this.value?.requestId) ? QUEUE_CLAIM_BYTES : 512 * 1024)) throw new Error('IPC status projection budget exceeded');
    const parent = this.stack.at(-1);
    if (parent) parent.value[node.path.at(-1)!] = value; else this.value = value;
  }
  token(token: Token) {
    if (token.name === 'keyValue') {
      const parent = this.stack.at(-1)!;
      // Even rejected/prototype field names must make a form nonempty. Keep
      // presence only, never its input schema descriptions or values.
      if (parent.keep && parent.path.includes('requests') && parent.path.at(-2) === 'requestedSchema' && parent.path.at(-1) === 'properties') parent.value.__hasFields = true;
      if (String(token.value).length > 256) throw new Error('IPC key budget exceeded'); parent.key = token.value; return;
    }
    if (token.name === 'startObject' || token.name === 'startArray') {
      const node = this.next(); node.value = token.name === 'startArray' ? [] : Object.create(null); node.index = token.name === 'startArray' ? 0 : -1;
      this.put(node, node.value); this.stack.push(node); return;
    }
    if (token.name === 'endObject' || token.name === 'endArray') { this.stack.pop(); return; }
    if (token.name === 'startString' || token.name === 'startNumber') { this.scalar = { node: this.next(), text: '', number: token.name === 'startNumber' }; return; }
    if (token.name === 'stringChunk' || token.name === 'numberChunk') {
      if (this.scalar?.node.keep) {
        this.scalar.text += token.value;
        const limit = this.scalar.node.path[0] === 'result' && this.scalar.node.path[1] === 'removed' ? QUEUE_CLAIM_BYTES : this.scalar.node.path.includes('latestCollaborationMode') || this.scalar.node.path.includes('developer_instructions') ? 65536 : 2048;
        if (this.scalar.text.length > limit) {
          if (this.scalar.node.path[2] !== 'patches' || this.scalar.node.path[4] !== 'value') throw new Error('IPC scalar budget exceeded');
          this.scalar.node.keep = false; this.scalar.text = '';
        }
      } return;
    }
    if (token.name === 'endString' || token.name === 'endNumber') { const s = this.scalar!; this.put(s.node, s.number ? Number(s.text) : s.text); this.scalar = undefined; return; }
    if (['trueValue', 'falseValue', 'nullValue'].includes(token.name)) this.put(this.next(), token.value);
  }
}

/** Wire limit is separate from the 512 KiB projected-status memory budget. */
export class StatusFrames {
  private header = Buffer.alloc(4);
  private headerBytes = 0;
  private remaining = 0;
  private stream?: Duplex;
  private projection?: StatusProjection;
  private error?: Error;
  projectionPeakBytes = 0;
  constructor(private receive: (value: Record<string, any>) => void, private claim: (requestId: string) => boolean = () => false) {}
  async feed(data: Buffer) {
    let offset = 0;
    while (offset < data.length) {
      if (!this.remaining) {
        const size = Math.min(4 - this.headerBytes, data.length - offset);
        data.copy(this.header, this.headerBytes, offset, offset + size); this.headerBytes += size; offset += size;
        if (this.headerBytes < 4) continue;
        this.remaining = this.header.readUInt32LE(); this.headerBytes = 0;
        if (!this.remaining || this.remaining > 64 * 1024 * 1024) throw new Error(`frame-budget:${this.remaining}`);
        this.projection = new StatusProjection(this.claim); this.error = undefined;
        this.stream = parser.asStream({ packValues: false, packKeys: true, streamKeys: false, writableObjectMode: false, readableObjectMode: true });
        this.stream.on('error', error => { this.error = error; });
        this.stream.on('data', token => { try { this.projection!.token(token); } catch (error) { this.stream!.destroy(error as Error); } });
      }
      const size = Math.min(this.remaining, data.length - offset, 64 * 1024);
      await new Promise<void>((resolve, reject) => this.stream!.write(data.subarray(offset, offset + size), error => error ? reject(error) : resolve()));
      if (this.error) throw this.error;
      offset += size; this.remaining -= size;
      if (!this.remaining) {
        await new Promise<void>((resolve, reject) => { this.stream!.once('end', resolve); this.stream!.once('error', reject); this.stream!.end(); });
        this.projectionPeakBytes = Math.max(this.projectionPeakBytes, this.projection!.retainedBytes);
        const change = this.projection!.value?.params?.change;
        if (Array.isArray(change?.patches)) {
          change.patches = change.patches.filter((p: any) => Array.isArray(p.path) && statePath(p.path));
          if (change.patches.some((p: any) => p.op !== 'remove' && !Object.hasOwn(p, 'value'))) change.type = 'incomplete';
        }
        this.receive(this.projection!.value); this.stream = undefined; this.projection = undefined;
      }
    }
  }
}
