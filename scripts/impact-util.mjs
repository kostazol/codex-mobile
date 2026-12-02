import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
export const hash=value=>createHash('sha256').update(value).digest('hex');
export const stable=value=>JSON.stringify(value);
export function git(root,args,options={}) {
  const r=spawnSync('git',args,{cwd:root,windowsHide:true,encoding:'utf8',...options});if(r.status!==0)throw Error('Git inspection failed: '+args[0]);return r.stdout;
}
export async function sourceFiles(root) {
  return [...new Set(git(root,['ls-files','-z','--cached','--others','--exclude-standard']).split('\0').filter(Boolean))].sort();
}
export function matches(pattern,file) {
  let out='^';for(let i=0;i<pattern.length;i++) {
    const c=pattern[i];if(c==='*'&&pattern[i+1]==='*'){i++;if(pattern[i+1]==='/'){i++;out+='(?:.*/)?';}else out+='.*';}
    else if(c==='*')out+='[^/]*';else if(c==='?')out+='[^/]';else out+=c.replace(/[.*+?^$\{\}()|[\]\\]/g,'\\$&');
  }return new RegExp(out+'$').test(file);
}
