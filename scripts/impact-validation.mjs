import {readDeliveryRequest,recordDeliveryEvent} from './delivery-timeline.mjs';
import {closeSync,openSync,readFileSync,unlinkSync,writeFileSync} from 'node:fs';
import {readFile,writeFile,mkdir,open,unlink} from 'node:fs/promises';
import path from 'node:path';import {randomUUID} from 'node:crypto';
import {createImpactPlan} from './impact-plan.mjs';
import {hash,stable} from './impact-util.mjs';
import {impactDirectory,safeImpactDirectory,archiveProof,validateProof,readJson} from './impact-proof.mjs';
import {impactStages,stageExecutionKey,parallelPeer} from './impact-stages.mjs';
import {compileInputs,executionSchema} from './impact-inputs.mjs';
import {collectImpactStage,collectorIdentity} from './impact-collect.mjs';
import {executeImpactStage} from './impact-executor.mjs';
import {canShareNativeEmulator,createSharedNativeEmulator} from './impact-executors/native.mjs';
import {buildCacheMatches,requirePreparedImpactApk,restoreBuildCache} from './impact-build.mjs';
import {stageIndex,retainedBytes,requireCurrentIndex} from './impact-retained.mjs';
import {assertReleasePath} from './release-paths.mjs';
import {distributionPaths,inspectDistributionApk} from './distribution.mjs';
import {ensureSigningKey,requireCachedGradleDistribution} from './impact-command.mjs';
import {ensureFixtureAssets} from './impact-fixtures.mjs';
import {removeImpactAcceptanceHost} from './impact-acceptance-host.mjs';
import {environment} from './bootstrap.mjs';
export {impactStages,stageExecutionKey} from './impact-stages.mjs';
export {nativeSelection} from './impact-selectors.mjs';
export {requireSelectedJvm} from './impact-collect.mjs';
export {buildCacheMatches,requirePreparedImpactApk} from './impact-build.mjs';
export {executeImpactStage as runImpactStage} from './impact-executor.mjs';
const json=file=>readJson(file);

async function offlineWorkerEnvironment(root,runDir,checkGradle) {
 if(checkGradle)await requireCachedGradleDistribution(root,(await environment()).GRADLE_USER_HOME);
 const localFeed=path.join(runDir,'offline-nuget-feed'),config=path.join(runDir,'offline-nuget.config');
 await mkdir(localFeed);
 await writeFile(config,'<configuration><packageSources><clear /></packageSources></configuration>\n',{flag:'wx'});
 return {CODEX_MOBILE_OFFLINE_VALIDATION:'1',RestoreConfigFile:config,RestoreSources:localFeed,
  RestoreAdditionalProjectSources:'',RestoreIgnoreFailedSources:'false'};
}

function bindPerformanceCohorts(stage,proofs){
 if(stage.kind!=='performance-check')return;
 const before=proofs.find(proof=>proof.stage==='performance-before');
 const measure=proofs.find(proof=>proof.stage==='performance-measure');
 if(!before||!measure)throw Error('Missing original controlled performance cohorts');
 stage.performanceExecutionIds={before:before.reference.id,measure:measure.reference.id};
 return {before,measure};
}
async function rawProof(root,reference,stage){
 const verifiedText=new Map();
 const proof=await validateProof(root,reference,{stage:stage.id,key:stage.key,verifiedText});
 if(proof.executionSchema!==executionSchema||proof.phase!=='raw-exit'||proof.processExitCode!==0)throw Error('Old or incomplete raw execution');
 return {proof,verifiedText};
}
async function writeBuild(root,stage,reference,proof,collection){await writeFile(path.join(await safeImpactDirectory(root),'build.json'),stable({schema:2,compileInputs:proof.compileInputs,apkSha256:collection.distribution.sha256,testsSha256:proof.instrumentationApkSha256,key:stage.key,execution:reference}));}

async function reuseStage(root, stage, stamp, collect, collector, options, preview=false) {
 if (options.force) return {reason:'explicit-recheck'};
 let reference, checked, previousSections, latest=false;
 try {
  const index=await json(stageIndex(path.dirname(stamp),stage)).catch(error=>{
   if(error.code==='ENOENT'){latest=true;return json(stamp);}
   throw error;
  });
  reference=index.reference??index;
  previousSections=index.sections;
  checked=await rawProof(root,reference,stage);
  if(index.collectionRejectedBy===collector)return {reason:'collector-rejected'};
 } catch(error) {
  if(!reference&&error.code==='ENOENT')return {reason:'no-evidence'};
  if(latest&&error.code==='INPUTS_CHANGED'){
   const changed=previousSections?Object.keys(stage.sections).filter(key=>stage.sections[key]!==previousSections[key]):undefined;
   return {reason:'inputs-changed',changed};
  }
  return {reason:'invalid-evidence'};
 }
 const {proof,verifiedText}=checked;
 let restored=false;
 if(stage.kind==='build'&&!await buildCacheMatches(root,proof)){
  // Only an absent output can be recovered. The normal builder owns stale
  // outputs after a different input set was compiled.
  if(!await restoreBuildCache(root,proof,{preview}))return {reason:'apk-bytes-changed'};
  if(preview)return {reason:'archived-pair',restore:true};
  restored=true;
 }
 try {
  const collection=await collect(root,stage,proof,{...options,verifiedText});
  return {reason:restored?'archived-pair':'matching-evidence',cached:{reference,proof,collection}};
 }
 catch(error){
  if(stage.kind==='security'){
   const output=proof.outputs.find(x=>path.posix.basename(x.original)==='security.json');
   let until;
   try{until=Date.parse(JSON.parse(verifiedText.get(output.file)).validUntil);}catch{}
   return {reason:until<=Date.now()?'security-expired':'security-invalid'};
  }
  if(!preview)await saveStageIndex(stamp,stage,{schema:2,reference,collectionRejectedBy:collector});
  throw error;
 }
}
async function saveStageIndex(stamp,stage,index){
 const bytes=stable({...index,sections:stage.sections});
 await writeFile(stageIndex(path.dirname(stamp),stage),bytes);
 await writeFile(stamp,bytes);
}

async function preserveStageFailure(root, runDir, plan, entry, error) {
 if (entry.startedAt===undefined) return;
 const files=[...(error.outputs??[])];
 try {
  if(!files.length){
   const log=path.join(runDir,entry.stage.id+'.log');
   await readFile(log);
   files.push(path.relative(root,log).replaceAll('\\','/'));
  }
  error.rawFailure=await archiveProof(root,{stage:entry.stage.id,key:entry.stage.key,passed:false,executionSchema,phase:'failed-exit',producer:plan.producer,sourceSha256:plan.sourceSha256,elapsedMs:entry.finishedAt-entry.startedAt},files);
 } catch { /* A failure without usable raw output still fails the attempt. */ }
}

/** Save successful execution BEFORE collection, so collector repairs reuse raw bytes. */
export async function runImpactValidation(root,plan,options={}) {
 const functionalOnly=Boolean(options.functionalOnly||options.offline);
 const directory=await safeImpactDirectory(root),lockFile=path.join(root,'.local/validation-runner.lock');let lock;
 try{lock=await open(lockFile,'wx');}catch(e){if(e.code==='EEXIST')throw Error('Another validation runner is active');throw e;}
 const startedAt=new Date().toISOString(),attempt=randomUUID(),runDir=path.join(directory,'runs',attempt);let currentStage,batchFailures;
 const interruption=new AbortController();
 const stop=signal=>interruption.abort(Error('Validation interrupted by '+signal));
 const requireRunning=()=>interruption.signal.throwIfAborted();
 let sharedNativeEmulator;
 async function closeSharedNativeEmulator() {
  const emulator=sharedNativeEmulator;
  sharedNativeEmulator=undefined;
  await emulator?.close();
 }
 process.on('SIGINT',stop);
 process.on('SIGTERM',stop);
 try{
  await lock.writeFile(String(process.pid));
  const byInput=path.join(directory,'by-input');
  await assertReleasePath(byInput,[path.join(root,'.local/bff')]);
  await mkdir(byInput,{recursive:true});
  if((await createImpactPlan(root,{base:plan.base,modules:plan.requested})).id!==plan.id)throw Error('Impact plan changed before execution');
  await mkdir(runDir,{recursive:true});
  options.onAttempt?.(attempt);
  const workerEnvironment=options.offline?await offlineWorkerEnvironment(root,runDir,plan.targets.client&&!options.executeStage):undefined;
  await writeFile(path.join(directory,'plan.json'),stable(plan));
  await writeFile(path.join(directory,'execution.json'),stable({schema:2,passed:false,state:'running',planId:plan.id,startedAt,attempt}));await writeFile(path.join(directory,'admission.json'),stable({schema:2,passed:false,state:'running',planId:plan.id}));
  const fixturesPrepared=plan.targets.client&&!options.executeStage;
  if(fixturesPrepared){await ensureSigningKey(root);await ensureFixtureAssets(root,path.join(runDir,'fixture-assets.log'));}
  const request=await readDeliveryRequest(root);await recordDeliveryEvent(root,{type:'validation-started',attempt,planId:plan.id},request?.id);
  const stages=await impactStages(root,plan,options),references=[],pending=[],actions=[],collector=options.collectorIdentity??await collectorIdentity(root),collect=options.collectStage??collectImpactStage;
  const worker=options.executeStage??executeImpactStage;
  let nodePrepared=false;
  const shareNativeProfiles=!options.ci&&!options.upgradeFrom&&!options.executeStage;
  for(let index=0;index<stages.length;index++){
   requireRunning();
   const batch=[stages[index]];
   const first=batch[0];
   const sharedProfile=shareNativeProfiles&&canShareNativeEmulator(first);
   if(!sharedProfile)await closeSharedNativeEmulator();
   else if(!sharedNativeEmulator&&stages[index+1]&&canShareNativeEmulator(stages[index+1])){
    sharedNativeEmulator=createSharedNativeEmulator(root,runDir,{signal:interruption.signal});
   }
   if(parallelPeer(first,stages[index+1],options))batch.push(stages[++index]);
   const entries=[];
   for(const stage of batch){
    currentStage=stage;
    if(stage.kind==='manual'||stage.kind==='security'&&functionalOnly||stage.kind==='live'&&options.offline){pending.push(stage.id);continue;}
    const performanceProofs=bindPerformanceCohorts(stage,references);
    stage.key=await stageExecutionKey(root,stage);
    const stamp=path.join(directory,stage.id+'-last.json');
    await assertReleasePath(stageIndex(directory,stage),[path.join(root,'.local/bff')]);
    entries.push({stage,stamp,performanceProofs,...await reuseStage(root,stage,stamp,collect,collector,options)});
   }
   // Recreate selected TS outputs once, only on the first Node cache miss,
   // before starting any peer that could also read the compiled tooling.
   const nodeMiss=entries.find(entry=>entry.stage.kind==='node'&&!entry.cached);
   if(nodeMiss&&!options.executeStage&&!nodePrepared){
    currentStage=nodeMiss.stage;
    const {prepareNodeAttempt}=await import('./impact-executors/node.mjs');
    await prepareNodeAttempt(root,plan.checks.node);
    nodePrepared=true;
   }
   // Even when one worker fails, drain the other before archiving and releasing
   // the attempt. The parent alone writes proof objects, stamps and receipts.
   const results=await Promise.allSettled(entries.map(async entry=>{
    if(entry.cached) return;
    requireRunning();
    for(const file of [entry.stamp,stageIndex(directory,entry.stage)])
     await unlink(file).catch(error=>{if(error.code!=='ENOENT')throw error;});
    requireRunning();
    console.log(['RUN',entry.stage.id,entry.reason,...entry.changed??[]].join(' '));
    entry.startedAt=Date.now();
    try { return await worker(root,plan,entry.stage,runDir,{...options,fixturesPrepared,nodePrepared,workerEnvironment,performanceProofs:entry.performanceProofs,sharedNativeEmulator}); }
    finally { entry.finishedAt=Date.now(); }
   }));
   const failures=[];
   for(const [position,entry] of entries.entries()){
    const {stage,stamp,cached}=entry, outcome=results[position];
    currentStage=stage;
    try {
     if(outcome.status==='rejected'){
      await preserveStageFailure(root,runDir,plan,entry,outcome.reason);
      throw outcome.reason;
     }
     let finished=cached;
     if(!finished){
      const result=outcome.value;
      if(await stageExecutionKey(root,stage)!==stage.key)throw Error('Execution inputs changed during '+stage.id);
      const apkKinds=['build','native','legacy-ui','live','performance','performance-check'];
      const body={stage:stage.id,key:stage.key,passed:true,executionSchema,phase:'raw-exit',processExitCode:0,executionRoot:root,producer:plan.producer,sourceSha256:plan.sourceSha256,startedAt:new Date(entry.startedAt).toISOString(),finishedAt:new Date(entry.finishedAt).toISOString(),elapsedMs:entry.finishedAt-entry.startedAt,testStartedAt:result.startedAt,...(stage.kind==='build'?{compileInputs:await compileInputs(root)}:{}),...(apkKinds.includes(stage.kind)?{candidateApkSha256:hash(await readFile(path.join(root,distributionPaths.apk))),instrumentationApkSha256:hash(await readFile(path.join(root,distributionPaths.testApk)))}:{})};
      if(stage.kind==='neutral-push')body.candidateApkSha256=hash(await readFile(path.join(root,distributionPaths.apk)));
      const reference=await archiveProof(root,body,result.outputs);
      await saveStageIndex(stamp,stage,{schema:2,reference});
      const {proof,verifiedText}=await rawProof(root,reference,stage);
      try { finished={reference,proof,collection:await collect(root,stage,proof,{...options,verifiedText})}; }
      catch(error){await saveStageIndex(stamp,stage,{schema:2,reference,collectionRejectedBy:collector});throw error;}
     }
     console.log((cached?'REUSE ':'PASS ')+stage.id);
     const {reference,proof,collection}=finished,state=cached?'reused':'executed';
     if(cached)await saveStageIndex(stamp,stage,{schema:2,reference});
     const collected={...collection,collector,rawExecutionId:reference.id,collectedAt:new Date().toISOString()};
     references.push({stage:stage.id,key:stage.key,reference,collection:collected});
     actions.push({stage:stage.id,state,reason:entry.reason,changed:entry.changed,executionId:reference.id,producer:proof.producer,originalElapsedMs:proof.elapsedMs});
     if(stage.kind==='build')await writeBuild(root,stage,reference,proof,collection);
     await recordDeliveryEvent(root,{type:'validation-stage',attempt,stage:stage.id,state,executionId:reference.id},request?.id);
    } catch(error){failures.push({stage,error});}
   }
   if(failures.length){
    currentStage=failures[0].stage;
    if(failures.length>1)batchFailures=failures.map(({stage,error})=>({stage:stage.id,error:error.message,rawFailure:error.rawFailure}));
    throw failures[0].error;
   }
  }
  await closeSharedNativeEmulator();
  requireRunning();
  if((await createImpactPlan(root,{base:plan.base,modules:plan.requested})).id!==plan.id)throw Error('Source or impact plan changed during validation');
  const receipt={schema:2,passed:pending.length===0&&!functionalOnly,functionalPassed:true,state:pending.length?'incomplete':'complete',attempt,planId:plan.id,plan,options:{ci:options.ci??false,functionalOnly,...(options.offline?{offline:true}:{}),upgradeFrom:options.upgradeFrom,baselineTests:options.baselineTests},proofs:references,pendingManual:pending,actions,requestId:request?.id??null,startedAt,finishedAt:new Date().toISOString()};
  const bytes=stable(receipt);
  requireRunning();
  // Commit the completed receipt before handling another event. Until this
  // point an observed interruption prevents admission and any further dispatch.
  writeFileSync(path.join(directory,'admission.json'),stable({
   schema:2,passed:false,state:receipt.passed?'awaiting-admission':'incomplete',
   attempt,planId:plan.id,finishedAt:receipt.finishedAt,pendingManual:pending,
  }));
  writeFileSync(path.join(runDir,'execution.json'),bytes,{flag:'wx'});
  writeFileSync(path.join(directory,'execution.json'),bytes);
  return receipt;
 }catch(error){
  let sharedEmulatorCleanupError;
  try { await closeSharedNativeEmulator(); } catch(cleanup) { sharedEmulatorCleanupError=cleanup.message; }
  const failed={schema:2,passed:false,state:'failed',attempt,planId:plan.id,stage:currentStage?.id,error:error.message,rawFailure:error.rawFailure,batchFailures,sharedEmulatorCleanupError,startedAt,finishedAt:new Date().toISOString()};
  await writeFile(path.join(directory,'execution.json'),stable(failed));await writeFile(path.join(directory,'admission.json'),stable({schema:2,passed:false,state:'failed',planId:plan.id}));await writeFile(path.join(runDir,'execution.json'),stable(failed),{flag:'wx'}).catch(()=>{});throw error;
 }
 finally {
  try { await removeImpactAcceptanceHost(root,runDir); }
  catch (error) { console.warn('Could not remove the impact C# acceptance package: '+error.message); }
  finally {
   try { try { await lock.close(); } finally { await unlink(lockFile); } }
   finally { process.off('SIGINT',stop); process.off('SIGTERM',stop); }
  }
 }
}
export async function admitImpactValidation(root,options={}) {
 const executionFile=options.executionFile??path.join(root,impactDirectory,'execution.json');
 const observed=await readFile(executionFile),latest=JSON.parse(observed);
 const retained=options.retainedValidation;
 const useArchive=retained&&latest.passed===true&&!latest.options?.offline&&!latest.options?.functionalOnly&&
  !latest.pendingManual?.length&&latest.planId!==retained.planId&&
  (latest.plan?.mode==='recheck'||latest.plan?.sourceSha256!==retained.sourceSha256);
 const executionBytes=useArchive?await retainedBytes(root,retained):observed,execution=JSON.parse(executionBytes);
 if(execution.schema!==2||!execution.passed||execution.options?.functionalOnly||execution.options?.offline||execution.pendingManual?.length)throw Error('Impact validation is incomplete for delivery');
 const plan=await createImpactPlan(root,{base:execution.plan.base,modules:execution.plan.requested});if(plan.id!==execution.planId)throw Error('Current source or matrix differs from tested plan');
 const args={...execution.options,...options},stages=await impactStages(root,plan,args),collected=[];let distribution=null,security=null;
 for(const stage of stages){
  bindPerformanceCohorts(stage,execution.proofs);
  stage.key=await stageExecutionKey(root,stage);
  const entry=execution.proofs.find(x=>x.stage===stage.id&&x.key===stage.key);
  if(!entry)throw Error('Missing required impact stage '+stage.id);
  if(useArchive)await requireCurrentIndex(root,stage,entry.reference);
  if(stage.kind==='build'&&options.retainedBuild){
   if(entry.reference.id!==options.retainedBuild.executionId)throw Error('Retained APK execution differs from the admission');
   await requirePreparedImpactApk(root,{retainedBuild:options.retainedBuild,entry});
  }
  const {proof,verifiedText}=await rawProof(root,entry.reference,stage);
  const collection=await (options.collectStage??collectImpactStage)(root,stage,proof,{...args,verifiedText});
  collected.push({stage:stage.id,rawExecutionId:entry.reference.id,...collection});
  if(stage.kind==='build'&&plan.targets.apk)distribution=collection.distribution;
  if(stage.kind==='security'){const output=proof.outputs.find(x=>path.posix.basename(x.original)==='security.json');security={file:output.file,sha256:output.sha256,validUntil:collection.security.report.validUntil};}
 }
 if(!security)throw Error('Missing fresh security admission');
 if(plan.targets.apk){
  if(!options.retainedBuild)await requirePreparedImpactApk(root);
  const actual=await (options.inspect??inspectDistributionApk)(path.join(root,distributionPaths.apk),{baseline:args.upgradeFrom});
  if(actual.sha256!==distribution.sha256)throw Error('Candidate APK changed');
 }
 const admission={schema:1,kind:'impact-admission',passed:true,executionSchema:2,executionSha256:hash(executionBytes),planId:plan.id,sourceSha256:plan.sourceSha256,producer:plan.producer,policySha256:plan.policySha256,distribution,security,proofs:execution.proofs,collection:{identity:options.collectorIdentity??await collectorIdentity(root),records:collected},coverage:plan.coverage,checkedAt:new Date().toISOString(),publicationAuthorized:false};
 const target=path.join(await safeImpactDirectory(root),'admission.json');
 const lockFile=path.join(root,'.local/validation-runner.lock');
 let lock;
 // A new run can replace the execution receipt while proof collection awaits.
 try{lock=openSync(lockFile,'wx');}catch(error){if(error.code==='EEXIST')throw Error('Another validation runner is active');throw error;}
 try {
  writeFileSync(lock,String(process.pid));
  if(!readFileSync(executionFile).equals(observed))throw Error('Validation execution changed during admission');
  if(useArchive){
   admission.retainedValidation=retained;
   admission.observedExecutionSha256=hash(observed);
  }else writeFileSync(target,stable(admission));
 } finally {
  try{closeSync(lock);}finally{unlinkSync(lockFile);}
 }
 return admission;
}
export async function executePlan(root,plan,options) {
 const result=await runImpactValidation(root,plan,{...options,force:options.force||options.modules.length>0});
 const admission=result.passed?await admitImpactValidation(root,options):null;
 return {result,admission};
}

// Forecast only. Never acquire a runner lock, restore outputs, write a cache
// index or issue an admission. Unknown future APK bytes defer native decisions.
export async function explainImpactValidation(root,plan,options={}) {
 const directory=path.join(root,impactDirectory);
 await assertReleasePath(directory,[path.join(root,'.local/bff')]);
 const collector=options.collectorIdentity??await collectorIdentity(root);
 const collect=options.collectStage??collectImpactStage;
 const settings={...options,force:Boolean(options.force||plan.requested?.length)};
 const stages=await impactStages(root,plan,settings);
 const decisions=[];
 let apk='not-selected';
 for(const [index,stage] of stages.entries()){
  const row={stage:stage.id};
  if(stage.kind==='node'){
   row.suites=stage.files.length;
   if(!options.summary)row.files=stage.files;
  }
  const pending=stage.kind==='manual'||stage.kind==='security'&&(settings.functionalOnly||settings.offline)||
   stage.kind==='live'&&settings.offline;
  const needsApk=['native','legacy-ui','live','neutral-push','performance','performance-check'].includes(stage.kind);
  if(pending){
   row.action='pending';
   row.reason=stage.kind==='manual'?'manual-check':'excluded-by-mode';
  }else if(settings.force){
   row.action='run';row.reason='explicit-recheck';
  }else if(needsApk&&apk!=='reuse'){
   row.action='deferred';row.reason=apk==='restore'?'awaiting-restoration':'awaiting-apk';
  }else{
   const stamp=path.join(directory,stage.id+'-last.json');
   try {
    stage.key=await stageExecutionKey(root,stage);
    await assertReleasePath(stageIndex(directory,stage),[path.join(root,'.local/bff')]);
    const result=await reuseStage(root,stage,stamp,collect,collector,settings,true);
    row.reason=result.reason;
    if(result.changed?.length)row.changed=result.changed;
    row.action=result.cached?'reuse':result.restore?'restore':'run';
   }catch{
    row.action='blocked';row.reason='input-or-collection-error';
   }
  }
  if(stage.kind==='build')apk=row.action;
  if(parallelPeer(stage,stages[index+1],settings)&&!(stages[index+1].kind==='security'&&(settings.functionalOnly||settings.offline)))
   row.parallelWith=stages[index+1].id;
  decisions.push(row);
 }
 const node=decisions.filter(row=>row.suites);
 return {status:'forecast',apk,nodeGroups:{selected:node.length,rerun:node.filter(row=>row.action==='run').length},
  stages:decisions,...(options.summary?{}:{selection:plan.reasons})};
}

export async function impactCommand(root,args,{force=false}={}) {
 const words=[...args],action=words.shift()??'run';if(!['plan','explain','run','admit','status'].includes(action))throw Error('Use validation plan|explain|run|admit|status');
 const {parseArgs}=await import('node:util');
 const {values}=parseArgs({args:words,strict:true,options:{
  summary:{type:'boolean'},base:{type:'string'},module:{type:'string',multiple:true},
  ci:{type:'boolean'},'functional-only':{type:'boolean'},offline:{type:'boolean'},
  'upgrade-from':{type:'string'},'baseline-test-apk':{type:'string'},
 }});
 const {summary}=values;
 const options={modules:values.module??[],force};
 for(const [key,value] of Object.entries(values)){
  if(value===''||Array.isArray(value)&&value.includes(''))throw Error('Missing validation argument');
  if(key==='upgrade-from')options.upgradeFrom=path.resolve(value);
  else if(key==='baseline-test-apk')options.baselineTests=path.resolve(value);
  else if(key==='functional-only')options.functionalOnly=value;
  else if(key!=='summary'&&key!=='module')options[key]=value;
 }
 if(options.offline&&(!['run','explain'].includes(action)||options.ci))throw Error('--offline is available for a local validation run');
 if(Boolean(options.upgradeFrom)!==Boolean(options.baselineTests))throw Error('Provide both upgrade APK and matching baseline test APK');
 if(action==='explain'){
  const report=await explainImpactValidation(root,await createImpactPlan(root,options),{...options,summary});
  console.log(JSON.stringify(report,null,summary?0:2));
  return report;
 }
 if(summary){
  const {summaryCommand}=await import('./impact-summary.mjs');
  const {report,exitCode}=await summaryCommand(root,action,options);
  console.log(stable(report));
  if(exitCode)process.exitCode=exitCode;
  return report;
 }
 if(action==='status'){console.log(await readFile(path.join(root,impactDirectory,'execution.json'),'utf8'));return;}
 if(action==='admit'){if(options.functionalOnly)throw Error('Functional-only cannot admit delivery');console.log(stable(await admitImpactValidation(root,options)));return;}
 const plan=await createImpactPlan(root,options);if(action==='plan'){console.log(JSON.stringify(plan,null,2));return plan;}
 const {result,admission}=await executePlan(root,plan,options);
 console.log(stable(admission??{passed:false,functionalPassed:result.functionalPassed,pending:result.pendingManual,scope:'Functional/automated checks only; not delivery admission'}));return result;
}
