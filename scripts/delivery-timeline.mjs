import {readFile,writeFile,mkdir} from 'node:fs/promises';import path from 'node:path';import {randomUUID} from 'node:crypto';import {hash,stable} from './impact-util.mjs';import {safeImpactDirectory} from './impact-proof.mjs';import {assertReleasePath} from './release-paths.mjs';
const ensure=(ok,message)=>{if(!ok)throw Error(message);};
const inside=(root,value)=>{const target=path.resolve(root,value),relative=path.relative(root,target);ensure(relative&&relative!=='..'&&!relative.startsWith('..'+path.sep)&&!path.isAbsolute(relative),'Delivery evidence escaped workspace');return target;};
const artifactTargets=['apk','bridge','macos'];
const validTargets=targets=>Array.isArray(targets)&&targets.length>0&&new Set(targets).size===targets.length&&targets.every(x=>artifactTargets.includes(x)||x==='source'||x==='server');
const folder=async root=>{const d=path.join(await safeImpactDirectory(root),'requests');await mkdir(d,{recursive:true});return d;};
async function save(root,r,{activate=false}={}){const dir=await folder(root);await writeFile(path.join(dir,r.id+'.json'),stable(r));if(activate)await writeFile(path.join(dir,'active.json'),stable({id:r.id}));return r;}
export async function readDeliveryRequest(root,id){const dir=await folder(root);if(!id)try{id=JSON.parse(await readFile(path.join(dir,'active.json'),'utf8')).id;}catch(e){if(e.code==='ENOENT')return null;throw e;}ensure(/^[a-f0-9-]{36}$/.test(id),'Invalid delivery request ID');return JSON.parse(await readFile(path.join(dir,id+'.json'),'utf8'));}
export async function requireActiveDeliveryRequest(root,expected){
 const current=await readDeliveryRequest(root);
 ensure(current?.id===expected?.id&&stable(current?.targets)===stable(expected?.targets)&&
  stable(current?.candidate)===stable(expected?.candidate)&&current?.readyAt===expected?.readyAt,
  'Delivery plan differs from the active request; run deliver prepare for the active request');
 return current;
}
export async function beginDeliveryRequest(root,{targets=['apk'],requestedAt,now=Date.now(),newRequest=false,basis,expectedActive}={}){
 ensure(validTargets(targets),'Invalid delivery targets');targets=[...targets].sort();
 const existing=expectedActive===undefined?await readDeliveryRequest(root):await requireActiveDeliveryRequest(root,expectedActive);
 if(existing&&!existing.readyAt&&!newRequest){ensure(stable(existing.targets)===stable(targets),'Active request has different targets; resume it or explicitly start a new request');return existing;}
 const at=requestedAt?Date.parse(requestedAt):now;ensure(Number.isFinite(at)&&at<=now+5000,'Invalid request time');
 await requireActiveDeliveryRequest(root,existing);
 return save(root,{schema:1,kind:'delivery-request',id:randomUUID(),targets,requestedAt:new Date(at).toISOString(),startBasis:basis??(requestedAt?'owner-message':'agent-observed-request'),candidate:null,completions:{},events:[{type:'requested',at:new Date(now).toISOString()}],readyAt:null},{activate:true});
}
export async function bindDeliveryCandidate(root,candidate,{requestId,targets,expectedActive}={}) {
 let r=expectedActive===undefined?await readDeliveryRequest(root):await requireActiveDeliveryRequest(root,expectedActive);
 ensure(!requestId||r?.id===requestId,'Delivery candidate differs from the active request');
 if(!r||r.readyAt)r=await beginDeliveryRequest(root,{targets:targets??[candidate.apkSha256?'apk':'source'],basis:'prepare-fallback',expectedActive:r});
 const before={...r};
 if(r.candidate&&stable(r.candidate)!==stable(candidate)){
  const {notesSha256:previousNotes,...previousAssets}=r.candidate;
  const {notesSha256:nextNotes,...nextAssets}=candidate;
  if(previousNotes!==nextNotes&&stable(previousAssets)===stable(nextAssets)){
   // A release description change invalidates publication, not an already
   // verified activation or source commit with identical source/asset bytes.
   for(const target of artifactTargets)delete r.completions[target];
  }else r.completions={};
  r.readyAt=null;
 }
 r.candidate=candidate;
 r.events.push({type:'candidate-bound',at:new Date().toISOString(),source:candidate.source,apkSha256:candidate.apkSha256??null,
  ...(candidate.bridgeSha256?{bridgeSha256:candidate.bridgeSha256}:{}),...(candidate.macosSha256?{macosSha256:candidate.macosSha256}:{}),
  ...(candidate.notesSha256?{notesSha256:candidate.notesSha256}:{})});
 await requireActiveDeliveryRequest(root,before);
 return save(root,r);
}
export async function recordDeliveryEvent(root,event,requestId){const r=await readDeliveryRequest(root,requestId);if(!r||r.readyAt)return;r.events.push({...event,at:new Date().toISOString()});await save(root,r);}
export function deliveryTiming(r,now=Date.now()){const end=r.readyAt?Date.parse(r.readyAt):now,elapsedMs=Math.max(0,end-Date.parse(r.requestedAt));return {requestId:r.id,requestedAt:r.requestedAt,startBasis:r.startBasis,readyAt:r.readyAt,elapsedMs,requestToReadyMs:r.readyAt&&r.startBasis!=='prepare-fallback'?elapsedMs:null,prepareFallbackToReadyMs:r.readyAt&&r.startBasis==='prepare-fallback'?elapsedMs:null,pendingTargets:r.targets.filter(x=>!r.completions[x]),deliveryCommandMs:r.completions.apk?.deliveryCommandMs??r.completions.bridge?.deliveryCommandMs??r.completions.macos?.deliveryCommandMs??r.completions.source?.deliveryCommandMs??r.events.findLast(x=>x.type==='published-readback')?.deliveryCommandMs??null};}
function requirePublicationNotes(candidate,target,result) {
 if(artifactTargets.includes(target)&&candidate.notesSha256)
  ensure(result.notesSha256===candidate.notesSha256,'Release description readback differs from frozen notes');
}
export async function completeDeliveryTarget(root,id,target,result,{now=Date.now()}={}){
 const r=await readDeliveryRequest(root,id);
 ensure(r?.candidate&&r.targets.includes(target),'Unexpected delivery target');
 ensure(result.passed===true&&result.source===r.candidate.source,'Target readback does not match frozen source');
 ensure(result.finishedAt&&Date.parse(result.finishedAt)>=Date.parse(r.requestedAt)&&Date.parse(result.finishedAt)<=now+5000,'Stale or future target readback');
 if(target==='apk')ensure(result.apkSha256===r.candidate.apkSha256,'APK target differs from frozen bytes');
 if(target==='bridge')ensure(/^[a-f0-9]{64}$/.test(result.bridgeSha256??'')&&result.bridgeSha256===r.candidate.bridgeSha256,'Bridge target differs from frozen bytes');
 if(target==='macos')ensure(/^[a-f0-9]{64}$/.test(result.macosSha256??'')&&result.macosSha256===r.candidate.macosSha256,'macOS target differs from frozen bytes');
 requirePublicationNotes(r.candidate,target,result);
 if(r.readyAt)return deliveryTiming(r,now);
 r.completions[target]={...result,recordedAt:new Date(now).toISOString()};
 r.events.push({type:'target-ready',target,at:new Date(now).toISOString()});
 if(r.targets.every(x=>r.completions[x]))r.readyAt=new Date(now).toISOString();
 await save(root,r);
 return deliveryTiming(r,now);
}
/** Keep publication evidence separate from installed server activation. */
export async function recordPublishedDelivery(root,id,target,result){
 const r=await readDeliveryRequest(root,id);ensure(r?.candidate&&result.passed===true&&result.source===r.candidate.source,'Published source does not match request');
 if(r.targets.includes(target))return completeDeliveryTarget(root,id,target,result);
 requirePublicationNotes(r.candidate,target,result);
 await recordDeliveryEvent(root,{type:'published-readback',target,source:result.source,deliveryCommandMs:result.deliveryCommandMs},id);return deliveryTiming(await readDeliveryRequest(root,id));
}
/** A server readback must bind the actual activation to an immutable prepared package. */
export async function recordServerDelivery(root,id,evidenceFile,{now=Date.now()}={}){
 const r=await readDeliveryRequest(root,id);ensure(r?.targets.includes('server'),'No server target in delivery request');
 async function evidence(ref,label){ensure(ref?.file&&/^[a-f0-9]{64}$/.test(ref.sha256),'Missing '+label+' proof');const file=inside(root,ref.file);await assertReleasePath(file,[path.join(root,'.local/bff')]);const bytes=await readFile(file);ensure(hash(bytes)===ref.sha256,label+' proof differs');return {file,value:JSON.parse(bytes)};}
 const file=inside(root,evidenceFile);await assertReleasePath(file,[path.join(root,'.local/bff')]);const bytes=await readFile(file),e=JSON.parse(bytes);
 ensure(e.schema===1&&e.kind==='server-delivery-readback'&&e.requestId===r.id&&e.passed===true&&e.permanentPairingPreserved===true,'Invalid server readback');
 ensure(e.checks?.health===200&&e.checks?.unauthenticatedSession===401&&e.checks?.internalEndpoint===404,'Missing server endpoint readback');
 const {file:activationFile,value:a}=await evidence(e.activation,'Activation'),{value:p}=await evidence(e.plan,'Prepared plan');
 ensure(a.passed===true&&a.applied===true&&a.rolledBack===false&&Date.parse(a.completedAtUtc)>=Date.parse(r.requestedAt)&&Date.parse(a.completedAtUtc)<=Date.parse(e.checkedAt),'Activation proof differs or predates this request');
 ensure(p.schema===1&&p.id&&a.id===p.id&&a.descriptor?.planId===p.id&&p.production&&stable(a.descriptor)===stable(p.production),'Activation does not bind prepared plan');
 ensure(/^[a-f0-9]{64}$/.test(r.candidate?.sourceSha256)&&p.sourceSha256===r.candidate.sourceSha256&&(!p.source||p.source===e.source),'Prepared package source differs from accepted candidate');
 const release=inside(root,p.release);ensure(path.relative(path.join(release,'activation.json'),activationFile)==='','Activation path differs from package');
 ensure(Array.isArray(p.files)&&p.files.length>0,'Missing prepared package manifest');
 for(const row of p.files){const name=row.path??row.file??row.name;ensure(typeof name==='string'&&name&&!path.isAbsolute(name)&&!name.split(/[\\/]/).includes('..')&&/^[a-f0-9]{64}$/.test(row.sha256),'Invalid prepared package manifest');const packaged=inside(release,name);await assertReleasePath(packaged,[path.join(root,'.local/bff')]);ensure(hash(await readFile(packaged))===row.sha256,'Prepared package files changed');}
 return completeDeliveryTarget(root,r.id,'server',{passed:true,source:e.source,finishedAt:e.checkedAt,evidence:{file:path.relative(root,file).replaceAll('\\','/'),sha256:hash(bytes)},activation:e.activation,plan:e.plan},{now});
}
