import {mkdir, readFile, writeFile, readdir, rm, link} from 'node:fs/promises';
import path from 'node:path';
import {createHash,randomUUID} from 'node:crypto';
import assert from 'node:assert/strict';

export async function writeLegacyUploadFixtures(directory) {
  const {AttachmentStore}=await import('../dist/legacy/services/bff/composer.js');
  const {StorageCapacity,uploadReserveBytes}=await import('../dist/legacy/services/bff/storage-capacity.js');
  const {writePrivateFile}=await import('../dist/legacy/services/bff/private-file.js');
  const {HttpError}=await import('../dist/legacy/services/bff/domain.js');
  const cases=[];
  const small=Buffer.from('Synthetic uploaded Ω bytes.\n'), digest=value=>createHash('sha256').update(value).digest('hex');
  const encode=value=>value.toString('base64');
  const op=()=>randomUUID(), begin=(id,size=small.length,name='note.txt')=>({method:'begin',input:{operationId:id,name,mimeType:'text/plain',size}});
  const complete=(id,bytes=small)=>({method:'complete',operationId:id,size:bytes.length,digest:digest(bytes)});
  const chunk=(id,offset=0,bytes=small)=>({method:'append',operationId:id,offset,dataBase64:encode(bytes)});
  const stored=(id,name='note.txt',capture={})=>[{...begin(id,small.length,name),...capture},chunk(id),complete(id)];
  async function run(name,actions,schemaOne=false) {
    const root=path.join(directory,'uploads-'+randomUUID());await mkdir(root,{recursive:true});
    let now=1000,fail=null,available=2n**60n,measurement=true,store;const variables={};const steps=[];
    const capacity=new StorageCapacity(root,{reserveBytes:1024,probe:async()=>{if(!measurement)throw Error('Synthetic measurement outage');return{bavail:available,bsize:1n};}});
    const writer=async(file,data)=>{if(fail==='before')throw Error('Synthetic storage refusal');await writePrivateFile(file,data);if(fail==='after')throw Error('Synthetic lost storage acknowledgement');};
    const reopen=()=>{store=new AttachmentStore(root,()=>now,writer,capacity);};reopen();
    let initialState=null,initialFiles=[];
    if(schemaOne){const {AttachmentStore:LegacyStore}=await import('../dist/tests/fixtures/legacy-attachment-store-v1.js');const old=new LegacyStore(root,()=>now),file=await old.upload('epoch:device',{operationId:op(),name:'legacy.txt',mimeType:'text/plain',dataBase64:encode(small)});await old.pin('epoch:device',[file.id],'chat','legacy');variables.file=file.id;initialState=await readFile(path.join(root,'uploads.json'),'utf8');for(const name of await readdir(path.join(root,'uploads')))initialFiles.push({name,bytes:(await readFile(path.join(root,'uploads',name))).toString('base64')});}
    const metadata=async()=>{try{return JSON.parse(await readFile(path.join(root,'uploads.json'),'utf8'));}catch(error){if(error.code==='ENOENT')return null;throw error;}};
    const fileRows=async()=>{const rows=[];for(const name of await readdir(path.join(root,'uploads')).catch(error=>{if(error.code==='ENOENT')return[];throw error;})){const bytes=await readFile(path.join(root,'uploads',name));rows.push({name,length:bytes.length,sha256:digest(bytes)});}return rows.sort((a,b)=>a.name.localeCompare(b.name));};
    const allIds=value=>[...Object.values(value?.entries||{}),...Object.values(value?.transfers||{})].map(row=>row.data.id);
    const tokens=value=>Object.values(value?.entries||{}).flatMap(row=>(row.pins||[]).map(pin=>pin.token));
    const substitute=value=>typeof value==='string'&&value.startsWith('@')?variables[value.slice(1)]:Array.isArray(value)?value.map(substitute):value&&typeof value==='object'?Object.fromEntries(Object.entries(value).map(([key,part])=>[key,substitute(part)])):value;
    for(const raw of actions){const action=substitute(raw),before=await metadata();let result=null,error=null,admitCalls=0;
      if(action.now!==undefined)now=action.now;if(action.available!==undefined)available=BigInt(action.available);if(action.measurement!==undefined)measurement=action.measurement;
      fail=action.fail||null;const scope=action.scope||'epoch:device';
      const admit=async()=>{admitCalls++;if(action.admitFailAt===admitCalls)throw new HttpError(409,'source_changed','Synthetic source change.');};
      try{
        switch(action.method){
          case'begin':result=await store.begin(scope,action.input,admit);break;
          case'append':result=await store.append(scope,action.operationId,action.offset,action.dataBase64,admit);break;
          case'complete':result=await store.complete(scope,action.operationId,action.size,action.digest,admit);break;
          case'cancel':result=await store.cancel(scope,action.operationId,admit);break;
          case'pin':result=await store.pin(scope,action.ids,'chat',action.client||'client',action.origin);break;
          case'confirm':await store.confirmPin(scope,'chat',action.client||'client',action.reservation);break;
          case'unpin':await store.unpin(scope,'chat',action.client||'client',action.reservation);break;
          case'rearm':result=await store.rearmPins(scope,'chat',action.client||'client');break;
          case'retain':await store.retain(scope,action.ids);break;
          case'observe':await store.retainObserved(action.epoch||'epoch',action.paths);break;
          case'queue-probe':await store.reconcilePins(async()=>{if(action.outage)throw Error('Synthetic outage');return{clientUserMessageIds:action.present||[],safeToRelease:!!action.safeToRelease};});break;
          case'refusal-probe':result=await store.reconcileRefusedPins(async()=>{if(action.outage)throw Error('Synthetic outage');return !!action.refused;});break;
          case'history-probe':result=await store.reconcileConfirmedPins(async()=>{if(action.outage)throw Error('Synthetic outage');return action.evidence;});break;
          case'expire':await store.expire();break;
          case'resolve':result=await store.resolve(scope,action.ids);break;
          case'restart':reopen();break;
          default:throw Error('Unknown synthetic action '+action.method);
        }
      }catch(fault){if(fault.code&&Number.isInteger(fault.status))error={code:fault.code,status:fault.status,message:fault.message,retryable:fault.retryable};else if(fault.name==='AttachmentStorageError')error={storage:true};else throw fault;}
      const state=await metadata();const allocated=allIds(state).find(value=>!allIds(before).includes(value));const token=tokens(state).find(value=>!tokens(before).includes(value));
      const allocation=typeof result==='string'?result:allocated||token||randomUUID();
      if(action.capture)variables[action.capture]=allocated||result?.id||result;
      if(action.capturePath)variables[action.capturePath]=[...Object.values(state?.entries||{}),...Object.values(state?.transfers||{})].find(row=>row.data.id===(allocated||result?.id))?.data.path;
      steps.push({action,allocation,now,result,error,admitCalls,state,files:await fileRows()});
    }
    cases.push({name,root,steps});
    // Both adapters replay the same absolute private paths, at different times.
    // Restore only this newly generated synthetic case, never deployment state.
    if(path.dirname(path.resolve(root))!==path.resolve(directory)||!path.basename(root).startsWith('uploads-'))throw Error('Synthetic cleanup boundary failed');
    await rm(path.join(root,'uploads'),{recursive:true,force:true});await rm(path.join(root,'uploads.json'),{force:true});
    if(initialState!==null){await mkdir(path.join(root,'uploads'));await writeFile(path.join(root,'uploads.json'),initialState);for(const file of initialFiles)await writeFile(path.join(root,'uploads',file.name),Buffer.from(file.bytes,'base64'));}
  }
  let id=op();await run('chunk-resume-restart-complete',[begin(id),chunk(id,0,small.subarray(0,8)),{method:'restart'},begin(id),chunk(id,0,small.subarray(0,16)),chunk(id,16,small.subarray(16)),complete(id),complete(id),chunk(id),begin(id),{method:'resolve',ids:['@file']},{method:'cancel',operationId:id}].map((action,index)=>index===0?{...action,capture:'file'}:action));
  id=op();const large=Buffer.alloc(3*1024*1024+17,23);await run('no-two-megabyte-limit',[begin(id,null,'large.bin'),...Array.from({length:Math.ceil(large.length/(512*1024))},(_,index)=>chunk(id,index*512*1024,large.subarray(index*512*1024,(index+1)*512*1024))),complete(id,large),{method:'restart'},complete(id,large)]);
  id=op();const unusualName='a/Ω\\b\u0001.txt';await run('chunked-name-and-conflicts',[...stored(id,unusualName,{capture:'file'}),begin(id,small.length,unusualName),complete(id),begin(id,small.length,'different.txt'),{method:'resolve',ids:['@file']},{method:'resolve',scope:'other',ids:['@file']},{method:'cancel',operationId:id}]);
  id=op();await run('encoding-offset-and-size-errors',[begin(id),chunk(id,2),chunk(id,0,Buffer.from('other')),chunk(id),{...complete(id),digest:'0'.repeat(64)},begin(id,123),{method:'append',operationId:id,offset:0,dataBase64:'AB=='},chunk(id,0,Buffer.alloc(0)),{method:'append',operationId:id,offset:-1,dataBase64:encode(small)}]);
  id=op();await run('cancel-and-expire',[begin(id),chunk(id),{method:'cancel',operationId:id},{method:'cancel',operationId:id},begin(id),{method:'expire',now:86402000},chunk(id)]);
  id=op();await run('capacity-retry-keeps-progress',[begin(id),{...chunk(id,0,small.subarray(0,8)),available:1},{...chunk(id,0,small.subarray(0,8)),available:'1000000'},{...chunk(id,0,small.subarray(0,8)),measurement:false},{...chunk(id),measurement:false},{...chunk(id),measurement:true,available:'1000000'},complete(id)]);
  id=op();await run('pin-confirm-history-retention',[...stored(id,'note.txt',{capture:'file'}),{method:'pin',ids:['@file'],capture:'reservation',origin:{operationId:op(),payloadHash:'a'.repeat(24)}},{method:'confirm',reservation:'wrong'},{method:'queue-probe',outage:true},{method:'queue-probe',present:['client']},{method:'history-probe',evidence:'queued'},{method:'history-probe',evidence:'delivered'},{method:'expire',now:86402000},{method:'resolve',ids:['@file']},{method:'restart'},{method:'resolve',ids:['@file']}]);
  id=op();await run('unconfirmed-pin-needs-refusal',[...stored(id,'note.txt',{capture:'file'}),{method:'pin',ids:['@file'],origin:{operationId:op(),payloadHash:'b'.repeat(24)}},{method:'queue-probe',present:[],safeToRelease:true},{method:'refusal-probe',outage:true},{method:'refusal-probe',refused:true},{method:'expire',now:86402000},{method:'resolve',ids:['@file']}]);
  id=op();await run('pin-rearm-reservation-and-observation',[...stored(id,'note.txt',{capture:'file',capturePath:'path'}),{method:'pin',ids:['@file'],capture:'old'},{method:'rearm',capture:'new'},{method:'confirm',reservation:'@old'},{method:'unpin',reservation:'@old'},{method:'confirm',reservation:'@new'},{method:'observe',epoch:'other',paths:['@path']},{method:'observe',paths:['\u0000','@path']},{method:'unpin',reservation:'@new'},{method:'expire',now:86402000},{method:'resolve',ids:['@file']}]);
  id=op();await run('metadata-rollback-and-retention-retry',[begin(id),chunk(id),{...complete(id),fail:'before'},...stored(op(),'independent.txt'),complete(id),{method:'pin',ids:[],fail:'before'},{method:'retain',ids:[],fail:'before'}]);
  id=op();await run('admission-fences',[{...begin(id),admitFailAt:1},begin(id),{...chunk(id),admitFailAt:2},chunk(id),{...complete(id),admitFailAt:2},complete(id)]);
  id=op();await run('lost-metadata-acknowledgement',[{...begin(id),fail:'after'},begin(id),chunk(id),{...complete(id),fail:'after'},complete(id),{method:'restart'},complete(id)]);
  id=op();const reorderedBegin={name:'ordered.txt',mimeType:'text/plain',operationId:id,size:small.length};await run('ordered-begin-hash',[{method:'begin',input:reorderedBegin},{method:'restart'},{method:'begin',input:reorderedBegin},begin(id,small.length,'ordered.txt'),chunk(id),complete(id)]);
  id=op();const reorderedCompleted={name:'ordered.txt',mimeType:'text/plain',operationId:id,size:small.length};await run('completed-operation-conflict-after-restart',[{method:'begin',input:reorderedCompleted},chunk(id),complete(id),{method:'restart'},{method:'begin',input:reorderedCompleted},begin(id,small.length,'ordered.txt'),complete(id)]);
  await run('schema-one-retention-migration',[{method:'resolve',ids:['@file']},{method:'pin',ids:['@file'],client:'new'},{method:'restart'},{method:'expire',now:86402000},{method:'resolve',ids:['@file']},{method:'unpin',client:'legacy'},{method:'unpin',client:'new'},{method:'expire'},{method:'resolve',ids:['@file']}],true);
  const hardlinks=[];
  for(const legacy of [false,true]){
    const root=path.join(directory,'private-hardlink-'+randomUUID());await mkdir(root,{recursive:true});const operationId=op();const capacity=new StorageCapacity(root,{reserveBytes:0,probe:async()=>({bavail:2n**60n,bsize:1n})});const store=new AttachmentStore(root,()=>1000,writePrivateFile,capacity);let input;
    if(legacy){input={operationId,name:'private.txt',mimeType:'text/plain',dataBase64:encode(small)};let calls=0;try{await store.upload('epoch:device',input,async()=>{if(++calls===2)throw new HttpError(409,'source_changed','Synthetic pause after reservation.');});}catch(error){if(error.code!=='source_changed')throw error;}}
    else{input={operationId,name:'private.txt',mimeType:'text/plain',size:small.length};await store.begin('epoch:device',input);}
    const state=JSON.parse(await readFile(path.join(root,'uploads.json'),'utf8')),target=Object.values(state.transfers)[0].data.path,sentinel=path.join(root,'protected.txt');await rm(target,{force:true});await writeFile(sentinel,small.subarray(0,8));await link(sentinel,target);
    hardlinks.push({root,operationId,input,legacy,sentinel,sentinelBytes:encode(small.subarray(0,8)),remaining:encode(small.subarray(8))});
  }
  await writeFile(path.join(directory,'upload-hardlink-cases.json'),JSON.stringify(hardlinks));
  await writeFile(path.join(directory,'upload-cases.json'),JSON.stringify(cases));
  const reserves=[];
  for(const input of [null,'','1048576','134217728','0','-1','1000',' 1048576','1e9','NaN','1.5','9007199254740992','999999999999999999999999']){try{reserves.push({input,expected:uploadReserveBytes(input===null?undefined:input)});}catch(error){reserves.push({input,error:error.message});}}
  const capacities=[];
  for(const available of ['1000000','0','-1',(2n**80n).toString(),null]){const capacity=new StorageCapacity('synthetic-unused',{reserveBytes:1024,probe:async()=>{if(available===null)throw Error('Synthetic outage');return{bavail:BigInt(available),bsize:1n};}});const row={available,snapshot:await capacity.snapshot()};try{row.reserved=await capacity.withWrite(9,()=>capacity.snapshot());}catch(error){row.error={status:error.status,code:error.code,message:error.message,retryable:error.retryable};}row.zero=await capacity.withWrite(0,async()=>true);row.after=await capacity.snapshot();capacities.push(row);}
  await writeFile(path.join(directory,'upload-capacity-cases.json'),JSON.stringify({reserves,capacities}));
}

export async function verifyCSharpUploadFixtures(directory){
  const {AttachmentStore}=await import('../dist/legacy/services/bff/composer.js');
  const cases=JSON.parse(await readFile(path.join(directory,'upload-cases.json'),'utf8'));
  for(const row of cases){const last=row.steps.at(-1),store=new AttachmentStore(row.root,()=>last.now);const grouped=new Map();for(const entry of Object.values(last.state?.entries||{})){const ids=grouped.get(entry.scope)||[];ids.push(entry.data.id);grouped.set(entry.scope,ids);}for(const[scope,ids]of grouped){const expected=Object.values(last.state.entries).filter(entry=>entry.scope===scope).map(entry=>entry.data);assert.deepEqual(await store.resolve(scope,ids),expected,'Real legacy reader cannot consume C# uploaded metadata.');}}
  return cases.length;
}
