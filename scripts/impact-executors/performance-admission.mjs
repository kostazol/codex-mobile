import path from 'node:path';
import {readFile,writeFile} from 'node:fs/promises';
import {checkPerformanceDelivery,isImpactPerformanceDirectory,performanceEvidencePath} from '../performance-delivery.mjs';
import {inspectDistributionApk,distributionPaths} from '../distribution.mjs';
import {featureSourceDigest} from '../feature-inventory.mjs';
import {validationInputs} from '../validation-inputs.mjs';
import {hash} from '../impact-util.mjs';
import {validateProof} from '../impact-proof.mjs';
import {executionSchema} from '../impact-inputs.mjs';

const modes=['before','measure'];

export async function readPerformanceCohort(root,mode,entry) {
 const stage='performance-'+mode;
 if(!modes.includes(mode)||entry?.stage!==stage||!entry.key)throw Error('Missing controlled performance cohort proof: '+mode);
 const verifiedText=new Map(),proof=await validateProof(root,entry.reference,{stage,key:entry.key,verifiedText});
 if(proof.executionSchema!==executionSchema||proof.phase!=='raw-exit'||proof.processExitCode!==0)throw Error('Incomplete controlled performance cohort proof: '+mode);
 const output=name=>{
  const matches=proof.outputs.filter(row=>path.posix.basename(row.original)===name);
  if(matches.length!==1)throw Error('Missing or duplicate archived performance '+name);
  return matches[0];
 };
 const summary=output('result.json'),capture=output('performance-capture.json');
 const directory=path.posix.dirname(summary.original);
 if(!isImpactPerformanceDirectory(directory,mode)||path.posix.dirname(capture.original)!==directory)throw Error('Archived performance capture belongs to another cohort');
 const report=JSON.parse(verifiedText.get(summary.file));
 await performanceEvidencePath(root,mode,report.rawDirectory,directory);
 return {directory,report,capture:JSON.parse(verifiedText.get(capture.file))};
}

export async function run(root,plan,stage,directory,options={}) {
 const executionIds=Object.fromEntries(modes.map(mode=>[mode,options.performanceProofs?.[mode]?.reference?.id]));
 if(modes.some(mode=>!executionIds[mode]||executionIds[mode]!==stage.performanceExecutionIds?.[mode]))throw Error('Controlled performance proof identities changed');
 const cohorts=Object.fromEntries(await Promise.all(modes.map(async mode=>[mode,await readPerformanceCohort(root,mode,options.performanceProofs[mode])])));
 const distribution=await inspectDistributionApk(path.join(root,distributionPaths.apk));
 const result=await checkPerformanceDelivery(root,{
  apk:distribution.sha256,tests:hash(await readFile(path.join(root,distributionPaths.testApk))),
  sourceInputs:await featureSourceDigest(root),sourceRevision:plan.producer,
  validationInputs:{performance:await validationInputs(root,'performance')},distribution,
 },cohorts);
 const file=path.join(directory,'performance-admission.json'),log=path.join(directory,stage.id+'.log');
 await writeFile(file,JSON.stringify({...result,executionIds}));
 await writeFile(log,'Controlled performance pair validated');
 return {outputs:[file,log].map(file=>path.relative(root,file).replaceAll('\\','/'))};
}
