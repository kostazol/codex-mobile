import {openSync,closeSync} from 'node:fs';
import {mkdir,lstat,readFile} from 'node:fs/promises';
import {spawn,spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import path from 'node:path';
import {environment,win} from './bootstrap.mjs';
import {assertReleasePath} from './release-paths.mjs';
export function execute(executable,args,{root,log,env=process.env,cwd=root}={}) {
 const fd=openSync(log,'w');let result;try{result=spawnSync(executable,args,{cwd,env,windowsHide:true,stdio:['ignore',fd,fd]});}finally{closeSync(fd);}
 if(result.error||result.status!==0)throw Error('Check failed; inspect '+path.relative(root,log));
}
export async function executeAsync(executable, args, {root, log, env=process.env, cwd=root}) {
 const fd = openSync(log, 'w');
 try {
  await new Promise((resolve, reject) => {
   const child = spawn(executable, args, {cwd, env, windowsHide:true, stdio:['ignore',fd,fd]});
   let failure;
   child.once('error', error => { failure = error; });
   child.once('close', status => {
    if (failure || status !== 0) reject(Error('Check failed; inspect '+path.relative(root,log), {cause:failure}));
    else resolve();
   });
  });
 } finally { closeSync(fd); }
}
export function gradleInvocation(tasks,env) {
 const args=['--no-daemon','--console=plain','-Pkotlin.incremental=false',...(env.CODEX_MOBILE_OFFLINE_VALIDATION==='1'?['--offline','-Pandroid.builder.sdkDownload=false']:[]),...tasks];
 return win?[env.ComSpec||'cmd.exe',['/d','/c','gradlew.bat',...args]]:['bash',['gradlew',...args]];
}
export async function requireCachedGradleDistribution(root,gradleHome) {
 const {gradle}=JSON.parse(await readFile(path.join(root,'scripts/toolchain.lock.json'),'utf8'));
 const file=await readFile(path.join(root,'apps/android/gradle/wrapper/gradle-wrapper.properties'),'utf8');
 const properties=Object.fromEntries([...file.matchAll(/^([A-Za-z][A-Za-z0-9]*)=([^\r\n]*)/gm)].map(([,key,value])=>[key,value]));
 if(properties.distributionUrl?.replaceAll('\\:',':')!==gradle.url||properties.distributionSha256Sum!==gradle.checksum||
   properties.distributionBase!=='GRADLE_USER_HOME'||properties.zipStoreBase!=='GRADLE_USER_HOME'||
   properties.distributionPath!=='wrapper/dists'||properties.zipStorePath!=='wrapper/dists')
  throw Error('Offline validation requires the pinned Gradle wrapper cache layout');
 const key=BigInt('0x'+createHash('md5').update(gradle.url).digest('hex')).toString(36);
 const cached=path.join(gradleHome,'wrapper/dists',`gradle-${gradle.version}-bin`,key);
 for(const name of [`gradle-${gradle.version}-bin.zip.ok`,`gradle-${gradle.version}/lib/gradle-launcher-${gradle.version}.jar`]){
  const target=path.join(cached,name);
  await assertReleasePath(target);
  if(!(await lstat(target).catch(error=>{if(error.code!=='ENOENT')throw error;return null;}))?.isFile())
   throw Error('Offline validation requires an already bootstrapped Gradle distribution');
 }
}
export async function gradle(root,args,log,workerEnvironment) {
 const env={...await environment(),...workerEnvironment};
 const [command,flags]=gradleInvocation(args,env);
 await executeAsync(command,flags,{root,cwd:path.join(root,'apps/android'),env,log});
}
export async function ensureSigningKey(root) {
 const dir=path.join(root,'.local/signing'),file=path.join(dir,'debug.keystore');
 await assertReleasePath(file,[path.join(root,'.local/bff')]);
 if(await lstat(file).catch(e=>{if(e.code!=='ENOENT')throw e;return null;}))return;
 await mkdir(dir,{recursive:true});const env=await environment();const r=spawnSync(path.join(env.JAVA_HOME,'bin',win?'keytool.exe':'keytool'),['-genkeypair','-keystore',file,'-storepass','android','-keypass','android','-alias','androiddebugkey','-dname','CN=Android Debug,O=Android,C=US','-keyalg','RSA','-keysize','2048','-validity','10000'],{env,windowsHide:true,stdio:'ignore'});if(r.status!==0)throw Error('Cannot prepare private test signing key');
}
