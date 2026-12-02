# Release validation speed —2026-11-07

The owner requested correcting publication taking hours after the C# migration.
The45-second intervals in the assistant session were monitoring sleeps; the child
runner continued independently. They were not Gradle sleeps. The release process
itself nevertheless did substantially too much work again after a failed native
phase, and coupled unrelated server changes to all Android receipts.

Measured on the successful9285811 candidate:

| Work | Elapsed |
| --- | --- |
| Full signed-upgrade native profile |22m37s |
| Unoptimized controlled benchmark run |14m11s |
| Optimized controlled benchmark run |13m26s |
| Redundant post-push security/APK stage |5m46s |

The repeated earlier native failure also restarted already completed phases.
Its HTTP429 cause and cohort correction remain recorded in the0.11.36 release
note. These timings concern test orchestration, not C# production request latency.

The correction preserves the named accepted tests, iteration counts, four native
profiles, raw trace checks, signed APK identity and security/advisory admission:

- `release-validate` persists each successful phase's input key and output hashes.
  An interrupted/failed phase has no reusable success stamp. A changed artifact,
  relevant source or expired security receipt reruns the affected work. The final
  feature-check always independently checks admission. A runner lock refuses a
  second concurrent validation; inspect its PID before recovering a crash lock.
- Android-reference and performance receipts exclude the C# implementation and .NET configuration inputs. Shared runner scripts remain bound. C# native receipts retain them. APK/test/build,
  contracts, fixture and dependency inputs stay bound; APK/test hashes must still
  match exactly. Full global source hashing remains for server/security evidence.
  Original producer commits and global hashes are retained, not rewritten to HEAD.
- Old global-only receipts remain strict. The current published release used its
  original full admission. No backward conversion or invented new scoped pass is
  performed; the next ordinary candidate creates the scoped receipts naturally.
- Security history identity hashes HEAD and the sorted reachable commit set.
  Updating an origin tracking ref after push adds no scanned commit and no longer
  discards all current SAST/advisory evidence. A newly reachable commit still
  invalidates it. Scanner coverage, full-history checks and expiry remain intact.
- The benchmark waits for the restored result and actual scrolling conditions.
  It temporarily disables UiAutomator's implicit whole-app idle wait while reading,
  restores the setting in finally, keeps three flings in each direction and all
  five iterations, and waits explicitly for leaving/returning to the newest result.
  The gesture uses the same path, margins and7500dp/s speed as UiObject2.fling,
  then checks visible text/bounds stability within the original5s bound instead
  of waiting up to5s for an edge event after each fling. Android documents
  waitForIdle as a last resort with a default10s timeout:
  https://developer.android.com/reference/androidx/test/uiautomator/UiDevice#waitForIdle()
- `performance --check-reading` builds the measuring tool and exercises only the
  real scrollBaseline method against the owned emulator. It inspects the retained
  distribution/benchmark artifacts and signing identity, keeps JSON and five raw
  traces, writes a separate performance-reading report with completed=false, and
  cannot authorize a release. It does not rescan/rebuild a shipping APK simply to
  validate synchronization in test code.

Use `node scripts/mobile.mjs release-validate --status` for durable progress.
Use `feature-check` and inspect the existing accepted APK for publication; an
already complete candidate needs delivery/read-back, not another validation run.
Server-only work is not a request for an Android version or another benchmark.

Focused verification and the reading diagnostic are recorded in the handoff.
The0.11.36 APK and tag remain bound to9285811, with downloaded SHA256
 e77824c9c3f3672ee2b9968cbd0e1c3b5201d6b2ce4c43c732395c31f7ad7cd8.
These test-tool changes do not modify the shipped application or production host.
## Verification result

51 focused Node/process/security/complete-inventory checks passed, and strict
OpenSpec validation passed53 items. All earlier assertions remain. The actual
owned-emulator reading diagnostic passed the same five iterations, thirty fast
gestures, leave/return assertions, complete native JSON statistics and five traces.
The retained shipping APK remained e77824c9 and benchmark target e6b3cdf6.

The original scrollBaseline native method took219.09s. Removing only explicit/
implicit idle waits took218.67s, so idle waits alone did not explain that cost.
Its diagnostic output is retained separately. Replacing the library's edge-event
wait with actual viewport stabilization reduced the same five-iteration method
to125.59s, about43% less test time. This measures driver overhead, not an increase
in product frame rate. The diagnostic is incomplete delivery evidence and does
not replace either controlled full benchmark mode or the already published APK.

JVM acceptance receipts still use their global code identity, so the resumable
runner conservatively keeps that inexpensive phase global. It does not relabel
old JVM/native/performance receipts. Expired security or changed relevant inputs
still require new checks; a fresh product APK is not promised a fixed short time.
The correction removes unnecessary repeats and unrelated invalidation, rather
than claiming that a new full candidate can skip all verification.
## One-page runtime memory mismatch — 2026-11-08

A completed controlled pair was rejected solely for 4096 bytes of guest-reported
usable memory despite identical emulator settings. The consumer-only correction
keeps all other runtime controls and measurement evidence strict; see
[the concrete cause, narrow bound and regression checks](performance-context-page-20261108.md).

## 2026-11-10 workflow and disk follow-up

The successful 0.11.44 release attempt took 42 min 12 s. Its Node foundation
test and standalone C# stage both ran the full C# aggregate. The `node-csharp`
stage now retains the foundation's original TRX and checks all selected classes.
An independent C# selection still runs when the foundation test is absent.
A real combined run passed 863 C# tests and seven Node checks in 163 s.

The saved 0.11.44 plan enumerated 16 stages in 23.7 s before removing unused
hashes. The same enumeration took 1.4–1.8 s after the change. Current input
verification still runs at execution and admission. The earlier release had
seven fixed one-minute device rate waits and about five minutes of emulator
boots. Owned C# emulator profiles now advance the fixture rate window at the
same cohort boundaries, with HTTP limit and credential-expiry controls.
The validation attempt publishes one C# test-host package and verifies its
files before reuse. Each profile keeps its own emulator and server state.

Successful C# runners now dispose of their synthetic corpus. Logs, TRX and
immutable raw proof remain separately available. Use the reviewed cleanup plan
for older generated corpora. The first backfill removed 303 corpora and freed
27.21 GiB on C:. It retained 47 recent or unrecognized directories. Four
empty Quick Boot RAM files freed another 10 GiB. Future owned launches disable
that preallocation. See the [tool registry](../tooling.md).
Performance reinspection now discards temporary copies after a successful
comparison. The local backfill removed 44 unreferenced scratch directories and
freed another 1.98 GiB on C:. The producer captures and historical references
remain available for readback.

Five completed baseline build snapshots were removed after the retained test
APKs, metadata and signing identities were verified. C: gained 742.71 MiB.
The baseline builder now verifies the retained APK's bytes before removing its
own scratch tree. A test build from `e95c7ec` disposed of 173.86 MiB of scratch.

The Windows comparison computed identical input identities for twelve validation
stages with serial and bounded parallel reads. The serial runs took 15.8–16.1 s.
The bounded reads took 6.8–7.0 s. C# observation files now live with their owning
receipt corpus, separate from Android build assets.

The local planner can overlap the audited C# foundation with JVM/lint. The
offline Windows comparison took 171.5 s serially and 136.8 s with overlap. Both
runs executed the same 866 C# tests and 416 JVM tests, with identical sorted
test-name hashes. This measures the pair of local stages. The current receipt is
`.local/goal-validation-overlap/result.json`.

The reviewed cleanup removed 39 old temporary backup companions and two old
workspace corpora and freed 2.77 GiB on C:. The full C# comparison verified
that new successful runs dispose of both owned directories. See the local
`.local/server-fixture-cleanup-result-20261110-maintenance.json` receipt.

The plan at `006f688` from the published base omits three controlled performance
stages for reviewed test-only Gradle changes. The other stages and selected
native methods match the previous plan. The two prior benchmark runs took a
combined 14 min 9 s. This is measured work excluded from the plan. A current
end-to-end release timing remains pending. Explicit performance checks still
select all three stages. See `.local/goal-proof-integrity/default-plan-comparison.json`.

Three inspections of the current APK's R8 mapping now retain one 50,465,118-byte
copy in the producer directory. The probe saved 100,930,236 bytes across the
three inspections. Local cleanup also freed 102.08 MiB on C: by removing the
verified unpacked Node 24.0.0 probe. Its archive, provenance and original log
remain available. See [tooling](../tooling.md) for current tool pins.
Four audited temporary .NET publish trees freed another 469.10 MiB on C:.
Their runnable sibling packages and per-attempt evidence matched before and
after cleanup.

The prepared native child verifies the exact archive, compilation inputs and
both APKs before starting the host. It checks the APK hashes again before
installation. A local same-process probe on the signed pair took 1,247 ms for
two complete verifications and 641 ms for one at the median. The timings cover
verification only. The distribution scenario passed on the isolated API 35
emulator with the same signed pair and frozen synthetic fixture.

The Preview runtime classpath drops the unused Compose icons and preview
tooling libraries. The APK comparison found two removed version markers and
identical bytes for every remaining entry. The instrumentation APK matched
byte for byte. The offline Android run passed 416 tests and lint. This
dependency edit keeps controlled performance stages in the release plan
because the unshrunk measurement target uses a separate build configuration.
Gradle tracks the pinned tool loader as a keep-rule task input. The offline
rebuild executed that task and produced the same signed APK pair verified on
the emulator. The planner recognizes future version-only bumps in this build
shape and continues to select benchmarks for the dependency transition itself.

Three retained R8 maps from unsuccessful control runs were compressed in place
with standard NTFS compression. Allocated bytes fell from 151,400,448 to
40,734,720. C: gained the same 110,665,728 bytes (105.54 MiB). File identities,
timestamps, logical sizes and SHA-256 values matched before and after. The
retained capture and failed-proof hashes also matched.

Verification of the 196 archived outputs from offline attempt
`1f703a0b-e562-4f1c-abd8-06ab48aa1378` used five serial and five bounded runs.
The median fell from 744 ms to 333 ms. Both paths produced the same 178
verified text entries in the same order, with identical aggregate hashes.
Each file still passes its path guard and SHA-256 check before collection.
The change measures archived-output verification alone.

The controlled reading journey now verifies directional progress in the six
measured gestures and verifies the exact latest result outside frame timing.
The old symmetric return sometimes reached Request 35 while Result 35 stayed
offscreen. The full D8 run also captured a separate timeout with one readable
viewport sample in five seconds. A single window snapshot per poll replaces
individual node refreshes, and row coordinates are clipped to the history list.

At `9aaeda7`, scoped offline attempt
`b9091041-142e-4a0e-b345-7d0c9db54f14` reused eight matching functional
stages. D8 and R8 each passed four methods and retained 30 traces with identical
candidate and instrumentation APK hashes. Including preparation, the D8 stage
took 530.5 seconds and R8 took 606.4 seconds. Pair validation took 20.1 seconds.
These are emulator validation timings for the current driver.

Two additional historical inspection groups from the 0.11.38 diagnostic held
56 generated R8 maps. NTFS compression reduced their allocation from
2,818,629,632 to 756,985,856 bytes. Observed free space on C: grew by
2,061,623,296 bytes (1.92 GiB). Paths, file identities, dates, SHA-256 values
and both retained inspection receipts matched after compression.

The before and measure reports can carry separate retained copies of the same
signed shipping candidate. Each copy still verifies its path, APK, mapping and
compiled configuration. When those bytes match, pair validation uses one fresh
R8 semantic inspection for the candidate and independently inspects each
measurement target. On retained attempt
`b9091041-142e-4a0e-b345-7d0c9db54f14`, two original and two updated
reinspections produced identical result hashes. The median fell from
19.020 to 14.744 seconds. This measures pair reinspection on retained inputs.

At `c03a0ae`, offline attempt `58b11a98-5a7f-47fe-a7bd-50e7a80facd7`
established the first matched schema-2 capture keys. Each series completed
four methods and archived 30 traces. The pair report verified the original
ordered execution IDs and the shared signed app and instrumentation hashes.
The D8 stage took 576.7 seconds, R8 took 542.5 seconds and pair validation took
15.7 seconds. The full scoped run took 1,524 seconds with eight passing local
stages and security pending. These measurements describe the API 35 emulator.
The scoped native checks included the real image gestures and exact file
saving. The gesture fixture injects the Activity dispatcher for its small PNG.
The neighboring workspace image scenario still exercises background decoding.

Three generated test directories totaling 318,112,770 logical bytes were
removed. The fixture cleanup initially stopped on an `EPERM`. Its remaining
entries were re-inventoried against the same directory identity and synthetic
case marker. Recovery unlinked only the reviewed paths under the shared lock.
The ownerless backup companion and the failed service-package staging tree
passed separate inventory checks before removal. The resumed and temporary
cleanup commands observed 228,163,584 bytes of newly free disk space between
their respective before and after readings. The local receipts are
`.local/goal-offline-validation/fixture-cleanup-c03a0ae.json` and
`.local/goal-offline-validation/temp-cleanup-c03a0ae.json`.

At `50c7844`, one warmed-cache comparison ran the same isolated C# and
JVM/lint workers in sequence and concurrently. The original selectors, exact
Android fixture hashes and each worker's input key matched across runs.
Both runs matched the archived case inventories from `4148a110`, including
863 C# cases by test ID and 418 JVM cases by class and method. Both lint
reports carried the same 22 warnings and zero errors. The elapsed time for
the two workers fell from 192.4 to 151.3 seconds, a 41.1-second reduction.
The detailed diagnostic remains in local validation evidence.

The isolated rollback scenario uses the verified frozen reference directly.
Four ordered before, after, after and before runs each passed the original
process, snapshot and pairing assertions. Average wall time fell from
12.1 to 8.4 seconds on the test machine.

The synthetic fixture cleanup writes and publishes its journal before the
first unlink. The Windows tests cover failed journal publication, partial
unlink, changed scope, a pinned fixture, a busy validation lock and a reviewed
resume of the same remaining tree. See the [resume commands](../tooling.md).

The C# source peer previously failed before handling its first request when
the generated `dist/scripts` tree was absent. An isolated reproduction
confirmed the failure on Node 22.18.0 and 24.22.1. Direct TypeScript loading
preserved configuration and queue reads on both pinned runtimes. The
controlled measurement worker and C# host independently verify the frozen
reference before launch. The Android fixture cache remains scoped to its data.

The former standalone AcceptanceHost output contained 53 regular files.
Its verified removal observed 57,098,240 bytes of newly free space on C:.
The receipt is
`.local/goal-offline-validation/acceptance-package-cleanup-20261110.json`.
Standalone checks now dispose of an owned package after their host drains.
The synthetic Gradle-cache test also disposes of the scratch tree it creates.

The pause interrupted attempt `87b7e4cf-e510-4565-bb72-59967cbaa4d0`
during D8 Gradle setup. Its stale lock and running receipt were preserved
with the attempt after the recorded worker and emulator owners had exited.
Removing only the verified orphaned AcceptanceHost package observed
57,094,144 bytes of newly free space. The local record is
`.local/goal-offline-validation/interrupted-acceptance-cleanup-20261110.json`.

The retry at `1210417`, attempt `4beb35da-53eb-4ed4-b1fa-1df21a0e454e`,
reused the six matching Node, APK and native executions from `695bdb5`.
Those original executions took 499.5 seconds combined. Strict OpenSpec
validation passed all 39 active items after the queue change was archived.
The fresh D8 and R8 stages took 436.5 and 456.9 seconds. Each retained four
methods and 30 traces under schema 2. Pair validation took 16.4 seconds and
confirmed the exact candidate and test APK hashes and both original
execution IDs. The offline retry took 925.2 seconds with security pending.

Two historical upgrade-build scratch trees retained 6,000 generated files.
Their Git archive revisions matched the separate retained instrumentation APKs.
Both APK signatures matched the configured signer. Removal under the shared
validation lock observed 118,116,352 newly free bytes on C:. The two APKs, their
metadata and the original signing key retained the same SHA-256 values.

The offline attempt `25e8b634-8446-4e1a-92a6-2d597b8559cf` at `5311560`
passed strict specifications, Node and all selected C# Android profiles. It
reused the verified signed APK pair. The D8 cold methods passed. The uncompiled
scroll method could not prove a later visible position after the return gestures.
The candidate APK, D8 target and benchmark APK matched the previous passing
cohort byte for byte. This attempt remains failed, with its original diagnostic.

An isolated Windows console first reproduced a replacement ADB daemon surviving
Ctrl+C on the test-owned port. The client now addresses the explicit loopback
host and the teardown closes only its owned ADB server. A second console check
at `86164e0` delivered Ctrl+C after native fixture readiness and observed the UI
worker exit in 7.766 seconds. All 11 owned processes and their ports drained.
The standalone C# package was disposed. The signed APK pair, build index and
ordinary validation records retained their hashes.

The retry `003d5bc5-7b59-449d-ab8d-e0cbe578abea` at `48de150` passed
all selected C# Android profiles and the four D8 methods. Its R8 baseline
scroll method accepted a viewport sample without numbered fixture messages.
The immediately following hierarchy contained readable earlier messages and
the newest result was absent. An initial change required numbered messages in
stable viewports. The D8 retry at `e259558` then observed 30 populated samples
without a numbered request or result. The pinned fixture also renders 30
ordered commentary messages and two named comments within the latest turn.
The benchmark ranks those exact markers with the requests and results. Its
three gestures per direction, settling budget and directional assertions stay
in place.

At `4ff61d8`, the exact D8 `scrollUncompiled` diagnostic passed all five
iterations, retained five traces and verified both signed APK hashes.

The normal offline retry at that revision, `97cf1576-dc97-4595-8987-35174d8b4213`,
passed eleven local stages in 1,145.5 seconds. It reused seven matching stage
proofs and ran 180 Node checks. Fresh D8 and R8 took 554.5 and 489.1 seconds.
Each retained four passing methods and 30 traces. The 15.3-second pair check
bound their original execution IDs and the exact signed APK pair. The final
execution and incomplete admission marker shared the same attempt and plan.
Security remained pending.

## 2026-11-10 fixture and worker follow-up

| Scope | Before | After |
| --- | ---: | ---: |
| Scoped C# stage, 17 named tests | 62.374 s | 9.384 s |
| Native composer, queue and storage recovery, through emulator shutdown | 295.492 s | 221.747 s |
| Node proof, scheduling and reuse, 43 named cases, two runs | 50.617 / 52.219 s | 34.048 / 36.452 s |
| C# HTTP and lifecycle, 16 named tests, prebuilt | 61.790 s | 40.133 s |

The first two rows compare offline validation attempts
`5230ff8a-d7ed-4265-9294-838ae3607ae3` at `21f012e` and
`5977d753-959c-4dd8-ab0e-e2fa4df1d1ab` at `e0797a1`. The C# TRX names
and outcomes matched. All 20 collected Android records matched by name and
outcome, and the signed candidate and instrumentation APK hashes matched.
The three profiles reported one emulator process and one ADB server. Their
owned listeners were closed after the last profile. Local evidence is under
`.local/goal-offline-validation/first-wave-comparison-3w_ss9_3/`.

The worker comparison used `592562b` and `1c5c40f`. The Node worker split
kept the 43 leaf case names and outcomes. The C# split kept all 16 TRX names
and outcomes, 83 HTTP case inputs and 170 lifecycle case inputs. It compared
the lifecycle case inputs independently of the generated fixture document,
whose whole-file hashes differed. The C# wall times include test runner
startup and exclude build and fixture preparation. The raw reports are under
`.local/goal-offline-validation/execution-groups-before-EelKAz/` and
`.local/goal-offline-validation/execution-groups-after-Ny6GzI/`.

Ordinary release validation no longer schedules the D8/R8 series. The
explicit performance command keeps the paired diagnostics and the recorded
iteration counts. The functional cold restore remains part of native
validation with one invocation when it also prepares the independent test
baseline.
