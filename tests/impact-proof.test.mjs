import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile,readdir,writeFile,rm,symlink,unlink} from 'node:fs/promises';
import path from 'node:path';
import {fixture,put,fakeStage,validationHooks} from './impact-fixture.mjs';
import {hash,createImpactPlan} from '../scripts/impact-plan.mjs';
import {archiveProof,validateProof,requireRecords,readJson} from '../scripts/impact-proof.mjs';
import {writeImmutable} from '../scripts/impact-immutable.mjs';
import {runImpactValidation as runRealValidation,admitImpactValidation as admitRealValidation,impactStages,stageExecutionKey,nativeSelection} from '../scripts/impact-validation.mjs';

const runImpactValidation=(root,plan,options={})=>runRealValidation(root,plan,{...validationHooks,...options});
const admitImpactValidation=(root,options={})=>admitRealValidation(root,{...validationHooks,...options});

test('a failed write cannot leave a partial APK or retained record at its final path',()=>fixture(async root=>{
 for(const name of ['app.apk','v1.0.0.json']){
  const file=path.join(root,'.local/atomic',name);
  const bytes=Buffer.from('whole verified object');
  await assert.rejects(writeImmutable(root,file,bytes,'wrong file',{write:async handle=>{
   await handle.writeFile(bytes.subarray(0,4));throw Error('interrupted');
  }}),/interrupted/);
  await assert.rejects(readFile(file),{code:'ENOENT'});
  assert.equal((await readdir(path.dirname(file))).filter(name=>name.startsWith('.pending-')).length,0);
  await writeImmutable(root,file,bytes,'wrong file');
  await assert.rejects(writeImmutable(root,file,'other','wrong file'),/wrong file/);
  assert.deepEqual(await readFile(file),bytes);
 }
}));

test('archived execution survives shared output overwrite and retains its original producer',()=>fixture(async root=>{
 await put(root,'artifacts/result.txt','original');const reference=await archiveProof(root,{stage:'test',key:'key',passed:true,producer:'original'},['artifacts/result.txt']);await put(root,'artifacts/result.txt','overwritten');const proof=await validateProof(root,reference,{stage:'test',key:'key'});assert.equal(proof.producer,'original');assert.equal(await readFile(path.join(root,proof.outputs[0].file),'utf8'),'original');
}));
test('missing or tampered raw output and modified proof JSON are rejected',()=>fixture(async root=>{
 await put(root,'artifacts/result.txt','original');const reference=await archiveProof(root,{stage:'test',key:'key',passed:true},['artifacts/result.txt']);const proof=await validateProof(root,reference);await writeFile(path.join(root,proof.outputs[0].file),'tampered');await assert.rejects(validateProof(root,reference),/raw output/);
 await assert.rejects(archiveProof(root,{stage:'test',key:'key',passed:true},['artifacts/result.txt']),/content address/);
 assert.equal(await readFile(path.join(root,proof.outputs[0].file),'utf8'),'tampered');
 await writeFile(path.join(root,reference.file),'{}');await assert.rejects(validateProof(root,reference),/Modified execution/);
}));
test('failed skipped empty and wrong-key evidence cannot earn a pass',()=>fixture(async root=>{await put(root,'artifacts/result.txt','raw');const ref=await archiveProof(root,{stage:'test',key:'old',passed:false},['artifacts/result.txt']);await assert.rejects(validateProof(root,ref),/Failed/);assert.throws(()=>requireRecords([{id:'expected',status:'skipped'}],['expected']),/skipped/);assert.throws(()=>requireRecords([],['expected']),/missing/);assert.throws(()=>requireRecords([{id:'other',status:'passed'}],['expected']),/did not execute/);}));
test('production BFF files cannot be archived as test proof',()=>fixture(async root=>{await put(root,'.local/bff/private.json','synthetic private marker');await assert.rejects(archiveProof(root,{passed:true},['.local/bff/private.json']),/protected/);}));
test('linked archive destinations cannot write proof objects into protected state',()=>fixture(async root=>{
 await put(root,'.local/bff/marker.json','synthetic private marker');
 await put(root,'artifacts/raw.txt','original proof output');
 const directory=path.join(root,'.local/impact-validation'),protectedState=path.join(root,'.local/bff');
 for(const name of ['objects','proofs']){
  const linked=path.join(directory,name);
  await symlink(protectedState,linked,process.platform==='win32'?'junction':'dir');
  try{
   await assert.rejects(archiveProof(root,{passed:true},['artifacts/raw.txt']),/linked/);
   assert.deepEqual(await readdir(protectedState),['marker.json']);
  }finally{await unlink(linked);}
 }
}));
test('same inputs reuse immutable proof, while an explicit recheck actually reruns',()=>fixture(async root=>{
 await put(root,'README.md','changed');let runs=0;const executeStage=async(...args)=>{runs++;return fakeStage(...args);};const plan=await createImpactPlan(root);
 await runImpactValidation(root,plan,{executeStage});await runImpactValidation(root,plan,{executeStage});assert.equal(runs,2);
 await runImpactValidation(root,plan,{executeStage,force:true});assert.equal(runs,4);
}));
test('a failed same-input forced recheck invalidates the previous admission and cache index',()=>fixture(async root=>{
 await put(root,'README.md','changed');const plan=await createImpactPlan(root);await runImpactValidation(root,plan,{executeStage:fakeStage});await admitImpactValidation(root);
 await assert.rejects(runImpactValidation(root,plan,{force:true,executeStage:async()=>{throw Error('controlled failure');}}),/controlled failure/);
 assert.equal((await readJson(path.join(root,'.local/impact-validation/execution.json'))).passed,false);
 await assert.rejects(admitImpactValidation(root),/incomplete/);
 let runs=0;await runImpactValidation(root,plan,{executeStage:async(...args)=>{runs++;return fakeStage(...args);}});assert.equal(runs,1);
}));
test('source and policy changes after execution invalidate admission',()=>fixture(async root=>{await put(root,'README.md','changed');const plan=await createImpactPlan(root);await runImpactValidation(root,plan,{executeStage:fakeStage});await admitImpactValidation(root);await put(root,'README.md','changed again');await assert.rejects(admitImpactValidation(root),/differs/);}));
test('each attempt uses a different output directory',()=>fixture(async root=>{await put(root,'README.md','changed');const plan=await createImpactPlan(root),dirs=[];const executeStage=async(root,p,s,dir)=>{dirs.push(dir);return fakeStage(root,p,s,dir);};await runImpactValidation(root,plan,{executeStage,force:true});await runImpactValidation(root,plan,{executeStage,force:true});assert.equal(new Set(dirs).size,2);assert.notEqual(dirs[0],dirs[2]);}));
test('docs closeout does not invalidate code stage inputs but a real runner source change does',()=>fixture(async root=>{
 await put(root,'scripts/impact-executors/node.mjs','export const run=1;');const base={inputs:[],checks:{node:['tests/impact-plan.test.mjs'],jvm:[],csharp:[],native:[],nativeDotnet:[]},targets:{apk:false,client:false},modules:[]};
 const key=async()=>stageExecutionKey(root,(await impactStages(root,base)).find(x=>x.kind==='node'));
 const before=await key();await put(root,'docs/handoff.md','new docs');assert.equal(await key(),before);await put(root,'scripts/impact-executors/node.mjs','export const run=2;');assert.notEqual(await key(),before);
}));

test('native proof execution keys change with exact APK and instrumentation bytes',()=>fixture(async root=>{await put(root,'apps/android/app/build/outputs/apk/preview/app-preview.apk','apk');await put(root,'apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk','tests');const stage={kind:'native',baseKey:'same'};const old=await stageExecutionKey(root,stage);await put(root,'apps/android/app/build/outputs/apk/preview/app-preview.apk','new apk');assert.notEqual(await stageExecutionKey(root,stage),old);}));
test('Windows startup tests get their own stage without removing other Node coverage',async()=>{
 const startup=['tests/desktop-cli.test.mjs','tests/desktop-supervision.test.mjs','tests/service-lifecycle.test.mjs'];
 const ordinary='tests/desktop-host.test.mjs';
 const plan={checks:{node:[startup[0],ordinary,...startup.slice(1)],csharp:[],nativeDotnet:[]},targets:{client:false},modules:[],inputs:[]};
 const stages=(await impactStages(process.cwd(),plan)).filter(stage=>stage.kind==='node');
 assert.deepEqual(stages.map(stage=>[stage.id,stage.files]),process.platform==='win32'
  ? [['node-windows-startup',startup],['node',[ordinary]]]
  : [['node',plan.checks.node]]);
});
test('a broad Windows validation runs the C# foundation separately from other Node suites',async()=>{
 const foundation='tests/server-migration.test.mjs',ordinary='tests/impact-proof.test.mjs';
 const plan={broadServer:true,checks:{node:[foundation,ordinary],csharp:['SelectedTests'],nativeDotnet:[],desktop:true},targets:{client:false},modules:[]};
 const stages=(await impactStages(process.cwd(),plan)).filter(stage=>stage.kind==='node');
 assert.deepEqual(stages.map(stage=>[stage.id,stage.files]),process.platform==='win32'
  ? [['node-csharp',[foundation]],['node',[ordinary]]]
  : [['node-csharp',[foundation,ordinary]]]);
});
test('Node foundation and selected C# classes use one aggregate with both source identities',()=>fixture(async root=>{
 const foundation='tests/server-migration.test.mjs',file='server/CodexMobile.Tests/SelectedTests.cs';
 await put(root,foundation,'synthetic foundation');
 await put(root,file,'first C# source');
 const plan={checks:{node:[foundation],csharp:['SelectedTests'],nativeDotnet:[]},targets:{client:false},inputs:[],modules:[]};
 const stages=await impactStages(root,plan),combined=stages.find(stage=>stage.id==='node-csharp');
 assert.deepEqual(combined.files,[foundation]);
 assert.deepEqual(combined.csharpClasses,['SelectedTests']);
 assert(!stages.some(stage=>stage.kind==='server'));
 const before=await stageExecutionKey(root,combined);
 await put(root,file,'changed C# source');
 assert.notEqual(await stageExecutionKey(root,combined),before);
 const standalone=await impactStages(root,{...plan,checks:{...plan.checks,node:[]}});
 assert.deepEqual(standalone.find(stage=>stage.id==='server').classes,['SelectedTests']);
 const nodeOnly=await impactStages(root,{...plan,checks:{...plan.checks,csharp:[]}});
 assert.deepEqual(nodeOnly.find(stage=>stage.id==='node-csharp').csharpClasses,['*']);
}));

test('native selectors resolve multiple classes in one Kotlin source without borrowing adjacent tests',async()=>{const list=await nativeSelection(process.cwd(),['ProcessRestoreTest']);assert.equal(list.length,1);assert.equal(list[0].suite,'ProcessRestoreTest');assert.equal(list[0].test,'processDeathThenCurrentSnapshotRecovery');const question=await nativeSelection(process.cwd(),['QuestionAnswerScenarioTest']);assert(question.length>0);assert(question.every(x=>x.suite==='QuestionAnswerScenarioTest'));});
test('C# lazy selectors use the established C# fixture profile instead of an ordinary selected fixture',()=>fixture(async root=>{
 for(const suite of ['LazyHistoryScenarioTest','TimelineOwnershipScenarioTest'])await put(root,'apps/android/app/src/androidTest/java/dev/codex/mobile/'+suite+'.kt','class '+suite+' {\n@Test fun acceptedJourney() {}\n}');
 const plan={checks:{node:[],csharp:[],nativeDotnet:['LazyHistoryScenarioTest','TimelineOwnershipScenarioTest'],performance:false},targets:{client:false},modules:[],inputs:[],policySha256:'policy'};
 const stages=await impactStages(root,plan);const selected=stages.find(x=>x.id==='native-server-lazy');
 assert.deepEqual(selected.args,['--lazy-history-only','--csharp-server']);assert.equal(selected.dotnet,true);assert.equal(selected.folder,'csharp-ui-lazy-history');assert(!stages.some(x=>x.id==='native-server'));
}));

test('selected answer verification retains its question preparation and receipt-history journey',()=>fixture(async root=>{
 for(const suite of ['QuestionScenarioTest','QuestionAnswerFixtureTest','QuestionAnswerScenarioTest','QuestionHistoryScenarioTest'])await put(root,'apps/android/app/src/androidTest/java/dev/codex/mobile/'+suite+'.kt','class '+suite+' {\n@Test fun acceptedJourney() {}\n}');
 const plan={checks:{node:[],csharp:[],native:['QuestionAnswerFixtureTest','QuestionAnswerScenarioTest'],nativeDotnet:[],performance:false,jvm:[]},targets:{client:true,apk:true},modules:[],inputs:[],policySha256:'policy'};
 for(const suite of ['DistributionScenarioTest','ProcessRestoreTest'])await put(root,'apps/android/app/src/androidTest/java/dev/codex/mobile/'+suite+'.kt','class '+suite+' {\n@Test fun acceptedJourney() {}\n}');
 const stages=await impactStages(root,plan);const journey=stages.find(x=>x.id==='native-questions');
 assert.deepEqual(journey.args,['--question-answer-only','--csharp-server']);assert.equal(journey.tests.length,4);
 assert(!stages.find(x=>x.id==='native-apk').tests.some(x=>['QuestionAnswerFixtureTest','QuestionAnswerScenarioTest'].includes(x.suite)));
 const broad=await impactStages(root,{...plan,broadApk:true},{upgradeFrom:'previous.apk'});
 const upgrade=broad.find(stage=>stage.id==='native-smoke');
 assert.equal(upgrade.dotnet,true);assert.equal(upgrade.tests.length,2);
}));

test('state-changing composer and queue journeys receive fresh server fixtures',()=>fixture(async root=>{
 for(const suite of ['ComposerScenarioTest','LaunchReadyScenarioTest','QueueScenarioTest','DistributionScenarioTest','ProcessRestoreTest'])await put(root,'apps/android/app/src/androidTest/java/dev/codex/mobile/'+suite+'.kt','class '+suite+' {\n@Test fun acceptedJourney() {}\n}');
 const plan={checks:{node:[],csharp:[],native:['ComposerScenarioTest','QueueScenarioTest'],nativeDotnet:['ComposerScenarioTest','QueueScenarioTest'],performance:false,jvm:[]},targets:{client:true,apk:true},modules:[],inputs:[],policySha256:'policy'};
 const stages=await impactStages(root,plan);
 const apk=stages.find(x=>x.id==='native-apk');assert.equal(apk.dotnet,true);
 assert(apk.tests.every(x=>!['ComposerScenarioTest','LaunchReadyScenarioTest','QueueScenarioTest'].includes(x.suite)));
 for(const [id,flag,folder]of [['composer','--composer-send-only','composer-send'],['queue','--queue-layout-only','queue-layout']]){
  const matching=stages.filter(x=>x.args?.includes(flag));assert.equal(matching.length,1);
  assert.equal(matching[0].id,'native-'+id);assert.equal(matching[0].dotnet,true);
  assert.equal(matching[0].folder,'csharp-ui-'+folder);
  assert.deepEqual(matching[0].tests.map(x=>x.suite),id==='composer'?['ComposerScenarioTest','LaunchReadyScenarioTest']:['QueueScenarioTest']);
 }
}));

test('hosted runtime keeps one portable Desktop execution and binds its non-import source inputs',()=>fixture(async root=>{
 const hosted='tests/csharp-hosted-runtime.test.mjs', portable='tests/desktop-host.test.mjs';
 const plan={checks:{node:[hosted],csharp:[],nativeDotnet:[],desktop:true},targets:{client:false},inputs:[],modules:[]};
 const stages=await impactStages(root,plan), stage=stages.find(item=>item.kind==='node');
 assert.deepEqual(stage.files,[hosted,portable]);
 assert(!stages.some(item=>item.kind==='desktop'));
 assert((await impactStages(root,{...plan,checks:{...plan.checks,node:[]}})).some(item=>item.kind==='desktop'));
 for(const source of ['apps/desktop/tests/Program.cs','server/CodexMobile.Server/Program.cs','scripts/desktop-tools.lock.json','compatibility/windows-shared.json','global.json']){
  const before=await stageExecutionKey(root,stage);
  await put(root,source,'changed');
  assert.notEqual(await stageExecutionKey(root,stage),before,source);
 }
}));