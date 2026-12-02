import {captureNativeOutputs} from '../impact-artifacts.mjs';
import {writeFile} from 'node:fs/promises';import path from 'node:path';import {executeAsync} from '../impact-command.mjs';import {ensureFixtureAssets} from '../impact-fixtures.mjs';import {environment} from '../bootstrap.mjs';
import {canShareNativeEmulator,executeSharedNative} from '../shared-native-emulator.mjs';
export {canShareNativeEmulator,createSharedNativeEmulator} from '../shared-native-emulator.mjs';
export function nativeRunnerArguments(stage,args,artifactDir,options){return ['scripts/ui.mjs',...args,'--prepared-apk','--evidence-dir',artifactDir,...(stage.kind==='native'&&options.upgradeFrom?['--upgrade-from',options.upgradeFrom,'--baseline-test-apk',options.baselineTests,'--baseline-modern-ui']:[])];}
export async function run(root,plan,stage,directory,options){const log=path.join(directory,stage.id+'.log');await ensureFixtureAssets(root,log);let args;
 if(stage.kind==='native'){const file=path.join(directory,stage.id+'-selection.json');await writeFile(file,JSON.stringify({schema:1,tests:stage.tests}));args=['--impact-selection',file,...(stage.dotnet?['--csharp-server']:[])];}
 else if(stage.kind==='live')args=['--push-live-only','--csharp-server'];
 else args=stage.args;
 const artifactDir=path.join(directory,stage.id+'-artifacts'),startedAt=Date.now();let failure;
 try{
  const runnerArgs=nativeRunnerArguments(stage,args,artifactDir,options);
  const env={...await environment(),...options.workerEnvironment};
  if(options.sharedNativeEmulator){
   if(!canShareNativeEmulator(stage)||options.ci||options.upgradeFrom)throw Error('Shared emulator requires an eligible local current-APK profile');
   await executeSharedNative(runnerArgs,{root,log,env,controller:options.sharedNativeEmulator,stage:stage.id,artifactDir});
  }else await executeAsync(process.execPath,runnerArgs,{root,log,env});
 }catch(e){failure=e;}
 const outputs=[path.relative(root,log).replaceAll('\\','/'),...await captureNativeOutputs(root,artifactDir,{startedAt,successful:!failure})];
 if(failure){failure.outputs=outputs;throw failure;}return {outputs};}
