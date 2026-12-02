import {mkdir,readFile,writeFile,readdir,rm} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';

export async function writeLegacyAttachmentApiFixtures(directory){
  const {createBff}=await import('../dist/legacy/services/bff/server.js');
  const {MockCodex}=await import('../dist/legacy/services/bff/mock.js');
  const {StorageCapacity}=await import('../dist/legacy/services/bff/storage-capacity.js');
  const bytes=Buffer.from('HTTP synthetic Ω attachment'),encode=value=>value.toString('base64'),sha=value=>createHash('sha256').update(value).digest('hex');
  const cases=[];
  async function run(name,actions,supported=true){
    const root=path.join(directory,'attachment-api-'+randomUUID());await mkdir(root,{recursive:true});const source=new MockCodex(false);source.capabilities.attachments=supported;
    const bff=await createBff({adapter:source,stateDir:root,adminToken:'synthetic-local-admin',maintenance:false,now:()=>1000,storageCapacity:new StorageCapacity(root,{reserveBytes:0,probe:async()=>({bavail:2n**60n,bsize:1n})})});
    let validated; bff.app.addHook('preHandler',async request=>{validated=structuredClone(request.body);});
    const sessions=[];for(let i=0;i<2;i++){const e=await bff.auth.enrollment();sessions.push(await bff.auth.pair(e.secret,'Synthetic '+i,randomUUID(),bff.identity()));}
    const auth=await readFile(path.join(root,'devices.json'),'utf8'),steps=[];
    try{for(const action of actions){const headers={'content-type':action.contentType||'application/json',...(action.device===null?{}:{authorization:'Bearer '+sessions[action.device||0].accessToken})};
      validated=undefined; const response=await bff.app.inject({method:'POST',url:action.path,headers,payload:action.raw||JSON.stringify(action.body)});let metadata=null;try{metadata=JSON.parse(await readFile(path.join(root,'uploads.json'),'utf8'));}catch(error){if(error.code!=='ENOENT')throw error;}
      const before=new Set(steps.flatMap(step=>[...Object.values(step.state?.entries||{}),...Object.values(step.state?.transfers||{})].map(row=>row.data.id)));const allocated=[...Object.values(metadata?.entries||{}),...Object.values(metadata?.transfers||{})].map(row=>row.data.id).find(id=>!before.has(id))||randomUUID();
      steps.push({action,allocation:allocated,status:response.statusCode,body:response.json(),state:metadata,...(validated===undefined?{}:{validated})});
    }}finally{await bff.app.close();}
    cases.push({name,root,supported,sessions,steps});
    if(path.dirname(path.resolve(root))!==path.resolve(directory)||!path.basename(root).startsWith('attachment-api-'))throw Error('Invalid fixture reset boundary');
    await rm(path.join(root,'uploads'),{recursive:true,force:true});await rm(path.join(root,'uploads.json'),{force:true});await writeFile(path.join(root,'devices.json'),auth);
  }
  let id=randomUUID();const begin={operationId:id,name:'http.txt',mimeType:'text/plain',size:bytes.length};const upload={operationId:randomUUID(),name:'legacy.txt',mimeType:'text/plain',dataBase64:encode(bytes)};
  await run('validated-transfer',[{path:'/v1/attachment-transfers',body:begin,device:null},{path:'/v1/attachment-transfers',body:begin},{path:`/v1/attachment-transfers/${id}/chunks`,body:{offset:0,dataBase64:encode(bytes.subarray(0,8))}},{path:'/v1/attachment-transfers',body:begin},{path:`/v1/attachment-transfers/${id}/chunks`,body:{offset:0,dataBase64:encode(bytes)}},{path:`/v1/attachment-transfers/${id}/chunks`,body:{offset:0,dataBase64:encode(bytes)},device:1},{path:`/v1/attachment-transfers/${id}/complete`,body:{size:bytes.length,sha256:sha(bytes)}},{path:`/v1/attachment-transfers/${id}/complete`,body:{size:bytes.length,sha256:sha(bytes)}},{path:'/v1/attachments',body:upload},{path:'/v1/attachments',body:upload},{path:`/v1/attachment-transfers/${id}/cancel`,body:{}}]);
  id=randomUUID();const ordered={name:'ordered.txt',mimeType:'text/plain',operationId:id,size:null};await run('ordered-body-and-cancel',[{path:'/v1/attachment-transfers',body:ordered},{path:'/v1/attachment-transfers',body:ordered},{path:'/v1/attachment-transfers',body:{operationId:id,name:'ordered.txt',mimeType:'text/plain',size:null}},{path:`/v1/attachment-transfers/${id}/cancel`,body:{}},{path:`/v1/attachment-transfers/${id}/cancel`,body:{}},{path:`/v1/attachment-transfers/${id}/chunks`,body:{offset:0,dataBase64:encode(bytes)}}]);
  const invalid=[{...begin,extra:true},{...begin,name:''},{...begin,name:'x'.repeat(161)},{...begin,mimeType:'invalid'},{...begin,size:0},{...begin,size:0.5},{...begin,size:9007199254740992},{...begin,operationId:'invalid'},{...begin,size:'12'}];
  await run('closed-request-validation',[...invalid.map(body=>({path:'/v1/attachment-transfers',body})),{path:'/v1/attachment-transfers',raw:'{"operationId":"'+randomUUID()+'","name":"number.txt","mimeType":"text/plain","size":1e0}'},{path:'/v1/attachment-transfers',raw:'{"operationId":"'+randomUUID()+'","name":"huge.txt","mimeType":"text/plain","size":1e309}'},{path:'/v1/attachments',body:{...upload,dataBase64:'AB=='}},{path:'/v1/attachments',body:{...upload,dataBase64:''}},{path:'/v1/attachments',body:{...upload,dataBase64:'a'.repeat(3*1024*1024)}},{path:'/v1/attachment-transfers',body:begin,contentType:'text/plain'}]);
  await run('source-unsupported',[{path:'/v1/attachment-transfers',body:begin},{path:'/v1/attachments',body:upload},{path:`/v1/attachment-transfers/${id}/cancel`,body:{}}],false);
  await run('wire-coercion',[
    ...['12','1e2',' 12 ','0x10','0b10','0o10','', ' ',true,false,null,[12],['12'],[null],[],[1,2],{}].map(size=>({path:'/v1/attachment-transfers',body:{operationId:randomUUID(),name:'wire.txt',mimeType:'text/plain',size}})),
    ...[25,true,false,null,[25],['wire.txt'],[],{},['x','y']].map(name=>({path:'/v1/attachment-transfers',body:{operationId:randomUUID(),name,mimeType:'text/plain',size:1}})),
    ...['Ω русская.txt','😀'.repeat(160),'x\ud800.txt'].map(name=>({path:'/v1/attachment-transfers',body:{operationId:randomUUID(),name,mimeType:'text/plain',size:1}})),
    {path:'/v1/attachment-transfers',body:[{...begin,operationId:randomUUID()}]},
    {path:'/v1/attachment-transfers',body:{...begin,operationId:[randomUUID()],mimeType:['text/plain'],size:'',extra:true}},
    {path:`/v1/attachment-transfers/${id}/cancel`,body:{extra:true}}
  ]);
  // Preserve the old result as evidence of an unsafe validator hole, not as an
  // accepted feature. The candidate must reject these without allocating state.
  await run('non-finite-size-coercion',['Infinity','1e309'].map(size=>({path:'/v1/attachment-transfers',body:{operationId:randomUUID(),name:'non-finite.txt',mimeType:'text/plain',size}})));
  const urn='URN:UUID:'+randomUUID().toUpperCase(),urnBegin={operationId:urn,name:'urn.txt',mimeType:'text/plain',size:bytes.length};
  const urnUpload={...upload,operationId:'urn:uuid:'+randomUUID()};
  await run('urn-operation-identities',[
    {path:'/v1/attachment-transfers',body:urnBegin},{path:'/v1/attachment-transfers',body:urnBegin},
    {path:`/v1/attachment-transfers/${urn}/chunks`,body:{offset:0,dataBase64:encode(bytes)}},
    {path:`/v1/attachment-transfers/${urn}/complete`,body:{size:bytes.length,sha256:sha(bytes)}},
    {path:`/v1/attachment-transfers/${urn}/complete`,body:{size:bytes.length,sha256:sha(bytes)}},
    {path:`/v1/attachment-transfers/${urn}/cancel`,body:{}},
    {path:'/v1/attachments',body:urnUpload},{path:'/v1/attachments',body:urnUpload},
    {path:'/v1/attachment-transfers',body:{...urnBegin,operationId:' '+randomUUID()+' '}},
    {path:'/v1/attachment-transfers',body:{...urnBegin,operationId:'{'+randomUUID()+'}'}}
  ]);
  await writeFile(path.join(directory,'attachment-api-cases.json'),JSON.stringify(cases));
  await writeLegacyDictationFixtures(directory);
}

export async function writeLegacyDictationFixtures(directory) {
  const { decodeDictation, DictationCache } = await import('../dist/legacy/services/bff/dictation.js');
  const { transcribeNative } = await import('../dist/legacy/services/bff/codex/dictation.js');
  const now = 1793894400000, before = Date.now; Date.now = () => now;
  const outcome = async work => { try { return { result: await work() }; } catch (error) { return { error: { status: error.status, code: error.code, message: error.message, retryable: error.retryable } }; } };
  const wave = duration => { const data = Buffer.alloc(duration * 32 + 44); data.write('RIFF'); data.writeUInt32LE(data.length - 8, 4); data.write('WAVEfmt ', 8); data.writeUInt32LE(16, 16); data.writeUInt16LE(1, 20); data.writeUInt16LE(1, 22); data.writeUInt32LE(16000, 24); data.writeUInt32LE(32000, 28); data.writeUInt16LE(2, 32); data.writeUInt16LE(16, 34); data.write('data', 36); data.writeUInt32LE(data.length - 44, 40); return data; };
  const audio = wave(250), operationId = '00000000-0000-4000-8000-000000000001', input = { operationId, audioBase64: audio.toString('base64'), language: 'ru-RU' };
  try {
    const decode = [];
    const variants = [{ name: 'quarter-second', ...input }, { name: 'one-full-part', ...input, audioBase64: wave(60000).toString('base64') },
      ...['', 'AA==', 'AB==', 'not base64', 'AAAA='].map(audioBase64 => ({ name: 'invalid-base64-' + audioBase64, ...input, audioBase64 })),
      ...[0, 4, 8, 16, 20, 22, 24, 28, 32, 34, 36, 40].map(at => { const bytes = Buffer.from(audio); bytes[at] ^= 1; return { name: 'invalid-wave-' + at, ...input, audioBase64: bytes.toString('base64') }; }),
      ...['en', 'zh-Hant-TW', 'fr-CA-x-12345678', 'x', 'en_US', 'en;escape', '123', 'en-a-b-c-d'].map(language => ({ name: 'language-' + language, ...input, language }))];
    for (const { name, ...request } of variants) decode.push({ name, input: request, ...await outcome(() => { const bytes = decodeDictation(request); return { size: bytes.length, hash: createHash('sha256').update(bytes).digest('hex') }; }) });
    function auth() { return { account: { account: { type: 'chatgpt', id: 'synthetic-user', email: 'synthetic@example.invalid' }, workspaceRouting: { chatgptAccountId: 'synthetic-account', backendOrigin: 'https://chatgpt.com', accountRoutingOverride: 'NO_CONSTRAINT' } }, requirements: { requirements: null }, auth: { authMethod: 'chatgpt', authToken: token() } }; }
    function token(extra = {}) { return 'fixture.' + Buffer.from(JSON.stringify({ exp: now / 1000 + 3600, 'https://api.openai.com/auth': { chatgpt_account_id: 'synthetic-account' }, ...extra })).toString('base64url') + '.fixture'; }
    const native = [];
    const configurations = [
      ...['https://chatgpt.com', 'https://us.chatgpt.com', 'https://us-cr.chatgpt.com', 'https://gov.chatgpt.com'].map(origin => ({ name: origin, origin })),
      ...['us', 'us_cr'].map(route => ({ name: route, route })), { name: 'fedramp', fedramp: true }, { name: 'fallback-account-id', fallback: true },
      ...['http://chatgpt.com', 'https://evil.example', 'https://chatgpt.com/', 'https://chatgpt.com:443', 'https://user@chatgpt.com'].map(origin => ({ name: 'refused-' + origin, origin })),
      { name: 'network-requirement', network: {} }, { name: 'missing-requirements', missingRequirements: true }, { name: 'bad-routing', route: 'future' },
      { name: 'api-key', method: 'apikey' }, { name: 'expired-token', expired: true }, { name: 'mismatched-account', mismatch: true }, { name: 'malformed-token', malformed: true },
      { name: 'deep-unknown-credentials', deepCredentials: true }, { name: 'clipped-unknown-credentials', clippedCredentials: true },
      ...[401, 403, 429, 500, 302].map(status => ({ name: 'status-' + status, status })),
      { name: 'malformed-response', body: 'private malformed response' }, { name: 'oversized-response', body: 'x'.repeat(65537) },
      { name: 'oversized-text', body: JSON.stringify({ text: 'x'.repeat(16385) }) }, { name: 'missing-text', body: '{}' },
      { name: 'unicode-control-result', body: JSON.stringify({ text: 'Русский 🌍\n\u0000' }) }, { name: 'clipped-utf16-result', body: '{"text":"\\ud800"}' },
      { name: 'deep-unknown-result', body: '{"text":"Synthetic dictated sentence.","extra":' + '['.repeat(80) + '0' + ']'.repeat(80) + '}' }, { name: 'network-failure', networkFailure: true }
    ];
    for (const config of configurations) {
      const credentials = auth(); if (config.origin) credentials.account.workspaceRouting.backendOrigin = config.origin;
      if (config.route) credentials.account.workspaceRouting.accountRoutingOverride = config.route;
      if (config.network) credentials.requirements = { requirements: { application: { network: config.network } } };
      if (config.missingRequirements) credentials.requirements = {};
      if (config.method) credentials.auth.authMethod = config.method;
      if (config.mismatch) credentials.account.workspaceRouting.chatgptAccountId = 'other-account';
      if (config.expired) credentials.auth.authToken = token({ exp: now / 1000 });
      if (config.malformed) credentials.auth.authToken = 'fixture.invalid.fixture';
      if (config.deepCredentials) credentials.requirements.extra = JSON.parse('['.repeat(80) + '0' + ']'.repeat(80));
      if (config.clippedCredentials) credentials.account.extra = '\ud800';
      if (config.fedramp) credentials.auth.authToken = token({ 'https://api.openai.com/auth': { chatgpt_account_id: 'synthetic-account', is_fedramp: true } });
      if (config.fallback) credentials.auth.authToken = token({ 'https://api.openai.com/auth': { account_id: 'synthetic-account' } });
      let calls = 0, verifies = 0, transport = null;
      const result = await outcome(() => transcribeNative(audio, 'ru-RU', new AbortController().signal, async () => credentials, async () => { verifies++; }, async (url, init) => {
        calls++; const headers = new Headers(init.headers); transport = { url: String(url), method: init.method, account: headers.get('ChatGPT-Account-Id'), originator: headers.get('originator'), agent: headers.get('User-Agent'), routing: headers.get('X-OpenAI-Account-Routing-Override'), fedramp: headers.get('X-OpenAI-Fedramp') };
        if (config.networkFailure) throw Error('private upstream details');
        return new Response(config.body ?? JSON.stringify({ text: 'Synthetic dictated sentence.' }), { status: config.status ?? 200 });
      }));
      native.push({ name: config.name, credentials, body: config.body ?? JSON.stringify({ text: 'Synthetic dictated sentence.' }), status: config.status ?? 200, networkFailure: Boolean(config.networkFailure), calls, verifies, transport, ...result });
    }
    let time = now, calls = 0; const cache = new DictationCache(() => time), signal = () => new AbortController().signal;
    const execute = request => outcome(() => cache.execute('fixture:phone', request, signal(), async () => { calls++; return 'Synthetic dictated sentence.'; }));
    const replay = [await execute(input), await execute(input), await execute({ ...input, language: 'en' })]; time += 300001; replay.push(await execute(input)); cache.clear(); replay.push(await execute(input)); cache.clear();
    const { createBff } = await import('../dist/legacy/services/bff/server.js'); const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
    const state = path.join(directory, 'dictation-http'); await mkdir(state, { recursive: true }); const adapter = new MockCodex(false); adapter.capabilities.dictation = true;
    adapter.transcribe = async () => 'Synthetic dictated sentence.'; const backend = await createBff({ adapter, stateDir: state, adminToken: 'fixture-admin', maintenance: false, now: () => now });
    const http = [];
    try {
      const enrollment = await backend.auth.enrollment(); const paired = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Fixture recorder', operationId: randomUUID() } })).json();
      const requests = [input, { ...input, ignored: 'stripped', path: 'not-a-PC-path' }, { ...input, operationId: 'urn:uuid:' + operationId }, { ...input, operationId: operationId.toUpperCase() },
        { ...input, operationId: ' ' + operationId }, { ...input, audioBase64: '' }, { ...input, language: 'en_US' }, { ...input, language: null }, { operationId }, { ...input, operationId: null }];
      for (const request of requests) {
        const response = await backend.app.inject({ method: 'POST', url: '/v1/dictation', headers: { authorization: 'Bearer ' + paired.accessToken }, payload: request });
        http.push({ input: request, status: response.statusCode, body: response.json() });
      }
    } finally { await backend.app.close(); }
    await writeFile(path.join(directory, 'dictation-cases.json'), JSON.stringify({ now, input, decode, native, replay, calls, http }));
  } finally { Date.now = before; }
}
