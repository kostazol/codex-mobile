// Test-only upstream Codex substitute. It owns no HTTP API/auth/journal/file store.
// The actual API host and all business operations in this run are C#.
import { createInterface } from 'node:readline';
import { writeFile } from 'node:fs/promises';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
// Node loads this fixture source even when cached Android assets skip tsc.
import { StorageRecoverySource } from './storage-recovery-source.ts';
import { revision, HttpError } from '../dist/legacy/services/bff/domain.js';
const directory=path.resolve(process.env.CODEX_MOBILE_STATE || '');
if(!directory.startsWith(path.resolve('.local')+path.sep)||!path.basename(directory).startsWith('ui-bff-')) throw Error('Use a runner-owned acceptance state.');
const lazy=process.env.CODEX_MOBILE_FIXTURE_LAZY==='1', confirmation=process.env.CODEX_MOBILE_FIXTURE_CONFIRMATION==='1';
const source=new StorageRecoverySource(true,lazy,confirmation);
// The signed upgrade handoff keeps the original synthetic account identity.
if(process.env.CODEX_MOBILE_FIXTURE_SIGNED_UPGRADE!=='1')source.epoch += ':' + randomUUID();
const waiting=new Map(); let callbackId=0;
const recoverable=new Map(), queuedInputs=new Map();
const emit=value=>process.stdout.write(JSON.stringify(value)+'\n');
function nativeCheckpoint(requestId,name,value){const id=++callbackId;return new Promise((resolve,reject)=>{waiting.set(id,{resolve,reject});emit({callbackId:id,requestId,name,value:value??null});});}
async function invoke(method,a,requestId){
 const checkpoint=(name,value)=>nativeCheckpoint(requestId,name,value);
 switch(method){
  case 'configuration': return {epoch:source.epoch,capabilities:{...source.capabilities,messageQueue:true}};
  case 'probe-delay': await new Promise(resolve=>setTimeout(resolve,Math.min(1000,Math.max(0,a.delayMs))));await checkpoint('dispatch');return null;
  case 'list': {const result=await source.list(a.cursor??undefined,a.filter);const data={schemaVersion:1,...result,activityCoverage:'complete'};return {...data,nextCursor:data.nextCursor??null,revision:revision(data),observedAt:Date.now()};}
  case 'search': {
   const query = a.query.trim().toLowerCase();
   const prefix = 'search:' + revision([source.epoch, a.deviceId, a.filter, query]) + ':';
   const position = a.cursor == null ? 0 : source.cursor(a.cursor, prefix);
   const rows = source.threads.filter(row =>
    (a.filter.projectless ? row.projectId === null : !a.filter.projectId || row.projectId === a.filter.projectId) &&
    [row.title, row.project].some(label => label?.toLowerCase().includes(query)));
   const recent = rows.slice(position, position + 10);
   const nextCursor = position + 10 < rows.length ? prefix + (position + 10) : null;
   const page = { schemaVersion: 1, priority: [], recent, nextCursor, activityCoverage: 'complete',
    searchCoverage: nextCursor ? 'partial' : 'complete' };
   return { ...page, revision: revision(page), observedAt: Date.now() };
  }
  case 'projects': return source.projects(a.cursor??undefined,a.query);
  case 'history': return source.history(a.id,a.cursor??undefined);
  case 'events': return source.events(a.id,a.turnId,a.cursor??undefined);
  case 'activity': return {goalKnown:false,goal:null,...await source.activity(a.id)};
  case 'activityDetail': return source.activityDetail(a.id,a.turnId,a.itemId);
  case 'subagents': return source.subagents(a.id,a.cursor??undefined);
  case 'questions': return source.questions(a.id);
  case 'answer': return source.answer(a.id,a.request,()=>checkpoint('dispatch'));
  case 'composer': {const options=await source.composer(a.id);return {pluginsAvailable:true,pluginsUnavailableReason:null,speed:{known:false,selectedTier:null},permissions:{known:false,current:null,available:[],canSelect:false,unavailableReason:'Permission settings are inherited from the PC.'},...options};}
  case 'newComposer': {
   const { models, modes, plugins } = await source.composer('chat-01');
   return { models, modes, plugins, pluginsAvailable: true, pluginsUnavailableReason: null,
    speed: { known: false, selectedTier: null },
    permissions: { known: true, current: null, available: ['read-only'], canSelect: true, unavailableReason: null },
    selectedModel: null, selectedEffort: null, selectedMode: 'default', canSend: true, canStop: false, unavailableReason: null };
  }
  case 'status': return source.sessionStatus(a.id);
  case 'transcribe': return 'Synthetic dictated text.';
  case 'queueReady': return source.queueReady(a.id);
  case 'queue': return source.readSharedQueue(a.id);
  case 'enqueue': queuedInputs.set(a.message.operationId,structuredClone(a));await checkpoint('dispatch');return source.enqueueShared(a.id,a.message,a.files,a.epoch);
  case 'send': await checkpoint('dispatch');return source.send(a.id,a.message,a.files);
  case 'stop': await checkpoint('dispatch');await source.stop(a.id);return null;
  case 'mutateQueue': await checkpoint('dispatch');await source.mutateShared(a.id,a.request,a.epoch);return null;
  case 'claimQueue': {
   const page=await source.readSharedQueue(a.id),item=page.items.find(x=>x.id===a.itemId);if(!item)throw Object.assign(Error('Queued input disappeared.'),{status:409,code:'queue_item_unavailable'});
   recoverable.set(item.id,structuredClone(item));
   await source.sendSharedNow(a.id,a.itemId,a.epoch,{reserve:async value=>{await checkpoint('reserve',value);await checkpoint('dispatch');},claimed:value=>checkpoint('claimed',value),replacing:value=>checkpoint('replacing',value)});return null;
  }
  case 'recoverQueue': {const row=recoverable.get(a.original.id);if(!row)throw Object.assign(Error('Original queued input unavailable.'),{status:409,code:'queue_original_unavailable'});await checkpoint('dispatch');if(a.immediate)await source.send(a.id,row.message,queuedInputs.get(row.message.operationId)?.files||[]);else await source.restoreSharedRow(a.id,row,a.epoch);return null;}
  case 'threadName': return source.threadName(a.id);
  case 'rename': await source.renameThread(a.id,a.request,a.epoch,()=>checkpoint('dispatch'));return null;
  case 'create': return source.createThread(a.request,a.epoch,()=>checkpoint('dispatch'));
  case 'branch': return source.branchThread(a.id,a.request,a.epoch,{dispatch:()=>checkpoint('dispatch'),created:value=>checkpoint('created',value)},a.known??undefined);
  case 'media': {const value=await source.historicalAttachment(a.id,a.turnId,a.itemId,a.attachmentId);return value.attachment;}
  case 'evidence': {const page=await source.readSharedQueue(a.id);if(a.originals.some(x=>page.items.some(item=>item.id===x.id)))return 'queued';if(a.originals.some(x=>source.sent.some(item=>item.id===a.id&&item.input.operationId===x.clientUserMessageId)))return 'delivered';return 'absent';}
  default: throw Object.assign(Error('Unknown synthetic source method.'),{status:400,code:'fixture_method'});
 }
}
const input=createInterface({input:process.stdin,crlfDelay:Infinity});
input.on('line',line=>{
 let request;try{request=JSON.parse(line);}catch{process.exitCode=2;input.close();return;}
 if(request.callbackId){const owner=waiting.get(request.callbackId);if(!owner)return;waiting.delete(request.callbackId);if(request.error)owner.reject(Object.assign(Error('Fixture checkpoint refused.'),request.error));else owner.resolve();return;}
 void (async()=>{try{const result=await invoke(request.method,request.arguments,request.id);await writeFile(path.join(directory,'source-fixture-evidence.json'),JSON.stringify({runtime:'synthetic-node-reference',httpApi:false,lastMethod:request.method,historyReads:source.historyCalls.length,sent:source.sent.length}));emit({id:request.id,result:result??null});}catch(error){emit({id:request.id,error:{status:error.status||500,code:error.code||'fixture_failed',message:error instanceof HttpError?error.message:'Synthetic source operation failed.',retryable:!!error.retryable}});}})();
});
input.on('close',()=>{for(const owner of waiting.values())owner.reject(Error('Fixture input closed.'));waiting.clear();void source.close();});
