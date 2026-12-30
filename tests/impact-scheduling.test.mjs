import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import path from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {fixture,put,fakeStage,validationHooks} from './impact-fixture.mjs';
import {hash,createImpactPlan} from '../scripts/impact-plan.mjs';
import {validateProof,readJson} from '../scripts/impact-proof.mjs';
import {runImpactValidation as runRealValidation,admitImpactValidation as admitRealValidation,impactStages,stageExecutionKey} from '../scripts/impact-validation.mjs';
import {serverTestArguments} from '../scripts/server-test-arguments.mjs';
import {checkMigrationInventory} from '../scripts/impact-executors/specs.mjs';
import {parallelPeer} from '../scripts/impact-stages.mjs';
import {explainImpactValidation} from '../scripts/impact-validation.mjs';

const runImpactValidation=(root,plan,options={})=>runRealValidation(root,plan,{...validationHooks,...options});
const admitImpactValidation=(root,options={})=>admitRealValidation(root,{...validationHooks,...options});

const foundation='tests/server-migration.test.mjs',otherNode='tests/impact-plan.test.mjs';
test('reviewed Node groups preserve every suite and invalidate only consumers of a changed helper',()=>fixture(async root=>{
 const suites=['security-scanners','impact-bridge-delivery','security-policy','performance-evidence','new-unclassified']
  .map(name=>'tests/'+name+'.test.mjs');
 const helper='scripts/scanner-fixture.mjs';
 for(const file of suites)await put(root,file,file===suites[0]?"import '../scripts/scanner-fixture.mjs'":"export const input=1;");
 await put(root,helper,'export const version=1;');
 await put(root,'contracts/test-impact.json',JSON.stringify({schema:1,modules:{review:{target:'source',owns:['**'],node:suites}}}));
 const plan=await createImpactPlan(root);
 const stages=await impactStages(root,plan);
 const nodes=stages.filter(s=>s.kind==='node');
 assert.deepEqual(nodes.flatMap(s=>s.files).sort(),[...suites].sort());
 assert.deepEqual(nodes.find(s=>s.id==='node').files,[suites[4]]);
 const options={...validationHooks,executeStage:fakeStage,collectStage:async()=>({passed:true})};
 await runRealValidation(root,plan,options);
 const before=await explainImpactValidation(root,plan,options);
 assert.deepEqual(before.nodeGroups,{selected:5,rerun:0});
 await put(root,helper,'export const version=2;');
 const updated=await createImpactPlan(root);
 const after=await explainImpactValidation(root,updated,options);
 const misses=after.stages.filter(s=>s.suites&&s.action==='run');
 assert.deepEqual(misses.map(s=>s.stage),['node-scanners','node']);
 assert(misses.every(s=>s.reason==='inputs-changed'));
 assert(misses.every(s=>s.changed.includes('inputs')));
 const rerun=await runRealValidation(root,updated,options);
 assert.deepEqual(rerun.actions.filter(s=>s.stage.startsWith('node')&&s.state==='executed').map(s=>s.stage),misses.map(s=>s.stage));
}));

test('local scanner and delivery fixtures overlap only their independent peer and CI stays serial',async()=>{
 const pair=(a,b,options)=>parallelPeer({id:a,kind:'node'},{id:b},options);
 for(const [a,b] of [['node-scanners','apk-build'],['node-delivery','security']]){
  assert.equal(pair(a,b),true);
  assert.equal(pair(a,b,{ci:true}),false);
 }
 for(const [a,b] of [['node-scanners','security'],['node','apk-build'],['node-windows-startup','security'],['apk-build','security']])
  assert.equal(pair(a,b),false);
});
test('specification preflight rejects stale migration coverage and tracks both inventory files',()=>fixture(async root=>{
 const executor='scripts/impact-executors/specs.mjs';
 await put(root,executor,await readFile(new URL('../'+executor,import.meta.url)));
 const key=()=>stageExecutionKey(root,{kind:'specs'});
 const feature={id:'feature',checks:[{layer:'ui',suite:'Suite',test:'test'}]};
 const inventory=features=>put(root,'contracts/server-migration.json',JSON.stringify({features}));
 const baseline=features=>put(root,'contracts/feature-baseline.json',JSON.stringify({features}));
 await baseline([feature]);
 await inventory([]);
 const absent=await key();
 await assert.rejects(checkMigrationInventory(root),/Missing entries.*\nfeature/);
 await inventory([{id:'feature',checks:[]}]);
 await assert.rejects(checkMigrationInventory(root),/feature \/ ui: Suite \/ test/);
 const item={id:'feature',checks:['ui: Suite / test']};
 await inventory([item]);
 await checkMigrationInventory(root);
 const current=await key();
 assert.notEqual(current,absent);
 await baseline([]);
 assert.notEqual(await key(),current);
 await assert.rejects(checkMigrationInventory(root),/Unexpected or duplicate/);
 await baseline([feature]);
 await inventory([item,item]);
 await assert.rejects(checkMigrationInventory(root),/Unexpected or duplicate/);
}));

test('Windows bounds xUnit collection workers for full and filtered server tests without changing coverage',()=>{
 const project='server/CodexMobile.Tests/CodexMobile.Tests.csproj';
 const expected=['test','--project',project,'-c','Release','--report-trx','--results-directory=run directory'];
 const classes=['GoalTests','ChatLifecycleTests'];
 const filters=['--filter-class','CodexMobile.Tests.GoalTests','CodexMobile.Tests.ChatLifecycleTests'];
 for(const platform of ['win32','darwin','linux']){
  const args=platform==='win32'?[...expected,'--max-threads','4']:expected;
  assert.deepEqual(serverTestArguments('run directory',{platform}),args);
  assert.deepEqual(serverTestArguments('run directory',{platform,classes:['*']}),args);
  assert.deepEqual(serverTestArguments('run directory',{platform,classes}),[...args,...filters]);
  const localProject='CodexMobile.Tests/CodexMobile.Tests.csproj';
  assert.deepEqual(serverTestArguments('run directory',{platform,project:localProject}),args.with(2,localProject));
 }
});

test('changes to the server test arguments invalidate both standalone and foundation execution evidence',()=>fixture(async root=>{
 const helper='scripts/server-test-arguments.mjs';
 for(const file of [helper,'scripts/impact-executors/server.mjs',foundation])
  await put(root,file,await readFile(new URL('../'+file,import.meta.url)));
 const keys=()=>Promise.all([
  stageExecutionKey(root,{kind:'server',classes:['GoalTests']}),
  stageExecutionKey(root,{kind:'node',files:[foundation],csharpClasses:['*']}),
  stageExecutionKey(root,{kind:'node',files:[otherNode]}),
 ]);
 const before=await keys();
 await put(root,helper,'export function serverTestArguments() { return []; }');
 const after=await keys();
 assert.notEqual(after[0],before[0]);
 assert.notEqual(after[1],before[1]);
 assert.equal(after[2],before[2]);
}));

test('local Windows plans isolate a full foundation run even for a narrow selection without JVM',async()=>{
 const plan={broadServer:false,checks:{node:[foundation,otherNode],csharp:['GoalTests'],nativeDotnet:[]},targets:{client:false},modules:[]};
 const stages=(await impactStages(process.cwd(),plan)).filter(stage=>stage.kind==='node');
 assert.deepEqual(stages.map(stage=>[stage.id,stage.files]),process.platform==='win32'
  ? [['node-csharp',[foundation]],['node',[otherNode]]]
  : [['node-csharp',[foundation,otherNode]]]);
 assert.deepEqual(stages[0].csharpClasses,['GoalTests']);
});

async function pairedValidationPlan(root,{standalone=false}={}){
 if(!standalone)await put(root,foundation,'synthetic foundation');
 const node=standalone?[otherNode]:[foundation,otherNode];
 await put(root,'contracts/test-impact.json',JSON.stringify({schema:1,modules:{paired:{owns:['**'],fallback:true,target:'apk',node,jvm:['ExampleTests'],csharp:['ExampleTests'],desktop:standalone}}}));
 for(const suite of ['DistributionScenarioTest','ProcessRestoreTest'])await put(root,'apps/android/app/src/androidTest/java/dev/codex/mobile/'+suite+'.kt','class '+suite+' {\n@Test fun example() {}\n}');
 return createImpactPlan(root);
}
async function pairedWorker(root,plan,stage,dir){
 if(stage.kind==='build'){
  await put(root,'apps/android/app/build/outputs/apk/preview/app-preview.apk','app');
  await put(root,'apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk','instrumentation');
 }
 return fakeStage(root,plan,stage,dir);
}
const pairedCollector=async()=>({passed:true,distribution:{sha256:hash('app')}});
const workerPair=['node-csharp','jvm-lint'];

test('the isolated local foundation overlaps JVM and cached results keep their original order',()=>fixture(async root=>{
 const plan=await pairedValidationPlan(root),local=await impactStages(root,plan),ci=await impactStages(root,plan,{ci:true});
 assert.deepEqual(local.slice(1,4).map(stage=>stage.id),[...workerPair,'node']);
 assert.deepEqual(local[1].files,[foundation]);assert.deepEqual(local[3].files,[otherNode]);
 assert.deepEqual(ci[1].files,[otherNode,foundation]);assert(!ci.some(stage=>stage.id==='node'));
 const calls=[],entered=new Set(),both=Promise.withResolvers(),timeout=new AbortController();
 let deadline;
 const executeStage=async(...args)=>{
  const {id}=args[2];calls.push(id);
  if(workerPair.includes(id)){
   deadline??=delay(15000,undefined,{signal:timeout.signal}).then(()=>{throw Error('Independent workers did not overlap');});
   entered.add(id);if(entered.size===2)both.resolve();
   await Promise.race([both.promise,deadline]);
  }else if(id!=='specs')assert.equal(entered.size,2,'Dependent work started before the pair');
  return pairedWorker(...args);
 };
 const options={executeStage,collectStage:pairedCollector,functionalOnly:true};
 let first;try{first=await runImpactValidation(root,plan,options);}finally{timeout.abort();await deadline?.catch(()=>{});}
 assert.deepEqual(first.actions.slice(1,4).map(action=>action.stage),[...workerPair,'node']);
 const count=calls.length,second=await runImpactValidation(root,plan,options);
 assert.equal(calls.length,count);assert(second.actions.every(action=>action.state==='reused'));
 assert.deepEqual(second.actions.map(action=>action.executionId),first.actions.map(action=>action.executionId));
}));

const standalonePair=['server','jvm-lint'];
test('standalone C# overlaps local JVM while Desktop and CI keep their ordering guarantees',()=>fixture(async root=>{
 const plan=await pairedValidationPlan(root,{standalone:true});
 const local=await impactStages(root,plan),ci=await impactStages(root,plan,{ci:true});
 assert.deepEqual(local.slice(1,5).map(stage=>stage.id),['node',...standalonePair,'desktop']);
 assert.deepEqual(ci.slice(1,5).map(stage=>stage.id),['node','server','desktop','jvm-lint']);
 assert.deepEqual(local[2].classes,ci[2].classes);
 assert.deepEqual(local[3].classes,ci[4].classes);
 const entered=new Set(),completed=new Set(),both=Promise.withResolvers(),timeout=new AbortController();
 let deadline;
 const executeStage=async(...args)=>{
  const {id}=args[2];
  if(standalonePair.includes(id)){
   deadline??=delay(15000,undefined,{signal:timeout.signal}).then(()=>{throw Error('Independent workers did not overlap');});
   entered.add(id);if(entered.size===2)both.resolve();
   await Promise.race([both.promise,deadline]);
  }
  if(id==='desktop')assert.deepEqual([...completed].filter(id=>standalonePair.includes(id)).sort(),[...standalonePair].sort());
  const result=await pairedWorker(...args);completed.add(id);return result;
 };
 let result;
 try{result=await runImpactValidation(root,plan,{executeStage,collectStage:pairedCollector,functionalOnly:true});}
 finally{timeout.abort();await deadline?.catch(()=>{});}
 assert.deepEqual(result.actions.slice(1,5).map(action=>action.stage),['node',...standalonePair,'desktop']);
}));

for(const [pair,standalone] of [[workerPair,false],[standalonePair,true]])for(const failure of pair)test((standalone?'parallel standalone validation':'parallel validation')+' drains and retains the successful peer when '+failure+' fails',()=>fixture(async root=>{
 const plan=await pairedValidationPlan(root,{standalone}),peer=pair.find(id=>id!==failure),peerStarted=Promise.withResolvers(),releasePeer=Promise.withResolvers(),failing=Promise.withResolvers();
 const calls=[],executeStage=async(...args)=>{
  const {id}=args[2];calls.push(id);
  if(id===failure){await peerStarted.promise;await pairedWorker(...args);failing.resolve();throw Error('controlled '+failure+' failure');}
  if(id===peer){peerStarted.resolve();await releasePeer.promise;}
  return pairedWorker(...args);
 };
 const options={collectStage:pairedCollector,functionalOnly:true};
 const result=assert.rejects(runImpactValidation(root,plan,{...options,executeStage}),/controlled .* failure/);
 const timeout=new AbortController();
 try{
  await Promise.race([failing.promise,delay(20000,undefined,{signal:timeout.signal}).then(()=>{throw Error('Workers did not start together');})]);
  await assert.rejects(runImpactValidation(root,plan,{...options,executeStage}),/Another validation runner/);
  assert(!calls.includes('apk-build'));
  if(standalone)assert(!calls.includes('desktop'));
 }finally{timeout.abort();peerStarted.resolve();releasePeer.resolve();await result;}
 const directory=path.join(root,'.local/impact-validation'),failed=await readJson(path.join(directory,'execution.json'));
 assert.equal(failed.stage,failure);assert.equal((await readJson(path.join(root,failed.rawFailure.file))).passed,false);
 await assert.rejects(readFile(path.join(directory,failure+'-last.json')), {code:'ENOENT'});
 const preserved=await readJson(path.join(directory,peer+'-last.json'));
 assert.equal((await validateProof(root,preserved.reference)).stage,peer);
 await assert.rejects(admitImpactValidation(root),/incomplete/);
 const retry=await runImpactValidation(root,plan,{...options,executeStage:pairedWorker});
 assert.equal(retry.actions.find(action=>action.stage===failure).state,'executed');
 assert.equal(retry.actions.find(action=>action.stage===peer).executionId,preserved.reference.id);
}));

test('an observed interruption drains the pair and keeps the attempt ineligible for admission',()=>fixture(async root=>{
 const plan=await pairedValidationPlan(root),listenerCount=process.listenerCount('SIGINT'),calls=[];
 const executeStage=async(...args)=>{
  const {id}=args[2];calls.push(id);
  if(id==='jvm-lint'){
   assert.equal(process.listenerCount('SIGINT'),listenerCount+1);
   process.listeners('SIGINT').at(-1)('SIGINT');
  }
  return pairedWorker(...args);
 };
 await assert.rejects(runImpactValidation(root,plan,{executeStage,collectStage:pairedCollector,functionalOnly:true}),/Validation interrupted by SIGINT/);
 assert(!calls.includes('apk-build'));
 assert.equal(process.listenerCount('SIGINT'),listenerCount);
 await assert.rejects(admitImpactValidation(root),/incomplete/);
}));
