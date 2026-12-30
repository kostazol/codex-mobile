import {nativeClassesInSource} from './impact-kotlin.mjs';
export {nativeClassesInSource} from './impact-kotlin.mjs';
import {hash,stable,git,matches,sourceFiles} from './impact-util.mjs';
export {hash,stable,git,matches,sourceFiles} from './impact-util.mjs';
import {readFile,readdir,lstat} from 'node:fs/promises';
import {readFileSync} from 'node:fs';
import path from 'node:path';
import {featureSourceDigest,loadFeatureBaseline} from './feature-inventory.mjs';
import {usesNeutralPublicPush} from './impact-push.mjs';
export const impactPolicyVersion = 1;
export function validateImpactManifest(manifest) {
  if(manifest?.schema!==1||!manifest.modules||!Object.keys(manifest.modules).length)throw Error('Missing impact matrix');
  const ids=new Set(Object.keys(manifest.modules));
  for(const [id,m] of Object.entries(manifest.modules)) {
    if(!/^[a-z][a-z0-9-]*$/.test(id)||!Array.isArray(m.owns)||!m.owns.length||!['apk','server','source'].includes(m.target))throw Error('Invalid impact module '+id);
    for(const dep of [...m.dependsOn??[],...m.consumers??[]])if(!ids.has(dep))throw Error('Unknown impact dependency '+dep);
  }
  const visiting=new Set(),done=new Set();function visit(id){if(visiting.has(id))throw Error('Cyclic impact dependencies');if(done.has(id))return;visiting.add(id);for(const dep of [...manifest.modules[id].dependsOn??[],...Object.keys(manifest.modules).filter(x=>manifest.modules[x].consumers?.includes(id))])visit(dep);visiting.delete(id);done.add(id);}for(const id of ids)visit(id);
  for(const list of Object.values(manifest.explicitModules??{}))for(const id of list)if(!ids.has(id))throw Error('Unknown explicit module '+id);
  return manifest;
}
export function owners(manifest,file) {
  const found=Object.entries(manifest.modules).filter(([,m])=>m.owns.some(p=>matches(p,file)));
  const specific=found.filter(([,m])=>!m.fallback);
  if(!specific.length&&/^apps\/android\/.*\/src\/(?:androidTest|test)\//.test(file)&&manifest.modules['android-tests'])return ['android-tests'];
  return (specific.length?specific:found).map(([id])=>id).sort();
}
export function selectImpact(manifest,files,requested=[],overrides={}) {
  validateImpactManifest(manifest);const selected=new Set(),reasons={},unknown=[];
  const add=(id,why)=>{if(!manifest.modules[id])throw Error('Unknown module '+id);const fresh=!selected.has(id);selected.add(id);(reasons[id]??=[]).push(why);return fresh;};
  for(const file of [...new Set(files)].sort()) {
    const found=overrides[file]??owners(manifest,file);if(!found.length){unknown.push(file);for(const id of ['android-common','server-common','tooling'])add(id,'unmapped path: '+file);}
    else for(const id of found)add(id,'changed: '+file);
  }
  for(const requestedId of requested)for(const id of requestedId==='all'?Object.keys(manifest.modules):manifest.explicitModules?.[requestedId]??[requestedId])add(id,'explicit recheck: '+requestedId);
  let changed=true;while(changed){changed=false;for(const [id,m] of Object.entries(manifest.modules)){
    for(const dep of m.dependsOn??[])if(selected.has(dep)&&!selected.has(id))changed=add(id,'consumer of '+dep)||changed;
    if(selected.has(id))for(const consumer of m.consumers??[])if(!selected.has(consumer))changed=add(consumer,'shared change in '+id)||changed;
  }}
  return {modules:[...selected].sort(),reasons:Object.fromEntries(Object.entries(reasons).sort()),unknown};
}
export function resolveImpactBase(root,base) {
  const emptyTree=()=>git(root,['hash-object','-t','tree','--stdin'],{input:''}).trim();
  if(!base){
    for(const file of ['.local/impact-validation/published-baseline.json','contracts/validation-baseline.json'])try {
      const accepted=JSON.parse(readFileSync(path.join(root,file),'utf8'));
      if(accepted.schema!==1||accepted.state!=='published'||!/^[a-f0-9]{40}$/.test(accepted.source)||!/^[a-f0-9]{64}$/.test(accepted.apkSha256))throw Error('Invalid accepted baseline');
      if(file.startsWith('.local/')){if(!/^\.local\/impact-validation\/deliveries\/[a-f0-9]{64}\.json$/.test(accepted.delivery?.file)||!accepted.delivery.file.endsWith(accepted.delivery.sha256+'.json'))throw Error('Invalid publication baseline path');const raw=readFileSync(path.join(root,accepted.delivery.file));const proof=JSON.parse(raw);if(hash(raw)!==accepted.delivery.sha256||(proof.publicSource??proof.source)!==accepted.source||proof.passed!==true||proof.state!=='published'||proof.apkSha256!==accepted.apkSha256)throw Error('Modified publication baseline');}
      // The earlier APK supplies a version floor. Its source is outside the
      // public Git history, so include the whole tree until the first release.
      if(file==='contracts/validation-baseline.json'&&accepted.sourceHistory==='legacy')break;
      base=accepted.source;break;
    }catch(e){if(e.code!=='ENOENT')throw e;}
  }
  if(base){if(!/^[A-Za-z0-9][A-Za-z0-9._/^-]*$/.test(base)||base.startsWith('-'))throw Error('Invalid impact baseline');return base===emptyTree()?base:git(root,['rev-parse','--verify',base+'^{commit}']).trim();}
  // No accepted release yet: compare every tracked file, not just a clean HEAD.
  return emptyTree();
}
export function changedFiles(root,base) {
  return [...new Set([...git(root,['diff','--name-only','--no-renames','-z',base,'--']).split('\0'),...git(root,['ls-files','--others','--exclude-standard','-z']).split('\0')].filter(Boolean))].sort();
}
async function readInputs(root,files) {
  const rows=[];for(const file of [...new Set(files)].sort()) {
    if(path.isAbsolute(file)||file.split('/').some(p=>!p||p==='..'||p==='.'))throw Error('Invalid impact input path');
    try{const info=await lstat(path.join(root,file));if(!info.isFile()||info.isSymbolicLink())throw Error('Impact inputs must be ordinary files');rows.push({file,sha256:hash(await readFile(path.join(root,file)))});}catch(e){if(e.code!=='ENOENT')throw e;rows.push({file,sha256:null});}
  }return rows;
}
function dependencies(manifest,ids){const all=new Set(ids);function add(id){for(const dep of [...manifest.modules[id].dependsOn??[],...Object.keys(manifest.modules).filter(x=>manifest.modules[x].consumers?.includes(id))])if(!all.has(dep)){all.add(dep);add(dep);}}for(const id of ids)add(id);return all;}
const uniq=values=>[...new Set(values)].sort();
function selectNodeChecks(entries,inventory,changed){
  const tests=inventory.filter(file=>/^tests\/.*\.test\.(?:mjs|ts)$/.test(file));
  const selected=new Set();
  for(const pattern of uniq(entries.flatMap(entry=>entry.node??[]))){
    const matchesPattern=tests.filter(file=>matches(pattern,file));
    if(!matchesPattern.length)throw Error('Impact test pattern has no files: '+pattern);
    for(const file of matchesPattern)selected.add(file);
  }
  // Changed and new test files are still run even when their owner declares a narrower list.
  const changedPaths=new Set(changed);
  for(const test of tests)if(changedPaths.has(test))selected.add(test);
  // Hosted runtime checks use the real package only; always retain the
  // accepted portable host suite in the Node selection.
  if(selected.has('tests/csharp-hosted-runtime.test.mjs')){
    const portable='tests/desktop-host.test.mjs';
    if(!tests.includes(portable))throw Error('Missing portable Desktop host test: '+portable);
    selected.add(portable);
  }
  return [...selected].sort();
}
// Reviewed forward changes to the complete app build script. An unfamiliar
// script, including one with matching text in a Kotlin string, keeps full scope.
const reviewedAndroidTestGradleStates=[
  '128637a5f669535e1f8bfe3a6dece0f2c30339983bc6531100fe46390a603dc2', // Shared test fixture paths and AndroidX Test Rules
  'd3b484466dcd78d172ac6aec4efcbefa6bc2e0b95c8f69a00e3f9c9519f65df3', // Dedicated Android test fixtures
  '23325323cb7068f9a50786f39674f303031cd3b8f883c9d46399fbcad64ac9bd', // Unused AndroidX Test Rules removed
];
const reviewedVersionOnlyGradleStates=new Set([
  '11c3f4340956db4b137c7703398b9f5f95a612a4a7949781ff0e2830b7964274', // AGP built-in Kotlin, 37.1 compile SDK and Markdown test dependencies
  ...reviewedAndroidTestGradleStates,
  '98ace7dc6fb1d20f58b2c1f3d6a5f9589a9bed1fcc3fdd76c6674fac715d06c4', // Compose classpath and keep inference inputs at 3b7f1a4
  'e1eb7f043497842a9cd9ddfdc722aa8b0d7344ad084e6b0428c68c349846faa2', // Release channel and preview keep inputs validated at effc9b85
]);
function normalizeAndroidGradleVersion(source) {
  const text=source.replaceAll('\r\n','\n');
  const prefix='\n        applicationId = "dev.codex.mobile"\n        minSdk = 28\n        targetSdk = 36\n';
  const suffix='        buildConfigField("boolean", "ALLOW_LOOPBACK_HTTP", "false")\n        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"\n    }\n';
  const anchor=text.indexOf(prefix);
  if(anchor<0||anchor!==text.lastIndexOf(prefix))return;
  const start=anchor+prefix.length;
  const version=/^        versionCode = [1-9]\d*\n        versionName = "\d+\.\d+\.\d+"\n/.exec(text.slice(start));
  if(!version)return;
  const end=start+version[0].length;
  if(!text.startsWith(suffix,end))return;
  return text.slice(0,start)+'        versionCode = VERSION\n        versionName = "VERSION"\n'+text.slice(end);
}
export async function createImpactPlan(root,{base,modules=[],files:specifiedFiles}={}) {
  const manifest=validateImpactManifest(JSON.parse(await readFile(path.join(root,'contracts/test-impact.json'),'utf8')));
  await loadFeatureBaseline(root); // preserve the accepted-test inventory independently of run frequency
  const baseline=resolveImpactBase(root,base),files=specifiedFiles??changedFiles(root,baseline),overrides={};
  const versionFile='apps/android/app/build.gradle.kts';
  let reviewedAndroidTestChange=false;
  if(files.includes(versionFile))try {
    const previous=git(root,['show',baseline+':'+versionFile]),current=await readFile(path.join(root,versionFile),'utf8');
    const previousNormalized=normalizeAndroidGradleVersion(previous),currentNormalized=normalizeAndroidGradleVersion(current);
    if(previousNormalized&&currentNormalized){
      const previousState=reviewedAndroidTestGradleStates.indexOf(hash(previousNormalized));
      const currentHash=hash(currentNormalized),currentState=reviewedAndroidTestGradleStates.indexOf(currentHash);
      if(previous!==current&&previousNormalized===currentNormalized&&reviewedVersionOnlyGradleStates.has(currentHash))overrides[versionFile]=['release-metadata'];
      else if(previousState>=0&&currentState>previousState){
        reviewedAndroidTestChange=true;
        overrides[versionFile]=owners(manifest,versionFile).filter(id=>id!=='performance');
      }
    }
  }catch{}
  const selection=selectImpact(manifest,files,modules,overrides);
  if(reviewedAndroidTestChange)selection.reasons['apk-build']?.push('reviewed Android test fixture and dependency changes: '+versionFile);
  const allFiles=await sourceFiles(root),entries=selection.modules.map(id=>manifest.modules[id]);
  const relevant=dependencies(manifest,selection.modules);
  const selectedFiles=allFiles.filter(file=>owners(manifest,file).some(id=>relevant.has(id)));
  const policyFiles=['contracts/test-impact.json','contracts/feature-baseline.json',...allFiles.filter(f=>f.startsWith('scripts/')&&/\.(?:mjs|json)$/.test(f))];
  const changedJvm=files.filter(f=>/apps\/android\/.*\/src\/test\/.*Test\.kt$/.test(f)).map(f=>path.basename(f,'.kt'));
  const changedCSharp=[];for(const f of files.filter(f=>/^server\/CodexMobile.Tests\/.*Tests?\.cs$/.test(f)))try{changedCSharp.push(...[...(await readFile(path.join(root,f),'utf8')).matchAll(/\bclass\s+([A-Za-z0-9_]+Tests?)\b/g)].map(x=>x[1]));}catch(e){if(e.code!=='ENOENT')throw e;try{changedCSharp.push(...[...git(root,['show',baseline+':'+f]).matchAll(/\bclass\s+([A-Za-z0-9_]+Tests?)\b/g)].map(x=>x[1]));}catch{}}
  const jvm=uniq([...entries.flatMap(x=>x.jvm??[]),...changedJvm]),csharp=uniq([...entries.flatMap(x=>x.csharp??[]),...changedCSharp]);
  const node=selectNodeChecks(entries,allFiles,files);
  // Git still lists tracked files deleted from the working tree. Reject a
  // missing selector at planning time, before any compiled output can be used.
  await Promise.all(node.map(async file=>{
    const info=await lstat(path.join(root,file)).catch(error=>{if(error.code!=='ENOENT')throw error;});
    if(!info?.isFile()||info.isSymbolicLink())throw Error('Impact test pattern has no files: '+file);
  }));
  const changedNative=[];
  for(const f of files.filter(f=>/apps\/android\/.*\/src\/androidTest\/.*\.kt$/.test(f)))try{changedNative.push(...nativeClassesInSource(await readFile(path.join(root,f),'utf8')).filter(x=>x.methods.length).map(x=>x.suite));}catch(e){if(e.code!=='ENOENT')throw e;try{changedNative.push(...nativeClassesInSource(git(root,['show',baseline+':'+f])).filter(x=>x.methods.length).map(x=>x.suite));}catch{}}
  const native=uniq([...entries.flatMap(x=>x.native??[]),...changedNative.filter(x=>x!=='LivePushScenarioTest')]),nativeDotnet=uniq(entries.flatMap(x=>x.nativeDotnet??[]));
  const liveFcm=entries.some(x=>x.liveFcm),neutralPush=liveFcm&&await usesNeutralPublicPush(root);
  const apk=entries.some(x=>x.target==='apk'),server=entries.some(x=>x.target==='server');
  const client=apk||entries.some(x=>x.smoke)||nativeDotnet.length>0||neutralPush;
  if(neutralPush){
    selection.reasons['neutral-push']=['verify the signed public APK and installed app with neutral Push configuration'];
    (selection.reasons['apk-build']??=[]).push('exact APK and instrumentation for the public neutral Push check');
  }
  const performance=(modules.includes('performance')||modules.includes('all'))&&entries.some(x=>x.performance);
  const plan={schema:1,policyVersion:impactPolicyVersion,policySha256:hash(stable(manifest)),base:baseline,producer:git(root,['rev-parse','HEAD']).trim(),mode:modules.length?'recheck':'impact',requested:modules,changed:files,...selection,
    targets:{apk,server,client},checks:{node,jvm,csharp,native,nativeDotnet,liveFcm,...(neutralPush?{neutralPush}:{}),performance,desktop:entries.some(x=>x.desktop)},
    broadApk:modules.includes('apk')||modules.includes('all'),broadServer:modules.includes('server')||modules.includes('all'),
    inputs:await readInputs(root,uniq([...selectedFiles,...policyFiles,...files])),sourceSha256:await featureSourceDigest(root),
    coverage:Object.keys(manifest.modules).filter(id=>!selection.modules.includes(id)).map(id=>({module:id,state:'not-run',reason:'unchanged by this plan; no current-candidate pass claimed'}))};
  plan.id=hash(stable({...plan,producer:undefined}));return plan;
}
export function samePlan(left,right){return left?.schema===1&&left.id===right.id;}
