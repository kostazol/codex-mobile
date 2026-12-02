import {mkdir,readdir} from 'node:fs/promises';
import path from 'node:path';
import {executeAsync} from '../impact-command.mjs';
import {prepareNodeSources} from '../impact-node-source.mjs';
import {impactDirectory} from '../impact-proof.mjs';
import {compileTooling} from '../legacy-reference.mjs';

export async function run(root,plan,stage,directory,{workerEnvironment}={}){
 const log=path.join(directory,stage.id+'.log');
 const env={...process.env,...workerEnvironment};
 delete env.CODEX_MOBILE_IMPACT_TRX_RUN;
 const outputs=[log];
 let results;
 if(stage.csharpClasses){
  const attempt=path.basename(directory);
  if(path.resolve(path.dirname(directory))!==path.resolve(root,impactDirectory,'runs'))throw Error('C# reports require an owned impact attempt');
  results=path.join(directory,'server-trx');
  await mkdir(results);
  env.CODEX_MOBILE_IMPACT_TRX_RUN=attempt;
 }
 await prepareNodeSources(root,stage.files);
 await compileTooling();
 const files=stage.files.map(f=>f.endsWith('.ts')?'dist/'+f.replace(/\.ts$/,'.js'):f);
 // The Windows CLI lifecycle test exercises COM startup registration and process recovery.
 const startupIsolation=stage.id==='node-windows-startup'?['--test-concurrency=1']:[];
 await executeAsync(process.execPath,['--test',...startupIsolation,'--test-reporter=./scripts/impact-node-reporter.mjs',...files],{root,log,env});
 if(results){
  const entries=await readdir(results,{withFileTypes:true});
  const reports=entries.filter(entry=>entry.isFile()&&entry.name.endsWith('.trx'));
  if(reports.length!==1)throw Error('Missing or duplicate C# TRX from the Node foundation');
  outputs.push(path.join(results,reports[0].name));
 }
 return {outputs:outputs.map(file=>path.relative(root,file).replaceAll('\\','/'))};
}
