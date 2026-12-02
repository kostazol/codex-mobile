import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync, execFile, spawnSync } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile, access, cp } from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { root } from '../scripts/bootstrap.mjs';
import { prepareLegacyReference, verifyLegacySnapshot } from '../scripts/legacy-reference.mjs';
import { createOwnedScratchTree } from '../scripts/owned-scratch-tree.mjs';
import { run as runPerformance } from '../scripts/impact-executors/performance.mjs';
import { pcAdministration } from '../scripts/pc-admin.mjs';
import { serviceCommand } from '../scripts/service.mjs';
import { createServer } from 'node:http';

async function fixture(testContext) {
  const scratch = await createOwnedScratchTree(path.join(root, '.local'), 'legacy-retirement-test-');
  testContext.after(() => scratch.dispose());
  const folder = scratch.directory;
  const git = args => execFileSync('git', args, { cwd: folder, encoding: 'utf8', windowsHide: true, stdio: ['pipe','pipe','pipe'] }).trim();
  for (const [file, text] of [
    ['services/bff/main.ts', 'export const marker = 17;\n'],
    ['contracts/types.ts', 'export interface Reference { id: string }\n'],
    ['services/push-relay/protocol.ts', 'export const protocol = 1;\n'],
    ['tsconfig.json', JSON.stringify({compilerOptions:{target:'ES2023',module:'NodeNext',moduleResolution:'NodeNext',types:[]}})]
  ]) { await mkdir(path.dirname(path.join(folder,file)), {recursive:true}); await writeFile(path.join(folder,file),text); }
  git(['init','--quiet']); git(['add','.']);
  git(['-c','user.name=Fixture','-c','user.email=fixture@example.invalid','commit','--quiet','-m','Frozen fixture']);
  const lock = {schema:1,revision:git(['rev-parse','HEAD']),paths:['services/bff','contracts/types.ts','services/push-relay','tsconfig.json']};
  await writeFile(path.join(folder,'contracts/legacy-reference.json'),JSON.stringify(lock));
  return {folder,lock,git};
}

test('the retired PC server is absent from working sources and normal startup selects C#', async () => {
  await assert.rejects(access(path.join(root,'services/bff')), {code:'ENOENT'});
  const mobile = await readFile(path.join(root,'scripts/mobile.mjs'),'utf8');
  const startup = mobile.slice(mobile.indexOf("case 'bff':"), mobile.indexOf("case 'pair':"));
  assert.match(startup, /serverCommand\('run', args\)/); assert.doesNotMatch(startup, /legacy|main\.js|compileTooling/);
  for (const command of ['smoke', 'push-desktop-check', 'shared-transport']) assert.ok(!mobile.includes(`case '${command}':`));
  for (const command of ['prepare','install','update','start']) await assert.rejects(serviceCommand([command]), /Node Windows service is retired/);
  const bootstrap=spawnSync(process.execPath,['scripts/mobile.mjs','bootstrap','--service'],{cwd:root,encoding:'utf8',windowsHide:true});
  assert.equal(bootstrap.status,1);assert.match(bootstrap.stderr,/Node Windows service is retired/);
});

test('the frozen oracle uses exact Git history and coalesces preparation without following the working source', async t => {
  const {folder,lock}=await fixture(t);
  await writeFile(path.join(folder,'services/bff/main.ts'),'export const marker = 99;\n');
  const [first,second]=await Promise.all([prepareLegacyReference(folder),prepareLegacyReference(folder)]);
  assert.deepEqual(first,second); assert.equal(first.revision,lock.revision);
  assert.equal((await import(pathToFileURL(path.join(first.output,'services/bff/main.js')).href)).marker,17);
  assert.match(await readFile(path.join(first.output,'services/bff/main.d.ts'),'utf8'), /marker = 17/);
  assert.match(await readFile(path.join(folder,'services/bff/main.ts'),'utf8'), /99/);
  assert.deepEqual(await prepareLegacyReference(folder),first);
  const concurrent=await fixture(t);
  const code=`import {prepareLegacyReference} from ${JSON.stringify(new URL('../scripts/legacy-reference.mjs',import.meta.url).href)}; await prepareLegacyReference(process.argv[1]);`;
  const results=await Promise.allSettled([1,2].map(()=>promisify(execFile)(process.execPath,['--input-type=module','-e',code,concurrent.folder],{windowsHide:true,timeout:30000})));
  for(const result of results) assert.equal(result.status,'fulfilled',result.reason?.message);
});

test('a checkout without the original Git object uses the verified frozen oracle snapshot', async t => {
  const {folder,git}=await fixture(t);
  const lock='contracts/legacy-reference.json';
  const snapshot='test-oracles/legacy-reference';
  await cp(path.join(root,lock),path.join(folder,lock));
  await cp(path.join(root,snapshot),path.join(folder,snapshot),{recursive:true});
  const reference=await verifyLegacySnapshot(folder);
  assert.throws(() => git(['rev-parse','--verify','--quiet',`${reference.revision}^{commit}`]), {status:1});
  assert.equal(reference.files,77);
  assert.equal(reference.bytes,645969);

  const prepared=await prepareLegacyReference(folder);
  assert.equal(prepared.revision,reference.revision);
  await access(path.join(prepared.output,'services/bff/main.js'));
  const main='services/bff/main.ts';
  const frozen=path.join(folder,snapshot,'source',main);
  const exact=await readFile(frozen);
  assert.deepEqual(await readFile(path.join(prepared.source,main)),exact);

  const changed=Buffer.from(exact);
  changed[0] ^= 1;
  await writeFile(frozen,changed);
  await assert.rejects(prepareLegacyReference(folder), /snapshot source was modified/);
  await writeFile(frozen,exact);
  const manifest=path.join(folder,snapshot,'manifest.json');
  await writeFile(manifest,Buffer.concat([await readFile(manifest),Buffer.from(' ')]));
  await assert.rejects(verifyLegacySnapshot(folder), /snapshot manifest was modified/);
});

test('modified frozen source and compiled output cannot be silently admitted', async t => {
  const {folder}=await fixture(t), reference=await prepareLegacyReference(folder);
  const source=path.join(reference.source,'services/bff/main.ts'), original=await readFile(source);
  await writeFile(source,'export const marker = 101;\n');
  await assert.rejects(prepareLegacyReference(folder), /source cache was modified/);
  await writeFile(source,original);
  const extra = path.join(reference.source, 'package.json');
  await writeFile(extra, '{"type":"commonjs"}');
  await assert.rejects(prepareLegacyReference(folder), /Unexpected files/);
  const { unlink } = await import('node:fs/promises'); await unlink(extra);
  await writeFile(path.join(reference.output,'services/bff/main.js'),'export const marker = 102;\n');
  await assert.rejects(prepareLegacyReference(folder), /compiled output was modified/);
  const runDirectory=path.join(folder,'.local/performance-probe');
  await mkdir(runDirectory);
  await assert.rejects(runPerformance(folder,{}, {id:'performance-before',mode:'before'},runDirectory), /compiled output was modified/);
  await assert.rejects(access(path.join(runDirectory,'performance-before.log')), {code:'ENOENT'});
});

test('missing revisions and invalid snapshot paths fail without network retrieval', async t => {
  const {folder,lock}=await fixture(t);
  await writeFile(path.join(folder,'contracts/legacy-reference.json'),JSON.stringify({...lock,revision:'0'.repeat(40)}));
  await assert.rejects(prepareLegacyReference(folder), /unavailable/);
  await writeFile(path.join(folder,'contracts/legacy-reference.json'),JSON.stringify({...lock,paths:['../outside']}));
  await assert.rejects(prepareLegacyReference(folder), /Invalid frozen/);
});

test('Git symlink objects cannot enter the reference even without a native symlink checkout', async t => {
  const {folder,lock,git}=await fixture(t);
  const oid=execFileSync('git',['hash-object','-w','--stdin'],{cwd:folder,input:'../../../outside',encoding:'utf8',windowsHide:true}).trim();
  git(['update-index','--cacheinfo','120000',oid,'services/bff/main.ts']);
  git(['-c','user.name=Fixture','-c','user.email=fixture@example.invalid','commit','--quiet','-m','Synthetic linked tree']);
  await writeFile(path.join(folder,'contracts/legacy-reference.json'),JSON.stringify({...lock,revision:git(['rev-parse','HEAD'])}));
  await assert.rejects(prepareLegacyReference(folder), /Invalid or linked file/);
});

test('the current PC admin client stays on loopback and never forwards its credential through redirects', async t => {
  const {folder}=await fixture(t); await writeFile(path.join(folder,'admin.json'),JSON.stringify({port:19987,token:'synthetic-pc-credential'}));
  const calls=[]; const fetch=async(url,options)=>{calls.push({url,options});return new Response('{"ready":false}',{status:503});};
  const result=await pcAdministration('readiness',[],{state:folder,fetch});
  assert.equal(result.status,503); assert.deepEqual(result.body,{ready:false});
  assert.equal(calls[0].url,'http://127.0.0.1:19987/internal/readiness');
  assert.equal(calls[0].options.method,'GET'); assert.equal(calls[0].options.redirect,'error');
  assert.equal(calls[0].options.headers['x-pc-admin'],'synthetic-pc-credential');
  await writeFile(path.join(folder,'admin.json'),JSON.stringify({port:'19987@remote.invalid',token:'synthetic-pc-credential'}));
  await assert.rejects(pcAdministration('readiness',[],{state:folder,fetch}), /Invalid private/); assert.equal(calls.length,1);
});

test('Push stage diagnostics use the existing read-only loopback administrator boundary', async t => {
  const {folder}=await fixture(t); await writeFile(path.join(folder,'admin.json'),JSON.stringify({port:19987,token:'synthetic-pc-credential'}));
  const calls=[];
  const result=await pcAdministration('push',[],{state:folder,fetch:async(url,options)=>{
    calls.push({url,options}); return new Response('{"apiVersion":1,"push":{"capacity":128,"events":[]}}');
  }});
  assert.equal(result.status,200); assert.equal(result.body.push.capacity,128);
  assert.equal(calls.length,1); assert.equal(calls[0].url,'http://127.0.0.1:19987/internal/push');
  assert.equal(calls[0].options.method,'GET'); assert.equal(calls[0].options.redirect,'error');
  assert.equal(calls[0].options.body,undefined); assert.equal(calls[0].options.headers['x-pc-admin'],'synthetic-pc-credential');
  await assert.rejects(pcAdministration('push',['unexpected'],{state:folder}),/Use pair/);
});

test('a real PC administration redirect never delivers the credential to another listener', async t => {
  const {folder}=await fixture(t); let foreign=0;
  const destination=createServer((request,response)=>{foreign++;response.end('{}');});
  const source=createServer((request,response)=>{response.writeHead(307,{location:`http://127.0.0.1:${destination.address().port}/foreign`});response.end();});
  const listen=server=>new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  await listen(destination); await listen(source);
  try {
    await writeFile(path.join(folder,'admin.json'),JSON.stringify({port:source.address().port,token:'synthetic-private-credential'}));
    await assert.rejects(pcAdministration('readiness',[],{state:folder}));
    assert.equal(foreign,0);
  } finally {
    source.closeAllConnections();destination.closeAllConnections();
    await Promise.all([source,destination].map(server=>new Promise(resolve=>server.close(resolve))));
  }
});
