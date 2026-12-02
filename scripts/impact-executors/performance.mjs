import path from 'node:path';
import {executeAsync} from '../impact-command.mjs';
import {prepareLegacyReference} from '../legacy-reference.mjs';

const modes=['before','measure'];

export function performanceRunnerArguments(mode,artifactDirectory) {
 if(!modes.includes(mode))throw Error('Unknown controlled performance mode');
 return ['scripts/ui.mjs','--performance-only',...(mode==='before'?['--measure-unoptimized']:[]),'--prepared-apk','--evidence-dir',artifactDirectory];
}

export async function run(root,_plan,stage,directory,options={}) {
 const log=path.join(directory,stage.id+'.log');
 const artifactDirectory=path.join(directory,stage.id+'-artifacts');
 const args=performanceRunnerArguments(stage.mode,artifactDirectory);
 await prepareLegacyReference(root);
 await executeAsync(process.execPath,args,{root,log,env:{...process.env,...options.workerEnvironment}});
 return {outputs:[log,path.join(artifactDirectory,'result.json'),path.join(artifactDirectory,'performance-capture.json')].map(file=>path.relative(root,file).replaceAll('\\','/'))};
}
