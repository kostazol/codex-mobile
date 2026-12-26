import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile, readdir, writeFile } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { root } from '../scripts/bootstrap.mjs';
import { pinnedDotnet, dotnetEnvironment } from '../scripts/dotnet-sdk.mjs';
import { legacyRoutes, cutoverProblems, additionalRoutes } from '../scripts/server-inventory.mjs';
import { prepareLegacyReceiptFixtures, verifyCSharpReceiptFixtures, removeSuccessfulLegacyReceiptFixtures } from '../scripts/server-fixtures.mjs';
import { serverTestArguments } from '../scripts/server-test-arguments.mjs';
import { catalogCaseData } from '../scripts/catalog-case-data.mjs';
import { impactDirectory } from '../scripts/impact-proof.mjs';
import { assertReleasePath } from '../scripts/release-paths.mjs';

test('C# catalog casing tables match the pinned legacy Unicode contract without a Node runtime dependency', async () => {
  const source = await readFile(path.join(root, 'server/CodexMobile.Infrastructure/Codex/Catalog/LegacyCaseData.cs'), 'utf8');
  assert.equal(source, catalogCaseData().code);
});

test('C# migration inventory retains every legacy route and accepted feature and blocks premature cutover', async () => {
  const manifest = JSON.parse(await readFile(path.join(root, 'contracts/server-migration.json'), 'utf8'));
  const baseline = JSON.parse(await readFile(path.join(root, 'contracts/feature-baseline.json'), 'utf8'));
  const routes = await legacyRoutes(root);
  assert.deepEqual(manifest.routes.map(({ method, path, owner }) => ({ method, path, owner })), routes);
  assert.deepEqual(manifest.additionalRoutes.map(({ method, path, owner }) => ({ method, path, owner })), additionalRoutes);
  for (const route of additionalRoutes) {
    const source = await readFile(path.join(root, route.owner), 'utf8');
    const template = route.path.replace(/:([a-z][a-z0-9_]*)/gi, '{$1}');
    assert.ok(source.includes(`app.Map${route.method === 'GET' ? 'Get' : 'Post'}("${template}"`));
  }
  const absentAddition = structuredClone(manifest); absentAddition.additionalRoutes.pop();
  assert.ok(cutoverProblems(absentAddition, routes, baseline).some(problem => problem.startsWith('Untracked additional route')));
  assert.deepEqual(manifest.features.map(feature => feature.id).sort(), baseline.features.map(feature => feature.id).sort());
  for (const feature of baseline.features) {
    const entry = manifest.features.find(item => item.id === feature.id);
    for (const check of feature.checks) {
      const name = `${check.layer}: ${check.suite} / ${check.test}`;
      assert.ok(entry.checks.includes(name), `${feature.id} must retain its exact accepted check: ${name}`);
    }
  }
  let csharpTests = '';
  async function inspectTests(directory) {
    for (const file of await readdir(directory, { withFileTypes: true })) {
      if (['bin', 'obj'].includes(file.name)) continue;
      const full = path.join(directory, file.name);
      if (file.isDirectory()) await inspectTests(full);
      else if (file.name.endsWith('.cs')) csharpTests += '\n' + await readFile(full, 'utf8');
    }
  }
  await inspectTests(path.join(root, 'server/CodexMobile.Tests'));
  for (const entry of [...manifest.routes, ...manifest.additionalRoutes, ...manifest.features]) {
    assert.ok(entry.checks.length, 'Every migration entry needs named evidence before final acceptance');
    for (const check of entry.checks.filter(name => !name.includes(':'))) {
      assert.match(check, /^[A-Za-z_][A-Za-z_0-9]*$/, 'C# checks name methods, not class summaries');
      assert.match(csharpTests, new RegExp(`\\b${check}\\s*\\(`), `Missing C# method ${check}`);
    }
  }
  assert.ok(routes.some(route => route.path === '/v1/threads/:id/queue'));
  assert.ok(routes.some(route => route.path === '/v1/threads/:id/turns/:turnId/groups/:groupId'));
  assert.ok(routes.some(route => route.path === '/v1/attachment-transfers/:operationId/chunks'));
  // A completed inventory must be able to pass. Keep refusal controls on
  // explicit copies instead of requiring the real migration to stay pending.
  const verified = structuredClone(manifest);
  for (const entry of [...verified.routes, ...verified.additionalRoutes, ...verified.features]) {
    if (entry.status !== 'retired') entry.status = 'verified';
  }
  const components = ['nativeAdapter', 'persistentState', 'windowsHost', 'publicPushRelay', 'nativeAcceptance', 'security'];
  for (const component of components) verified[component] = 'verified';
  assert.deepEqual(cutoverProblems(verified, routes, baseline), []);
  for (const [collection, prefix] of [['routes', 'Pending route'], ['additionalRoutes', 'Pending additional route'], ['features', 'Pending accepted feature']]) {
    for (let index = 0; index < verified[collection].length; index++) {
      for (const incomplete of [{ status: 'pending' }, { checks: [] }]) {
        const pending = structuredClone(verified);
        Object.assign(pending[collection][index], incomplete);
        const problems = cutoverProblems(pending, routes, baseline);
        assert.equal(problems.length, 1);
        assert.ok(problems[0].startsWith(prefix));
      }
    }
  }
  for (const component of components) {
    const pending = structuredClone(verified); pending[component] = 'pending';
    assert.deepEqual(cutoverProblems(pending, routes, baseline), [`Pending ${component}`]);
  }
  const absent = structuredClone(manifest); absent.routes.pop();
  assert.ok(cutoverProblems(absent, routes, baseline).some(problem => problem.startsWith('Untracked route')));
  // These controls establish that claims of implemented routes or hidden UI
  // capabilities cannot satisfy a parity requirement with no named checks.
  const unsupported = structuredClone(manifest); unsupported.routes.forEach(route => { route.status = 'unsupported'; route.checks = ['hidden capability']; });
  assert.ok(cutoverProblems(unsupported, routes, baseline).some(problem => problem.startsWith('Pending route')));
});

test('C# core and contracts remain independent of HTTP Windows and Node hosts', async () => {
  for (const project of ['Contracts', 'Core']) {
    const directory = path.join(root, 'server/CodexMobile.' + project);
    async function inspect(folder) {
      for (const entry of await readdir(folder, { withFileTypes: true })) {
        if (['bin', 'obj'].includes(entry.name)) continue;
        const file = path.join(folder, entry.name);
        if (entry.isDirectory()) await inspect(file);
        else if (entry.name.endsWith('.cs') || entry.name.endsWith('.csproj')) {
          const text = await readFile(file, 'utf8');
          assert.doesNotMatch(text, /Microsoft\.AspNetCore|System\.Windows\.Forms|ServiceProcess|Process\.Start|NodeBackend|services\/bff/);
        }
      }
    }
    await inspect(directory);
  }
  const runner = await readFile(path.join(root, 'scripts/server.mjs'), 'utf8');
  assert.doesNotMatch(runner, /from ['"]\.\/desktop\.mjs/);
});

// The Windows process includes restore, build, every collection at bounded
// concurrency and TRX flushing. Its guard must outlast the suite, independently
// of the much shorter xUnit deadlines on individual HTTP cases.
const serverSuiteMs = process.platform === 'win32' ? 600000 : 420000;
const fixtureGenerationMs = 180000, reverseReaderMs = 120000;
const foundationMs = fixtureGenerationMs + serverSuiteMs + reverseReaderMs + 30000;
test('C# foundation preserves permanent pairing isolated state source fences and uncertain command delivery', { timeout: foundationMs }, async context => {
  const dotnet = await pinnedDotnet();
  const impactRun = process.env.CODEX_MOBILE_IMPACT_TRX_RUN;
  let directory = path.join(root, 'artifacts/server-tests');
  if (impactRun !== undefined) {
    assert.match(impactRun, /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
    directory = path.join(root, impactDirectory, 'runs', impactRun, 'server-trx');
    await assertReleasePath(directory, [path.join(root, '.local/bff')]);
    assert.deepEqual(await readdir(directory), [], 'C# foundation needs an empty owned report directory.');
  }
  let fixtures;
  // Generation, the bounded native runner and reverse readers are
  // independent gates. The parent retains every existing assertion/name while
  // the generation phase can complete a fresh corpus after a storage retry.
  await context.test('prepare the complete unchanged legacy compatibility corpus', { timeout: fixtureGenerationMs }, async () => {
    fixtures = await prepareLegacyReceiptFixtures({ compile: !impactRun && !process.env.CODEX_MOBILE_FEATURE_RUN });
  });
  assert.ok(fixtures, 'Legacy fixture preparation did not complete.');
  let checked = false;
  const testEnvironment = { ...dotnetEnvironment(dotnet), CODEX_MOBILE_RECEIPT_FIXTURES: fixtures };
  await context.test('run every mandatory C# journey with no failed or skipped result', { timeout: serverSuiteMs + 10000 }, async () => {
  const result = spawnSync(dotnet, serverTestArguments(directory), {
    cwd: root, env: testEnvironment, encoding: 'utf8', windowsHide: true, timeout: serverSuiteMs, maxBuffer: 4 * 1024 * 1024
  });
  // Synthetic runner diagnostics stay private. A pre-TRX build/host failure
  // must not be hidden behind an older successful report or erased on retry.
  if (result.status !== 0) await writeFile(path.join(root, '.local/csharp-foundation-failure.log'),
    JSON.stringify({ status: result.status, signal: result.signal, errorCode: result.error?.code }) + '\n' + (result.stdout || '') + '\n' + (result.stderr || ''));
  assert.equal(result.status, 0, 'C# foundation checks failed; run server-test for synthetic diagnostics.');
  const report = await readFile(path.join(directory, 'CodexMobile.Tests_net10.0_x64.trx'), 'utf8');
  const required = [
    'HttpFixtureBatchesCoverEveryRowOnceInOriginalOrder',
    'AuthorizationAndPrivateHostRoutesMatchActualLegacyWireReplayRevocationAndPermanentKeys',
    'ActualLegacyIssuedPhoneKeysSurviveCSharpRefreshAndReturnToTheLegacyReader',
    'ProductionRequiresTheExactExplicitTargetAndKeepsOtherStateGuards',
    'ProductionReadinessMatchesActualLegacyStatusAndBodyWithoutClaimingMigrationCompletion',
    'ProductionReadinessCannotReportReadyAfterCommandAuthorityClosesBeforeProbeDisposal',
    // Provider update support retired the exact-version handshake gate; retain
    // its current positive, malformed-peer and unsupported-operation guards.
    'ValidHandshakeWithUpdatedProviderAllowsARead', 'DesktopAppServerDisplayNameCompletesTheObservedHandshake',
    'UpdatedPeerCanStillRejectAnUnsupportedOperation',
    'OfflinePcRefreshRetainsPermanentPhoneKeyAndEnablesOnlyDesktopActivation', 'DirectServerKeepsLegacyRefreshBoundaryAndTruthfulUnsupportedDesktopStatus',
    'DesktopHttpRequiresDeviceAuthorityAndClosedBoundedFields', 'ConcurrentAndDisconnectedCallersReuseOneScopedActivationAndExactUncertainOutcome',
    'RevokedPhoneCannotCrossAQueuedFinalActivationBoundary', 'DesktopDisposalDrainsAdmittedWorkAndRefusesNewAdmission',
    'DesktopStatusReadsCoalesceAndCallerCancellationDoesNotCancelOwnedRead', 'RealUserPipeAdapterLaunchesThroughProductionControlServerWithoutLeakingPrivateStatus',
    'MissingPipeReportsUnavailableAndRefusesActivationBeforeDispatch', 'LostPrivatePipeReplyAfterDispatchIsUncertainAndNeverSilentlyRetried',
    'HostCloseClosesStorageAdmissionBeforeWaitingForDesktopReplies',
    'LegacyDeviceKeysAndUnknownFieldsSurviveSourceChangeAndRestart', 'LostPairAcknowledgementReusesResultButChangedPayloadConflicts',
    'RefreshKeepsPermanentKeyAndExpiresOnlyAccess', 'FailedAuthorizationCommitNeverPublishesAndFailedRevocationFailsClosed',
    'AnonymousLoginExhaustionCannotStarveKnownDevicesBehindSameProxy', 'MalformedOrFutureStateIsPreservedForExplicitRecovery',
    'PrivateDocumentsAreAtomicBoundedAndCannotEscapeRoot', 'StateLeaseRefusesLiveOwnerAndReleasesOnlyItsOwnRecord',
    'PreviewRejectsProductionPortAndOverlappingStateBeforeWriting', 'HttpPairRefreshAndLogoutKeepTheVersionedContract',
    'UnknownRoutesAndPrivateHostOperationsRequireTheirOwnAuthority', 'ColdSourceFailureDoesNotBlockPrivateRecoveryOrErasePermanentPhoneKey',
    'SourceChangeBeforeSerializationSuppressesStaleSuccess', 'ConcurrentReadersWaitForTheOneAuditedHandshake',
    'LostCommandAcknowledgementBecomesUnknownAndIsNeverReplayed', 'NativeRequestsCannotResolveCollidingClientResponses',
    'ReadAllowlistRejectsWritesBeforeStartingAnyTransport', 'MalformedHandshakeClosesOnlyTheOwnedTransport',
    'ClosedObjectCannotReconnectOrDispatchAgain', 'ResponseCapacityIsBoundedAndCancellationReleasesAdmission',
    'EmptyUnmaterializedThreadNormalizesOnlyItsExactRefusal', 'SourceErrorsNeverExposeNativeMessages',
    'HashesMatchNodeStringifyForUnicodePropertyOrderingAndFloatingPointValues',
    'LegacyHotAndArchivedReceiptsRemainReadableWithoutRedispatch', 'CSharpReceiptsAreWrittenForTheIndependentLegacyReader',
    'ReservationMustCommitBeforeDispatchAndConcurrentRetriesCoalesce', 'UnsavedCompletionRetriesPersistenceOnlyAndCannotLeakThroughAnotherSnapshot',
    'UnknownOutcomeNeverReexecutesAndChangedPayloadOrDeviceCannotBorrowItsReceipt', 'KnownRefusalBecomesCleanupProofOnlyAfterItsSettlementCommits',
    'PreDispatchTurnRetryCanRetryPreparationButDispatchedUncertaintyCannot', 'CallerCancellationDoesNotForgetAnAlreadyAdmittedOwnerAction',
    'RealArchiveKeepsOldReceiptsAfterHotEvictionAndRejectsChecksumTampering', 'UnknownForkWithoutDestinationNeverDispatchesAgainAfterRestart',
    'DurableDestinationResumesOnlyReadbackAndPreservesUnknownUntilConfirmed', 'FailedDestinationCheckpointRetainsItForPersistenceOnlyRetry',
    'FailingDispatchCheckpointDoesNotAuthorizeAFork', 'SharedForkRequestsCoalesceAndKnownOwnerRefusalRemainsDurable',
    'UnsavedSettlementOwnsItsThreadSnapshotUntilPersistenceRecovers', 'MissingRequiredArchiveIsNeverRecreatedByReadOrWrite',
    'CommittedArchiveHasPinnedNativeVersionAndCanBeOpenedAfterEveryCall', 'ActiveRowsAndUncommittedReservationsCannotEscapeThroughColdArchival',
    'SourceReadbackCanConfirmOnlyTheExactRenameAndShutdownRejectsNewMutations', 'ActiveForkSaturationKeepsTheNewDispatchAndDestinationCheckpointHot',
    'AmbiguousReplacementAcknowledgementCannotRepeatAnOwnerAction', 'PublishedDestinationWithLostDurabilityAckCanOnlyResumeReadback',
    'CompletedButUnsavedSettlementsStayProtectedUntilEachExactRetryCommits', 'ThreadProjectReferencePreservesMissingNullAndAssignedValues',
    'HttpHostUsesPresenceAwareThreadProjectContracts', 'ConcurrentHostDisposalSharesOneCleanupAndReleasesOnlyItsOwnFiles',
    'HostStopAwaitsPrivateCleanupBeforeReturningToItsOwner', 'NativeAccountValidationAndIdentityMatchTheActualLegacyAdapter',
    'LocalProxyCoalescesAccountHandoffAndRefreshesBeforeExpiryWithoutSessionReplay',
    'AccountHandoffRejectsChangedFilesAndMismatchedNativeConfirmation',
    'LostAccountLoginAcknowledgementCannotContinueOnANewGenerationOrAutoReplay',
    'OneNativeRefreshBroadcastSharesCredentialsAcrossLocalClientsAndDoesNotBlockResponses',
    'NativeRefreshRejectsFormerAccountsAndRemoteAuthorityNeverImportsPcTokens',
    'RetiredRefreshCannotWriteCredentialsIntoItsReplacementConnection',
    'RefreshCacheIsBoundedExpiresCompletedResultsAndRetainsInFlightCoalescing',
    'ManagedReaderCanReadAuthButCannotLoadOrCommandAnySession',
    'ManagedFileRevisionReloadsOnlyOwnedReaderAndRetriesOneSignInRace',
    'CanceledAccountWaitDoesNotCancelAnotherAdmittedSynchronization',
    'AbandonedAccountSynchronizationCannotSwallowTheNextSignInChange',
    'DisconnectDuringManagedAccountReadReturnsRetryableSourceFailure',
    'NativeCredentialsValidateAccountExpiryAndRemainRedactedInAccidentalFormatting',
    'SourceIdentityDistinguishesWorkspacesWithTheSameEmail',
    'JsonLinesHandleSplitAdjacentAndCrLfFramesAndCloseOnlyOwnedStreams',
    'JsonLinesRejectOversizeOrIncompleteInputInsteadOfTruncatingIt',
    'DesktopProjectionMatchesTheRealLegacyStreamingDecoder', 'LargeIgnoredTranscriptNeverAccumulatesAsAStringOrProjectedBody',
    'FramingRetainsAdjacentMessagesAtEveryHeaderAndUnicodeSplit', 'MalformedOrOverBudgetFramesPublishNothingAndPoisonOnlyTheirDecoder',
    'ProjectedBudgetsApplyToDepthKeysScalarsAndTotalStatus', 'SelectedPatchOverflowInvalidatesNestedPermissionAndInstructionReplacements',
    'ClaimIdentityCannotChangeAfterItsBodyWasRetainedAndUtf8MustBeValid', 'NativeQueueRestorationPreservesUnmatchedUtf16ValuesAndKeys',
    'NativeQueueRestorationSupportsAcceptedNestingBeyondTheDefaultRawWriterDepth', 'BroadcastsCannotBorrowTheBodyOfAPendingQueueClaim',
    'DesktopHandshakeIsSharedAndOwnedCommandsCarryAuditedVersionsAndTargets', 'DesktopLostAcknowledgementNeverReplaysAndReadAdmissionIsBounded',
    'DesktopClaimProjectionOnlyRetainsContextForItsPendingOperation', 'DesktopMismatchedCommandRepliesStayUncertainAndDiscoveryNeverClaimsOwnership',
    'DesktopObserversAndDisposalAreGenerationFencedAndShareTheirCompletion', 'DesktopOperationAdmissionRejectsUnconfirmedOwnersBeforeOpeningAConnection',
    'PortableDesktopTransportUsesAnOwnedSyntheticPipeOrUnixSocket', 'CanceledPartialDesktopFrameRetiresTheConnectionBeforeAnyFurtherRequest',
    'CanceledPartialDesktopFrameFencesAlreadyQueuedWritersBeforeReleasingTheirSlot', 'DesktopFollowingAndObservationUseOnlyTheirCurrentGeneration',
    'StatusSummariesAndPatchesMatchTheActualLegacyDesktopAdapter', 'PrototypeNamedSchemaFieldsNeverBecomeAnApparentlyEmptyConsentForm',
    'DesktopSubscriptionsRetainOnlyCanonicalStatusAndWindowedUsage', 'LostOwnerImmediatelyInvalidatesAnExistingCommandScopeDuringRediscovery',
    'DelayedOwnerSettingsCannotAdoptAnInvalidationThatHappenedDuringItsRead', 'FreshPendingReadRejectsSnapshotsBeforeItsNewFollowIsAdmitted',
    'PendingClonesCannotChangeAuthorityAndDetailPatchesRequireCanonicalRefresh', 'DetachingAnInterestCannotFollowItAfterItsDelayedDiscoveryReturns',
    'DetachingAfterOwnerLossStillCleansThePreviouslyAdmittedNativeFollow',
    'RapidReattachmentCannotBeDisabledByAnOlderDetachedCleanup',
    'SubscriptionShutdownDrainsBlockedUnfollowAndClosesOnlyItsObserver', 'SaturatedCleanupRetiresItsObserverInsteadOfOrphaningNativeFollows',
    'ObserverReconnectRestoresReadOnlyFollowingWithoutReplayingAnOwnerCommand', 'OwnerCommandsMatchTheActualLegacyFacadeThroughTheFramedClient',
    'FailedOldUnsubscribeCannotPreventFollowingAfterReconnect',
    'CleanupWaitingBehindAMutationWriterRetiresRatherThanOrphaningTheFollow',
    'MCPConsentAdmissionRejectsAnInvalidatedSnapshotBeforeDispatch', 'InterruptAcknowledgementUsesTheSentInputAfterCallerMutation',
    'OwnerChangedWhileWaitingForTheFrameWriterPreventsMutationDispatch', 'NativeAuthorityObservationsCannotEscapeThroughOrdinaryJsonOrDiagnosticStrings',
    'CancelingAnUnadmittedSubscribeDoesNotInterruptAnUnrelatedOwnerMutation',
    'ContextAndQuotaProjectionMatchesActualLegacyCode', 'NativeTransportStatusPagesMatchActualLegacySourceWithoutAnySessionMutation',
    'SourceStatusHttpUsesNativeAdapterAndPreservesPhoneAuthorizationAndPairing', 'AccountSwitchClearsMeasurementsAndRejectsDelayedOldMetadata',
    'DisconnectRejectsOldNativeScopeAndNeverReadsItsReplacement', 'DesktopSourceStatusUsesTheRealFramedObservationAndClearsItOnAccountSwitch',
    'MissingDesktopContextDoesNotHideReadableQuotaOrResumeAThread', 'SessionObservationCachesAreBoundedAndOldSourceAdmissionIsRejected',
    'StatusRejectsInvalidOrOversizedMetadataAndExcludesPrivateNativeFields', 'StatusUseCaseEnforcesThreadIdentityAndTheBoundedResponseContract',
    'SourceDisposalSharesCompletionCancelsReadsAndDrainsEveryOwnedResource', 'HostRetainsTheStateLeaseUntilNativeSourceCleanupFinishes',
    'NativeCompositionRequiresExplicitOptInAndDoesNotOpenAProfileDuringConstruction', 'NativeAccountAndReadScopesNeverSerializePrivateAuthority',
    'SourceCleanupFailureStillAttemptsAllOtherOwnedResources', 'HostCleanupFailureStillReleasesItsOwnAuthorityAndStateLease',
    'NativeCatalogPagesMatchActualLegacyProjectsAndHistoryAdapters', 'ProjectSearchCasingMatchesPinnedLegacyUnicodeIncludingContextualSigma',
    'CatalogHttpEnforcesAuthorizationClosedQueriesEtagsAndFreshAccountFences', 'CatalogCoalescesReadsAndCallerCancellationDoesNotCancelAnotherWaiter',
    'CatalogInvalidationAndAccountChangesRejectLateReadsWithoutPoisoningNewCaches', 'ProjectAndMetadataBudgetsRejectBeforeMaterializingAnOversizedNativePage',
    'RecentCatalogCacheIsBoundedAndRepliesAreIndependentWithoutPrivateMetadata', 'CatalogShutdownCancelsCoalescedReadsAndDoesNotWaitForAnyMutation',
    'CatalogFailureCachesExpireWithoutHidingReadableRecentChats', 'FilteredSnapshotsAreBoundedAndMetadataByteBudgetDoesNotReturnAPartialList',
    'PendingCatalogQueriesHaveBoundedAdmissionAndReadOnlyProfileAccess',
    'SubagentProjectionMatchesActualLegacyRelationshipsStatusesLimitsAndRevisions',
    'NativeSubagentPagesAndCacheOverlaysMatchActualLegacyAdapterWithoutChildReads',
    'SubagentHttpPreservesPhoneAuthorizationEtagsAndTheFinalSourceFence',
    'SubagentReadCoalescingAndCallerCancellationRetainAnotherWaiter',
    'SubagentAccountSwitchRejectsLateMetadataAndClearsCachedChildren',
    'SubagentCacheIsBoundedExpiresAndFailedReadsCanRecover',
    'SubagentAdmissionAndShutdownBoundAndDrainAllOwnedReads',
    'SubagentUseCaseEnforcesIdentityReadOnlyAndBoundedResponses',
    'NativeSubagentMetadataAndRelationshipFailuresNeverPublishAnUnrelatedOrPartialPage',
    'HistoryMediaMessagesQuestionsActivityAndTurnsMatchActualLegacyProductionHelpers',
    'NativeMediaAuthorityAndManagedRootsNeverSerializeOrFormatAsOrdinaryPublicData',
    'ActualHttpSerializerPreservesClippedUtf16WithoutChangingClosedRequestParsing',
    'HistoryPageBudgetKeepsMessageIdentityAndDoesNotMutateTheInputArrays',
    'DetailProgressParticipantAndTimelineProjectionsMatchActualLegacyCode',
    'NativeDetailReadMatchesActualLegacyAdapterWithoutUnrelatedReadsOrCommands',
    'DetailHttpValidatesQueriesAuthorizesPhoneAndFencesEmpty304OnAccountChange',
    'CoalescedDetailReadSurvivesCallerCancellationAndSourceChangesRejectOldReplies',
    'DetailAdmissionBoundsWorkersAndShutdownDrainsEveryOwnedRead',
    'DetailUseCaseRejectsWrongScopeAndOversizedResponsesAndAcceptsUnicodeItemIdentity',
    'ActualLegacyMediaProvenanceBytesFormatsAndErrorsMatchAcrossSupportedStorage',
    'CanceledMediaReadNeverReturnsPrivateBytesOrOpensCallerSelectedStorage',
    'OpenedIdentityRejectsAnInPlaceChangeAndReleasesEveryHandle',
    'FullFileIdentityRejectsHighWordCollisionsAndIgnoresDirectoryMetadataChanges',
    'PathReplacementIsEitherPinnedByWindowsOrRejectedByLinuxIdentity',
    'ActualLegacyUploadsChunksPinsRetentionAndRecoveryMatchTheProductionCSharpStore',
    'WholeFileVerificationPreservesUnrelatedWorkAndSerializesSameTransferAndShutdown',
    'ChangedBytesAfterHashCannotCommitAndTheFailedVerifierCanResume',
    'StaleHistoryProofAndFailedPinWritesNeverReleaseANewerReservation',
    'PrivateWritableHardlinksCannotChangeAProtectedFileWhileHistoricalReadsStaySupported',
    'MetadataBudgetNeverPublishesAStateThatCannotRestart',
    'CapacityMeasuresTheActualLongPrivateDirectoryAndReleasesFailedReservations',
    'CapacityReservationSnapshotsAndOperatorConfigurationMatchActualLegacy',
    'AttachmentHttpRoutesMatchActualLegacyBodiesStatusesScopeAndOrderedHashes',
    'UploadedFileIsReadThroughRealNativeIdentityAndRetainedBeforeExpiry',
    'HistoricalHttpScopeValidationAndRevocationPreventPrivateBinaryDisclosure',
    'HistoricalHttpLimitsTwoSourceReadsAndReleasesPermitsAfterCancellation',
    'NativeAccountSwitchAfterLoadingBytesCannotReturnSuccessfulBinary',
    'NativeHistoricalMediaRejectsMissingCrossScopeAndOverBudgetSourcesWithoutBytes',
    'KestrelAcceptsTwoMiBInFullChunksButBoundsUnknownLengthJsonBodies',
    'ChunkAwaitingCapacityCannotWriteAfterSourceChangeOrDeviceRevocation',
    'StorageFailuresReturnOwnedRetryableErrorsAndSameOperationCanRecover',
    'HostRetainsItsLeaseUntilAdmittedAttachmentWorkDrains',
    'NativeTimelineAcquisitionCachesParticipantsCursorsAndRetentionMatchActualLegacyAdapter',
    'TimelineCoalescesCancellationAndNeverLendsItsCachedNestedGraph',
    'TimelineSourceChangesRejectOldRepliesAndDropBothPageAndChildCaches',
    'NativeRpcFailedParameterSerializationCannotExhaustTheReadSlots',
    'InvalidTimelineTurnCannotRetainAnObservedUploadBeforeScopeValidation',
    'WrongTurnReplyCannotChangeRealUploadRetentionOrPreventItsExpiry',
    'NativeJsonCombinesEnvelopeDepthWithEmptyContainerAndScalarLeaves',
    'TimelineWorkerAdmissionAndDisposalDrainEveryOwnedReadWithoutReplay',
    'TimelineWorkspaceContextCacheCannotBorrowPathsFromAnotherAccount',
    'TimelineQueryRejectsWrongIdentityAndOversizedResponses',
    'NativeHistoryPagesTailFollowupsCursorsAndRetentionMatchActualLegacyAdapter',
    'HistoryCoalescesSameViewButKeepsSummaryAndLatestTailAdmissionIndependent',
    'HistoryLateTailCannotCrossAnAccountChangeOrPoisonFreshSummary',
    'ForeignTailKeepsReadableSummaryWithoutRetainingOrDisplayingForeignFiles',
    'HistoryWorkerBoundsAndShutdownDrainAllAdmittedReadonlyCalls',
    'InvalidPrimaryHistoryShapeIsRejectedBeforeObservationRetention',
    'HistoryQueryEnforcesThreadTurnCountAndFullEnvelopeBudgets',
    'LazyGroupsHashesHierarchyAndTopPaginationMatchActualLegacyIndexer',
    'DisclosedPageOwnsItsNestedMessagesAndRejectsCrossGroupCursors',
    'LazyHistoryDesktopViewsCachingAndEnvelopeMatchActualLegacyIndexer',
    'LazyHistoryCancellationDoesNotCancelSharedBuilderAndDisclosuresOwnTheirMessages',
    'SameAccountReconnectRejectsLatePagesAndInvalidatesCompletedMetadataAndEntries',
    'LazyHistoryBoundsAdmissionAndShutdownDrainsBackgroundBuilders',
    'TimedOutHistoryKeepsRetryDescriptorAndReusesItsBackgroundBuilder',
    'RawHistoryTailIsBoundedClonedCoalescedAndScopedToSourceIncarnation',
    'HistoryHttpUsesDesktopOutlinesAndExplicitNestedDisclosure',
    'InvalidHistoryQueriesAreRejectedBeforeSourceReadsAndRevocationAppliesToCachedGroups',
    'SameAccountReconnectBeforeHttp304CannotPublishAStaleSuccess',
    'NativeSourceHistoryAndEventReadersComposeIntoAuthenticatedDesktopViews',
    'HostKeepsLeaseUntilLazyBackgroundReadsDrain',
    'NativeSnapshotChangesOnSameAccountReconnectAndNeverSerializesAuthority',
    'HistoryAndTimelineCursorLimitsCountUnicodeCharactersLikeLegacyAjv',
    'GoalPendingQuestionsAndMcpConfirmationsMatchActualLegacyProjections',
    'NativeActivityGoalFailureProgressAndParticipantsMatchActualLegacyAdapters',
    'NativeQuestionDiscoveryOwnerSelectionHeadTailGapsAndLiveInputMatchActualLegacyAdapters',
    'ObservationCancellationCoalescesAndCachedGraphsRemainIndependent',
    'ObservationAccountAndOwnerChangesRejectLateWorkAndInvalidateCachedQuestions',
    'ObservationReconnectWithinOneAccountCannotReuseOldCachedPages',
    'FormerQuestionOwnerCannotPublishItsLateItemPageOrPoisonTheReplacement',
    'ObservationAdmissionIsBoundedAndSourceShutdownDrainsAllOwnedReads',
    'ObservationCacheEvictsOldEntriesAndForeignTurnFailuresDoNotPoisonRetry',
    'ObservationHttpPreservesCompactFooterAndIndependentQuestionsWithClosedQueries',
    'LiveMcpInputHasPriorityThroughRealIpcAndHttpWithoutTranscriptOrCommands',
    'ObservationQueriesRejectForeignOrOversizedPagesAndCompactOnlyToolBodies',
    'ParallelRealHttpFactoriesOwnDistinctLoopbackPortsAndPrivateAuthority',
    'RetryHttpKeepsUnsupportedSourcesExplicitAndValidatesBeforeReading',
    'RetryHttpMatchesActualLegacyCoercionAndOperationIdentity',
    'RetryHttpSharesDurableReceiptsAcrossDevicesAndAfterHostRecreation',
    'RetryJournalKeepsLostAcknowledgementsAndRetriesOnlyKnownPreDispatchRefusals',
    'CancelingRetryHttpCannotAbandonAnAdmittedOwnerOrReleaseItsStateLease',
    'NativeCapacityRetryMatchesActualLegacyPreparationAndEmptyContinuation',
    'PreparedRetryRechecksOwnerSourceAndPendingBeforeAnyDispatch',
    'RetryPreparationHasItsOwnBoundAndSourceShutdownDrainsDispatchedWork',
    'RetryRevocationDuringFinalNativeReadPreventsDispatchAndAllowsAnAuthorizedRetry',
    'RetryUsesRealFramedOwnerAndRetainsAcceptedOrLostAckReceiptsWithoutReplay',
    'RetryHttpRechecksTheRealDeviceAtQueuedIpcWriteAndAnotherDeviceCanRetry',
    'RetryInvalidatesOnlyItsChatAndCannotInterruptAnotherOpenHistoryGroup',
    'ScopedHistoryInvalidationFencesDetachedBuildsAndPreservesOtherCachedChats',
    'ScopedObservationInvalidationPreservesOtherChatsAndCannotRecacheAnOldWorker',
    'SourceFacadeClosesReadAndCommandAdmissionBeforeReturningItsDisposal',
    'RetryWriterAdmissionRejectsExpiredAuthorityWithoutWritingAndCancellationIsKnownBeforeFrame',
    'RetryCancellationAfterHeaderAdmissionKeepsUnknownOutcomeAndRetiresOnlyItsConnection',
    'AnswerHttpKeepsQuestionSourceWithoutWriterExplicitlyUnsupported',
    'QuestionValidationAndReplyEnvelopesMatchActualLegacyUtf16Rules',
    'NativeQuestionRepliesMatchActualLegacyConsentAndOrdinaryDeliveryContracts',
    'ConsentRechecksOwnerPendingAndDeviceAtActualDispatchAndNeverSendsText',
    'NativeAnswersHaveIndependentAdmissionAndShutdownDrainsUncancellablePreparation',
    'AnswerHttpNormalizationAndOrderedJournalHashMatchActualLegacyRoutes',
    'AnswerReplayPreservesPayloadOrderConflictsAndHostRecreationWithoutRedispatch',
    'AnswerCallerCancellationAndShutdownKeepJournalOwnershipUntilConsentSettles',
    'McpHttpUsesOnlyExactFramedConsentAndDurablyReplaysAcknowledgedOrUncertainOutcome',
    'McpHttpRechecksTheRealDeviceAtQueuedWriterAndCannotGrantAfterLogout',
    'PermissionRequirementsAreAuditedReadOnlyAndGenerationScoped',
    'PermissionObservationAndExplicitOverridesMatchActualLegacyPolicies',
    'OversizedLatestPermissionCannotReuseAnOlderPresetOrGrantAnyOverride',
    'NativeModelAndPluginCatalogMatchesActualLegacyOutputAndReadContract',
    'ComposerCatalogCoalescesReadersAndKeepsOwnedWorkAfterCallerCancellation',
    'FailedPluginCatalogRetriesIndependentlyWithoutErasingModelsOrInventingAvailability',
    'FailedModelCatalogCannotPublishACompleteCacheOrPoisonTheNextReading',
    'ComposerCatalogRevalidatesAccountAndNeverReusesAFormerIncarnation',
    'ComposerCatalogBoundsAbandonedIncarnationsAndClosesAdmissionBeforeDrain',
    'NativeDesktopAndSessionMessagesMatchActualLegacyRichInputsSettingsAndOutcomes',
    'NativeMessagePreparationRechecksDeviceAndOwnerBeforeTheFinalCommand',
    'NativeMessagesBoundPreparationBeforeRpcAndSourceShutdownDrainsUncooperativeOwners',
    'OrdinaryAnswerHttpUsesNativeQuestionsAndMessageEngineWithDurableAckOrLostAckReplay',
    'OrdinaryAnswerHttpCancellationCannotAbandonANativeMessageAndReplayDoesNotResend',
    'SessionCommandRechecksAuthorityAtTheQueuedWriterWithoutSendingOrClosingTheConnection',
    'NativeMessageEngineUsesRealFramedOwnerModelConditionAndInheritsPrivateModeForRichInput',
    'OrdinaryDesktopAnswerRechecksRealLogoutAndExpiryAtQueuedWriterAndKeepsKnownFailure',
    'RealMessageOwnerModelUpdateRechecksQueuedAuthorityWithoutChangingSettings',
    'PartialNativeJsonLineRetiresUnderWriterAndNeverAppendsTheQueuedRequest',
    'NativeJsonLineAuxiliaryWritersRetireWithoutSelfWaitingAndShareRpcShutdown',
    'NativeShutdownOwnsBoundedRetiredReadersEvenWhenNoCurrentConnectionExists',
    'NativeCancellationCallbackFailureStillDisposesTransportAndSharesTheFailureAfterDrain',
    'ComposerOptionsSpeedAndExplicitConnectionMatchActualLegacyAdaptersWithoutReadingPrivateModes',
    'ComposerOptionsHttpNeverResumesAndAdvertisesChunkUploadOnlyWhenComposed',
    'ExplicitConnectCoalescesAbandonedCallersAndShutdownWaitsForItsOwnedNativeWrite',
    'ComposerReadCoalescingRechecksOwnerAndAccountAndClosesAdmissionBeforeDrain',
    'SpeedReobservesCurrentTierAfterCatalogLoadingBeforeAdmittingAnyPartialUpdate',
    'SpeedHttpCoercionUnknownFieldsAndOrderedJournalHashMatchActualLegacyRoute',
    'SpeedNativeHttpAckAndUnknownReadbackReplayAcrossDevicesAndHostRecreationWithoutRedispatch',
    'SpeedCallerCancellationCannotAbandonItsDurableOperationOrReleaseStateBeforeSettlement',
    'SpeedHttpUsesRealPartialOwnerCasAndRechecksLogoutOrExpiryAtTheQueuedWriter',
    'QueueClaimCheckpointRecoveryAndReconciliationMatchActualLegacyJournalTraces',
    'QueueClaimUncommittedReservationIsInvisibleAndCannotRemoveNativeInputBeforeDurability',
    'QueueClaimCallerCancellationAndSharedDisposalRetainOwnedCheckpointsAndCloseEscapedHooks',
    'QueueClaimAlreadyCanceledCallsCannotReserveOrRecoverAnyOwnerInstruction',
    'QueueClaimWaitingCheckpointDoesNotCloneLargeNativeInputBeforeSerializedAdmission',
    'QueueClaimLateInspectionCannotSettleOrEraseAnActiveRecovery',
    'QueueClaimInitializationCanRetryARepairedJournalWithoutPublishingAColdReservation',
    'QueueClaimWaitingMutationsRecheckAdmissionAfterTheSerializedWriter',
    'NativeQueueProjectionAndLosslessEditsMatchActualLegacyRichInputAndResponseBudgets',
    'DesktopPendingQueueConversionMatchesActualLegacyTextImageFileAndOpaqueContextGates',
    'QueueDeliveryInspectionMatchesActualLegacyOrderedBoundarySourceFenceAndReadBudgetTraces',
    'QueueDeliveryInspectionCancellationAndLateRevocationNeverGrantPermissionToReplay',
    'QueueProjectionSourceAndInspectionByteBoundsRetainFailClosedRichInputRules',
    'DesktopQueueProjectionMatchesActualLegacyCoordinatorDeduplicationStatesRichEditsAndLimits',
    'DesktopPendingQueueMatchesActualLegacyFileReadsWithoutChangingOrPublishingOtherProfileState',
    'DesktopPendingQueueRejectsLinkedProfilePathsOversizedFilesAndCanceledReads',
    'NativeDesktopAndSessionQueueCommandsMatchActualLegacyRichInputsClaimsAndCoordinatorWrites',
    'UnconfirmedNativeQueueDeletionRetainsTheReservedOriginalInsteadOfDiscardingItAsConsumed',
    'AggregateDesktopImageAndPendingContextBudgetsRefuseBeforeReadingAnyImageBytes',
    'ConcurrentDesktopEnqueuesKeepBothMessagesAndDoNotBlockReadonlyQueueViews',
    'NativeQueueShutdownCancelsWaitingWritersDrainsUncooperativePreparationAndRefusesLateDispatch',
    'QueueShutdownAlsoFencesTheDelegatedIdleMessageWriterBeforeAsyncCancellationRuns',
    'AllDesktopQueueWritersRecheckLogoutAndExpiryAtTheActualQueuedFrameWithoutSendingAnyBytes',
    'PartiallyWrittenDesktopQueueFramesRemainUncertainAndRetireTheirConnection',
    'DesktopQueueImageDisplayBytesModelPathsAndTransportBoundsMatchActualLegacyWithoutChangingUploads',
    'QueueImagesRejectSameSizeContentChangesVisibleReplacementAndPreCanceledReads',
    'LegacyCoreQueueMatchesActualStorageEditPauseRecoveryDispatchAndReceiptTraces',
    'SharedCoreQueueMatchesActualNativeClaimsExplicitRecoveryAndExactReceiptReconciliation',
    'LegacyQueueLostPublicationAcknowledgementCannotBeOverwrittenByTheNextMutation',
    'LegacyQueueUnacknowledgedDispatchReservationIsQuarantinedWithoutOwnerReplay',
    'LegacyQueueCallerCancellationAndDisposalJoinTheAdmittedDeliverySettlement',
    'LegacyQueuePostDeliveryStorageFailureStaysUnknownAndRepairsWithoutRedispatch',
    'LegacyQueueQueuedMutationRechecksDeviceAuthorityAfterTheDurableWriter',
    'LegacyQueueMalformedPauseOrReceiptStateIsPreservedUntilExplicitRepair',
    'LegacyQueueCanceledWaiterOwnsItsJsonDocumentUntilAdmittedRemovalFinishes',
    'SharedQueueShutdownFencesAMutationWaitingOnItsNativeReadWithoutClosingSharedJournals',
    'SharedQueueIndependentReadsAndDuplicateReceiptsSurviveACanceledMutationWaiter',
    'RealCommandAdmissionOnAccountChangeCannotDeadlockTheSavedQueueGateOrRotatePairing',
    'MessageQueueAndStopHttpMatchActualFastifyCoercionOrderedIntentsModesReceiptsAndPages',
    'SavedQueueRemovalWaitingOnSavedGateCannotPublishAfterItsCoordinatorCloses',
    'SharedClaimRecoveryPreservesOpaqueUnmatchedUtf16ClientIdentity',
    'NativePairingAndComposerExposeCurrentSendSupportWithoutRetiredFlags',
    'GeneralChatHttpUsesTheProductionNativeFacadeAndReplaysWithoutRepeatingItsOwnerOperation',
    'RealUploadAndGeneralMessageHttpPreservePinsRetentionAndKnownVersusUnknownDelivery',
    'GeneralMessageCallerCancellationDoesNotAbandonItsOwnedBodyAndDuplicateReceiptNeverResends',
    'MessageModuleSynchronousCloseReachesAnAlreadyPreparedFinalWriterBeforeCancellationScheduling',
    'GoalPagesMatchActualLegacyControlsRevisionsUtf16AndFileBackedRestrictions',
    'ProductionNativeGoalHttpPagesPreserveEverySupportedActionAndDesktopGuidanceForAndroid',
    'NativeGoalsMatchActualSessionAndDesktopAdaptersWithoutImplicitMessagesOrForks',
    'GoalHttpMatchesActualFastifyValidationOrderedHashesAndKnownOrUncertainReplay',
    'GoalHttpUsesProductionNativeCommandsAndReopensDurableReceiptsWithoutRepeatingThem',
    'BothNativeGoalWritersRecheckAuthorityAtTheActualQueuedJsonLineWithoutSendingBytes',
    'GoalCallerCancellationCannotAbandonItsJournalOrReleaseStateBeforeSettlement',
    'GoalShutdownBoundsPendingChangesClosesAdmissionSynchronouslyAndDrainsHeldPreparation',
    'NativeChatLifecycleMatchesActualDesktopAndSessionCreationRenameAndMessageForks',
    'ChatLifecycleHttpMatchesActualFastifyCoercionDomainErrorsOrderedHashesAndRecovery',
    'CreationRevocationBeforeAnyDispatchIsKnownButAfterStartAcknowledgementRemainsUncertain',
    'ConfirmedChatEffectsCannotBecomeKnownFailuresBecauseAnObsoleteCacheIsInvalidated',
    'LifecycleHttpUsesProductionNativeFacadeAndRecoversLostAcknowledgementOrKnownForkWithoutRecreatingChats',
    'LifecycleShutdownBoundsAndDrainsPreparedCommandsWithoutDispatchingOrClosingBorrowedSessionResources',
    'ForkHttpAfterDurableReservationRechecksRealAuthorityAtTheQueuedWriterAndStoresKnownNonDelivery',
    'FirstAndSecondCreationAndRenameWritersRecheckCapturedPhoneAuthorityAfterWaitingForTheActualWriter',
    'TrustedPcQueueHttpMatchesActualFastifyAuthorizationUnboundClaimsRichRecoveryAndOrderedReceipts',
    'PcRecoveryUsesProductionDesktopQueueFinalAuthorityOwnedLifetimeAndOriginalUploadPins',
    'StorageIndexReportsMatchActualLegacyWorkerWithoutChangingPrivateIndexesArchivesOrPayloads',
    'StorageMaintenanceHttpMatchesActualLegacySourceProofExactRefusalsClaimsAndFileExpiry',
    'MaintenanceUsesProductionNativeHistoryProofAndRetainsExactFilesReferencedByAnyClient',
    'HostShutdownAtEveryFramedDesktopWriterIsKnownOnlyBeforeTheFirstHeader',
    'DiagnosticRejectionOfWalModeCannotCreateSidecarsOrModifyPrivateArchiveBytes',
    'HostedStorageTimerUsesTheSharedOwnedPassAndStopsSchedulingBeforeItsStateDrain',
    'DiagnosticDrainFailureStillAttemptsAndAwaitsEverySourceCleanupBeforeReleasingTheStateLease',
    'RealDiagnosticSqliteVmBudgetInterruptsExpensivePrivateViewsWithoutMutatingThemAndRecovers',
    'DiagnosticsCoalesceDetachedWaitersCloseAdmissionAndDrainWithoutReadingOrWritingAnyNativeState',
    'PcStorageStatusNeedsOnlyLocalAdminAndRemainsReadOnlyWhileTheNativeSourceIsUnavailable',
    'StorageShutdownDrainsItsOwnedPassUnderTheLeaseAndClosesCapturedNativeWriterAuthoritySynchronously',
    'SessionSpeedRechecksHostDispatchAuthorityAtTheActualQueuedSettingsWriter',
    'TailMaintenanceMatchesActualLegacyTtlPinningLruAndFailureTracesWithoutOpeningGroups',
    'CancelledMaintenanceWaiterDoesNotDuplicateReadsAndCloseDrainsTheOwnedPass',
    'ReconnectCannotPublishOrUnwatchTheNewIncarnationFromAnOldWarmup',
    'HostedHistoryPollWarmsOnlyTailsNeverDispatchesNativeQueueAndDrainsUnderTheLease',
    'NativeUnwatchRejectsOldVersionsAndAnOldMetadataReadCannotOverwriteARewatchedChat',
    'LruEvictionCannotTurnAValidPendingForegroundReadIntoASourceChange',
    'FailedInitialCatalogSeedIsReportedOnceAndDoesNotDisableLaterHistoryPolling',
    'ShutdownWaitsForTheInitialCatalogSeedBeforeClosingSourceOrReleasingState',
    'EqualTimeLruOrderUsesLogicalAdmissionEvenWhenIdentityChecksCompleteOutOfOrder',
    'DiagnosticsEnvelopeMatchesActualLegacyWithoutChangingPrivateIndexes',
    'PcReadinessMatchesActualSourceAndIndexFailuresWhilePreservingTheIncompleteMigrationGate',
    'RpcMetricsCountOnlyAdmittedRequestsAndOneMatchedReplyIncludingItsMeasuredTime',
    'IpcMetricsCountActualFramedBytesWhileSelectiveProjectionDoesNotRetainPrivatePayloads',
    'DiagnosticsRechecksRevocationAndSameAccountReconnectAfterStorageObservation',
    'ReadinessSharesItsProbeAfterAnHttpWaiterCancelsWithoutCancellingTheUnderlyingSourceRead',
    'DiagnosticsExposeRealGroupCacheAndConditionalHttpCountersWithoutLoadingClosedBodies',
    'HttpMetricsCountIncrementalStreamAndPipeWritesWithoutDisposingOrBufferingTheBorrowedResponse',
    'ShutdownClosesReadinessAdmissionAndKeepsItsSourceAndStateLeaseUntilTheOwnedProbeFinishes',
    'DictationCanonicalAudioAndLanguagesMatchActualLegacyDecoder',
    'DictationNativeRoutingCredentialsMultipartAndBoundedResponsesMatchActualLegacyTransport',
    'DictationReplayConflictExpiryAndClearMatchActualLegacyCacheWithoutPersistingAudio',
    'DictationSharedCallersCancelIndependentlyAndGlobalCapacityRemainsBounded',
    'DictationTimeoutCanRetryAndTextEncodedResponseAndReceiptBudgetsStayBounded',
    'DictationHttpUsesRealNativeCredentialPathPreservesLegacyWireAndDoesNotSendMessages',
    'DictationRevocationAccountSwitchAndShutdownDiscardLateTextAndDrainBeforeSourceRelease',
    'DictationNativeCredentialsStayBoundToCapturedIdentityAcrossTransientAccountChangesAndTokenRefresh',
    'OfflineBackupMatchesActualLegacySnapshotsArchivesAttachmentIntegrityAndLastKeySemantics',
    'UploadMetadataLargerThanTheFormerBudgetStreamsPublishesAndReopensWithOriginalPinsAndBytes',
    'UploadMetadataUnknownUtf16FieldsSurviveResolvePinAndRestartWithOriginalProofIntact',
    'IncompleteUploadWithUnknownUtf16MetadataCompletesAndReopensLikeTheActualLegacyStore',
    'RefusedPinWithUnknownOriginFieldsUsesTheLegacyImmutableProofAndPreservesConcurrentChanges',
    'StreamingPrivateDocumentFailureOrCancellationCannotReplaceThePreviousReadableState',
    'SnapshotCancellationAndAnyExistingOwnershipRecordCannotLeaveOrReclaimAPartialLock',
    'SnapshotHoldsTheSharedLeaseThroughCancelledUncooperativeIoAndAllowsAnExplicitRetry',
    'SnapshotChangedSourceLostOwnershipAndCapacityFailureCannotPublishOrEraseTheSource',
    'SnapshotArchiveCancellationInterruptsTheRealSqliteVmBeforeAReceiptCanBeReturned',
    'SnapshotRejectsActualLegacyLinkedRootsBackupsAndArchiveSidecarsWithoutTouchingTargets',
    'RestoredSnapshotReopensTheOriginalPermanentPhonePinnedUploadAndUnknownReceiptWithoutDispatch',
    'StandaloneCSharpBackupCommandSelectsOnlyItsPrivateStateAndNeverRendersCorruptCredentials',
    'PublicPushSignaturesMatchActualLegacyWebCryptoIncludingJsJsonAndNestedPayloads',
    'RelayTransferredFrozenLegacyDatabaseRetainsProofsRatesAndEveryDeliveryOutcomeWithoutDispatch',
    'PublicRelayMatchesActualLegacyEnrollmentRotationReplayExpiryAndDeliveryReceipts',
    'FcmFixedOriginsNarrowSignedJwtDataOnlyAndFailuresMatchActualLegacyTransport',
    'FcmCoalescesAuthorizationHonorsTokenExpiryAnd401AndTimesOutDuringBodyRead',
    'RelayPreservesMaximumTokenAndCiphertextLengthsAndNestedInvalidPayloadResponse',
    'RelayReadsLegacySqliteAndLegacyReaderAcceptsCSharpSignaturesAndUncertainReceipts',
    'ConcurrentRelayClaimsNeverDispatchDuplicatesOrAcceptConflictingCiphertext',
    'RelayDrainRetainsUnknownReceiptAcrossReopenAndLateInvalidCannotRemoveReplacementToken',
    'RelayHttpRejectsSpoofedIngressBrowserAndOversizedBodiesWithPrivateErrors',
    'RelayGatewayRequiresItsPrivateKeyBeforeAnyForwardedPeerCanConsumeAdmission',
    'RelayGatewayKeepsDistinctAuthenticatedClientRateWindowsBehindOneLoopbackProxy',
    'RelayGatewayRejectsMissingOrAmbiguousClientAddresses',
    'RelayGatewayInvalidPrivateKeysRefuseStartupBeforeOpeningState',
    'RelayRateWindowsRetentionAndUnconfiguredHostRemainFailClosed',
    'RelayRevokeAtomicallyPreventsConcurrentConfirmationFromRestoringBinding',
    'RelayInterruptedEmptyDatabaseInitializationRecoversWithoutReplacingExistingData',
    'RelayEmptySchemaRecoveryCannotAddTablesToAnExistingForeignDatabase',
    'RelayShutdownCancelsHeldRetentionDrainsAndReleasesOnlyItsStateLease',
    'PushCiphertextPreservesActualLegacyUtf8TitleObservationTimeAndPhoneAad',
    'PushBridgeStateStatusesAndEncryptedCallsMatchActualLegacyAcrossRestartAndSourceChange',
    'PushHttpMatchesActualFastifySchemasAuthenticationPhoneIsolationAndUnconfiguredReplies',
    'CSharpPushStateReopensInActualLegacyBridgeWithStableIdentityAndNoDuplicateEvent',
    'PushRootArrayPrevalidationMatchesActualFastifyForEveryMutation',
    'PushReenrollmentWaitsForRevokeWhilePublicStatusRemainsResponsiveAndAdmissionIsRechecked',
    'LatePushDeliveryCannotChangeReplacementRegistrationOrCrossRevocationAndSourceVerification',
    'PushDispatchRequiresDurableOutboxAndShutdownDrainsAdmittedWritesWithoutPublishingPrivateData',
    'PushShutdownRefusesNewRelayBytesAfterAHeldDurablePublication',
    'PushTransitionsMatchActualLegacySuccessfulTurnInputAndPaginatedMetadata',
    'PushObserverMatchesActualLegacyQueuesQuestionsRuntimeAndSourceTraces',
    'PushCompletionCannotSurviveANewTurnWhileItsAuthoritativeQueueReadIsHeld',
    'PushObserverShutdownJoinsHeldQuestionReadsAndInputPersistenceAndRefusesLateCallbacks',
    'NativePushSubscriptionSurvivesForegroundUnwatchAndRejectsOldInputAfterOwnerOrSourceChanges',
    'PushCompletionUsesProductionNativeAndDesktopHandoffQueueProjectionWithoutAnyWriter',
    'QueueLegacyEvidenceKeepsMissingNullMalformedAndArrayDistinctWithoutChangingOrdinaryWire',
    'HostedPushShutdownKeepsSourceAndStateLeaseUntilItsOwnedQuestionReadFinishes',
    'ManagedDaemonAcceptsCodexCliUpdatesAndUsesOnlyIdempotentStartCommands',
    'ManagedDaemonCannotStartAnUnidentifiedProvider',
    'CancelledVersionCheckNeverAdmitsALaterDaemonStartOrProxy',
    'RefusedDaemonStartRetainsTheProxyPathButNeverBypassesProviderIdentity',
    'RealSyntheticDaemonCommandsEnforcePrivatePipeBoundsDeadlinesAndOwnedCancellation',
    'OwnedNativeProcessCleanupJoinsExitBeforeReleasingTheProcessHandle',
    'ConcurrentStartupRecoversOnlyADeadServerLeaseAndNeverStealsSnapshotsOrRecoveryGuards',
    'RequestSourceAndGenerationAreCapturedBeforeAnyBodyParsing',
    'PublishedSourceSensitiveEndpointsCarryPreBodyAdmissionMetadata'
  ];
  const results = [...report.matchAll(/<UnitTestResult\b[^>]*>/g)].map(match => match[0]);
  for (const name of required) assert.ok(results.some(row => row.includes(name) && row.includes('outcome="Passed"')), 'A required C# journey did not pass: ' + name);
  assert.ok(results.length >= 734); assert.ok(results.every(row => row.includes('outcome="Passed"')));
  for (const name of [
    'GoalHttpMatchesActualFastifyValidationOrderedHashesAndKnownOrUncertainReplay',
    'SpeedHttpCoercionUnknownFieldsAndOrderedJournalHashMatchActualLegacyRoute',
    'RetryHttpMatchesActualLegacyCoercionAndOperationIdentity',
    'AnswerHttpNormalizationAndOrderedJournalHashMatchActualLegacyRoutes',
    'MessageQueueAndStopHttpMatchActualFastifyCoercionOrderedIntentsModesReceiptsAndPages',
    'ChatLifecycleHttpMatchesActualFastifyCoercionDomainErrorsOrderedHashesAndRecovery',
  ]) {
    const batches = results.filter(row => row.includes(name));
    assert.equal(batches.length, 4, 'Incomplete HTTP fixture coverage: ' + name);
    for (let batch = 0; batch < 4; batch++)
      assert.ok(batches.some(row => row.includes('(batch: ' + batch + ')')), 'Missing HTTP fixture batch ' + batch + ' for ' + name);
  }
  assert.equal(results.filter(row => row.includes('RelayGatewayRejectsMissingOrAmbiguousClientAddresses')).length, 7);
  assert.equal(results.filter(row => row.includes('RelayGatewayInvalidPrivateKeysRefuseStartupBeforeOpeningState')).length, 5);
  assert.equal(results.filter(row => row.includes('RequestSourceAndGenerationAreCapturedBeforeAnyBodyParsing')).length, 4);
  assert.ok(results.filter(row => row.includes('ManagedDaemonCannotStartAnUnidentifiedProvider')).length >= 3);
  assert.ok(results.filter(row => row.includes('RealSyntheticDaemonCommandsEnforcePrivatePipeBoundsDeadlinesAndOwnedCancellation')).length >= 5);
  assert.equal(results.filter(row => row.includes('ValidHandshakeWithUpdatedProviderAllowsARead')).length, 7);
  assert.equal(results.filter(row => row.includes('MalformedHandshakeClosesOnlyTheOwnedTransport')).length, 11);
  assert.ok(results.filter(row => row.includes('PushBridgeStateStatusesAndEncryptedCallsMatchActualLegacyAcrossRestartAndSourceChange')).length >= 5);
  assert.ok(results.filter(row => row.includes('PushRootArrayPrevalidationMatchesActualFastifyForEveryMutation')).length >= 4);
  assert.ok(results.filter(row => row.includes('LatePushDeliveryCannotChangeReplacementRegistrationOrCrossRevocationAndSourceVerification')).length >= 3);
  assert.ok(results.filter(row => row.includes('PushShutdownRefusesNewRelayBytesAfterAHeldDurablePublication')).length >= 2);
  assert.ok(results.filter(row => row.includes('PushObserverMatchesActualLegacyQueuesQuestionsRuntimeAndSourceTraces')).length >= 17);
  assert.ok(results.filter(row => row.includes('NativePushSubscriptionSurvivesForegroundUnwatchAndRejectsOldInputAfterOwnerOrSourceChanges')).length >= 3);
  assert.ok(results.filter(row => row.includes('PushCompletionUsesProductionNativeAndDesktopHandoffQueueProjectionWithoutAnyWriter')).length >= 5);
  assert.ok(results.filter(row => row.includes('RelayEmptySchemaRecoveryCannotAddTablesToAnExistingForeignDatabase')).length >= 3);
  assert.ok(results.filter(row => row.includes('PublicRelayMatchesActualLegacyEnrollmentRotationReplayExpiryAndDeliveryReceipts')).length >= 5);
  assert.ok(results.filter(row => row.includes('FcmFixedOriginsNarrowSignedJwtDataOnlyAndFailuresMatchActualLegacyTransport')).length >= 11);
  assert.ok(results.filter(row => row.includes('ConcurrentRelayClaimsNeverDispatchDuplicatesOrAcceptConflictingCiphertext')).length >= 2);
  assert.ok(results.filter(row => row.includes('RefusedPinWithUnknownOriginFieldsUsesTheLegacyImmutableProofAndPreservesConcurrentChanges')).length >= 4);
  assert.ok(results.filter(row => row.includes('OfflineBackupMatchesActualLegacySnapshotsArchivesAttachmentIntegrityAndLastKeySemantics')).length >= 17);
  assert.ok(results.filter(row => row.includes('SnapshotChangedSourceLostOwnershipAndCapacityFailureCannotPublishOrEraseTheSource')).length >= 3);
  assert.ok(results.filter(row => row.includes('DictationNativeCredentialsStayBoundToCapturedIdentityAcrossTransientAccountChangesAndTokenRefresh')).length >= 3);
  assert.ok(results.filter(row => row.includes('DictationRevocationAccountSwitchAndShutdownDiscardLateTextAndDrainBeforeSourceRelease')).length >= 3);
  assert.ok(results.filter(row => row.includes('DiagnosticsRechecksRevocationAndSameAccountReconnectAfterStorageObservation')).length >= 2);
  assert.ok(results.filter(row => row.includes('EqualTimeLruOrderUsesLogicalAdmissionEvenWhenIdentityChecksCompleteOutOfOrder')).length >= 2);
  assert.ok(results.filter(row => row.includes('TrustedPcQueueHttpMatchesActualFastifyAuthorizationUnboundClaimsRichRecoveryAndOrderedReceipts')).length >= 35);
  assert.ok(results.filter(row => row.includes('PcRecoveryUsesProductionDesktopQueueFinalAuthorityOwnedLifetimeAndOriginalUploadPins')).length >= 6);
  assert.ok(results.filter(row => row.includes('StorageIndexReportsMatchActualLegacyWorkerWithoutChangingPrivateIndexesArchivesOrPayloads')).length >= 38);
  assert.ok(results.filter(row => row.includes('StorageMaintenanceHttpMatchesActualLegacySourceProofExactRefusalsClaimsAndFileExpiry')).length >= 21);
  assert.ok(results.filter(row => row.includes('MaintenanceUsesProductionNativeHistoryProofAndRetainsExactFilesReferencedByAnyClient')).length >= 8);
  assert.ok(results.filter(row => row.includes('HostShutdownAtEveryFramedDesktopWriterIsKnownOnlyBeforeTheFirstHeader')).length >= 16);
  assert.ok(results.filter(row => row.includes('FirstAndSecondCreationAndRenameWritersRecheckCapturedPhoneAuthorityAfterWaitingForTheActualWriter')).length >= 9);
  checked = true;
  });
  assert.ok(checked, 'The mandatory C# runtime gate did not complete.');
  let verified = false;
  await context.test('verify all legacy reverse readers and exact public client fixtures without redispatch', { timeout: reverseReaderMs }, async () => {
    const bridge = await verifyCSharpReceiptFixtures(fixtures);
    assert.equal(bridge.commands, 280); assert.equal(bridge.branches, 280); assert.equal(bridge.dispatches, 0);
    verified = true;
  });
  assert.ok(verified, 'The mandatory reverse reader gate did not complete.');
  await removeSuccessfulLegacyReceiptFixtures(fixtures);
});
