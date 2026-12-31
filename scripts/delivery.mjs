import {beginDeliveryRequest,bindDeliveryCandidate,readDeliveryRequest,requireActiveDeliveryRequest,recordDeliveryEvent,recordPublishedDelivery,recordServerDelivery,deliveryTiming} from './delivery-timeline.mjs';
import {readFile,writeFile,mkdir,lstat,mkdtemp,rm} from 'node:fs/promises';
import {spawnSync} from 'node:child_process';
import path from 'node:path';
import {hash,stable,git} from './impact-util.mjs';
import {admitImpactValidation} from './impact-validation.mjs';
import {retainValidation,retainedBytes} from './impact-retained.mjs';
import {writeImmutable} from './impact-immutable.mjs';
import {safeImpactDirectory,impactDirectory,readJson,validateProof} from './impact-proof.mjs';
import {featureSourceDigest} from './feature-inventory.mjs';
import {distributionPaths,inspectDistributionApk} from './distribution.mjs';
import {ensureCompatibilitySecurityReceipt,requireCurrentSecurityReceipt} from './security.mjs';
import {assertReleasePath} from './release-paths.mjs';
import {defaultBridgeReleaseTag,freezeBridgeSetup,isBridgeReleaseTag,publishBridgeUpdateIndex,verifyFrozenBridgeSetup} from './delivery-bridge.mjs';
import {defaultMacReleaseTag,freezeMacServer,verifyFrozenMacServer} from './delivery-macos.mjs';
import {readDeliveryConfig} from './delivery-config.mjs';
import {checkReleaseNotes,freezeReleaseNotes,readFrozenReleaseNotes} from './delivery-notes.mjs';
import {compareVersion,requiresBridgeCatalog,qualifyBridgeCompatibility,prepareBridgeCompatibilityCompanion,verifyBridgeCompatibilityCompanion,verifyPublicBridgeCatalog} from './delivery-bridge-compatibility.mjs';
import {admittedBuild,preflightRelease,qualificationFiles,readCandidate,retainedTags,saveCandidate,verifyReleaseAncestry,
 requireRetainTargets} from './delivery-candidate.mjs';
const ensure=(ok,message)=>{if(!ok)throw Error(message);};
function requirePublicApk(config,distribution) {
 if(!config.private&&distribution)ensure(distribution.ownerPushConfigured===false,
  'Public APK release requires proof of a neutral bundled Push configuration');
}
function distributionForPublication(distribution,targets) {
 return targets&&!targets.includes('apk')?null:distribution;
}
function requireArtifactTargets(targets,distribution,bridge,macos) {
 if(!targets)return;
 ensure(targets.includes('macos')===Boolean(macos),'The macOS build must match the requested targets. Provide --macos-build for the macos target');
 ensure(targets.includes('bridge')===Boolean(bridge),'The Windows installer must match the requested targets. Provide --bridge-setup for the bridge target');
 ensure(targets.includes('apk')===Boolean(distribution),'The APK must match the requested targets');
}
async function freezeApk(root,directory,{versionName,sha256}) {
 const name='codex-mobile-'+versionName+'.apk';
 const destination=path.join(directory,'delivery',sha256);
 const protect=file=>assertReleasePath(file,[path.join(root,'.local/bff')]);
 await protect(destination);
 await mkdir(destination,{recursive:true});
 const apk=await readFile(path.join(root,distributionPaths.apk));
 ensure(hash(apk)===sha256,'APK changed during delivery preparation');
 const file=path.join(destination,name);
 for(const [target,bytes] of [[file,apk],[file+'.sha256',Buffer.from(sha256+'  '+name+'\n')]]){
  await writeImmutable(root,target,bytes,'Existing frozen APK or checksum differs');
 }
 return {file:path.relative(root,file).replaceAll('\\','/'),name,sha256};
}
function artifactPrerelease(tag,distribution) {
 ensure(isBridgeReleaseTag(tag),'Invalid or missing release tag');
 ensure(!distribution||tag.slice(1).split('-preview.')[0]===distribution.versionName,'Release tag differs from APK versionName');
 return tag.includes('-preview.');
}
export function assertDeliveryOrigin(origin,repository) {
 if(origin==='git@github.com:'+repository+'.git'||origin==='git@github.com:'+repository)return;
 let url;try{url=new URL(origin);}catch{throw Error('Unexpected source remote');}
 ensure(url.hostname==='github.com'&&['https:','ssh:'].includes(url.protocol)&&!url.password&&!url.search&&!url.hash&&['/'+repository,'/'+repository+'.git'].includes(url.pathname)
  &&(url.protocol==='https:'?!url.username&&!url.port:url.username==='git'&&['','22'].includes(url.port)),'Unexpected source remote');
}
async function acceptedSecurityReport(root,admission) {
 const security=admission.security;
 ensure(security,'Missing accepted security evidence');
 ensure(/^\.local\/impact-validation\/objects\/[a-f0-9]{64}$/.test(security.file)&&security.file.endsWith(security.sha256),'Invalid security evidence reference');
 const file=path.join(root,security.file);
 await assertReleasePath(file,[path.join(root,'.local/bff')]);
 const bytes=await readFile(file);
 ensure(hash(bytes)===security.sha256,'Accepted security report changed');
 return JSON.parse(bytes);
}
/** Read-only checks: never call a builder, test runner or network publisher here. */
export async function validateDeliveryCandidate(root,admission,{inspect=inspectDistributionApk,security=requireCurrentSecurityReceipt,securityReport}={}) {
 ensure(!await lstat(path.join(root,'.local/validation-runner.lock')).catch(e=>{if(e.code!=='ENOENT')throw e;return null;}),'Validation is running');
 ensure(admission?.schema===1&&admission.kind==='impact-admission'&&admission.passed,'Missing impact admission');
 const observed=await readFile(path.join(root,impactDirectory,'execution.json'));
 if(admission.retainedValidation)ensure(hash(observed)===admission.observedExecutionSha256&&JSON.parse(observed).passed===true,
  'Validation changed after collecting retained evidence');
 const executionBytes=admission.retainedValidation?await retainedBytes(root,admission.retainedValidation):observed;
 const latest=JSON.parse(executionBytes);
 ensure(latest.passed===true&&latest.planId===admission.planId&&hash(executionBytes)===admission.executionSha256,'Latest validation is incomplete, changed or failed');
 ensure(stable(latest.proofs)===stable(admission.proofs),'Delivery admission omits or changes required proofs');
 ensure(admission.executionSchema===2&&latest.schema===2&&!latest.options?.functionalOnly,'Delivery requires complete current-schema execution');
 ensure(admission.sourceSha256===await featureSourceDigest(root),'Delivery source differs from accepted source');
 const policy=await readJson(path.join(root,'contracts/test-impact.json'));ensure(hash(stable(policy))===admission.policySha256,'Delivery impact policy changed');
 for(const item of admission.proofs){const proof=await validateProof(root,item.reference,{stage:item.stage,key:item.key});ensure(proof.executionSchema===2&&proof.phase==='raw-exit'&&proof.processExitCode===0&&item.collection?.passed===true,'Incomplete raw execution/collection');}
 const acceptedSecurity=await acceptedSecurityReport(root,admission);
 if(admission.distribution){
  const config=await readDeliveryConfig(root);
  const actual=await inspect(path.join(root,distributionPaths.apk));
  for(const key of ['sha256','packageName','versionName','versionCode','signerSha256'])ensure(actual[key]===admission.distribution[key],'Accepted APK identity changed: '+key);
  ensure(actual.packageName===config.packageName&&actual.signerSha256===config.signerSha256,'Wrong product signing identity');
  await security(securityReport??acceptedSecurity);return actual;
 }await security(securityReport??acceptedSecurity);return null;
}
/** Save only admitted local bytes. Release timing and authorization start separately. */
export async function retainDelivery(root,{targets,tag,bridgeSetup,macosBuild,bridgeActivation,bridgeAcceptance},
 {validate=validateDeliveryCandidate,repositoryGit=git,qualify=qualifyBridgeCompatibility}={}) {
 requireRetainTargets(targets);
 ensure(isBridgeReleaseTag(tag),'Provide the retained --tag');
 const directory=await safeImpactDirectory(root);
 const admission=await readJson(path.join(directory,'admission.json'));
 const source=repositoryGit(root,['rev-parse','HEAD']).trim();
 ensure(admission.producer===source&&!repositoryGit(root,['status','--porcelain']).trim(),'Retain the clean validated commit before editing release documentation');
 const distribution=distributionForPublication(await validate(root,admission),targets);
 const config=await readDeliveryConfig(root,{requireRepository:true});
 requirePublicApk(config,distribution);
 requireArtifactTargets(targets,distribution,bridgeSetup,macosBuild);
 artifactPrerelease(tag,distribution);
 const release={tag,source,sourceSha256:admission.sourceSha256,repository:config.repository,private:config.private};
 const bridge=bridgeSetup?await freezeBridgeSetup(root,directory,bridgeSetup,release):null;
 const macos=macosBuild?await freezeMacServer(root,directory,macosBuild,release):null;
 const qualification=await qualificationFiles(root,bridgeActivation,bridgeAcceptance);
 const catalog=requiresBridgeCatalog(config,bridge);
 ensure(!qualification||catalog,'Bridge qualification requires a public Setup');
 if(catalog){
  await qualify(root,{...release,bridge,activationFile:bridgeActivation,acceptanceFile:bridgeAcceptance},repositoryGit);
 }
 if(distribution)await freezeApk(root,directory,distribution);
 ensure(repositoryGit(root,['rev-parse','HEAD']).trim()===source&&!repositoryGit(root,['status','--porcelain']).trim(),
  'Source changed while retaining the candidate');
 const validation=await retainValidation(root,admission);
 return saveCandidate(root,{schema:1,...release,targets:[...targets].sort(),build:admittedBuild(admission),validation,bridge,macos,qualification});
}

export async function prepareDelivery(root,{tag,bridgeSetup,macosBuild,notesFile,bridgeActivation,bridgeAcceptance}={},
 {admit=admitImpactValidation,validate=validateDeliveryCandidate,repositoryGit=git,prepareCompatibility=prepareBridgeCompatibilityCompanion}={}) {
 const active=await readDeliveryRequest(root);
 const pending=active?.readyAt?null:active;
 if(pending&&bridgeSetup&&!pending.targets.includes('bridge'))throw Error('The Windows installer must match the requested targets');
 if(pending&&macosBuild&&!pending.targets.includes('macos'))throw Error('The macOS build must match the requested targets');
 const artifacts=pending?.targets.filter(target=>['apk','bridge','macos'].includes(target));
 if(notesFile||tag||bridgeSetup||macosBuild||artifacts?.length){
  await checkReleaseNotes(root,notesFile);
 }
 if(!tag&&!bridgeSetup&&!macosBuild&&artifacts?.length){
  const head=repositoryGit(root,['rev-parse','HEAD']).trim();
  const matches=[];
  for(const name of await retainedTags(root)){
   if(name.includes('-'))continue;
   const candidate=await readCandidate(root,name);
   if(candidate?.source===head&&artifacts.every(target=>candidate.targets.includes(target)))matches.push(name);
  }
  ensure(matches.length<=1,'Multiple retained builds match. Select the intended --tag');
  tag=matches[0];
 }
 const selected=pending&&tag?await readCandidate(root,tag):null;
 if(selected){
  ensure(artifacts.every(target=>selected.targets.includes(target)),'Retained build does not cover the requested targets');
  verifyReleaseAncestry(root,selected.source,repositoryGit(root,['rev-parse','HEAD']).trim(),repositoryGit);
 }
 const admission=await admit(root,{retainedBuild:selected?.build,retainedValidation:selected?.validation});
 const admittedDistribution=await validate(root,admission);
 const config=await readDeliveryConfig(root,{requireRepository:true});
 // A standalone macOS build receipt does not request publication of an APK used by validation.
 const targets=pending?.targets??(macosBuild?['macos',...(bridgeSetup?['bridge']:[])]:undefined);
 const distribution=distributionForPublication(admittedDistribution,targets);
 requirePublicApk(config,distribution);
 if(distribution)tag??='v'+distribution.versionName;
 else if(bridgeSetup)tag??=await defaultBridgeReleaseTag(root,bridgeSetup);
 else if(macosBuild)tag??=await defaultMacReleaseTag(root,macosBuild);
 const retained=selected??(pending&&tag?await readCandidate(root,tag):null);
 const reuseBridge=retained?.bridge&&targets.includes('bridge');
 const reuseMac=retained?.macos&&targets.includes('macos');
 requireArtifactTargets(targets,distribution,bridgeSetup||reuseBridge,macosBuild||reuseMac);
 const hasArtifacts=distribution||bridgeSetup||macosBuild||reuseBridge||reuseMac;
 if(hasArtifacts)artifactPrerelease(tag,distribution);
 else ensure(!tag&&!notesFile,'Source-only delivery does not create a release tag or release notes');
 const directory=await safeImpactDirectory(root),admissionBytes=stable(admission),admissionSha256=hash(admissionBytes);
 const notes=hasArtifacts?await freezeReleaseNotes(root,notesFile,admission.proofs.map(item=>item.stage)):null;
 const head=repositoryGit(root,['rev-parse','HEAD']).trim(),sourceSha256=admission.sourceSha256;
 const source=retained?.source??head;
 const publication=source===head?{}:{publicationBase:head};
 const release={source,sourceSha256,tag,repository:config.repository,private:config.private,...publication};
 if(retained){
  ensure(admission.producer===head&&!repositoryGit(root,['status','--porcelain']).trim(),'Retained delivery requires the clean admitted checkout');
  verifyReleaseAncestry(root,source,head,repositoryGit);
  ensure(retained.sourceSha256===sourceSha256&&retained.repository===config.repository&&retained.private===config.private,
   'Retained release inputs or channel changed');
  ensure(artifacts.every(target=>retained.targets.includes(target))&&stable(admittedBuild(admission))===stable(retained.build),
   'Retained build or APK pair differs from the admission');
  if(bridgeSetup)ensure(stable(await freezeBridgeSetup(root,directory,bridgeSetup,release))===stable(retained.bridge),
   'Setup differs from the retained release');
  if(macosBuild)ensure(stable(await freezeMacServer(root,directory,macosBuild,release))===stable(retained.macos),
   'macOS package differs from the retained release');
  if(reuseBridge&&retained.qualification){
   bridgeActivation??=retained.qualification.activation.file;
   bridgeAcceptance??=retained.qualification.acceptance.file;
   const current=await qualificationFiles(root,bridgeActivation,bridgeAcceptance);
   ensure(current.activation.sha256===retained.qualification.activation.sha256&&
    current.acceptance.sha256===retained.qualification.acceptance.sha256,'Retained Bridge qualification evidence changed');
  }
 }
 const bridge=reuseBridge?retained.bridge:bridgeSetup?await freezeBridgeSetup(root,directory,bridgeSetup,release):null;
 const macos=reuseMac?retained.macos:macosBuild?await freezeMacServer(root,directory,macosBuild,release):null;
 if(reuseBridge)await verifyFrozenBridgeSetup(root,directory,bridge,release);
 if(reuseMac)await verifyFrozenMacServer(root,directory,macos,release);
 ensure((!bridgeActivation&&!bridgeAcceptance)||requiresBridgeCatalog(config,bridge),'Bridge catalog evidence belongs to a public Windows Bridge release');
 await requireActiveDeliveryRequest(root,active);
 const bridgeCompatibility=requiresBridgeCatalog(config,bridge)?await prepareCompatibility(root,{
  ...release,bridge,activationFile:bridgeActivation,acceptanceFile:bridgeAcceptance,
  verifiedOn:admission.checkedAt?.slice(0,10)
 },repositoryGit):null;
 const immutable=path.join(directory,'admissions');await mkdir(immutable,{recursive:true});const admissionFile=impactDirectory+'/admissions/'+admissionSha256+'.json';
 await writeImmutable(root,path.join(root,admissionFile),admissionBytes,'Frozen admission changed');
 const asset=distribution?await freezeApk(root,directory,distribution):null;
 const request=await bindDeliveryCandidate(root,{source,sourceSha256,...publication,tag:tag??null,apkSha256:distribution?.sha256??null,
  ...(bridgeCompatibility?{publicSource:bridgeCompatibility.publicSource,compatibilitySha256:hash(stable(bridgeCompatibility))}:{}),
  ...(bridge?{bridgeSha256:bridge.sha256}:{}),...(macos?{macosSha256:macos.sha256}:{}),...(notes?{notesSha256:notes.sha256}:{})},
  {requestId:pending?.id,expectedActive:active,targets:targets??(bridge?[...(distribution?['apk']:[]),'bridge']:undefined)});
 const plan={requestId:request.id,schema:1,kind:'delivery-plan',...release,tag:tag??null,admission:{file:admissionFile,sha256:admissionSha256},
  ...(bridgeCompatibility?{publicSource:bridgeCompatibility.publicSource,bridgeCompatibility}:{}),
  distribution,asset,...(bridge?{bridge}:{}),...(macos?{macos}:{}),...(notes?{notes}:{})};
 await requireActiveDeliveryRequest(root,request);
 await writeFile(path.join(directory,'delivery-plan.json'),stable(plan));return plan;
}
function github(root,args) {
 ensure(['repo','release'].includes(args[0]),'Unsupported GitHub operation');
 const result=spawnSync('gh',args,{cwd:root,encoding:'utf8',windowsHide:true,maxBuffer:8*1024*1024,timeout:240000,env:{...process.env,GH_PROMPT_DISABLED:'1'}});
 ensure(result.error?.code!=='ENOENT','GitHub CLI is required for delivery');
 ensure(result.status===0&&!result.error,`GitHub CLI ${args[0]} ${args[1]} failed. Check gh auth status --hostname github.com.`);
 return result.stdout;
}
function releaseAssetIdentity(release){
 return stable([...release.assets].sort((a,b)=>a.name.localeCompare(b.name)).map(asset=>({
  name:asset.name,id:asset.id??asset.databaseId??asset.apiUrl??null,state:asset.state,size:asset.size??null,
  digest:asset.digest??null,
 })));
}
async function verifyRemoteAssetBytes(root,directory,plan,remote,assets){
 if(!assets.length)return;
 const protect=file=>assertReleasePath(file,[path.join(root,'.local/bff')]);
 const parent=path.join(directory,'readback');
 await protect(parent);await mkdir(parent,{recursive:true});
 // A fresh directory prevents a previous download from satisfying this readback.
 const readback=await mkdtemp(path.join(parent,'verify-'));
 try{
  for(const asset of assets)await protect(path.join(readback,asset.name));
  remote(root,['release','download',plan.tag,'--repo',plan.repository,'--dir',readback,...assets.flatMap(asset=>['--pattern',asset.name])]);
  for(const asset of assets){
   const file=path.join(readback,asset.name);await protect(file);
   const info=await lstat(file).catch(error=>{if(error.code!=='ENOENT')throw error;return null;});
   ensure(info?.isFile()&&info.size===asset.sizeBytes&&hash(await readFile(file))===asset.sha256,'Downloaded release differs from accepted bytes: '+asset.name);
  }
 }finally{
  await protect(readback);
  ensure(path.dirname(path.resolve(readback))===path.resolve(parent),'Release readback escaped its generated directory');
  await rm(readback,{recursive:true});
 }
}
export async function publishDelivery(root,plan,{ownerAuthorized=false,remote=github,validate=validateDeliveryCandidate,repositoryGit=git,
 verifyCompatibility=verifyBridgeCompatibilityCompanion,refreshCompatibilitySecurity=ensureCompatibilitySecurityReceipt,
 readbackCompatibility=verifyPublicBridgeCatalog,updateBridgeIndex=publishBridgeUpdateIndex}={}) {
 ensure(ownerAuthorized===true,'Owner publication authorization is required');
 const uploadStarted=Date.now();
 const request=await readDeliveryRequest(root);
 ensure(request&&request.id===plan.requestId&&request.candidate,'Delivery plan differs from the active request; run deliver prepare for the active request');
 const checkRequest=()=>requireActiveDeliveryRequest(root,request);
 await recordDeliveryEvent(root,{type:'publish-started'},plan.requestId);
 const directory=await safeImpactDirectory(root),raw=await readFile(path.join(root,plan.admission.file));
 ensure(hash(raw)===plan.admission.sha256,'Delivery admission changed');const admission=JSON.parse(raw);
 const config=await readDeliveryConfig(root,{requireRepository:true});ensure(plan.private===config.private&&plan.repository===config.repository,'Delivery channel changed');
 ensure(request.candidate.source===plan.source&&request.candidate.sourceSha256===admission.sourceSha256,
  'Delivery source differs from the frozen request');
 const catalogRequired=requiresBridgeCatalog(config,plan.bridge);
 ensure(catalogRequired===Boolean(plan.bridgeCompatibility)&&catalogRequired===Boolean(plan.publicSource),'Public Bridge release requires a prepared compatibility catalog');
 const publicationBase=plan.publicationBase??plan.source;
 const publicSource=plan.publicSource??publicationBase;
 const head=repositoryGit(root,['rev-parse','HEAD']).trim();
 ensure(!repositoryGit(root,['status','--porcelain']).trim()&&(head===publicationBase||head===publicSource),'Commit and freeze the accepted source before publication');
 ensure(request?.candidate?.publicationBase===plan.publicationBase,'Publication base differs from the frozen request');
 if(plan.publicationBase){
  ensure(admission.producer===publicationBase&&request.candidate.source===plan.source,'Retained build or documentation commit changed');
  verifyReleaseAncestry(root,plan.source,publicationBase,repositoryGit);
 }
 if(catalogRequired){
  ensure(request?.candidate?.publicSource===publicSource&&
   request.candidate.compatibilitySha256===hash(stable(plan.bridgeCompatibility)),'Bridge compatibility companion differs from the frozen request');
  await verifyCompatibility(root,plan,repositoryGit);
 }
 let securityReport;
 const refreshCatalog=async()=>refreshCompatibilitySecurity(admission.security?await acceptedSecurityReport(root,admission):null,plan);
 // A retry can begin with the generated catalog commits already applied.
 if(catalogRequired&&head===publicSource){
  securityReport=await refreshCatalog();
  ensure(securityReport?.passed===true,'Compatibility catalog security check failed');
 }
 const admittedDistribution=await validate(root,admission,securityReport?{securityReport}:undefined);
 const distribution=distributionForPublication(admittedDistribution,request?.targets);
 requirePublicApk(config,distribution);
 ensure(distribution?plan.distribution?.sha256===distribution.sha256:!plan.distribution&&!plan.asset,
  'Delivery plan APK differs from the requested publication');
 if(distribution)ensure(request?.candidate?.source===plan.source&&request.candidate.apkSha256===distribution.sha256&&
  request.candidate.sourceSha256===admission.sourceSha256,'APK publication differs from its frozen request');
 requireArtifactTargets(request?.targets,distribution,plan.bridge,plan.macos);
 const hasArtifacts=distribution||plan.bridge||plan.macos;
 const prerelease=hasArtifacts?artifactPrerelease(plan.tag,distribution):false;
 ensure(!Object.hasOwn(request.candidate,'tag')||request.candidate.tag===plan.tag,'Release tag differs from the frozen request');
 ensure(hasArtifacts||(!plan.tag&&!plan.notes),'Source-only delivery does not create a release tag or release notes');
 if(plan.bridge||request?.targets.includes('bridge')){
  const candidate=request?.candidate;
  ensure(plan.bridge&&candidate?.source===plan.source&&candidate.sourceSha256===admission.sourceSha256
   &&candidate.bridgeSha256===plan.bridge.sha256&&candidate.apkSha256===(distribution?.sha256??null),
   'Bridge publication differs from its frozen request');
 }
 if(plan.macos||request?.candidate?.macosSha256){
  const candidate=request?.candidate;
  ensure(plan.macos&&candidate?.source===plan.source&&candidate.sourceSha256===admission.sourceSha256
   &&plan.sourceSha256===admission.sourceSha256&&candidate.macosSha256===plan.macos.sha256
   &&candidate.apkSha256===(distribution?.sha256??null),'macOS publication differs from its frozen request');
 }
 const macAssets=plan.macos?await verifyFrozenMacServer(root,directory,plan.macos,plan):[];
 const notes=hasArtifacts?await readFrozenReleaseNotes(root,plan.notes,admission.proofs.map(item=>item.stage)):null;
 ensure(notes||!plan.notes,'Source-only delivery does not create release notes');
 if(notes)ensure(request?.candidate?.notesSha256===plan.notes.sha256,'Release notes differ from the frozen delivery request; run deliver prepare');
 await checkRequest();
 const repository=JSON.parse(remote(root,['repo','view',plan.repository,'--json','nameWithOwner,visibility,url']));
 ensure(repository.nameWithOwner?.toLowerCase()===plan.repository.toLowerCase()&&
  repository.visibility===(plan.private?'PRIVATE':'PUBLIC'),'GitHub repository identity or visibility differs from the delivery plan');
 const origin=repositoryGit(root,['remote','get-url','origin']).trim();assertDeliveryOrigin(origin,plan.repository);
 const remoteSource=repositoryGit(root,['ls-remote','--exit-code','origin','refs/heads/main']).split(/\s+/)[0];repositoryGit(root,['merge-base','--is-ancestor',remoteSource,publicSource]);
 const previous=await readJson(path.join(root,impactDirectory,'published-baseline.json')).catch(e=>{if(e.code!=='ENOENT')throw e;return readJson(path.join(root,'contracts/validation-baseline.json'));});
 if(distribution){
  if(distribution.sha256===previous.apkSha256)ensure(distribution.versionCode===previous.versionCode,'Published APK versionCode differs from the same bytes');
  else ensure(distribution.versionCode>previous.versionCode,'New APK bytes require a greater versionCode before publication');
 }
 let release=null;
 const assets=[];
 if(distribution){
  const name='codex-mobile-'+distribution.versionName+'.apk';
  ensure(plan.asset?.name===name&&plan.asset.file===impactDirectory+'/delivery/'+distribution.sha256+'/'+name,'Invalid frozen APK asset record');
  await assertReleasePath(path.join(root,plan.asset.file),[path.join(root,'.local/bff')]);
  await assertReleasePath(path.join(root,plan.asset.file)+'.sha256',[path.join(root,'.local/bff')]);
  const apk=await readFile(path.join(root,plan.asset.file));
  const checksum=await readFile(path.join(root,plan.asset.file)+'.sha256');
  ensure(distribution.sha256===plan.asset.sha256&&hash(apk)===plan.asset.sha256,'Frozen delivery APK changed');
  ensure(checksum.toString('utf8')===distribution.sha256+'  '+plan.asset.name+'\n','Frozen checksum sidecar changed');
  assets.push({...plan.asset,sizeBytes:apk.length,requireDigest:true},
   {file:plan.asset.file+'.sha256',name:plan.asset.name+'.sha256',sha256:hash(checksum),sizeBytes:checksum.length});
 }
 if(plan.bridge)assets.push(...(await verifyFrozenBridgeSetup(root,directory,plan.bridge,plan)).map(asset=>({...asset,requireDigest:true})));
 assets.push(...macAssets.map(asset=>({...asset,requireDigest:true})));
 if(catalogRequired&&head===publicationBase){
  await checkRequest();
  repositoryGit(root,['merge','--ff-only',publicSource]);
  ensure(repositoryGit(root,['rev-parse','HEAD']).trim()===publicSource&&!repositoryGit(root,['status','--porcelain']).trim(),'Compatibility companion checkout changed');
  securityReport=await refreshCatalog();
  ensure(securityReport?.passed===true,'Compatibility catalog security check failed');
  // The generated commits contain catalog/evidence only. Revalidate the
  // admitted artifact proofs and verify the security report for their new tip.
  await validate(root,admission,{securityReport});
 }
 let compatibilitySecurity;
 if(catalogRequired){
  const bytes=stable(securityReport),digest=hash(bytes),relative=impactDirectory+'/objects/'+digest;
  const file=path.join(root,relative);
  await assertReleasePath(file,[path.join(root,'.local/bff')]);
  await mkdir(path.dirname(file),{recursive:true});
  await writeImmutable(root,file,bytes,'Frozen compatibility security report changed');
  compatibilitySecurity={file:relative,sha256:digest};
 }
 if(assets.length){
  const product=plan.macos?(plan.bridge?'Codex Mobile Server':'Codex Mobile Server for macOS'):'Codex Mobile Bridge';
  const title=distribution?'Codex Mobile '+distribution.versionName:product+' '+plan.tag.slice(1);
  const expectedTitle=title+(prerelease?' preview':'');
  const byName=new Map(assets.map(asset=>[asset.name,asset]));
  ensure(byName.size===assets.length,'Duplicate frozen release asset names');
  let releaseId=request.events?.findLast(event=>event.type==='remote-release-observed'&&event.tag===plan.tag&&event.source===plan.source)?.releaseId;
  let observed=Boolean(releaseId);
  const rememberRelease=async()=>{
   if(observed)return;
   await checkRequest();
   await recordDeliveryEvent(root,{type:'remote-release-observed',tag:plan.tag,source:plan.source,releaseId},request.id);
   observed=true;
  };
  const check=({allowPartial=false}={})=>{
   const value=JSON.parse(remote(root,['release','view',plan.tag,'--repo',plan.repository,'--json','id,tagName,isDraft,isPrerelease,name,assets,url,body']));
   ensure(value.tagName===plan.tag&&value.isPrerelease===prerelease&&typeof value.isDraft==='boolean','Remote release channel differs from the release tag');
   ensure(typeof value.id==='string'&&value.id&&(!releaseId||value.id===releaseId),'Remote release identity changed');
   releaseId=value.id;
   ensure(prerelease&&!value.isDraft||value.name===expectedTitle,'Remote release title differs from the release version');
   const names=new Set();
   ensure(Array.isArray(value.assets)&&value.assets.every(listed=>{
    const expected=byName.get(listed.name);
    if(!expected||names.has(listed.name))return false;
    names.add(listed.name);
    return listed.state==='uploaded'&&(listed.size==null||listed.size===expected.sizeBytes)&&
     (listed.digest==='sha256:'+expected.sha256||!expected.requireDigest&&!listed.digest);
   })&&((allowPartial&&value.isDraft)||names.size===assets.length),'Remote release assets differ');
   return value;
  };
  const assertSameDraft=(before,after)=>ensure(after.isDraft&&before.body===after.body&&
   releaseAssetIdentity(before)===releaseAssetIdentity(after),'Remote draft changed during recovery');
  const tagRef='refs/tags/'+plan.tag;
  const remoteTag=()=>{
   const existing=repositoryGit(root,['ls-remote','origin',tagRef,tagRef+'^{}']);
   if(!existing.trim())return false;
   const refs=existing.trim().split(/\r?\n/).map(line=>line.split('\t'));
   ensure(refs.every(([sha,ref])=>/^[a-f0-9]{40}$/.test(sha)&&[tagRef,tagRef+'^{}'].includes(ref))&&
    new Set(refs.map(([,ref])=>ref)).size===refs.length&&
    (refs.find(([,ref])=>ref===tagRef+'^{}')??refs.find(([,ref])=>ref===tagRef))?.[0]===plan.source,
    'Release tag belongs to another source');
   return true;
  };
  const list=JSON.parse(remote(root,['release','list','--repo',plan.repository,'--limit','100','--json','tagName,isDraft']));
  const listed=list.filter(x=>x.tagName===plan.tag);
  ensure(listed.length<=1,'Remote release identity changed');
  ensure(!observed||listed.length===1,'Previously observed remote release is missing');
  if(listed.length){
   release=check({allowPartial:true});
   ensure(release.isDraft===listed[0].isDraft,'Remote release identity changed');
   ensure(release.isDraft||release.body===notes.text,'Published release description differs from prepared notes; preserve the published description');
  }
  const existing=remoteTag();
  ensure(!release||existing,'Existing remote release has no verified source tag');
  if(release)await rememberRelease();
  let missing=[];
  if(release?.isDraft){
   const present=new Set(release.assets.map(asset=>asset.name));
   missing=assets.filter(asset=>!present.has(asset.name));
   if(missing.length){
    // Prove all pre-existing bytes, including small checksum and manifest files, before adding anything.
    await verifyRemoteAssetBytes(root,directory,plan,remote,assets.filter(asset=>present.has(asset.name)));
    assertSameDraft(release,check({allowPartial:true}));
   }
  }
  const push=['push','--atomic','origin',publicSource+':refs/heads/main'];
  if(!existing){
   const local=repositoryGit(root,['tag','--list',plan.tag]).trim();
   if(local)ensure(repositoryGit(root,['rev-parse',tagRef+'^{commit}']).trim()===plan.source,'Local release tag belongs to another source');
   else {await checkRequest();repositoryGit(root,['tag','-a',plan.tag,plan.source,'-m',title]);}
   push.push(tagRef);
  }
  await checkRequest();
  repositoryGit(root,push);
  if(!release){
   await checkRequest();
   try{
    remote(root,['release','create',plan.tag,'--repo',plan.repository,'--verify-tag','--draft',...(prerelease?['--prerelease']:[]),'--title',expectedTitle,'--notes-file',notes.file,...assets.map(asset=>path.join(root,asset.file))]);
   }catch(error){
    // The remote draft can survive an interrupted create/upload. Retain its identity if it can be verified now.
    try {if(remoteTag()&&check({allowPartial:true}).isDraft)await rememberRelease();}catch { /* The next retry must re-observe the remote state. */ }
    throw error;
   }
   release=check({allowPartial:true});
   ensure(release.isDraft,'New release is not a draft');
   await rememberRelease();
   ensure(release.assets.length===assets.length,'Remote release assets differ');
  }else if(missing.length){
   ensure(remoteTag(),'Existing remote release has no verified source tag');
   assertSameDraft(release,check({allowPartial:true}));
   await checkRequest();
   // Omit --clobber: a concurrent upload or mismatched asset must fail, never replace bytes.
   remote(root,['release','upload',plan.tag,'--repo',plan.repository,...missing.map(asset=>path.join(root,asset.file))]);
   const completed=check();
   ensure(completed.isDraft&&completed.body===release.body,'Remote draft changed during recovery');
   const originalNames=new Set(release.assets.map(asset=>asset.name));
   ensure(releaseAssetIdentity(release)===releaseAssetIdentity({...completed,assets:completed.assets.filter(asset=>originalNames.has(asset.name))}),'Remote draft changed during recovery');
   release=completed;
  }
  if(release.isDraft&&release.body!==notes.text){
   assertSameDraft(release,check());
   await checkRequest();
   remote(root,['release','edit',plan.tag,'--repo',plan.repository,'--notes-file',notes.file]);
   const revised=check();
   ensure(revised.isDraft&&releaseAssetIdentity(release)===releaseAssetIdentity(revised),'Remote draft changed during recovery');
   release=revised;
  }
  ensure(release.body===notes.text,'Remote release description differs from prepared notes');
  await verifyRemoteAssetBytes(root,directory,plan,remote,assets);
  const readback=check();ensure(readback.body===notes.text,'Remote release description changed during readback');
  ensure(readback.isDraft===release.isDraft&&releaseAssetIdentity(readback)===releaseAssetIdentity(release),'Remote release assets changed during readback');
  release=readback;
  if(catalogRequired){
   ensure(repositoryGit(root,['ls-remote','--exit-code','origin','refs/heads/main']).split(/\s+/)[0]===publicSource,'Published catalog source differs');
   await readbackCompatibility(root,plan);
  }
  const publishingDraft=release.isDraft;
  if(publishingDraft){
   if(catalogRequired)assertSameDraft(release,check());
   ensure(remoteTag(),'Existing remote release has no verified source tag');
   await checkRequest();
   remote(root,['release','edit',plan.tag,'--repo',plan.repository,'--draft=false',...(prerelease?[]:['--latest'])]);
  }
  const published=check();ensure(!published.isDraft,'Release was not published');
  ensure(releaseAssetIdentity(published)===releaseAssetIdentity(release),'Remote release assets changed during publication');
  release=published;
  ensure(release.body===notes.text,'Published release description differs from prepared notes');
  if(!prerelease){
   const latest=JSON.parse(remote(root,['release','view','--repo',plan.repository,'--json','tagName,isDraft,isPrerelease']));
   ensure(latest.tagName===plan.tag&&latest.isDraft===false&&latest.isPrerelease===false,'Stable release is not the latest published release');
  }
 }else {await checkRequest();repositoryGit(root,['push','origin',plan.source+':refs/heads/main']);}
 ensure(repositoryGit(root,['ls-remote','--exit-code','origin','refs/heads/main']).split(/\s+/)[0]===publicSource,'Published source readback differs');
 const bridgeUpdateIndex=release&&plan.bridge&&plan.private===false
  ?await updateBridgeIndex(root,plan,{repositoryGit,compareVersion,checkRequest}):null;
 const publicAssets=items=>items.map(({name,sha256,sizeBytes})=>({name,sha256,sizeBytes}));
 const result={requestId:plan.requestId??null,deliveryCommandMs:Date.now()-uploadStarted,schema:1,kind:'delivery-readback',passed:true,state:'published',
  source:plan.source,tag:plan.tag,...(release?{isPrerelease:release.isPrerelease}:{}),
  ...(plan.publicationBase?{publicSource}:{}),
  ...(catalogRequired?{publicSource,bridgeCompatibilitySha256:plan.bridgeCompatibility.catalogSha256,
   compatibilitySecurity}:{}),
  ...(bridgeUpdateIndex?{bridgeUpdateIndex}:{}),
  apkSha256:distribution?.sha256??previous.apkSha256,versionCode:distribution?.versionCode??previous.versionCode,
  ...(plan.bridge?{bridgeSha256:plan.bridge.sha256,bridgeAssets:publicAssets(plan.bridge.assets)}:{}),
  ...(plan.macos?{macosSha256:plan.macos.sha256,macosAssets:publicAssets(macAssets)}:{}),
  ...(notes?{notesSha256:plan.notes.sha256}:{}),url:release?.url??repository.url,finishedAt:new Date().toISOString()};
 await checkRequest();
 const bytes=stable(result),sha256=hash(bytes),file=impactDirectory+'/deliveries/'+sha256+'.json';
 await writeImmutable(root,path.join(root,file),bytes,'Frozen delivery receipt changed');
 await writeFile(path.join(directory,'published-baseline.json'),stable({...result,source:publicSource,delivery:{file,sha256}}));
 if(plan.requestId){
  let timing;
  if(distribution)timing=await recordPublishedDelivery(root,plan.requestId,'apk',result);
  if(!hasArtifacts||request?.targets.includes('source'))timing=await recordPublishedDelivery(root,plan.requestId,'source',result);
  if(plan.bridge)timing=await recordPublishedDelivery(root,plan.requestId,'bridge',result);
  if(plan.macos)timing=await recordPublishedDelivery(root,plan.requestId,'macos',result);
  result.timing=timing;
 }
 return result;
}
export async function deliveryCommand(root,args){
 const [action='prepare',...rest]=args;let tag,ownerAuthorized=false,targets,requestedAt,newRequest=false,evidence,bridgeSetup,macosBuild,notesFile,bridgeActivation,bridgeAcceptance;
 const take=i=>{const value=rest[i];ensure(value&&!value.startsWith('--'),'Missing delivery argument');return value;};
 for(let i=0;i<rest.length;i++)if(rest[i]==='--tag')tag=take(++i);else if(rest[i]==='--targets')targets=take(++i).split(',');else if(rest[i]==='--requested-at')requestedAt=take(++i);else if(rest[i]==='--new-request')newRequest=true;else if(rest[i]==='--evidence')evidence=take(++i);else if(rest[i]==='--bridge-setup')bridgeSetup=take(++i);else if(rest[i]==='--macos-build')macosBuild=take(++i);else if(rest[i]==='--notes-file')notesFile=take(++i);else if(rest[i]==='--bridge-activation')bridgeActivation=take(++i);else if(rest[i]==='--bridge-acceptance')bridgeAcceptance=take(++i);else if(rest[i]==='--confirm-owner-publication')ownerAuthorized=true;else throw Error('Unknown delivery argument');
 const packages=action==='prepare'||action==='retain';
 ensure(!bridgeSetup||packages,'--bridge-setup belongs to deliver prepare or retain');
 ensure(!macosBuild||packages,'--macos-build belongs to deliver prepare or retain');
 ensure(!notesFile||action==='prepare'||action==='preflight','--notes-file belongs to deliver prepare or preflight');
 ensure((!bridgeActivation&&!bridgeAcceptance)||packages&&(bridgeSetup||tag),'Bridge qualification receipts belong to deliver prepare or retain with --bridge-setup or a retained tag');
 ensure(Boolean(bridgeActivation)===Boolean(bridgeAcceptance),'Provide both --bridge-activation and --bridge-acceptance');
 if(action==='begin'){
  ensure(!ownerAuthorized&&!tag&&!evidence,'Begin only records the owner request');
  const request=await beginDeliveryRequest(root,{targets,requestedAt,newRequest});
  console.log(JSON.stringify({...request,retainedTags:await retainedTags(root)},null,2));
  return;
 }
 if(action==='preflight'||action==='retain'){
  ensure(!ownerAuthorized&&!requestedAt&&!newRequest&&!evidence,'Local candidate checks do not start a delivery request');
  if(notesFile)await checkReleaseNotes(root,notesFile);
  const result=action==='preflight'?await preflightRelease(root,{targets,tag})
   :await retainDelivery(root,{targets,tag,bridgeSetup,macosBuild,bridgeActivation,bridgeAcceptance});
  console.log(JSON.stringify(result,null,2));
  return;
 }
 if(action==='status'){const request=await readDeliveryRequest(root);console.log(JSON.stringify(request?deliveryTiming(request):{requestStartKnown:false},null,2));return;}
 if(action==='server-ready'){ensure(evidence&&!ownerAuthorized,'Provide server readback evidence');const request=await readDeliveryRequest(root);console.log(JSON.stringify(await recordServerDelivery(root,request?.id,evidence),null,2));return;}
 ensure(!targets&&!requestedAt&&!newRequest&&!evidence,'Request options belong to deliver begin');
 if(action==='prepare'){ensure(!ownerAuthorized,'Prepare does not publish');console.log(JSON.stringify(await prepareDelivery(root,{tag,bridgeSetup,macosBuild,notesFile,bridgeActivation,bridgeAcceptance}),null,2));return;}
 ensure(action==='publish'&&!tag,'Use deliver begin, prepare, then publish --confirm-owner-publication');const plan=await readJson(path.join(root,impactDirectory,'delivery-plan.json'));console.log(JSON.stringify(await publishDelivery(root,plan,{ownerAuthorized}),null,2));
}
