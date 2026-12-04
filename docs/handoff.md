# Local operation

This tree defaults to the public GitHub release channel and neutral Push
configuration. It includes a verified snapshot of the pinned compatibility test
source for clean clones. Configure private deployments in the local operator
workspace and bind build artifacts to that configuration. See the
[tool registry](tooling.md) and [validation](test-validation.md).

The Bridge window and tray menu in a shared Windows Setup profile open Desktop
through the installed shared launcher. See the [Bridge window guide](windows-tray.md).

## Release transition

The Windows installer qualifies Desktop `26.1123.13983.0` for shared chat
operations with managed App Server `0.174.0`. A Bridge update can adopt the
exact newer managed App Server that is already selected and running. Setup
advances the staged launcher qualification and keeps the previous qualification
in the rollback package. See the [live verification record](desktop-compatibility.md#current-verification-record)
and the [shared browser result](desktop-compatibility.md#built-in-browser-with-shared-desktop).

Computer Use confirmations with a described application and an omitted tool
name have one-time Allow and Decline choices on the existing Android client
after Bridge is updated.

The shared launcher starts the registered Desktop and posts a short Windows
notification when its version differs from the tested baseline. The launcher
records the warning in its status and opening Desktop needs no acknowledgment.
The Bridge update includes the shared launcher, preserves its configured App
Server and keeps the previous launcher with the rollback package. Full
shared-Desktop send and queue readback belongs to a verified shared launch.

Windows Setup 0.11.91-preview.2 supports an existing self-contained Bridge
server by checking its bundled x64 runtime before the update. The new package
still checks its shared runtime dependencies. The Android package remains
available in the 0.11.91-preview.1 release.

Use `node scripts/mobile.mjs deliver status` in the public checkout to read the
current delivery receipt. Release asset upload uses the publisher's standard
GitHub CLI sign-in.

Use an explicit release channel configuration for packaging. Builds that need an
operator's existing Push subscription may use the ignored `.local/push-public.json`
configuration on their private channel. Public release plans require neutral Push
configuration and public-safe Windows source metadata.

For a Windows release with a qualified native package, review the exact version
and binary digest in `config/app-server-compatibility.json`. Setup embeds that
pin and delivery publishes it alongside the Windows release manifest. Check the
bound update paths with the [Windows installer guide](windows-installer.md).

Keep the legacy release channel available while checking installed updater
compatibility. Establish anonymous release reads, signed upgrades and deployment
configuration continuity before moving an existing installation to a public
channel. Inspect the exact repository and attached packages before publication.
