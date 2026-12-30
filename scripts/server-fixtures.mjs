import { compileTooling, prepareLegacyReference } from './legacy-reference.mjs';
import { createHash } from 'node:crypto';
import { mkdir, writeFile, readFile } from 'node:fs/promises';
import path from 'node:path';
import { root, run } from './bootstrap.mjs';
import assert from 'node:assert/strict';
import { createLegacyFixtureDirectory } from './server-fixture-storage.mjs';
export { removeSuccessfulLegacyReceiptFixtures } from './server-fixture-storage.mjs';

// Synthetic compatibility vectors produced by the actual legacy JSON engine.
// No production state, user transcripts or credentials belong in these fixtures.
export async function writeLegacyJsonFixtures() {
  const inputs = ['null', 'true', 'false', '-0', '1e999', '9007199254740993', '1e-6', '1e-7', '1e20', '1e21', '5e-324', '1.7976931348623157e308',
    '{"b":1,"2":1,"01":4,"1":0,"b":3,"4294967295":7,"4294967294":8}',
    '"\\ud800"', '"\\udfff"', '"\\ud800\\udc00"', '{"\\ud800":1}',
    JSON.stringify('Русский 🌍 <>& \\ " \n\t\r\b\f\u0000\u001f\u2028\u2029'),
    '{"scope":"host:fixture-device","operationId":"00000000-0000-4000-8000-000000000001"}'];
  let seed = 0x123456789abcdefn;
  for (let index = 0; index < 4096; index++) {
    seed ^= seed << 13n; seed ^= seed >> 7n; seed ^= seed << 17n; seed = BigInt.asUintN(64, seed);
    const bytes = Buffer.alloc(8); bytes.writeBigUInt64LE(seed);
    const number = bytes.readDoubleLE(); if (Number.isFinite(number)) inputs.push(String(number));
  }
  const rows = inputs.map(input => { const stringified = JSON.stringify(JSON.parse(input)); return { input, stringified, revision: createHash('sha256').update(stringified).digest('hex').slice(0, 24) }; });
  const folder = path.join(root, 'server/CodexMobile.Tests/Fixtures'); await mkdir(folder, { recursive: true });
  await writeFile(path.join(folder, 'legacy-json.json'), JSON.stringify(rows, null, 2) + '\n');
  return rows.length;
}

const operation = (prefix, index) => `${prefix}0000000-0000-4000-8000-${index.toString(16).padStart(12, '0')}`;
const actions = ['send', 'steer', 'stop', 'answer', 'queue', 'settings', 'create', 'retry_turn'];
const destination = index => ({ id: 'fixture-child-' + index, title: 'Синтетический чат ' + index, updatedAt: 1700000000000 + index, phase: 'idle', queued: false, project: null,
  ...(index % 3 === 0 ? { projectId: null } : index % 3 === 1 ? { projectId: 'fixture-project' } : {}) });

// Keep the full oracle's generator order. A named class may use several
// families, including fixture readers shared with another test class.
const receiptFixtureFamilies = [
  { name: 'account', classes: ['AccountCompatibilityTests'], generate: writeLegacyAccountFixtures },
  { name: 'ipc', classes: ['DesktopFrameTests'], generate: async directory => (await import('./server-ipc-fixtures.mjs')).writeLegacyIpcFixtures(directory) },
  { name: 'status', classes: ['DesktopStatusProjectionTests'], generate: async directory => (await import('./server-status-fixtures.mjs')).writeLegacyStatusFixtures(directory) },
  { name: 'owner', classes: ['DesktopOwnerCommandsTests'], generate: async directory => (await import('./server-owner-fixtures.mjs')).writeLegacyOwnerFixtures(directory) },
  { name: 'usage', classes: ['NativeSourceTests'], generate: async directory => (await import('./server-usage-fixtures.mjs')).writeLegacyUsageFixtures(directory) },
  { name: 'catalog', classes: ['NativeCatalogTests'], generate: async directory => (await import('./server-catalog-fixtures.mjs')).writeLegacyCatalogFixtures(directory) },
  { name: 'subagent', classes: ['NativeSubagentTests'], generate: async directory => (await import('./server-subagent-fixtures.mjs')).writeLegacySubagentFixtures(directory) },
  { name: 'history', classes: ['HistoryProjectionTests'], generate: async directory => (await import('./server-history-fixtures.mjs')).writeLegacyHistoryFixtures(directory) },
  { name: 'timeline', classes: ['TimelineProjectionTests'], generate: async directory => (await import('./server-timeline-fixtures.mjs')).writeLegacyTimelineFixtures(directory) },
  { name: 'native-events', classes: ['NativeTimelineTests'], generate: async directory => (await import('./server-native-events-fixtures.mjs')).writeLegacyNativeEventsFixtures(directory) },
  { name: 'native-history', classes: ['NativeHistoryTests'], generate: async directory => (await import('./server-native-history-fixtures.mjs')).writeLegacyNativeHistoryFixtures(directory) },
  { name: 'lazy-projection', classes: ['LazyGroupProjectionTests'], generate: async directory => (await import('./server-lazy-projection-fixtures.mjs')).writeLegacyLazyProjectionFixtures(directory) },
  {
    name: 'lazy-index',
    classes: ['LazyHistoryIndexTests', 'BackgroundHistoryTests'],
    generate: async directory => (await import('./server-lazy-index-fixtures.mjs')).writeLegacyLazyIndexFixtures(directory),
  },
  { name: 'observation', classes: ['NativeObservationTests', 'ObservationHttpTests'], generate: async directory => (await import('./server-observation-fixtures.mjs')).writeLegacyObservationFixtures(directory) },
  { name: 'retry', classes: ['NativeTurnRetryTests', 'TurnRetryTests'], generate: async directory => (await import('./server-retry-fixtures.mjs')).writeLegacyRetryFixtures(directory) },
  { name: 'answer', classes: ['NativeQuestionAnswerTests', 'QuestionAnswerTests', 'QuestionAnswerIpcTests'], generate: async directory => (await import('./server-answer-fixtures.mjs')).writeLegacyAnswerFixtures(directory) },
  { name: 'composer', classes: ['NativeComposerTests'], generate: async directory => (await import('./server-composer-fixtures.mjs')).writeLegacyComposerFixtures(directory) },
  { name: 'composer-control', classes: ['NativeComposerControlTests', 'ComposerControlHttpTests'], generate: async directory => (await import('./server-composer-control-fixtures.mjs')).writeLegacyComposerControlFixtures(directory) },
  { name: 'queue-claim', classes: ['QueueClaimTests'], generate: async directory => (await import('./server-queue-claim-fixtures.mjs')).writeLegacyQueueClaimFixtures(directory) },
  { name: 'native-queue', classes: ['NativeQueueTests'], generate: async directory => (await import('./server-native-queue-fixtures.mjs')).writeLegacyNativeQueueFixtures(directory) },
  {
    name: 'queue-command',
    classes: ['NativeQueueCommandTests', 'NativeChatHttpTests', 'PushObserverTests', 'StorageLifetimeTests',
      'NativeQueueImageTests', 'PcQueueNativeTests', 'StorageNativeTests'],
    generate: async directory => (await import('./server-queue-command-fixtures.mjs')).writeLegacyQueueCommandFixtures(directory),
  },
  { name: 'core-queue', classes: ['CoreQueueCompatibilityTests'], generate: async directory => (await import('./server-core-queue-fixtures.mjs')).writeLegacyCoreQueueFixtures(directory) },
  { name: 'chat-api', classes: ['ChatHttpTests'], generate: async directory => (await import('./server-chat-api-fixtures.mjs')).writeLegacyChatApiFixtures(directory) },
  { name: 'goal', classes: ['GoalTests'], generate: async directory => (await import('./server-goal-fixtures.mjs')).writeLegacyGoalFixtures(directory) },
  {
    name: 'lifecycle',
    classes: ['ChatLifecycleTests', 'DesktopProjectCreationTests'],
    generate: async directory => (await import('./server-lifecycle-fixtures.mjs')).writeLegacyLifecycleFixtures(directory),
  },
  { name: 'pc-queue', classes: ['PcQueueTests'], generate: async directory => (await import('./server-pc-queue-fixtures.mjs')).writeLegacyPcQueueFixtures(directory) },
  { name: 'storage', classes: ['StorageTests', 'DiagnosticsTests', 'StateBackupTests'], generate: async directory => (await import('./server-storage-fixtures.mjs')).writeLegacyStorageFixtures(directory) },
  { name: 'auth', classes: ['HostAuthorizationConformanceTests'], generate: async directory => (await import('./server-auth-fixtures.mjs')).writeLegacyAuthFixtures(directory) },
  {
    name: 'message',
    classes: ['ChatHttpTests', 'NativeMessageTests', 'NativeThreadTitleTests'],
    generate: async directory => (await import('./server-message-fixtures.mjs')).writeLegacyMessageFixtures(directory),
  },
  { name: 'media', classes: ['HistoricalMediaTests'], generate: async directory => (await import('./server-media-fixtures.mjs')).writeLegacyMediaFixtures(directory) },
  { name: 'upload', classes: ['AttachmentStoreTests'], generate: async directory => (await import('./server-upload-fixtures.mjs')).writeLegacyUploadFixtures(directory) },
  { name: 'attachment-api', classes: ['AttachmentApiTests', 'DictationTests'], generate: async directory => (await import('./server-attachment-api-fixtures.mjs')).writeLegacyAttachmentApiFixtures(directory) },
  {
    name: 'push-relay',
    classes: ['PushRelayTests'],
    workspaceTooling: true,
    generate: async directory => (await import('./server-push-fixtures.mjs')).writeLegacyPushFixtures(directory),
  },
  {
    name: 'push-bridge',
    classes: ['PushBridgeTests'],
    workspaceTooling: true,
    generate: async directory => (await import('./server-push-fixtures.mjs')).writeLegacyPushBridgeFixtures(directory),
  },
  { name: 'push-observer', classes: ['PushObserverTests'], generate: async directory => (await import('./server-push-fixtures.mjs')).writeLegacyPushObserverFixtures(directory) },
];

const reviewedClasses = new Set([
  // The scheduler tests use an isolated Desktop database and synthetic Bridge state.
  'DesktopAutomationStoreTests', 'ManualAutomationRunsTests', 'ScheduledTaskTests',
  'AccountSourceTests', 'AuthorizationTests', 'CitationAttachmentTests', 'CodexHookCommandTests', 'CommandJournalTests', 'CompleteHistoryMessageTests',
  'DesktopActivityProjectionTests', 'DesktopApplicationTests', 'DesktopComposerSettingsTests', 'DesktopHookEndpointTests', 'DesktopIpcTests', 'DesktopProjectIdentityTests', 'DesktopProjectMembershipTests',
  'DesktopProjectToolsTests', 'DesktopPushVerificationTests', 'DesktopSubscriptionsTests', 'DiagnosticChatTests', 'ChatArchiveTests', 'NativeChatArchiveTests', 'HistoricalAttachmentApiTests',
  'HttpIsolationTests', 'HttpSourceAdmissionTests', 'HttpTests', 'LazyHistoryHttpTests',
  'LegacyJsonTests', 'LifecycleBoundaryTests', 'ManagedCodexExecutableTests', 'NativeDaemonTests', 'NativeEditMessageHttpTests', 'NewComposerHttpTests',
  'NativeCompatibilityErrorContractTests', 'NativeCompatibilityJournalTests', 'NativeDesktopCompatibilityHttpTests',
  'NativeDesktopCompatibilityTests', 'NativeDesktopQueueAdmissionTests', 'NativeItemPagingTests', 'NativeMessageHttpTests', 'NativePushReaderTests',
  'NativeQueueWriterTests', 'NativeRpcTests', 'NativeRpcUserInputTests', 'NativeSessionHandoffTests', 'NativeTitleGenerationTests',
  'PersistenceTests', 'ProjectlessCreationTests', 'PushConfirmationSettlementTests', 'PushDiagnosticsTests',
  // These classes create their own HTTP, SQLite, Codex or Desktop test state.
  'DesktopSavedSpeedTests', 'NativeComposerPredictionHttpTests', 'NativeSpeedWriterTests',
  'ProjectCacheTests', 'PushClientConfigurationTests', 'SharedDesktopSpeedTests',
  'SqliteProjectCacheTests', 'SqliteThreadCatalogTests', 'ThreadCatalogTests',
  'QueueClaimFairnessTests', 'RenameEffectSettlementTests', 'SharedNativeQuestionRouteTests', 'SourceLifecycleTests', 'VisualizationAttachmentTests',
  'AttachmentHttpBoundaryTests', 'BranchJournalTests', 'ChatAdmissionTests', 'ChatDeliveryHttpTests',
  'CoreQueueLifetimeTests', 'DesktopThreadAvailabilityTests', 'JsonLineTransportTests', 'LocalCodexLbRpcTests',
  'MobileIngressTests', 'NativeMessageAdmissionTests', 'NativeMessageWriterTests', 'NativePersistentConfirmationTests',
  'NativeRpcPartialWriteTests', 'NativeRpcRetirementTests', 'ReceiptArchiveTests', 'RelayIngressTests',
  'ServerLifetimeTests', 'ThreadWorkingDirectoryTests', 'TurnRetryIpcTests',
  ...receiptFixtureFamilies.flatMap(family => family.classes ?? []),
]);

// Receipt compatibility consumes the full journal corpus and produces reverse
// fixtures; a named selection must still generate it in its original order.
const fullCorpusClasses = new Set(['ReceiptCompatibilityTests']);

export function unclassifiedLegacyFixtureClasses(classes) {
  return [...new Set(classes.filter(name => name !== '*' && !reviewedClasses.has(name) && !fullCorpusClasses.has(name)))].sort();
}

export function selectedLegacyReceiptFixtureFamilies(classes) {
  if (!classes?.length || classes.some(name => !reviewedClasses.has(name))) return null;
  return receiptFixtureFamilies.filter(family => family.classes?.some(name => classes.includes(name))).map(family => family.name);
}

// A corpus must describe durable oracle outcomes, not a one-off failure of the
// machine collecting it. Preserve that failed corpus and start afresh; never
// repair its expected rows or retry individual mutations in the same state.
export class LegacyFixtureGenerationError extends Error {
  constructor(message, diagnostic) { super(message); this.diagnostic = diagnostic; }
}

const diagnosticName = value => path.posix.basename(String(value).replaceAll('\\', '/')).slice(0, 160);
export function legacyFixtureErrorDiagnostic(error) {
  let message = String(error?.message ?? error);
  for (const field of ['path', 'dest']) if (typeof error?.[field] === 'string') message = message.split(error[field]).join(diagnosticName(error[field]));
  return { name: String(error?.name ?? 'Error').slice(0, 80), message: message.slice(0, 512),
    ...Object.fromEntries(['code', 'syscall'].filter(field => typeof error?.[field] === 'string').map(field => [field, error[field].slice(0, 100)])),
    ...Object.fromEntries(['path', 'dest'].filter(field => typeof error?.[field] === 'string').map(field => [field, diagnosticName(error[field])])) };
}

export function assertLegacyJournalFailure(kind, index, error, storageErrors = []) {
  const scripted = kind === 'commands'
    ? index % 37 !== 0 && index % 41 === 0 && error.status === 422 && error.code === 'command_rejected' && error.message === 'Synthetic confirmed refusal.'
    : kind === 'branches' && index % 47 === 0 && error.status === 409 && error.code === 'branch_unavailable' && error.message === 'Synthetic pre-dispatch branch refusal.';
  if (scripted) return;
  const diagnostic = { family: 'journals', kind, index, error: legacyFixtureErrorDiagnostic(error), storageErrors: storageErrors.slice(-8) };
  if (error.status === 503 && error.code === (kind === 'commands' ? 'operation_storage_unavailable' : 'branch_storage_unavailable'))
    throw new LegacyFixtureGenerationError(`Unexpected ${error.code} while collecting ${kind}[${index}].`, diagnostic);
  throw Object.assign(Error(`Unexpected oracle refusal while collecting ${kind}[${index}].`, { cause: error }), { diagnostic });
}

export function assertLegacyPushHttpResponse(configured, index, action, status, body, errors = []) {
  if (status < 500 || !configured && status === 501 && body?.error === 'push_unconfigured') return;
  const diagnostic = { family: 'push-http', configured, index, route: action.route ?? '', bytes: action.bytes ?? null,
    status, code: body?.error, errors: errors.slice(-8) };
  if ([500, 503, 507].includes(status))
    throw new LegacyFixtureGenerationError(`Unexpected Push HTTP ${status} while collecting step ${index}.`, diagnostic);
  throw Object.assign(Error(`Unexpected Push HTTP ${status} while collecting step ${index}.`), { diagnostic });
}

export async function retryLegacyFixtureGeneration({ createDirectory, generate, retainFailure, onRetry = () => {} }) {
  const maximumAttempts = 3;
  for (let attempt = 1; attempt <= maximumAttempts; attempt++) {
    const directory = await createDirectory();
    try { await generate(directory); return directory; }
    catch (error) {
      // The pinned oracle reports a failed private authorization write as an
      // exact 503. Retain the failed corpus before collecting a fresh one.
      const retryable = error instanceof LegacyFixtureGenerationError ||
        (error?.status === 503 && error.code === 'auth_storage_unavailable');
      const report = { schema: 1, attempt, maximumAttempts, retryable, directory,
        error: legacyFixtureErrorDiagnostic(error), ...(error?.diagnostic ? { diagnostic: error.diagnostic } : {}) };
      // A failed diagnostic write must stop, rather than losing evidence and
      // quietly trying another corpus.
      await retainFailure(directory, report);
      if (!retryable) throw error;
      if (attempt === maximumAttempts)
        throw Error(`Legacy fixture generation failed after ${maximumAttempts} attempts; retained corpus: ${directory}`, { cause: error });
      onRetry(report);
    }
  }
}

export async function prepareLegacyReceiptFixtures({ compile = true, classes } = {}) {
  const selected = selectedLegacyReceiptFixtureFamilies(classes);
  const families = selected === null ? receiptFixtureFamilies : receiptFixtureFamilies.filter(family => selected.includes(family.name));
  if (compile) {
    if (selected === null || families.some(family => family.workspaceTooling)) await compileTooling();
    else if (families.length) await prepareLegacyReference();
  }
  return retryLegacyFixtureGeneration({
    // A class without oracle inputs can still emit reverse-reader evidence.
    createDirectory: () => createLegacyFixtureDirectory(root),
    generate: async directory => {
      if (selected === null) await writeLegacyJournalFixtures(directory);
      for (const family of families) await family.generate(directory);
    },
    retainFailure: async (directory, report) => {
      await writeFile(path.join(directory, 'fixture-generation-failure.json'), JSON.stringify(report, null, 2) + '\n', { mode: 0o600, flag: 'wx' });
      await writeFile(path.join(directory, '.retain'), 'Failed fixture generation; see fixture-generation-failure.json.\n', { mode: 0o600, flag: 'wx' });
      console.warn(`Rejected legacy fixture corpus ${directory}: ${report.error.message} (attempt ${report.attempt}/3); diagnostics retained.`);
    },
    onRetry: report => console.warn(`Retrying complete legacy fixture generation in a fresh corpus after attempt ${report.attempt}/3.`),
  });
}

async function writeLegacyJournalFixtures(directory) {
  const { CommandJournal } = await import('../dist/legacy/services/bff/composer.js');
  const { BranchJournal } = await import('../dist/legacy/services/bff/branch.js');
  const { HttpError } = await import('../dist/legacy/services/bff/domain.js');
  const { writePrivateFile } = await import('../dist/legacy/services/bff/private-file.js');
  const legacy = path.join(directory, 'legacy'); await mkdir(legacy, { recursive: true, mode: 0o700 });
  const storageErrors = [];
  const write = async (file, text) => {
    try { await writePrivateFile(file, text); }
    catch (error) {
      storageErrors.push({ file: diagnosticName(file), error: legacyFixtureErrorDiagnostic(error) });
      if (storageErrors.length > 8) storageErrors.shift();
      throw error;
    }
  };
  const commands = new CommandJournal(legacy, write), branches = new BranchJournal(legacy, write);
  const manifest = { scope: 'fixture-host:fixture-phone', epoch: 'fixture-account', sourceId: 'fixture-source-thread', commands: [], branches: [] };
  try {
    for (let index = 0; index < 280; index++) {
      const id = operation('0', index), action = actions[index % actions.length];
      const payload = { kind: action, epoch: manifest.epoch, thread: manifest.sourceId, request: { operationId: id, text: 'Синтетический запрос 🌍 ' + index, model: null, amount: index % 2 ? 1e-7 : 1e20, attachmentIds: [] } };
      const row = { operationId: id, action, payload };
      try {
        row.result = await commands.execute(manifest.scope, id, payload, action, async () => {
          if (index % 37 === 0) throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement.');
          if (index % 41 === 0) throw new HttpError(422, 'command_rejected', 'Synthetic confirmed refusal.');
          return action === 'create' ? { action, thread: destination(index) } : action;
        });
      } catch (error) {
        if (!(error instanceof HttpError)) throw error;
        assertLegacyJournalFailure('commands', index, error, storageErrors);
        row.failure = { status: error.status, code: error.code, message: error.message, retryable: error.retryable };
      }
      manifest.commands.push(row);
      const request = index % 2 ? { turnId: 'fixture-turn', messageId: 'fixture-message', operationId: operation('1', index) }
        : { operationId: operation('1', index), messageId: 'fixture-message', turnId: 'fixture-turn' };
      const branch = { request };
      try {
        branch.result = await branches.execute(manifest.scope, manifest.epoch, manifest.sourceId, request, async hooks => {
          if (index % 47 === 0) throw new HttpError(409, 'branch_unavailable', 'Synthetic pre-dispatch branch refusal.');
          await hooks.dispatch();
          if (index % 43 === 0) throw Error('Synthetic lost destination acknowledgement.');
          const thread = destination(index); await hooks.created(thread);
          if (index % 53 === 0) throw Error('Synthetic context confirmation outage.');
          return thread;
        });
      } catch (error) {
        if (!(error instanceof HttpError)) throw error;
        assertLegacyJournalFailure('branches', index, error, storageErrors);
        branch.failure = { status: error.status, code: error.code, message: error.message };
      }
      manifest.branches.push(branch);
    }
  } finally { await commands.close(); await branches.close(); }
  await writeFile(path.join(directory, 'cases.json'), JSON.stringify(manifest));
}

async function writeLegacyAccountFixtures(directory) {
  const { localChatgptCredential } = await import('../dist/legacy/services/bff/codex/local-account.js');
  const { ServerCodex } = await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const token = (id, exp = 4102444800) => `fixture.${Buffer.from(JSON.stringify({ exp, 'https://api.openai.com/auth': { chatgpt_account_id: id } })).toString('base64url')}.synthetic`;
  const credential = id => ({ account: { account: { type: 'chatgpt', email: 'same@example.invalid', planType: 'fixture' }, workspaceRouting: { chatgptAccountId: id } },
    requirements: { requirements: null }, auth: { authMethod: 'chatgpt', authToken: token(id) } });
  const rows = [];
  const add = (name, mutate = () => {}) => {
    const input = credential('fixture-workspace'); mutate(input);
    try { rows.push({ name, input, expected: localChatgptCredential(input) }); }
    catch (error) { rows.push({ name, input, error: error.code }); }
  };
  add('managed-chatgpt'); add('external-tokens', value => { value.auth.authMethod = 'chatgptAuthTokens'; });
  add('missing-plan', value => { delete value.account.account.planType; });
  add('unicode-account', value => { value.account.workspaceRouting.chatgptAccountId = 'синтетический 🌍'; value.auth.authToken = token('синтетический 🌍'); });
  add('account-boundary', value => { const id = 'a'.repeat(512); value.account.workspaceRouting.chatgptAccountId = id; value.auth.authToken = token(id); });
  add('oversize-account', value => { const id = 'a'.repeat(513); value.account.workspaceRouting.chatgptAccountId = id; value.auth.authToken = token(id); });
  add('empty-account', value => { value.account.workspaceRouting.chatgptAccountId = ''; });
  add('changed-account', value => { value.account.workspaceRouting.chatgptAccountId = 'another'; });
  add('no-routing', value => { delete value.account.workspaceRouting; });
  add('expired', value => { value.auth.authToken = token('fixture-workspace', 946684800); });
  add('string-expiry', value => { value.auth.authToken = token('fixture-workspace', '4102444800'); });
  add('bad-payload', value => { value.auth.authToken = 'fixture.invalid.synthetic'; });
  add('not-chatgpt', value => { value.account.account.type = 'apiKey'; });
  add('no-account', value => { value.account.account = null; });
  add('bad-auth-method', value => { value.auth.authMethod = 'apiKey'; });
  add('missing-token', value => { delete value.auth.authToken; });
  add('oversize-response', value => { value.requirements.padding = 'x'.repeat(1048576); });
  const identities = [];
  for (const account of [credential('workspace-one').account, credential('workspace-two').account,
    { account: { type: 'chatgpt', id: 'fixture-native-id', email: 'a@example.invalid' } }, { account: { type: 'chatgpt', email: 'a@example.invalid' } },
    { account: { type: 'apiKey', id: 'fixture-key-id' } }, { account: null }, { account: { type: 'apiKey' } }]) {
    const adapter = new ServerCodex('unused-fixture'); adapter.ready = Promise.resolve(); adapter.rpc.request = async () => account;
    try { identities.push({ input: account, expected: await adapter.identity() }); }
    catch (error) { identities.push({ input: account, error: error.code }); }
    finally { await adapter.close(); }
  }
  await writeFile(path.join(directory, 'account-cases.json'), JSON.stringify({ credentials: rows, identities }));
}

export async function verifyCSharpReceiptFixtures(directory) {
  const manifest = JSON.parse(await readFile(path.join(directory, 'cases.json'), 'utf8'));
  const { CommandJournal } = await import('../dist/legacy/services/bff/composer.js');
  const { BranchJournal } = await import('../dist/legacy/services/bff/branch.js');
  const { HttpError } = await import('../dist/legacy/services/bff/domain.js');
  const output = path.join(directory, 'from-csharp');
  const commands = new CommandJournal(output), branches = new BranchJournal(output);
  let dispatches = 0, readbacks = 0;
  const compare = async (row, work) => {
    if (row.failure) await assert.rejects(work, error => error instanceof HttpError && error.status === row.failure.status && error.code === row.failure.code);
    else assert.deepEqual(await work(), row.result);
  };
  try {
    for (const row of manifest.commands) await compare(row, () => commands.execute(manifest.scope, row.operationId, row.payload, row.action, async () => { dispatches++; throw Error('An existing receipt must not redispatch.'); }));
    for (const row of manifest.branches) await compare(row, () => branches.execute(manifest.scope, manifest.epoch, manifest.sourceId, row.request, async (_hooks, known) => {
      if (!known) dispatches++; else { readbacks++; assert.deepEqual(known, row.result.thread); }
      throw Error('Synthetic readback stays unavailable.');
    }));
    assert.equal(dispatches, 0, 'Legacy reader redispatched a C# receipt.');
    assert.equal(readbacks, manifest.branches.filter(row => row.result?.status === 'uncertain' && row.result.thread).length);
    for (const file of ['operations', 'branches']) {
      const snapshot = JSON.parse(await readFile(path.join(output, file + '.json'), 'utf8'));
      assert.equal(snapshot.schema, 2); assert.ok(Object.keys(snapshot.rows).length <= 256);
    }
  } finally { await commands.close(); await branches.close(); }
  const { verifyCSharpUploadFixtures } = await import('./server-upload-fixtures.mjs');
  await verifyCSharpUploadFixtures(directory);
  const { verifyCSharpQueueClaimFixtures } = await import('./server-queue-claim-fixtures.mjs');
  console.log('Legacy reader of C# queue claims: ' + JSON.stringify(await verifyCSharpQueueClaimFixtures(directory)));
  const { verifyCSharpCoreQueueFixtures } = await import('./server-core-queue-fixtures.mjs');
  console.log('Legacy reader of C# Core queues: ' + JSON.stringify(await verifyCSharpCoreQueueFixtures(directory)));
  const { verifyCSharpBackupFixtures } = await import('./server-storage-fixtures.mjs');
  console.log('Legacy reader of C# restored backup: ' + JSON.stringify(await verifyCSharpBackupFixtures(directory)));
  const { verifyCSharpPushFixtures } = await import('./server-push-fixtures.mjs');
  console.log('Legacy reader of C# relay: ' + JSON.stringify(await verifyCSharpPushFixtures(directory)));
  const { verifyCSharpPushBridgeFixtures } = await import('./server-push-fixtures.mjs');
  console.log('Legacy reader of C# push bridge: ' + JSON.stringify(await verifyCSharpPushBridgeFixtures(directory)));
  const { verifyCSharpAuthFixtures } = await import('./server-auth-fixtures.mjs');
  console.log('Legacy reader of C# phone authority: ' + JSON.stringify(await verifyCSharpAuthFixtures(directory)));
  const observedChat = JSON.parse(await readFile(path.join(directory, 'csharp-chat-observed.json'), 'utf8'));
  assert.deepEqual(observedChat, JSON.parse(await readFile(path.join(root, 'contracts/fixtures/csharp-chat.json'), 'utf8')), 'The public C# native chat output no longer matches its Android client fixture.');
  const observedGoals = JSON.parse(await readFile(path.join(directory, 'csharp-goals-observed.json'), 'utf8'));
  assert.deepEqual(observedGoals, JSON.parse(await readFile(path.join(root, 'contracts/fixtures/csharp-goals.json'), 'utf8')), 'The public C# native goal output no longer matches its Android client fixture.');
  const observedLifecycle = JSON.parse(await readFile(path.join(directory, 'csharp-lifecycle-observed.json'), 'utf8'));
  assert.deepEqual(observedLifecycle, JSON.parse(await readFile(path.join(root, 'contracts/fixtures/csharp-lifecycle.json'), 'utf8')), 'The public C# lifecycle output no longer matches its Android client fixture.');
  const observedDesktop = JSON.parse(await readFile(path.join(directory, 'csharp-desktop-observed.json'), 'utf8'));
  assert.deepEqual(observedDesktop, JSON.parse(await readFile(path.join(root, 'contracts/fixtures/csharp-desktop.json'), 'utf8')), 'The public C# desktop output no longer matches its Android client fixture.');
  return { commands: manifest.commands.length, branches: manifest.branches.length, dispatches, readbacks };
}
