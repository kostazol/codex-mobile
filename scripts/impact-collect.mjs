import {completeXml,xmlReport,xmlValue} from './impact-xml.mjs';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import path from 'node:path';
import {hash,stable} from './impact-util.mjs';
import {loadFeatureBaseline,requireFeatureEvidence,instrumentationEvidence,uiFeatureProfile,featureSourceDigest} from './feature-inventory.mjs';
import {nodeExecutionRecords} from './impact-node.mjs';
import {readProofOutput,requireRecords} from './impact-proof.mjs';
import {inspectDistributionApk,distributionPaths} from './distribution.mjs';
import {requireNeutralPushDistribution} from './impact-push.mjs';
import {requireCurrentSecurityReceipt} from './security.mjs';
import {scriptClosure} from './impact-inputs.mjs';
import {isImpactPerformanceDirectory,requireMeasuredPerformanceMode,requirePerformanceCapture,verifyRetainedPerformanceBytes} from './performance-delivery.mjs';
const unique=x=>[...new Set(x)].sort();
export function requireSelectedJvm(baseline,classes,rows){const selected={...baseline,features:baseline.features.map(f=>({...f,checks:f.checks.filter(c=>c.layer==='jvm'&&(classes.includes('*')||classes.includes(c.suite.replace('dev.codex.mobile.',''))))})).filter(f=>f.checks.length)};if(selected.features.length)requireFeatureEvidence(selected,'jvm',rows);}

export async function collectorIdentity(root){const files=await scriptClosure(root,['scripts/impact-collect.mjs']);const inputs=[];for(const f of files)inputs.push({file:f,sha256:hash(await readFile(path.join(root,f)))});return hash(stable(inputs));}
export function parseJvm(text) {
 const suite=xmlReport(text,'testsuite'),a=suite.attrs;
 const rows=suite.children.filter(x=>x.name==='testcase').map(x=>({suite:xmlValue(x.attrs.classname),test:xmlValue(x.attrs.name),status:x.children.some(n=>['failure','error','skipped'].includes(n.name))?'failed-or-skipped':'passed'}));
 if(!Number(a.tests)||Number(a.tests)!==rows.length||rows.some(x=>!x.suite||!x.test)||['errors','failures','skipped'].some(x=>Number(a[x]??0)!==0))throw Error('Incomplete JVM suite counters');return rows;
}
export function parseTrx(bytes) {
 const report=xmlReport(bytes,'TestRun'),one=(nodes,name)=>{const result=nodes.filter(x=>x.name===name);if(result.length!==1)throw Error('Missing or duplicate C# '+name);return result[0];};
 const v=Object.fromEntries(Object.entries(one(one(report.children,'ResultSummary').children,'Counters').attrs).map(([k,x])=>[k,Number(x)]));
 if(!v.total||v.passed!==v.total||v.executed!==v.total||v.failed||v.notExecuted||v.error||v.aborted||v.timeout)throw Error('Failed, skipped or incomplete C# tests');
 const definitions=new Map(one(report.children,'TestDefinitions').children.filter(x=>x.name==='UnitTest').map(x=>[x.attrs.id,xmlValue(one(x.children,'TestMethod').attrs.className)?.replace('CodexMobile.Tests.','')]));
 const executed=one(report.children,'Results').children.filter(x=>x.name==='UnitTestResult').map(x=>x.attrs);
 if(executed.length!==v.total||new Set(executed.map(x=>x.testId)).size!==executed.length||executed.some(x=>x.outcome!=='Passed'||!definitions.get(x.testId)))throw Error('Incomplete executed C# results');
 return {count:v.total,records:unique(executed.map(x=>definitions.get(x.testId))).map(id=>({id,status:'passed'}))};
}
async function collectCSharp(reports,get,classes) {
 if(!reports.length)throw Error('Missing C# TRX');
 const records=[];
 let testCount=0;
 for(const output of reports){
  const parsed=parseTrx(await get(output));
  records.push(...parsed.records);
  testCount+=parsed.count;
 }
 requireRecords(records,classes.includes('*')?[]:classes);
 return {records,testCount};
}
export async function collectImpactStage(root,stage,proof,options={}) {
 if(proof.executionSchema!==2||proof.phase!=='raw-exit'||proof.processExitCode!==0)throw Error('Raw execution is incomplete or incompatible');
 const outputs=proof.outputs,byBase=name=>outputs.find(x=>path.posix.basename(x.original)===name);
 const get=async output=>{
  if(!output)throw Error('Missing immutable raw output');
  return options.verifiedText?.get(output.file)??(await readProofOutput(root,output)).toString('utf8');
 };
 let records=[],extra={};
 if(stage.kind==='specs'){const text=await get(byBase(stage.id+'.log'));if(!/Totals:\s*[1-9]\d* passed, 0 failed/.test(text))throw Error('Incomplete strict specification execution');}
 else if(stage.kind==='node') {
  const events=(await get(byBase(stage.id+'.log'))).split(/\r?\n/).filter(Boolean).map(x=>JSON.parse(x));
  records=nodeExecutionRecords(proof.executionRoot,stage.files,events,await loadFeatureBaseline(root));
  if(stage.csharpClasses){
   const reports=outputs.filter(output=>output.original.endsWith('.trx'));
   if(reports.length!==1||path.posix.basename(path.posix.dirname(reports[0].original))!=='server-trx')
    throw Error('Missing or duplicate owned C# TRX from the Node foundation');
   extra.csharp=await collectCSharp(reports,get,stage.csharpClasses);
  }
 }
 else if(stage.kind==='jvm'){const xml=outputs.filter(x=>path.posix.basename(x.original).startsWith('TEST-')&&x.original.endsWith('.xml'));if(!xml.length)throw Error('Missing JVM raw tests');const rows=[];for(const o of xml){if(o.mtimeMs<proof.testStartedAt)throw Error('Stale JVM execution output');rows.push(...parseJvm(await get(o)));}records=rows.map(x=>({id:x.suite.replace('dev.codex.mobile.',''),test:x.test,status:x.status}));requireRecords(records,stage.classes.includes('*')?[]:stage.classes);requireSelectedJvm(await loadFeatureBaseline(root),stage.classes,rows);const lint=await get(outputs.find(x=>x.original.endsWith('lint-results-preview.xml')));completeXml(lint,'issues');if(/severity="(?:Error|Fatal)"/.test(lint))throw Error('Failed lint');}
 else if(stage.kind==='server') {
  const result=await collectCSharp(outputs.filter(x=>x.original.endsWith('.trx')),get,stage.classes);
  records=result.records;
  extra.testCount=result.testCount;
 }
 else if(stage.kind==='build'){for(const file of [distributionPaths.apk,distributionPaths.testApk]){const o=outputs.find(x=>x.original===file);if(!o||hash(await readFile(path.join(root,file)))!==o.sha256)throw Error('Built APK/test bytes changed');}const distribution=await (options.inspect??inspectDistributionApk)(path.join(root,distributionPaths.apk),{baseline:options.upgradeFrom});if(distribution.sha256!==proof.candidateApkSha256)throw Error('APK collection differs from execution');extra={distribution,testsSha256:proof.instrumentationApkSha256,compileInputs:proof.compileInputs};}
 else if(stage.kind==='neutral-push'){
  const report=JSON.parse(await get(byBase('neutral-push.json')));
  if(report.schema!==1||!proof.candidateApkSha256)throw Error('Missing signed neutral Push execution evidence');
  requireNeutralPushDistribution(report.distribution,proof.candidateApkSha256);
  records=[{id:'signed-apk-neutral-push',status:'passed'}];
  extra.distribution=report.distribution;
 }
 else if(['native','legacy-ui','live'].includes(stage.kind)) {
  const result=JSON.parse(await get(byBase('result.json')));if(!result.passed||result.candidateApkSha256!==proof.candidateApkSha256||result.instrumentationApkSha256!==proof.instrumentationApkSha256)throw Error('Native result has wrong APK/test identity');
  if(result.serverRuntime!==((stage.dotnet||stage.kind==='live')?'dotnet':'node-reference'))throw Error('Wrong native server runtime');
  if(stage.kind==='native'&&options.upgradeFrom&&(!result.upgradeChecked||result.upgradeBaselineRuntime!=='node-reference'))throw Error('Missing signed upgrade fixture handoff');
  if(!Array.isArray(result.rawFiles)||!result.rawFiles.length||new Set(result.rawFiles).size!==result.rawFiles.length)throw Error('Missing or duplicate native raw file declaration');
  for(const file of result.rawFiles)if(typeof file!=='string'||!/^[A-Za-z0-9_#.-]+\.txt$/.test(file)||!byBase(file))throw Error('Missing native raw file declared by result');
  const rows=[];for(const o of result.rawFiles.map(byBase)){const text=await get(o);if(!/INSTRUMENTATION_|OK \(/.test(text))continue;const r=instrumentationEvidence(text),count=Number(text.match(/OK \((\d+) tests?\)/)?.[1]);if(!r.length||r.length!==count||!/INSTRUMENTATION_CODE:\s*-1\s*$/.test(text)||!/OK \([1-9]\d* tests?\)/.test(text)||/FAILURES!!!|INSTRUMENTATION_FAILED|INSTRUMENTATION_RESULT: shortMsg=/.test(text))throw Error('Failed, skipped or truncated native raw execution');rows.push(...r);}
  records=rows.map(x=>({id:x.suite.replace('dev.codex.mobile.','')+'#'+x.test,test:x.test,status:x.status}));requireRecords(records,stage.tests?.map(x=>x.id)??(stage.kind==='live'?['LivePushScenarioTest#cloudEnrollmentAndBackgroundDeliveryOpenThePairedSession']:[]));
  if(stage.kind==='legacy-ui'&&!stage.tests)requireFeatureEvidence(await loadFeatureBaseline(root),'ui',rows,uiFeatureProfile(stage.args));
  if(result.rawFiles)for(const file of result.rawFiles){if(typeof file!=='string'||!/^[A-Za-z0-9_#.-]+\.txt$/.test(file)||!byBase(file))throw Error('Missing native raw file declared by result');}
  extra.isolation={runtime:result.serverRuntime,upstream:result.upstreamSource,selected:stage.tests?.map(x=>x.id)??[],raw:outputs.filter(x=>x.original.endsWith('.txt')).map(x=>path.posix.basename(x.original))};
 }
 else if(stage.kind==='security'){const output=byBase('security.json'),report=JSON.parse(await get(output));await (options.validateSecurity??requireCurrentSecurityReceipt)(report);extra.security={report,sha256:output.sha256};}
 else if(stage.kind==='desktop'){if(!/passed|PASS|Passed/.test(await get(byBase(stage.id+'.log'))))throw Error('Desktop execution has no success result');}
 else if(stage.kind==='performance-check'){
  const report=JSON.parse(await get(byBase('performance-admission.json')));
  if(report.passed!==true||report.candidateApkSha256!==proof.candidateApkSha256||report.featureSourceSha256!==proof.sourceSha256
     ||stable(report.modes)!==stable(['before','measure'])||!stage.performanceExecutionIds
     ||stable(report.executionIds)!==stable(stage.performanceExecutionIds))throw Error('Controlled performance pair is incomplete or uses different cohorts');
 }
 else if(stage.kind==='performance'){
  const summary=byBase('result.json'),captureOutput=byBase('performance-capture.json');
  const report=JSON.parse(await get(summary)),capture=JSON.parse(await get(captureOutput));
  const policy=JSON.parse(await readFile(path.join(root,'contracts/performance-policy.json'),'utf8'));
  const methods=requireMeasuredPerformanceMode(report,stage.mode,{apk:proof.candidateApkSha256,tests:proof.instrumentationApkSha256},policy);
  if(report.featureSourceSha256!==proof.sourceSha256||report.sourceRevision!==proof.producer)throw Error('Controlled performance source differs from its producer');
  requirePerformanceCapture(report,capture);
  const directory=path.posix.dirname(summary.original);
  if(!isImpactPerformanceDirectory(directory,stage.mode)||path.posix.dirname(captureOutput.original)!==directory
     ||report.rawDirectory.replaceAll('\\','/')!==directory+'/raw-'+report.runId)throw Error('Controlled performance evidence belongs to another cohort');
  await verifyRetainedPerformanceBytes(root,report,directory);
  records=methods.map(method=>({...method,id:method.suite+'#'+method.test}));
 }
 else throw Error('Unsupported raw collection '+stage.kind);
 return {passed:true,records,...extra};
}
