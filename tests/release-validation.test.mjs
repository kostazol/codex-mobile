import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtemp,mkdir,writeFile,readFile,rm} from 'node:fs/promises';
import {spawnSync} from 'node:child_process';
import {tmpdir} from 'node:os';
import path from 'node:path';
import {validationInputs,validationInputPaths,sameValidationInputs} from '../scripts/validation-inputs.mjs';
import {runValidationStages} from '../scripts/release-validation-cache.mjs';
import {gitHistoryIdentity} from '../scripts/security-scans.mjs';
const git=(root,args)=>{const r=spawnSync('git',args,{cwd:root,encoding:'utf8',windowsHide:true});assert.equal(r.status,0,r.stderr);return r.stdout.trim();};
async function fixture(body) { const root=await mkdtemp(path.join(tmpdir(),'cm-validation-'));try {await body(root);}finally{await rm(root,{recursive:true,force:true});} }
async function put(root,file,body) {await mkdir(path.dirname(path.join(root,file)),{recursive:true});await writeFile(path.join(root,file),body);}

test('server-only changes preserve reference Android and performance evidence while invalidating C# native evidence',async()=>fixture(async root=>{
 git(root,['init','-q']);await put(root,'server/Core.cs','old');await put(root,'apps/android/app/src/main/Main.kt','app');
 const before=Object.fromEntries(await Promise.all(['android-reference','android-dotnet','performance'].map(async scope=>[scope,await validationInputs(root,scope)])));
 await put(root,'server/Core.cs','new');
 for(const scope of ['android-reference','performance'])assert.deepEqual(await validationInputs(root,scope),before[scope]);
 assert.notDeepEqual(await validationInputs(root,'android-dotnet'),before['android-dotnet']);
 await put(root,'apps/android/app/src/main/Main.kt','changed');
 for(const scope of ['android-reference','android-dotnet','performance'])assert.notDeepEqual(await validationInputs(root,scope),before[scope]);
}));

test('validation identities retain build, fixture, native tests, new files, deletions and the scope implementation',async()=>fixture(async root=>{
 git(root,['init','-q']);
 for(const file of ['apps/android/app/build.gradle.kts','apps/android/app/src/androidTest/Scenario.kt','scripts/ui.mjs','scripts/server-acceptance.mjs','scripts/validation-inputs.mjs','contracts/legacy-reference.json','package-lock.json']) {
  const before=await validationInputs(root,'performance');await put(root,file,'new');const after=await validationInputs(root,'performance');assert.notDeepEqual(after,before,file);
  git(root,['add','-A']);assert.deepEqual(await validationInputs(root,'performance'),after);
  await rm(path.join(root,file));assert.notDeepEqual(await validationInputs(root,'performance'),after);git(root,['add','-A']);
 }
 assert.throws(()=>validationInputPaths([], 'unknown'));
 const performance={schema:2,scope:'performance',sha256:'a'.repeat(64)},oldPerformance={...performance,schema:1};
 const android={schema:1,scope:'android-reference',sha256:performance.sha256};
 assert.equal((await validationInputs(root,'performance')).schema,2);
 assert.equal((await validationInputs(root,'android-reference')).schema,1);
 assert.equal((await validationInputs(root,'android-dotnet')).schema,1);
 assert.equal(sameValidationInputs(performance,performance,'performance'),true);
 assert.equal(sameValidationInputs(oldPerformance,oldPerformance,'performance'),false);
 assert.equal(sameValidationInputs(oldPerformance,performance,'performance'),false);
 assert.equal(sameValidationInputs(android,performance,'performance'),false);
 assert.equal(sameValidationInputs(android,android,'android-reference'),true);
}));

test('measured performance inputs exclude only separate admission code and retain shared producer helpers',async()=>fixture(async root=>{
 git(root,['init','-q']);
 const initial=await validationInputs(root,'performance');
 for(const file of ['scripts/impact-executors/performance-admission.mjs','scripts/performance-delivery.mjs','scripts/performance-reinspection-storage.mjs']){
  await put(root,file,'admission only');
  assert.deepEqual(await validationInputs(root,'performance'),initial,file);
 }
 for(const file of ['scripts/impact-executors/performance.mjs','scripts/performance-artifacts.mjs','scripts/native-artifacts.mjs','scripts/performance-evidence.mjs','scripts/owned-scratch-tree.mjs']){
  await put(root,file,'real producer input');
  assert.notDeepEqual(await validationInputs(root,'performance'),initial,file);
  await rm(path.join(root,file));
 }
}));

test('performance tool changes invalidate performance without rerunning functional Android profiles',async()=>fixture(async root=>{
 git(root,['init','-q']);const ui=await validationInputs(root,'android-reference'),perf=await validationInputs(root,'performance');
 await put(root,'apps/android/performance/src/main/ReadingJourney.kt','changed');
 assert.deepEqual(await validationInputs(root,'android-reference'),ui);assert.notDeepEqual(await validationInputs(root,'performance'),perf);
}));

test('validation resumes after a failed phase and rejects modified saved artifacts',async()=>fixture(async root=>{
 const calls=[],events=[];let fail=true,key='same';
 const phases=['first','second','admission'].map(id=>({id,outputs:[id+'.txt'],inputs:async()=>key,always:id==='admission'}));
 const run=()=>runValidationStages({root,directory:path.join(root,'cache'),phases,event:row=>events.push(row),execute:async phase=>{calls.push(phase.id);if(phase.id==='second'&&fail)throw Error('real failure');await writeFile(path.join(root,phase.outputs[0]),phase.id);}});
 await assert.rejects(run,/real failure/);assert.deepEqual(calls,['first','second']);
 fail=false;calls.length=0;await run();assert.deepEqual(calls,['second','admission']);assert.equal(events.some(row=>row.phase==='first'&&row.state==='reused'),true);
 calls.length=0;await writeFile(path.join(root,'first.txt'),'tampered');await run();assert.deepEqual(calls,['first','admission']);
 calls.length=0;key='changed';await run();assert.deepEqual(calls,['first','second','admission']);
}));

test('an input mutation during a successful command cannot earn a reusable validation phase',async()=>fixture(async root=>{
 let key='before';const phase={id:'build',outputs:['out'],inputs:async()=>key};
 await assert.rejects(runValidationStages({root,directory:path.join(root,'cache'),phases:[phase],execute:async()=>{await writeFile(path.join(root,'out'),'bytes');key='after';}}),/inputs changed/);
 await assert.rejects(readFile(path.join(root,'cache/build.json')),/ENOENT/);
}));

test('tracking-ref movement does not rescan an identical reachable history; a new reachable commit still invalidates it',async()=>fixture(async root=>{
 git(root,['init','-q']);git(root,['config','user.name','Codex Mobile']);git(root,['config','user.email','codex-mobile@example.invalid']);await put(root,'input','one');git(root,['add','.']);git(root,['commit','-qm','one']);
 const first=git(root,['rev-parse','HEAD']);git(root,['update-ref','refs/remotes/origin/main',first]);
 await put(root,'input','two');git(root,['commit','-qam','two']);const second=git(root,['rev-parse','HEAD']),before=gitHistoryIdentity(root);
 git(root,['update-ref','refs/remotes/origin/main',second]);assert.deepEqual(gitHistoryIdentity(root),before);
 git(root,['checkout','-q','--detach',first]);await put(root,'other','three');git(root,['add','.']);git(root,['commit','-qm','other']);const third=git(root,['rev-parse','HEAD']);git(root,['checkout','-q','--detach',second]);
 assert.deepEqual(gitHistoryIdentity(root),before);git(root,['update-ref','refs/heads/retained',third]);assert.notDeepEqual(gitHistoryIdentity(root),before);
}));

test('a stale security admission prevents phase reuse even when cached file hashes still match',async()=>fixture(async root=>{
 let current=true,count=0;const phase={id:'security',outputs:['receipt'],inputs:async()=> 'same',validate:async()=>current};
 const run=()=>runValidationStages({root,directory:path.join(root,'cache'),phases:[phase],execute:async()=>{count++;await writeFile(path.join(root,'receipt'),'verified');}});
 await run();await run();assert.equal(count,1);current=false;await run();assert.equal(count,2);
}));
