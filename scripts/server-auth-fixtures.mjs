import {mkdir,readFile,writeFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import path from 'node:path';
import assert from 'node:assert/strict';

/** Actual legacy HTTP/auth engine; only its upstream and clock are synthetic. */
export async function writeLegacyAuthFixtures(directory) {
  const {createBff}=await import('../dist/legacy/services/bff/server.js');
  const {MockCodex}=await import('../dist/legacy/services/bff/mock.js');
  const home=path.join(directory,'auth-reference');await mkdir(home,{recursive:true});
  const now=1767225600000,device='00000000-0000-4000-8000-000000000001';
  const bindings={'$existing-access':'synthetic-original-access-credential','$existing-refresh':'synthetic-original-refresh-credential','$existing-device':device};
  const digest=value=>createHash('sha256').update(value).digest('hex');
  const seed={schema:1,serverId:'synthetic-auth-host',accountEpoch:'synthetic-auth-pc',sourceEpoch:'synthetic-source',retainedFutureField:'preserve',
    devices:[{id:device,name:'Original synthetic phone',accessHash:digest(bindings['$existing-access']),refreshHash:digest(bindings['$existing-refresh']),accessExpiresAt:now+300000,refreshExpiresAt:253402300799999,revoked:false}],enrollments:[]};
  const initialState=JSON.stringify(seed);await writeFile(path.join(home,'devices.json'),initialState);
  const source=new MockCodex();source.identity=async()=>'synthetic-source';
  const flags='renameThreads createThreads messageBranching historyGroups activeHistoryGroups sessionStatus sessionConnect sharedQueue historicalAttachments commands queueEditing voice attachments push passkeys events composer plugins projects activity ownerModeInheritance questions activityDetails subagents liveActivity messageQueue dictation timeline'.split(' ');
  Object.assign(source.capabilities,Object.fromEntries(flags.map(name=>[name,false])),{commands:true,historyPaging:true,activityCoverage:'observed'});
  const app=await createBff({adapter:source,stateDir:home,adminToken:'synthetic-auth-admin',maintenance:false,now:()=>now,onShutdown:()=>{}});
  const expand=value=>typeof value==='string'?bindings[value]??value:Array.isArray(value)?value.map(expand):value&&typeof value==='object'?Object.fromEntries(Object.entries(value).map(([key,item])=>[key,expand(item)])):value;
  const normalize=value=>typeof value==='string'?Object.entries(bindings).find(([,actual])=>actual===value)?.[0]??value:Array.isArray(value)?value.map(normalize):value&&typeof value==='object'?Object.fromEntries(Object.entries(value).map(([key,item])=>[key,normalize(item)])):value;
  const steps=[];let issued;
  const op=index=>'00000000-0000-4000-8000-'+String(index).padStart(12,'0');
  async function step(name,method,url,{pc=false,remote=false,auth,body,save,bodyBytes,numericName}={}){
    const headers={...(pc?{'x-pc-admin':'synthetic-auth-admin'}:{}),...(auth?{authorization:'Bearer '+bindings[auth]}:{})};
    let payload=body===undefined?undefined:JSON.stringify(expand(body));
    if(numericName){assert.ok(['1e309','-1e309'].includes(numericName));payload=payload.replace('"deviceName":null','"deviceName":'+numericName);}
    if(bodyBytes){assert.ok(bodyBytes>=Buffer.byteLength(payload));payload+=' '.repeat(bodyBytes-Buffer.byteLength(payload));}
    if(payload!==undefined)headers['content-type']='application/json';
    const response=await app.app.inject({method,url,headers,...(payload!==undefined?{payload}:{}),...(remote?{remoteAddress:'192.0.2.1'}:{})});
    const result=response.body?response.json():null;
    if(save==='enrollment'){assert.equal(response.statusCode,200);assert.match(result.secret,/^[A-Za-z0-9_-]{43}$/);bindings.$enrollment=result.secret;}
    if(['paired','refreshed','unicode','numeric','boolean','urn','overflow','negative'].includes(save)){
      assert.equal(response.statusCode,200);assert.match(result.accessToken,/^[A-Za-z0-9_-]{43}$/);
      if(save!=='refreshed')assert.match(result.refreshToken,/^[A-Za-z0-9_-]{43}$/);else assert.equal(result.refreshToken,bindings['$existing-refresh']);
      assert.match(result.deviceId,/^[a-f0-9-]{36}$/);
      bindings['$'+save+'-access']=result.accessToken;bindings['$'+save+'-refresh']=result.refreshToken;bindings['$'+save+'-device']=result.deviceId;
      if(save==='paired'||save==='unicode')issued={state:(await readFile(path.join(home,'devices.json'))).toString('base64'),session:result};
    }
    steps.push({name,method,url,pc,remote,auth:auth??null,body:body??null,save:save??null,bodyBytes:bodyBytes??null,numericName:numericName??null,expected:{status:response.statusCode,body:normalize(result),headers:{'cache-control':response.headers['cache-control'],'x-content-type-options':response.headers['x-content-type-options']}}});
    return result;
  }
  try {
    await step('health','GET','/healthz');
    await step('anonymous session','GET','/v1/session');
    const identity=await step('existing session','GET','/v1/session',{auth:'$existing-access'});
    await step('private devices','GET','/internal/devices',{pc:true});
    await step('phone cannot be PC','GET','/internal/devices',{auth:'$existing-access'});
    await step('remote peer cannot be PC','GET','/internal/devices',{pc:true,remote:true});
    await step('invalid pair fields','POST','/v1/auth/pair',{body:{operationId:op(10)}});
    await step('invalid refresh fields','POST','/v1/auth/refresh',{body:{refreshToken:'synthetic-unknown-refresh',operationId:'wrong'}});
    await step('enrollment','POST','/internal/pair',{pc:true,save:'enrollment'});
    const pair={secret:'$enrollment',deviceName:'Синтетический 📱',operationId:op(11)};
    const paired=await step('pair','POST','/v1/auth/pair',{body:pair,save:'paired'});
    assert.deepEqual(await step('exact pair replay','POST','/v1/auth/pair',{body:pair}),paired);
    assert.deepEqual(await step('pair body exact8192','POST','/v1/auth/pair',{body:pair,bodyBytes:8192}),paired);
    await step('pair body excess8193','POST','/v1/auth/pair',{body:pair,bodyBytes:8193});
    await step('pair input conflict','POST','/v1/auth/pair',{body:{...pair,deviceName:'Changed'}});
    await step('consumed enrollment','POST','/v1/auth/pair',{body:{...pair,operationId:op(12)}});
    const refresh={refreshToken:'$existing-refresh',operationId:op(13)};
    const refreshed=await step('refresh','POST','/v1/auth/refresh',{body:refresh,save:'refreshed'});
    assert.equal(refreshed.refreshToken,bindings['$existing-refresh']);
    assert.deepEqual(await step('exact refresh replay','POST','/v1/auth/refresh',{body:refresh}),refreshed);
    assert.deepEqual(await step('single element refresh fields','POST','/v1/auth/refresh',{body:{refreshToken:['$existing-refresh'],operationId:[op(13)]}}),refreshed);
    assert.deepEqual(await step('refresh body exact8192','POST','/v1/auth/refresh',{body:refresh,bodyBytes:8192}),refreshed);
    await step('refresh body excess8193','POST','/v1/auth/refresh',{body:refresh,bodyBytes:8193});
    await step('refresh input conflict','POST','/v1/auth/refresh',{body:{...refresh,refreshToken:'synthetic-another-refresh'}});
    const urnRefresh={refreshToken:'$existing-refresh',operationId:'URN:UUID:'+op(20)};
    const urnRefreshed=await step('URN refresh','POST','/v1/auth/refresh',{body:urnRefresh,save:'refreshed'});
    assert.deepEqual(await step('URN refresh replay','POST','/v1/auth/refresh',{body:urnRefresh}),urnRefreshed);
    await step('whitespace refresh operation refused','POST','/v1/auth/refresh',{body:{...refresh,operationId:' '+op(21)+' '}});
    await step('old access replaced','GET','/v1/session',{auth:'$existing-access'});
    await step('new access session','GET','/v1/session',{auth:'$refreshed-access'});
    await step('private revoke','POST','/internal/revoke',{pc:true,body:{deviceId:'$paired-device'}});
    await step('revoked access','GET','/v1/session',{auth:'$paired-access'});
    await step('revoked refresh','POST','/v1/auth/refresh',{body:{refreshToken:'$paired-refresh',operationId:op(14)}});
    await step('logout','POST','/v1/auth/logout',{auth:'$refreshed-access'});
    await step('logged out access','GET','/v1/session',{auth:'$refreshed-access'});
    await step('private devices after revocation','GET','/internal/devices',{pc:true});
    await step('boundary enrollment','POST','/internal/pair',{pc:true,save:'enrollment'});
    await step('too many Unicode name scalars','POST','/v1/auth/pair',{body:{secret:'$enrollment',deviceName:'📱'.repeat(81),operationId:op(15)}});
    await step('maximum Unicode name scalars','POST','/v1/auth/pair',{body:{secret:'$enrollment',deviceName:'📱'.repeat(80),operationId:op(16)},save:'unicode'});
    await step('private Unicode device name','GET','/internal/devices',{pc:true});
    await step('numeric enrollment','POST','/internal/pair',{pc:true,save:'enrollment'});
    await step('numeric name and single element fields','POST','/v1/auth/pair',{body:{secret:['$enrollment'],deviceName:123,operationId:[op(17)]},save:'numeric'});
    await step('boolean enrollment','POST','/internal/pair',{pc:true,save:'enrollment'});
    await step('multiple name values refused','POST','/v1/auth/pair',{body:{secret:'$enrollment',deviceName:['one','two'],operationId:op(18)}});
    await step('boolean device name','POST','/v1/auth/pair',{body:{secret:'$enrollment',deviceName:false,operationId:op(19)},save:'boolean'});
    await step('private coerced device names','GET','/internal/devices',{pc:true});
    await step('URN enrollment','POST','/internal/pair',{pc:true,save:'enrollment'});
    const urnPair={secret:'$enrollment',deviceName:'URN synthetic phone',operationId:'URN:UUID:'+op(22)};
    const urnPaired=await step('URN pair','POST','/v1/auth/pair',{body:urnPair,save:'urn'});
    assert.deepEqual(await step('URN pair replay','POST','/v1/auth/pair',{body:urnPair}),urnPaired);
    await step('whitespace pair operation refused','POST','/v1/auth/pair',{body:{...urnPair,operationId:' '+op(23)+' '}});
    await step('overflow enrollment','POST','/internal/pair',{pc:true,save:'enrollment'});
    await step('overflow numeric string coercion','POST','/v1/auth/pair',{body:{secret:'$enrollment',deviceName:null,operationId:op(24)},numericName:'1e309',save:'overflow'});
    await step('negative overflow enrollment','POST','/internal/pair',{pc:true,save:'enrollment'});
    await step('negative overflow string coercion','POST','/v1/auth/pair',{body:{secret:'$enrollment',deviceName:null,operationId:op(25)},numericName:'-1e309',save:'negative'});
    await step('private shutdown','POST','/internal/shutdown',{pc:true,body:{}});
    await writeFile(path.join(directory,'auth-cases.json'),JSON.stringify({schema:1,now,initialState,bindings:{'$existing-access':'synthetic-original-access-credential','$existing-refresh':'synthetic-original-refresh-credential','$existing-device':device},capabilities:identity.capabilities,steps,issued}));
  } finally {await app.app.close();}
}

export async function verifyCSharpAuthFixtures(directory) {
  const {Auth}=await import('../dist/legacy/services/bff/auth.js');
  const result=JSON.parse(await readFile(path.join(directory,'auth-csharp-bridge.json'),'utf8'));
  const home=path.join(directory,'auth-reverse');await mkdir(home,{recursive:true});
  await writeFile(path.join(home,'devices.json'),Buffer.from(result.state,'base64'));
  const auth=new Auth(home,()=>1767225600000);await auth.initialize();
  assert.equal(auth.authorize(result.session.accessToken),result.session.deviceId);
  assert.equal(auth.identity.serverId,result.session.serverId);assert.equal(auth.identity.accountEpoch,result.session.accountEpoch);
  const refreshed=await auth.refresh(result.session.refreshToken,'00000000-0000-4000-8000-000000000099',result.session);
  assert.ok(refreshed.refreshToken===result.session.refreshToken,'Permanent credential changed in reverse reader.');
  assert.equal(JSON.parse(await readFile(path.join(home,'devices.json'),'utf8')).retainedFutureField,'preserve');
  return {authorized:true,permanentRefresh:true,unknownFieldsPreserved:true};
}
