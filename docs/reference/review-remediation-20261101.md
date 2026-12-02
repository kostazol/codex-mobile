# Review remediation ledger — 2026-11-01

The user requests sequential remediation of all ten findings in
[the independent review](project-review-20261101.md). Keep this full scope through
continuations. Use one focused commit per item, preserve existing functionality,
and distinguish source verification from rollout and exact APK acceptance.

| Item | Current implementation status | Remaining acceptance |
| --- | --- | --- |
| R01 Command-journal durability | Implemented; six mandatory fault/restart checks and full Node/OpenSpec gate pass | Native integration/rollout with the eventual verified candidate |
| R02 Proxy authentication isolation | Implemented; five mandatory injection/real-proxy checks and full Node/OpenSpec gate pass | Native integration/rollout with the eventual verified candidate |
| R03 Non-debuggable distribution | Locally accepted: compiled/installed flags, signed upgrade, all four matching native profiles and aggregate pass | Production publication/installation not performed |
| R04 Attachment I/O concurrency | Locally accepted: nine mandatory concurrency checks, root gates and actual native multi-file upload/send pass | Production rollout and later fresh publication aggregate |
| R05 Safe journal/storage maintenance | Follow-up locally accepted in b4529fa: five unchanged original-code red regressions now green, 77 compatibility/594 Node/341 JVM/lint/45 strict pass; independent original probes dispatch once | Fresh final exact-source native/performance/security acceptance, then preserved-state production rollout |
| R06 Security delivery gates | Locally accepted; 23 mandatory checks, pinned real scanners, exact policy and source/APK delivery binding; Dependabot alerts enabled/read back | New workflow awaits publication; paid secret/code features/protection unavailable; R10 owns four reviewed advisory updates |
| R07 Feature/repository boundaries | Locally accepted: feature/repository/root/scheduler ownership and focused UI; 338 JVM/lint, 535 Node, 41 strict specs, all previous behavior/checks preserved (447 current) | Full signed upgrade and all four profiles pass (115/5/3/2 native executions); independent raw/source/APK/security read-back passes; final production/publication acceptance remains separate |
| R08 Release performance | Locally accepted on the exact 0.11.32 APK with both performance modes, signed upgrade, four native profiles and security | Publish the exact APK and verify production delivery |
| R09 Complete localization checks | Locally accepted in 7fcf123; Unicode/literal/format coverage, plurals, Android extraction policy and native RU/EN/fallback journeys pass | Preserved-state rollout and fresh final publication aggregate |
| R10 Dependency advisories | Locally accepted in b5f92a7; reviewed Ajv/stream updates, real framed-IPC/parser controls and fresh public-coordinate audits pass without advisory exceptions | Preserved-state rollout and fresh final publication aggregate |

## Exact Android 0.11.32 local acceptance

The final candidate passes 594 Node checks, 341 JVM methods and lint, 45 strict
specifications and four native profiles (122/5/3/2 executions). The signed upgrade
from 0.11.30 preserves the existing package, signer and application state. The
earlier full runs failed in dictation ownership and queue submission. Both passed
separately and in the final full run. The earlier failures are retained and their
cause is unconfirmed. No assertion was weakened. Both performance modes pass
with 60 runs and 60 traces on the controlled emulator. Physical performance
was outside this measurement. Independent verification archived 446 files and
bound the results to APK SHA-256
60740b28e34924725b718b057677833d7199c06431273160a80119d8f2308de8.
All 518 earlier feature checks are retained among 523 current checks.

## Current acceptance boundary — 2026-11-03

The latest R08 LOCAL PHASE is accepted independently: source
9bbf450689083530a813ea2e492c39087dfa52185d5a633f810a445fb325a6c9 passes 582
Node/44 strict and four actual native entry/distribution methods. Stable names
for only exact inferred external APIs fix the Kotlin bridge mapping failure;
all other code remains eligible for R8/obfuscation. Installed protections,
identity/signature and the unchanged 3000 ms budget pass (796 ms). Fresh
security covers 202 npm/222 Maven coordinates. The 850-file
r08-stable-api-entry-accepted archive preserves 722 exact inputs, raw records,
current APK/test/security and all original 471 feature objects (511 current).
Official current R8/D8 profile/mapping inspection passes; the actual incompatible
legacy graph is still refused. R08 remains incomplete until full current
performance/CI admission, both controlled modes, all four native profiles,
signed upgrade and final frozen-source/security acceptance pass.

Latest R08 feature source 59bb10e1173dcb04a42715f413ad483499cacd9aad8d7452ac9c2b34dcda4d43
passes 574 Node/44 strict and 341 JVM methods/48 suites/lint. The actual current
R8 app/minified test APK build passes after aligning the audited shared 1.2.0
future adapter. Fresh Gradle output ordering and real R8/D8 preflight pass all
three exact profile anchors. The optimized app cold-starts in 772 ms, but its
AndroidJUnitRunner crashes before any native test because an inlined app
tracing API is unavailable to the external test code. Current source/security,
actual artifacts and zero-method failure are independently preserved in the
758-file r08-runner-linkage-failure archive. This remains a failed native cohort;
it cannot replace four-profile, signed-upgrade or complete performance admission.
Keep R08 open and its existing accepted assertions intact.

R09 and R10 are complete local checkpoints, not pending implementation. Their
independent r09-final-evidence.json and r10-final-evidence.json readbacks retain
all earlier feature objects and exact native records. R10's immutable
.local/review-remediation/r10-final-accepted archive has 777 hashed files, 471
accepted feature checks, 542 Node checks, 341 JVM checks/lint, 43 strict specs,
and full/lazy/project/confirmation native counts of 122/5/3/2. Its signed upgrade,
unchanged 3000 ms functional startup budget and source/APK/security binding pass.
Publication and production replacement remain separate from this local evidence.

R08 remains uncommitted and incomplete. Its first complete app-profile collection
produced 3673 union rules, but 41 serializer descriptors refer to app_profile,
whereas the shipping variant used app_preview. Both native methods passed; this
does not make their variant-specific rules suitable for packaging. The exact
producer and output are preserved in r08-generated-variant-profiles (741 hashed
files, 708 original inputs). Normalize only main Kotlin compilation identities
to codex_mobile and collect actual native rules again; do not rewrite raw rules.
The new parser's old implementation fails the mismatch control, and all 34 scoped
controls now pass. Current partial verify passes 563 Node checks and 44 strict
items, preserving the original queue fixture bytes. Current JVM/lint passes
341 tests, and actual compilation independently verifies shared metadata and
serializer signatures across all five main variants. All 471 original feature
objects remain unchanged (492 current checks). R08 native profiles,
optimization/performance and final delivery acceptance are still incomplete.
The corrected producer subsequently passes both native methods and independently
archives 760 hashed files/711 original inputs. Its union has 3558 real rules and
all actual serializer descriptors use codex_mobile. Fresh packaging, R8/shrinking,
current measurement and final native/security admission remain required.

Operational follow-up on 2026-11-02: at the user's explicit server-start request,
the stopped installed 0.166.0 daemon and BFF were started normally. Backend source
matches 5a32712; a private verified pre-start copy was retained. Health and an
account-guarded PC read pass, anonymous session access returns 401, and the five
existing device/queue/journal/claim/upload JSON files remain byte-identical.
See handoff and .local/review-remediation/r07-server-restored.json. This is
operational recovery, not the remaining complete rollout/phone acceptance gate.

## R07 local acceptance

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

The focused boundaries and preserved failures are recorded in
native-controller-boundaries-20261102.md. The first failed full run remains failed;
the final full run independently passes the strengthened original recovery check.
The older separate ADB failure is not explained by a successful rerun. Final
production rollout/publication remain separate. Continue with R09, then R10 and
R08, following the report's implementation order rather than combining changes.

## R06 local acceptance

Terminal runner 50548 passes full integrated verify: 535 Node checks, 40 strict
OpenSpec items, 18 production queue/seven goal projections, 238 JVM/lint and
current/history/SAST/OSV. It then passes the final native composer diagnostic.
Its 26 actual instrumentation executions cover HTTP, repeated permanent pairing,
permission/queue controls, goals and RU/EN/fallback; all pass with feature source
bb4612e2592406a2b51cac0234511c76a6a251b212ef667cff640a402475b1d9.
The inspected non-debuggable APK is
218cb98da9e7b9561d5de0fa515fd0d7128c3e34d6dda5c7d4d0e461a17aaaac,
with the original installed identity/signature and existing transport policy.

Actual current/history secrets and strict 168-file product SAST have zero
unreviewed matches across all 126 pre-amend commits; 31 lower-confidence/informational locations remain in the
audit list. All 202 public npm and 168 resolved preview/release Maven packages
are queried; four exact R10 advisory exceptions expire 2026-11-09. Two exact
public/test value exceptions expire 2027-02-01. Raw source/matches remain private.
The policy rejects incomplete/unknown HTTP 200 query results, parser/coverage
failure and stale source/history/APK evidence. Old accepted checks are retained.
The exact-fingerprint regression first proves both ordinary native scans can be
suppressed, then the gate detects those values through isolated scan roots and
an exact-ref private Git mirror. An actual detached-HEAD/remote-ref-only probe
also passes. This replaces the insufficient wildcard fixture without removing
or renaming the accepted scanner test.

GitHub Dependabot alerts are now enabled through the existing admin/repo access;
GET readback is HTTP 204 and the four known medium alerts appear. The earlier
admin:repo_hook warning was not a blocker for this endpoint. Secret/code features
and branch protection remain separate unavailable/disabled platform capabilities.
No visibility, billing, permission/scope change, source push, release, production
BFF replacement or physical-phone install occurred. Local security evidence is
refreshed after the focused commit; the final publication aggregate is still
required after R07–R10. See ADR 056 and security-delivery-20261102.md.

## R01 implementation evidence

R05 final local acceptance: terminal runner 25397 passes 512 Node checks, 39
OpenSpec items, 238 JVM/lint, seven real-file native recovery phases and the SAF
large/multi-file send/recreation journey. Exact source:
ab2f3742daf7969c2e3701df913df842e065e5ece453672d09cc2bf91b4d4e25.
The 17 source-aware maintenance checks reproduce/fix idle-empty-queue deletion
without history proof, preserve all observed paths across 256-item batches and
protect new reservations from stale results. All former accepted checks remain.
The 15 snapshot checks include a real restored QueueClaims state and unknown
command/branch no-replay. A redacted Gitleaks scan of all 51 changed/new files has
zero findings; this does not replace the pending R06 full-history/SAST/CI gates.
No production replacement or publication is claimed. Rollout stays coordinated
with the earlier local fixes and requires preserved private state/exact receipts.

Latest R05 snapshot acceptance: all 15 new mandatory Node checks pass and runner
69280 finishes the complete server gate (495 Node, 39 OpenSpec and existing
production queue/goal projection checks). Four hardening checks fail on the prior
ignored prototype, rather than relying only on the new implementation's positives.
The typed `storage-backup` command proves actual same-namespace restore of permanent
credentials, unknown command/branch no-replay, pinned file bytes and claim input.
It refuses existing/unverified ownership, changed source, missing/corrupt archives,
bad completed references and linked paths. No production snapshot/replacement has
occurred. This accepts the tool, not the remaining source-aware maintenance/rollout.

Latest R05 capacity acceptance: runner 97618 is terminal with 480 Node checks,
39 OpenSpec items, 238 JVM tests/lint, seven native storage-fault phases and SAF
multi-file/send/recreation. Both native receipts bind to source
89e5489dba520bd4f24a9ef43ef4cabf999559416d3a86ab3fca6b031d293cdb.
Actual low-space and measurement-outage recovery preserves the original transfer
and exact bytes; the outage covers all four existing native HTTP retries before
the explicit Retry. The capacity/diagnostics changes are promoted, not deployed.
The three-check offline snapshot prototype remains ignored pending strengthening.
No production replacement or R05 focused commit has occurred.

Latest R05 root acceptance: terminal runner 24562 passes 464 Node checks, 39
OpenSpec items, 238 JVM/lint, the five native queue/attachment file-fault phases
and SAF multi-file/chunked upload above two MiB with exact protected bytes and
recreation. All bindings use source
9e37bd291e9c113f0d66599b0c815e2493d551760e3371066684e7b7e5e6f53a.
The new pre-owner storage refusal first failed Node/JVM checks; post-owner unknown
outcomes and failed refusal cleanup remain independently tested. This does not
accept R05 capacity/maintenance/backups or replace production. The six-case disk
reserve prototype is ignored and not part of these root results.

Current R05 promotion evidence: runner 51620 completed 444 Node checks, 39
OpenSpec items, 237 JVM checks and lint. Real-file auth/branch/queue failure and
indexed archive checks are mandatory baseline entries. The prior prototype
entries below record chronology, not the current promotion state. The exact
pre-owner queue refusal first failed native StateTest; the implementation now
clears only that known refused intent and preserves unknown sends.

The new native recovery fixture adds an actual runner-owned file blocker around
the production BFF claim writer. Its independent HTTP check passes. Two native
phases are mandatory full-profile checks, with an isolated diagnostic flag;
emulator acceptance passes in runner 94156. It uses a synthetic source owner, not live Codex
or a claim of original UI equivalence. APKPure now lists 1.2026.300 (observed
2026-11-02 on its [version page](https://apkpure.net/chatgpt/com.openai.chatgpt));
the accepted 1.2026.293 reference is retained. No UI fidelity or new reference
acceptance follows from these storage checks.

Fresh root verification after those additions passes 445 Node checks, 39 OpenSpec
items and all 18 production queue projections (terminal runner 16172). This is
additional R05 progress, not completion of the general storage finding.
The separate upload candidate reproduces eight failures on the root store and
passes all eight, 53 existing composer/attachment checks, and four further schema
migration/interrupted-maintenance cases. Virtual-host TypeScript checking also
passes. It remains ignored/unpromoted pending pre-/post-owner error classification,
pending retention review, capacity and native upload recovery. Current production
and root AttachmentStore remain unchanged by that prototype.

The new HTTP/real-file tests failed all five original cases on the old code
(`.local/review-remediation/r01-red.log`). CommandJournal now commits immutable
durable snapshots before dispatch or acknowledgement. A failed initial save leaves
no phantom in-memory unknown. Known unsaved outcomes occupy a separate settlement
map: exact retries persist them, never repeat their work. A reboot losing that
volatile settlement retains the durable unknown reservation and cannot replay.
Queue reconciliation follows the same boundary and keeps payload/device binding.

The API returns retryable HTTP 503 `operation_storage_unavailable` on a failed
commit; accepted/refused results are returned only after persistence. Schema 1 and
existing wire shapes remain compatible. The private-file writer flushes data
before replacement and the parent directory on POSIX; Windows directory-fsync
limitations remain explicit. No destructive cleanup or receipt expiry was added.

Six named `commands.journal-durability` checks cover reservation, completion,
concurrent retries, durable refusal, queue receipt reconciliation, EISDIR, ENOSPC,
ambiguous replacement and reopen. Focused existing composer/shared-queue tests and
the full `scripts/mobile.ps1 verify --bff-only` passed (385 Node, 39 OpenSpec).
The running BFF was not restarted and remains on its previous loaded build.
No new APK, upstream write probe, GitHub push or release has occurred.

R01 focused commit: `1860d7b`.

## R02 implementation evidence

Three of four original injection checks failed on the previous implementation
(`.local/review-remediation/r02-red.log`); the forged-header negative case stayed
green. Auth now classifies validated login input against local host state before
calling the native identity source. Unknown credentials consume only a failed
socket-peer budget. Valid devices, live enrollments and exact cached replies have
separate credential-scoped limits. Issuance still revalidates under its serial
gate; permanent device keys, one-use enrollment, revocation and host scope stay.

Fastify proxy trust remains disabled. Tests exercise two actual clients through
one real HTTP proxy, exhausted anonymous and valid-device budgets, minute recovery,
exact pairing retry and explicit revoke. A remote peer with forged loopback
headers and a valid synthetic admin secret is still denied administration.
Twenty-eight affected existing/new auth checks passed; the final five-check suite
also passed on real/injected HTTP. Full `scripts/mobile.ps1 verify --bff-only`
passed with 390 Node cases and 39 strict OpenSpec items. No production restart,
native account mutation, device credential rotation, push or release occurred.

R05 follow-up must also fault-check other private stores (auth issuance, branch
checkpoints and queue claims) before claiming general durable storage acceptance;
R01 evidence is deliberately scoped to CommandJournal.

Continue with R03 as a separate commit. Do not use the old native feature receipts
for a changed candidate: rerun exact-source native gates before release/rollout.

## R03 implementation and pending acceptance

The new installed-target test reproduced FLAG_DEBUGGABLE on the previous build
(`.local/review-remediation/r03-red.log`, copied assertion in
`r03-debuggable-reproduced.txt`). Preview now inherits release, disables debugging
and excludes Compose tooling/test hosts. Existing fixtures render in MainActivity;
no accepted assertion is removed. The application ID and original signing
certificate remain unchanged. Local transport resources preserve only the existing
exact origins independently of debugger access; remote HTTPS is unchanged.

The wrapper inspects the compiled manifest and verified certificate, rejects
unsafe candidates or incompatible upgrades, and binds receipts to the new preview
app/test APK paths. A real temporary Git test additionally reproduces/fixes the
old source-digest crash on an unstaged manifest move, keeping deletions/new files
covered independently of staging. The four Node additions and two installed-target
checks are mandatory baseline entries. Full Node/OpenSpec currently passes
(394 cases, 39 items; `.local/review-remediation/r03-verify.log`). Android and
signed-upgrade acceptance remains in progress; no R03 rollout/release is claimed.

The first full native run passed signed reinstall/process/offline recovery,
installed-target flags, all 18 queue-compatibility methods, voice, status, push,
storage concurrency and the 13 history fixtures, then failed timeline readiness.
Do not count that run as full acceptance. A focused rerun captured a valid session
and selected/stored chat-06 with history error "Wait one minute before retrying."
(`r03-first-native-failure/DesktopHistory-rate-evidence.txt`). MainActivity fixture
startup contributes real reads, so the existing device-window wait moves after
the fixture cohort, before real history journeys. Limits and 15-second assertions
remain unchanged. The focused history diagnostic also checks subsequent timeline
restoration; current verification is continuing from this concrete cause.

The next focused run passed the network boundary, then exposed the newly chained
timeline diagnostic's old reading anchor. Its final captured evidence proves
followLatest=false at chat-01-turn-27, sourceHasTerminal=true, and readableTurns
containing only turn 27. The test now uses the actual enabled latest-message
button before checking latest-turn order and uses the same expanded row set as
the renderer. It retains all source-order, older-detail, child-return and draft
assertions and the 15-second bounds. The complete focused history run is green:
13 fixture methods plus Desktop hierarchy and timeline over real synthetic BFF
HTTP (`r03-ui-history-anchor.log`). Full final acceptance is now running through
`.local/review-remediation/run-r03-acceptance.ps1`; it stops on any failed stage.

R06 follow-up: include dependency manifests/locks and build-read public config in
source-input receipt coverage, beside the already covered implementation/runner
paths. Do not treat an unchanged APK as evidence for unchanged BFF dependencies.

The next full run passed hierarchy, timeline, viewed images and top paging, then
failed the child-navigation setup. The focused history chain reproduced this and
captured selected chat-01, an earlier target at turn 30 and history error "Wait one
minute before retrying." The generic paging helper now detects the current bottom
recovery surface and emits state/screenshot before teardown, retaining its old
positive pointer/visibility/order assertions and time bounds. Split read-heavy
history and independent child/live-work journeys into separate rate cohorts. The
new focused chain includes both before another complete acceptance attempt.
That chain now passes every stage, including child recreation/parent reading and
draft return plus live-work visibility (`r03-ui-history-cohorts.log`). The final
Node/JVM/signed-upgrade/four-profile/aggregate sequence is rerunning on these frozen
source inputs. No failed full run is counted as acceptance.

The next full run passed child/live-work and question/answer journeys. Its media
scenario exposed an overly broad new paging diagnostic: the expected missing-image
error shared the bottom surface, while history/earlier/older errors were all null.
The helper now reads the requested page's own error, keeping the legacy target
error/visibility/pointer assertions. Historical media preview, missing-image state,
paging and read-only export all pass in `r03-ui-attachments-specific.log`.

Preflight of the remaining changed fixture hosts reproduced a rate refusal in the
queue scenario after QueueLayout. Its API assertion helper already waits 400 ms;
keep those fresh observations and their deadlines. Move the existing full-run
rate-window wait after layout fixtures, before the real queue workflow, and use
the same boundary in the short diagnostic. Report measured accumulated cooldown
rather than the obsolete fixed 180000 ms. Remaining fixture preflights and complete
acceptance now run through `run-r03-preflight-and-final.ps1`, stopping on failure.
Queue layout plus the full unchanged queue journey now passes
(`r03-ui-queue-layout-preflight.log`). Composer preflight then failed before app
testing because its ADB socket stopped answering. The old one-device daemon log
also showed non-target emulator-5554 transports: installed ADB help and
[upstream](https://android.googlesource.com/platform/packages/modules/adb/+/refs/heads/main/client/main.cpp)
confirm --one-device only restricts USB. The runner now disables emulator/USB
scanning and mDNS auto-connect in its child environment, relying on the owned
emulator's registration at its private server port. A runtime scope guard checks
only emulator-5580 before installation/data clearing and records adb-scope.json.
The installed Windows ADB rejects an explicit hostname in -L, so retain its
supported tcp:port socket form. The retry passed transport scope/startup; do not
attribute the original socket failure more precisely than the captured evidence.

The isolated composer preflight passed permanent pairing and the eight editor
journeys, then failed the exact silent-reset pixel comparison in Feedback. Unlike
the former generic test host, MainActivity enables edge-to-edge; the bare 24-dp
waveform fixture was mounted at the window origin. Put only those waveform
fixtures inside a full black safe-drawing viewport, retaining the quiet-speech
change threshold, every exact reset pixel assertion and the long-recording checks.
An added bounds assertion rejects placement behind the actual status bar. The old
failure is archived as `r03-first-native-failure/ComposerFeedback-before-safe-window.txt`.
That safe-window attempt still failed, so inset placement is not a demonstrated
cause. The next attempt failed earlier in PermanentPairing on a missing pending
refresh ID; preserve its assertion and capture token-free error/attempt state.
Current `r03-ui-quiet-wave-pixels.log` isolates the quiet/reset method and saves
the three PNGs plus exact coordinates. Pinned Compose 1.10.0 sources from official
Google Maven already wait for hardware frame commit, so do not add a speculative
redraw fence as a claimed fix. No production renderer or recording behavior changed.

The isolated zero-level redraw reproduces the same 1,078 changed edge pixels
without speech or a target reset, at unchanged bounds and hardware rendering.
Its PNG is exactly equal to the eventual reset PNG (zero differing pixels); the
first paint differs only by up to 4/255 in antialias coverage. Archive:
`r03-first-native-failure/QuietWaveform-zero-redraw.txt` and the three quiet PNGs.
The fixture now primes a real zero-level progress sample before taking its silent
reference, asserts a second zero repaint is exactly equal, then retains the quiet
speech threshold and every exact reset pixel assertion. It adds no color tolerance,
sleep or production rendering change. Current composer preflight/final chain is
tool session 26527; acceptance remains unproven until every stage passes.
That preflight now passes permanent pairing, all eight composer reference methods,
all six feedback/goal methods and all three locale methods. Fresh exact-source
Node/OpenSpec verification passes 394/39; JVM/lint also passes. The same live
orchestrator has started the complete signed-upgrade UI profile. Keep source
inputs frozen and poll 26527; no publication or production replacement occurred.

That full run passed signed data restoration, installed target flags, all queue
compatibility, voice/status/push/store/history/child/live-work cohorts and normal
question/answer, then stopped on QuestionHistory. The added paging diagnostics
assumed every AndroidComposeTestRule exposes its Activity, but an empty rule's
provider intentionally throws. QuestionHistory owns two explicit ActivityScenario
launches. Pass each launch's actual controller to the helper, retain guarded lookup
for regular rules, and capture failures without calling a throwing provider.
Every original semantic/coordinate/paging/answer/relaunch assertion and deadline
remains. The failure is archived under `QuestionHistory-empty-rule-activity.txt`
and `full-before-question-activity-owner.log`. New preflight/final chain is session
78755 (`run-r03-question-and-final.ps1`); do not count the old failed run as accepted.

That full run passed question history, historical media, queue layout/actions and
the actual SAF multi-file above-two-MiB byte-exact upload/send/relaunch path. It
then reproduced the prior intermittent PermanentPairing failure. Its captured
state shows refreshAttempts=1 and persistedRefreshPending=false despite the
recoverable refresh error. The new controlled-cancellation JVM case reproduces
this deterministically: cancelling the first poll's pending-ID write leaves the
ID only in memory, and the old retry skipped save because the ID was non-null.
The assertion fails with the actual request UUID versus null on disk
(`r03-cancelled-refresh-red.log`, archived CancelledRefresh-before-fix.xml).
Always persist the unchanged pending ID before refresh dispatch. Add the native
controlled-cancellation/actual EncryptedStore variant and require both names in
the permanent-pairing baseline; retain every older visible key/draft/recreation/
revocation assertion. New source invalidates the old APK/hash/receipts. Session
57910 runs the JVM/lint green check before another fresh native acceptance chain.
That check now passes all 236 JVM cases and lint. Rebuilt candidate SHA-256 is
2171a211073e1097286acac14de9ea613cfc5166f99db9b10977021e8a13d5c9, still 0.11.31
(44), same installed ID/certificate and hardened flags. Live session 46280 runs
the composer/pairing preflight (including controlled cancellation and three
additional bounded pairing repetitions), then the full final sequence. Freeze
the new source tree and require fresh four-profile/aggregate receipts.
That preflight now passes both native permanent-pairing methods four times
consecutively, plus the unchanged composer/goal/feedback and RU/EN/fallback cases.
Fresh exact-source Node/OpenSpec passes 394/39; JVM/lint passes with 236 cases.
Session 46280 has entered the full signed-upgrade profile. This is current
verification in progress, not aggregate acceptance, rollout or publication.

The above session is now terminal (exit 1): full acceptance passed through
question history but failed at the external attachment reader. Archived logcat
proves an off-screen chooser click at (108, 3666) on a 1080 x 1920 display; the
accessibility label existed but its non-clickable view had not entered the touch
viewport. The test now waits for both the label and enabled clickable ancestor
inside the display on each open. Optional Just once is observed during the
unchanged five-second reader-result deadline. All byte, separate-UID, read-only,
unique-URI and revoked-permission assertions remain. Add chooser bounds/hierarchy
to failure evidence. Focused and full exact-source reruns remain required.
Focused run 58708 passes both VerticalScenarioTest and the complete attachment
journey, including separate-reader bytes/read-only/unique URI/revocation. This
closes the diagnosed off-screen test-action defect; the full seven-stage
exact-source gate is still required.
Fresh runner 56733 passes Node/OpenSpec and JVM/lint, installed flags, voice,
queue compatibility, history and children, then its QuestionAnswer raw HTTP read
fails with 401 after the UI has acknowledged the answer. The verifier used a
disk token outside the controller's auth mutex. It now retries a rejected read
only after the real controller persists a different token under the same host,
device and permanent credential. Otherwise retain the original failure. Add an
isolated question-answer profile with deliberate synthetic access rollover and
require token-free credentialChanged=true evidence. No token lifetime extension,
answer-deadline change or removal of the exact remote answer assertion. This
controls the suspected race; the original failure's precise timing remains
unproven until the new evidence is observed.
Controlled preflight 87364 now passes all four native classes. Its diagnostic
records a real 401 unauthorized with beforeExpired=false, followed by
credentialChanged=true and pendingRefresh=false; the exact independent remote
answer and cold relaunch assertions pass. This validates controlled credential
rollover, not a trace proving the historical failure's exact interleaving. A
fresh seven-stage/four-profile gate remains required before accepting R03.

## R03 exact-source local acceptance

Runner 65560 completed all seven final stages successfully: 394 Node checks,
39 OpenSpec items, 236 JVM checks/lint, full signed upgrade, lazy-history,
project-create, pending-confirmation and aggregate feature-check. All named
required behavior remains present; no skipped/todo record substitutes for it.

All four native receipts have the same input bindings:

- Product APK: 2171a211073e1097286acac14de9ea613cfc5166f99db9b10977021e8a13d5c9.
- Instrumentation: 1f2ba8db819cea75f9dd4c490f6391c59b62e94bddaca3dbb7fd871b720cfa38.
- Source inputs: ab3176b04a181db78ba23688f49e81d61559ac6a263046a99c3befae3e77d364.
- Feature baseline: faef0cf2931ef978e3338b9f4ee4afbb045306a7716a982d5b4cd4c40f89f85b.

Version 0.11.31 (44) preserves the installed dev.codex.mobile.debug identity and
certificate ffbe3a9ce9c9accd7bd76550bd9720adba207dd4666a1e7939282d0cdc0e0872.
Actual compiled/installed debuggable, testOnly, allowBackup and global cleartext
flags are false. The 0.11.30 signed upgrade preserves encrypted state/drafts/queue;
full positive file/voice/question/history/goal/branch/queue journeys pass. Cold
start is 819 ms against the unchanged 3000-ms budget; no launcher ANR recovery.
Physical acoustic/network switching and original-runtime visual equivalence are
not established by this synthetic emulator gate. No production restart, GitHub
publication or physical-phone installation occurred. The exact APK and checksum
are copied to ignored artifacts/codex-mobile-0.11.31-preview.apk[.sha256].

## R04 isolated reproduction before implementation

After R03 commit 051e815, the reviewed candidate is promoted to the root with
strict hash guards. The accepted R01 journal prefix is unchanged. The original
eight checks remain, with a ninth proving an already-queued same-transfer retry
runs after the first verifier's read failure instead of inheriting its error.
The shared full-suite/native-send helper retains real SAF, exact retained bytes,
history/recreation and rate-window checks. Fresh root Node/JVM and native
--composer-send-only acceptance is pending before a focused R04 commit. R05
prototypes remain separate; no archive/auth/queue candidate was copied over R04.
That acceptance now passes in terminal runner 30258: 403 Node checks, 39 OpenSpec
items, 236 JVM checks/lint and the actual native composer/send/cold-relaunch
journey. Its PC-side check confirms exact retained bytes for the file above two
MiB; source hash is 5baeae3eed96a70a5ce2ee0d886c2fb42a3be8d04ecc43c886ef2ab88f5897ad.
The product and instrumentation APK hashes stay at the accepted R03 values. All
prior baseline checks are retained, with the new nine mandatory Node receipts.
The active streamed-attachments delta also retains the new scenarios. No server
replacement or APK publication occurred; future publication needs a fresh matching
four-profile aggregate after subsequent changes.

While R03 source inputs remain frozen, an ignored source copy at
`.local/review-remediation/r04-probe/` reproduces three failures without modifying
the running BFF or native candidate. The copied composer SHA-256 equals the
authoritative file: 71ca2036f31359ed56afad6b45042f595a3aecd5df2ed28edb5c50109dba9a9b.
The tests pause the real filesystem stream after EOF, before verification returns.
Unrelated resolve/upload/cancel waits behind the full-file verifier. Replacing
the path or appending bytes at that boundary is also incorrectly accepted after
hashing the original bytes. These are controlled private-file race tests, not a
demonstrated remote exploit. All three fail (`r04-probe-red.log`); compilation and
outputs stay inside the ignored copy, preserving R03's source/build freeze.

After R03 acceptance/commit, promote these tests and implement per-transfer I/O
coordination plus a short metadata commit boundary, checking the open file/path
identity, length and transfer revision again. Preserve streaming, byte hashes,
scope, resume/conflict behavior and no total-file quota. Add same-transfer retry,
expiry/cancellation and read-failure checks before the existing positive suites.

An isolated R04 candidate now implements that coordination. Eight new tests and
the 16 unchanged upload/retention/pin checks pass (24 total, `r04-probe-http.log`).
They cover same-size overwrite, same-transfer retries, independent device scope,
read failure/retry and expiry during verification. A real loopback HTTP test also
proves another upload, cancellation and a message using an already verified file
can finish before releasing the large-file verifier. The same HTTP and in-place
overwrite cases fail on the exact original source (`r04-probe-http-red.log`).
Descriptor ownership and before/after identity/size/timestamp checks follow the
[Node stream/file descriptor contract](https://nodejs.org/docs/latest-v22.x/api/fs.html#fscreatereadstreampath-options).
Only the ignored candidate changed; the root composer remains at the original hash.
After R03 commits, promote/review that diff and tests, update the owning spec and
baseline, and run the root gates/affected native upload journeys. This is not yet
root implementation or production rollout acceptance.

R04 native-send diagnostic is prepared only as ignored
`r04-native-ui-candidate.mjs`; its original source hash is recorded beside it.
It extracts the existing full-suite SAF/upload/send journey into one shared
helper and adds a test-owned-emulator-only scope, retaining the exact multi-file
picker, above-two-MiB byte-retention check, message/history/recreation assertions
and rate-window boundary. Review that draft against scripts/ui.mjs after R03;
syntax validation alone is not native acceptance. Do not substitute the in-memory
composer-reference profile for the actual upload/send path.

## R05 capacity reproduction

The ignored `.local/review-remediation/r05-capacity-red.mjs` seeds a schema-1
journal with 9,999 confirmed results and one unknown result. Exact old retries
return without dispatch, but a new independent operation fails with
`operation_storage_full` before work, as expected from the finding
(`r05-capacity-red.log`, 134 ms). The eventual capacity fix must admit new work
and preserve both exact historical receipts and the unknown result across restart.
This isolated check changes no production state or root source inputs; no R05
implementation or general store-durability acceptance is claimed yet.

Two additional real-file checks in `r05-auth-storage-red.mjs` reproduce the private
Auth settlement gap. With devices.json.tmp blocked by an owned directory, the
first pair/refresh fails EISDIR; an exact retry then returns the cached session
despite the still-failing storage boundary. Both expected rejection checks fail
(`r05-auth-storage-red.log`). The unchanged checks first hit sandbox rename EPERM,
so the actual defect was revalidated outside that restriction against isolated
temporary data. Fix credential issuance transactionally in R05 and prove a
successful retry's credential survives reopen; preserve the permanent refresh key
and R02 admission isolation. No credential/token is printed or production state used.

The ignored R05 Auth candidate at `r05-auth-probe/services/bff/auth.ts` now commits
candidate state with the R01 private-file writer before publishing issued tokens
or reply-cache entries. Failed refresh leaves the existing access/refresh keys
usable. Pending revocation remains denied in memory even if its save fails;
successful retry persists that denial. Seven new filesystem/HTTP checks and 35
unchanged BFF/account/host/permanent-pairing/proxy checks pass there (42 total,
`r05-auth-probe-compat.log`); the first six fail on the exact original source
(`r05-auth-probe-expanded-red.log`). The original-source check restores/recompiles
the isolated candidate afterward. Root Auth remains SHA-256
7e093ab295480083441c8413e618abb47370e4b4fb074c7861a8e01fafb39450.
This is preparation, not an R05 implementation commit: capacity/archival, free
space, branch/claim stores and source-aware protected-file maintenance remain.

Four isolated BranchJournal filesystem tests now reproduce the same boundary
defect for reservation, dispatch intent, created destination and completion
(`r05-branch-storage-red.log`). The ignored `r05-auth-probe` candidate publishes
immutable committed rows, keeps unsaved known checkpoints/outcomes separately,
retries those writes before resuming readback, and surfaces retryable 503 rather
than swallowing storage errors. Unknown dispatched creation still cannot repeat;
durable checkpoints retain the existing readback/setup continuation. The four new
cases, seven Auth fault checks and 40 unchanged auth/BFF/message-branch checks all
pass there (51 total, `r05-auth-branch-probe-compat.log`). Root BranchJournal remains
SHA-256 2ee992145cd163101b1dd41dae8b80ba66520d4ff64eeb42e228153f109cd724.
Only the ignored source copy changed. Before R05 promotion, add failure/refusal,
concurrent checkpoint leakage and ambiguous-write/restart cases, then cover the
queue-claim store and safe capacity/maintenance requirements; do not call the
general storage finding complete from this prototype.

Five additional isolated branch cases now pass: failed durable refusal (no repeated
validation), no leakage of a pending checkpoint through an unrelated commit,
restart from an unsaved completion's durable destination, and after-replacement
failure at dispatch/checkpoint. These retain the unknown no-destination result
when the persisted dispatch may have happened and never create a second fork.
Combined unchanged/new Auth and Branch checks pass 56 cases in
`r05-auth-branch-probe-compat.log`. These extra injected-writer cases validate the
candidate; only the earlier four are claimed as original-source reproductions.

Six new real-file QueueClaims checks reproduce volatile publication on the exact
original copied source (`r05-queue-claim-storage-red.log`): failed reserve exposes
a phantom private row; failed completion exposes unsaved acceptance and removes
the original; failed cancellation removes the original in memory; failed recovery
reservation leaves an unsent row claimed/in-flight; failed absent/delivered
reconciliation publishes an uncommitted state/receipt. The tests are only in
`r05-auth-probe/tests/queue-claim-storage.test.mjs`; this store is not fixed yet.
The 56-case green candidate command must explicitly select auth-storage and
branch-storage plus compiled existing tests; a tests/*.test.mjs glob now also
includes these six intentionally red queue checks.
An ignored QueueClaims candidate now fixes those six reproductions. Serialized
working copies are separate from committed read snapshots; abandoned inactive
claims remain eligible for source verification. Post-owner persistence errors
stay command_outcome_unknown. Twelve new queue cases plus Auth/Branch and existing
compatibility cases pass 109 checks in r05-auth-branch-queue-probe-compat.log.
Additional cases cover concurrent reads while a write is blocked, another
successful commit, production journal proof settlement without replay, explicit
pre-owner refusal/new intent, recovery IDs/rich bytes and ambiguous replacement.
Root QueueClaims is unchanged. Native queue_storage_unavailable classification
and retry/recreation coverage are required before promotion, alongside the other
R05 archive/disk/orphan/retention/metadata requirements.

R05 integration must distinguish proven pre-owner storage refusal from a storage
failure after native removal/send may have happened. CommandJournal caches known
refusals, so do not report a generic cached 503 for an uncertain post-owner result
and strand its exact retry. Preserve the original rich input, stable native/recovery
client IDs, source/authorization rechecks, no active-claim replay and existing
five-second pre-dispatch versus conservative post-dispatch reconciliation. Add
the production SharedQueue/CommandJournal/native-host bridge and controller retry
journey beside private-store tests before promoting a QueueClaims candidate.

An additional ignored r05-archive-probe candidate now keeps 256 ordinary hot
records plus protected in-flight settlements, with full older records in an
indexed SQLite archive. It preserves the existing key/payload/source bindings,
including unknown outcomes, and writes the archive before the schema-two hot
marker. Old schema-one code rejects the marker instead of forgetting history.
Missing/corrupt archive, transaction failure, cold receipt settlement, branch
checkpoint-only readback and actual abrupt writer death are covered. The crash
case first failed with a read-only connection; existing-file rollback recovery
now passes. A real BFF HTTP test confirms health remains responsive while a
command waits on a database lock. All twelve archive cases, prior store/queue
candidates, unchanged compatibility and original R01 fault checks pass 127 tests
in r05-archive-probe-compat.log. No root source or production state changed.

This remains a prototype, not complete R05 acceptance. It uses the existing
Node 22.18.0 runtime's [active-development SQLite API](https://nodejs.org/download/release/v22.18.0/docs/api/sqlite.html)
behind a worker boundary; review and test the supported Node 24 runtime before
promotion. DELETE/FULL settings are checked on every connection; WAL is not
enabled on the bundled SQLite 3.50.2 ([SQLite WAL documentation](https://www.sqlite.org/wal.html)).
Disk reserve/diagnostics, source-safe orphan/retention maintenance, upload metadata
durability and native known-refusal retry/recreation still remain. Do not copy
the prototype's pre-R04 composer wholesale over the eventual R04 implementation.
An optional, isolated Node 24.0.0 / SQLite 3.49.1 run now also passes all 127 cases
in r05-archive-probe-node24.log. The official Windows ZIP checksum and origin are
recorded in node24-probe/provenance.json; no system/runtime installation changed.
Node 22.18.0 / SQLite 3.50.2 remains the production toolchain. The prototype still
requires a release decision on the experimental API boundary and the other R05
work; runtime compatibility alone does not accept the storage migration.
