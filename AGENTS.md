---
description: "Read this file before work on Codex Mobile. It covers checkout ownership, validation, Bridge updates and publication limits."
---
# Codex Mobile agent instructions

## Start here

Codex and Antigravity share this root file. Apply it on every task without
waiting for a reminder. Start in the primary checkout. Answer in the user's
language and write repository prose in English. Keep shared rules here and
topic details in [domain workflows](docs/agent-workflows.md).

## Find the change and check it locally

- Use `node scripts/mobile.mjs dev context <module-or-path>` to find owned
  files, relevant specs, direct tests and downstream consumers. Start with
  a narrow module such as `history`, `composer` or `queue`.
- During edits use `node scripts/mobile.mjs dev check <module-or-path>`
  for short feedback. Read the indicated local log only on failure. This
  command never produces release evidence. Keep the final run below.
- Preview new Android test registrations with `dev register <feature> --suite Class`
  before using `--write`. See [agent checks](docs/test-validation.md#agent-checks)
  for contract synchronization, dependency review and selection limits.

## Test runs in every session

These defaults apply to Codex, Antigravity and delegated agents, including
after a restart. Pass this section to any worker that cannot read the root
instructions. One agent owns the run. The project runner handles the tests
without a model, even when the main session uses Astra.

- Use `node scripts/mobile.mjs validation plan --summary` before and after
  changes. Compare the selected checks, changed paths and reasons with the
  task diff. Extract only the needed fields from the plan's `details` file.
- For changes, run `node scripts/mobile.mjs validation run --summary` once.
  For a later publication of already validated work, start with the
  [retained delivery](#deliver). Do not start another validation run when
  preparation confirms the current admission. Wait for validation to exit
  in the same tool call or use long waits on the same session handle. Keep
  progress, stdout and stderr on disk. Never delegate waiting or poll stages.
  Skip any extra status request after a conclusive result.
- After losing the session, use `node scripts/mobile.mjs validation status --summary`
  and reconcile the attempt and source before retrying. Only `passed` confirms
  final validation. Preserve pending checks and the evidence requirements below.
- On failure, inspect a short, redacted excerpt from the reported failing
  stage or setup log. For a separate agent needed to write or diagnose tests,
  select GPT-6.2 Sol (`gpt-6.2-sol`) with Extra High (`xhigh`) when available.
  Follow [test delegation](docs/agent-workflows.md#test-delegation) and
  [output and recovery](docs/test-validation.md#compact-agent-output).
  Keep the main session model and live diagnostic turn policy unchanged.

## Task scope

| User request | Default action |
| --- | --- |
| Explain, investigate, review or plan | Inspect the relevant evidence and report findings. Keep files and running services unchanged unless the user also requests a change. |
| Fix or implement | Reproduce the problem or establish expected behavior, make the scoped change, run the selected checks and complete the applicable delivery steps below. |
| Update instructions or docs | Check the changed guidance, links and validation plan. Leave the installed app and server alone. |
| Continue work started in another session | Check the diff and relevant [handoff](docs/handoff.md). Verify what actually ran and resume from the first unfinished step. |
| Publish a release | Start [delivery](#deliver) immediately for the requested targets. A build or local install request alone gives no publication approval. |

Use the current request, repository and observed state to resolve routine
choices. Proceed with authorized local setup, edits and checks without asking
the user to pick tools, repeat instructions or approve each step. Prefer
repository commands that work in either client. Respect tool permission
checks and explicit limits such as read-only scope.

Ask only when missing access, authority or a decision that affects the result
blocks progress. Explain the consequence, group related questions and keep
working on independent steps. Leave unrequested actions out of scope.

## Checkout and branch ownership

- At the start of a task and after a handoff, check `git rev-parse --show-toplevel`,
  `git status --short --branch`, `git rev-parse HEAD` and `git remote -v`.
  After a branch switch, reread this file from the new revision. Confirm
  the source commit against the target branch or release when the task
  depends on one. A branch name such as `main` is local
  to its repository and does not identify a published release.
- Use a task branch in the primary working directory for code changes. Switch
  only when the checkout is available and the switch preserves existing work.
  Coordinate with the owner of any active task or unrelated edits before
  switching or editing overlapping files. Preserve other work, including
  untracked files. Stage only changes owned by the task.
- Keep one regular development checkout. Get the owner's approval before
  creating another clone or Git worktree. A dirty checkout calls for ownership
  and scope checks in the primary directory.
- Use maintained runners for temporary build and validation snapshots. At
  closeout, retain required evidence and unpublished commits and remove
  finished task copies under the workspace cleanup rules.

## Choose the relevant guide

Open the applicable guides yourself. Before changing behavior, read the
affected OpenSpec capability, API contract, code and tests. Check current
requirements against live evidence before relying on dated notes.

| Task | Start with |
| --- | --- |
| Install an existing release or owner-provided preview | [Agent installation guide](docs/install-with-agent.md) |
| Build, verify or release | [Validation and delivery](docs/test-validation.md), [tool registry](docs/tooling.md) |
| Scratch space, generated artifacts and finished worktrees | [Workspace cleanup](docs/tooling.md#workspace-cleanup) |
| Runtime status, activation, recovery | [Restart/update algorithm](docs/pc-server-lifecycle.md), [current handoff](docs/handoff.md), [hosting inventory](docs/hosting-inventory.md) |
| Desktop integration and real test chats | [Compatibility](docs/desktop-compatibility.md), [diagnostic chats](docs/diagnostic-chats.md) |
| macOS server preview | [Operator guide](docs/macos-server.md), [macOS capability](openspec/specs/macos-server/spec.md) |
| Feature behavior or API | [OpenSpec capabilities](openspec/specs/), [API contracts](contracts/README.md), [decisions](docs/decisions.md) |
| Existing regression coverage | [Feature baseline](contracts/feature-baseline.json), [test impact matrix](contracts/test-impact.json) |
| Android Settings structure, new controls or notifications UI | [Android Settings design](docs/agent-workflows.md#android-settings-design) |
| History, composer, queue, dictation, pairing or native transport | [Domain workflows](docs/agent-workflows.md) |

## Scope and authority

- Android ships Kotlin/Compose. The PC server ships C#/.NET through the thin
  Windows Bridge. Node remains development tooling and the frozen test oracle.
  Keep the exact pin in `contracts/legacy-reference.json` and its integrity
  checks. Never restore a maintained second PC server or ship AcceptanceHost.
- Work on the current APK and server contract. The owner retired older
  client/server transport workarounds. Preserve compatible stored credentials,
  drafts, journals and uploaded files across upgrades.
- Production uses port 8787 and `.local/bff`. The installed
  `.local/csharp-production-launch.json` descriptor identifies the current
  executable and settings. Use isolated previews for development. Observe the
  actual owner before any production action.
- Standing authorization is specific to the project owner's installation.
  After completing and validating server changes, update that PC server
  automatically once you verify compatibility and a state-preserving
  activation and rollback plan. Do not ask again
  for a routine compatible update or recovery restart of the installed package.
  Independent Desktop/native activity alone does not block a Bridge restart.
  Drain Bridge-owned mutations; wait only for affected work whose continuity
  cannot be established. Never interrupt a live turn to finish an update.
  Report a concrete blocker if safe activation cannot be established.
  Preserve production state, permanent pairing, the active Desktop, existing
  startup, network configuration and rollback packages.
- Require owner authorization for publication, cloud resources, network or
  startup-policy changes, and destructive or incompatible migrations.
  An explicit request to publish the current fix or release authorizes its
  complete standard delivery to the existing configured GitHub repository,
  including the admitted source commit, release tag and requested assets.
  Use this single authorization for the source push and release. Publication
  authority applies to the requested task; earlier dated approvals retain
  their recorded scope. Local installation authority remains independent.
- Keep the existing Cloudflare TypeScript Worker, D1, Firebase, origin and
  hosting plan. The Google VM, C# relay and former service are historical or
  isolated experiments. Re-observe actual resources before authorized hosting
  work. Do not inspect, distribute or patch Desktop frontend bundles.

## PC server restart and update

Follow the [ordered algorithm](docs/pc-server-lifecycle.md). A completed compatible
server correction includes automatic installation and readback; do not stop at
packaging or ask whether to install. For recovery of an already correct package,
use its installed CLI/settings to restart without rebuilding or reinstalling.
Documentation-only changes require no runtime action. For an installed Windows
Setup update, identify early whether Setup can retain the launcher and the
running App Server. Use the matching check from the
[Setup update procedure](docs/pc-server-lifecycle.md#windows-setup-update)
and establish the ownership of any active work that could be affected.

Follow [Desktop compatibility checks](docs/desktop-compatibility.md) after relevant
Desktop/native or adapter changes. Health/GET success does not prove sends or
queue consumption. Report an explicit compatible, needs-PC-server-changes or
unverified verdict. Confirmed incompatibility must be visible in the mobile UI
and the agent's report; never hide it behind generic retry guidance or a healthy
rollback. Preserve unknown-delivery fences and never probe by replaying writes.

Reuse matching recorded shutdown/native-lifecycle evidence with fresh owner,
version and execution-state checks. Reinvestigate only changed or missing inputs.
Protect Desktop and independent executors by exact identity and ownership;
Bridge-owned account readers/proxies may restart. Check this classification before
switching so expected helper replacement cannot cause another false rollback.
After a timeout or failed attempt, reconcile actual state and receipts before
another mutation. Never replay a consumed activation plan or delete its lock.

## Work and verify

- Delegate independent investigations and edits with explicit file ownership
  when supported. Otherwise do the same work sequentially. Share assumptions,
  touched paths and evidence with the coordinating agent. Coordinate overlap
  before editing. Run only one Gradle/UI or shared validation pipeline at a time.
- Follow [the test run defaults](#test-runs-in-every-session) for all checks.
  The default baseline can include earlier work. Reproduce regressions before
  fixing them. Update the implementation, affected contracts, evidence and
  documentation together.
  Keep accepted test assertions and stable names. Record the reason for an
  intentional behavior change against the previous baseline.
- For Windows Setup changes, exercise the affected entry point through its
  normal command-line dispatch in an isolated profile. Retain the real first
  consumer of any changed setup inputs in that test. Use the
  [Setup validation boundaries](docs/test-validation.md#windows-setup-validation)
  when selecting evidence for packaging and activation.
- Iterate with focused checks or `validation run --functional-only --summary`. Freeze
  source, docs and the source commit before the final normal validation run.
  For product fixes, select the intended version and run the local release
  preflight below before this final run. Keep version bumps, known links and
  the initial handoff in that commit.
  The impact plan is the default release gate. Broad `recheck` and legacy
  `release-validate --full` are explicit scopes. Request controlled performance
  diagnostics explicitly with `recheck performance` or `recheck all`.
- Reuse only matching immutable raw execution evidence. Check exact APK and
  instrumentation hashes for native evidence, and C# inputs for C# native/live
  evidence. Collector repairs can reuse original raw output. Security expiry
  requires a fresh security stage. Never relabel evidence or treat missing,
  skipped, stale or failed results as a pass.
- Verify actual effect and boundary. Distinguish unit/mock, real server HTTP,
  synthetic emulator, live Codex/FCM and physical-device evidence. Wait for an
  enabled native control before tapping and verify the external outcome.
  Capture bounded private-data-free failure diagnostics before teardown.
- Use the [diagnostic chat lifecycle](docs/diagnostic-chats.md) for real test
  chats: dated TEST names, exact-ID quiet registration before the first turn,
  and verified archive in `finally`. Push tests target only an isolated test
  client/emulator; never the owner's phone incidentally. Report deferred cleanup.
- These model choices apply only to live Codex Mobile test turns. Keep the
  development agent's own model unchanged. For routine diagnostic turns,
  including queue and Desktop entry points, explicitly select GPT-6 Luna
  (`gpt-6-luna`) with `low` effort. If unavailable, the owner allows GPT-6.1
  Terra (`gpt-6.1-terra`) with `low` effort. Confirm the exact model and effort
  before dispatch. If the entry point cannot guarantee them, skip that turn
  and continue independent checks. Use short prompts and bounded outputs.
  See [diagnostic model selection](docs/diagnostic-chats.md#model-selection).
- Archive through the [server-native API](docs/chat-archive.md), with native
  state confirmation and operation receipts. A verified idle Desktop owner uses
  the documented `set_thread_archived` app-tools operation. Preserve active work
  and report concrete missing support or unknown authority. Discover current
  documented operations before ruling out an owner-side command.
- Use `scripts/mobile.ps1` on Windows or `bash scripts/mobile.sh` on Linux for
  setup and operations. Use [the tool registry](docs/tooling.md#set-up-the-selected-work)
  to choose matching `doctor` and `bootstrap` flags for missing prerequisites.
  Use the pinned local OpenSpec CLI. Update bootstrap, the lock and the tool
  registry when a new dependency is required. Keep drivers, virtualization,
  global configuration and other services untouched. Keep PATH edits scoped
  to the process or invoke tools by absolute path. Persistent User or Machine
  PATH maintenance requires a specific owner request. Snapshot the raw value
  and type first, preserve scope and entry order, verify the minimal edit and
  never use `setx PATH` or persist an inherited process PATH.
- Use `dotnetEnvironment` for .NET launches. Pass
  `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0` to every SDK child, including probes
  and first use with a fresh `DOTNET_CLI_HOME`. Set it after any environment
  filtering or replacement.
  Keep SDK homes, tools and caches project-local. Verify a new automation's
  first SDK run preserves the raw Windows User PATH.
- Use one managed Android 35 Google Play AVD, `codex-play-api35`, for routine
  UI, upgrade, performance and live FCM checks. On a new machine use
  `bootstrap --ui` with the project's wrapper. The first UI run creates the
  profile. Use separate reference profiles only for explicit original-app
  research and apply the workspace cleanup rules to temporary profiles.
- Before committing, check the repository's Git author/committer identity. Use a
  neutral project identity or an explicitly approved noreply address. Keep
  credentials, keys, private state, transcripts and extracted reference packages
  outside Git, fixtures and hosted artifacts.
- At task closeout, including failed or cancelled runs, apply the
  [workspace cleanup rules](docs/tooling.md#workspace-cleanup) to the resources
  the task created, including temporary Android device profiles. Verify removal
  and record each deferred item with its path, reason and condition for removal.
- For changes, leave a short [handoff](docs/handoff.md) with scope, results,
  known limits and the next concrete command. Keep dated records separate.
  Report what changed, what passed, what remains unverified and any actual
  installation or publication. Keep private details out of the report.

## Deliver

For an Android, Bridge or macOS fix, prepare for a later publication as part
of local delivery. Check existing versions, tags and download links. Run
`node scripts/mobile.mjs deliver preflight --targets <artifacts> --tag v<version>`
for a **new** build before final validation. Add `--notes-file` if written.
Use only the affected artifact targets. After validation, build the needed
packages once from the clean admitted commit. Preserve the exact Setup used
for local installation, including its qualification receipts when required.
Run `node scripts/mobile.mjs deliver retain --targets <artifacts> --tag v<version>`
with the matching package and qualification arguments described in
[retaining a release](docs/test-validation.md#retain-a-verified-release).
These local steps do not start a publication request or authorize a push.

For Android changes that affect the installed app, build and verify a signed,
installable APK before closing the task. Give the owner a direct download link
to the verified APK in the final response, with its version and validation
status. Keep a versioned copy under `artifacts/` so rebuilding the project
leaves the delivered bytes available. Use a workspace download link when
delivering in Codex Mobile. Publish through the established release channel when
the owner requests publication.

On an owner publication request, immediately run
`node scripts/mobile.mjs deliver begin --targets apk` for an APK. Use exactly
the requested targets, e.g. `apk,server` for APK and server activation or
`bridge` for the Windows installer. Use `--requested-at` with the owner message
timestamp when available. Preserve the request through retries. Record request-to-ready time
separately from the publish command duration. A prepare fallback has an unknown
owner-request start.

For a general request to publish the current fix, choose `source` for
source-only changes, `apk` for Android, `bridge` for Windows only and `macos`
for Apple silicon only. Shared server changes ship as `bridge,macos`. For
Android and the shared server, start with
`node scripts/mobile.mjs deliver begin --targets apk,bridge,macos`.
Respect explicit platform limits. The separate `server` target tracks
installed activation. Each artifact release includes publishing the matching
admitted source to `main` and its release tag under the same authorization.

After `deliver begin`, use the matching retained tag from its output. Check
the release description, then run `node scripts/mobile.mjs deliver prepare
--tag v<version> --notes-file <workspace-md>` directly. For source only use
`deliver prepare`. Reuse the admitted builds, tests and installation receipts.
Do not bump versions, rebuild, reinstall or repeat live tests solely to publish.
If the admission is stale, inspect the impact plan and refresh only the
invalidated checks through the normal runner. For admitted release links or
handoff changes, keep the tag on the original producer and include the
documentation in `main`. Resolve changed product inputs as a new candidate.

Ordinary Android and Windows Bridge releases are stable from `v0.11.122`.
Use the plain `v<version>` tag, publish the GitHub release as a full release
and mark it as latest. Windows Setup embeds the matching plain version. Use
an explicitly requested `-preview.N` tag only for an experimental artifact or
an authorized preview. The distribution APK's internal Gradle build type and
established signing identity continue to support the existing tests and upgrades.
When promoting a tested preview, identical Android APK bytes may retain their
published versionCode. Any changed APK bytes require a new versionCode.
Choose an unused stable version for a standalone artifact release, or deliver
the requested artifacts together under one matching version. Preserve published tags.
Review current public download links for the artifacts being released and
refresh the shared installation guide with the matching release and checksum.
When a download link in `docs/wiki/` changes, reconcile the matching public
GitHub Wiki page after artifact publication and verify that it links to the
correct asset. Preserve unrelated Wiki edits and release histories.

Every Windows Bridge release with shared-mode support includes qualification
of the new Bridge version against the owner's current shared Desktop and
managed App Server. Reserve this work when choosing the release version.
Follow the [Windows catalog release procedure](docs/desktop-compatibility.md#qualify-the-new-bridge-before-release).
Use automatic catalog preparation in `deliver prepare` and publication in
`deliver publish`. Reuse qualification only when the compatibility inputs
match the previous verified release. If they changed, provide the existing
installed activation and live acceptance receipts through `--bridge-activation`
and `--bridge-acceptance`. The tool generates the evidence and exact catalog
entry and verifies it before the release leaves draft. Do not start a
separate catalog validation or publication request. The final package and
public catalog must both be ready before announcing the update. For an
authorized installation, confirm the verified status in Updates, including
Check now when affected.

The established open-source repository is `kostazol/codex-mobile`, configured
in `config/delivery.json`. Before publication, verify the live repository
identity, visibility, remote `main`, exact unpublished committed diff and
current security admission. In the publication tool approval request, identify
the owner's instruction, repository visibility, exact source and release
assets, and explain that the source push is part of the requested delivery.
If the destination, authorization or unpublished content changes beyond the
approved scope, resolve that specific gap before publishing. Respect any tool
approval decision and its stated boundary.

Write the release description before preparing any artifact release. Use
Russian and English with the same substantive information in both languages.
Check the source diff and last published release for each artifact being
updated, including changes between intermediate releases. Explain the actual
user-facing changes, fixes, installation or compatibility implications, and
known product limitations. Include the versions and platforms of the assets in
this release. Keep release descriptions focused on what users receive and how
to use it. Omit test counts, validation reports and statements about completed
or pending checks. Keep validation evidence in the existing admission and
handoff records. Generic preview messages, autogenerated commit titles and
placeholders are insufficient. Follow the [release notes procedure](docs/test-validation.md#release-notes).

For a new `macos` build, use the clean admitted commit with
`node scripts/mobile.mjs server-macos-package --version <version>`.
Use the same numeric version as the stable tag. Describe the unsigned
Apple silicon app preview and its runtime requirements in both languages.
For artifact releases run `deliver prepare --notes-file <workspace-md>`
with the matching tag. Supply the Windows Setup receipt and
`--macos-build artifacts/codex-mobile-server-<version>-macos-arm64/macos-build.json`
at retention or during preparation if no retained set exists. Then run
`deliver publish --confirm-owner-publication` under the owner's authorization.
The notes and requested assets are frozen together and their remote readback
must match before delivery completes. Verify the published description as well
as the assets. The same content requirement applies to separately packaged
platform releases, including macOS. For source-only delivery use `deliver prepare`.
Builds and functional tests belong to validation. Increment versionCode for new
APK bytes. Source-only changes do not create an APK release. Server readiness
requires authorized activation and endpoint readback.

For completed compatible PC server changes, apply the admitted update under the
standing authorization above and verify the installed endpoints and preserved
pairing before reporting completion. Packaging alone does not complete the task.

Use the [historical instruction record](docs/agent-instructions-history-20261109.md)
for prior task decisions and context.
