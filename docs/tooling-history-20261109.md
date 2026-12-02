> Historical registry and diagnostic notes through 2026-11-09. Use the [current tool registry](tooling.md) and [impact workflow](test-validation.md) before running commands.

# Tool registry

The retired PC BFF is reconstructed for tests from
`contracts/legacy-reference.json` by `scripts/legacy-reference.mjs`. A full Git
clone, existing TypeScript compiler and locked npm dependencies suffice; no new
tool or remote service is introduced. `compileTooling()` prepares declarations
and JS under ignored `dist/legacy` before compiling tests/fixture tools. Source
blobs, complete input coverage and compiled outputs are checked; modified or
linked caches fail closed. Preserve suspicious caches rather than deleting them.
`bff` now aliases the isolated C# `server-run`; PC administration no longer invokes
legacy code. Node Windows-service installation/start is retired. Existing stopped
service status/removal and frozen lifecycle tests remain separate. See
`reference/legacy-source-retirement-20261107.md`.

The C# migration's local native harness is `ui --csharp-server`, with unchanged
full/lazy-history/project-create/pending-confirmation journeys and separate C#
receipts. Run `server-native-check` for current four-profile admission. This is
a scoped migration check, not APK release or live source acceptance. See
`reference/csharp-native-acceptance-20261106.md`. It adds no installed tool and
does not change the hosted GitHub Actions boundary.

`ui --csharp-server --push-live-only` is an explicit local diagnostic against the
retained real Worker/D1/FCM, using a test-owned Google Play emulator and synthetic
events from the separate C# AcceptanceHost. Default synthetic runs override
ambient relay/live settings. The live host admits one test device, joins its
producer and revokes that binding during shutdown. No Firebase sender credential
is placed on the PC. This diagnostic cannot replace the four-profile gate.

ADR067 keeps all external hosting/code/addresses/plans unchanged. The historical
C# relay/VM packaging and transfer tools described below are unselected research,
not rollout prerequisites or permission to deploy/move anything.

The portable C# server and Windows app share root `global.json`, public-only
`NuGet.Config`, locked package graphs and `scripts/dotnet-sdk.mjs`. The historical
SDK archive lock remains `scripts/desktop-tools.lock.json` for compatibility.
Use `server-build`, `server-test`, `server-preview-check` and
`server-cutover-check`; see [migration status](csharp-server-migration.md).
The last command intentionally refuses incomplete parity. C# behavioral checks
also run from the mandatory Node gate. Hosted CI uses synthetic sources only.
The same executable includes `--push-relay`. The `server-relay` wrapper selects
an isolated disabled preview on loopback port 8791; see
[relay configuration and evidence](reference/csharp-push-relay-20261106.md).
`server-relay-prepare` builds a separate self-contained Linux x64 release under
`.local/dotnet-relay-releases/<id>`, with source/file hashes and disabled example
configuration. It uses the same pinned SDK/locked dependencies; it never reads
Firebase/SSH credentials or changes a cloud deployment. See `deploy/push-relay`.
`push-relay edge-check` uses the already locked Wrangler for a local dry-run bundle
of the transport-only edge, with a synthetic origin and no credential/DB bindings.
It does not read or modify the existing private Worker deployment configuration.
No new runtime/tool dependency is introduced.
`server-relay-freeze-plan` writes a private, reviewable15-trigger install/remove
plan locally; it never executes cloud SQL. `push-relay capture [fence-uuid]` reads
the existing D1 through fixed SELECTs with private output, checks exact application
schema and retains INTEGER values as text before the API JSON codec. Omitting the
fence UUID produces an explicitly unfenced inspection copy. `server-relay-state-prepare
<absolute-private-capture.json>` constructs a fresh private SQLite directory and
hash/count manifest using checked-in schema and parameterized inserts; it does not
execute SQL from the source, overwrite state or activate a relay. See
[relay transfer and VM evidence](reference/csharp-relay-deployment-20261106.md).
`server-relay-rollback-prepare <absolute-CSharp-snapshot-directory>
<absolute-fenced-D1-capture.json>` creates a new private current-state reverse
plan. `server-relay-rollback-check <absolute-plan-directory>
<absolute-fenced-readback.json>` revalidates the original snapshot/request/provider
and all rows/fences without applying or activating anything. Capture now pins the
D1 selection in its own config and records the database UUID/name. Reuse the
existing C# `--storage-backup`; Node operator tooling is not shipped on the VM.
See [rollback procedure and actual evidence](reference/csharp-relay-rollback-20261106.md),
including fresh stopped-source hash checks and the separate remote REST boundary.
The .NET 10 test runner is Microsoft.Testing.Platform with TRX evidence; portable
desktop console checks keep their existing entry point and assertions.
Security now requires C# source coverage plus public NuGet audit of production
and test PackageReferences with transitives; offline/failed lookup is not PASS.
SDK10.0.403 and runtime10.0.14 are pinned separately. Security additionally checks
current official servicing and both SDK archive hashes; SCD publish checks the
actual included frameworks/runtime packs and writes a hashed component descriptor.
The selected absolute SDK host owns child DOTNET_ROOT/X64, including global
fallback. See [servicing evidence and limits](reference/csharp-dotnet-servicing-20261106.md).

Windows tray preview uses the pinned .NET SDK in `scripts/desktop-tools.lock.json`.
Use `bootstrap --desktop`, `doctor --desktop`, `desktop-build`, `desktop-test` and
`desktop-prepare`; see [the tray guide](windows-tray.md). The Windows UI is built
with WinForms, while process supervision tests are platform-neutral and run in
hosted CI without a real Desktop or BFF. C# joins source/security input coverage.
The C# preview uses8792 and `.local/dotnet-windows-tray`; the existing8789 preview
is preserved. `scripts/server-package.mjs` publishes the same server executable
with isolated temporary build outputs, without Node/npm runtime content.
`desktop-cli status|start|stop|restart|quit` and `desktop-cli codex status|start`
use the console CLI beside the Windows app. These operate on the same supervisor
over a current-user-only pipe and need no UI automation. Tests exercise the actual
CLI executable with synthetic hosts; real-source checks remain local only.
After the approved production cutover, use the exact `cli`/`settings` values in
`.local/csharp-production-launch.json` for production control. The wrapper's
default preview selection remains isolated and must not be confused with that
running C# owner.
The current framework-dependent preview needs Windows Desktop and ASP.NET Core10 runtimes; no
signed standalone installer, real UI acceptance or production switch is implied.

SAST passes exact Git-visible product files in bounded batches. Native coverage
must include every required file, including C# tests. Provider default directory
ignores and a project .semgrepignore cannot hide those explicit inputs. The real
C# scanner control retains dangerous and safe alternatives under that override.

Windows service packaging uses WinSW 2.12.0 x64 pinned in
`scripts/service-tools.lock.json`. `bootstrap --service` obtains/verifies only
service prerequisites; `doctor --service` verifies without downloading. The lock
records the official download and observed SHA-256 because the upstream release
does not publish an independent checksum. No WinSW binary is committed or shipped
in the APK. Linux/manual BFF tooling does not depend on WinSW. Service preparation
copies the selected Node executable and uses npm ci --omit=dev --ignore-scripts
with the existing lockfile in an isolated release; no global package is installed.

R08 instrumentation inference reuses the managed full JDK and existing
checksum-pinned AGP/R8 builder JAR from native artifact inspection. Both mobile
wrappers supply the Node/JDK environment; no extra plugin, repository or global
tool is introduced. The public AGP task inferInstrumentationUsage receives real
scoped app/test classes, runs the compiler-backed positive/missing-method
controls and admits only exact rules plus five reviewed hidden-platform bridge
signatures. Unknown diagnostics and broad rules fail before app R8. Raw evidence
stays in app/build/intermediates/instrumentation-usage; it is not a standalone
delivery receipt. Preview/release/benchmark consume the same generated rules.
Fresh security schema 3 also audits the complete AndroidTest runtime; legacy
schema readers remain supported. The first fixed build passes, but complete
native/performance acceptance still requires actual execution.

R07 ChildUiPortsScenarioTest adds three mandatory methods to full UI and the
composer-reference diagnostic. Shipped voice/media children mount with narrow
fake ports, checking enabled finish/send/retry, live-owner disposal and exact
file preview/retry/close and stateless push enable/retry/test/system eligibility.
Failure flags/frames are saved before teardown; scoped
receipts complement actual AudioRecord/export tests. Freeze every tracked input,
including docs, while a security/native runner snapshots or verifies inputs.

R07 adds SessionBoundaryScenarioTest (three methods) to full UI and the existing
composer-reference-only diagnostic. It uses the shipped screen/controller, real
Keystore storage and controlled per-host APIs, plus the separate existing actual
HTTP vertical slice. It waits for the originating coroutine's completion before
asserting no cross-host dispatch/private clear and captures token-free state
before teardown on failure. No new tool or dependency is required; no original
UI/live cloud-auth equivalence follows from that fixture.

TimelineOwnershipScenarioTest adds two methods to full and lazy-history profiles.
It mounts the production screen/controller with real Keystore and controlled
noncancellable read owners. The existing lazy/history suites separately retain
actual authenticated synthetic BFF HTTP and layout/anchor/request checks. Both
new methods are mandatory in both profiles; their token-free failure captures
are pulled before teardown. No added tool or platform dependency is needed.

ReadingOwnershipScenarioTest adds two methods to full UI and history-reference-only.
It uses controlled read/media owners with real Keystore and production UI, waits
for actual late PNG job completion and verifies current preview/draft or durable
revocation cleanup. Token-free failure state is pulled before teardown. Scoped
attachments-only reports now carry the same feature-source/APK/test build evidence
as history/lazy diagnostics, allowing independent matching-source readback. No new
dependency/tool is introduced; these fixtures do not establish live cloud or
original runtime parity. Keep one Gradle/UI runner at a time.

ObservationOwnershipScenarioTest adds one method to full UI/history-reference-only.
It mounts production UI with real Keystore and controlled activity/detail/agent
owners, awaits actual old jobs, then uses child/back controls and verifies the
parent draft. Token-free failure state is pulled before teardown. Its separate
real SessionRepository capability-refresh regression is JVM evidence, not live
cloud authentication. No new dependency/tool is needed; existing synthetic HTTP
and history/detail/lazy/attachment journeys remain in the diagnostic profiles.

DispatchOwnershipScenarioTest adds two methods to full UI and composer-reference-only.
Production screen/controller and real Keystore hold old/new same-chat sends and
queued edits across re-pairing. The driver awaits actual old Job completion,
returns through chat selection and checks one new dispatch plus its durable intent
and independent draft. Failure state/screenshots are captured before teardown and
pulled by the wrapper. Keep all existing composer/permanent-pairing methods and
the eighteen real-adapter queue forms. This adds no tool/dependency and does not
replace signed-upgrade, other source profiles, live PC or original-runtime proof.

AttachmentOwnershipScenarioTest adds three methods to full UI and the existing
composer-send diagnostic. Controlled old/new upload peers mount production UI
with real isolated Keystore state; a refusing PrivateStore wraps that real store
for metadata-save recovery. This is injected refusal, not a real phone disk outage.
Actual old Jobs must complete before checking no cross-host cleanup or metadata.
The driver uses real Remove/Retry controls and checks send eligibility and durable
metadata; it pulls token-free failure state before teardown and retains error/ready
captures. The existing SAF multi-file/byte-exact HTTP journey runs afterwards in a
separate unchanged device-rate window. JUnit methods explicitly return Unit; an
initialization error is not accepted as a passed feature or a product failure.
The metadata case also forces the shared local-save error, then asserts that
successful retry removes its conversation Retry without another upload. The
separate direct-facade test must fail before changing that feedback policy.
No new dependency/tool is required. Keep final four-profile/upgrade acceptance.

## Security delivery

`bootstrap` additionally installs SHA-256/version-pinned Gitleaks **8.30.1** and
Opengrep **1.33.1**, plus 327 security YAML files from semgrep-rules revision
16b9e6d45f10649f6a531ec4838ed9924372c3bc. `security-bootstrap` installs/verifies
only those tools; doctor checks their actual binary and complete rule-tree bytes.
Windows/Linux x86_64 are supported using native standalone binaries and existing
tar/download/ACL tools, with no global PATH or Python/Docker installation.
Archive and executable hashes are distinct and recorded in
scripts/security-tools.lock.json. Altered unmanaged tools are not overwritten.

`scripts/mobile.ps1 security` (Linux: `bash scripts/mobile.sh security`) always
runs fresh private current/history secret scans, TypeScript checking, strict SAST
and online OSV queries for public npm and resolved Android runtime coordinates.
It requires a full Git checkout and an available advisory service. There is no
skip/offline-clean flag. Raw findings, source excerpts and credential hashes
never enter terminal output or artifacts/security.json; audit findings retain
sanitized rule/file/line/confidence metadata. Private snapshots are generated in
.local/security, restricted to their owner and removed after the attempt.
Existing Git additionally creates a private local shared-object mirror for the
history scan, verifies every ref/HEAD and never fetches/checks out/writes the
source. A clean scan parent prevents the provider's additional root ignore-file
loading; the actual exact-fingerprint bypass controls are mandatory tests.

Full `verify` includes the gate; `verify --bff-only` deliberately remains partial
and Gradle-free. `apk` reuses only current evidence at most 24 hours old, otherwise
checks afresh. It revalidates before/after assembly, then binds security.json to
the actual inspected APK/signature. `feature-check` also requires that binding.
Any source/config/lock/policy/Git-ref change invalidates reuse. Changing docs alone
invalidates security evidence too. New checks are baseline requirements, not
optional scanner demonstrations. See ADR 056 and operations.md for recovery.

Downloaded Semgrep rules use the upstream internal-use license. Keep its LICENSE
with the ignored tool tree; never add rules/archives to Git, APKs, public caches
or uploaded artifacts. Internal private-repository tool caches must retain the
same access boundary. Hosted GitHub scanning and branch protection remain
separate from these local checks and may require account capabilities.
Dependabot alerts were enabled separately during R06 using existing admin/repo
access and verified with HTTP 204 and four known advisory records. Bootstrap
does not change token scopes, billing, repository visibility or hosted settings.

`scripts/mobile.ps1 storage-backup` uses the pinned Node runtime's existing
SQLite backup API and the same Windows whoami/icacls tools as BFF startup. No
additional tool/service is installed. It selects `CODEX_MOBILE_STATE`, requires
offline exclusive ownership and leaves Desktop untouched. See operations.md and
ADR 055 for the private manifest, original-path restore and failure boundaries.
`storage-status` remains read-only and can inspect an already-running BFF.
`bff-readiness` checks the running BFF's source and four metadata indexes
(command journal, branch journal, uploads and shared-queue claims) with the
local admin key. The `storageScope: metadata-indexes` response describes that
read-only probe. Disk headroom, legacy queue storage and on-disk pairing state
are outside its coverage. It prints fixed counters for background task failures
and exits nonzero when the BFF reports unavailable or changed dependencies.
`storage-maintain` authenticates to that running BFF's PC-only maintenance route;
it reuses existing Node/HTTP/SQLite tools and never starts a model or session.

`scripts/mobile.ps1 ui --composer-send-only` runs the existing production native
composer journey, real SAF multi-selection, streamed file upload above two MiB,
byte-exact PC retention, send/history and cold relaunch. It uses only the current
APK, shared queue and test-owned emulator. It shares its implementation with the
full suite and keeps the independent device rate window. This scoped diagnostic
does not replace the full signed-upgrade/four-profile publication gate.

`scripts/mobile.ps1 ui --question-answer-only` is an isolated diagnostic for the
existing question skip/answer/history/relaunch journey. It deliberately rolls
over a synthetic device access token before independent source verification and
requires the mounted controller to recover its own cached credential. It uses
only the current APK and test-owned emulator, changes no production state, and
does not replace the full upgrade/four-profile feature gate.

## Hardened distribution

`apk` builds/inspects preview, and `android-test` runs testPreviewUnitTest and
lintPreview. The preview app retains dev.codex.mobile.debug and the existing local
signing key, with debugging disabled and no Compose developer Activity. Exact
local transport exceptions remain independent of debugger access; remote TLS is
unchanged. Never delete/replace the local keystore to solve an upgrade failure.

`inspect-apk <candidate.apk> [baseline.apk]` reuses pinned aapt2/apksigner/JDK,
verifies signature, actual compiled application flags and optional upgrade identity.
It records no key material. No new tool or external service is required.
`ui --distribution-only` checks the installed target's flags/activities and network
policy after the ordinary real HTTP vertical slice. It is isolated-emulator only
and cannot replace signed-upgrade or any of the four feature profiles. Full UI
acceptance includes those two target checks. Synthetic fixtures use MainActivity;
test-only manifests/tooling remain outside the distributed app. `ui-baseline` reads
the archived source's testBuildType to build matching old debug/new preview tests.
MainActivity fixture starts perform initial real reads. End that fixture cohort
and wait one unchanged device rate window before authenticated history journeys;
the previous pre-fixture wait did not isolate the subsequent burst. Keep failure
state capture before Activity teardown, the real rate limit and delivery deadlines.
CI's fresh per-checkout key is not the installed phone's upgrade identity. Before
publication, require the actual retained key and the exact signed-upgrade baseline;
do not publish a fresh-key CI artifact as an update to an existing installation.
The owned UI ADB process uses child-only ADB_EMU=0, ADB_USB=0 and an empty
ADB_MDNS_AUTO_CONNECT. --one-device is USB-only; it cannot isolate emulator
discovery by itself. The owned emulator registers at ANDROID_ADB_SERVER_PORT.
Before installation/clearing, devices must list only that run's emulator and the
runner saves adb-scope.json. No global server or other device is stopped. Keep
the installed ADB's supported -L tcp:port form; its Windows build rejects a
specified hostname. Treat an ADB setup failure as failed infrastructure, not a
passing application test, and retain its log before retrying.

## Native system language

The wrapper discovers every root tests/*.test.mjs in addition to compiled
dist/tests/*.test.js; do not keep a separate hardcoded module list. Resource
parity/format and direct-label checks are named feature-baseline requirements.
ComposerLocaleScenarioTest adds three native menu journeys (ru-RU with Large
text, en-US and de-DE fallback) to both composer-reference-only and the full
suite. The runner retains composer-add-ru/en/de.png for visual inspection.
This uses existing Android resources/instrumentation and adds no dependency.

## Goal compatibility

The existing fixture stage now also runs scripts/goal-compatibility.ts. It exports
seven production adapter pages for the native create/control journey and the
ordinary-Desktop limitation. No new dependency or tool is required. The full
UI suite and composer diagnostic execute six ComposerFeedback methods, including
the mounted goal-editor and replacement journeys; the feature baseline also
requires Node/JVM checks. All sources/tests must remain frozen during Gradle,
lint and UI cohorts; concurrent edits can invalidate source offsets as well as
the exact-candidate evidence digest.

## Viewed-image activity

`ui --viewed-image-only` checks production HistoryScreen disclosure, thumbnail,
native preview, missing-image retry and draft preservation through a synthetic
authenticated BFF. Private evidence goes to `artifacts/ui-viewed-image/`.
The full suite includes the scenario. This diagnostic does not replace signed
upgrade acceptance or prove original mobile pixel/gesture parity.

## Long dictation diagnostics

`ui --waveform-only` checks quiet-speech/reset pixels, long rolling waveform pixels and the visible silence
completion notice, then real emulator AudioRecord silence-stop/file cleanup.
Evidence is in `artifacts/ui-waveform`. The full signed-upgrade suite includes
these checks. This diagnostic uses only the test-owned no-audio emulator and
rejects `--serial`. Controlled PCM/virtual microphone silence do not prove physical
speech detection or original runtime parity. No additional tool is required.

## Native question history

`ui --question-history-only` independently checks production question-card taps,
Skip/explicit reopen, authenticated exact answers, readable linked history and
relaunch, using the isolated synthetic BFF. Evidence is written to
`artifacts/ui-question-history`; it is not original runtime parity. The full
signed-upgrade suite also checks answered-question cards after its existing
question/dictation/send flow. See [the reference](reference/questions-1.2026.293.md).

## Shared native push service

Wrangler **4.156.0** is a project-local dev dependency. Existing bootstrap
`npm ci --ignore-scripts` installs it and the integrity-pinned transitive workerd
packages from `package-lock.json`; no global CLI, login or deployment is automatic.
Use `scripts/mobile.ps1 push-relay` (or `.sh`) for prepare/check/login/whoami,
D1 creation/migration, local dev, secrets upload and deploy. Private config,
credentials, local D1 and bundles remain under `.local/push-relay/`. The checked-in
example has delivery disabled. See [service runbook](push-service.md) for exact
commands and costs. Source: [official Wrangler documentation](https://developers.cloudflare.com/workers/wrangler/).

Android adds Firebase Messaging **26.0.1** and WorkManager KTX **2.12.0** from
Google Maven. All transitive checksums are recorded in Gradle verification metadata.
An intentional dependency update uses `android-lock`, followed by review of the
checksum diff and normal strict `verify`; never use relaxed verification to pass.
Firebase uses explicit public client configuration without the Google Gradle plugin.
Remove these dependencies, receiver/application hooks and push worker together if
rolling back; do not remove permanent pairing state. Public client fields are in
`config/push-public.json`, and private FCM sender material must never go there.

`push-relay runtime-test` runs actual local workerd/D1 with a separate synthetic
FCM peer; it never loads production credentials or contacts Google. This catches
runtime-specific crypto/API differences that Node tests and bundle checks miss.
The test-owned process tree is stopped when it exits.

`ui --push-live-only` is an explicit opt-in to the real product relay and Google
FCM. It creates a separate Google Play API 35 AVD (`codex-push-api35`, using the
locked image installed by `reference-bootstrap --google-play`), a fresh paired
synthetic BFF on port 8788, and runs cloud enrollment, background native receipt,
test/completed/input notices, tap routing and revoke. No notification injection
or production Desktop session is used. It never runs as part of ordinary `ui`
or CI. It clears only the emulator test app; a physical `--serial` is rejected.
Ordinary `bff --mock` remains push-disabled. Reports are in `artifacts/ui-push-live`.

`push-relay cloud-check <absolute-private-secrets-file>` diagnoses the public
signed relay path and real Google OAuth with validate-only FCM. It sends no
notification and prints only HTTP/error codes, never keys, tokens or payloads.
It also probes deployed Worker authorization with a deliberately invalid token
and revokes the pending row. This consumes real enrollment quotas (including the
10/IP/hour limit); do not loop it. This check is maintainer-only and does not
establish Android receipt. `push-relay quota-status` reports only aggregated
bucket counts and expiry times, never token/IP identifiers. Wait for expiry
after a test hits 429; do not weaken or reset production limits for acceptance.

`push-desktop-check <dedicated-test-chat-id>` verifies the existing chat's exact
synthetic name, idle/empty state and live Luna/low model before sending two bounded
test requests. It uses the ordinarily running Desktop without navigation/restart,
captures completion/input through the actual observer, answers only the exact
synthetic question, and leaves the chat idle. Its private report contains metadata,
not transcript bodies. This proves live Desktop observation separately from FCM.

For an upgrade across Android dependency or shared Kotlin model/constructor changes, build matching old
instrumentation with `ui-baseline <baseline-commit-hash>`, then pass the printed
APK path to `ui --upgrade-from <old-app.apk> --baseline-test-apk <old-test.apk>
--baseline-modern-ui`. The wrapper uses an isolated `git archive` snapshot,
standard `tar` and the existing local signing key/toolchain. It changes no branch
and copies no phone/BFF state. The runner installs current instrumentation only
after upgrading the app. This prevents testing an old APK with classes which the
new test dependency graph has moved into the new app APK. Reuse an archived
matching test APK when available. Full rich-queue acceptance runs after reinstall,
against the candidate and current instrumentation; old tests prepare the saved
upgrade state and offline baseline only. The snapshot inherits the selected
CODEX_MOBILE_TOOLS root so its native artifact inspector resolves the same
verified cache as Gradle, rather than an absent snapshot-local .tools directory.

Session-server candidate (ADR 019): native proxy transport is audited against
already-installed app-server 0.166.0; shared WebSocket initialization also retains
the earlier audited 0.165.0. Normal BFF uses `sessionServerPath` from private local
configuration. The bridge is optional for other local clients, not required to
send from Mobile. Its allowlist includes both versions. No bootstrap action
updates or restarts a daemon/Desktop. Older sections describing independent
0.164 readers and owner-mediated writes are historical deployment references.

All installation is process/project-local. No IDE, administrator privileges,
global Gradle, system PATH edits, shell profile changes or mandatory Docker.
Windows PowerShell 5.1+ / PowerShell 7 and x86_64 Linux Bash are supported entry
points. Linux needs curl, tar, unzip and sha256sum; Windows uses its built-in curl
and tar. Doctor reports missing prerequisites rather than installing drivers.

| Tool | Purpose / pinned version | Source and integrity | Install / verify / update / remove |
|---|---|---|---|
| Node | BFF + build scripts; reuse supported 22.18+ or 24; fallback 24.22.1 | nodejs.org; SHA-256 in `scripts/node-bootstrap.lock` | `bootstrap`; `doctor`; reviewed lock update; remove managed `.tools/node` |
| OpenSpec | Local spec CLI 1.15.0 | npm `@fission-ai/openspec`; package-lock integrity | `npm ci`; `node node_modules/@fission-ai/openspec/bin/openspec.js --version`; update exact dependency + lock; `npm ci` after dependency removal |
| JDK | Gradle/Android; reuse compatible 17/21; fallback Temurin 21 (platform patch pins in JSON) | Adoptium official release API / GitHub; SHA-256 | `bootstrap`; `doctor`; reviewed toolchain lock; remove managed `.tools/jdk` |
| Android CLI | sdkmanager/avdmanager build 15859902 | developer.android.com/studio; published SHA-256 | `bootstrap`; `doctor`; reviewed lock update; remove managed SDK directory |
| Android platform | API 36 revision 2 | Google's repository XML; versioned archive + upstream SHA-1 | `bootstrap`; `doctor`; lock + compileSdk update; remove managed platform directory |
| Build tools | 36.0.0 | Google's repository XML; pinned archive + upstream SHA-1 | `bootstrap`; `doctor`; lock + buildToolsVersion update; remove managed package |
| Platform tools | ADB 37.0.1 | Google's repository XML; pinned archive + upstream SHA-1 | `bootstrap`; `doctor`; reviewed lock update; remove managed package |
| Gradle | Wrapper 8.13; no global install | gradle.org; distribution SHA-256; wrapper JAR SHA-256 `81a82aaea5abcc8ff68b3dfcb58b3c3c429378efd98e7433460610fecd7ae45f` | tracked wrapper; `apk`; reviewed wrapper/lock update; remove managed Gradle cache |
| Android Emulator | UI-only profile 37.2.12 | Google's repository XML; pinned archive + upstream SHA-1 | `bootstrap --ui`; `doctor --ui`; reviewed lock update; remove managed emulator/AVD |
| System image | UI-only API 35 default x86_64 revision 2 | Google's system-image XML; pinned archive + upstream SHA-1 | `bootstrap --ui`; `ui`; reviewed lock update; remove managed image |
| Git | Repository management; compatible existing Git | OS/user installation | detect existing Git; not installed or reconfigured by bootstrap |
| GitHub CLI | Optional publication/CI inspection | Existing authenticated gh | not required to build; never export its token into the project |
| JADX | Optional offline reference analysis, audited 1.5.6; not an APK/BFF build dependency | Official `skylot/jadx` release `v1.5.6`, `jadx-1.5.6.zip`, SHA-256 `545ea2be9c242511bc145755cf4bda2485ade42966e096f8b4d3da2a230e8974` | Reuse a verified read-only installation or extract the verified archive into a new ignored `.local` directory; run with existing JDK 21, isolated config/cache/temp; no global install; remove only the owned analysis directory |
| Composer acceptance gate | Project-owned Node script; no additional runtime dependency | `scripts/composer-acceptance.mjs`, through `mobile.ps1` / `mobile.sh composer-acceptance` | Initialize UNKNOWN review; validate evidence hashes, required matrix rows, exact APK and matching profiles. `verify` runs its negative controls. Does not perform automatic visual judgment or promote a baseline. |
| Original-app reference image | Optional Google APIs API 35 x86_64 revision 9 | `toolchain.lock.json.referenceImage`, official sys-img2-3.xml metadata, SHA-1 `0103e6dab21290c4b9d16550a3ce99476f884eef` | `mobile.ps1` / `mobile.sh reference-bootstrap` adds only this image to the project-managed SDK. Use a separate AVD/ADB port; never replace the default acceptance image. Installed bytes alone do not prove ARM translation or authenticated Remote/Codex availability. |
| Original-app login image | Optional Google Play API 35 x86_64 revision 9 | `toolchain.lock.json.playReferenceImage`, official Google Play sys-img2-3.xml metadata, SHA-1 `2f0054868e6aab3c098acd3decba17a82aed4176` | `reference-bootstrap --google-play`; separate `codex-original-play-api35` AVD / port 5584. The unique download cache name preserves the Google APIs archive with the same upstream basename. Runtime verifies a full Play Store before inviting owner login; this does not guarantee Integrity acceptance or successful authentication. |
| Codex session server | Real production adapter; audited app-server 0.165.0 / 0.166.0 | Existing managed daemon installation | explicit sessionServerPath/config + read-only smoke; never install/update/restart Desktop |

SDK SHA-1 values are the upstream repository's integrity mechanism, not invented
SHA-256 values. All other direct downloads use upstream SHA-256. Every installed
managed archive gets an integrity/version stamp. Unknown existing directories
are never overwritten. Dependency versions/integrity are in package-lock and
Gradle dependency verification metadata. Toolchain JSON is the installation source
of truth; this table explains ownership and operations.

`reference --package-dir <directory> --baseline docs/reference/chatgpt-android.json
--output <new-report.json>` performs offline original-app provenance inspection.
It reuses Node, the detected JDK and Build Tools 36.0.0 (`apksigner.jar` and `aapt2`);
there is no additional dependency, download or install. Run it through either
mobile wrapper. `verify --bff-only` includes its synthetic positive/negative tests.
Review changes to the baseline and public publisher trust separately; the command
never promotes either. Remove only an explicitly selected generated report when
no longer needed; APK input and baseline files are read-only. See
[original composer maintenance](original-composer-maintenance.md) for sources and
the separate runtime/prototype requirements. The default x86_64 acceptance
emulator does not establish compatibility with an arm64 original package.

`reference-bootstrap` adds the separately pinned Google APIs image. Afterward,
`reference-runtime --package-dir <verified-directory> --output
.local/<existing-parent>/<new-run-directory>` creates/reuses only
`codex-original-api35`, uses port 5582 and a private one-device ADB server,
verifies all APK hashes/signatures against the current manifest, installs without
clearing app data, launches the original and captures its screen/profile/logs.
It stops its own emulator/ADB afterward, preserving the reference AVD data.
The output directory must be new and remain under `.local`; do not upload it to
CI or a release. A changed package requires reference review first. A stale
`.tools/avd/codex-original-api35.probe.lock` must be investigated before removal:
never remove an active run's lock or stop another emulator. The command does not
sign in, bypass integrity checks, connect Remote, open a chat or send a prompt.
Installation/process liveness is a compatibility result, not composer fidelity.
`--settle-seconds 60` allows a bounded startup wait (1–120 seconds; default 30).
The Google APIs image contains only `com.android.vending` LicenseChecker 1.8,
not a full Play Store. Its observed login failed with Play service error -9.
Keep it for install/launch probes, not owner login. For login first run
`reference-bootstrap --google-play`, then add both `--google-play --interactive`
to `reference-runtime`. This uses the separate Play AVD and leaves old data intact.
Interactive startup refuses a missing/stub Play Store before opening the app.
After the user agrees to log in directly, that mode opens the Play AVD visibly
and waits until its window closes. That mode omits automatic screenshot, hierarchy
and app-log capture during login; it still validates the package and records the
non-secret device profile. It never obtains credentials from Desktop.
The generated Pixel 2 profile originally disabled hardware keyboard input. The
runner now sets `hw.keyboard=yes` / `hw.keyboard.lid=no` only on this owned,
stopped reference AVD and enables the software IME in interactive mode.
`--display-size 1116x2480` sets this AVD's pixel dimensions and removes the device
frame; it does not infer logical density or font scale. The pre-edit AVD config
and measured runtime display are kept privately. RDP host-key forwarding still
needs the user's actual typing check; injected ADB text would not prove it.

`CODEX_MOBILE_TOOLS` can relocate the managed tool directory to a user cache.
Bootstrap records chosen tools in ignored `.local/tool-env.json`; launchers set
environment variables for child processes only. Remove only this project's managed
tools/cache after stopping its own emulator/BFF; never recursively delete an
external SDK or a reused JDK. Downloads may be kept for offline repeat installs.

The isolated UI emulator requests a 1.5 GiB data partition; this API 35 image
raises that hint to its 6 GiB minimum. After bootstrap, CI removes only this
checkout's compressed download archives to provide the required disk headroom.
Local downloads remain available for reuse. The emulator uses up to four
available CPU cores, native auto graphics on Windows and software graphics on
Linux. Acceleration must already be available; the runner does not install drivers.
It owns a separate foreground ADB server on a free loopback port for its full
lifetime, so the default daemon cannot drop test reverse mappings. Existing-device
mode keeps the user's selected ADB connection. The emulator port override is
supported by [AOSP](https://android.googlesource.com/platform/external/qemu/+/dcda949/android/qemu-setup.c).
An interrupted instrumentation command writes its partial status and a token-free
`*-transport.json` (exit/signal/error code and unchanged timeout) before teardown.
It replaces that method's old output; a stale successful artifact cannot explain
or satisfy the failed run. Command arguments and enrollment flags are not retained.

Native application construction uses MobileGraph and plain MobileViewModel;
MobileExecution is injectable at platform/data and media boundaries. Legacy
constructors retain production defaults. ApplicationOwnershipScenarioTest runs in
full UI and composer-reference-only with real isolated Keystore state; its bounded
failure flags/screenshots are captured before teardown. Dictation-only and
attachments-only cover actual recorded-audio and file/image paths through the
same candidate. These diagnostic scopes do not replace the four release profiles
or the signed-upgrade/security binding. No extra DI library or tool is required.
The application journey now requires three actual methods, including cancellation
before Main dispatch with settled first-read waiters and a durable independent
draft. ReadObservationSchedulerTest separately checks virtual-time cadence,
backoff, explicit recovery, late-owner completion and suspending private cleanup.

OpenSpec was initialized with `--tools none --profile core --language English`.
This deliberately avoids generated global Codex prompts. Actual verified CLI:
`new change <name>`, `status --change <name>`, `instructions <artifact> --change
<name>` and `validate --all --strict --no-interactive`. Do not assume slash commands
were installed. Use `node node_modules/@fission-ai/openspec/bin/openspec.js` directly
in PowerShell when a system npm wrapper consumes `--` arguments.

The composer UI scenario exercises our current theme persistence, **+ → Model and reasoning**,
named plugin search/selection/removal, stop, multiple selections in the actual
Android document picker, upload and send. This verifies the implemented menu, not
original-app placement or discoverability. It also checks actual IME visibility,
two-line expansion and collapse after Back. Recorded-dictation tests use actual
AudioRecord capture on the owned emulator and authenticated HTTP with synthetic
transcription results. They do not select an Android recognition provider or turn
on the host microphone. A separate known spoken WAV verifies the real transcription
service. Virtual capture checks transport and lifecycle, not physical acoustics.
`ui --dictation-only` runs the focused capture diagnostic; full acceptance uses `ui`.
`ui --dictation-locale-only` mounts the shipped composer/coordinator under native
RU/EN/unsupported configurations. Controlled PCM/API gates hold starting,
recording, transcription, retry and retained-transcript insertion; explicit
discard/dismiss must preserve the independent draft without sending. This
isolated emulator diagnostic also runs the authenticated HTTP vertical slice.
It does not exercise physical acoustics or establish full release acceptance.
The three locale methods are mandatory in full UI and included in dictation-only.
`ui --history-reference-only` runs production history components with synthetic
content: image-grid geometry, exact hyperlink actions/copy and preceding-work
disclosure. It also runs the real reverse-list Desktop hierarchy scenario through
authenticated synthetic BFF HTTP: independent nested groups, anchored opening and
closing, bounded command/output scroll/copy, chat return and activity recreation.
Captures stay under `artifacts/ui-history-reference`. This is native
candidate evidence, not an original-app comparison. Full `ui` also runs this suite.
`ui --navigation-only` isolates project search, open/back, filtered chat paging
and header visibility after leaving the keyboard. Captures stay in
`artifacts/ui-navigation`; full `ui` includes the same scenario.
The full suite stops its synthetic app for one device rate window before the
queue/composer group. Repeated recreation and assertion reads otherwise exceed
the unchanged production rate limit; the suite never raises or bypasses that limit.

`ui --upgrade-from artifacts/codex-mobile-0.3.0-debug.apk --baseline-modern-ui --baseline-remote-regression`
pairs and saves a draft
using that signed baseline, installs the current APK with `-r`, and verifies the
retained pairing, selected chat and draft before testing the new composer. It is
an isolated-emulator check; never point the destructive test runner at a personal
installation. The normal cold-start budget remains 3,000 ms.

The `--baseline-remote-regression` flag requires the affected signed 0.3 baseline
and `--baseline-modern-ui`. It records the specific gray-canvas failure before
checking the candidate's black canvas and compact composer. The older optional
`--baseline-header-regression` flag requires an affected baseline and
records its specific permanent-settings assertion failure before the same check
passes on the candidate. Other setup/assertion failures do not count as a reproduced
regression. Without this flag the ordinary update check accepts any compatible
baseline. Current tests also navigate real project-filter pages, the independent
recent-chat picker, projectless chats, individual activity details/copy, and failed
tools. The question scenario covers source choices, optional answer text, local
dismissal and submission. A final launch scenario waits for actual restored
history/editor content before capturing the conversation. Fixtures are synthetic;
a separate actual-source probe is needed for live questions, answers and details.
These are the runner's intended checks, not a statement that the current candidate
passed them; consult the fresh handoff and `artifacts/ui/result.json`.

`ui --upgrade-from artifacts/codex-mobile-0.4.0-debug.apk --baseline-modern-ui --baseline-subagents-regression`
records the missing Subagents menu action on signed 0.4, then checks it on the
candidate. A separate native scenario opens an actual HTTP fixture child, inspects
its independent history, returns to the same parent reading anchor and draft,
opens a nested child, and recreates the Activity while preserving the parent path.
It verifies that children have no send, microphone or question-answer controls.
This is synthetic-source emulator evidence; native discovery and deployed HTTPS
checks must be recorded separately. The test does not claim physical-phone or
force-stop acceptance for the new child path.

The encrypted-store instrumentation uses one synthetic writer and six independent
readers against an isolated private file, checking each acknowledged write and the
final snapshot with real Android Keystore/AtomicFile. Candidate-only AtomicFile
rename errors fail the runner. Subagent captures also assert that the local-state
save error is absent. Successful navigation alone does not establish save safety.

`ui --queue-layout-only` runs isolated synthetic pairing/navigation followed by the
queue and actual keyboard scenario, writing `artifacts/ui-queue-layout/`. This
short diagnostic does not replace full acceptance or a signed-upgrade run. The
queue check requires the complete send touch target above the IME, rather than
accepting a clipped fragment as visible. Run the full suite after a layout fix.
Each run creates its own ignored synthetic BFF state directory, while retaining
that same identity throughout an upgrade test. Repeated runs cannot exhaust the
real device limit in a shared fixture. Actual paired-device state is never used.

The full UI runner also executes `PermanentPairingScenarioTest`: shipped screen
and controller, isolated real Keystore/AtomicFile storage, controlled refresh 401,
retained draft/history, controller/store recreation and successful retry with the
same permanent key and operation. Explicit revocation still reaches pairing.
This synthetic transport scenario is separate from the real BFF HTTPS probe and
physical-phone verification. The signed upgrade run checks real HTTP registration
across install/force-stop without clearing app data.

## Optional shared app-server transport candidate

The wrappers also accept `shared-transport`. It uses the existing Node runtime and
an already-installed, already-running Codex daemon **0.165.0 or 0.166.0**; bootstrap does not
download/start/update that daemon. This is optional integration tooling, not a
new requirement for ordinary builds or BFF startup. The pinned `ws` 8.22.0
runtime package (`@types/ws` 8.18.2 for compilation) supplies bounded frames and
explicit socket termination: the live proxy can leave a graceful close pending.
Source/API: [ws documentation](https://github.com/websockets/ws/blob/8.22.0/doc/ws.md).
The existing bootstrap `npm ci --ignore-scripts` installs it from `package-lock.json`
with registry integrity checks; no native addons are required. Update the exact
versions/lock together and rerun the shared transport tests; removing this optional
transport also permits removing those dependencies. The WebSocket observer rejects
an unaudited initialize version. Repeat the source/capability audit before updates.

```powershell
.\scripts\mobile.ps1 shared-transport serve --codex 'C:\path\to\audited\codex.exe' --port 8789
```

First use saves a private stable capability, executable and port under
`.local/shared-transport/`; later starts reuse them. It refuses a conflicting
configuration/port. Windows state is restricted to the current user. No endpoint
secret is printed. The bridge owns only its proxy children and has no queue store.
Stop this bridge to remove the optional listener; do not stop the managed daemon.
Removing its private gateway files resets only this candidate connection and will
require clients to reconnect; it must not touch BFF/phone pairing or queue files.

After separate approval and an idle manual Desktop close, the Windows-only helper
`shared-transport launch-desktop --executable 'C:\path\to\ChatGPT.exe'` starts the
reviewed installation with a process-local endpoint. It refuses when Desktop is
running and never closes it. The normal application shortcut is the rollback;
there is no global environment or installed-bundle modification. This launcher is
not yet validated with a real Desktop restart; see `shared-queue-audit.md`.
The override lasts for that process only. A later ordinary-shortcut launch uses
Desktop's default transport again. This is an experimental helper, not an accepted
daily launcher or a one-time production migration. Ordinary startup/reboot/update
acceptance remains unresolved; see [ADR 019](session-server.md#ordinary-desktop-startup-is-an-unresolved-release-gate).

For isolated BFF validation, explicitly select a separate `CODEX_MOBILE_STATE` and
`CODEX_MOBILE_PORT`, then run `bff --shared-transport-candidate`. Normal `bff`
ignores the endpoint file and connects through the native proxy directly. Both
paths use ServerCodex and its native queue. `verify --bff-only` covers loopback access controls,
allowlist/no-resume behavior, disconnect uncertainty and version refusal using
synthetic peers. A real observer read confirmed a common daemon without messages.


`ui --session-status-only` checks actual header status summaries, details,
refresh, missing context and draft preservation over authenticated mock BFF HTTP,
plus the Russian large-font quota countdown and unknown/elapsed reset states.
It also accepts `--upgrade-from`, matching `--baseline-test-apk` and
`--baseline-modern-ui` for a scoped signed upgrade: baseline/candidate offline
recovery, private-state restore, the unchanged three-second cold-start gate and
the affected status screens. This mode uses only the test-owned emulator and
rejects `--serial`. Private evidence is in `artifacts/ui-session-status/`. The
full suite also runs both status scenarios. Neither scope establishes original
runtime equivalence or physical-phone acceptance.

`ui --lazy-history-only` uses the same scoped signed-upgrade options and refuses
physical `--serial` targets. Its test-owned BFF advertises `historyGroups`; legacy
mock suites retain the old protocol. It checks closed counts/zero body requests,
active commentary/tool groups across polling, compact progress and cache reuse,
independent nested expansion, actual asynchronous header anchors, cached reopen,
command details and viewed-image preview. Private captures and a numeric request
receipt are in `artifacts/ui-lazy-history/`. Run this plus the full legacy signed
upgrade for a grouped-history release, with matching final candidate APK hashes.

`ui --project-create-only` uses the same scoped signed-upgrade options and refuses
`--serial`. It taps the native project-folder and current-chat menu controls,
checks empty project chats, sends the first synthetic message and retains the old
draft. Private evidence is in `artifacts/ui-project-create/`. Run this plus the
full signed upgrade, matching candidate hashes, before publishing this feature.

`ui --pending-confirmation-only` runs the unchanged native question form against
a synthetic MCP confirmation projection. It refuses existing physical serials
and upgrade mode; this is a backend compatibility check, not a new APK release.
It verifies exact choice submission, preserved main draft, no ordinary consent
message and recreation. Private screenshot/receipt: artifacts/ui-pending-confirmation/.
The separate backend tests exercise actual synthetic Desktop IPC and HTTP replay/
revocation guards. Do not grant a pending work-chat permission for testing.

## Existing-feature regression gate

The pinned Node/JDK/Android tools already provide this gate; no external tool,
SDK update or global configuration is added. Both mobile.ps1 and mobile.sh use
the same mobile.mjs entry points. See feature-regressions.md for the incident,
baseline and evidence semantics.

- verify --bff-only runs Node and exact executed-feature checks and exports real
  adapter queue fixtures; verify additionally runs JVM/lint and its feature gate.
- android-test regenerates the fixture resource before JVM/lint.
- queue-fixtures regenerates only the synthetic native adapter contract resource.
- ui defaults to the production shared queue (the older --shared-queue-candidate
  spelling still works); legacy mode is only --legacy-queue-diagnostic with a
  diagnostic-only scope, never full acceptance.
- Run ui, ui --lazy-history-only, ui --project-create-only and
  ui --pending-confirmation-only sequentially, then feature-check.

Required Node/JVM/method results are checked against contracts/feature-baseline.json.
CI fetches the exact push/PR base for compatibility comparison. Records include
the main APK, instrumentation APK, baseline and source-input digests: changing
adapters, tests or runner scripts invalidates old results even if Git HEAD and
the product APK did not change. Missing/skipped profiles cannot borrow another
profile's passing result. Test fixtures are in ignored artifacts/feature-fixtures
and only test resource/asset source sets; they are not production APK assets.
Freeze these inputs before running verification. Never run two Gradle/UI runners
in parallel; use verify --bff-only for a concurrent backend-only pass.

The R09 localization gate reuses integrity-pinned Opengrep1.33.1, inventories all
main Kotlin sources recursively and rejects incomplete parsing/coverage. Native
RU/EN/fallback voice diagnostics also execute PresentationLocaleScenarioTest
for shipped disclosure/status/copy/editor controls and real quantity resources.
The static gate follows local expression/variable flows; cross-function helper
text still requires review and native language coverage. Raw scanner JSON stays
in memory/private storage; public evidence contains only safe coordinates.

Literal sources use Unicode letter categories, including Cyrillic; supported
Russian UI text must not bypass the English-default resource policy. The real
control corpus retains all seven former positives and adds three non-Latin ones.

R10 pins Ajv 8.20.0 and stream-json 3.8.0 (stream-chain 4.4.1 in the lock).
The latter is ESM; use the supported stream-json/parser.js parser.asStream API,
with explicit byte-mode writes and unchanged raw-token projection. Bootstrap's
existing local npm ci/ignore-scripts path installs the reviewed lock; no global
npm/tool update is needed. Retain original/new framed IPC/schema journeys and
fresh public-coordinate advisory checks without the obsolete four exceptions.

## R08 performance tooling work in progress

The aggregate feature-check now also requires complete current performance
and performance --measure-unoptimized receipts. It rereads the native raw data,
inventories, preserved tool APK and original app artifacts/configurations, using
the pinned native inspector again. A producer, old source, partial case or a
standalone completed flag cannot establish delivery acceptance. Run both modes
locally after the four existing native profiles. No extra tool is added.
See ADR 060; representative physical-device performance remains unverified.

The separate `:performance` com.android.test module pins Android Macrobenchmark
1.5.0 through contracts/performance-policy.json. `bootstrap --ui --performance`
resolves/builds its benchmark/profile variants using the existing private pinned
Gradle/SDK toolchain; it never starts a device. `performance-lock` is the explicit
reviewed dependency-admission command. Review only new metadata/coordinate hashes;
normal builds retain strict verification. Tool-only Wire 6.4.7 constraints fix the
reviewed trace-processor advisory without changing shipping runtime dependencies.
`performance --measure-unoptimized` measures the unoptimized profileable target;
it passes codexPerformanceUnoptimized=true only for the benchmark target's
separate build. Release/preview keep R8/resource optimization; the profile
producer always disables both. A before label must later be backed by actual
D8/configuration evidence, not inferred from the command name.
`performance --collect-baseline` explicitly collects real app/startup rules;
`performance` requires generated rules/R8 outputs for the optimized candidate.
Serial/upgrade/mixed arguments are refused. Raw outputs are retained before
validation, and all receipts remain non-delivery diagnostics at this checkpoint.
Each unchanged method now has its own 600000 ms host bound and captured output
directory before the next invocation clears AndroidX's media directory. The first
whole-class run exceeded that shared bound after three passed methods; its 24
traces and exact source/APKs remain private in r08-whole-class-timeout. This does
not change iterations, assertions or the existing functional launch budget.
Windows ADB directory pulls use short owned temporary staging before Node copies
original filenames/bytes to deep permanent artifacts. An actual 259-character
path probe reproduces failure of the old directory pull; short and explicit-file
controls pass. The corrected production helper passes the same native file/path
control. Capture errors retain bounded redacted stderr and fail closed.
No recursive cleanup or global long-path/system setting change is required.
Each measured JSON must also have the fresh native output.payload.* run ID and
source/candidate/target/tool hashes, exact repeated metrics and matching iteration
traces. Scalar statistics and frame percentiles are recomputed from real samples;
legitimate negative frame overruns remain supported. Capture precedes validation,
which stops before another case on failure. Post-run APK/source changes fail.
Profile generation alone has a separate 1200000 ms per-method host bound: the
pinned AndroidX producer may repeat the shared reading journey fifteen times.
Measured methods retain 600000 ms, their 10/5 iterations and the independent
3000 ms functional startup gate. Missing/wrong collection or enlarged measurement
budgets fail before native dispatch; this is not a change to application latency.
Main app compilations share the explicit kotlinModuleName in performance-policy;
test modules retain their separate identities. Actual Kotlin serializer rules
from a different module are rejected, not rewritten: a producer's variant-only
method name cannot establish matching shipping coverage. Preserve original
pre-generation bytes/security separately when the two source profiles change.
The experimental --prove-unprofileable research mode was removed: AndroidX 1.5
does not enforce that flag on API 31+, as confirmed on our actual API 35 cohort.
Its failed assumption/source/raw evidence remains private; no working shipped
feature or accepted test entry point was removed. Shell profiling remains required
by our target inspector and prohibited in the distribution APK.
No global tool or profiling permission is added to the distributed APK. R8,
generated app rules, full metric/trace admission and complete native acceptance
remain in progress; do not publish this checkpoint.

### Native artifact inspection before measurement

Both wrappers share bootstrap --performance admission for the existing AGP
8.13.2 gradle/builder and Kotlin 2.2.21 JVM stdlib JARs. Their exact JVM filenames
and hashes must match both Gradle verification metadata and toolchain.lock.json;
metadata-only Kotlin all.jar is not executable tooling. The builder already
contains R8 8.13.19 Retrace, so there is no separate downloaded R8 dependency.
Java source-file helpers live under scripts/java and are never app assets.

Before an emulator measurement, performanceConfiguration exports a fresh UUID,
resolved minify/resource/default-rule/full-mode/module flags and hashes of both
actual outputs. The native inspector independently checks the compiled role,
profile/DEX checksum binding, official mapping-file hash and exact startup plus
HistoryScreen/MessageView renderer origins. Position candidates do not resolve
mapping semantics; official R8 Retrace does. Global dontoptimize/dontobfuscate/
dontshrink bypasses are rejected. The optimized benchmark must match shipping
DEX/resources and canonical profile rules; before uses its explicit D8 control.

Every successful inspection saves original APK/mapping/configuration copies and
tool/input hashes; partial or failed native output cannot publish artifact.json.
The old label-only R8 failure remains preserved beside actual positive/negative
native controls. Eleven added mandatory Node controls preserve all original
471 objects and earlier R08 controls (503 current checks). This preflight is
part of measurement, not a replacement for complete current repeated metrics,
all four native profiles, signed upgrade and final source/security admission.

### Review follow-up

The Android recovery screen retries opening private storage. A failed restore
blocks disk commits and pairing while the original file is unreadable.
Unchanged activity responses update freshness without saving the shared file.
The encrypted disk implementation applies persistence bounds on its IO
dispatcher.

Turn continuation uses a shared durable receipt. A positively known transient
failure in the read-only pre-dispatch checks permits a fresh admission of the
same intent. An unconfirmed owner dispatch still cannot be replayed. The
Desktop subscription snapshot is checked synchronously immediately before
dispatch. The installed follower start command has no atomic expected-turn
parameter, so an owner update that has not yet reached the BFF is still a
cross-client race.

Hosted GitHub Actions runs synthetic tests, lint, the pinned security checks
and an APK build using a fresh fixture signing key. It does not need production
BFF access or release signing material. Run all four emulator profiles and both
performance modes locally. The local feature-check requires evidence tied to
the exact release APK and source inputs. Emulator timings describe the test host.
