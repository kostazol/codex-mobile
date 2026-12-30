import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile,writeFile,rm,mkdtemp,mkdir} from 'node:fs/promises';
import {spawnSync} from 'node:child_process';
import {setTimeout as delay} from 'node:timers/promises';
import path from 'node:path';
import {tmpdir} from 'node:os';
import {fileURLToPath} from 'node:url';
import {fixture,put} from './impact-fixture.mjs';
import {prepareNodeSources,nodeExecutionRecords} from '../scripts/impact-node.mjs';
import {buildCacheMatches,requirePreparedImpactApk,stageExecutionKey} from '../scripts/impact-validation.mjs';
import {compileInputs,fixtureSourceInputs} from '../scripts/impact-inputs.mjs';
import {distributionPaths} from '../scripts/distribution.mjs';
import {assertDeliveryOrigin,validateDeliveryCandidate} from '../scripts/delivery.mjs';
import {git,hash,stable,createImpactPlan} from '../scripts/impact-plan.mjs';
import {featureSourceDigest} from '../scripts/feature-baseline.mjs';
import {archiveProof,validateProof} from '../scripts/impact-proof.mjs';
import {collectImpactStage} from '../scripts/impact-collect.mjs';
import {nativeRunnerArguments,run as runNative} from '../scripts/impact-executors/native.mjs';
import {run as runPerformance} from '../scripts/impact-executors/performance.mjs';
const reporter=new URL('../scripts/impact-node-reporter.mjs',import.meta.url).href;
test('signed upgrade arguments stay on selected native journeys while current APK profiles retain every scenario',()=>{
 const options={upgradeFrom:'accepted-52.apk',baselineTests:'accepted-52-tests.apk'};
 for(const dotnet of [false,true]){
  const args=nativeRunnerArguments({kind:'native',dotnet},['--impact-selection','selected.json'],'.local/evidence',options);
  assert.deepEqual(args.slice(args.indexOf('--upgrade-from')),['--upgrade-from',options.upgradeFrom,'--baseline-test-apk',options.baselineTests,'--baseline-modern-ui']);
 }
 for(const [kind,args]of [['legacy-ui',['--composer-send-only']],['legacy-ui',['--queue-layout-only']],['legacy-ui',['--question-answer-only']],['live',['--push-live-only','--csharp-server']]]){
  const actual=nativeRunnerArguments({kind},args,'.local/evidence',options);
  assert.deepEqual(actual,['scripts/ui.mjs',...args,'--prepared-apk','--evidence-dir','.local/evidence']);
 }
 assert.equal(nativeRunnerArguments({kind:'native'},['--impact-selection','selected.json'],'.local/evidence',{}).includes('--upgrade-from'),false);
});
test('live FCM rejects externally selected emulators and phones before preparing a run', () => {
 const root = fileURLToPath(new URL('../', import.meta.url));
 for (const serial of ['emulator-5554', 'synthetic-phone']) {
  // This evidence directory is independently forbidden, so a broken guard cannot start a run.
  const result = spawnSync(process.execPath, ['scripts/ui.mjs', '--push-live-only', '--serial', serial, '--evidence-dir', 'tests'], {
   cwd: root, encoding: 'utf8', env: { ...process.env, GITHUB_ACTIONS: 'false' }, timeout: 10000, windowsHide: true,
  });
  assert.ifError(result.error);
  assert.equal(result.status, 1);
  assert.match(result.stderr, /Live FCM diagnostics require the isolated test-owned emulator/);
 }
});
test('native and performance executors keep the runner responsive and join the owned child before collecting output', {timeout:30000}, ()=>fixture(async root=>{
 await put(root,'services/bff/main.ts','export const synthetic = true;');
 await put(root,'contracts/types.ts','export type Synthetic = boolean;');
 await put(root,'tsconfig.json',JSON.stringify({compilerOptions:{types:[]}}));
 git(root,['add','services/bff/main.ts','contracts/types.ts','tsconfig.json']);
 git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','synthetic local oracle']);
 await put(root,'contracts/legacy-reference.json',stable({schema:1,revision:git(root,['rev-parse','HEAD']).trim(),paths:['services/bff','contracts/types.ts','services/push-relay','tsconfig.json']}));
 await put(root,'artifacts/feature-fixtures/android/fixture.json','{}');
 await put(root,'.local/impact-fixtures.json',stable({schema:1,inputs:await fixtureSourceInputs(root),outputs:[{name:'fixture.json',sha256:hash('{}')}]}));
 await put(root,'scripts/ui.mjs',`
import {access,mkdir,writeFile} from 'node:fs/promises';
import {setTimeout as delay} from 'node:timers/promises';
import path from 'node:path';
const index=process.argv.indexOf('--evidence-dir');
if(index<0)throw Error('Missing owned evidence directory');
const directory=process.argv[index+1];
await mkdir(directory,{recursive:true});
console.log('Owned synthetic child started');
await writeFile(path.join(directory,'ready'),String(process.pid));
const deadline=performance.now()+6000;
while(true){
 try{await access(path.join(directory,'release'));break;}
 catch(error){if(error.code!=='ENOENT')throw error;}
 if(performance.now()>deadline)throw Error('Parent did not observe the owned child');
 await delay(15);
}
await writeFile(path.join(directory,'journey.txt'),'Synthetic raw output');
await writeFile(path.join(directory,'result.json'),JSON.stringify({passed:true,rawFiles:['journey.txt']}));
await writeFile(path.join(directory,'performance-capture.json'),'{}');
console.log('Owned synthetic child drained');
`);
 const executors=[
  [runNative,{id:'native-queue',kind:'legacy-ui',args:['--queue-layout-only','--csharp-server']}],
  [runPerformance,{id:'performance-before',kind:'performance',mode:'before'}],
 ];
 for(const [executeStage,stage] of executors){
  const relative='.local/impact-validation/runs/synthetic-'+stage.id;
  const artifactDirectory=relative+'/'+stage.id+'-artifacts';
  const directory=path.join(root,relative),artifacts=path.join(root,artifactDirectory);
  await mkdir(directory,{recursive:true});
  let settled=false;
  const completion=executeStage(root,{},stage,directory,{}).then(value=>({value}),error=>({error})).finally(()=>{settled=true;});
  try{
   let pid;
   while(!settled&&!pid){
    const ready=await readFile(path.join(artifacts,'ready'),'utf8').catch(error=>{if(error.code!=='ENOENT')throw error;return '';});
    if(/^\d+$/.test(ready))pid=Number(ready);
    else await Promise.race([completion,delay(15)]);
   }
   assert.ok(pid&&!settled, 'Runner must observe child readiness before its process exits');
   assert.doesNotThrow(()=>process.kill(pid,0), 'Owned child must still be alive when its readiness is observed');
   await writeFile(path.join(artifacts,'release'),'observed');
   const {value,error}=await completion;
   if(error)throw error;
   const log=relative+'/'+stage.id+'.log';
   const raw=stage.kind==='performance'?'performance-capture.json':'journey.txt';
   assert.deepEqual(value.outputs,[log,artifactDirectory+'/result.json',artifactDirectory+'/'+raw]);
   assert.equal((await readFile(path.join(root,log),'utf8')).replaceAll('\r','').trim(),'Owned synthetic child started\nOwned synthetic child drained');
  }finally{
   if(!settled)await put(root,artifactDirectory+'/release','cleanup');
   await completion;
  }
 }
}));
const run=(root,files)=>{const env={...process.env};delete env.NODE_TEST_CONTEXT;const result=spawnSync(process.execPath,['--test','--test-reporter='+reporter,...files],{cwd:root,encoding:'utf8',env});assert.equal(result.status,0,result.stderr+result.stdout);return result.stdout.trim().split(/\r?\n/).map(x=>JSON.parse(x));};
test('deleted TS tests cannot execute stale emitted passing JavaScript',()=>fixture(async root=>{await put(root,'dist/tests/deleted.test.js','passing stale artifact');await assert.rejects(prepareNodeSources(root,['tests/deleted.test.ts']),/Missing selected Node source/);}));
test('selected TS outputs are removed before recompilation',()=>fixture(async root=>{await put(root,'tests/selected.test.ts','source');await put(root,'dist/tests/selected.test.js','old');await prepareNodeSources(root,['tests/selected.test.ts']);await assert.rejects(readFile(path.join(root,'dist/tests/selected.test.js')),/ENOENT/);}));
test('real Node reporter requires named checks in every selected file and retains accepted selected names',()=>fixture(async root=>{
 await put(root,'tests/real.test.mjs',"import test from 'node:test';test('accepted check',()=>{});");await put(root,'tests/empty.test.mjs',"import 'node:assert/strict';");
 const baseline={schema:1,features:[{id:'synthetic',behavior:'Synthetic accepted case',checks:[{layer:'node',suite:'real.test.mjs',test:'accepted check'}]}]};
 const events=run(root,['tests/real.test.mjs']);const records=nodeExecutionRecords(root,['tests/real.test.mjs'],events,baseline);assert.equal(records.length,1);assert.equal(records[0].test,'accepted check');
 assert.throws(()=>nodeExecutionRecords(root,['tests/real.test.mjs','tests/empty.test.mjs'],run(root,['tests/real.test.mjs','tests/empty.test.mjs']),baseline),/No named Node checks|Node file summary/);
 const missing=structuredClone(baseline);missing.features[0].checks[0].test='deleted accepted check';assert.throws(()=>nodeExecutionRecords(root,['tests/real.test.mjs'],events,missing),/did not run/);
 await put(root,'tests/real.test.mjs',"import test from 'node:test';test.skip('accepted check',()=>{});");assert.throws(()=>nodeExecutionRecords(root,['tests/real.test.mjs'],run(root,['tests/real.test.mjs']),baseline),/skipped/);
}));
test('combined Node and C# collection requires the owned TRX and each selected C# class',()=>fixture(async root=>{
 const file='tests/server-migration.test.mjs';
 await put(root,file,"import test from 'node:test';test('foundation',()=>{});");
 const stage={id:'node-csharp',kind:'node',files:[file],csharpClasses:['SelectedTests']};
 const log='artifacts/node-csharp.log',trx='artifacts/server-trx/report.trx';
 await put(root,log,run(root,[file]).map(event=>JSON.stringify(event)).join('\n'));
 const passing='<TestRun><TestDefinitions><UnitTest id="case"><TestMethod className="CodexMobile.Tests.SelectedTests"/></UnitTest></TestDefinitions><Results><UnitTestResult testId="case" outcome="Passed"/></Results><ResultSummary><Counters total="1" passed="1" executed="1"/></ResultSummary></TestRun>';
 await put(root,trx,passing);
 const collect=async files=>{
  const reference=await archiveProof(root,{stage:stage.id,passed:true,executionSchema:2,phase:'raw-exit',processExitCode:0,executionRoot:root},[log,...files]);
  return collectImpactStage(root,stage,await validateProof(root,reference));
 };
 const result=await collect([trx]);
 assert.equal(result.records[0].test,'foundation');
 assert.deepEqual(result.csharp,{records:[{id:'SelectedTests',status:'passed'}],testCount:1});
 await assert.rejects(collect([]),/Missing or duplicate owned C# TRX/);
 await assert.rejects(collect([trx,trx]),/Missing or duplicate owned C# TRX/);
 await put(root,'artifacts/stale.trx',passing);
 await assert.rejects(collect(['artifacts/stale.trx']),/Missing or duplicate owned C# TRX/);
 await put(root,trx,passing.replace('SelectedTests','OtherTests'));
 await assert.rejects(collect([trx]),/Required test did not execute: SelectedTests/);
 await put(root,trx,passing.replace('outcome="Passed"','outcome="NotExecuted"'));
 await assert.rejects(collect([trx]),/Incomplete executed C# results/);
}));
test('C# native and live keys change with implementation while reference APK key is unaffected',()=>fixture(async root=>{
 await put(root,'apps/android/app/build/outputs/apk/preview/app-preview.apk','apk');await put(root,'apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk','tests');await put(root,'server/Example.cs','one');
 const stages=[{kind:'native',dotnet:true,baseKey:'same'},{kind:'live',baseKey:'same'},{kind:'native',dotnet:false,baseKey:'same'}],before=await Promise.all(stages.map(s=>stageExecutionKey(root,s)));
 await put(root,'server/Example.cs','two');const after=await Promise.all(stages.map(s=>stageExecutionKey(root,s)));assert.notEqual(after[0],before[0]);assert.notEqual(after[1],before[1]);assert.equal(after[2],before[2]);
}));
test('overwritten APK or instrumentation invalidates compilation reuse while expired security remains separate',()=>fixture(async root=>{
 const apk='apps/android/app/build/outputs/apk/preview/app-preview.apk',tests='apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk';await put(root,apk,'apk');await put(root,tests,'tests');const proof={distribution:{sha256:hash('apk')},testsSha256:hash('tests')},security=async()=>({});
 assert.equal(await buildCacheMatches(root,proof,security),true);await put(root,apk,'other');assert.equal(await buildCacheMatches(root,proof,security),false);await put(root,apk,'apk');await put(root,tests,'other');assert.equal(await buildCacheMatches(root,proof,security),false);await put(root,tests,'tests');assert.equal(await buildCacheMatches(root,proof,async()=>{throw Error('expired');}),true);
}));
test('prepared APK index cannot rebind another APK or changed compile inputs to an old execution',()=>fixture(async root=>{
 const apk=distributionPaths.apk,tests=distributionPaths.testApk,index='.local/impact-validation/build.json';
 await put(root,apk,'apk');await put(root,tests,'tests');
 const inputs=await compileInputs(root),key=hash('build stage');
 const execution=await archiveProof(root,{stage:'apk-build',key,passed:true,executionSchema:2,phase:'raw-exit',processExitCode:0,
  compileInputs:inputs,candidateApkSha256:hash('apk'),instrumentationApkSha256:hash('tests')},[apk,tests]);
 const build={schema:2,compileInputs:inputs,apkSha256:hash('apk'),testsSha256:hash('tests'),key,execution};
 await put(root,index,stable(build));assert.equal((await requirePreparedImpactApk(root)).apkSha256,build.apkSha256);
 const retainedBuild={executionId:execution.id,apkSha256:build.apkSha256,testsSha256:build.testsSha256};
 await rm(path.join(root,apk));
 await assert.rejects(requirePreparedImpactApk(root),{code:'ENOENT'});
 await assert.rejects(requirePreparedImpactApk(root,{retainedBuild:{...retainedBuild,executionId:hash('another')}}),/Retained APK pair/);
 await put(root,tests,'other');
 await assert.rejects(requirePreparedImpactApk(root,{retainedBuild}),/bytes changed/);
 await assert.rejects(readFile(path.join(root,apk)),{code:'ENOENT'});
 assert.equal(await readFile(path.join(root,tests),'utf8'),'other');
 await rm(path.join(root,tests));
 await requirePreparedImpactApk(root,{retainedBuild});
 assert.equal(await readFile(path.join(root,apk),'utf8'),'apk');
 assert.equal(await readFile(path.join(root,tests),'utf8'),'tests');
 await put(root,apk,'replacement');await put(root,index,stable({...build,apkSha256:hash('replacement')}));
 await assert.rejects(requirePreparedImpactApk(root),/archived execution/);
 await put(root,apk,'apk');await put(root,'apps/android/app/src/main/Example.kt','new production source');
 await put(root,index,stable({...build,compileInputs:await compileInputs(root)}));
 await assert.rejects(requirePreparedImpactApk(root),/archived execution/);
}));
test('collection consumes the same verified raw text and rejects a later replacement on a fresh read',()=>fixture(async root=>{
 const output='artifacts/specs.log',stage={id:'specs',kind:'specs'};
 await put(root,output,'Incomplete execution');
 const reference=await archiveProof(root,{passed:true,executionSchema:2,phase:'raw-exit',processExitCode:0},[output]);
 const verifiedText=new Map(),proof=await validateProof(root,reference,{verifiedText});
 await put(root,proof.outputs[0].file,'Totals: 1 passed, 0 failed (1 items)');
 await assert.rejects(collectImpactStage(root,stage,proof,{verifiedText}),/Incomplete strict specification/);
 await assert.rejects(collectImpactStage(root,stage,proof),/Modified or missing raw output/);
}));
test('proof verification checks every batch and preserves the first failure and verified text order',()=>fixture(async root=>{
 const files=Array.from({length:10},(_,index)=>`artifacts/raw-${index}.${index===1?'bin':'txt'}`);
 for(const [index,file] of files.entries())await put(root,file,`original-${index}`);
 const reference=await archiveProof(root,{passed:true},files);
 const verifiedText=new Map(),proof=await validateProof(root,reference,{verifiedText});
 assert.deepEqual([...verifiedText.keys()],proof.outputs.filter((_,index)=>index!==1).map(output=>output.file));
 assert.equal(verifiedText.get(proof.outputs[9].file),'original-9');
 await put(root,proof.outputs[9].file,'changed');
 await assert.rejects(validateProof(root,reference),/Modified or missing raw output/);
 await put(root,proof.outputs[2].file,'changed');
 await rm(path.join(root,proof.outputs[3].file));
 const partial=new Map();
 await assert.rejects(validateProof(root,reference,{verifiedText:partial}),/Modified or missing raw output/);
 assert.deepEqual([...partial],[[proof.outputs[0].file,'original-0']]);
}));
test('delivery checks strict repository origin without lookalike hosts or credential URLs',()=>{
 for(const origin of ['https://github.com/example-owner/preview.git','git@github.com:example-owner/preview.git','ssh://git@github.com/example-owner/preview.git'])assert.doesNotThrow(()=>assertDeliveryOrigin(origin,'example-owner/preview'));
 for(const origin of ['https://evilgithub.com/example-owner/preview.git','https://github.com.evil.invalid/example-owner/preview','https://token@github.com/example-owner/preview.git','git@github.com:other/project.git'])assert.throws(()=>assertDeliveryOrigin(origin,'example-owner/preview'));
});
test('delivery is read-only and rejects omitted proofs, failed latest attempt or active validation',()=>fixture(async root=>{
 await put(root,'artifacts/raw.txt','raw');const reference=await archiveProof(root,{stage:'node',key:'key',passed:true,executionSchema:2,phase:'raw-exit',processExitCode:0},['artifacts/raw.txt']);const proofs=[{stage:'node',key:'key',reference,collection:{passed:true}}];let execution=stable({schema:2,passed:true,planId:'plan',proofs});const securityBytes=stable({schema:1,synthetic:true}),securitySha=hash(securityBytes),securityFile='.local/impact-validation/objects/'+securitySha;await put(root,securityFile,securityBytes);await put(root,'.local/impact-validation/execution.json',execution);const policy=JSON.parse(await readFile(path.join(root,'contracts/test-impact.json'),'utf8'));
 const admission={schema:1,kind:'impact-admission',executionSchema:2,security:{file:securityFile,sha256:securitySha},passed:true,planId:'plan',executionSha256:hash(execution),proofs,sourceSha256:await featureSourceDigest(root),policySha256:hash(stable(policy)),distribution:null};let securityCalls=0;const hooks={security:async()=>{securityCalls++;},inspect:async()=>{throw Error('Source-only delivery must not inspect/build an APK');}};
 assert.equal(await validateDeliveryCandidate(root,admission,hooks),null);assert.equal(securityCalls,1);
 await assert.rejects(validateDeliveryCandidate(root,{...admission,proofs:[]},hooks),/omits/);await put(root,'.local/validation-runner.lock','synthetic');await assert.rejects(validateDeliveryCandidate(root,admission,hooks),/running/);await rm(path.join(root,'.local/validation-runner.lock'));await put(root,'.local/impact-validation/execution.json',stable({passed:false}));await assert.rejects(validateDeliveryCandidate(root,admission,hooks),/incomplete/);
}));
test('changed C# test classes are automatically included in the selected plan',()=>fixture(async root=>{await put(root,'server/CodexMobile.Tests/NewPushTests.cs','public class NewPushTests {}');const plan=await createImpactPlan(root);assert(plan.checks.csharp.includes('NewPushTests'));}));
test('deleting an unmapped accepted native class still selects it and cannot silently disappear',()=>fixture(async root=>{const name='apps/android/app/src/androidTest/java/dev/codex/mobile/UnmappedScenarioTest.kt';await put(root,name,'class UnmappedScenarioTest { @Test fun originalCheck() {} }');const {git}=await import('../scripts/impact-plan.mjs');git(root,['add',name]);git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','native baseline']);const base=git(root,['rev-parse','HEAD']).trim();await rm(path.join(root,name));const plan=await createImpactPlan(root,{base});assert(plan.checks.native.includes('UnmappedScenarioTest'));}));

test('selected native cases restore the paired baseline between stateful methods without skipping assertions',async()=>{
 const {runSelectedNative}=await import('../scripts/impact-native.mjs');
 let state,baseline;const calls=[];
 const tests=[{suite:'ComposerScenarioTest',id:'composer'},{suite:'DictationScenarioTest',id:'dictation'}];
 await runSelectedNative(tests,{stop:async()=>calls.push('stop'),capture:async()=>{baseline={chat:'chat-01',plugin:false};calls.push('capture');},
 restore:async id=>{state=structuredClone(baseline);calls.push('restore:'+id);},run:async item=>{
  assert.deepEqual(state,baseline);calls.push('run:'+item.id);if(item.id==='composer')state={chat:'chat-03',plugin:true};
 }});
 assert.deepEqual(calls,['stop','capture','stop','restore:baseline','stop','restore:composer','run:composer','stop','restore:dictation','run:dictation']);
 let ran=false;await assert.rejects(runSelectedNative([{suite:'Any',id:'case'}],{stop:async()=>{},capture:async()=>{},restore:async()=>{throw Error('baseline unavailable');},run:async()=>{ran=true;}}),/baseline unavailable/);assert.equal(ran,false);
});
