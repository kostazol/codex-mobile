import {readFile,readdir} from 'node:fs/promises';
import path from 'node:path';
import {loadFeatureBaseline} from './feature-inventory.mjs';
import {nativeClassesInSource} from './impact-kotlin.mjs';
const ids=x=>[...new Set(x)].sort();
const selector=/^[A-Za-z][A-Za-z0-9_]*(?:#[A-Za-z][A-Za-z0-9_]*)?$/;
export async function nativeSelection(root,requested) {
 const directory='apps/android/app/src/androidTest/java/dev/codex/mobile',inventory=new Map();
 for(const file of await readdir(path.join(root,directory)))if(file.endsWith('.kt')) {
  const text=await readFile(path.join(root,directory,file),'utf8');for(const item of nativeClassesInSource(text))if(item.methods.length){if(inventory.has(item.suite))throw Error('Duplicate native suite '+item.suite);inventory.set(item.suite,item.methods);}
 }
 const baseline=await loadFeatureBaseline(root);
 for(const suite of ids(requested).filter(x=>!x.includes('#')))for(const check of baseline.features.flatMap(x=>x.checks).filter(x=>x.layer==='ui'&&x.suite==='dev.codex.mobile.'+suite))if(!inventory.get(suite)?.includes(check.test))throw Error('Accepted selected native method is missing: '+suite+'#'+check.test);
 const selected=[];for(const item of ids(requested)) {
  if(!selector.test(item))throw Error('Invalid native test selector '+item);
  const [suite,method]=item.split('#'),methods=inventory.get(suite)??[],chosen=method?methods.filter(x=>x===method):methods;
  if(!chosen.length)throw Error('Native selector matches no test: '+item);selected.push(...chosen.map(test=>({suite,test,id:suite+'#'+test})));
 }
 return [...new Map(selected.map(x=>[x.id,x])).values()].sort((a,b)=>a.id.localeCompare(b.id));
}
