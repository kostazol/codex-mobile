import {mkdir, writeFile, symlink, link} from 'node:fs/promises';
import path from 'node:path';
import {createHash} from 'node:crypto';

// Synthetic storage belongs to the existing compatibility fixture directory.
// Neither oracle nor candidate reads the user's actual Codex/profile storage.
export async function writeLegacyMediaFixtures(directory) {
  const {readHistoricalMedia, imageMime, safeLocalMediaPath, MAX_HISTORICAL_MEDIA_BYTES:max}=await import('../dist/legacy/services/bff/historical-media.js');
  const {sourceAttachments}=await import('../dist/legacy/services/bff/codex/message-attachments.js');
  const base=path.join(directory,'media'), uploads=path.join(base,'uploads'), cwd=path.join(base,'workspace'), codexHome=path.join(base,'codex'), temp=path.join(base,'temp');
  const roots={uploadsDirectory:uploads,codexHome,desktopTempDirectory:temp};
  for(const dir of [uploads,cwd,codexHome,temp])await mkdir(dir,{recursive:true});
  const png=Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=','base64');
  const rows=[];
  const local=(file,kind='image',extra={})=>({id:'native:image',type:'userMessage',content:kind==='image'?[{type:'localImage',path:file}]:[{type:'mention',path:file,name:path.basename(file)},{type:'text',text:'Attached file: '+path.basename(file)+'\n'+file}],...extra});
  const add=async(name,item,{root=roots,context={},cwd:work=cwd,override}={})=>{
    const attachment=sourceAttachments(item,{uploadsDirectory:uploads,...context})[0];
    if(!attachment)throw Error('Missing actual legacy attachment '+name);
    const source={attachment:{...attachment,...override},cwd:work};
    const row={name,item,context:{uploadsDirectory:uploads,...context},source,roots:root};
    try{const result=await readHistoricalMedia(source,root);row.expected={length:result.data.length,sha256:createHash('sha256').update(result.data).digest('hex'),name:result.name,mimeType:result.mimeType};}
    catch(error){if(!error.code)throw error;row.error={code:error.code,status:error.status};}
    rows.push(row);
  };
  const put=async(file,data=png)=>{await mkdir(path.dirname(file),{recursive:true});await writeFile(file,data);return file;};
  await add('uploads-image',local(await put(path.join(uploads,'image.png'))));
  await add('uploads-root-trailing-separator',local(path.join(uploads,'image.png')),{root:{...roots,uploadsDirectory:uploads+path.sep}});
  await add('uploads-root-dot',local(path.join(uploads,'image.png')),{root:{...roots,uploadsDirectory:path.join(uploads,'.')}});
  for(const [name,data]of [['note.txt',Buffer.from('Hello Ω 🙂')],['script.PS1',Buffer.from('Write-Output synthetic')],['invalid.txt',Buffer.from([0xc0,0xaf])],['nul.txt',Buffer.from([65,0,66])],['document.pdf',Buffer.from('%PDF-1.7\n')],['data.bin',Buffer.from([0,1,2,255])],['empty.md',Buffer.alloc(0)],['max.bin',Buffer.alloc(max,65)],['huge.bin',Buffer.alloc(max+1)]])await add('file-'+name,local(await put(path.join(uploads,name),data),'file'));
  await add('missing',local(path.join(uploads,'missing.png')));
  await add('directory',local(path.join(uploads,'folder')));await mkdir(path.join(uploads,'folder'));
  await add('existing-directory',local(path.join(uploads,'folder')));
  const outside=await put(path.join(base,'outside.png'));await add('outside-root',local(outside));
  await add('image-view-workspace', {id:'view',type:'imageView',path:await put(path.join(cwd,'screenshot.png'))});
  await add('ordinary-image-workspace-denied',local(path.join(cwd,'screenshot.png')));
  await add('image-view-without-cwd',{id:'view',type:'imageView',path:path.join(cwd,'screenshot.png')},{cwd:null});
  await add('workspace-link',{id:'answer',type:'agentMessage',text:'Published [file](missing-report.txt)'},{context:{cwd},cwd});
  // The missing file above deliberately proves unavailable metadata can remain visible.
  await put(path.join(cwd,'report.txt'),Buffer.from('Published workspace file'));
  await add('workspace-link-existing',{id:'answer',type:'agentMessage',text:'Published [file](report.txt)'},{context:{cwd},cwd});
  await add('workspace-link-tampered-target',{id:'answer',type:'agentMessage',text:'Published [file](report.txt)'},{context:{cwd},cwd,override:{descriptor:{...sourceAttachments({id:'answer',type:'agentMessage',text:'Published [file](report.txt)'},{cwd})[0].descriptor,linkTarget:'other.txt'}}});
  const uuid='12345678-1234-1234-1234-123456789abc';
  for(const [label,root,tail]of [['codex',path.join(codexHome,'attachments'),[uuid,'image.png']],['codex-nested',path.join(codexHome,'attachments'),[uuid,uuid,'image.png']],['project',path.join(cwd,'.codex-attachments'),[uuid,'image.png']]])await add('managed-'+label,local(await put(path.join(root,...tail))));
  await add('managed-bad-layout',local(await put(path.join(codexHome,'attachments','not-a-uuid','image.png'))));
  await add('managed-too-deep',local(await put(path.join(codexHome,'attachments',uuid,uuid,uuid,'image.png'))));
  await add('clipboard-exact',local(await put(path.join(temp,'codex-clipboard-'+uuid+'.png'))));
  await add('clipboard-other-name',local(await put(path.join(temp,'random.png'))));
  await add('clipboard-nested',local(await put(path.join(temp,'nested','codex-clipboard-'+uuid+'.png'))));
  const highHeader=Buffer.from(png);for(let i=12;i<16;i++)highHeader[i]|=128;
  const formats=[['png',png],['png-ascii-header',highHeader],['jpeg',Buffer.from([255,216,255,0])],['gif',Buffer.concat([Buffer.from('GIF89a'),Buffer.alloc(7)])],['gif87',Buffer.concat([Buffer.from('GIF87a'),Buffer.alloc(7)])],['webp',Buffer.from('RIFF0000WEBPVP8X')],['webp-lossless',Buffer.from('RIFF0000WEBPVP8L')],['webp-lossy',Buffer.from('RIFF0000WEBPVP8 ')],['svg',Buffer.from('<svg><script/></svg>')],['png-short',png.subarray(0,23)],['empty',Buffer.alloc(0)]];
  const signatures=[];
  for(const[name,data]of formats){signatures.push({name,data:data.toString('base64'),expected:imageMime(data)});await add('image-format-'+name,local(await put(path.join(uploads,name+'.png'),data)));await add('inline-format-'+name,{id:'inline',type:'userMessage',content:[{type:'image',url:'data:image/png;base64,'+data.toString('base64')}]});}
  for(const encoded of ['a===','AB==','AA=A','AA==\n','====','A','AA== ','____','AAAA=','AA==AA=='])await add('invalid-inline-'+rows.length,{id:'inline',type:'userMessage',content:[{type:'image',url:'data:image/png;base64,'+encoded}]});
  await add('inline-large',{id:'inline',type:'userMessage',content:[{type:'image',url:'data:image/png;base64,'+Buffer.alloc(max+1).toString('base64')}]});
  await add('inline-wrong-prefix',{id:'inline',type:'userMessage',content:[{type:'image',url:'https://example.invalid/image.png'}]});
  await add('explicit-unavailable',local(path.join(uploads,'image.png')),{override:{descriptor:{...sourceAttachments(local(path.join(uploads,'image.png')))[0].descriptor,canOpen:false}}});
  const hard=path.join(uploads,'hard.png');await link(path.join(uploads,'image.png'),hard);await add('hardlink-preserved',local(hard));
  const junction=path.join(uploads,'escape');await symlink(cwd,junction,process.platform==='win32'?'junction':'dir');
  await add('junction-component-denied',local(path.join(junction,'screenshot.png')));
  await add('junction-root-denied',local(path.join(junction,'screenshot.png')),{root:{...roots,uploadsDirectory:junction}});
  await add('literal-traversal-denied',local(uploads+path.sep+'..'+path.sep+'outside.png'));
  for(const [name,bytes]of [['note.txt',Buffer.from('Inline Ω')],['document.pdf',Buffer.from('%PDF-1.7')],['data.bin',Buffer.from([0,255,1])]]){
    const source={attachment:{descriptor:{id:'synthetic-only',itemId:'item',name,kind:'file',mimeType:null,canOpen:true,unavailableReason:null},source:{type:'data',value:'data:application/octet-stream;base64,'+bytes.toString('base64')}}};
    const result=await readHistoricalMedia(source,roots);rows.push({name:'inline-file-'+name,source,roots,expected:{length:result.data.length,sha256:createHash('sha256').update(result.data).digest('hex'),name:result.name,mimeType:result.mimeType}});
  }
  const safePaths=[path.join(uploads,'image.png'),uploads+path.sep+'..'+path.sep+'outside.png','relative.png','C:relative.png','//server/share/image.png','\\/server/share/image.png',path.join(uploads,'name:stream'),path.join(uploads,'control\u0001.png'),'', '/absolute.png'];
  if(process.platform==='win32')safePaths.push('/rooted.png','\\rooted.png','C:/absolute.png');
  await writeFile(path.join(directory,'media-cases.json'),JSON.stringify({rows,signatures,paths:safePaths.map(value=>({value,expected:safeLocalMediaPath(value)}))}));
}
