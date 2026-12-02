import {mkdtemp,mkdir,writeFile,rm,readFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import path from 'node:path';
import {git,hash,stable} from '../scripts/impact-plan.mjs';
export async function put(root,name,value){await mkdir(path.dirname(path.join(root,name)),{recursive:true});await writeFile(path.join(root,name),value);}
export async function fixture(body){const root=await mkdtemp(path.join(tmpdir(),'impact-proof-'));try{
 const manifest=JSON.parse(await readFile(new URL('../contracts/test-impact.json',import.meta.url),'utf8'));
 git(root,['init','-q']);await put(root,'.gitignore','.local/\nartifacts/\napps/android/app/build/\n');await put(root,'contracts/test-impact.json',JSON.stringify(manifest));
 await put(root,'contracts/feature-baseline.json',JSON.stringify({schema:1,features:[{id:'synthetic',behavior:'Retain accepted inventory',checks:[{layer:'node',suite:'synthetic.test.mjs',test:'synthetic'}]}]}));
 await put(root,'config/delivery.json',JSON.stringify({schema:1,private:true,repository:'example-owner/preview',packageName:'test',signerSha256:'a'.repeat(64)}));
 await put(root,'README.md','baseline');for(const f of ['tests/impact-plan.test.mjs','tests/release-validation.test.mjs','tests/feature-baseline.test.mjs','tests/performance-synthetic.test.mjs','tests/diagnostic-chats.test.mjs'])await put(root,f,'synthetic');
 git(root,['add','.']);git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','accepted']);const base=git(root,['rev-parse','HEAD']).trim();
 const delivered=JSON.stringify({source:base,passed:true,state:'published',apkSha256:'a'.repeat(64)}),file='.local/impact-validation/deliveries/'+hash(delivered)+'.json';await put(root,file,delivered);
 await put(root,'.local/impact-validation/published-baseline.json',JSON.stringify({schema:1,state:'published',source:base,apkSha256:'a'.repeat(64),delivery:{file,sha256:hash(delivered)}}));
 await body(root,base);
}finally{await rm(root,{recursive:true,force:true});}}
export const validationHooks={collectorIdentity:'fixture-collector-v2',validateSecurity:async report=>{if(!report.passed)throw Error('Synthetic security failure');return report;}};
export async function fakeStage(root,plan,stage,directory){const file=path.join(directory,stage.id+'.log');await writeFile(file,stage.kind==='specs'?'Totals: 1 passed, 0 failed (1 items)':'Executed synthetic check '+stage.id);const outputs=[path.relative(root,file).replaceAll('\\','/')];if(stage.kind==='security'){const report=path.join(directory,'security.json');await writeFile(report,JSON.stringify({passed:true,validUntil:'2099-01-01T00:00:00Z'}));outputs.push(path.relative(root,report).replaceAll('\\','/'));}return {outputs};}

export async function minimalClient(root){await put(root,'contracts/test-impact.json',stable({schema:1,modules:{control:{owns:['**'],fallback:true,target:'apk'}},explicitModules:{}}));for(const suite of ['DistributionScenarioTest','ProcessRestoreTest'])await put(root,'apps/android/app/src/androidTest/java/dev/codex/mobile/'+suite+'.kt','class '+suite+' {\n@Test fun probe() {}\n}');await put(root,'.local/signing/debug.keystore','synthetic local key');}
export const nativeRaw=(suite,name)=>`INSTRUMENTATION_STATUS: class=dev.codex.mobile.${suite}\nINSTRUMENTATION_STATUS: test=${name}\nINSTRUMENTATION_STATUS_CODE: 0\nOK (1 test)\nINSTRUMENTATION_CODE: -1\n`;
