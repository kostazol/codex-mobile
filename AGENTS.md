# Codex Mobile agent instructions

## Start here

Start new chats in the primary working directory of this repository. Read the
affected OpenSpec capability, API contract, code and tests before changing
behavior. Write repository prose in English. Keep detailed topic rules in
[domain workflows](docs/agent-workflows.md).

## Checkout and branch ownership

- At the start of a task, check the working directory, branch, Git status and
  upstream repository. Confirm the source commit against the target branch or
  release when the task depends on one. A branch name such as `main` is local
  to its repository and does not identify a published release.
- Use a task branch in the primary working directory for code changes. Switch
  only when the checkout is available and the switch preserves existing work.
  Coordinate with the owner of any active task or unrelated edits before
  switching or editing overlapping files. Stage only changes owned by the task.
- Keep one regular development checkout. Get the owner's approval before
  creating another clone or Git worktree. A dirty checkout calls for ownership
  and scope checks in the primary directory.
- Use maintained runners for temporary build and validation snapshots. At
  closeout, retain required evidence and unpublished commits and remove
  finished task copies under the workspace cleanup rules.

| Task | Start with |
| --- | --- |
| Install an existing release or owner-provided preview | [Agent installation guide](docs/install-with-agent.md) |
| Build, verify or release | [Validation and delivery](docs/test-validation.md), [tool registry](docs/tooling.md) |
| Scratch space, generated artifacts and finished worktrees | [Workspace cleanup](docs/tooling.md#workspace-cleanup) |
| Runtime status, activation, recovery | [Restart/update algorithm](docs/pc-server-lifecycle.md), [current handoff](docs/handoff.md), [hosting inventory](docs/hosting-inventory.md) |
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
- The owner grants standing authorization to update the existing PC server
  automatically after completed, validated server changes when compatibility
  and a state-preserving activation/rollback plan are verified. Do not ask again
  for a routine compatible update or recovery restart of the installed package.
  Independent Desktop/native activity alone does not block a Bridge restart.
  Drain Bridge-owned mutations; wait only for affected work whose continuity
  cannot be established. Never interrupt a live turn to finish an update.
  Report a concrete blocker if safe activation cannot be established.
  Preserve production state, permanent
  pairing, the active Desktop, existing startup, network configuration and
  rollback packages.
- This standing authorization does not cover APK/source publication, cloud or
  network changes, startup-policy changes or destructive/incompatible migrations.
  Publication authorization applies to the requested release. Earlier dated
  approvals retain their recorded scope.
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

- Delegate independent investigations and edits with explicit file ownership.
  Share known assumptions, touched paths and evidence with the coordinating
  agent. Coordinate any overlap before editing. Use one Gradle/UI or shared
  validation pipeline at a time.
- Run `node scripts/mobile.mjs validation plan` and inspect the changed paths,
  selected checks and reasons. Reproduce regressions before fixing them. Update
  the implementation, affected contracts, evidence and documentation together.
  Keep accepted test assertions and stable names. Record the reason for an
  intentional behavior change against the previous baseline.
- For Windows Setup changes, exercise the affected entry point through its
  normal command-line dispatch in an isolated profile. Retain the real first
  consumer of any changed setup inputs in that test. Use the
  [Setup validation boundaries](docs/test-validation.md#windows-setup-validation)
  when selecting evidence for packaging and activation.
- Iterate with focused checks or `validation run --functional-only`. Freeze
  source, docs and the source commit before the final normal validation run.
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
- Explicitly select GPT-6 Luna (`gpt-6-luna`) with `low` effort for routine
  live diagnostic turns, including queue and Desktop entry points. If that
  selection is unavailable, the owner also allows GPT-6.1 Terra (`gpt-6.1-terra`) with `low` effort. Confirm the exact model and effort before
  dispatch. If the entry point cannot guarantee them, skip that live turn
  and continue independent checks. Use short prompts and bounded outputs.
  See [diagnostic model selection](docs/diagnostic-chats.md#model-selection).
- Archive through the [server-native API](docs/chat-archive.md), with native
  state confirmation and operation receipts. A verified idle Desktop owner uses
  the documented `set_thread_archived` app-tools operation. Preserve active work
  and report concrete missing support or unknown authority. Discover current
  documented operations before ruling out an owner-side command.
- Use `scripts/mobile.ps1` or `scripts/mobile.sh` for setup and operations.
  Use the pinned local OpenSpec CLI. Update bootstrap, the lock and the tool
  registry when a new dependency is required. Keep drivers, virtualization,
  global configuration and other services untouched. Keep PATH edits scoped
  to the process or invoke tools by absolute path. Persistent User or Machine
  PATH maintenance requires a specific owner request. Use `dotnetEnvironment`
  for .NET launches. Every manual probe, first-use command and helper with a
  custom `DOTNET_CLI_HOME` must pass `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0` to
  the child, including helpers that filter or replace the environment.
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
- Leave a short current handoff with results, known limits and the next concrete
  command. Keep dated records separate and link them where useful.

## Deliver

For Android changes that affect the installed app, build and verify a signed,
installable APK before closing the task. Give the owner a direct download link
to the verified APK in the final response, with its version and validation
status. Keep a versioned copy under `artifacts/` so rebuilding the project
leaves the delivered bytes available. Use a workspace download link when
delivering in Codex Mobile. Publish through the established release channel when
the owner requests publication.

At an owner publication request, immediately run
`node scripts/mobile.mjs deliver begin --targets apk` or the requested
`apk,server` targets. Use `--requested-at` with the owner message timestamp when
available. Preserve the request through retries. Record request-to-ready time
separately from the publish command duration. A prepare fallback has an unknown
owner-request start.

After current validation, run `deliver prepare` locally and
`deliver publish --confirm-owner-publication` with applicable approval. Delivery
uses the frozen signed APK and checksum, with remote byte verification.
Builds and functional tests belong to validation. Increment versionCode for new
APK bytes. Source-only changes do not create an APK release. Server readiness
requires authorized activation and endpoint readback.

For completed compatible PC server changes, apply the admitted update under the
standing authorization above and verify the installed endpoints and preserved
pairing before reporting completion. Packaging alone does not complete the task.

Use the [historical instruction record](docs/agent-instructions-history-20261109.md)
for prior task decisions and context.
