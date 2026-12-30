import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile,writeFile,readdir,unlink} from 'node:fs/promises';
import path from 'node:path';
import {fixture,put,minimalClient,nativeRaw} from './impact-fixture.mjs';
import {git,hash,stable} from '../scripts/impact-util.mjs';
import {prepareDelivery,retainDelivery,validateDeliveryCandidate} from '../scripts/delivery.mjs';
import {beginDeliveryRequest} from '../scripts/delivery-timeline.mjs';
import {distributionPaths} from '../scripts/distribution.mjs';
import {createImpactPlan} from '../scripts/impact-plan.mjs';
import {gradleInvocation} from '../scripts/impact-command.mjs';
import {runImpactValidation,admitImpactValidation,explainImpactValidation} from '../scripts/impact-validation.mjs';
import {collectImpactStage} from '../scripts/impact-collect.mjs';
import {validateProof,readJson} from '../scripts/impact-proof.mjs';

function syntheticExecutor(clock,counts){return async(root,plan,stage,dir)=>{counts[stage.kind]=(counts[stage.kind]??0)+1;const outputs=[],emit=async(name,text)=>{const f=path.join(dir,name);await writeFile(f,text);outputs.push(path.relative(root,f).replaceAll('\\','/'));};await emit(stage.id+'.log',stage.kind==='specs'?'Totals: 1 passed, 0 failed (1 items)':'synthetic successful child');
 if(stage.kind==='build'){for(const [f,text]of [['apps/android/app/build/outputs/apk/preview/app-preview.apk','apk'],['apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk','test']]){await put(root,f,text);outputs.push(f);}}
 if(stage.kind==='security')await emit('security.json',stable({passed:true,validUntil:new Date(clock.value+10000).toISOString()}));
 if(stage.kind==='native'){const names=[];for(const item of stage.tests){const f=item.id+'.txt';await emit(f,nativeRaw(item.suite,item.test));names.push(f);}await emit('result.json',stable({passed:true,candidateApkSha256:hash('apk'),instrumentationApkSha256:hash('test'),serverRuntime:'dotnet',rawFiles:names}));}
 return {outputs};};}
const unitInspect=async()=>({sha256:hash('apk'),packageName:'test',signerSha256:'a'.repeat(64),versionCode:1,versionName:'unit'});
function hooks(clock,counts){return {executeStage:syntheticExecutor(clock,counts),collectorIdentity:'parser-v2',inspect:unitInspect,validateSecurity:async r=>{if(!r.passed||Date.parse(r.validUntil)<=clock.value)throw Error('security expired');return r;}};}
const admissionFile=root=>path.join(root,'.local/impact-validation/admission.json');
async function assertAdmissionPending(root,execution,state) {
 const admission=await readJson(admissionFile(root));
 assert.equal(admission.schema,2);
 assert.equal(admission.passed,false);
 assert.equal(admission.state,state);
 assert.equal(admission.planId,execution.planId);
 assert.equal(admission.attempt,execution.attempt);
 assert.equal(admission.finishedAt,execution.finishedAt);
 assert.deepEqual(admission.pendingManual,execution.pendingManual);
}

test('explain verifies the cached pair and expiry without restoring files or changing admission',()=>fixture(async root=>{
 await minimalClient(root);
 const clock={value:Date.now()-30000},counts={},options=hooks(clock,counts),plan=await createImpactPlan(root);
 const forecast=()=>explainImpactValidation(root,plan,options);
 assert.equal((await forecast()).apk,'run');
 await runImpactValidation(root,plan,options);
 await admitImpactValidation(root,options);
 const prior=await readFile(admissionFile(root));
 const executions={...counts};
 assert((await forecast()).stages.every(x=>x.action==='reuse'));
 clock.value+=20000;
 const expired=await forecast();
 assert.deepEqual(expired.stages.filter(x=>x.action==='run').map(x=>x.reason),['security-expired']);
 const file=path.join(root,distributionPaths.apk);
 await unlink(file);
 const cleaned=await forecast();
 assert.equal(cleaned.apk,'restore');
 assert.equal(cleaned.stages.find(x=>x.stage==='native-apk').action,'deferred');
 await assert.rejects(readFile(file),{code:'ENOENT'});
 await put(root,distributionPaths.apk,'different');
 assert.equal((await forecast()).apk,'run');
 assert.deepEqual(await readFile(admissionFile(root)),prior);
 assert.deepEqual(counts,executions);
}));

test('identical and security-expiry runs launch zero additional compile/native executors and retain original raw provenance',()=>fixture(async root=>{
 await minimalClient(root);const clock={value:Date.now()},counts={},options=hooks(clock,counts),plan=await createImpactPlan(root);
 const first=await runImpactValidation(root,plan,options);await admitImpactValidation(root,options);assert.equal(counts.build,1);assert.equal(counts.native,1);
 const second=await runImpactValidation(root,plan,options);assert.equal(counts.build,1);assert.equal(counts.native,1);assert(second.actions.every(x=>x.state==='reused'));
 clock.value+=20000;const third=await runImpactValidation(root,plan,options);assert.equal(counts.build,1);assert.equal(counts.native,1);assert.equal(counts.security,2);assert.deepEqual(third.proofs.filter(x=>x.stage!=='security').map(x=>x.reference.id),first.proofs.filter(x=>x.stage!=='security').map(x=>x.reference.id));
 const raw=await validateProof(root,third.proofs.find(x=>x.stage==='native-apk').reference);assert.equal(raw.producer,plan.producer);assert.equal(raw.executionSchema,2);await admitImpactValidation(root,options);
}));

test('a later owner request admits the retained execution after Gradle cleanup without any new worker',()=>fixture(async root=>{
 await minimalClient(root);
 const commit=message=>{
  git(root,['add','.']);
  git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm',message]);
  return git(root,['rev-parse','HEAD']).trim();
 };
 const source=commit('Tested product');
 const clock={value:Date.now()},counts={},options=hooks(clock,counts);
 options.inspect=async()=>({...await unitInspect(),versionName:'1.2.3'});
 const validate=(root,admission)=>validateDeliveryCandidate(root,admission,{inspect:options.inspect,security:options.validateSecurity});
 const admit=(root,extra)=>admitImpactValidation(root,{...options,...extra});
 await runImpactValidation(root,await createImpactPlan(root),options);
 const admission=await admit(root),before={...counts};
 const targets=['apk'],tag='v1.2.3',notesFile='.local/release-notes.md';
 await retainDelivery(root,{targets,tag},{validate});
 for(const file of [distributionPaths.apk,distributionPaths.testApk])await unlink(path.join(root,file));
 await put(root,notesFile,'# Русский\n## Изменения\nИсправлена загрузка истории.\n# English\n## Changes\nFixed history loading.\n');
 await beginDeliveryRequest(root,{targets});
 const plan=await prepareDelivery(root,{notesFile},{validate,admit});
 assert.equal(plan.tag,tag);
 assert.equal(plan.source,source);
 assert.equal((await readJson(admissionFile(root))).executionSha256,admission.executionSha256);
 assert.deepEqual(counts,before);
 assert.equal(await readFile(path.join(root,distributionPaths.testApk),'utf8'),'test');
 // A separate successful scope owns the current admission. The retained
 // release must remain independently verifiable without replacing that scope.
 const other=await createImpactPlan(root,{modules:['control']});
 await runImpactValidation(root,other,options);
 const separate=await admit(root);
 assert.notEqual(separate.planId,admission.planId);
 await unlink(path.join(root,'.local/impact-validation/build.json'));
 const resumed=await prepareDelivery(root,{tag,notesFile},{validate,admit});
 assert.equal(resumed.source,source);
 assert.equal((await readJson(admissionFile(root))).planId,separate.planId);
 assert.equal((await readJson(path.join(root,resumed.admission.file))).executionSha256,admission.executionSha256);
 assert.deepEqual(counts,before);
 for(const file of [distributionPaths.apk,distributionPaths.testApk])await unlink(path.join(root,file));
 await put(root,'README.md','Final download link');
 const publicationBase=commit('Update the release link');
 await assert.rejects(prepareDelivery(root,{tag,notesFile},{validate,admit}),/differs from tested plan/);
 await runImpactValidation(root,await createImpactPlan(root),options);
 const refreshed=await prepareDelivery(root,{tag,notesFile},{validate,admit});
 assert.equal(refreshed.publicationBase,publicationBase);
 assert.equal(refreshed.source,source);
 assert.equal(await readFile(path.join(root,distributionPaths.apk),'utf8'),'apk');
 assert.equal(await readFile(path.join(root,distributionPaths.testApk),'utf8'),'test');
 assert.deepEqual(counts,{...before,security:before.security+1});
}));

test('offline validation defers external checks and shares exact functional evidence with a normal run',()=>fixture(async root=>{
 await minimalClient(root);
 const matrix=await readJson(path.join(root,'contracts/test-impact.json'));
 matrix.modules.control.liveFcm=true;
 await put(root,'contracts/test-impact.json',stable(matrix));
 const plan=await createImpactPlan(root),clock={value:Date.now()},counts={};
 const options=hooks(clock,counts),worker=options.executeStage;
 const offline=await runImpactValidation(root,plan,{...options,offline:true,executeStage:async(...args)=>{
  const [,,,attempt,{workerEnvironment:env}]=args;
  assert.equal(env.RestoreSources,path.join(attempt,'offline-nuget-feed'));
  assert.deepEqual(await readdir(env.RestoreSources),[]);
  assert.equal(env.RestoreConfigFile,path.join(attempt,'offline-nuget.config'));
  assert.match(await readFile(env.RestoreConfigFile,'utf8'),/<clear\s*\/>/);
  assert.equal(env.CODEX_MOBILE_OFFLINE_VALIDATION,'1');
  assert.equal(env.RestoreIgnoreFailedSources,'false');
  assert(gradleInvocation(['assemblePreview'],env)[1].includes('--offline'));
  return worker(...args);
 }});
 assert.equal(offline.options.offline,true);assert.equal(offline.options.functionalOnly,true);
 assert.equal(offline.functionalPassed,true);assert.equal(offline.passed,false);
 assert.deepEqual(offline.pendingManual,['live-fcm','security']);
 assert.equal(counts.live,undefined);assert.equal(counts.security,undefined);
 await assertAdmissionPending(root,offline,'incomplete');
 await assert.rejects(admitImpactValidation(root,options),/incomplete/);
 const normal=await runImpactValidation(root,plan,{...options,collectStage:async (r,stage,proof,settings)=>
  stage.kind==='live'?{records:[{id:'synthetic-live',status:'passed'}]}:collectImpactStage(r,stage,proof,settings)});
 assert.equal(normal.passed,true);assert.equal(counts.live,1);assert.equal(counts.security,1);
 for(const proof of offline.proofs)assert.equal(normal.proofs.find(row=>row.stage===proof.stage).reference.id,proof.reference.id);
}));

test('functional-only can never admit delivery and a normal continuation executes only security',()=>fixture(async root=>{
 await minimalClient(root);const clock={value:Date.now()},counts={},options=hooks(clock,counts),plan=await createImpactPlan(root);
 const first=await runImpactValidation(root,plan,{...options,functionalOnly:true});assert.equal(first.passed,false);assert.equal(counts.security,undefined);await assert.rejects(admitImpactValidation(root,options),/incomplete/);
 await assertAdmissionPending(root,first,'incomplete');
 const before={...counts},second=await runImpactValidation(root,plan,options);assert.equal(second.passed,true);assert.equal(counts.build,before.build);assert.equal(counts.native,before.native);assert.equal(counts.security,1);
 await assertAdmissionPending(root,second,'awaiting-admission');
 const executionBytes=await readFile(path.join(root,'.local/impact-validation/execution.json'));
 const admitted=await admitImpactValidation(root,options);
 assert.equal(admitted.schema,1);
 assert.equal(admitted.kind,'impact-admission');
 assert.equal(admitted.passed,true);
 assert.equal(admitted.executionSha256,hash(executionBytes));
 assert.equal(await readFile(admissionFile(root),'utf8'),stable(admitted));
}));

test('admission rejects execution bytes replaced while collecting proof',()=>fixture(async root=>{
 await put(root,'README.md','changed');
 const options=hooks({value:Date.now()},{}),plan=await createImpactPlan(root);
 const execution=await runImpactValidation(root,plan,options);
 const executionFile=path.join(root,'.local/impact-validation/execution.json');
 const original=await readFile(executionFile,'utf8');
 const replacement=original+'\n';
 await assert.rejects(admitImpactValidation(root,{...options,collectStage:async (r,stage,proof,settings)=>{
  const result=await collectImpactStage(r,stage,proof,settings);
  if(stage.kind==='security')await writeFile(executionFile,replacement);
  return result;
 }}),/execution.*changed/i);
 assert.equal(await readFile(executionFile,'utf8'),replacement);
 await assertAdmissionPending(root,execution,'awaiting-admission');
 await assert.rejects(readFile(path.join(root,'.local/validation-runner.lock')),{code:'ENOENT'});
}));

test('collector repair recollects a successful archived child without repeating its execution',()=>fixture(async root=>{
 await put(root,'README.md','changed');const clock={value:Date.now()},counts={},options=hooks(clock,counts),plan=await createImpactPlan(root);await assert.rejects(runImpactValidation(root,plan,{...options,collectorIdentity:'broken-parser',collectStage:async()=>{throw Error('collector expected wrong file');}}),/wrong file/);
 const index=await readJson(path.join(root,'.local/impact-validation/specs-last.json')),oldRaw=await validateProof(root,index.reference);assert.equal(oldRaw.phase,'raw-exit');assert.equal(counts.specs,1);
 const resumed=await runImpactValidation(root,plan,options);assert.equal(counts.specs,1);assert.equal(resumed.proofs.find(x=>x.stage==='specs').reference.id,index.reference.id);assert.equal(resumed.proofs.find(x=>x.stage==='specs').collection.collector,'parser-v2');await admitImpactValidation(root,options);
}));

test('missing or modified archived evidence prevents admission and forced failures invalidate old green',()=>fixture(async root=>{
 await put(root,'README.md','changed');const clock={value:Date.now()},counts={},options=hooks(clock,counts),plan=await createImpactPlan(root);const first=await runImpactValidation(root,plan,options),p=await validateProof(root,first.proofs[0].reference);await writeFile(path.join(root,p.outputs[0].file),'tampered');await assert.rejects(admitImpactValidation(root,options),/raw output/);
 await assert.rejects(runImpactValidation(root,plan,{...options,force:true,executeStage:async()=>{throw Error('child failed');}}),/child failed/);await assert.rejects(admitImpactValidation(root,options),/incomplete/);await assert.rejects(readFile(path.join(root,'.local/impact-validation/specs-last.json')),/ENOENT/);
}));
