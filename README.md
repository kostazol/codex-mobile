# Codex Mobile

Codex Mobile is a native Android companion for existing Codex Desktop sessions.
The APK uses Kotlin/Compose. A private C#/.NET server on the PC connects to
the ordinary Desktop session owner through an audited local peer. The thin
Windows Bridge manages the server. The external push service uses the existing
Cloudflare TypeScript Worker, D1 and Firebase deployment.

The app shows recent chats, projects, ordered history, lazy work groups, tool
details and subagent histories. The composer supports the owner's models,
plugins, shared queue and recorded dictation. Encrypted local state preserves
drafts and the permanent device pairing. See the
[capabilities](openspec/specs/) and [API contract](contracts/README.md).

## Use the current versions

Download the signed Android APK from [GitHub Releases](https://github.com/kostazol/codex-mobile/releases).
Use [Windows setup](docs/windows-installer.md) to install the Bridge on your PC.

- Open **Settings → App updates** for the GitHub APK channel. Automatic
  checks and background downloads start enabled. Turning off background
  downloads keeps automatic discovery and the manual download button.
  Downloads may use mobile data. An in-app notice offers **Install** once
  the APK is verified. Close it to defer until the next visit. Android asks
  for confirmation and may require permission to install from this source.

- This repository contains the Android and Windows source. Build a preview
  locally or use an APK and Windows package from your deployment's release
  channel. See [local operation](docs/handoff.md) for configuration.
- Packaged builds check the configured GitHub release channel. The public
  default is `kostazol/codex-mobile`. Private deployments can select
  their own repository with `CODEX_MOBILE_DELIVERY_CONFIG` at build time.
- Pair through the current PC server with a one-use enrollment secret. Use the
  configured HTTPS origin in the app. Normal upgrades preserve the existing
  device key, drafts and saved reading window.
- Choose **Save to phone** on an available file, confirm its exact size and
  select a destination in Android's document picker. Download streams through
  the current PC API. The separate preview budget is 8 MiB.
- The conversation menu copies the session ID, Desktop deep link and available
  working directory. Open a linked subagent for read-only child history.

Use [operations](docs/operations.md) for pairing, networking, updates and
recovery. Start any hosting investigation with the
[hosting inventory](docs/hosting-inventory.md).
For optional notifications, [ask an agent to set up Push](docs/push-service.md#ask-an-agent-to-set-up-push).

## Develop locally

Test tooling uses the exact Git revision in `contracts/legacy-reference.json`
when that revision is available locally. This repository includes a verified
snapshot of its allowlisted test files for clean clones. The frozen TypeScript
server is a test oracle. Production uses C#.
[Source retirement and integrity](docs/reference/legacy-source-retirement-20261107.md)

Run these commands from the repository root on Windows.

```powershell
.\scripts\mobile.ps1 bootstrap
.\scripts\mobile.ps1 doctor
.\scripts\mobile.ps1 validation plan
.\scripts\mobile.ps1 validation run --functional-only
```

On Linux, use `bash scripts/mobile.sh <command>`. Bootstrap reuses compatible
installed tools or installs pinned tools under `.tools/`. It uses the locked
npm dependency graph and keeps global configuration unchanged. Use `bootstrap --ui`
instead of the base command when an emulator journey is selected. Provision the
pinned .NET SDK with `bootstrap --desktop` for C# work and final security checks.
[Tool registry](docs/tooling.md)

The development server command `server-run` uses isolated state on port 8790.
The `bff` command is its alias. `desktop-prepare` builds an isolated Windows
Bridge preview. Neither command selects the installed production instance.

## Validate and deliver

Use the [impact workflow](docs/test-validation.md). Review the selected
checks, run focused checks while editing and commit the frozen candidate
before the final normal `validation run`. The planner selects accepted
regressions, native journeys and required security evidence from the diff.
Hosted CI runs selected automated checks against owned synthetic fixtures.
Live FCM and controlled performance remain local requirements when selected.

The signed non-debuggable preview APK is written to
`apps/android/app/build/outputs/apk/preview/app-preview.apk`. Keep
`.local/signing/debug.keystore` to update the existing preview installation.
Use a matching signed previous APK and instrumentation APK to check
installation over existing data.

With owner authorization, record `deliver begin` at the request. After
admission, `deliver prepare` freezes the locally verified candidate and
`deliver publish --confirm-owner-publication` publishes and checks the exact
remote bytes. These commands reuse the admitted build and test receipts.

## Inspect the installed Windows server

The installed Bridge uses the exact configuration in its local descriptor.
Check status through its CLI.

```powershell
$bridge = Get-Content .local/csharp-production-launch.json -Raw | ConvertFrom-Json
& $bridge.cli --settings $bridge.settings status
```

The deployed network uses the router's HTTPS edge and the fenced LAN listener
on port 8787. PC controls use loopback. Protect `.local/bff`, pairing keys and
retained rollback packages. Keep Codex IPC, PC administration and credentials
off the phone-facing network. An authorized PC replacement requires its own
state-preserving activation and readback. [Installed host and ingress](docs/operations.md)

## Work in this repository

Read [AGENTS.md](AGENTS.md) for the short working agreement and
[domain workflows](docs/agent-workflows.md) for the area being changed.
Use [decisions](docs/decisions.md) for product and architecture choices and
[the current handoff](docs/handoff.md) for verification and next steps.
The versioned source traces in [history maintenance](docs/original-history-maintenance.md)
and [composer maintenance](docs/original-composer-maintenance.md) guide
changes to those surfaces.
