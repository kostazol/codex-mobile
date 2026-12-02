import {readFile,writeFile,mkdir,lstat} from 'node:fs/promises';
import path from 'node:path';
import {hash,stable} from './impact-util.mjs';
import {assertReleasePath} from './release-paths.mjs';
export const impactDirectory='.local/impact-validation';
const sha256=/^[a-f0-9]{64}$/;
const textOutput=/\.(?:json|log|trx|txt|xml)$/i;
const protectedState=root=>[path.join(root,'.local/bff')];
export async function readJson(file){return JSON.parse(await readFile(file,'utf8'));}
export async function safeImpactDirectory(root) {
 const directory=path.join(root,impactDirectory);await assertReleasePath(directory,protectedState(root));await mkdir(directory,{recursive:true});return directory;
}

async function writeArchiveEntry(root,target,bytes) {
 await assertReleasePath(target,protectedState(root));
 try { await writeFile(target,bytes,{flag:'wx'}); }
 catch(error){
  if(error.code!=='EEXIST')throw error;
  await assertReleasePath(target,protectedState(root));
  if(!(await readFile(target)).equals(bytes))throw Error('Existing archive entry does not match its content address');
 }
}

export async function archiveProof(root,body,files) {
 const directory=await safeImpactDirectory(root),raw=[];
 for(const name of ['objects','proofs']){
  const target=path.join(directory,name);
  await assertReleasePath(target,protectedState(root));
  await mkdir(target,{recursive:true});
 }
 for(const file of files) {
  const target=path.resolve(root,file);if(!target.startsWith(path.resolve(root)+path.sep))throw Error('Proof output escaped workspace');
  await assertReleasePath(target,protectedState(root));const info=await lstat(target);if(!info.isFile())throw Error('Missing proof output');
  const bytes=await readFile(target),sha256=hash(bytes),relative=impactDirectory+'/objects/'+sha256;
  await writeArchiveEntry(root,path.join(root,relative),bytes);
  raw.push({original:file,file:relative,sha256,mtimeMs:info.mtimeMs});
 }
 const proof={...body,schema:1,kind:'executed',outputs:raw};const bytes=Buffer.from(stable(proof)),id=hash(bytes);
 await writeArchiveEntry(root,path.join(directory,'proofs',id+'.json'),bytes);
 return {id,file:impactDirectory+'/proofs/'+id+'.json'};
}

export async function readProofOutput(root,output){
 if(!sha256.test(output?.sha256??'')||output.file!==impactDirectory+'/objects/'+output.sha256)throw Error('Invalid archived output');
 const target=path.join(root,output.file);
 await assertReleasePath(target,protectedState(root));
 const bytes=await readFile(target);
 if(hash(bytes)!==output.sha256)throw Error('Modified or missing raw output');
 return bytes;
}

export async function validateProof(root,reference,{stage,key,verifiedText}={}) {
 if(!sha256.test(reference?.id??'')||reference.file!==impactDirectory+'/proofs/'+reference.id+'.json')throw Error('Invalid proof reference');
 await assertReleasePath(path.join(root,reference.file),protectedState(root));
 const bytes=await readFile(path.join(root,reference.file));if(hash(bytes)!==reference.id)throw Error('Modified execution proof');const proof=JSON.parse(bytes);
 if(proof.schema!==1||proof.kind!=='executed'||proof.passed!==true||!Array.isArray(proof.outputs)||!proof.outputs.length||stage&&proof.stage!==stage||key&&proof.key!==key)throw Error('Failed or incompatible execution proof');
 const batchSize=8;
 for(let start=0;start<proof.outputs.length;start+=batchSize){
  const batch=proof.outputs.slice(start,start+batchSize);
  const verified=await Promise.allSettled(batch.map(async output=>{
   const bytes=await readProofOutput(root,output);
   return verifiedText&&textOutput.test(output.original)?bytes.toString('utf8'):undefined;
  }));
  // Drain the batch and apply verified text in proof order, reporting its first failure.
  for(const [index,result] of verified.entries()){
   if(result.status==='rejected')throw result.reason;
   if(result.value!==undefined)verifiedText.set(batch[index].file,result.value);
  }
 }
 return proof;
}
export function requireRecords(records,expected) {
 if(!Array.isArray(records)||!records.length||records.some(x=>x.status!=='passed'))throw Error('Failed, skipped or missing executed tests');
 for(const id of expected)if(!records.some(x=>x.id===id))throw Error('Required test did not execute: '+id);
 return records;
}
