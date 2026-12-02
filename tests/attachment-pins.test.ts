import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtemp,rm,access,readFile} from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import {randomUUID} from 'node:crypto';
import {AttachmentStore} from '#legacy-bff/composer';

async function fixture() {
  const prefix=path.join(os.tmpdir(),'codex-mobile-pin-'), dir=await mkdtemp(prefix); let clock=1000;
  let store=new AttachmentStore(dir,()=>clock);
  const attachment=await store.upload('scope-a',{operationId:randomUUID(),name:'fixture.txt',mimeType:'text/plain',dataBase64:Buffer.from('Synthetic retained attachment').toString('base64')});
  const [file]=await store.resolve('scope-a',[attachment.id]);
  return {get store(){return store},id:attachment.id,file:file!.path,dir,expire(){clock+=86400001},restart(){store=new AttachmentStore(dir,()=>clock)},async close(){assert.ok(path.resolve(dir).startsWith(path.resolve(prefix)));await rm(dir,{recursive:true,force:true})}};
}
test('pending native enqueue retains upload beyond TTL and backend restart',async()=>{
 const f=await fixture();try{await f.store.pin('scope-a',[f.id],'thread-a','client-a');f.restart();f.expire();await f.store.expire();await access(f.file);
 await f.store.reconcilePins(async()=>({clientUserMessageIds:[],safeToRelease:true}));await f.store.expire();await access(f.file);
 await f.store.unpin('scope-a','thread-a','client-a');await f.store.expire();await assert.rejects(access(f.file));}finally{await f.close()}
});
test('queued and executing source work retains files until confirmed idle absence',async()=>{
 const f=await fixture();try{await f.store.pin('scope-a',[f.id],'thread-a','client-a');await f.store.confirmPin('scope-a','thread-a','client-a');f.expire();
 await f.store.reconcilePins(async()=>({clientUserMessageIds:['client-a'],safeToRelease:true}));await f.store.expire();await access(f.file);
 await f.store.reconcilePins(async()=>({clientUserMessageIds:[],safeToRelease:false}));await f.store.expire();await access(f.file);
 await f.store.reconcilePins(async()=>{throw Error('Source unavailable')});await f.store.expire();await access(f.file);
 await f.store.reconcilePins(async()=>({clientUserMessageIds:[],safeToRelease:true}));await f.store.expire();await assert.rejects(access(f.file));}finally{await f.close()}
});
test('source observation can confirm an uncertain enqueue without replaying it',async()=>{
 const f=await fixture();try{await f.store.pin('scope-a',[f.id],'thread-a','client-a');f.expire();
 await f.store.reconcilePins(async()=>({clientUserMessageIds:['client-a'],safeToRelease:false}));f.restart();await f.store.expire();await access(f.file);
 await f.store.reconcilePins(async()=>({clientUserMessageIds:[],safeToRelease:true}));await f.store.expire();await assert.rejects(access(f.file));}finally{await f.close()}
});
test('multiple queue references and account boundaries retain independent pin ownership',async()=>{
 const f=await fixture();try{await f.store.pin('scope-a',[f.id],'thread-a','client-a');await f.store.pin('scope-a',[f.id],'thread-b','client-b');await f.store.confirmPin('scope-a','thread-a','client-a');await f.store.confirmPin('scope-a','thread-b','client-b');f.expire();
 await assert.rejects(f.store.pin('scope-b',[f.id],'thread-a','client-c'));
 await f.store.unpin('scope-b','thread-b','client-b');await f.store.reconcilePins(async(_scope,thread)=>({clientUserMessageIds:thread==='thread-b'?['client-b']:[],safeToRelease:true}));await f.store.expire();await access(f.file);
 await f.store.unpin('scope-a','thread-b','client-b');await f.store.expire();await assert.rejects(access(f.file));}finally{await f.close()}
});
test('a concurrent newly pinned submission is not removed by an older source observation',async()=>{
 const f=await fixture();try{await f.store.pin('scope-a',[f.id],'thread-a','client-a');await f.store.confirmPin('scope-a','thread-a','client-a');
 let release!:()=>void, observed!:()=>void;const blocked=new Promise<void>(r=>release=r), started=new Promise<void>(r=>observed=r);
 const work=f.store.reconcilePins(async()=>{observed();await blocked;return {clientUserMessageIds:[],safeToRelease:true}});await started;
 await f.store.pin('scope-a',[f.id],'thread-a','client-b');await f.store.confirmPin('scope-a','thread-a','client-b');release();await work;f.expire();await f.store.expire();await access(f.file);
 await f.store.unpin('scope-a','thread-a','client-b');await f.store.expire();await assert.rejects(access(f.file));}finally{await f.close()}
});
test('pin metadata is bounded and idempotent per file and submission',async()=>{
 const f=await fixture();try{for(let i=0;i<32;i++)await f.store.pin('scope-a',[f.id],'thread-a',`client-${i}`);await f.store.pin('scope-a',[f.id],'thread-a','client-0');await assert.rejects(f.store.pin('scope-a',[f.id],'thread-a','client-overflow'));
 const persisted=JSON.parse(await readFile(path.join(f.dir,'uploads.json'),'utf8'));assert.equal(Object.values<any>(persisted.entries)[0].pins.length,32);}finally{await f.close()}
});
test('explicit recovery re-arms the same native client identity against an older idle probe',async()=>{
 const f=await fixture();try{await f.store.pin('scope-a',[f.id],'thread-a','client-a');await f.store.confirmPin('scope-a','thread-a','client-a');
 let release!:()=>void,observed!:()=>void;const blocked=new Promise<void>(r=>release=r),started=new Promise<void>(r=>observed=r);
 const work=f.store.reconcilePins(async()=>{observed();await blocked;return {clientUserMessageIds:[],safeToRelease:true}});await started;
 await f.store.pin('scope-a',[f.id],'thread-a','client-a');await f.store.confirmPin('scope-a','thread-a','client-a');release();await work;f.expire();await f.store.expire();await access(f.file);
 }finally{await f.close()}
});
test('late acknowledgement or refusal cannot release a newer recovery reservation',async()=>{
 const f=await fixture();try{const first=await f.store.pin('scope-a',[f.id],'thread-a','client-a');const recovery=await f.store.rearmPins('scope-a','thread-a','client-a');assert.notEqual(first,recovery);
 await f.store.confirmPin('scope-a','thread-a','client-a',first);await f.store.unpin('scope-a','thread-a','client-a',first);f.expire();
 await f.store.reconcilePins(async()=>({clientUserMessageIds:[],safeToRelease:true}));await f.store.expire();await access(f.file);
 await f.store.confirmPin('scope-a','thread-a','client-a',recovery);await f.store.reconcilePins(async()=>({clientUserMessageIds:[],safeToRelease:true}));await f.store.expire();await assert.rejects(access(f.file));}finally{await f.close()}
});
