import test from 'node:test';import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFile,writeFile,mkdir,copyFile,utimes} from 'node:fs/promises';import path from 'node:path';
import {fixture,put,minimalClient,nativeRaw} from './impact-fixture.mjs';
import {hash,stable,sourceFiles} from '../scripts/impact-util.mjs';
import {createImpactPlan} from '../scripts/impact-plan.mjs';
import {stageExecutionKey} from '../scripts/impact-stages.mjs';
import {compileInputs,fixtureSourceInputs} from '../scripts/impact-inputs.mjs';
import {distributionPaths} from '../scripts/distribution.mjs';
import {requireCachedGradleDistribution} from '../scripts/impact-command.mjs';
import {ensureFixtureAssets} from '../scripts/impact-fixtures.mjs';
import {collectImpactStage,parseJvm,parseTrx} from '../scripts/impact-collect.mjs';
import {requirePassingLint} from '../scripts/impact-xml.mjs';
import {archiveProof,validateProof,readJson} from '../scripts/impact-proof.mjs';
import {captureNativeOutputs,ownedNativeEvidenceDirectory} from '../scripts/impact-artifacts.mjs';
import {beginDeliveryRequest,readDeliveryRequest,bindDeliveryCandidate,completeDeliveryTarget,deliveryTiming,recordServerDelivery,recordPublishedDelivery} from '../scripts/delivery-timeline.mjs';
const rootRepo=process.cwd();
async function copyTooling(root){for(const f of (await sourceFiles(rootRepo)).filter(f=>f.startsWith('scripts/')&&/\.(?:mjs|json|lock|java)$/.test(f))){await mkdir(path.dirname(path.join(root,f)),{recursive:true});await copyFile(path.join(rootRepo,f),path.join(root,f));}}
test('delivery and collector source changes preserve actual C# JVM compilation and native execution keys',()=>fixture(async root=>{
 await copyTooling(root);await minimalClient(root);await put(root,'apps/android/app/src/main/Example.kt','one');await put(root,'apps/android/app/build.gradle.kts','versionCode = 1');await put(root,'server/Example.cs','one');await put(root,'apps/android/app/build/outputs/apk/preview/app-preview.apk','apk');await put(root,'apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk','test');
 const stages=[{kind:'server',classes:['Example']},{kind:'jvm',classes:['Example']},{kind:'build'},{kind:'native',dotnet:false},{kind:'native',dotnet:true},{kind:'live'}],keys=()=>Promise.all(stages.map(s=>stageExecutionKey(root,s))),before=await keys();
 await put(root,'scripts/delivery.mjs',(await readFile(path.join(root,'scripts/delivery.mjs'),'utf8'))+'\n// delivery-only change\n');assert.deepEqual(await keys(),before);
 await put(root,'scripts/impact-collect.mjs',(await readFile(path.join(root,'scripts/impact-collect.mjs'),'utf8'))+'\n// collector-only change\n');assert.deepEqual(await keys(),before);
 await put(root,'server/Example.cs','two');const server=await keys();for(const i of [0,4,5])assert.notEqual(server[i],before[i]);for(const i of [1,2,3])assert.equal(server[i],before[i]);
 const peerPath='scripts/android-source-peer.mjs';
 await put(root,peerPath,(await readFile(path.join(root,peerPath),'utf8'))+'\n// synthetic C# fixture peer change\n');
 const peer=await keys();for(const i of [0,1,2,3])assert.equal(peer[i],server[i]);for(const i of [4,5])assert.notEqual(peer[i],server[i]);
 await put(root,'scripts/ui.mjs',(await readFile(path.join(root,'scripts/ui.mjs'),'utf8'))+'\n// real native runner change\n');const native=await keys();for(const i of [0,1,2])assert.equal(native[i],peer[i]);for(const i of [3,4,5])assert.notEqual(native[i],peer[i]);
}));

test('APK and JVM identities exclude runtime Push configuration while live FCM binds it',()=>fixture(async root=>{
 await copyTooling(root);await minimalClient(root);await put(root,'apps/android/app/build.gradle.kts','versionCode = 1');await put(root,'config/push-public.json','{}');
 const queue='artifacts/feature-fixtures/android/queue-compatibility.json', jvm={kind:'jvm',classes:['Example']};
 await put(root,queue,'{}');
 await put(root,'.local/impact-fixtures.json',stable({schema:1,inputs:await fixtureSourceInputs(root),outputs:[{name:path.basename(queue),sha256:hash('{}')}]}));
 await ensureFixtureAssets(root,path.join(root,'.local/fixture-check.log'),{reuseOnly:true});
 let previous=await compileInputs(root);const originalJvm=await stageExecutionKey(root,jvm);
 await put(root,'artifacts/feature-fixtures/csharp-chat-observed.json','obsolete non-Android output');
 assert.deepEqual(await compileInputs(root),previous);assert.equal(await stageExecutionKey(root,jvm),originalJvm);
 const inspection='scripts/native-artifacts.mjs';
 await put(root,inspection,(await readFile(path.join(root,inspection),'utf8'))+'\n// Mapping retention change\n');
 assert.deepEqual(await compileInputs(root),previous);
 assert.equal(await stageExecutionKey(root,jvm),originalJvm);
 await put(root,queue,'{"vector":"changed"}');
 await assert.rejects(ensureFixtureAssets(root,path.join(root,'.local/fixture-check.log'),{reuseOnly:true}),/assets changed before JVM execution/);
 assert.notEqual(await stageExecutionKey(root,jvm),originalJvm);
 const changed=await compileInputs(root);assert.notEqual(changed.sha256,previous.sha256,queue);previous=changed;
 await put(root,distributionPaths.apk,'apk');
 await put(root,distributionPaths.testApk,'test');
 const live={kind:'live'}, beforeLive=await stageExecutionKey(root,live), beforeJvm=await stageExecutionKey(root,jvm);
 await put(root,'config/push-public.json','{"project":"changed"}');
 assert.deepEqual(await compileInputs(root),previous);
 assert.equal(await stageExecutionKey(root,jvm),beforeJvm);
 assert.notEqual(await stageExecutionKey(root,live),beforeLive);
 await put(root,'.local/push-public.json','{"project":"deployment-specific"}');
 assert.deepEqual(await compileInputs(root),previous);
 assert.equal(await stageExecutionKey(root,jvm),beforeJvm);
 for(const [f,value]of [['scripts/native-artifact-tools.mjs','changed pinned tool selection'],['scripts/java/InferInstrumentationKeeps.java','changed Java generator'],['apps/android/app/build.gradle.kts','versionCode = 2'],['.local/signing/debug.keystore','other local key']]){await put(root,f,value);const next=await compileInputs(root);assert.notEqual(next.sha256,previous.sha256,f);previous=next;}
}));

test('Gradle keep inference declares its local tool imports as task inputs',async()=>{
 const gradle=await readFile(path.join(rootRepo,'apps/android/app/build.gradle.kts'),'utf8');
 const includes=/toolingInputs\.from\(fileTree\(scripts\) \{ include\(([^)]+)\)/.exec(gradle);
 assert.ok(includes,'Missing Gradle keep inference inputs');
 const declared=new Set([...includes[1].matchAll(/"([^"]+)"/g)].map(match=>match[1]));
 for(const name of ['instrumentation-keeps.mjs','native-artifact-tools.mjs']){
  const source=await readFile(path.join(rootRepo,'scripts',name),'utf8');
  for(const [,dependency] of source.matchAll(/^import .+ from '\.\/([^']+)';/gm))
   assert.ok(declared.has(dependency),name+' imports an undeclared Gradle input: '+dependency);
 }
});

test('offline Gradle preflight reads the tracked checksum key and rejects missing cached tools',()=>fixture(async root=>{
 const wrapper='apps/android/gradle/wrapper/gradle-wrapper.properties',lock='scripts/toolchain.lock.json';
 for(const name of [wrapper,lock])await put(root,name,await readFile(path.join(rootRepo,name)));
 const {gradle}=await readJson(path.join(root,lock));
 const hashKey=BigInt('0x'+createHash('md5').update(gradle.url).digest('hex')).toString(36);
 const home='.local/gradle',folder=home+`/wrapper/dists/gradle-${gradle.version}-bin/`+hashKey;
 await put(root,folder+`/gradle-${gradle.version}-bin.zip.ok`,'cached');
 await assert.rejects(requireCachedGradleDistribution(root,path.join(root,home)),/already bootstrapped/);
 await put(root,folder+`/gradle-${gradle.version}/lib/gradle-launcher-${gradle.version}.jar`,'cached launcher');
 await requireCachedGradleDistribution(root,path.join(root,home));
 await put(root,wrapper,(await readFile(path.join(root,wrapper),'utf8')).replace(gradle.checksum,'0'.repeat(64)));
 await assert.rejects(requireCachedGradleDistribution(root,path.join(root,home)),/pinned Gradle wrapper/);
}));

test('controlled performance evidence binds the producer inputs and the two exact execution IDs',()=>fixture(async root=>{
 await minimalClient(root);
 await put(root,'apps/android/app/build/outputs/apk/preview/app-preview.apk','apk');
 await put(root,'apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk','test');
 const producer={kind:'performance',mode:'before'},previous=await stageExecutionKey(root,producer);
 await put(root,'apps/android/app/src/main/Example.kt','changed target input');
 assert.notEqual(await stageExecutionKey(root,producer),previous);
 const stage={kind:'performance-check'};
 await assert.rejects(stageExecutionKey(root,stage),/both original cohort execution IDs/);
 stage.performanceExecutionIds={before:hash('before'),measure:hash('measure')};
 const pair=await stageExecutionKey(root,stage);
 stage.performanceExecutionIds.measure=hash('rerun measure');
 assert.notEqual(await stageExecutionKey(root,stage),pair);
 stage.performanceExecutionIds.before=stage.performanceExecutionIds.measure;
 await assert.rejects(stageExecutionKey(root,stage),/both original cohort execution IDs/);
}));

test('XML collectors reject truncation skipped cases and inconsistent counters',()=>{
 const junit='<testsuite tests="1" failures="0" errors="0" skipped="0"><testcase classname="dev.codex.mobile.Example" name="case"/></testsuite>';
 assert.equal(parseJvm(junit).length,1);for(const text of [junit.replace('</testsuite>',''),junit.replace('tests="1"','tests="2"'),junit.replace('skipped="0"','skipped="1"')])assert.throws(()=>parseJvm(text));
 const trx='<TestRun><TestDefinitions><UnitTest id="one"><TestMethod className="CodexMobile.Tests.Example"/></UnitTest></TestDefinitions><Results><UnitTestResult testId="one" outcome="Passed"/></Results><ResultSummary outcome="Completed"><Counters total="1" passed="1" executed="1" failed="0" notExecuted="0"/></ResultSummary></TestRun>';
 assert.equal(parseTrx(trx).count,1);for(const text of [trx.replace('</TestRun>',''),trx.replace('total="1"','total="2"'),trx.replace('outcome="Passed"','outcome="NotExecuted"')])assert.throws(()=>parseTrx(text));
});

test('native output capture excludes stale PASS/FAIL of unrelated selections and refuses stale declared raw',()=>fixture(async root=>{
 const dir=path.join(root,'.local/impact-validation/runs/one/native-artifacts');await mkdir(dir,{recursive:true});await writeFile(path.join(dir,'current.txt'),nativeRaw('Current','test'));await writeFile(path.join(dir,'stale-pass.txt'),nativeRaw('Old','test'));await writeFile(path.join(dir,'stale-fail.txt'),'FAILURES!!!');await writeFile(path.join(dir,'result.json'),stable({passed:true,rawFiles:['current.txt']}));const outputs=await captureNativeOutputs(root,dir,{startedAt:0,successful:true});assert.deepEqual(outputs.map(x=>path.basename(x)).sort(),['current.txt','result.json']);
 await utimes(path.join(dir,'current.txt'),new Date(0),new Date(0));await assert.rejects(captureNativeOutputs(root,dir,{startedAt:Date.now()-1000,successful:true}),/Stale/);await assert.rejects(ownedNativeEvidenceDirectory(root,dir),/not empty/);await assert.rejects(ownedNativeEvidenceDirectory(root,path.join(root,'outside')),/owned run/);
}));

test('native collection requires both APK identities, terminal count and the actually executed selected method',()=>fixture(async root=>{
 const candidateApkSha256=hash('apk'),instrumentationApkSha256=hash('test'),stage={kind:'native',tests:[{id:'Current#test'}]};
 async function proof(text,result={}){await put(root,'artifacts/current.txt',text);await put(root,'artifacts/result.json',stable({passed:true,candidateApkSha256,instrumentationApkSha256,serverRuntime:'node-reference',rawFiles:['current.txt'],...result}));const ref=await archiveProof(root,{passed:true,executionSchema:2,phase:'raw-exit',processExitCode:0,candidateApkSha256,instrumentationApkSha256},['artifacts/result.json','artifacts/current.txt']);return validateProof(root,ref);}
 assert.equal((await collectImpactStage(root,stage,await proof(nativeRaw('Current','test')))).records.length,1);
 for(const raw of [nativeRaw('Current','test').replace('OK (1 test)','OK (2 tests)'),nativeRaw('Current','test').replace('INSTRUMENTATION_CODE: -1',''),nativeRaw('Other','test')])await assert.rejects(collectImpactStage(root,stage,await proof(raw)));
 await assert.rejects(collectImpactStage(root,stage,await proof(nativeRaw('Current','test'),{instrumentationApkSha256:hash('other')})),/identity/);
}));

test('delivery request clock persists through retries and APK+server becomes ready only after both readbacks',()=>fixture(async root=>{
 const start=Date.parse('2026-11-08T08:00:00Z'),r=await beginDeliveryRequest(root,{targets:['apk','server'],requestedAt:new Date(start).toISOString(),now:start});assert.equal((await beginDeliveryRequest(root,{targets:['apk','server'],now:start+3600000})).id,r.id);await bindDeliveryCandidate(root,{source:'source',apkSha256:hash('apk')});
 const apk=await completeDeliveryTarget(root,r.id,'apk',{passed:true,source:'source',apkSha256:hash('apk'),finishedAt:new Date(start+7200000).toISOString(),deliveryCommandMs:32000},{now:start+7200000});assert.deepEqual(apk.pendingTargets,['server']);assert.equal(apk.requestToReadyMs,null);
 const done=await completeDeliveryTarget(root,r.id,'server',{passed:true,source:'source',finishedAt:new Date(start+7210000).toISOString()},{now:start+7210000});assert.equal(done.requestToReadyMs,7210000);assert.equal(done.deliveryCommandMs,32000);
}));

test('missing original request time never labels a prepare fallback as total owner waiting time',()=>fixture(async root=>{
 const r=await bindDeliveryCandidate(root,{source:'source',apkSha256:hash('apk')}),end=Date.now()+1000,t=await completeDeliveryTarget(root,r.id,'apk',{passed:true,source:'source',apkSha256:hash('apk'),finishedAt:new Date(end).toISOString(),deliveryCommandMs:30},{now:end});assert.equal(t.requestToReadyMs,null);assert.equal(t.startBasis,'prepare-fallback');assert(t.prepareFallbackToReadyMs>=1000);
}));
test('logged XML examples in comments CDATA and instructions cannot become executed checks',()=>{
 const fake='<testcase classname="dev.codex.mobile.Example" name="accepted"/>';
 for(const hidden of ['<!--'+fake+'-->','<![CDATA['+fake+']]>', '<?example '+fake+'?>'])assert.throws(()=>parseJvm('<testsuite tests="1" failures="0" errors="0" skipped="0"><system-out>'+hidden+'</system-out></testsuite>'));
 const trx='<TestRun><TestDefinitions><UnitTest id="one"><TestMethod className="CodexMobile.Tests.Example"/></UnitTest></TestDefinitions><Results><![CDATA[<UnitTestResult testId="one" outcome="Passed"/>]]></Results><ResultSummary><Counters total="1" passed="1" executed="1"/></ResultSummary></TestRun>';assert.throws(()=>parseTrx(trx));
});

test('unknown inputs stay bound when conservative expansion keeps identical selectors',()=>fixture(async root=>{
 await copyTooling(root);await put(root,'unmapped.build-input','one');const plan={inputs:[],unknown:['unmapped.build-input']},s={kind:'server',classes:['Example'],_plan:plan},before=await stageExecutionKey(root,s);await put(root,'unmapped.build-input','two');assert.notEqual(await stageExecutionKey(root,s),before);
}));

test('server readiness binds the actual activation to an accepted immutable package',()=>fixture(async root=>{
 const start=Date.now()-10000,sourceSha256=hash('source'),r=await beginDeliveryRequest(root,{targets:['server','apk'],requestedAt:new Date(start).toISOString()});assert.equal((await beginDeliveryRequest(root,{targets:['apk','server']})).id,r.id);await bindDeliveryCandidate(root,{source:'accepted',sourceSha256,apkSha256:hash('apk')});
 const release='artifacts/staged',activationFile=release+'/activation.json',planFile='artifacts/prepared.json',evidenceFile='artifacts/server-readback.json',production={planId:'package-1',entry:'server'},payload='package bytes';await put(root,release+'/server.bin',payload);
 const save=async source=>{const a=stable({id:'package-1',descriptor:production,passed:true,applied:true,rolledBack:false,completedAtUtc:new Date(start+1000).toISOString()}),p=stable({schema:1,id:'package-1',production,release,sourceSha256:source,files:[{path:'server.bin',sha256:hash(payload)}]});await put(root,activationFile,a);await put(root,planFile,p);await put(root,evidenceFile,stable({schema:1,kind:'server-delivery-readback',requestId:r.id,source:'accepted',passed:true,checkedAt:new Date(start+2000).toISOString(),permanentPairingPreserved:true,checks:{health:200,unauthenticatedSession:401,internalEndpoint:404},activation:{file:activationFile,sha256:hash(a)},plan:{file:planFile,sha256:hash(p)}}));};
 await save(hash('unrelated'));await assert.rejects(recordServerDelivery(root,r.id,evidenceFile),/source/);await save(sourceSha256);await put(root,release+'/server.bin','changed');await assert.rejects(recordServerDelivery(root,r.id,evidenceFile),/files changed/);await put(root,release+'/server.bin',payload);const result=await recordServerDelivery(root,r.id,evidenceFile);assert.deepEqual(result.pendingTargets,['apk']);
}));
test('source publication for a server-only request does not falsely complete or fail the server target',()=>fixture(async root=>{
 const r=await beginDeliveryRequest(root,{targets:['server']});await bindDeliveryCandidate(root,{source:'accepted',sourceSha256:hash('source')});const result=await recordPublishedDelivery(root,r.id,'source',{passed:true,source:'accepted',finishedAt:new Date().toISOString(),deliveryCommandMs:20});assert.deepEqual(result.pendingTargets,['server']);assert.equal(result.readyAt,null);assert.equal(result.deliveryCommandMs,20);
}));

test('strict XML reports decode attributes once and distinguish lint issues from diagnostic examples',()=>{
 const report=`<testsuite tests='1'><testcase classname='dev.codex.mobile.Example' name='a&#x1F30D;&amp;#65;' /></testsuite>`;
 assert.equal(parseJvm(report)[0].test,'a🌍&#65;');
 for(const invalid of [report.replace('&#x1F30D;','&unknown;'),report.replace('&#x1F30D;','&#0;'),report.replace("tests='1'","tests='1' tests='1'"),`<!DOCTYPE testsuite [<!ENTITY forged 'ok'>]>${report}`])assert.throws(()=>parseJvm(invalid));
 assert.doesNotThrow(()=>requirePassingLint(`<issues><issue severity='Warning'><message><![CDATA[<issue severity="Fatal"/>]]></message></issue></issues>`));
 for(const xml of [`<issues><issue severity='Error'/></issues>`,`<issues><issue severity='&#70;atal'/></issues>`,`<!DOCTYPE issues><issues/>`,`<issues/><issues/>`,`<issues><issue/></issues>`,`<issues><wrapped><issue severity="Fatal"/></wrapped></issues>`])assert.throws(()=>requirePassingLint(xml));
});