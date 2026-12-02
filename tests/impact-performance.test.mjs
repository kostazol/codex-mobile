import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash,randomUUID} from 'node:crypto';
import {mkdir,mkdtemp,readFile,rm,unlink,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {fileURLToPath} from 'node:url';
import path from 'node:path';
import {fixture,put} from './impact-fixture.mjs';
import {collectImpactStage} from '../scripts/impact-collect.mjs';
import {archiveProof,validateProof} from '../scripts/impact-proof.mjs';
import {handlerFile,scriptClosure} from '../scripts/impact-inputs.mjs';
import {stageExecutionKey} from '../scripts/impact-stages.mjs';
import {distributionPaths} from '../scripts/distribution.mjs';
import {performanceRunnerArguments} from '../scripts/impact-executors/performance.mjs';
import {readPerformanceCohort} from '../scripts/impact-executors/performance-admission.mjs';

const digest=bytes=>createHash('sha256').update(bytes).digest('hex');
const apk=digest('candidate'), tests='b'.repeat(64), source='c'.repeat(64), producer='d'.repeat(40);
const policy={benchmarkVersion:'1.5.0',cases:['coldUncompiled','coldBaseline','scrollUncompiled','scrollBaseline']};
const preparationRecords=[
 {suite:'dev.codex.mobile.VerticalScenarioTest',test:'pairingPriorityRecentTailOlderAndBackgroundRecovery',status:'passed'},
 {suite:'dev.codex.mobile.PerformancePreparationScenarioTest',test:'preparedConversationPersistsTheLatestReadingPosition',status:'passed'},
];

async function owned(t) {
 const root=await mkdtemp(path.join(tmpdir(),'impact-performance-'));
 t.after(()=>rm(root,{recursive:true,force:true}));
 await mkdir(path.join(root,'contracts'));
 await writeFile(path.join(root,'contracts/performance-policy.json'),JSON.stringify(policy));
 return root;
}

async function cohort(root,mode) {
 const id=`performance-${mode}`,directory=`.local/impact-validation/runs/${randomUUID()}/${id}-artifacts`,runId=randomUUID();
 const rawDirectory=`${directory}/raw-${runId}`;
 const retain=async(relative,content)=>{
  const file=path.join(root,relative);
  await mkdir(path.dirname(file),{recursive:true});
  await writeFile(file,content);
  return digest(content);
 };
 const cohorts=[];
 for(const name of policy.cases){
  const files=[];
  for(const [filename,bytes] of [['benchmarkData.json','{}'],['sample.perfetto-trace','trace']]){
   const relative=`${name}/${filename}`;
   files.push({name:relative,sha256:await retain(`${rawDirectory}/${relative}`,bytes),bytes:Buffer.byteLength(bytes)});
  }
  cohorts.push({name,captureFailed:false,captureFailure:null,instrumentationFailed:false,files});
 }
 const artifacts={};
 for(const role of ['candidate','target']){
  const evidenceDirectory=`${directory}/${role}`,savedApk=`${evidenceDirectory}/artifact.apk`;
  const artifact={evidenceDirectory,savedApk,apkSha256:await retain(savedApk,role)};
  if(role==='candidate'||mode==='measure'){
   artifact.savedMapping=`${directory}/mappings/${role}/mapping.txt`;
   artifact.mappingSha256=await retain(artifact.savedMapping,role+' mapping');
   artifact.compiledConfigurationSha256=await retain(`${evidenceDirectory}/configuration.txt`,role+' configuration');
  }
  artifacts[role]=artifact;
 }
 const savedToolApk=`${directory}/tool.apk`,toolApkSha256=await retain(savedToolApk,'tool');
 const savedConfiguration=`${directory}/resolved.json`,configurationSha256=await retain(savedConfiguration,'{}');
 const report={
  completed:true,readingOnly:false,acceptedForDelivery:false,mode,runId,rawDirectory,
  representativePhysicalPerformance:false,originalRuntimeObserved:false,diagnosticExceptions:['EMULATOR'],
  featureSourceSha256:source,producerFeatureSourceSha256:source,sourceRevision:producer,
  candidateApkSha256:apk,instrumentationApkSha256:tests,toolApkSha256,savedToolApk,
  payload:{runId,benchmarkVersion:policy.benchmarkVersion,toolApkSha256,featureSourceSha256:source,candidateApkSha256:apk},
  startedAt:'2026-11-09T12:00:00Z',completedAt:'2026-11-09T12:01:00Z',elapsedMs:60000,preparationRecords,
  records:policy.cases.map(test=>({suite:'dev.codex.mobile.performance.ConversationBenchmark',test,status:'passed'})),
  artifactEvidence:{schema:1,kind:'measured-native-artifacts',mode,featureSourceSha256:source,savedConfiguration,configurationSha256,...artifacts},
  cohorts,files:cohorts.flatMap(cohort=>cohort.files),
 };
 const capture={runId,rawDirectory,captures:report.cohorts,files:report.files,featureSourceSha256:source};
 const proof={stage:id,key:'e'.repeat(64),passed:true,executionSchema:2,phase:'raw-exit',processExitCode:0,sourceSha256:source,producer,candidateApkSha256:apk,instrumentationApkSha256:tests};
 const outputs=['result.json','performance-capture.json'].map(name=>`${directory}/${name}`);
 const save=async (row=report,manifest=capture)=>{
  for(const [index,value] of [row,manifest].entries())await writeFile(path.join(root,outputs[index]),JSON.stringify(value));
  const reference=await archiveProof(root,proof,outputs);
  return {stage:id,key:proof.key,reference};
 };
 return {report,capture,directory,save,stage:{id,kind:'performance',mode}};
}

test('impact performance runs the exact prepared APK in an owned output directory',()=>{
 for(const mode of ['before','measure'])assert.deepEqual(performanceRunnerArguments(mode,'owned'),[
  'scripts/ui.mjs','--performance-only',...(mode==='before'?['--measure-unoptimized']:[]),'--prepared-apk','--evidence-dir','owned',
 ]);
 assert.throws(()=>performanceRunnerArguments('profile','owned'),/Unknown controlled performance mode/);
});

test('performance admission changes preserve both measured keys and producer changes invalidate them',()=>fixture(async root=>{
 const repository=fileURLToPath(new URL('..',import.meta.url));
 const before={id:'performance-before',kind:'performance',mode:'before'};
 const measure={id:'performance-measure',kind:'performance',mode:'measure'};
 const pair={id:'performance-admission',kind:'performance-check',performanceExecutionIds:{before:digest('before'),measure:digest('measure')}};
 const entries=['scripts/impact-executor.mjs',handlerFile(before),handlerFile(pair)];
 for(const file of await scriptClosure(repository,entries))await put(root,file,await readFile(path.join(repository,file)));
 await put(root,distributionPaths.apk,'signed APK');
 await put(root,distributionPaths.testApk,'signed instrumentation APK');
 const journey='apps/android/performance/src/main/java/dev/codex/mobile/performance/ReadingJourney.kt';
 await put(root,journey,'producer benchmark source');
 const keys=async()=>Object.fromEntries(await Promise.all([before,measure,pair].map(async stage=>[stage.id,await stageExecutionKey(root,stage)])));
 const original=await keys();
 const changed=async file=>{
  const previous=await readFile(path.join(root,file));
  await put(root,file,Buffer.concat([previous,Buffer.from('\n// changed fixture input\n')]));
  try{return await keys();}finally{await put(root,file,previous);}
 };
 for(const file of [handlerFile(pair),'scripts/performance-delivery.mjs','scripts/performance-reinspection-storage.mjs']){
  const current=await changed(file);
  assert.equal(current[before.id],original[before.id],file);
  assert.equal(current[measure.id],original[measure.id],file);
  assert.notEqual(current[pair.id],original[pair.id],file);
 }
 for(const file of [handlerFile(before),'scripts/ui.mjs','scripts/native-artifacts.mjs',journey]){
  const current=await changed(file);
  assert.notEqual(current[before.id],original[before.id],file);
  assert.notEqual(current[measure.id],original[measure.id],file);
 }
}));

test('collects real completed diagnostic reports without an admission flag and reads archived cohort identities',async t=>{
 const root=await owned(t);
 for(const mode of ['before','measure']){
  const {report,capture,directory,save,stage}=await cohort(root,mode),entry=await save();
  const proof=await validateProof(root,entry.reference);
  const collected=await collectImpactStage(root,stage,proof);
  assert.deepEqual(collected.records.map(record=>record.test),policy.cases);
  assert.deepEqual(await readPerformanceCohort(root,mode,entry),{directory,report,capture});
  await assert.rejects(readPerformanceCohort(root,mode==='before'?'measure':'before',entry),/cohort proof/);
 }
});

test('rejects incomplete wrongly sourced stale or mixed performance cohort outputs',async t=>{
 const root=await owned(t),{report,capture,save,stage}=await cohort(root,'before');
 for(const [delta,manifestDelta] of [
  [{completed:false},{}], [{readingOnly:true},{}], [{acceptedForDelivery:true},{}], [{mode:'measure'},{}],
  [{sourceRevision:'old'},{}], [{instrumentationApkSha256:apk},{}], [{records:report.records.slice(1)},{}],
  [{},{runId:randomUUID()}], [{rawDirectory:'artifacts/performance-before/raw-'+report.runId},{rawDirectory:'artifacts/performance-before/raw-'+report.runId}],
 ]){
  const entry=await save({...report,...delta},{...capture,...manifestDelta});
  await assert.rejects(collectImpactStage(root,stage,await validateProof(root,entry.reference)));
 }
});

test('pair collection binds the exact prior cohort proof IDs',async t=>{
 const root=await owned(t),original='performance-admission.json';
 const executionIds={before:'f'.repeat(64),measure:'1'.repeat(64)};
 await writeFile(path.join(root,original),JSON.stringify({passed:true,candidateApkSha256:apk,featureSourceSha256:source,modes:['before','measure'],executionIds}));
 const reference=await archiveProof(root,{stage:'performance-admission',passed:true,executionSchema:2,phase:'raw-exit',processExitCode:0,sourceSha256:source,candidateApkSha256:apk},[original]);
 const proof=await validateProof(root,reference),stage={id:'performance-admission',kind:'performance-check',performanceExecutionIds:executionIds};
 assert.equal((await collectImpactStage(root,stage,proof)).passed,true);
 await assert.rejects(collectImpactStage(root,{...stage,performanceExecutionIds:{...executionIds,measure:executionIds.before}},proof),/different cohorts/);
});

test('cached cohort collection refuses modified or missing retained evidence with the original reports intact',async t=>{
 const root=await owned(t),{report,save,stage}=await cohort(root,'measure'),entry=await save();
 const proof=await validateProof(root,entry.reference),collect=()=>collectImpactStage(root,stage,proof);
 const artifacts=report.artifactEvidence;
 const files=[
  report.rawDirectory+'/coldUncompiled/sample.perfetto-trace',report.savedToolApk,artifacts.savedConfiguration,
  artifacts.candidate.savedApk,artifacts.target.savedMapping,artifacts.target.evidenceDirectory+'/configuration.txt',
 ];
 assert.equal((await collect()).passed,true);
 for(const relative of files){
  const file=path.join(root,relative),bytes=await readFile(file);
  await writeFile(file,Buffer.alloc(bytes.length));
  await assert.rejects(collect(),/changed|differ/);
  await writeFile(file,bytes);
 }
 await unlink(path.join(root,files[0]));
 await assert.rejects(collect(),{code:'ENOENT'});
});
