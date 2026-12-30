import {mkdir,readdir} from 'node:fs/promises';
import path from 'node:path';
import {executeAsync} from '../impact-command.mjs';
import {prepareNodeSources} from '../impact-node-source.mjs';
import {impactDirectory} from '../impact-proof.mjs';
import {compileTooling} from '../legacy-reference.mjs';

export async function prepareNodeAttempt(root,files) {
 await prepareNodeSources(root,files);
 await compileTooling();
}

export async function run(root,plan,stage,directory,{workerEnvironment,nodePrepared=false}={}){
 const log=path.join(directory,stage.id+'.log');
 const env={...process.env,...workerEnvironment};
 delete env.CODEX_MOBILE_IMPACT_TRX_RUN;
 // The test fixtures resolve delivery channels inside their own temporary roots.
 delete env.CODEX_MOBILE_DELIVERY_CONFIG;
 const outputs=[log];
 let results;
 if(stage.csharpClasses){
  const attempt=path.basename(directory);
  if(path.resolve(path.dirname(directory))!==path.resolve(root,impactDirectory,'runs'))throw Error('C# reports require an owned impact attempt');
  results=path.join(directory,'server-trx');
  await mkdir(results);
  env.CODEX_MOBILE_IMPACT_TRX_RUN=attempt;
 }
 if(!nodePrepared)await prepareNodeAttempt(root,stage.files);
 const files=stage.files.map(f=>f.endsWith('.ts')?'dist/'+f.replace(/\.ts$/,'.js'):f);
 // Serialize Windows startup tests and limit competing native builds and fixture I/O.
 const concurrency=stage.id==='node-windows-startup'?['--test-concurrency=1']:
  process.platform==='win32'?['--test-concurrency=4']:[];
 await executeAsync(process.execPath,['--test',...concurrency,'--test-reporter=./scripts/impact-node-reporter.mjs',...files],{root,log,env});
 if(results){
  const entries=await readdir(results,{withFileTypes:true});
  const reports=entries.filter(entry=>entry.isFile()&&entry.name.endsWith('.trx'));
  if(reports.length!==1)throw Error('Missing or duplicate C# TRX from the Node foundation');
  outputs.push(path.join(results,reports[0].name));
 }
 return {outputs:outputs.map(file=>path.relative(root,file).replaceAll('\\','/'))};
}
