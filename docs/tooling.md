# Tool registry

Use [impact validation](test-validation.md) for the normal development and
release path. This registry describes the tools and command ownership. The
checked-in locks are authoritative for versions, sources and integrity.

## Workspace cleanup

- Record the task's scratch paths, processes and Git worktrees when creating
  them. Use one task-owned directory under `.local` for ad hoc transient copies
  and keep using the existing output locations of maintained runners. Share a
  compatible pinned tool cache across checkouts when the launcher supports it.
- In `finally` and at closeout, stop the task's own test processes through
  their normal teardown. Remove its scratch directories, staging extracts,
  duplicate builds and interim logs once their consumers have finished. On
  failure, retain the bounded diagnostics required to reproduce or resume the
  issue. Record the retained path and the event that makes it disposable.
- Keep the installed configuration, runtime and state, production `.local/bff`,
  pairing, signing material, private source data, backups, rollback packages and
  activation receipts. Preserve exact inputs and raw evidence still referenced
  by a validation, release, upgrade baseline or handoff. Reclaim old artifact
  copies after checking those references and verifying the required copy.
- Reuse the runner's managed `codex-play-api35` device profile for ordinary UI,
  signed upgrades, performance and live FCM checks. Share a compatible
  `CODEX_MOBILE_TOOLS` root for sequential work across checkouts. Treat profiles
  created in a task's isolated tools root as temporary, including profiles
  with the standard names. Record the `.avd` directory and matching `.ini`,
  and save the required logs, screenshots and receipts outside the guest.
  Close the emulator and ADB processes the task owns, then remove the
  temporary pair and verify both paths. Retain guest data only for a named
  pending check, upgrade or diagnosis, and record its path and condition for
  removal in the handoff.
- Keep the active SDKs, package caches and managed base emulator profiles.
  Review project-local download archives, partial downloads and old build
  outputs for removal when the installed tools or verified replacement are
  available and no active job owns them. Use the existing
  [fixture cleanup](#local-c-test-fixtures) command for C# synthetic corpora.
- For a finished worktree, check its tracked, untracked and ignored contents,
  references from other tasks, and reachability of its HEAD from a durable ref
  outside the worktree. Retain unpublished work and required artifacts first.
  Use `git worktree remove` without force and `git branch -d` for merged local
  branches. Check remote branches separately before any remote deletion.
- Limit manual cleanup to reviewed paths inside the selected checkout. Resolve
  each target, check for links and junctions in the path and its children, and
  remove the exact entries. Keep unknown, shared and active items for their
  owner. Verify removed paths and Git refs. After a large run, check the size of
  the retained task outputs along with `.local` and `.tools`.

## Set up the selected work

Run from a full Git clone. On Windows, use `scripts/mobile.ps1`. On Linux,
use `bash scripts/mobile.sh`. Both invoke the same `scripts/mobile.mjs`
entry point. Tool installation is process- and project-local. Bootstrap
reuses eligible installations and leaves persistent User and Machine PATH,
shell profiles, drivers and existing services untouched.

| Work | Setup |
| --- | --- |
| Base tooling and Android SDK | `bootstrap`, then `doctor` |
| Isolated Android emulator | `bootstrap --ui`, then `doctor --ui`. Routine checks reuse the Android 35 Google Play AVD `codex-play-api35` |
| C# server, Windows Bridge or final security | `bootstrap --desktop` provisions the pinned .NET SDK. `doctor --desktop` verifies it |
| Pinned scanners only | `security-bootstrap` |
| Controlled Android performance | `bootstrap --ui --performance` when selected |
| Original-app runtime research | `reference-bootstrap` or `reference-bootstrap --google-play` on its separate AVD |

Run `doctor --desktop` before a final `validation run --summary`, even for documentation.
The security stage checks NuGet dependencies. If the wrapper reports a missing
SDK, read the version from [global.json](../global.json) and check for a
project-managed copy in `.tools/sdk-<version>/dotnet`. Compare the platform
checksum in its `.codex-mobile-integrity.json` with the
[SDK lock](../scripts/desktop-tools.lock.json). If it matches,
prepend that directory to PATH for the wrapper process only, rerun
`doctor --desktop` and use the same environment for validation. Preserve
any older `.tools/dotnet` installation. On a fresh checkout use
`bootstrap --desktop` as listed above.

Use `bootstrap --ui` in place of the base bootstrap if emulator work is already
known. Base bootstrap includes the scanners and locked npm installation. SDK
licenses are accepted by the wrapper. Android Studio, global Gradle, Docker and
Python are not required for ordinary build and verification. Windows/Linux x64
are supported for managed .NET and scanner setup. Keep installed or external
tool directories separate from project-managed cache cleanup.

On Windows, the .NET SDK can add `DOTNET_CLI_HOME\.dotnet\tools` to User
PATH on its first command in each new CLI home. The maintained launcher uses
`dotnetEnvironment` to set `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0`. Pass the same
setting in the actual child environment when an ad hoc probe or copied release
helper uses a fresh home or rebuilds the environment. Verify a new launcher
against the raw User PATH before and after its first command.
[.NET environment variables](https://learn.microsoft.com/dotnet/core/tools/dotnet-environment-variables#dotnet_add_global_tools_to_path)

Hosted GitHub Actions runs `ci-plan` before restoring the separate emulator
cache. It runs `bootstrap --ci` once with that selection, including the .NET
SDK for security audit. Scanner caches contain only the pinned tools.
It provisions the owned emulator image only when the plan needs a client run.
The workflow checks KVM before `doctor --ui`. Automated CI evidence does not
contain production state or release signing material. The real FCM and
controlled benchmark checks remain local when selected.

## Versions and update ownership

| Tool or dependency | Pinned source |
| --- | --- |
| Node 24.24.0 on development machines and CI | [Node bootstrap lock](../scripts/node-bootstrap.lock) |
| OpenSpec, TypeScript, Wrangler and test dependencies | [package manifest](../package.json) and [npm lock](../package-lock.json) |
| JDK 17/21, Android compile SDK 37.1, target 36, build tools, ADB and API 35 emulator packages | [Android toolchain lock](../scripts/toolchain.lock.json) |
| Gradle 9.8.1, AGP 9.4.1 and built-in Kotlin with Kotlin plugins 2.5.0 | [wrapper properties](../apps/android/gradle/wrapper/gradle-wrapper.properties), [toolchain lock](../scripts/toolchain.lock.json) and [Android build](../apps/android/build.gradle.kts) |
| Offline QR pairing | Android uses JourneyApps 4.3.0 and ZXing Core 3.6.0 (Gradle verification metadata). Windows uses QRCoder 1.10.0 (NuGet package locks). macOS uses the system Core Image framework. |
| Android and instrumentation dependencies | [Gradle verification metadata](../apps/android/gradle/verification-metadata.xml) |
| .NET SDK 10.0.405 and runtime 10.0.16 | [SDK selection](../global.json), [SDK/archive and runtime lock](../scripts/desktop-tools.lock.json), [NuGet sources](../NuGet.Config) and project package locks |
| Gitleaks, Opengrep and pinned security rules | [security tool lock](../scripts/security-tools.lock.json) and [exception policy](../security/exception-policy.json) |
| Real Codex source | Existing audited installation and the selected C# host settings. See the [versioned native protocol audit](reference/codex-protocol-0167-20261106.md) |
| Git and optional GitHub CLI | Existing user installations. Keep GitHub credentials in their existing store |

The Android lock records package URLs and upstream checksums. Managed tools
record integrity/version metadata and preserve unknown installed directories.
The Node manifest version does not determine the APK version. Android version
and versionCode belong to the [app build](../apps/android/app/build.gradle.kts).

Update the relevant lock, bootstrap entry and verification when adding a
required tool. Use `android-lock`, `performance-lock`, `desktop-lock` or
`server-lock` for their intended dependency updates. Review the resulting
coordinate and hash changes. Ordinary builds retain strict verification.
The pinned local OpenSpec entry is
`node node_modules/@fission-ai/openspec/bin/openspec.js`. Use
`validate --all --strict --no-interactive` or inspect its own help for change
commands.

## Development and verification commands

Use the [agent checks](test-validation.md#agent-checks) to narrow an edit.
The wrapper uses the pinned Node installation under `.tools/node` when the
system version differs. TypeScript 7 checks the project and selected scripts
with JSDoc. The separate `typescript-ast` pin provides the compiler API used
to inspect TypeScript source without executing it.

| Need | Command or reference |
| --- | --- |
| Locate the direct checks and consumers for a file | `dev context <module-or-path>` |
| Check a small change during development | `dev check <module-or-path>` |
| Check manifest structure and migration coverage | `dev contracts` |
| Inspect pinned dependencies and available upgrades | `dev deps` locally or `dev deps --online` for registry queries |
| Select checks for the current changes | `validation plan --summary` |
| Preview reuse, rebuilds, rerun reasons and parallel stages without running tests | `validation explain --summary` or [full forecast](test-validation.md#preview-the-next-run) |
| Standard run with one JSON result and local logs | `validation run --summary`, [output and recovery](test-validation.md#compact-agent-output) |
| Check a proposed release before validation | `deliver preflight --targets <artifacts> --tag v<version> [--notes-file <workspace-md>]` |
| Keep verified packages locally for later publication | `deliver retain --targets <artifacts> --tag v<version>` with [package receipts](test-validation.md#retain-a-verified-release) |
| Recover a lost result | `validation status --summary` |
| Independently verify admission | `validation admit` |
| Iterate without security admission | `validation run --functional-only --summary` |
| Local cached checks, with external checks pending | `validation run --offline --summary` |
| Explicit wider scope | `recheck server\|apk\|all\|<feature>` |
| Local APK or JVM/lint diagnostic | `apk` or `android-test` |
| C# compile and tests | `server-build`, `server-test`, `server-preview-check` |
| Isolated C# console host | `server-run` or `bff` |
| macOS installer and portable preview | `server-macos-package --version <version>` uses the pinned `macospkg` in `scripts/macos-installer.lock.json`. Pass the resulting `macos-build.json` to `deliver prepare --macos-build` for the `macos` target. [macOS guide](macos-server.md) |
| Windows Bridge preview | `desktop-build`, `desktop-test`, `desktop-prepare` |
| Preview Bridge status or exact installed settings | `desktop-cli status`, or the installed descriptor's CLI with `--settings`. [Windows Bridge](windows-tray.md) |
| PC state and offline backup | `storage-status`, `bff-readiness`, `server-backup` or `storage-backup`. [Operations](operations.md) |
| Private Push stage diagnostics | `push-status` with `CODEX_MOBILE_STATE` selecting the installed state; read-only loopback administration |
| Run a named native diagnostic | `ui --csharp-server` with its documented scope and isolated C# host |
| Explicit legacy aggregate | `verify --full`, `release-validate --full` and the [four-profile records](feature-regressions.md) |

The frozen TypeScript PC server is reconstructed at the exact
[legacy-reference pin](../contracts/legacy-reference.json) for test tooling only.
`compileTooling()` prepares ignored `dist/legacy` and private source caches.
Source blobs, input coverage and compiled outputs are checked. Do not fetch
or package the oracle as a runtime. [Source retirement](reference/legacy-source-retirement-20261107.md)

Normal impact validation runs native APK and Bridge checks against the current
isolated C# acceptance host. Native stages within an attempt share one C#
publish. The runner checks source, SDK and runtime bytes before reuse and
disposes the package with the attempt lock held. Each stage still owns its
emulator, server state and raw evidence. Explicit full reference checks and
the controlled performance harness retain their documented synthetic reference
fixtures.

The former Node/WinSW service package and install, update or start paths are
retired. The current wrapper retains `service status`, `validate`, `stop`
and `uninstall` for the existing owned installation. `doctor --service`
is a read-only status alias. The old WinSW pin is historical.
[Service record and remaining commands](windows-service.md)

### Local C# test fixtures

The C# compatibility suites use fresh synthetic corpora in
`.local/server-compatibility/<uuid>`. A successful runner removes its own
corpus after its checks finish. Logs, TRX and archived proofs have separate
locations. A failed test keeps its corpus for diagnosis.
SQLite backup fixtures use a short temporary path on Windows. The runner
registers that companion with the corpus that created it and checks the owner,
directory identity and internal links before disposal. A successful run removes
both directories. A failure or pinned corpus retains its companion.

Use `server-fixture-cleanup` to preview the older generated corpora eligible for
cleanup. The report contains exact UUIDs, logical bytes and the plan's
SHA-256. It keeps the last 48 hours of writes, managed failure evidence,
directories marked with `.retain` and unknown layouts. Close any standalone
fixture tests before applying the reviewed digest with
`server-fixture-cleanup --apply <sha256>`. An active validation lock or a changed
selection refuses application. Internal junctions are unlinked without
traversing them. The command scopes itself to the generated fixture directory.

The preview lists interrupted removals as pending. For one pending UUID, run
`server-fixture-cleanup --plan-resume <uuid>` to review the remaining file count
and digest. Apply that exact digest with
`server-fixture-cleanup --resume <uuid> <sha256>`. The journal binds the
originally approved corpus and its recorded filesystem entries. The runner
checks the remaining paths under the same validation lock before resuming.

## Native evidence

Selected impact journeys start an owned emulator and isolated server fixture.
Standalone C# checks publish the test host into an owned scratch directory and
dispose of it after the host exits. Impact attempts share one verified package
across their native profiles.
The matching test APK prepares an upgrade baseline before installing the
candidate. Keep the same package and signing identity and preserve the old test
APK. Never run two Gradle/UI pipelines in parallel. An explicit `ui --serial`
clears this app's preview package on the selected device and is unsuitable for
an installation with private drafts to keep.

Owned UI and reference launches use cold boot and disable file-backed Quick Boot
RAM. A Windows API 35 probe reached Android boot completion in both modes.
The previous flags allocated a 2.5 GiB RAM file and the new flags allocated none.
The runners still use the selected AVD's existing writable guest data partition.

Separate evidence for C# native HTTP/Core, actual Desktop, live FCM and a physical
phone. `ui --csharp-server` exercises the actual C# API with a synthetic source.
`ui --csharp-server --push-live-only` exercises real relay transport with its
own test emulator and rejects an explicit `--serial`. Neither alone proves
physical audio, Doze or live Desktop behavior.
[Native acceptance](reference/csharp-native-acceptance-20261106.md)
· [Push verification](push-service.md)

Use the existing composer, question and queue storage profiles when selected.
Queue storage recovery requires its paired refusal/repair fixture. Native
instrumentation and performance helpers are separate from the shipping APK.

The owned emulator run disposes its synthetic C# state only after the selected
checks pass and the host drains. The runner keeps evidence logs and raw outputs.
Failures report the fixture directory for diagnosis. Explicit devices, live
FCM, pinned state and older unowned directories retain their fixtures.

`node scripts/mobile.mjs ui-baseline <commit>` builds instrumentation from the
exact archived baseline source. It saves the APK and its SHA-256 metadata under
`.local/ui-baselines` and removes its temporary source, key copy and build tree
after verifying the saved bytes. A failed build reports its scratch directory.
An existing baseline with different bytes is preserved and the command fails.

The controlled performance producer and raw records are needed only for
selected performance work or an explicit broad request.
[Performance policy](../contracts/performance-policy.json)

Use `performance --check-reading` for the optimized reading diagnostic or add
`--measure-unoptimized` to run only the same method on the D8 control.
The reports go to `artifacts/performance-reading` and
`artifacts/performance-reading-before`, respectively. Both are incomplete
diagnostics for the owned emulator.

Within each producer evidence directory, inspections with the same R8 mapping
digest share one verified mapping snapshot. Each inspection keeps its own APK,
configuration and diagnostics. Delivery reads the mapping from the recorded
`savedMapping` path and checks its digest with the rest of the evidence.

Delivery reinspection rereads the original APKs, mappings and traces. The
additional copies and Java diagnostics live in an owned
`.local/performance-reinspection/attempt-*` directory. A successful comparison
disposes that directory. A failure leaves it available for diagnosis. Keep the
producer evidence in `artifacts/performance-*/artifact-inspection` and its raw
captures with the matching results.

## Security delivery

Use the final `validation run --summary` for source-bound current security evidence.
Use `security` for a separate fresh diagnostic. Bootstrap and doctor manage the
pinned scanners. A stale report can require a new security stage while unchanged
functional executions retain their original evidence. The isolated `apk`
command binds a standalone scan to its inspected APK. Delivery admission and
publication use the release workflow rather than that standalone receipt.
[Admission and reuse](test-validation.md)

Security scans Git-visible current sources and reachable history, checks
TypeScript and bounded SAST coverage, and audits public npm, Android and NuGet
coordinates and pinned .NET servicing. A missing provider, incomplete
inventory or invalid parser result fails closed. Review exceptions in the policy
by exact scope, reason and expiry. Preserve native scanner controls and bounded
sanitized evidence. Keep raw findings, extracted source and downloaded
internal-use rules out of Git and hosted artifacts.
OpenGrep receives the explicit file inventory in batches bounded by a
conservative Windows command-line budget. The gate still checks that every
expected file appears in the scanner's reported coverage.

## Optional shared app-server transport candidate

The shared-transport launcher for Codex 0.165/0.166 has been retired. The current
PC runtime follows the ordinary Desktop owner. The
[historical transport description](tooling-history-20261109.md#optional-shared-app-server-transport-candidate)
records the earlier experiment.

## Real diagnostic chat lifecycle

Use [diagnostic-chats.mjs](../scripts/diagnostic-chats.mjs) for real Desktop/native
checks. `withDiagnosticChat` creates one idle, empty chat, records its exact ID,
registers production Push suppression and verifies an explicit
`TEST YYYY-MM-DD — purpose — shortRunId` name before exposing any start action.
The UUID run ID and date are fixed for the run. Name matching never establishes
ownership or authorizes cleanup. Credentials stay in adapter closures.

Create the journal in an existing private run directory, and provide audited
adapters for the currently installed server/Desktop contract:

```javascript
const journal = await createDiagnosticChatJournal(path.resolve(runDirectory, 'chat.jsonl'));
await withDiagnosticChat({ runId, ownerThreadId, purpose: 'queue', journal, adapters }, async chat => {
  await chat.startDesktop({ prompt: boundedHarmlessPrompt });
  await verifyActualQueueConsumption(chat.threadId);
});
```

The adapters create an idle chat via the existing authenticated create endpoint,
register `{threadId, runId, title}` through the production loopback-only
`POST /internal/diagnostic-chats` control, rename and read back its exact title,
then use the supported Desktop existing-thread send operation after idle handoff.
The creation adapter must confirm the supplied operation ID and a new, empty,
idle chat. The registration adapter must return matching thread/run identities
and `registered: true`; merely setting a title or using an isolated preview is
insufficient. No initial prompt may accompany creation.

An explicitly Bridge-owned native check can use `chat.startTurn` with the audited
`startTurn` adapter instead. Each attempt records its actual native or Desktop
executor and uses the same unknown-delivery fence; it never falls back to another
executor after an uncertain acknowledgement.

Cleanup runs on success and failure. It archives only the exact confirmed
creation after a fresh idle observation and a complete empty queue, then verifies
the archived state. Unknown creation/start outcomes and active/incomplete state
remain explicitly deferred. A lost archive acknowledgement is read back rather
than replayed. The exclusive append-only journal preserves metadata without
prompts, credentials or server response text; existing journal files cannot be
silently reused to recreate a chat. Reconcile deferred work from its exact IDs.

An intentional Push test must additionally use `mode: 'isolated-push'` and an
audited `admitIsolatedPush` adapter proving its exact synthetic device and isolated
server, its exact registered thread and its single paired recipient. This mode
still registers production silence before any turn and never
admits the owner's permanent pairing as the test recipient. Existing synthetic
instrumentation/FCM profiles keep their isolated device contract.

The [historical registry](tooling-history-20261109.md) retains detailed earlier
runner, diagnostics, package and performance records. Recheck current code and
scope before running a dated procedure.
