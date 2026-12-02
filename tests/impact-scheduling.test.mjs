import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import path from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {fixture,put,fakeStage,validationHooks} from './impact-fixture.mjs';
import {hash,createImpactPlan} from '../scripts/impact-plan.mjs';
import {validateProof,readJson} from '../scripts/impact-proof.mjs';
import {runImpactValidation as runRealValidation,admitImpactValidation as admitRealValidation,impactStages} from '../scripts/impact-validation.mjs';

const runImpactValidation=(root,plan,options={})=>runRealValidation(root,plan,{...validationHooks,...options});
const admitImpactValidation=(root,options={})=>admitRealValidation(root,{...validationHooks,...options});

const foundation='tests/server-migration.test.mjs',otherNode='tests/impact-plan.test.mjs';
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
