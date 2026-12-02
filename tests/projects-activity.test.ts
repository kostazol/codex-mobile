import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, writeFile, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { Ajv } from 'ajv';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { DesktopProjects } from '#legacy-bff/codex/projects';
import { projectActivity } from '#legacy-bff/codex/activity';
import { RealCodex, projectTurn } from '#legacy-bff/codex/adapter';
import { bytes, HttpError, page } from '#legacy-bff/domain';
import { LIMITS, type MessageRequest } from '../contracts/types.js';
import { activitySchema, capabilitiesSchema, projectPageSchema } from '../contracts/schemas.js';

const schema = new Ajv();
test('Desktop host migration map joins legacy memberships when native project metadata and thread projectId are empty', async () => {
  const temp = await temporary(), file = path.join(temp.directory, 'state.json');
  const assignments = Object.fromEntries(Array.from({ length: 23 }, (_, i) => [`chat-${i}`, { projectKind: 'local', projectId: 'legacy' }]));
  await writeFile(file, JSON.stringify({ 'local-projects': { legacy: { name: 'Workspace' } }, 'thread-project-assignments': assignments,
    'app-server-project-id-by-legacy-project-id-by-host': { [`local:${temp.directory}`]: { legacy: 'native' }, 'ssh:unrelated': { legacy: 'wrong' } },
    'projectless-thread-ids': ['chat-22'] }));
  const source = new DesktopProjects(async (method) => method === 'project/list'
    ? { data: [{ id: 'native', name: 'Workspace', metadata: {} }, { id: 'wrong', name: 'Other host' }] }
    : { data: Array.from({ length: 24 }, (_, i) => ({ id: `chat-${i}`, name: `Chat ${i}`, updatedAt: 100 - i, projectId: null, cwd: '/same' })) }, file);
  try {
    const pages = []; let cursor: string | undefined;
    do { const next = await source.filtered({ projectId: 'native' }, cursor, []); pages.push(next); cursor = next.nextCursor || undefined; } while (cursor);
    assert.deepEqual(pages.map(p => p.recent.length), [10, 10, 2]);
    assert.equal(new Set(pages.flatMap(p => p.recent.map(t => t.id))).size, 22);
    assert.equal((await source.filtered({ projectId: 'wrong' }, undefined, [])).recent.length, 0);
    const decorated = await source.decorate([{ id: 'chat-1', title: 'Chat', phase: 'unknown', queued: false, project: null, updatedAt: 1 }]);
    assert.equal(decorated[0]!.projectId, 'native');
    assert.deepEqual((await source.filtered({ projectless: true }, undefined, [])).recent.map(t => t.id), ['chat-22']);
  } finally { await temp.close(); }
});
test('project search covers the entire catalog before paging and binds cursors to the query', async () => {
  const temp = await temporary(), file = path.join(temp.directory, 'state.json');
  await writeFile(file, JSON.stringify({ 'local-projects': {}, 'thread-project-assignments': {} }));
  const all = Array.from({ length: 55 }, (_, i) => ({ id: `p-${i}`, name: i < 25 ? `Other ${i}` : `Проект Workspace ${i}` }));
  let reads = 0;
  const source = new DesktopProjects(async method => { assert.equal(method, 'project/list'); reads++; return { data: all }; }, file);
  try {
    const first = await source.projects(undefined, '  WORKspace ');
    assert.equal(first.projects.length, 20); assert.equal(first.projects[0]!.id, 'p-25');
    const second = await source.projects(first.nextCursor!, 'workspace');
    assert.equal(second.projects.length, 10); assert.equal(second.nextCursor, null);
    assert.equal(new Set([...first.projects, ...second.projects].map(p => p.id)).size, 30);
    assert.equal((await source.projects(undefined, 'ПРОЕКТ')).projects.length, 20);
    assert.equal((await source.projects(undefined, 'missing')).projects.length, 0);
    await assert.rejects(source.projects(first.nextCursor!, 'Other'), (e: any) => e.code === 'project_snapshot_expired');
    assert.equal(reads, 1, 'one bounded cached catalog, no chat history scans for search');
  } finally { await temp.close(); }
});
async function temporary() {
  const prefix = path.join(os.tmpdir(), 'mobile-projects-'), directory = await mkdtemp(prefix);
  return { directory, async close() { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}
test('project navigation, projectless and activity are authenticated and independently paged', async () => {
  const temp = await temporary(), adapter = new MockCodex(), backend = await createBff({ adapter, stateDir: temp.directory, adminToken: 'test', maintenance: false });
  try {
    for (const url of ['/v1/projects', '/v1/threads/chat-01/activity']) assert.equal((await backend.app.inject({ url })).statusCode, 401);
    const enrollment = await backend.auth.enrollment();
    const paired = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic', operationId: randomUUID() } })).json();
    const headers = { authorization: `Bearer ${paired.accessToken}` };
    assert.equal(paired.capabilities.projects, true); assert.equal(paired.capabilities.activity, true); assert.equal(paired.capabilities.ownerModeInheritance, true);
    assert.equal(schema.validate(capabilitiesSchema, paired.capabilities), true);
    const { ownerModeInheritance: _newCapability, ...olderCapabilities } = paired.capabilities;
    assert.equal(schema.validate(capabilitiesSchema, olderCapabilities), true, 'older backends may omit owner mode inheritance');
    const catalog = (await backend.app.inject({ url: '/v1/projects', headers })).json();
    assert.equal(schema.validate(projectPageSchema, catalog), true, JSON.stringify(schema.errors)); assert.equal(catalog.projects[0].id, 'project-alpha');
    assert.deepEqual((await backend.app.inject({ url: '/v1/projects?q=BETA', headers })).json().projects.map((p: any) => p.id), ['project-beta']);
    assert.equal((await backend.app.inject({ url: '/v1/projects?q=' + 'x'.repeat(161), headers })).statusCode, 400);
    const first = (await backend.app.inject({ url: '/v1/threads?projectId=project-alpha', headers })).json();
    const second = (await backend.app.inject({ url: '/v1/threads?projectId=project-alpha&cursor=' + encodeURIComponent(first.nextCursor), headers })).json();
    assert.equal(first.recent.length, 10); assert.equal(second.recent.length, 7); assert.equal(second.nextCursor, null);
    assert.equal(new Set([...first.recent, ...second.recent].map(t => t.id)).size, 17);
    assert.ok([...first.recent, ...second.recent].every(t => t.projectId === 'project-alpha'));
    const projectless = (await backend.app.inject({ url: '/v1/threads?projectless=true', headers })).json(); assert.deepEqual(projectless.recent.map((t: any) => t.id), ['chat-25']);
    assert.equal((await backend.app.inject({ url: '/v1/threads?projectId=project-alpha&projectless=true', headers })).statusCode, 400);
    assert.equal(adapter.historyCalls.length, 0);
    const activity = await backend.app.inject({ url: '/v1/threads/chat-01/activity', headers });
    assert.equal(schema.validate(activitySchema, activity.json()), true, JSON.stringify(schema.errors)); assert.equal(activity.json().phase, 'running');
    assert.equal((await backend.app.inject({ url: '/v1/threads/chat-01/activity', headers: { ...headers, 'if-none-match': activity.headers.etag! } })).statusCode, 304);
    const history = (await backend.app.inject({ url: '/v1/threads/chat-01/turns', headers })).json();
    assert.equal(history.turns.at(-1).activity[0].id, activity.json().items[0].id);
    const failed = (await backend.app.inject({ url: '/v1/threads/chat-03/activity', headers })).json(); assert.ok(failed.items.some((item: any) => item.status === 'failed'));
    const payload = { operationId: randomUUID(), text: 'Synthetic', model: null, effort: null, pluginIds: [], attachmentIds: [] };
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers, payload })).statusCode, 200);
    assert.ok(!Object.hasOwn(adapter.sent[0]!.input, 'mode'));
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers, payload: { ...payload, mode: 'default' } })).statusCode, 409);
    assert.equal((await backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers, payload: { ...payload, operationId: randomUUID(), mode: null } })).statusCode, 400);
  } finally { await backend.app.close(); await temp.close(); }
});

test('Desktop projects join explicit membership, never cwd, and retain cursor snapshots across refresh', async () => {
  const temp = await temporary(); let now = 100, reads = 0;
  const assignments = Object.fromEntries(Array.from({ length: 15 }, (_, i) => [`t${i}`, { projectKind: 'local', projectId: 'legacy-alpha' }]));
  const file = path.join(temp.directory, 'state.json');
  await writeFile(file, JSON.stringify({ 'local-projects': { 'legacy-alpha': { name: 'Alpha', rootPaths: ['/same/path'] } }, 'thread-project-assignments': assignments, 'projectless-thread-ids': ['t15'] }));
  let rows = Array.from({ length: 17 }, (_, i) => ({ id: `t${i}`, name: `Chat ${i}`, updatedAt: 100 - i, projectId: null, cwd: '/same/path' }));
  const source = new DesktopProjects(async (method, params) => {
    if (method === 'project/list') return { data: [{ id: 'native-alpha', name: 'Alpha', metadata: { 'codex.localProjectId': 'legacy-alpha' } }], nextCursor: null };
    assert.equal(method, 'thread/list'); assert.equal(params.archived, false); assert.equal(params.useStateDbOnly, true); assert.equal(params.limit, 100); reads++;
    return { data: rows, nextCursor: null };
  }, file, () => now);
  try {
    assert.equal((await source.projects()).projects[0]!.id, 'native-alpha');
    const first = await source.filtered({ projectId: 'native-alpha' }, undefined, []); assert.equal(first.recent.length, 10);
    const unknown = await source.decorate([{ id: 't16', title: 'Unknown membership', phase: 'idle', project: null, queued: false, updatedAt: 1 }], [rows[16]!]); assert.equal(unknown[0]!.projectId, null);
    const noProject = await source.filtered({ projectless: true }, undefined, []); assert.deepEqual(noProject.recent.map(t => t.id), ['t15']); assert.equal(reads, 1);
    now += 31000; rows = rows.map(row => ({ ...row, updatedAt: 200 - row.updatedAt }));
    await source.filtered({ projectId: 'native-alpha' }, undefined, []); assert.equal(reads, 2);
    const second = await source.filtered({ projectId: 'native-alpha' }, first.nextCursor!, []);
    assert.deepEqual(second.recent.map(t => t.id), ['t10', 't11', 't12', 't13', 't14']);
    assert.equal(new Set([...first.recent, ...second.recent].map(t => t.id)).size, 15);
    await assert.rejects(source.filtered({ projectless: true }, first.nextCursor!, []), (e: any) => e.code === 'project_snapshot_expired');
    now += 301000; await assert.rejects(source.filtered({ projectId: 'native-alpha' }, first.nextCursor!, []), (e: any) => e.code === 'project_snapshot_expired');
  } finally { await temp.close(); }
});

test('project metadata budget fails explicitly without a partial result or history reads', async () => {
  const temp = await temporary(), file = path.join(temp.directory, 'state.json'); let metadataReads = 0;
  await writeFile(file, JSON.stringify({ 'local-projects': {}, 'thread-project-assignments': {}, 'projectless-thread-ids': [] }));
  const source = new DesktopProjects(async (method) => {
    if (method === 'project/list') return { data: [{ id: 'alpha', name: 'Alpha', metadata: {} }] };
    assert.equal(method, 'thread/list'); metadataReads++;
    return { data: Array.from({ length: 100 }, (_, i) => ({ id: `${metadataReads}-${i}` })), nextCursor: `page-${metadataReads}` };
  }, file);
  try {
    await assert.rejects(source.filtered({ projectId: 'alpha' }, undefined, []), (e: any) => e.code === 'project_metadata_incomplete'); assert.equal(metadataReads, 10);
    await assert.rejects(source.filtered({ projectId: 'alpha' }, undefined, []), (e: any) => e.code === 'project_metadata_incomplete'); assert.equal(metadataReads, 10);
  }
  finally { await temp.close(); }
});

test('activity projects only published summaries and allowlisted tool fields within history budgets', () => {
  const native = [
    { id: 'r1', type: 'reasoning', summary: ['Published summary'], content: ['RAW_REASONING_MUST_NOT_LEAVE'] },
    { id: 'm1', type: 'mcpToolCall', server: 'synthetic', tool: 'inspect', status: 'failed', arguments: { password: 'PRIVATE_ARGUMENT' }, result: { text: 'PRIVATE_RESULT' } },
    { id: 'c1', type: 'commandExecution', command: 'x'.repeat(10000), status: 'inProgress', aggregatedOutput: 'PRIVATE_OUTPUT' },
    { id: 'empty', type: 'reasoning', content: ['PRIVATE_EMPTY_SUMMARY'] },
  ];
  const activity = projectActivity(native); assert.equal(activity.items.length, 3); assert.equal(activity.items[0]!.text, 'Published summary'); assert.equal(activity.items[1]!.status, 'failed');
  for (const forbidden of ['RAW_REASONING', 'PRIVATE_ARGUMENT', 'PRIVATE_RESULT', 'PRIVATE_OUTPUT', 'PRIVATE_EMPTY_SUMMARY']) assert.ok(!JSON.stringify(activity).includes(forbidden));
  assert.equal(Buffer.byteLength(activity.items[2]!.text), 2048); assert.equal(activity.truncated, true);
  const turns = Array.from({ length: 10 }, (_, i) => projectTurn({ id: `t${i}`, status: 'completed', items: [...Array.from({ length: 4 }, (_, j) => ({ id: `m${j}`, type: 'agentMessage', text: 'a'.repeat(5000) })), ...Array.from({ length: 25 }, (_, j) => ({ id: `r${j}`, type: 'reasoning', summary: ['b'.repeat(6000)] }))] }));
  assert.ok(bytes(page('synthetic', turns, null)) <= LIMITS.historyBytes); assert.equal(turns[0]!.activityTruncated, true); assert.equal(turns[0]!.activity?.length, 2);
  assert.equal(page('synthetic', [{ id: 'only-activity', status: 'completed', startedAt: null, messages: [], truncated: false, activity: [], activityTruncated: true }], null).truncated, true);
});

test('live activity uses bounded read pages in chronological order and new sends inherit owner mode', async () => {
  const adapter = new RealCodex('unused-test-executable'), reads: string[] = [], commands: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.observed = () => [{ id: 'synthetic', title: 'Synthetic', updatedAt: 1, phase: 'running', queued: false, project: null }];
  adapter.status.ownerSettings = async () => ({ owner: 'owner', settings: { model: 'example', reasoningEffort: 'medium', resumeState: 'resumed' }, mode: 'plan', activeTurnId: 'turn' });
  adapter.status.command = async (_owner, _method, params) => { commands.push(params); };
  adapter.rpc.request = async (method, params: any = {}) => {
    if (method === 'thread/read') return { thread: { id: params.threadId } };
    reads.push(method);
    if (method === 'account/read') return { account: { id: 'test', type: 'chatgpt' } };
    if (method === 'thread/turns/list') { assert.equal(params.limit, 1); return { data: [{ id: 'turn', status: 'interrupted' }] }; }
    if (method === 'thread/items/list') { assert.equal(params.limit, 20); assert.equal(params.sortDirection, 'desc'); return { data: [{ id: 'new', type: 'commandExecution', command: 'synthetic', status: 'inProgress' }, { id: 'old', type: 'reasoning', summary: ['Published'], content: ['PRIVATE'] }], nextCursor: 'older' }; }
    if (method === 'model/list') return { data: [{ model: 'example', supportedReasoningEfforts: [{ reasoningEffort: 'medium' }] }] };
    if (method === 'plugin/installed') return { marketplaces: [] };
    throw new Error('Unexpected read');
  };
  try {
    const result = await adapter.activity('synthetic'); assert.deepEqual(result.items.map(i => i.id), ['old', 'new']); assert.equal(result.phase, 'running'); assert.equal(result.truncated, true); assert.ok(!JSON.stringify(result).includes('PRIVATE'));
    await adapter.activity('synthetic'); assert.equal(reads.filter(m => m === 'thread/items/list').length, 1);
    const input: MessageRequest = { operationId: randomUUID(), text: 'Synthetic', model: null, effort: null, pluginIds: [], attachmentIds: [] };
    await adapter.send('synthetic', input, []); assert.ok(!Object.hasOwn(commands[0].turnStart.request, 'collaborationMode')); assert.equal(commands[0].turnStart.context.inheritThreadSettings, true);
    await adapter.send('synthetic', { ...input, operationId: randomUUID(), mode: 'default' }, []); assert.equal(commands[1].turnStart.request.collaborationMode.mode, 'default');
    assert.ok(reads.every(method => !['thread/start', 'thread/resume'].includes(method)));
  } finally { await adapter.close(); }
});

test('native sleep activity preserves duration and uses source timestamps with owner phase', async () => {
  const adapter = new RealCodex('unused-test-executable');
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.observed = () => [{ id: 'synthetic', title: 'Synthetic', updatedAt: 1, phase: 'running', queued: false, project: null }];
  adapter.rpc.request = async (method) => {
    if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: 'interrupted' }] };
    assert.equal(method, 'thread/items/list');
    return { data: [{ item: { id: 'sleep-active', type: 'sleep', durationMs: 15000 }, startedAtMs: 2000, completedAtMs: null },
      { item: { id: 'sleep-done', type: 'sleep', durationMs: 1000 }, startedAtMs: 1, completedAtMs: 1001 }] };
  };
  try {
    const result = await adapter.activity('synthetic');
    assert.deepEqual(result.items.map(item => ({ id: item.id, title: item.title, text: item.text, status: item.status })), [
      { id: 'sleep-done', title: 'Clock', text: 'Waiting 1000 ms', status: 'completed' },
      { id: 'sleep-active', title: 'Clock', text: 'Waiting 15000 ms', status: 'running' },
    ]);
    const unknown = projectActivity([{ id: 'sleep-unknown', type: 'sleep', durationMs: -1 }]).items[0]!;
    assert.equal(unknown.status, 'unknown'); assert.equal(unknown.text, 'Waiting');
    const interrupted = projectActivity([{ item: { id: 'sleep-interrupted', type: 'sleep', durationMs: 10 }, startedAtMs: 1 }], 20, 'interrupted').items[0]!;
    assert.equal(interrupted.status, 'unknown');
  } finally { await adapter.close(); }
});

test('conditional project and activity replies revalidate account after a held source read', async () => {
  for (const kind of ['projects', 'activity'] as const) {
    const temp = await temporary(), adapter = new MockCodex(), backend = await createBff({ adapter, stateDir: temp.directory, adminToken: 'test', maintenance: false });
    let release!: () => void;
    try {
      const enrollment = await backend.auth.enrollment();
      const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
      const headers = { authorization: `Bearer ${session.accessToken}` }, url = kind === 'projects' ? '/v1/projects' : '/v1/threads/chat-01/activity';
      const first = await backend.app.inject({ url, headers }); assert.equal(first.statusCode, 200);
      let began!: () => void;
      const entered = new Promise<void>(resolve => { began = resolve; }), held = new Promise<void>(resolve => { release = resolve; });
      if (kind === 'projects') {
        const source = adapter.projects.bind(adapter);
        adapter.projects = async cursor => { const result = await source(cursor); began(); await held; return result; };
      } else {
        const source = adapter.activity.bind(adapter);
        adapter.activity = async id => { const result = await source(id); began(); await held; return result; };
      }
      const pending = backend.app.inject({ url, headers: { ...headers, 'if-none-match': first.headers.etag! } }).then(response => response);
      await entered; adapter.epoch = 'another-synthetic-account'; release();
      assert.equal((await pending).statusCode, 409, `${kind} must not mark old-account content current with a 304`);
    } finally { release?.(); await backend.app.close(); await temp.close(); }
  }
});

test('malformed saved membership fails unavailable rather than claiming an empty project', async () => {
  const temp = await temporary(), file = path.join(temp.directory, 'state.json');
  const valid = { 'local-projects': {}, 'thread-project-assignments': {}, 'projectless-thread-ids': [] };
  const request = async () => ({ data: [{ id: 'alpha', name: 'Alpha', metadata: {} }], nextCursor: null });
  try {
    for (const override of [
      { 'local-projects': [] }, { 'thread-project-assignments': [] }, { 'thread-project-assignments': 'broken' },
      { 'thread-project-assignments': { synthetic: null } }, { 'thread-project-assignments': { synthetic: { projectKind: 'local' } } },
      { 'projectless-thread-ids': [42] },
      { 'app-server-project-id-by-legacy-project-id-by-host': [] },
      { 'app-server-project-id-by-legacy-project-id-by-host': { [`local:${temp.directory}`]: [] } },
      { 'app-server-project-id-by-legacy-project-id-by-host': { [`local:${temp.directory}`]: { legacy: null } } },
    ]) {
      await writeFile(file, JSON.stringify({ ...valid, ...override }));
      await assert.rejects(new DesktopProjects(request, file).projects(), (error: any) => error.code === 'projects_unavailable');
    }
    await writeFile(file, JSON.stringify({ ...valid, 'thread-project-assignments': { synthetic: { projectKind: 'remote', projectId: 'other' } } }));
    assert.equal((await new DesktopProjects(request, file).projects()).projects.length, 1);
  } finally { await temp.close(); }
});

test('history budgets count JSON escaping and discard older activity before any messages', () => {
  const turns = Array.from({ length: 10 }, (_, i) => projectTurn({ id: `t${i}`, status: 'completed', items: [
    ...Array.from({ length: 4 }, (_, j) => ({ id: `m${j}`, type: 'agentMessage', text: '"a'.repeat(1024) })),
    ...Array.from({ length: 2 }, (_, j) => ({ id: `r${j}`, type: 'reasoning', summary: ['b'.repeat(1024)] })),
  ] }));
  const withoutActivity = turns.map(turn => ({ ...turn, activity: [] }));
  assert.ok(bytes(page('synthetic', withoutActivity, null)) <= LIMITS.historyBytes, 'existing messages fit without the activity addition');
  const result = page('synthetic', turns, 'older');
  assert.ok(bytes(result) <= LIMITS.historyBytes, 'projected activity must not make readable messages exceed the page budget');
  assert.equal(result.turns.length, 10); assert.equal(result.nextCursor, 'older');
  assert.deepEqual(result.turns.map(turn => turn.messages), turns.map(turn => turn.messages));
  assert.equal(result.turns[0]!.activity?.length, 0); assert.equal(result.turns[0]!.activityTruncated, true);
  assert.ok(result.turns.at(-1)!.activity!.length > 0); assert.equal(result.truncated, true);
  assert.equal(turns[0]!.activity!.length, 2, 'budgeting does not mutate the source projection');
});
