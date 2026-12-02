import {lstat,unlink} from 'node:fs/promises';
import path from 'node:path';
export async function prepareNodeSources(root,files) {
 for(const file of files) {
  if(!/^tests\/[^\0]+\.test\.(?:mjs|ts)$/.test(file)||file.split('/').includes('..'))throw Error('Invalid selected Node source');
  const info=await lstat(path.join(root,file)).catch(()=>null);
  if(!info?.isFile()||info.isSymbolicLink())throw Error('Missing selected Node source: '+file);
 }
 // tsc does not clean deleted outputs. Recreate every selected TS output.
 for(const file of files.filter(x=>x.endsWith('.ts')))await unlink(path.join(root,'dist',file.replace(/\.ts$/,'.js'))).catch(e=>{if(e.code!=='ENOENT')throw e;});
}
