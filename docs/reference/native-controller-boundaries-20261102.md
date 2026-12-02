# Native controller boundaries — 2026-11-02

Owner: R07 / ADR 057 / native-controller-boundaries. The complete R07 finding is
locally accepted; production/publication and the other findings remain separate.

| Boundary | Final ownership |
| --- | --- |
| Auth/Session | Captured owner/client, per-connection refresh/pair jobs and permanent host binding in SessionRepository |
| Private state | Existing schema/key and serialized full-state/credential/attachment commits in PrivateStateRepository |
| History | TimelineCoordinator owns windows/lazy bodies; HistoryCoordinator owns supervised reads; ActivityCoordinator owns progress/details; MessageMediaCoordinator owns bounded volatile bodies; SubagentsCoordinator owns discovery/routes; repositories retain bounded parent/reading windows |
| Queue/Commands | Separate read and write owners, rich queue editor/recovery, exact send/stop jobs and durable receipts in QueueCoordinator/CommandCoordinator |
| Attachments | Connection-owned transfer phases, sources, slots, progress, cancellation and known-result metadata retry in AttachmentCoordinator |
| Dictation | Capture/transcription, microphone lifetime, retained audio/parts, draft/question/queue/goal targets and explicit finish/send in DictationCoordinator |
| Application | MobileGraph platform composition, plain MobileViewModel subscription lifetime, injected MobileExecution and application ReadObservationScheduler |
| UI | Focused immutable editor/queue/goal/question/history/activity/media/status/navigation/push data and narrow actions; root routes retain the facade and accepted callers have forwarding compatibility entry points |

Final local acceptance on 2026-11-02 passes 338 JVM methods and lint, 535 Node
checks, 41 strict OpenSpec items and all four matching native profiles: full 115,
lazy-history 5, project-create 3 and pending-confirmation 2 method executions.
Full includes the signed upgrade from the checksum-verified 0.11.30/code43 APK
and its matching 4685413 instrumentation; baseline and candidate raw results are
kept separately. The unchanged cold-start budget is 3000 ms; measured 1021 ms.
No launcher ANR recovery was used. Raw native record multisets exactly match
their feature receipts. All accepted 324 pre-R07, 434 pre-scheduler and 444
pre-History checks and behavior objects remain unchanged; 447 checks are current.
Checker/proof: .local/review-remediation/r07-check-final-evidence.mjs and
r07-final-evidence.json. The sequential runner logs are r07-final-{full,lazy,
project,confirmation}-native.log and r07-final-feature-check.log.

Feature source: 6ea385bf07e1099fa6654e405cdffc81ec1c962c9c36384fadcab2606a634777.
Product APK: 39d04e1ad56c6a31407ba6a75a8ed543626f595de5859275e21a5dc7fb88cf44.
Instrumentation APK: 9485aef13344bc4d157d537d43ec000652d8c81693ba1c13e7e3ca13d32e6a35.
The inspected 0.11.31/code44 APK retains dev.codex.mobile.debug and signer
ffbe3a9ce9c9accd7bd76550bd9720adba207dd4666a1e7939282d0cdc0e0872.
Debuggable, testOnly, allowBackup and global cleartext remain false. Existing
loopback-only test transport stays unchanged. Current security must bind these
same inputs/APK and complete Git history; rerun apk/security and feature-check
after final prose or a local commit before relying on that binding.

The remaining facade coordinates selection, application state and established
public actions; no arbitrary line/module count defines completion. Actual jobs,
guards, caches and persistence admission live at the feature boundaries above.
Controller nonblank lines are 2148/1176
before/after, including state/facade. No FPS or general speed improvement follows
from that structural measurement. No extra credential-bearing UI flows are added.

## Failure evidence and scope

ReadObservationScheduler owns visibility, actual loop identity, first-read
settlement and unchanged cadence/backoff through read-only ApplicationReads.
Cancellation before lazy dispatch stranded the old facade's waiter; a red facade
test and direct scheduler tests preserve that reproduction. Retirement settles
waiters without allowing old validation/finally to replace a new loop, and keeps
originating private cleanup alive. The mounted three-method application suite
passes in the final full run with real Keystore state and unchanged draft actions.

The first scheduler full run remains FAILED: refused snapshot persistence left
false Offline/Retry after attachment metadata had become durable. Raw flags and
the original assertion are retained in r07-observation-first-full-failure;
r07-read-storage-feedback-red.xml reproduces the actual state ordering. Snapshot
save failure is now local recovery, not source outage; not-modified repair clears
local markers while genuine network errors remain. Credential/command/attachment
admission stays strict. The final full run preserves all original assertions and
forces the same native interleaving. A prior ADB failure is still unexplained.

The preview was initially misread as an incomplete screenshot. Direct original
pixel reads corrected it: title/file/draft counts [4704,1472,3321] were already
present, identical to the final real-window guard. See
r07-frame-preview-correction.json. No product rendering defect was established.
The additional test-only guard preserves existing delivery deadlines and actions.

These candidate results do not claim original runtime/visual equivalence, live
cloud/ordinary Desktop behavior, physical ARM/acoustic acceptance or deployment.
R09, R10 and R08 follow independently in the review's recommended order. No
Desktop/proxy/VPN restart, live work-chat prompt, phone install, push or release
is authorized by this local architecture acceptance.

## Historical extraction checkpoints

The sections below retain intermediate provenance. Their pending statements and
older source/APK counts describe those checkpoints, superseded by final acceptance
above; they must never be reused as current-source delivery receipts.

## First extraction

The old controller was the authentication broker and mutable API lookup for all
37 authorized operations. A late generic 401 could run the old send lambda again
against the new host. A late current-poll revocation could clear newly paired
data, and a refused pair-save changed RAM state before its API/credentials were
durable. All three failed actual JVM tests on the unchanged old implementation
(r07-session-boundary-red.log; no live account, host or work-chat mutation).

AuthorizedSession now exposes a captured MobileApi receiver. SessionRepository
checks cancellation and the origin/server/account-namespace/device binding around
suspension, admission, retry and publication. Stable host pairing remains separate
from the PC Codex account. New connections own separate refresh admission; a
former noncancellable request does not block a newer host. The existing generic
401 recovery, durable refresh operation and explicit revocation behavior remain.

PrivateStateRepository owns the unchanged SavedState schema and one-file commit
gate through PrivateStore. It publishes new credentials only after save returns,
retains a known result for exact retry after refusal, merges intervening local
edits and rejects a stale restore. The actual encrypted implementation still uses
the same Keystore alias/file/no-backup policy; no secret migration or new platform
dependency is introduced. Existing main-safe storage/API operations remain, with
broader dispatcher injection/composition-root work still pending in R07.

Four facade regressions and six independent component tests pass alongside all
238 former JVM checks (248 total, lint pass). They cover noncancellable old errors,
parallel 401 coalescing, committed-token visibility, refusal/no repeated network,
new-owner progress during old refresh, same enrollment retry, cancellation and
late restore. The unchanged accepted permanent-pairing tests still run. A further
red facade test reproduced preferences edited during pair-save: activation
cancelled their deferred save, leaving the old theme on disk. Commit now persists
intervening changes before publishing credentials; recreation preserves them.

New mounted tests use the shipped screen/controller and real Keystore storage
with controlled old/new API owners. Their real current Job completion is awaited
before checking no cross-host send, no late private clear and exact retry after a
store refusal with concurrent preference changes. All three pass in terminal
runner 10017, together with 26 preserved native executions: the actual HTTP
vertical slice, four permanent-pairing runs and composer/queue/goal/locale cases.
They are included in full UI and composer-reference-only; this diagnostic does
not establish live PC cloud auth, original UI parity or full release acceptance.
Feature source 476a01b26b774dd0a8409e7dd7e515214eceeaedd2a3208b62e2c0b2b5ba53df;
APK fa9ab14298b55a77745ac02d922d96e8b1fdcd91e400471d051310db3199df19.
All 324 former baseline checks are unchanged; 13 ownership checks are mandatory.
The first native failure was a nonexistent test selector before send, corrected
to the actual send-message control without removing an assertion. SAST catch
formatting compatibility was repaired without exclusions or a relaxed parser gate.

## Event-window extraction

TimelineCoordinator owns its event-window StateFlow, polling, lazy body and turn
jobs, concurrency slots, cache merges/invalidation and retry/backoff. Its context
contains only selected reading data/capabilities/visibility; TimelineStorage offers
bounded latest-snapshot reads/writes. Commit and revocation callbacks preserve the
existing facade policy. It does not receive ScreenState, SavedState, controller
generations or its mutable job maps. The legacy pure helper/public facade entry
points remain, while the pure event merge accepts independent window inputs.

Two failing facade tests on the prior code prove concrete ownership faults:
current timeline revocation cancelled its own private clear, and two retired
noncancellable groups blocked new-chat admission. Each owner now has independent
slots, jobs and backoff. Replacement retires prior work; old cleanup targets that
exact owner's job. Lazy registration precedes execution. Private clearing retires
the feature except its originating read, allowing encrypted cleanup to finish.

Five new JVM methods (two facade, three independent component) preserve closed
outlines, request coalescing, cached rows through failed revalidation, explicit
retry, old/new admission, same-group late cleanup and suspending revocation cleanup.
All 253 JVM checks/lint pass. Two new mounted production-screen/real-Keystore cases
verify cleared durable credentials and a new window before old reads complete,
then wait for their actual completion before checking no replacement. Failure
captures contain synthetic UI and token-free state before Activity teardown.

Terminal 3453 passes the complete lazy profile (five actual executions); 7420
passes the wider history diagnostic (22 actual executions), 535 Node checks and
41 strict OpenSpec items. Both native reports and the mandatory lazy feature gate
bind to source 28ca26e6aefd8b3ced2fda22c045250ca153cfd484a70c9c6eabb360c2571c10,
APK 7d7db7688f9fda64d8da19119abb77c646a7aed4dfceb7a42559f8a4ba95e87c,
test bbdfb01c16d7078e6c1459107467267812c5e58012ad2745ba9e7656457c4bc9.
The closed/expanded synthetic captures were inspected. Existing nested HTTP
disclosure, byte/request bounds, anchors, command/image details, paging, child
navigation and live-work cases pass without removed assertions. This is candidate
functionality, not original runtime parity or the final publication aggregate.
All 324 HEAD checks and 13 preceding Auth checks remain; nine mandatory History
checks include both full and lazy UI profiles. Root history, activity/details,
media and parent/child caches still require their own extraction.

## Primary history, media and retained windows

HistoryCoordinator owns latest/earlier jobs, coalesced read admission and an
independent supervised owner lifetime. HistoryReadContext, HistoryStorage and
HistoryReadUpdates expose reading data and transitions, without ScreenState,
SavedState or controller jobs. Replacement invalidates the exact old request;
retiring a revoked owner lets its suspending private cleanup finish. Expected
API failures are reported once without cancelling sibling features. Existing
routes, missing-child guidance, paging, merges, projection-version checks,
attachment validation and saved snapshot bounds remain.

MessageMediaCoordinator owns its preview/cache StateFlow, bounded pending reads,
two concurrent loads, 8 MiB bodies, 16 MiB volatile bytes and 24 cache entries.
Pinned preview and release admission remain unchanged: cancellation retains its
slot until the actual old job finishes. Old-owner bytes/errors cannot publish
into the next chat, and current revocation can finish encrypted cleanup. No image
bytes enter private snapshots. RetainedHistoryWindows owns the existing parent
and branch caches, group key mapping and consumption/ancestry behavior. A refused
large child leaves the previous retained parent intact; branch admission is not
silently tightened. Actual app navigation remains in the facade for later work.

The first extraction run (86360) failed five existing characterization methods:
four expected failures escaped detached async work and cancelled siblings; the
additional scheduling boundary let a refreshed legacy event cache precede root
metadata, skipping persistence. Owned supervision and a cached-turn fallback only
while root metadata is absent fix those failures. All 253 unchanged JVM checks
and lint passed on runner 25459. Ten new direct component methods preserve
coalescing/failure isolation, replacement, revocation cleanup, memory/pin bounds,
parent retention and the legacy-cache race; the total is 263 with lint passing.

Two mounted production-screen/real-Keystore methods pass: primary-read revocation
clears credentials on screen/disk; an old noncancellable PNG completes after a
new chat's PNG/draft and cannot replace either. The actual thumbnail opens the
new preview. They are mandatory in full UI and included in the history diagnostic;
failure captures are token-free and pulled before Activity teardown. Existing
test entry points, assertions, deadlines and capabilities are preserved.

Terminal runner 96169 passes 24 history, two attachment and five lazy native
executions, 263 JVM/lint, 535 Node checks and 41 strict OpenSpec items. Independent
records and the lazy feature gate bind all three profiles to source
8fefb065ee8fc1cd530067719a3ad95b19e9398e6e2a414921b5fa02e50d8784,
APK bc8006a621b5dbcea4c73252ca7c8c159e7efa6569da2e4925e66bca12f6d350,
test e4bde80b4c06a46281c7627c35882f3a5a5ab8bbd4a5566dd5a343be1ad958c2.
Expanded group/image-preview synthetic frames were inspected. All 324 accepted
HEAD checks/features are identical; 13 Auth, nine Timeline and 12 reading checks
bring the baseline to 358. These diagnostics do not establish original runtime,
live cloud, physical-device or final four-profile/signed-upgrade acceptance.
Activity/details and subagent browsing/route composition follow in the next stage.

## Side observations and child routes

ActivityCoordinator owns current-page polling, three-failure/429 backoff and
explicit command details with independent request owners. Its data/storage ports
retain the same activity projections, four-entry/one-minute volatile detail cache,
64 KiB validation, source identity and response checks. Detail output is never
persisted. Phase/composer coordination stays an application callback. Current
revocation can retire the feature while its originating private cleanup finishes;
late old jobs cannot clear a replacement job or publish into a new chat.

SubagentsCoordinator owns opened-only discovery, bounded pages, polling, explicit
refresh and error recovery. Automatic refresh retains loaded pages; closing
stops reads. Route decisions retain exact direct-child/source eligibility,
read-only enforcement, cycle/depth guards, parent metadata and retained windows.
Cross-feature selection remains the application callback. Reading-position
validation, keyed anchors, disclosure limits and the twenty-position bound move
to PrivateStateRepository with the same stored fields. Questions keep an
independent lifecycle marker instead of borrowing activity's counter.

Runner 23738 first passes all 265 old/new facade characterization methods and
lint on the prior implementation. The extracted version also passes; seven
independent coordinator and two position methods raise it to 274. They cover
late cleanup, stale pages/retry, cache identity/expiry/eviction, suspending current
revocation and parent route/window bounds. The new mounted real-Keystore case
waits for actual old activity/detail/agent jobs, checks the current view, then
opens the real child control and returns to the independent parent draft.

A targeted real SessionRepository refresh then exposed a new extraction fault:
the broker committed compact-history support, but a flag captured before access
refresh still selected ordinary activity. Runner 87661 fails exactly that case
(275 tests, one failure), retained in r07-observation-capabilities-red.log/.xml.
Existing unchanged-capability refresh tests could not prove this transition.
Activity now resolves representation inside authorized dispatch using current
capabilities while the API/connection owner stays captured. This regression is
mandatory and passes beside all prior journeys; no old assertion was weakened.

Final runner 7140 passes 275 JVM/lint, 25 history, five lazy and two attachment
native executions, 535 Node checks and 41 strict OpenSpec items. Actual test
records, distribution bytes and the lazy feature gate independently match source
55ac6a96376930bf71911aa0550e60a04a55bdbccbdd09275c75e2de7a01d9eb,
APK 3c92e7b44ec7e4260b90633d613ffab9da1256c979f1838e888e69deb9f07922,
test 7b943bed4ad14bc279ec6ce4f9797eee5501435df17f329f889e521145cfc670.
All 324 HEAD features/checks, 358 prior boundary checks and the prefinal 370 checks
are retained. The mandatory baseline now has 371 checks. Expanded command/copy
and image synthetic frames were inspected. These checks do not establish original
runtime, live cloud, physical-device or final four-profile/signed-upgrade parity.
App-level observation scheduling, Queue, Attachments, Dictation and composition/
dispatcher work remain; this History boundary is not R07 completion.

## Queue and command extraction

Three public-facade regressions failed before replacement. Old send and queue
mutation cleanup unconditionally removed the same-chat entry belonging to a newly
paired host, admitting a second write while its first remained active. A command
network error followed by a refused private-state save escaped the error handler,
instead of retaining a recoverable operation. Runner 22563 fails two of 277 JVM
cases; 39814 fails all three new cases among 278. The original 275 stay green.
Token-free red logs/XML remain in .local/review-remediation/r07-dispatch-*-red.*.

CommandCoordinator owns the per-connection/per-chat command registry and immutable
request/retry intent. QueueCoordinator separates selection-owned reads/poll/backoff
from connection-owned mutations, preserving ongoing writes across chat/background
changes. Their contexts, observations and typed storage ports contain no facade
jobs, ScreenState or SavedState. Owners retire before cancellation; lazy jobs
register before execution and remove only their exact owner's entry. Old reads
cannot overwrite accepted edits or release a replacement read. Current revocation
retains its originating job long enough to finish durable private cleanup.

PrivateStateRepository retains the same private schema and operation IDs. Selective
settlement preserves independent drafts/settings and unsubmitted attachments.
Reserve-before-dispatch, known refusal, uncertain result, explicit same-payload
retry/review and matching source receipts retain their existing distinct rules.
Queue editor guards, rich representation support, ordering, polling/backoff,
recording targets and recovery actions remain. A refused save while handling an
API failure reports recoverable storage state without throwing an uncaught error.
This extraction does not introduce a new native delivery-journal protocol or claim
atomicity with upstream side effects; the existing BFF journals remain authority.

Runner 4152 passes all 278 characterization checks/lint after extraction. Nine
independent component/repository methods raise that to 287, all passing in the
completed r07-dispatch-components-android.log run. They exercise exact reservation
and payload retention, stale reads, owner replacement, explicit unknown-result
review, matching read-only receipt recovery and selective storage updates.
The mounted pair of real-Keystore/production-screen cases waits for actual old
job completion before checking the new owner's pending request/edit and disk.
They are mandatory in full UI and run in composer-reference-only. Terminal runner
19285 passes the entire full-profile suite: 102 actual native executions and the
required named full-profile feature gate. These include all eighteen production
adapter queue projections, actual authenticated synthetic BFF queue/edit/send,
real SAF uploads above two MiB, byte-exact retained files, EISDIR/capacity recovery,
questions, goals, locales and the prior Auth/History ownership cases. Runner 36672
passes 535 Node checks and all 41 strict OpenSpec items.

Independent readback binds the current baseline and actual instrumented outcomes
to source 3a394d0a1a3b834b20142b6e65fcf6577a60f7693abf5902ec4925b37b743563,
APK 6c7de1d4840a3241c5de5c720dcf5c590fe59f3d3666804b7dacb6aa69ed5abe,
test da10e083fef507dfac2d2b65271aafff1d4a018944d7ff171936cebba7096b86.
All 324 HEAD features/checks and 371 prior boundary checks are identical; 14 new
mandatory dispatch checks bring the baseline to 385. No old assertions, deadlines,
representation eligibility or capability flags changed. Current synthetic queue
edit, narrow actions and collapsed-history captures were inspected. This is
controlled native/Keystore and authenticated synthetic HTTP evidence, not live
cloud/Desktop compatibility, original runtime, physical phone, signed upgrade
or final four-profile publication acceptance. R07 remains open.

## Attachment extraction

Three public-facade checks first fail on the former implementation (terminal
81851, 290 methods/three failures; all 287 preceding checks pass). Removal waited
for a cancelled upload outside the tracked owner jobs, then authorized against the
newly paired host. A shared semaphore let two retired noncancellable transfers
block new-host admission even after the old job maps were cleared. Completed
metadata was published into SavedState and its retry source discarded before
the private save; a refusal therefore left a ready-looking, undurable file with
no retry. The existing large-upload retry test failed before completion and could
not cover that save boundary. Red logs/XML are r07-attachments-owner-red.*.

AttachmentCoordinator owns each connection's sources, two actual transfer slots,
progress, pending jobs and tracked cancellation jobs. Removal captures its
authorized API before waiting; retiring an owner cancels cleanup without granting
the next host authority. Removed noncancellable I/O retains its original slot
until actual completion; a new connection has independent admission. Late old
progress/errors/metadata cannot publish into its replacement. Explicit Uploading,
Saving, UploadFailed and SaveFailed phases retain a known completed result through
a refused metadata save; retry persists that result without another upload.

PrivateStateRepository commits completed metadata before publishing it and merges
intervening drafts/preferences/files before publication. Selective removal,
unchanged private schema/key, expiry, the existing streaming/legacy policy and
same-operation transfer retry remain. Feature context/storage ports receive no
ScreenState, SavedState, facade epochs or mutable job registries. The controller
keeps its public methods and projects the same attachment UI data. No new file
size limit, dependency or global tool is introduced. Volatile in-progress sources
and refused-save result caches are not a new process-restoration protocol.

The initial extraction exposed a Kotlin inference cycle in composition; explicit
component types fix it. All 290 JVM/lint checks pass on runner 46435. Six component
and two independent repository checks raise that to 298 on 4661; the same set
passes after the native test signature correction. They retain streaming identity,
actual slot lifetime, captured cancellation, late-result isolation, revocation
cleanup, removal during commit, refusal/idempotence and intervening private edits.
The former queue stale-read check now consumes the real mixed projection with
two preview attachments rather than the first text-only page. Existing entry
points and assertions remain; this strengthens the accepted rich-input check.

The first native attempt (45486) failed at JUnit class initialization: a final
screenshot Boolean inferred a non-void test result. No feature method executed.
An explicit runBlocking<Unit> fixes the signature without removing assertions or
extending waits. r07-attachments-native-first-failure.txt and
r07-attachments-send-native-first-failure.log retain that evidence. Three mounted
production-screen/real-Keystore scenarios are mandatory in full UI and run in the
composer-send diagnostic before its existing actual SAF/HTTP journey. Their
failure captures are token-free and pulled before teardown.

The next 37 native executions passed, but visual inspection found a stale shared
Retry after the file became ready. Direct metadata commits had bypassed the
facade's successful-save feedback. Runner 33552 reproduces this extraction
regression: one failure among 299 JVM methods, retained in
r07-attachments-save-feedback-red.log/.xml. The coordinator now reports a guarded
metadata-commit milestone to the same privateStateSaved policy used by persist.
It clears only the obsolete local-save marker, leaving unrelated failed reads
intact. The mounted metadata test explicitly provokes that marker and verifies
both durable ready/send eligibility and disappearance of the conversation Retry.
Earlier checks asserted file readiness but not the shared failure presentation.
The prefinal stale frame is retained as r07-attachments-stale-save-ready.png.

Terminal runner 44401 passes 299 JVM/lint, six native send/ownership executions
and 31 composer-reference executions. Runner 28184 passes 535 Node checks and all
41 strict OpenSpec items. Actual SAF multi-file selection, chunk upload above two
MiB, byte-exact PC retention, explicit send/history/relaunch, permanent-pairing
repeats, queue/goal/voice interactions and RU/EN/fallback menu checks remain.
Independent actual instrumentation, source/APK and security readback binds both
diagnostics to source
ebac91a5080028d2e349dfcb8fc6912f8c4c2b05526359f3904192b90c570b8e,
APK db3c52180e55d11f5103f3c1641c5b14cadb899cecf2ff493e6fd89e2d920a6c,
test 3ed281a655015f28b1f2ce579d48f39c313fbe18a84cab2373a9cfe8ccb37a15.
Proof: .local/review-remediation/r07-attachments-native-evidence.json. Error and
clean ready frames were inspected. All 324 HEAD checks/features and 385 preceding
boundary checks are identical; all 399 prefinal checks remain. Fifteen attachment
ownership/feedback checks bring the current baseline to 400. No assertions,
deadlines, source forms or capabilities were removed to obtain acceptance.

These are controlled native/Keystore plus authenticated synthetic BFF HTTP
diagnostics, not the final full/four-profile/signed-upgrade gate or live Desktop,
cloud, original-runtime or physical-phone acceptance. The private-store refusal
wraps real Keystore storage; it does not prove an actual phone disk outage.
R07 still includes Dictation and app-root/UI/dispatcher work. No production
restart, phone install, model prompt, push/release or R07 completion commit occurred.

## Dictation ownership

DictationCoordinator owns each recording attempt, capture/transcription jobs,
retained PCM, stable multipart IDs, successful part/transcript caches and explicit
finish/send intent. Its narrow context and insertion ports do not receive
ScreenState, SavedState or facade jobs/generations. Main drafts, queued text,
questions with selected options and goal UTF-8 limits retain their existing
behavior. Stop inserts editable text; only explicit recording Send requests send.
Failure, retry and capacity recovery cannot inherit that send intent or insert
partial text. Legacy main/question previews have separate connection-bound targets.

The physical microphone mutex deliberately spans connection replacement. Retiring
old noncancellable capture does not free the device before its actual release.
Late progress/transcripts/revocation/finally cannot affect the next attempt or
close its PCM. Current explicit revocation can finish suspending private cleanup
without cancelling the originating job. File/part bounds, silence behavior,
private storage and public facade signatures remain unchanged; R09 localization
and platform execution injection are still separate unfinished work.

All three added public-facade characterizations passed before extraction (302
JVM methods/lint, r07-dictation-characterization-android.log); no new original
dictation fault is claimed. The same checks pass after extraction. Eight direct
component methods retain multipart retry, cached capacity recovery, target/option
rules, malformed/empty responses, old/new ownership and revoked cleanup. All
310 JVM methods/lint pass (r07-dictation-components-android.log).

The first full UI attempt terminated at the ADB command for the low-space storage
scenario, before new voice ownership methods ran. It has no completed method or
fresh failure capture for that command. Emulator graphics errors were observed;
causality is unproven. Preserve r07-dictation-full-native.log and the ignored
r07-dictation-first-{full-failure.json,emulator.log,adb.log}. The runner now writes
partial instrumentation and token-free exit/signal/error/timeout metadata before
teardown, replacing stale output. No assertion, deadline, renderer or product
storage behavior was changed to pass the repeat. All eight existing storage
diagnostic executions then pass, including exact retained bytes through one
low-space refusal and four failed capacity probes.

Six voice diagnostic executions also pass: actual authenticated HTTP/AudioRecord
recording and recovery plus two mounted production-screen/real-Keystore ownership
methods. They wait for actual old Job completion, check old PCM closure/new PCM
retention, and preserve the independent new draft without an inherited Send.
Failure flags/screenshots are captured before teardown. The waiting, clean
transcript and recording frames were inspected. Native own checks remain mandatory
in the full profile; these scoped receipts do not turn the first failed full run
into a pass or satisfy final release acceptance.

Independent checker r07-check-dictation-scoped-evidence.mjs binds 14 actual native
executions, 310 JVM, 535 Node and 41 strict OpenSpec items to feature source
c69f18de9648d62d965cc22c57bb3122dce4b239d07ef5c95d2af29b6c989f8f,
APK c8761cfe5d2dbd79b0cec0fe1b8ad09acb9c25e844d2a938c76c83e9bb605c33,
test 8a88462144b07205802b46508589c58205a96efe65f7ab14468f5c253fbd6242.
Proof: .local/review-remediation/r07-dictation-scoped-evidence.json. All 324 HEAD
checks/features and 400 previous-boundary checks/features are identical; 13 new
dictation checks bring the baseline to 413. Security inspects 126 reachable commits,
180 product files, 202 npm and 168 Maven packages with the existing exact policies.
This is controlled native/Keystore and synthetic BFF HTTP evidence, not original
runtime parity, actual acoustic recognition, live cloud or physical-phone proof.

## Application action ownership — initial characterization

The remaining root answer dispatcher had unconditional answerJobs.remove(id) in
finally. A controlled old noncancellable answer completes after logout/re-pairing
and a new answer starts for the same chat ID; old cleanup erases that new slot.
Retry then dispatches its pending request again. The actual facade test fails on
the unchanged implementation with expected one request/observed two (311 methods,
one failure; r07-application-answer-red.log/.xml). No work chat is involved.

The root now registers its lazy answer job before execution and removes only the
current Job's exact map membership. Independent main/question text and pending
state remain. All 311 JVM/lint, 535 Node and 41 strict OpenSpec items pass after
the fix; the existing test assertions/entry points remain. Independent proof
r07-application-answer-jvm-evidence.json binds source
38ab456f8acdd719c747aef8f63f49339ddd00e3f30c8a6753759dbe8d6183e7
and preserves all 413 preceding features/checks; one mandatory guard brings the
baseline to 414. This root source still needs mounted/native and fresh security
acceptance. Voice receipts above refer only to their earlier inspected source.
Narrow UI, application root/observation and dispatcher work remains unfinished.

## Application composition and execution

MobileGraph is the application composition root. It constructs the existing
EncryptedStore, origin-bound HttpApi factory, AndroidPcmCapture factory and a
network-availability provider using only application context. Controller and
feature jobs retain ViewModel scope; the root does not own a global controller or
start a session. MobileViewModel is a plain ViewModel with injected creation,
preparation and subscription ports, no Android context/service lookup or platform
construction. MainActivity obtains it through the graph's factory and retains
lifecycle-aware collection. Network subscriptions close exactly once and queued
old callbacks cannot mutate a cleared model. Optional recording-cache preparation
moves to injected IO; failure keeps the existing later capture recovery.

MobileExecution selects production defaults at construction. HTTP body/stream
work, encrypted load/save, native capture, disk-backed WAV parts, media decoding,
file-export body work and the FCM service use injected execution. Existing
one-argument API/store/capture constructors remain compatible; production root
construction supplies the dependency explicitly. The encrypted schema/key/file,
same store commit gate, transport, capture/part bounds and export/revocation
policies are unchanged. No dependency, global tool or new module is introduced.
This is ownership/main-safety work, not measured FPS or original-runtime parity.

The unchanged 311 JVM/lint methods pass after extraction. Three plain-ViewModel
checks cover provider reuse, cancellation of an actual held old restore,
independent next subscription, retired network callbacks and optional preparation
failure. Two direct execution checks verify byte-exact file/WAV reading and HTTP
validation on the injected dispatcher before document/network access. All 316
JVM methods/lint then pass. Two new mounted production-screen/real-Keystore methods
also pass: old answer completion plus chat navigation cannot unlock/replay a
current answer, and clearing a plain ViewModel retires its own subscription while
actual encrypted operations run off Main on a supplied dispatcher. The test waits
for actual owner Job completion and checks the durable draft/pending payload.
Both methods are mandatory in full UI and included in composer-reference-only;
their token-free failure captures are pulled before Activity teardown.

Visual inspection after 41 passing prefinal native executions found an existing
misleading recovery warning beside an active answer after returning to its chat.
The old tests asserted job/controls, not that feedback field. An added facade
check reproduces exactly one failure among 317 methods (r07-root-answer-feedback-
red.log/.xml). The prefinal frame and proof remain r07-root-stale-answer-warning.png
and r07-root-prefinal-native-evidence.json. Draft restoration now uses one active
answer snapshot: a known running answer has no recovery warning, while finished
failure and uncertain receipt guidance remain. The strengthened mounted case
asserts that absence; the new JVM case also fails the request and proves the
existing exact-operation retry still succeeds. No assertion/deadline was removed.

Final logs r07-root-final-android.log and r07-root-feedback-verify.log pass 317
JVM/lint, 535 Node and 41 strict OpenSpec items. Sequential native logs
r07-root-feedback-{composer,dictation,media}-native.log pass 33 + 6 + 2 executions.
They retain real authenticated synthetic BFF HTTP, repeated pairing, queue/goal/
locale/editor behavior, actual AudioRecord/transcription recovery, image preview
and read-only file export. Clean busy-answer, retired-view, recording and file-reader
frames were inspected. Independent checker r07-check-root-evidence.mjs binds all
records to source
84ab023c49bfe01157375eaf4edd4e4ade5fbbf77011413692f682d94409421b,
APK bb7aee11fbb309c293552d77eeb18d640d5835005e8efc49e0c89a9234b2183a,
test 1f3a528fd6997c906016f58b14e871cce9ed3d28a8752f993ca7fe9044adf6df.
Proof: .local/review-remediation/r07-root-native-evidence.json. All 324 HEAD checks/
features and 414 preceding checks/behaviors remain; five composition JVM checks,
two mounted checks and one feedback JVM check bring the baseline to 422. Security
inspects 126 reachable commits, 184 product files, 202 npm and 168 Maven packages
under the unchanged exact policy. These scoped receipts do not satisfy the final
four-profile/signed-upgrade gate or prove live cloud/Desktop, acoustic recognition,
physical-device or original UI fidelity. R07 still needs narrow child UI contracts
and application observation scheduling; no completion commit or rollout occurred.

## Voice and media child contracts

Subsequent editor/navigation work is now implemented but under validation.
ComposerUi composes focused settings, queue, goal and dictation data from one
screen snapshot. QueueUi preserves the complete normalized rich page/editor and
the old current-selected-source phase precedence. GoalUi and QuestionsUi retain
their own draft/pending/recovery state and explicit commands. NavigationUi covers
quota/menu/subagents and creation/branch dialog actions. UiCompatibility preserves
old source entry points; production parents use the focused overloads directly.
The adapters remain command routing, not replacements for feature job ownership.

PushUi contains only public permanent host/device coordinates. PushRuntime's old
screen overload delegates to that typed binding; production settings uses it
directly. Stateless push controls receive five eligibility/status flags and four
actions; the Android route keeps permission/lifecycle/runtime wiring. Account/token
rotation does not create a different permanent push binding. Existing records,
keys, workers, channels and scheduling policy are unchanged. The new component
check exercises enable/retry/test/system actions and permission-disabled eligibility.

The initial editor/navigation implementation passed all former 321 JVM/lint
checks after fixing missing interface declarations identified by the compiler
(plugin toggling, nullable display-error clearing and the recording settings lock).
Five new EditorUiPortsTest methods and a third ChildUiPortsScenarioTest method
are now mandatory (434 baseline checks). All 326 JVM/lint methods, 535 Node checks
and 41 strict OpenSpec items pass in r07-editor-ui-checked-android.log and
r07-editor-ui-final-verify.log. The first new-test compile lacked the required
catalog coverage field; its fixture was corrected without changing production
policy. The completed r07-editor-ui-full-native.log passes 112 actual native
methods in the full production-shared-queue profile, with zero launcher ANR
recoveries. The independent r07-check-editor-ui-full-evidence.mjs reconciles all
current raw methods with the aggregate feature gate and unchanged preceding
428/HEAD 324 checks. Proof: r07-editor-ui-full-evidence.json, under
.local/review-remediation. Feature source
c75d0a171e4a37947c1a097cb9dd0a33389a44fcee801364acbc6541d3d6ec45;
APK 694c4da1f91b3cac4b70629fb5eae30b14d2dac56987889bed9c9d5edfe7bdcf;
test f94f03e39f28cd5a14c1c36482f8020733219082f940af399cd319e4b9c25d22.
Strict OpenSpec passes 41/0 in r07-editor-ui-final-openspec.log. Current security
covers 126 commits, 193 product files, 202 npm and 168 Maven packages; refresh
after final prose and independently recheck. Preserve the older 428-check
baseline and raw 70-method receipts in r07-ports-before-editor-ui.
The standalone voice fixture now includes its normal safe inset container and
asserts the whole error text is visible, retaining every accepted assertion.
The current voice/push fragment captures were inspected: voice error text is
below the status bar, and push enable/retry/test/system controls are visible.
They establish component rendering/actions, not original UI parity. The earlier
full ADB failure remains failed and unexplained; this new-source pass does not
reclassify it or establish its cause. Signed upgrade and the other three final
native profiles have not run on this checkpoint.
History child contracts, application observation scheduling and the final R07
four-profile upgrade/security gate remain unfinished.

DictationUi and MessageMediaUi now project public connection coordinates,
selected editor/preview targets and display state. They carry no access/refresh
credentials, private store, API or controller. The shipped recording controls,
permission/lifecycle handler, attachment tiles/preview, image-view row and file
links take narrow action interfaces. Permission/disposal/export callbacks ask
those ports for fresh owner data before acting, retaining existing guards. The
facade adapters route unchanged methods into the already-owned features.

Preview descriptor resolution remains in the projection boundary. Ordinary tile
projections do not scan history for a modal descriptor; the single modal requests
that resolution explicitly. Media bodies/maps remain shared bounded volatile
data; no copy of their bytes or additional history/network read is introduced.
Existing MainActivity/controller/test entry points and assertions remain; the
two direct component test callers supply the explicit projection/action port.

All 317 previous JVM methods and four new port journeys pass (321, lint pass),
alongside 535 Node checks and 41 OpenSpec items. The initial new fixtures failed
because a question was absent, an expected request confused display message ID
with native item ID, and a completed release was expected to erase the accepted
bounded cache. Corrected fixtures/assertions preserve those existing contracts;
these were not reproduced product defects. Keep the initial/intermediate logs.
ChildUiPortsScenarioTest additionally mounts the shipped children without a
controller/API/store and checks finish/send/retry, live-owner disposal, exact text
preview and explicit retry/close. Its two mandatory methods join full UI and the
composer-reference diagnostic. The repeated composer/dictation/media/image/history
diagnostics pass 35 + 6 + 2 + 2 + 25 native methods on one source/APK/test bundle,
including actual AudioRecord/recovery, temporary read-only export and all thirteen
HistoryReference methods. The combined checker also requires all 25 relevant
named history feature checks. Proof: r07-child-ui-combined-evidence.json; checker:
r07-check-child-history-evidence.mjs under .local/review-remediation.
Feature source f4cb3e5ec38220295f2cc2473a475af067d08a8db1146f5990099f5a790d7a97;
APK 1b5a83f67ef1356947c1747b5d067f683a8c855593f92a0b8f44c09068352481;
test f552e1a497b9ea6d5acade8ee4106a09dc48f4f61d848f7ca0a16d7adb8eecd2.
All former HEAD/414 saved checks and behavior remain; 428 checks are current.
Current security covers 126 commits/186 product files/202 npm/168 Maven packages.
Refresh apk/security after final prose, then independently recheck the proof.
Inspected actual recording, file-reader and image-preview frames. The standalone
voice-port fixture omits its normal parent inset container, so its error frame
proves actions only, not visual layout. These are scoped candidate receipts,
not original runtime, acoustic, physical-phone or full release acceptance.
The first native attempt failed in the APK/security binding before executing
current instrumentation: prose changed during the security input snapshot.
Retain r07-child-ports-composer-native.log; do not attribute this failure to
product assertions or emulator ColorBuffer output. Freeze docs as well as
product/tests/scripts/contracts during security/native runners and repeat the
unchanged scoped commands. The current passing receipts above come from completed
repeated commands; the first refusal remains failed and is not native coverage.

The official [Android architecture](https://developer.android.com/topic/architecture/recommendations)
and [state-hoisting recommendations](https://developer.android.com/develop/ui/compose/state-hoisting)
were read again on 2026-11-02. This applies their state-down/actions-up boundary without
adding modules or replacing working feature ownership. The required APKPure
version page could not open at .com; its [observed .net page](https://apkpure.net/ru/chatgpt/com.openai.chatgpt/download) lists 1.2026.300.
The user-required .com latest XAPK endpoint returns HTTP 403. The accepted
1.2026.293 reference is retained; no newer binary, source trace or original-runtime
parity is claimed. This extraction changes no labels, ordering or visual layout.

## Remaining scope and validation

Preserve the old public facade while extracting each feature's actual lifetime,
state transition and cancellation ownership. Do not move methods into files while
leaving all jobs/epochs on a shared controller port. A late completion/finally must
not erase another owner's state or remove a replacement job. UI receives narrow
actions/state; platform construction moves from MainActivity to an app root.
Inject dispatchers at blocking platform/data boundaries, keeping suspend APIs
main-safe. No arbitrary module/file-size target substitutes for these boundaries.

Keep the production serialized queue/goal/fork bridges, rich native Edit/save/
cancel/reorder/remove, lazy closed-body loading, questions, goal/fork controls,
separate drafts and all voice/attachment target cases. Run affected tests after
each extraction and the four matching-source UI profiles and signed upgrade at
R07 completion. Security/APK source binding (ADR 056) and all prior feature checks
remain mandatory. No BFF/Desktop restart, model prompt, physical install, push or
APK release is implied by an in-progress extraction.
