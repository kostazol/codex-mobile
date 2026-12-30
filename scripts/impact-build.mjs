import {mkdir,open,readFile,unlink,writeFile} from 'node:fs/promises';
import path from 'node:path';
import {hash} from './impact-util.mjs';
import {compileInputs,executionSchema} from './impact-inputs.mjs';
import {validateProof,impactDirectory,readProofOutput} from './impact-proof.mjs';
import {distributionPaths} from './distribution.mjs';
import {assertReleasePath} from './release-paths.mjs';

export async function requirePreparedImpactApk(root,{retainedBuild}={}){
 const file=path.join(root,impactDirectory,'build.json');
 const protectedState=[path.join(root,'.local/bff')];
 await assertReleasePath(file,protectedState);
 const build=JSON.parse(await readFile(file,'utf8'));
 const inputs=build.compileInputs?.sha256;
 if(build.schema!==2||!/^[a-f0-9]{64}$/.test(build.key??'')||inputs!==(await compileInputs(root)).sha256)
  throw Error('Prepared APK compilation inputs changed; run validation run');
 const raw=await validateProof(root,build.execution,{stage:'apk-build',key:build.key});
 if(raw.executionSchema!==executionSchema||raw.phase!=='raw-exit'||raw.processExitCode!==0||raw.compileInputs?.sha256!==inputs
    ||raw.candidateApkSha256!==build.apkSha256||raw.instrumentationApkSha256!==build.testsSha256)
  throw Error('Prepared build does not match its archived execution');
 if(retainedBuild&&(retainedBuild.executionId!==build.execution.id||retainedBuild.apkSha256!==build.apkSha256||
    retainedBuild.testsSha256!==build.testsSha256))throw Error('Retained APK pair differs from the prepared build');
 const missing=[];
 for(const [original,expected]of [[distributionPaths.apk,build.apkSha256],[distributionPaths.testApk,build.testsSha256]]){
  const matching=raw.outputs.filter(output=>output.original===original);
  if(matching.length!==1||matching[0].sha256!==expected)throw Error('Prepared build has incomplete archived APK evidence');
  const target=path.join(root,original);
  await assertReleasePath(target,protectedState);
  try{
   if(hash(await readFile(target))!==expected)throw Error('Prepared APK/test bytes changed');
  }catch(error){
   if(!retainedBuild||error.code!=='ENOENT')throw error;
   missing.push({target,output:matching[0]});
  }
 }
 // Only restore absent Gradle outputs from the admitted pair. Existing bytes
 // must match even when their sibling has been cleaned.
 if(missing.length){
  const file=path.join(root,'.local/validation-runner.lock');
  const lock=await open(file,'wx');
  try{
   await lock.writeFile(String(process.pid));
   for(const {target,output} of missing){
    await mkdir(path.dirname(target),{recursive:true});
    await assertReleasePath(target,protectedState);
    await writeFile(target,await readProofOutput(root,output),{flag:'wx'});
   }
  }finally{try{await lock.close();}finally{await unlink(file);}}
 }
 return build;
}
export async function buildCacheMatches(root,proof){try{return hash(await readFile(path.join(root,distributionPaths.apk)))===(proof.candidateApkSha256??proof.distribution?.sha256)&&hash(await readFile(path.join(root,distributionPaths.testApk)))===(proof.instrumentationApkSha256??proof.testsSha256);}catch{return false;}}
