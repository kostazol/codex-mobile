# Impact validation and delivery

The owner set impact selection as the default on 2026-11-08. Broad module checks
are explicit. This guide describes the commands and reports. The specification
defines current requirements for test selection, evidence, authorization and
delivery timing. [Validation and delivery specification](../openspec/specs/validation-delivery/spec.md)

## Compact agent output

Use `--summary` by default in every [agent session](../AGENTS.md#test-runs-in-every-session).
Each command prints one small JSON object. Scripts that consume full receipts
can continue using the commands without `--summary`.

```sh
node scripts/mobile.mjs validation plan --summary
node scripts/mobile.mjs validation run --summary
```

The plan points to the exact full selection in `details`. Check its changed
paths, unknown paths and selection reasons against the task. The run waits
for all selected workers and records stdout and stderr in a private local
runner log. Wait for the process to exit once. A shell session returned
by the host is still running. Keep waiting on the same handle without
reading log tails. The validator uses no language model. A conclusive run
result ends the check. Report the outcome and any pending checks without
reading successful stage logs or fetching a separate status.

A normal run succeeds only with a fresh admission bound to that execution.
The result includes the attempt ID, producer and counts of executed and
reused stages. `--functional-only` and `--offline` may finish successfully
with `status=functional` and pending checks. Neither permits delivery.
The summary never replaces the receipts checked by the delivery tools.

On failure, read only the reported failed stage logs, or the runner log for
setup and admission errors. Keep diagnostics short and exclude secrets,
messages and private paths. A failure before lock acquisition has no new
attempt and cannot inherit an earlier pass. After a restart or a lost result,
use `node scripts/mobile.mjs validation status --summary` to read the latest
execution on disk. Check its attempt and producer against the intended run.
A prior success alone cannot establish that a new run started. A running
record without the lock is interrupted. Use the existing interruption
procedure below to investigate a stale lock. Status is a read operation,
so inspect its JSON even when the status command exits zero.

## Agent checks

Run these commands from the repository root with the pinned tools installed.

```powershell
node scripts/mobile.mjs dev context history
node scripts/mobile.mjs dev check history
node scripts/mobile.mjs dev check server
node scripts/mobile.mjs dev contracts
```

`context` accepts a module or repository-relative source path. It returns
up to 40 source paths, spec references, direct tests and consumers. Inspect
the files that own the behavior first. Use `validation plan --summary` for
the full selection, including other changes already in the checkout.

`check` accepts a test path to run just that Node file or the JVM or C#
classes declared in it. For example, `dev check server/CodexMobile.Tests/AttachmentApiTests.cs`
generates only the attachment API data. For a module it uses directly named
JVM and C# suites, or Node tests if neither applies.
The `server` shortcut exercises HTTP admission, isolation and source
lifecycle. Choose a narrower feature when a wildcard covers every suite.
The JVM path enables the Gradle daemon and incremental Kotlin compilation.
The runner serializes with normal validation and writes private logs under
`.local/dev-checks`. A `dev-passed` result has `admission: false`. Never use it
to package, activate or publish. Successful cached Gradle tasks may be up to date.

For new Kotlin tests, run `dev register <feature> --suite Class` to preview
unregistered methods. Use `--test method` to narrow the list and `--profile`
for a specific instrumentation profile. Review the delta, repeat with
`--write` and inspect the resulting contract diff. The suite must have one
source definition. Use `dev register all` to preview missing migration entries
for already accepted checks. This operation preserves existing assertions.
Check module ownership separately in `contracts/test-impact.json`. Run
`dev contracts` to check the three manifests and their shared inventory.

`dev deps` inventories pinned versions offline. Use `--online` for public
registry comparisons. Review major upgrades as migrations and change the
respective verification locks together. The Renovate configuration groups
updates when a runner is connected. It does not install a service.

The frozen Fastify oracle uses a separate Ajv 8.20.0 override. Later coercion
of a single null array element changes expected command and receipt fields.
Keep this boundary when updating the independent contract validator. The
catalog generator preserves Unicode 16 casing under Node 24 and checks the
entire table against the existing C# source.

## Preview the next run

Use `node scripts/mobile.mjs validation explain --summary` for a read-only
forecast against the current worktree. Omit `--summary` for selected Node
files and the reasons each module was selected. Use the same base, scope,
upgrade pair and execution mode as the intended run. Explicit module
rechecks force fresh execution. An explanation is optional and never grants
admission. Setup packaging and installation are separate delivery operations.

The forecast checks the same immutable output hashes and collectors used for
reuse. It does not repair indexes, regenerate fixtures or restore missing
files. A missing, intact archived APK pair can be restored by the runner.
Changed bytes require a build. Until those APKs are in place, dependent
native decisions are deferred. A blocked collector or unavailable prerequisite
needs investigation. Only the actual run establishes the final decisions.
Its private log and execution receipt include the reason for each rerun.
On an input mismatch, recent indexes identify changed sections such as
test selection (`definition`), files (`inputs`), runtime, APKs or security.

## Windows Setup validation

For changes to Setup dispatch, installation paths, or sign-in registration,
exercise the affected Setup command with an isolated Windows fixture. The
entry-point test runs the real update dispatch and the startup hash reader
with fixture data. The transaction tests cover update, rollback and recovery,
including an active Desktop owner with a retained launcher and a refusal if
that retained boundary changes before the Bridge drains. Use the owned launcher and shortcut checks in
`tests/windows-installer.test.mjs` to verify which entries are created,
preserved and removed.

For Setup window changes, use the Windows `setup-ui` case in the same suite.
Check the confirmation, running and result states with an isolated payload.
Verify that diagnostics start collapsed, that the user can toggle them during
and after Setup, and that failures keep the saved report accessible.

Record payload validation, isolated update execution and installed readback as
separate results. `-ValidateOnly` checks the package and prerequisites.
An isolated update test establishes the dispatch and its state-preservation
boundary. For an authorized live replacement, follow the
[Windows Setup update procedure](pc-server-lifecycle.md#windows-setup-update)
and verify the installed version, retained state and any requested UI in
the running Bridge.

## Normal work

For Desktop/native integration, apply the [compatibility acceptance procedure](desktop-compatibility.md)
alongside the selected tests. Synthetic upstream success and server health do
not replace current live send/queue-consumption evidence or the explicit owner
verdict. A changed Desktop/native fingerprint invalidates old live proof.

For project names or historical workspace files, start with the
[Windows regression command and installed checks](desktop-compatibility.md#project-and-workspace-file-checks).
They cover source changes and external Desktop updates with an empty diff.
The existing Windows C# and Android cases cover these boundaries:

| Scenario | Automatic check |
| --- | --- |
| Desktop alone supplies an assignment | `NativeCatalogTests.DesktopOnlyProjectMembershipAppearsInRecentAndFilteredCatalogs` covers recent rows, project folders, explicit projectless state and foreign or deleted mappings. `DesktopProjectToolsTests` covers local-owner history and conflicts, and `DesktopProjectCreationTests` covers the exact-match creation guard. |
| Desktop history is transiently incomplete | `NativeCatalogTests.RecentProjectMembershipUsesExactDesktopReadWhenHistoryScanFails` covers a previously resolved project across cache expiry and incomplete history. `IncompleteDesktopHistoryTriesAnotherVerifiedCaller` covers recovery of the complete snapshot through a different caller. |
| The Android switcher receives a project | `NavigationActivityScenarioTest.projectsQuickSwitchAndActualActivityAreSeparateReachableViews` asserts both visible project labels and search by project name. |
| Windows historical workspace link | `HistoricalAttachmentApiTests.WorkspaceMarkdownApkLinkReturnsEveryByteOverAuthenticatedHttp` exercises `C:/…` and `/C:/…`, metadata and exact streamed bytes. `WindowsSlashPrefixedDriveLinkCannotOpenProtectedOrOutsideFiles` covers the protected, outside, alternate-stream and network path refusals. The slash-prefixed and Windows denial cases execute on Windows. The Ubuntu CI run proves portable behavior. |
| Android saves an authorized file | `MessageMediaDownloadScenarioTest` exercises cancellation, the system picker, the download notification at 50%, its replacement by the save result and exact saved bytes with a supplied openable attachment descriptor. |
| Windows Bridge switches an ordinary Desktop to shared mode | `desktop-host.test.mjs` verifies the installed launcher dispatch. The Windows-only case `Windows launcher gracefully switches only the exact hidden Desktop owner` in `windows-installer.test.mjs` uses isolated Windows processes to verify shutdown without a visible window, exact owner matching and refusal. |

Installed readback supplies independent evidence for the real Desktop project
catalog and Windows path resolution through the public Bridge. Compare results
against the [accepted functional baseline and current limits](reference/desktop-function-restoration-20261127.md#capability-matrix).

Real diagnostic chats follow the [quiet lifecycle](diagnostic-chats.md): dated
TEST names and exact-ID production Push suppression before work, isolated test
targets for Push checks, and verified archive in `finally`. Preserve creation
receipts and report deferred cleanup. Never discover cleanup targets by title.

Legacy fixture collection rejects unexpected machine/storage failures instead
of turning them into expected API outcomes. Only classified collection failures
can retry, at most three times, each in a new complete corpus. Failed corpora
and bounded diagnostics remain retained; scripted refusal vectors, test counts,
assertions and the frozen reference stay unchanged. Missing diagnostic retention
or an unknown failure stops collection. A failed collection is not a C# product
regression or a passing test execution.

Reviewed class selectors must include their transitive fixture readers. Source
validation includes observation, retry and goal fixtures. History validation
includes media fixtures. Goal and composer UI changes select both
`GoalStateTest` and `ComposerFeedbackScenarioTest`. Bridge native source changes
select `GoalTests` even when the test file itself is unchanged.

1. Run `node scripts/mobile.mjs validation plan --summary` before changing behavior and
   inspect changed paths, selected modules and reasons. Recheck the plan after edits.
2. Run `node scripts/mobile.mjs validation run --summary` during implementation. It chooses
   tests from `contracts/test-impact.json`, checks results and writes admission.
   While iterating, `validation run --functional-only --summary` deliberately leaves security
   pending and cannot admit or prepare delivery.
   `verify` and `release-validate` use this same default.
3. Use the returned summary. Fix a failure before resuming the same command.
   Successful stages reuse immutable raw results only when relevant inputs match.
4. For a publication request, go straight to [the retained build](#retain-a-verified-release)
   when available. Delivery uses `deliver prepare --notes-file <workspace-md>` for artifact
   releases (`deliver prepare` for source-only), then `deliver publish --confirm-owner-publication`
   only with applicable owner authorization. Prepare is local. Publish checks the
   admitted source, exact frozen APK/checksum, configured channel and signing identity;
   downloads and verifies draft assets and checks the prepared description before
   publishing. Neither step starts a
   build, functional suite or benchmark. Expired security requires a separate check.
   Use `bridge` for Windows Setup, `macos` for the Apple silicon server or
   `bridge,macos` for a shared server release. A server package release
   includes an admitted APK only when the request includes `apk`. Asset publication also
   pushes the exact admitted source commit to the configured repository's
   `main` and creates the matching tag. The owner's request to publish the
   current fix or release covers all of those standard delivery steps.
   Ordinary Android and Windows releases use `v<version>` and GitHub's full
   release status. Specify a `-preview.N` tag only for an authorized preview.
5. Completed compatible PC server changes also require automatic activation of
   the admitted server under the owner's standing authorization. Follow the
   [restart/update algorithm](pc-server-lifecycle.md), establish the affected
   execution boundary and verify installed endpoints and pairing. Independent
   Desktop activity alone does not require waiting. A same-package recovery
   restart reuses the installation; documentation-only work does not restart it.
   Do not ask for routine update confirmation or report a package as an installed fix.

Use `node scripts/mobile.mjs validation run --offline --summary` on a bootstrapped local
machine when external admission checks are unavailable. Gradle uses its verified
local distribution and package cache. .NET uses installed packages and an empty
attempt-local source. The runner executes the same local stage selection and
records selected live FCM and security as pending. Explicitly requested
controlled diagnostics run locally with the same offline tool cache.
A later normal run reuses matching original local evidence and runs the remaining
checks. The offline receipt is ineligible for delivery.

Publication applies to the specific authorized release. The owner granted
standing authorization on 2026-11-14 for compatible PC server activation after
completed, validated server work; it does not authorize APK/source publication,
cloud/network changes, startup-policy changes or destructive/incompatible migrations.
The 2026-11-08 approval covered that APK and state-preserving C# PC update.
[Original record](reference/complete-history-messages-20261108.md)

For a publication request, verify the existing configured GitHub repository's
live identity and visibility, current remote `main`, the unpublished committed
diff, and the admitted security evidence. The open-source repository
`kostazol/codex-mobile` already publishes its source. Use the same owner
publication authorization for the source push and the requested assets, and
give these facts to the tool approval reviewer before dispatch. Private state,
credentials, transcripts and diagnostic artifacts belong outside the published
source and package.

## Release notes

Every published stable release and preview needs a user-facing description. Review
the last published release carrying each requested artifact, its exact tag,
the new source diff and the current validation receipt. For a joint
release, account for the differences from each artifact's
previous release independently. Cover the shipped changes, even when some
source changes were distributed earlier for another platform. Keep existing
substantive descriptions when auditing historical releases.

Write one Markdown document in the workspace with the following sections.
Supply the same information in Russian and English, using the product's
localized labels where known.

```markdown
# Русский
## Изменения

# English
## Changes
```

Fill each changes section with concrete, user-facing changes and fixes,
identify the version and platform of each included artifact, and give relevant
installation or upgrade instructions and known product limitations. Include
links to the matching release or installation guide when they help the reader.
A short fix can have short release notes. Omit validation sections, test counts,
and descriptions of completed or pending checks. The current validation receipt
and handoff retain that evidence. Avoid placeholders, private paths, transcripts
and unsupported compatibility claims.

For example, after preparing the content in a task-owned file, use

```powershell
node scripts/mobile.mjs deliver prepare --tag $tag --notes-file $notesFile --bridge-setup $setupReceipt
node scripts/mobile.mjs deliver publish --confirm-owner-publication
```

Set the variables to the requested release tag, completed Markdown file and
matching Setup build receipt. Omit the Setup receipt for an APK-only release.
The preparation
step validates the bilingual structure and freezes the description by digest
with the exact approved assets. The publisher checks the draft body and the
published body against those notes. On an existing published release with an
edited description, reconcile the difference before retrying. Do not silently
replace a substantive published description with a generated summary.

For a release with macOS, explain that the Apple silicon app is
a preview. Mention macOS 15+, both Arm64 .NET 10 runtimes and the unsigned,
unnotarized installer and app in both languages.

For source-only publication, `deliver prepare` creates no release tag or
description.

## Stable releases

The regular Android and Windows Bridge release channel is stable from
`v0.11.122`. Use a plain version such as `0.11.122` when building Windows Setup
and publish it at `v0.11.122`. The delivery command defaults to the plain APK
version tag and verifies the intended GitHub prerelease status. A stable release
becomes the latest full release. An explicitly authorized experimental release
can still use `v<version>-preview.N` and remains a GitHub prerelease.

An existing tested preview APK can be promoted to the stable channel with
its original versionCode when its signed bytes have exactly the published
digest and the current source has a matching admission. A new APK digest
requires an increased versionCode. Build Setup for the exact stable tag,
verify its receipt and checksums, and preserve the existing update-channel
identity. Android and Bridge must recognize normal version tags alongside
historical preview tags. Verify the advertised version, release type, the
public download links and the matching asset bytes.
For standalone artifact releases, choose an unused stable version. Publish
matching versions jointly when the owner requests multiple platforms.

For the public Windows Bridge, `deliver prepare` also generates and freezes
the compatibility catalog companion. If compatibility inputs changed, add
`--bridge-activation <installed-readback-json> --bridge-acceptance <live-acceptance-json>`
using the candidate qualification receipts. See the [catalog release procedure](desktop-compatibility.md#qualify-the-new-bridge-before-release).
Each shared qualification needs a matching installed tuple, an edit and move
of three waiting messages, exact ordered consumption on Desktop and verified
model and effort inheritance. The private evidence includes per-turn input
hashes. Only the release criteria and receipt digests appear in public reports.
Old FIFO-only reports require fresh acceptance once.
The publication command checks the companion and its fresh security receipt
without running the functional pipeline again. It publishes the catalog on
main and reads it back before exposing the draft release. The artifact tag
continues to identify the exact admitted Setup build source. Retry the same
prepared publication if the companion security or public catalog readback
fails. The next impact plan starts at the published companion tip.

After a public Windows Bridge release is visible with its verified assets,
the same publication command copies its exact `bridge-release.json` into
the public repository's `bridge-updates` branch. It verifies the raw manifest
before marking Bridge delivery complete. This branch is separate from the
source baseline. Other artifact releases leave the Bridge manifest alone.
If the pointer update is interrupted, retry the same prepared publication.

### Retain a verified release

Before a new build, compare the proposed version with the published versions
and tags for all affected platforms. Set the Android version and code, then
check the proposed version locally. The command checks local tags, retained
versions, installed Windows Setup version and the published APK code as
applicable. The optional notes file gets an early structural check.

```powershell
node scripts/mobile.mjs deliver preflight --targets apk,bridge,macos --tag "v$version" --notes-file $notesFile
```

Commit product changes, version, handoff and known release links together.
Run normal validation once. Build the Windows and Mac packages from the
same clean commit, complete the applicable installation and qualification,
and keep the exact local bytes for later. For a fresh Bridge qualification
add both `--bridge-activation` and `--bridge-acceptance`. Use only the affected
targets and their corresponding receipt arguments. APK-only retention needs
just `--targets apk --tag "v$version"`.

```powershell
node scripts/mobile.mjs deliver retain --targets apk,bridge,macos --tag "v$version" --bridge-setup $setupReceipt --macos-build $macReceipt
```

Retention writes a private immutable record in
`.local/impact-validation/candidates/`. Keep its frozen assets, raw execution
objects, admission, build index and referenced private qualification files.
Retention does not start the owner's clock or publish anything.

The retained tag pins the original attempt and receipt digest. A successful
check of a different scope can become the latest admission without displacing
the release. Reuse verifies the original raw execution and the current index
for each stage and input digest. Missing or invalidated evidence, a failed
latest attempt and expired security evidence block preparation. A failed
forced check invalidates that input even after a different scope succeeds.
Only complete, verified files enter the immutable archive.

On the owner's later request, begin immediately with the requested targets.
Use the retained tag and the final bilingual notes. No rebuilding, new version
or validation run is needed when the inputs and admission are current.

```powershell
node scripts/mobile.mjs deliver begin --targets apk,bridge,macos
node scripts/mobile.mjs deliver prepare --tag "v$version" --notes-file $notesFile
node scripts/mobile.mjs deliver publish --confirm-owner-publication
```

Begin lists retained tags. With no tag or package arguments, prepare selects
a unique stable set matching the exact current commit and requested artifacts.
It checks the notes before collecting proofs. The original signed APK and
instrumentation pair can be restored from verified raw objects after Gradle
cleanup. Existing mismatched files, changed receipts or missing raw evidence
block reuse. Check the actual failure before retrying.

If an upload stops, keep the same request and plan. Reconcile the remote tag
and draft before retrying the publish command. The publisher checks the active
request, tag source, release identity, channel and asset inventory. It reads
back the existing draft files and adds only missing files. An unexpected or
changed file blocks recovery. The complete set is downloaded and verified
again before publication. A changed request requires its own preparation.

After a committed change to release links or the handoff, specify the original
tag. If the admission needs refreshing, run the normal impact plan and runner
once. Matching functional results stay reusable. A new security check covers
the new history or an expired receipt. Only the two root READMEs, handoff,
agent installation guide and Quick Start and Push Notifications wiki pages
can follow a retained build. The release tag stays on its producer. Main
includes the admitted documentation and any generated catalog commits.
Changes to packaged files or product inputs require a new candidate.

### Joint Android and server release

Start the request with `node scripts/mobile.mjs deliver begin --targets apk,bridge,macos`.
When no retained set exists, use the matching original package receipts.
After validating the clean source and obtaining the Windows Setup receipt,
use the same plain version for the Mac package, APK and Windows installer.

```powershell
node scripts/mobile.mjs server-macos-package --version $version
$macReceipt = "artifacts/codex-mobile-server-$version-macos-arm64/macos-build.json"
node scripts/mobile.mjs deliver prepare --tag "v$version" --notes-file $notesFile --bridge-setup $setupReceipt --macos-build $macReceipt
node scripts/mobile.mjs deliver publish --confirm-owner-publication
```

The local Mac receipt binds the clean commit and source inputs to the
`.pkg`, portable `.tar.gz` and both SHA-256 files. Keep it local. The draft
must contain exactly nine matching assets for the full request. A missing
receipt, different source or altered file blocks publication. The stable
tag identifies the release version. Mac runtime support remains a preview.

## Freeze the candidate

Finish the source commit before the final security check so its reachable-history
identity is already frozen. The final `validation run --summary` includes
security for source-only plans too.
The first public release covers the public source tree. The tracked legacy APK
baseline supplies its historical version and checksum. The first verified
public delivery establishes a baseline in the new Git history.
Unchanged functional stages reuse their original executions; security expiry or a
new reachable source commit does not force compilation or functional reruns.
A source-only fix does not create an unrelated APK version. A new APK must have
an increased versionCode; set the intended version before validating final bytes.
Android checks bind the generated fixture files in `artifacts/feature-fixtures/android`.
C# comparison responses stay in the receipt corpus for the attempt that generated
them. The reader checks those responses against the tracked contracts before the
successful corpus is disposed.

The specification stage compares `contracts/feature-baseline.json` with
`contracts/server-migration.json` before the expensive tests start. Keep
each feature and its exact named checks in sync. Adding an inventory entry
does not establish that the check passed.

When a local plan selects standalone C# tests and JVM/lint, it prepares Android
assets first and runs both checks concurrently. The C# worker owns its fixture
clock and process. Reviewed class selections generate their required oracle
families in the original order. Full and unreviewed selections prepare the
entire corpus. Every worker gets its own fixture directory for writable evidence.
Desktop runs after both workers finish. When a plan selects
the Node migration foundation and JVM/lint without Desktop, only that foundation
suite runs alongside JVM/lint. Other Node checks and all APK/native stages stay
sequential. The parent waits for both workers and verifies their reports
independently. Failure or interruption blocks later stages, and a successful
peer remains reusable on retry. Hosted CI retains sequential stages.
Local Windows plans give the C# foundation its own stage even for a narrow
selection because the migration suite runs every C# case. Windows startup
journeys run serially. On Windows, `server-test`, the standalone impact
worker and the Node foundation use xUnit `--max-threads 4`. This limits
competing HTTP server fixtures and temporary state writes. The service keeps
its normal processor count. On Windows, xUnit starts the large Desktop queue
admission and shared question route collections early so other workers can
run the shorter collections alongside them. Six large HTTP fixture sets run as four ranges
each. Each range retains the original xUnit deadline and keeps requests,
replays and journal checks for a case together. The foundation requires all
four ranges in the TRX. Its Windows process guard allows ten minutes for
restore, build, the full suite and the report. When investigating timeouts,
compare overlapping test intervals in the TRX reports and check which stages
ran alongside the failing tests.

Use `--upgrade-from <previous.apk> --baseline-test-apk <matching-tests.apk>` when
checking an upgrade. Baseline APKs must have the established signing identity.
These arguments apply to selected native journeys, which run the signed upgrade.
The historical fixture seeds the old APK's encrypted state. The runner then
stops that fixture and uses the current C# host for the candidate with the same
synthetic account and paired device.
Restoring Android state between selected methods leaves the fixture's device
request count intact. Each project creation journey starts in its own rate
window. The run records the boundary and keeps the normal limit and all
submission and history assertions within each journey.
Current-APK composer, queue, question and FCM profiles run separately against the
same admitted candidate; their explicit diagnostic guards reject upgrade flags.
Keep every selected profile and the native signed-upgrade journey in the plan.
Use the current candidate for UI regression checks. The signed-upgrade journey
uses the baseline only to establish and verify continuity of stored state.

## Explicit broader checks

`node scripts/mobile.mjs recheck server` runs all C# tests, host checks and
relevant native integration. `recheck apk` runs all JVM cases/lint and all four
accepted Android profiles plus selected related checks. `recheck status`,
`recheck questions`, `recheck push-runtime` etc. force that feature's checks.
Explicit modules add to the current diff; they cannot hide other changed code.
All requested checks rerun even if cached. `recheck all` selects every module,
including controlled benchmarks. `release-validate --full` preserves the earlier
12-phase release workflow; `verify --full` preserves the complete code checks.
Never silently choose these broad commands for a small fix.

## Selection and matrix maintenance

| Change | Default checks |
| --- | --- |
| Quota screen, timer, strings | Quota JVM, two status native suites, lint/build and short minified/install/restore setup |
| Push presentation | Child UI state and selected Push UI case |
| Push registration/runtime | Intent, payload and registration state, notification UI, isolated live FCM with a configured Bridge fixture or the neutral Push checks without it |
| Server status | Owning C# tests and C# native status; unchanged APK may be prepared for the fixture without creating a new app version |
| Shared transport, auth, storage, wire protocol | Owning checks and declared consumers |
| Release publication or security receipt tooling alone | Owning Node suites and final security, without emulator smoke |
| Shared test tooling or unknown inputs | Selected tooling regression, changed test suites and short minified smoke |
| Native acceptance harness | HTTP fixture controls, minified install and restore, composer, queue and storage recovery |
| Documentation | Strict specifications; no APK or performance experiment |
| Performance producer | Affected tooling tests and functional APK checks. Controlled measurements require an explicit request |
| `recheck performance` or `recheck all` | Both controlled modes and their paired evidence check |
| Performance report consumer | Its regression tests; no new measurements |

With the empty Push fixture, `neutral-push` checks the signed APK marker and
the Android test verifies that Firebase stays uninitialized on an unconfigured
Bridge. A configured Bridge fixture runs the isolated live FCM profile using
the same APK. That profile enrolls through client settings from the paired PC
and verifies notification delivery to the isolated Android emulator.

The matrix lists source ownership, dependencies/consumers and exact test selectors.
Add a new source/test to its feature. Unknown files expand conservatively and
appear in plan. Shared changes reach consumers; a leaf change does not select all
its dependencies' other consumers. Version-only edits use the unique version
declarations and a reviewed Gradle file shape. For the move to dedicated Android
test fixtures and removal of unused AndroidX Test Rules, the planner preserves
APK build, JVM/lint and native coverage and skips controlled benchmarks unless
explicitly requested. This exception compares complete build scripts and allows
only the two anchored version values to vary. An unreviewed Gradle change keeps
the broader checks. Changed test files are included automatically. A deleted
selected test fails until its mapping or replacement is reviewed.
The APK build binds the pinned native tool selection used by keep-rule inference.
Changes to helpers that inspect or retain producer artifacts select the
corresponding Node checks. An explicit performance request selects both
controlled modes. A change limited to artifact inspection or mapping retention
can still reuse the APK compilation.

Selected native methods restore the encrypted paired Android baseline before each
independent method; changing chats/plugins in one test cannot alter another
method's starting conditions. Controls live only in the instrumentation APK and
require an owned emulator. Impact native stages use the current C# HTTP host
with an isolated synthetic source. When APK and server checks select the same
journey, the planner runs it once. Lazy history and confirmations keep their
dedicated profiles.
The functional cold restore starts a fresh process and requires a readable
current chat and visible saved draft within 30 seconds on the healthy fixture.
It runs once when it also prepares the independent native baseline. The
separate transport-loss journey covers the offline screen and retry control.
The first C# native worker publishes the test host for that validation attempt.
Later workers verify its source and runtime-file hashes before reusing the
package. Each worker starts its own fixture and the runner disposes of the
package when the attempt ends.
Consecutive local C# selections for APK, server or smoke checks and the
composer, queue, storage recovery, lazy history, confirmation and question
profiles can lease one runner-owned emulator in turn. A profile verifies its prepared inputs before
acquiring the emulator, resets the app and test packages, and enrolls against
its own C# fixture. The child drains its fixture and releases its device
mapping before the next profile. The runner closes the emulator and ADB
before another stage or the terminal receipt. CI, full UI, live Push,
performance, project creation and signed-upgrade runs use
separate emulator runs.
The C# test host and each executed controlled measurement verify the frozen
reference before starting the emulator. The Android fixture asset cache covers
the generated test data. The C# source peer runs its TypeScript source directly
with the pinned Node runtime.
Question skip/answer/history is kept as its established preparation/receipt journey
instead of starting the answer method without its required saved question draft.
Queue storage recovery runs in its two-phase fixture with an actual simulated
write failure and a separately checked recovery. A generic paired emulator
cannot replace that fixture.

Between independent cohorts, the owned C# emulator fixture stops the app and
advances only its rate-window clock by one minute. It keeps the same backend,
paired device, queue and storage. The HTTP acceptance test exercises both real
quota buckets and verifies that expiry and device state are independent of this
clock. Reference and explicitly supplied devices use elapsed wall time.
The result records each boundary and its elapsed time.

Selected Node/JVM suites retain accepted named checks from the feature baseline.
Empty, skipped, failed, missing or stale outputs fail admission. Native selectors
resolve actual Kotlin classes even when several classes share a file. The four
full APK profiles remain available for explicit checks.

## Evidence and limitations

`.local/impact-validation/` contains the plan, latest attempt/admission, original
producer commits, stage indices and hash-addressed immutable raw reports. A failed
explicit recheck invalidates the latest admission and the failed stage index.
Native results bind exact app/test APK bytes; C# native/live results also bind the
C# runtime and fixture inputs. Overwritten APK outputs invalidate build reuse.

When the impact plan includes the Node migration foundation, `node-csharp`
archives its original C# TRX with the Node report and checks the selected C#
classes against that TRX. Plans without the foundation use a separate C# stage
when selected.
A shared lock excludes concurrent legacy/impact runners. Do not delete a live lock.
`validation status --summary` reports the latest execution. A finished local run leaves
an `incomplete` admission marker with its pending checks. A complete execution
leaves `awaiting-admission` until the independent verifier binds its exact
receipt bytes and replaces the marker under the shared lock.
On SIGINT or SIGTERM, the impact runner stops dispatch and waits for active
checks. The native UI worker handles a signal delivered to it by stopping at
the next safe boundary and tearing down its owned emulator, ADB and fixture.
An active synchronous tool call can delay that boundary. If the signal reaches
only the impact runner, the active worker can finish and leave reusable proof.
The interrupted attempt cannot admit a release. Wait for it to release the lock.
After a hard interruption, check the recorded runner PID, its workers, the owned
emulator and fixture listeners against the interrupted attempt. Once those
processes have exited, preserve the stale lock and running receipt with that
attempt. Rerun `validation run --summary` with the original base and flags. A normal retry
reuses only verified matching stage proofs. Explicit `--module` forces execution.
Docs-only changes can refresh admission while reusing unchanged code stages.
Older global receipts are never rewritten into scoped proof. Unselected features
are reported as not run, not as a fresh pass for the candidate.

CI runs the same diff planner and selected automated checks, with no production
state, private signing secrets or physical-phone acceptance. The workflow calls
`bootstrap --ci` once to provision the pinned base tools and .NET SDK, and
includes emulator tools when client checks are selected. Real FCM and the
controlled local benchmark pair remain explicit pending local checks when selected
in hosted CI; a green automated job with pending checks is not delivery admission.
The workflow's manual module input requests server/APK/feature/all checks.
Security, signing, build and actual environment startup still cost time. This
policy removes unrelated functional suites and repeated delivery work; it does
not promise a fixed release duration on every machine or cold tool cache.

## Execution reuse and report repair

Execution schema 2 uses separate per-worker inputs: C# sources and fixtures for
server checks; Android/JVM sources and the actual JDK for JVM; main/test sources,
Gradle/configuration, generated assets and signing-key identity for compilation.
Native execution binds the worker/fixture sources and both exact APK hashes; only
C# native/live execution adds C# inputs. Literal script dependencies are followed.
Changes to delivery or collectors do not enter unrelated execution keys. Node
regressions still rerun when the tooling they test changes.

Reviewed Node suites have distinct scanner, security, delivery and performance
groups. Each group binds its tests, reporter, imports, tooling and declared
computed reads. Unclassified suites keep conservative plan inputs. Prepare
selected TypeScript outputs once on the first Node cache miss. Windows startup
and C# foundation isolation still apply. Local scanner fixtures can run during
APK assembly, and synthetic delivery tests can run during final security.
The runner drains both peers and archives each outcome separately. Hosted CI
keeps sequential execution.

Controlled measurements bind the producer and both exact APKs. Pair admission
binds its own checking code and the two ordered original cohort execution IDs.
A change confined to the report consumer leaves the measurement keys valid.
The first adoption of the separate producer key requires fresh measurements.
Earlier raw results retain their original keys and provenance.

A successful child exit archives raw outputs before parsing. Each native attempt
has an empty owned output directory and an explicit raw file manifest. Collection
checks completed reports, counters, required methods and current accepted checks.
Collection is derived evidence with its own identity, not a relabelled execution.
After repairing a collector, retry validation: the same original raw execution can
be recollected. Missing, changed, skipped, failed, truncated, stale or wrong APK
reports fail. A failed forced execution removes that stage's previous reusable
index. Old schema proofs are retained but cannot be promoted into schema 2.

Compilation identity does not depend on security freshness. Final security is a
separate stage and archives its accepted report; delivery checks that immutable
report against current source/history and expiry. It never scans or builds as a
side effect. Complete source/docs and commit before this final stage. Reusing
functional evidence preserves the original producer, execution ID and raw hashes.

## Measure the owner's actual waiting time

At the publication request, before validation or review:

```powershell
node scripts/mobile.mjs deliver begin --targets apk,server --requested-at 2026-11-08T08:46:41Z
node scripts/mobile.mjs deliver status
```

Use only requested targets (`apk`, `bridge`, `macos`, `source` or `server`).
Omit `--requested-at` only when the original timestamp is unavailable.
Begin resumes an open request with the same targets. Use `--new-request`
to start a different request. Prepare binds the frozen source and assets
and resets obsolete target completions if the candidate changes. Publish
records readiness for each artifact after remote byte and source readback.
A separate server-ready --evidence <workspace-json> records a server readback with
schema 1, kind server-delivery-readback, requestId, source, passed, checkedAt,
permanentPairingPreserved and checks {health:200, unauthenticatedSession:401,
internalEndpoint:404}. Its activation {file,sha256} must reference the actual
successful applied, non-rolled-back activation completed within this request
and linked by id, descriptor and release path to a hashed immutable plan. The
readback includes plan {file,sha256}; the plan binds the accepted global
sourceSha256, production descriptor and verified package file hashes. Older plans
without this binding fail closed; do not retrofit an old activation with new source
metadata. Create the complete bound plan before an authorized activation.
These records document an authorized activation; this command does not activate a
server. Protected production state is not an evidence-file destination.

requestToReadyMs ends only after every requested target passes readback.
deliveryCommandMs measures the publish command including its local/remote checks.
If begin was omitted, prepare records startBasis=prepare-fallback and total
owner waiting time remains unknown. Never describe a 32-second final command as
a fast release if the owner waited two hours through preparation and retries.

Literal dependency closures remain conservative across guarded legacy UI branches;
scanner source edits may still invalidate native proof. Expiry of an unchanged
security report does not. This is separate from delivery/collector-only reuse.
