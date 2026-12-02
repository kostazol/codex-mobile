import { readFile,writeFile,mkdir,open,unlink } from 'node:fs/promises';
import {writeFileSync} from 'node:fs';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { featureSourceDigest, featureDigest, loadFeatureBaseline, readJvmEvidence, requireFeatureEvidence } from './feature-baseline.mjs';
import {requireServerCodeEvidence} from './server-acceptance-evidence.mjs';
import { validationInputs } from './validation-inputs.mjs';
import { runValidationStages } from './release-validation-cache.mjs';
import { gitHistoryIdentity } from './security-scans.mjs';
import {requireCurrentSecurityReceipt} from './security.mjs';
import { distributionPaths } from './distribution.mjs';
const digest = async file => createHash('sha256').update(await readFile(file)).digest('hex');
export async function releaseValidation(root,args) {
  const directory=path.join(root,'.local/release-validation');await mkdir(directory,{recursive:true});
  if (args.length === 1 && args[0] === '--status') {
    try { console.log(await readFile(path.join(directory,'status.json'),'utf8')); }
    catch(error) { if(error.code !== 'ENOENT')throw error;console.log('No release validation has been started.'); } return;
  }
  const values={};let modern=false;
  for(let i=0;i<args.length;i++) {
    if(args[i]==='--baseline-modern-ui'){modern=true;continue;}
    if(!['--upgrade-from','--baseline-test-apk'].includes(args[i]) || !args[i+1] || values[args[i]])throw Error('Use release-validate --upgrade-from <APK> --baseline-test-apk <APK> [--baseline-modern-ui], or --status');
    values[args[i]]=path.resolve(args[++i]);
  }
  if(!values['--upgrade-from'] || !values['--baseline-test-apk'])throw Error('Both retained signed-upgrade APKs are required');
  const baselineIdentity=async()=>({apk:await digest(values['--upgrade-from']),tests:await digest(values['--baseline-test-apk']),modern});
  await baselineIdentity();
  const upgrade=['--upgrade-from',values['--upgrade-from'],'--baseline-test-apk',values['--baseline-test-apk'],...(modern?['--baseline-modern-ui']:[])];
  const lockPath=path.join(root,'.local/validation-runner.lock');let lock;
  try {lock=await open(lockPath,'wx');await lock.writeFile(String(process.pid));}catch(error){if(error.code==='EEXIST')throw Error('Another release validator owns the lock; inspect runner.lock before recovery');throw error;}
  const identity=async scope=>scope==='all'?{source:await featureSourceDigest(root),history:gitHistoryIdentity(root).sha256}:await validationInputs(root,scope);
  const codeInputs=async()=>({source:await featureSourceDigest(root)});
  const native=async(scope,extra={})=>({inputs:await identity(scope),apk:await digest(path.join(root,distributionPaths.apk)),tests:await digest(path.join(root,distributionPaths.testApk)),...extra});
  const phase=(id,args,outputs,inputs,always=false)=>({id,args,outputs,inputs,always});
  const ui=(id,args,folder,scope='android-reference',signed=false)=>phase(id,['ui',...args],['artifacts/'+folder+'/result.json',...(['ui','ui-lazy-history','ui-project-create','ui-pending-confirmation'].includes(folder)?['artifacts/'+folder+'/feature-regressions.json']:[])],async()=>native(scope,signed?{baseline:await baselineIdentity()}:{}));
  const phases=[
    phase('node-csharp-spec',['verify','--bff-only'],['artifacts/features-node.json','artifacts/server-aggregate.json','artifacts/server-tests/CodexMobile.Tests_net10.0_x64.trx'],codeInputs),
    phase('android-jvm-lint',['android-test'],['artifacts/features-jvm.json'],codeInputs),
    phase('candidate-apk',['apk'],['artifacts/apk-distribution.json','artifacts/security.json',distributionPaths.apk],()=>identity('all')),
    ui('native-full',upgrade,'ui','android-reference',true),
    ui('native-lazy-history',['--lazy-history-only',...upgrade],'ui-lazy-history','android-reference',true),
    ui('native-project-create',['--project-create-only',...upgrade],'ui-project-create','android-reference',true),
    ui('native-pending-confirmation',['--pending-confirmation-only'],'ui-pending-confirmation'),
    ui('native-csharp-images',['--csharp-server','--attachments-only'],'csharp-ui-attachments','android-dotnet'),
    ui('native-csharp-viewed-image',['--csharp-server','--viewed-image-only'],'csharp-ui-viewed-image','android-dotnet'),
    ...['before','measure'].map(mode=>phase('performance-'+mode,['performance',...(mode==='before'?['--measure-unoptimized']:[])],['artifacts/performance-'+mode+'/result.json','artifacts/performance-'+mode+'/performance-capture.json'],()=>native('performance'))),
    phase('feature-check',['feature-check','--full'],['artifacts/apk-distribution.json'],()=>native('android-reference'),true),
  ];
  phases.find(item=>item.id==='candidate-apk').validate=async()=>{try{await requireCurrentSecurityReceipt();return true;}catch{return false;}};
  phases.find(item=>item.id==='android-jvm-lint').validate=async()=>{
    try {
      const report=JSON.parse(await readFile(path.join(root,'artifacts/features-jvm.json'),'utf8'));
      const baseline=await loadFeatureBaseline(root),records=await readJvmEvidence(path.join(root,distributionPaths.unitResults));
      requireFeatureEvidence(baseline,'jvm',records);
      return report.passed===true && report.lintPassed===true && report.featureSourceSha256===await featureSourceDigest(root) && report.baselineSha256===featureDigest(baseline) && report.recordsSha256===createHash('sha256').update(JSON.stringify(records)).digest('hex');
    } catch {return false;}
  };
  const frozenSource=await featureSourceDigest(root);
  const events=[];
  const statusPath=path.join(directory,'status.json');
  writeFileSync(statusPath,JSON.stringify({state:'running',startedAt:new Date().toISOString(),events}));
  try {
    await runValidationStages({root,directory:path.join(directory,'phases'),phases,execute:async item=>{
      if(item.id==='feature-check') {
        const specs=spawnSync(process.execPath,['node_modules/@fission-ai/openspec/bin/openspec.js','validate','--all','--strict','--no-interactive'],{cwd:root,env:{...process.env,OPENSPEC_TELEMETRY:'0'},windowsHide:true,stdio:'inherit'});
        if(specs.status!==0)throw Error('Current specifications failed validation');
        await requireServerCodeEvidence(root);
      }
      const result=spawnSync(process.execPath,['scripts/mobile.mjs',...item.args],{cwd:root,env:process.env,windowsHide:true,stdio:'inherit'});
      if(result.error)throw result.error;if(result.status!==0)throw Error('Validation failed: '+item.id);
    },event:item=>{events.push({...item,at:new Date().toISOString()});writeFileSync(statusPath,JSON.stringify({state:'running',events},null,2));console.log(JSON.stringify(item));}});
    const admittedApk=await digest(path.join(root,distributionPaths.apk));
    // The same inspected package must remain a valid signed upgrade.
    const checked=spawnSync(process.execPath,['scripts/mobile.mjs','inspect-apk',path.join(root,distributionPaths.apk),values['--upgrade-from']],{cwd:root,stdio:'inherit',windowsHide:true});
    if(checked.status!==0)throw Error('Signed-upgrade identity changed');
    if(await featureSourceDigest(root)!==frozenSource || await digest(path.join(root,distributionPaths.apk))!==admittedApk)throw Error('Release inputs changed after final admission');
    await writeFile(path.join(directory,'status.json'),JSON.stringify({passed:true,sourceInputs:await featureSourceDigest(root),apkSha256:await digest(path.join(root,distributionPaths.apk)),events,finishedAt:new Date().toISOString()},null,2));
  } catch(error) {await writeFile(path.join(directory,'status.json'),JSON.stringify({passed:false,error:error.message,events,finishedAt:new Date().toISOString()},null,2));throw error;}
  finally {await lock.close();await unlink(lockPath);}
}
