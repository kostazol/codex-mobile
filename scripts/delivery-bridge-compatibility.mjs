import {readFile,lstat,realpath} from 'node:fs/promises';
import {createReadStream} from 'node:fs';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import path from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {git,hash,stable} from './impact-util.mjs';
import {assertReleasePath} from './release-paths.mjs';
import {isBridgeReleaseTag} from './delivery-bridge.mjs';
import {continuityCriterion, requireQueueContinuity} from './queue-continuity.mjs';

export const catalogPath='compatibility/windows-shared.json';
const repository='kostazol/codex-mobile';
const catalogUrl='https://raw.githubusercontent.com/'+repository+'/main/'+catalogPath;
const sha256=/^[a-f0-9]{64}$/,commitId=/^[a-f0-9]{40}$/;
const component='(?:0|[1-9][0-9]{0,4})';
const triplet=component+'\\.'+component+'\\.'+component;
const nativeVersion=new RegExp('^'+triplet+'$');
const desktopVersion=new RegExp('^'+triplet+'\\.'+component+'$');
const bridgeVersionPattern=new RegExp('^'+triplet+'(?:-preview\\.'+component+')?$');
const evidenceUrl=/^https:\/\/github\.com\/kostazol\/codex-mobile\/(?:commit\/[a-f0-9]{40}|blob\/[a-f0-9]{40}\/[A-Za-z0-9_/-]+\.md(?:#[a-z0-9_-]+)?)$/;
const ensure=(ok,message)=>{if(!ok)throw Error(message);};
const matches=(value,pattern)=>typeof value==='string'&&value===value.trim()&&pattern.test(value);
const version=value=>matches(value,bridgeVersionPattern);
const validDate=value=>typeof value==='string'&&/^\d{4}-\d{2}-\d{2}$/.test(value)&&value.slice(0,4)!=='0000'&&Number.isFinite(Date.parse(value))&&new Date(value).toISOString().slice(0,10)===value;
const keys=(value,expected)=>value&&typeof value==='object'&&!Array.isArray(value)&&Object.keys(value).sort().join(',')===[...expected].sort().join(',');
const rowFields=['platform','mode','bridgeVersion','desktopVersion','appServerVersion','appServerSha256','status','verifiedOn','evidence'];
const identity=row=>[row.bridgeVersion,row.desktopVersion,row.appServerVersion,row.appServerSha256].join('|');

export const requiresBridgeCatalog=(channel,bridge)=>Boolean(bridge&&channel.private===false&&channel.repository===repository);

export function compareVersion(a,b){
 const parts=value=>{const [base,preview]=value.split('-preview.');return [...base.split('.').map(Number),preview===undefined?Number.MAX_SAFE_INTEGER:Number(preview)];};
 const x=parts(a),y=parts(b);
 for(let i=0;i<x.length;i++)if(x[i]!==y[i])return x[i]-y[i];
 return 0;
}

/** Match the installed Bridge parser's bounded, exact-identity public format. */
export function readCompatibilityCatalog(text){
 ensure(typeof text==='string'&&Buffer.byteLength(text)>0&&Buffer.byteLength(text)<=96*1024,'Invalid compatibility catalog size');
 const catalog=JSON.parse(text);
 ensure(keys(catalog,['schema','entries'])&&catalog.schema===1&&Array.isArray(catalog.entries)&&catalog.entries.length<=256,'Invalid compatibility catalog');
 const identities=new Set();
 for(const row of catalog.entries){
  const hasFix=Object.hasOwn(row??{},'fixedBridgeVersion');
  ensure(keys(row,hasFix?[...rowFields,'fixedBridgeVersion']:rowFields)&&row.platform==='win-x64'&&row.mode==='shared'&&
   version(row.bridgeVersion)&&matches(row.desktopVersion,desktopVersion)&&
   matches(row.appServerVersion,nativeVersion)&&matches(row.appServerSha256,sha256)&&
   ['verified','incompatible'].includes(row.status)&&validDate(row.verifiedOn)&&
   matches(row.evidence,evidenceUrl)&&row.evidence.length<=256,'Invalid compatibility catalog row');
  ensure(!hasFix||(row.status==='incompatible'&&version(row.fixedBridgeVersion)&&compareVersion(row.fixedBridgeVersion,row.bridgeVersion)>0),
   'Invalid compatibility fixed version');
  const id=identity(row);ensure(!identities.has(id),'Duplicate compatibility tuple');identities.add(id);
 }
 return catalog;
}

/** A new runtime, installer, contract or unknown path always needs fresh live evidence. */
export function canReuseCompatibility(root,previousSource,source,repositoryGit=git){
 if(!matches(previousSource,commitId)||!matches(source,commitId))return false;
 try{repositoryGit(root,['merge-base','--is-ancestor',previousSource,source]);}catch{return false;}
 const changes=repositoryGit(root,['diff','--name-only','--no-renames',previousSource,source,'--']).trim().split(/\r?\n/).filter(Boolean);
 return changes.every(file=>['AGENTS.md','README.md','contracts/test-impact.json','contracts/feature-baseline.json','contracts/server-migration.json',
  'scripts/delivery.mjs','scripts/delivery-timeline.mjs','scripts/delivery-bridge-compatibility.mjs','scripts/delivery-notes.mjs',
  'scripts/delivery-candidate.mjs'].includes(file)||
  ['docs/','compatibility/','tests/','server/CodexMobile.Tests/','apps/desktop/tests/','apps/desktop/windows-tests/','apps/android/'].some(prefix=>file.startsWith(prefix))||
  /^scripts\/impact-[^/]*\.mjs$/.test(file)&&file!=='scripts/impact-util.mjs');
}

export async function readBridgeQualificationReceipt(root,file){
 const target=path.resolve(root,file),relative=path.relative(root,target);
 ensure(relative&&relative!=='..'&&!relative.startsWith('..'+path.sep)&&!path.isAbsolute(relative),'Compatibility evidence must be inside the workspace');
 await assertReleasePath(target,[path.join(root,'.local/bff')]);
 const info=await lstat(target);
 ensure(info.isFile()&&info.size>0&&info.size<=256*1024,'Invalid compatibility evidence file');
 const bytes=await readFile(target);
 return {value:JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/,'')),sha256:hash(bytes)};
}

const requiredReads=['projects','composer','catalogRunning','activity','questions','history','catalogSettled','composerSettingsPreserved'];
function liveQualification(activation,acceptance,source,bridge,bridgeVersion){
 const a=activation.value,r=acceptance.value;
 const continuity=a.retained===true&&['desktop','daemon','launcher'].every(key=>a.continuity?.[key]===true);
 const replaced=a.retained===false&&a.backupVerified===true&&a.rollbackInventoryVerified===true&&a.startupPreserved===true&&a.readiness?.ready===true;
 ensure(a.passed===true&&(continuity||replaced)&&a.version===bridgeVersion&&a.source===source&&a.setupSha256===bridge.sha256&&
  Number.isSafeInteger(a.backendPid)&&a.backendPid>0&&a.pairingPreserved===true,'Installed qualification differs from the release candidate');
 ensure(r.passed===true&&r.bridge===bridgeVersion&&r.backendPid===a.backendPid&&
  r.desktop===a.desktopVersion&&r.appServer===a.nativeVersion&&r.nativeSha256===a.nativeSha256&&
  matches(r.desktop,desktopVersion)&&matches(r.appServer,nativeVersion)&&matches(r.nativeSha256,sha256)&&
  Number.isFinite(Date.parse(a.checkedAt))&&Number.isFinite(Date.parse(r.createdAt))&&Date.parse(a.checkedAt)<=Date.parse(r.createdAt)&&Date.parse(r.createdAt)<=Date.now()+5000&&
  r.sharedTuplePreserved===true&&r.completedDistinctFifoTurns===4&&
  ['emptyMobileQueue','desktopObservedExactFifoTurns','waitingFifoObserved','acknowledgedReplayPreservedQueue','archived','temporaryPairingRevoked','permanentPairingPreserved'].every(key=>r[key]===true)&&
  requiredReads.every(key=>r.authenticatedReads?.[key]?.verified===true&&r.authenticatedReads[key].status===200),'Live compatibility acceptance is incomplete or belongs to another owner');
 requireQueueContinuity(r);
 const verifiedOn=new Date(r.createdAt).toISOString().slice(0,10);
 return {mode:'live',rows:[{platform:'win-x64',mode:'shared',bridgeVersion,desktopVersion:r.desktop,
  appServerVersion:r.appServer,appServerSha256:r.nativeSha256,status:'verified',verifiedOn}],
  reportText:[`Bridge ${bridgeVersion}, source ${source}, Setup SHA-256 ${bridge.sha256}.`,
   `Desktop ${r.desktop}, App Server ${r.appServer}, executable SHA-256 ${r.nativeSha256}.`,
   'The installed candidate passed authenticated catalog, history, activity, composer, question and queue reads.',
   'The active diagnostic appeared in priority. Four turns completed exactly once in the confirmed order after an acknowledged replay.',
   continuityCriterion,
   'Desktop confirmed the turns and the final queue was empty. Native archive, temporary access revocation and permanent pairing preservation passed.',
   'The installed owner, Desktop and App Server remained bound to the candidate.',
   '',`Activation receipt SHA-256: ${activation.sha256}`,`Live acceptance receipt SHA-256: ${acceptance.sha256}`].join('\n')};
}

/** When the owner's shared installation is present, a reused proof must cover its current upstream. */
async function observedSharedTuple(root){
 if(process.platform!=='win32'||!process.env.LOCALAPPDATA)return null;
 const descriptorPath=path.join(root,'.local/csharp-production-launch.json');
 let descriptor;
 try{descriptor=JSON.parse((await readFile(descriptorPath,'utf8')).replace(/^\uFEFF/,''));}
 catch(error){if(error.code==='ENOENT')return null;throw error;}
 const install=path.join(process.env.LOCALAPPDATA,'CodexMobile','Windows');
 const settingsPath=path.join(install,'bridge.settings.json');
 ensure(path.resolve(descriptor.settings??'').toLowerCase()===settingsPath.toLowerCase(),'Observe the configured Windows Bridge owner before qualification');
 const settings=JSON.parse((await readFile(settingsPath,'utf8')).replace(/^\uFEFF/,''));
 const desktop=JSON.parse((await readFile(path.join(install,'shared-launcher/status.json'),'utf8')).replace(/^\uFEFF/,'')).status;
 if(settings.preview!==false||settings.nativeObservationMode!=='shared'||desktop?.phase!=='connected')return null;
 ensure(matches(desktop.desktopVersion,desktopVersion)&&matches(desktop.nativeVersion,nativeVersion),'Observe the current shared Desktop and App Server before qualification');
 const executable=await realpath(settings.codexExecutable);
 const env=Object.fromEntries(Object.entries(process.env).filter(([key])=>!/^CODEX_/i.test(key)));
 const daemon=JSON.parse(execFileSync(executable,['app-server','daemon','version'],{encoding:'utf8',windowsHide:true,timeout:12000,maxBuffer:16384,
  env:{...env,CODEX_HOME:settings.codexHome},stdio:['ignore','pipe','ignore']}));
 ensure(daemon.status==='running'&&daemon.appServerVersion===desktop.nativeVersion&&
  (await realpath(daemon.managedCodexPath)).toLowerCase()===executable.toLowerCase(),'Observe the running managed App Server before qualification');
 const digest=createHash('sha256');for await(const chunk of createReadStream(executable))digest.update(chunk);
 return {desktopVersion:desktop.desktopVersion,appServerVersion:desktop.nativeVersion,appServerSha256:digest.digest('hex')};
}

export async function qualifyBridgeCompatibility(root,{source,tag,bridge,activationFile,acceptanceFile,verifiedOn=new Date().toISOString().slice(0,10)},repositoryGit=git){
 ensure(matches(source,commitId)&&isBridgeReleaseTag(tag)&&version(tag.slice(1))&&matches(bridge?.sha256,sha256),'Invalid compatibility candidate');
 const bridgeVersion=tag.slice(1);
 const catalog=readCompatibilityCatalog(repositoryGit(root,['show',source+':'+catalogPath]));
 ensure(!catalog.entries.some(row=>row.bridgeVersion===bridgeVersion),'The new Bridge version already has catalog entries; preserve its published qualification');
 ensure(Boolean(activationFile)===Boolean(acceptanceFile),'Provide both installed activation and live acceptance receipts');
 const current=await observedSharedTuple(root);
 const requireCurrent=qualified=>{
  ensure(!current||qualified.rows.some(row=>Object.entries(current).every(([key,value])=>row[key]===value)),
   'The current shared Desktop or App Server lacks matching qualification; provide its live candidate receipts');
  return qualified;
 };
 if(activationFile)return requireCurrent(liveQualification(await readBridgeQualificationReceipt(root,activationFile),await readBridgeQualificationReceipt(root,acceptanceFile),source,bridge,bridgeVersion));
 ensure(validDate(verifiedOn),'Invalid compatibility verification date');
 const versions=[...new Set(catalog.entries.filter(row=>row.status==='verified'&&compareVersion(row.bridgeVersion,bridgeVersion)<0).map(row=>row.bridgeVersion))]
  .sort((a,b)=>compareVersion(b,a));
 ensure(versions.length,'No previous verified combination; provide installed activation and live acceptance receipts');
 const previousVersion=versions[0];
 let previousSource;
 try{previousSource=repositoryGit(root,['rev-parse','--verify','refs/tags/v'+previousVersion+'^{commit}']).trim();}
 catch{throw Error('Previous verified Bridge release tag is unavailable');}
 ensure(canReuseCompatibility(root,previousSource,source,repositoryGit),'Bridge compatibility inputs changed; provide --bridge-activation and --bridge-acceptance from the normal candidate qualification');
 const prior=catalog.entries.filter(row=>row.bridgeVersion===previousVersion&&row.status==='verified');
 for(const row of prior){
  const evidenceSource=/\/(?:commit|blob)\/([a-f0-9]{40})/.exec(row.evidence)[1];
  try{repositoryGit(root,['merge-base','--is-ancestor',evidenceSource,source]);}
  catch{throw Error('Previous verified compatibility evidence is unavailable in the release history');}
  const reportPath=/\/blob\/[a-f0-9]{40}\/(docs\/reference\/[a-zA-Z0-9_-]+\.md)(?:#.*)?$/.exec(row.evidence)?.[1];
  ensure(reportPath && repositoryGit(root,['show',evidenceSource+':'+reportPath]).split(/\r?\n/).includes(continuityCriterion),
    'Previous evidence predates queue and model continuity checks. Provide new live receipts');
 }
 const rows=prior.map(({evidence:_,...row})=>({...row,bridgeVersion,verifiedOn}));
 return requireCurrent({mode:'reused',rows,reportText:[
  `Bridge ${bridgeVersion}, source ${source}, Setup SHA-256 ${bridge.sha256}.`,
  `Reused the verified shared-mode combinations from Bridge ${previousVersion} (source ${previousSource}).`,
  'The candidate passed its release admission. The shipped Bridge compatibility inputs are unchanged from the qualified release.',
  'The previous live proof covers the unchanged implementation.',
  continuityCriterion,
  '',...prior.map(row=>`- Desktop ${row.desktopVersion}, App Server ${row.appServerVersion} — [previous acceptance](${row.evidence})`)
 ].join('\n')});
}

// Make a detached deterministic commit without altering the release checkout or index.
function withFile(root,tree,segments,content,repositoryGit){
 const entries=repositoryGit(root,['ls-tree','-z',tree]).split('\0').filter(Boolean);
 const name=segments[0],offset=entries.findIndex(entry=>entry.endsWith('\t'+name));
 let entry;
 if(segments.length===1){
  if(offset>=0)ensure(entries[offset].startsWith('100644 blob '),'Catalog path is not a regular file');
  const blob=repositoryGit(root,['hash-object','-w','--stdin','--no-filters'],{input:content}).trim();
  ensure(commitId.test(blob),'Invalid catalog blob');
  entry='100644 blob '+blob+'\t'+name;
 }else{
  ensure(offset>=0&&entries[offset].startsWith('040000 tree '),'Catalog directory is unavailable');
  const child=entries[offset].split(/\s+/)[2];
  const updated=withFile(root,child,segments.slice(1),content,repositoryGit);
  entry='040000 tree '+updated+'\t'+name;
 }
 if(offset<0)entries.push(entry);else entries[offset]=entry;
 const value=repositoryGit(root,['mktree','-z'],{input:entries.join('\0')+'\0'}).trim();
 ensure(commitId.test(value),'Invalid catalog tree');
 return value;
}

function metadataCommit(root,parent,file,content,message,date,repositoryGit){
 const tree=repositoryGit(root,['rev-parse',parent+'^{tree}']).trim();
 const updated=withFile(root,tree,file.split('/'),content,repositoryGit);
 const env={...process.env,GIT_AUTHOR_NAME:'Codex Mobile',GIT_AUTHOR_EMAIL:'codex-mobile@example.invalid',
  GIT_COMMITTER_NAME:'Codex Mobile',GIT_COMMITTER_EMAIL:'codex-mobile@example.invalid',GIT_AUTHOR_DATE:date,GIT_COMMITTER_DATE:date};
 const result=repositoryGit(root,['commit-tree',updated,'-p',parent,'-m',message],{env}).trim();
 ensure(commitId.test(result),'Invalid catalog metadata commit');
 return result;
}

export async function prepareBridgeCompatibilityCompanion(root,options,repositoryGit=git){
 const {tag}=options;
 const source=options.publicationBase??options.source;
 const qualification=await qualifyBridgeCompatibility(root,options,repositoryGit);
 const reportPath='docs/reference/shared-compatibility-bridge-'+tag.slice(1).replaceAll('.','-')+'.md';
 ensure(!repositoryGit(root,['ls-tree',source,'--',reportPath]).trim(),'Compatibility evidence path already exists');
 const reportText=[
  '# Windows shared compatibility for Bridge '+tag.slice(1),'',
  ...qualification.rows.map(row=>`- Desktop ${row.desktopVersion}, App Server ${row.appServerVersion}, executable SHA-256 ${row.appServerSha256}, verified on ${row.verifiedOn}.`),'',
  qualification.reportText,''
 ].join('\n');
 const date=repositoryGit(root,['show','-s','--format=%cI',source]).trim();
 ensure(Number.isFinite(Date.parse(date)),'Invalid release source date');
 const reportSource=metadataCommit(root,source,reportPath,reportText,'Record Bridge '+tag.slice(1)+' shared compatibility evidence',date,repositoryGit);
 const evidence='https://github.com/'+repository+'/blob/'+reportSource+'/'+reportPath;
 const rows=qualification.rows.map(row=>({...row,evidence}));
 const previous=readCompatibilityCatalog(repositoryGit(root,['show',source+':'+catalogPath]));
 const catalogText=JSON.stringify({...previous,entries:[...previous.entries,...rows]},null,2)+'\n';
 readCompatibilityCatalog(catalogText);
 const publicSource=metadataCommit(root,reportSource,catalogPath,catalogText,'Add verified Bridge '+tag.slice(1)+' shared combinations',date,repositoryGit);
 return {publicSource,reportSource,reportPath,reportSha256:hash(reportText),catalogSha256:hash(catalogText),rows};
}

/** Verify the entire companion diff and its content, including the immutable evidence link. */
export function verifyBridgeCompatibilityCompanion(root,plan,repositoryGit=git){
 const companion=plan.bridgeCompatibility;
 const base=plan.publicationBase??plan.source;
 ensure(companion&&commitId.test(companion.publicSource)&&commitId.test(companion.reportSource)&&
  companion.publicSource===plan.publicSource&&companion.reportPath==='docs/reference/shared-compatibility-bridge-'+plan.tag.slice(1).replaceAll('.','-')+'.md'&&
  sha256.test(companion.reportSha256)&&sha256.test(companion.catalogSha256),'Missing or invalid prepared Bridge catalog companion');
 ensure(repositoryGit(root,['rev-list','--parents','-n','1',companion.reportSource]).trim()===companion.reportSource+' '+base&&
  repositoryGit(root,['rev-list','--parents','-n','1',companion.publicSource]).trim()===companion.publicSource+' '+companion.reportSource,'Bridge catalog companion has a different source ancestry');
 ensure(repositoryGit(root,['diff','--name-only','--no-renames',base,companion.reportSource,'--']).trim()===companion.reportPath&&
  repositoryGit(root,['diff','--name-only','--no-renames',companion.reportSource,companion.publicSource,'--']).trim()===catalogPath,'Bridge catalog companion changes unrelated files');
 const report=repositoryGit(root,['show',companion.reportSource+':'+companion.reportPath]);
 const catalog=repositoryGit(root,['show',companion.publicSource+':'+catalogPath]);
 ensure(hash(report)===companion.reportSha256&&hash(catalog)===companion.catalogSha256,'Bridge compatibility companion content changed');
 ensure(report.split(/\r?\n/).includes(continuityCriterion),'Missing queue and model continuity in prepared evidence');
 const before=readCompatibilityCatalog(repositoryGit(root,['show',base+':'+catalogPath]));
 const after=readCompatibilityCatalog(catalog);
 ensure(Array.isArray(companion.rows)&&companion.rows.length>0&&companion.rows.every(row=>row.status==='verified'&&row.bridgeVersion===plan.tag.slice(1)&&
  row.evidence==='https://github.com/'+repository+'/blob/'+companion.reportSource+'/'+companion.reportPath)&&
  stable(after.entries)===stable([...before.entries,...companion.rows]),'Bridge compatibility companion altered existing entries or the pending release tuple');
 return companion;
}

/** The raw public catalog is the exact resource used by installed Bridge. */
export async function verifyPublicBridgeCatalog(root,plan,{fetcher=fetch,wait=delay}={}){
 const companion=plan.bridgeCompatibility;
 for(let attempt=0;attempt<6;attempt++){
  try{
   const response=await fetcher(catalogUrl,{headers:{'Cache-Control':'no-cache'},redirect:'error',signal:AbortSignal.timeout(8000)});
   const length=Number(response.headers.get('content-length'));
   if(response.ok&&length<=96*1024&&response.body){
    const chunks=[];let total=0;
    for await(const chunk of response.body){
     total+=chunk.length;
     ensure(total<=96*1024,'Public compatibility catalog exceeds its size limit');
     chunks.push(Buffer.from(chunk));
    }
    const text=Buffer.concat(chunks).toString('utf8');
    if(hash(text)===companion.catalogSha256){
     const catalog=readCompatibilityCatalog(text);
     ensure(companion.rows.every(row=>catalog.entries.some(value=>stable(value)===stable(row))),'Public compatibility rows differ');
     return;
    }
   }else await response.body?.cancel();
  }catch{ /* Keep the release in draft until its catalog is visible. */ }
  if(attempt<5)await wait(3000);
 }
 throw Error('Public Bridge compatibility catalog is not available; publication cannot complete');
}
