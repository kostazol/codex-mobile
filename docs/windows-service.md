# Retired Windows BFF service

Windows Bridge runs the selected C# server. Use the
[current operations guide](operations.md) for runtime and production work.
The old Node/WinSW packaging and installation paths were removed.

The remaining Windows commands operate on the existing owned installation.
`service status` and its alias `doctor --service` read status.
`service validate` checks the retained configuration and package.
Use `service stop` or `service uninstall` only for a separately authorized
change to that installation. Preserve its state and credentials.
[Source retirement](reference/legacy-source-retirement-20261107.md)

## Historical deployment procedure

The following commands and paths describe the former installation.
The current wrapper refuses service preparation, installation, update and start.

The portable Node BFF ran under WinSW 2.12.0 and the intended Windows account.
It uses the same application entry point as manual launch. Linux/systemd hosting
is deferred; the runtime's source recovery and shutdown are shared.

## Prepare and inspect

From the repository root in ordinary PowerShell:

```powershell
.\scripts\mobile.ps1 bootstrap --service
.\scripts\mobile.ps1 doctor --service
.\scripts\mobile.ps1 service prepare
.\scripts\mobile.ps1 service validate
.\scripts\mobile.ps1 service status
```

These operations do not install a service or restart the running BFF/Desktop.
Preparation copies the current compiled BFF, public push configuration, selected
Node executable and locked production npm dependencies into an isolated version
under ignored `.local/windows-service/releases`. The manifest inventories every
runtime file. Validation rejects changed/missing/extra files, links, XML changes,
another Windows account or a changed WinSW binary. No credentials, Codex home
contents, existing BFF state or signing files are copied into the package.

Paths come from existing CODEX_MOBILE_STATE, CODEX_MOBILE_PORT, CODEX_HOME and
CODEX_MOBILE_CODEX_PATH settings, with the existing private source config as a
fallback. Defaults preserve `.local/bff` and the current user's `.codex` home.
The XML contains absolute paths and no service password. Keep the prepared
directory private. Do not move it after installation or edit active XML manually.

## Install and switch from manual launch

In an elevated, interactive PowerShell:

```powershell
.\scripts\mobile.ps1 service install
```

WinSW prompts locally for the displayed Windows account and password, then asks
whether to grant Log on as a service. Use that account and answer Y. Windows Hello
PIN is not a service-account password. Do not enter passwords in chat, command
arguments, XML, environment variables or repository files. Windows manages the
installed service credential. The installer verifies the resulting account SID
and refuses a different account before starting any BFF. A cancelled or failed
installation does not authorize a LocalSystem fallback.

Installation leaves the service stopped with delayed automatic start configured.
Stop the former manual BFF, preserve its state through the existing offline backup
procedure and verify its port/state lease are free before the initial switch:

```powershell
.\scripts\mobile.ps1 service start
.\scripts\mobile.ps1 service status
.\scripts\mobile.ps1 bff-readiness
```

Start refuses an occupied port or live state owner. It checks authenticated local
administration after launch; source readiness may still be unavailable while
Desktop/sign-in is absent. Liveness and private diagnostics remain usable. The
existing HTTPS route/proxy settings are unchanged. Never terminate Desktop or
delete a live lease to free a port. Any one-time legacy BFF handoff must preserve
in-flight operation records and use the existing state-preservation procedure.

The service opts into CODEX_MOBILE_START_DAEMON=1. Before a fresh local proxy
connection, the provider verifies the audited CLI 0.166.0 and invokes only
`app-server daemon start`, whose native behavior is to start it if absent.
Attempts are bounded and cancel with shutdown. This never calls bootstrap,
restart, update or stop, changes Desktop launch configuration or takes a session
writer. Manual mode retains its previous behavior unless explicitly opted in.

## Update and control

Prepare and validate the new version first, then in elevated PowerShell:

```powershell
.\scripts\mobile.ps1 service update
.\scripts\mobile.ps1 service stop
.\scripts\mobile.ps1 service start
.\scripts\mobile.ps1 service uninstall
```

Update verifies the installed account/image and complete old/new inventories,
stops the owned service, preserves the state root and switches the release XML.
If startup fails, it stops the candidate and restores the previous configuration.
Configuration files publish through flushed atomic replacements. An immutable
manifest indexed by the XML digest recovers interrupted deployment bookkeeping,
even after a later candidate is prepared; status inspection remains read-only.
Uninstall stops/removes only CodexMobileBff; state, pairing, attachments, queue,
logs and packages remain. Runtime directories are separate from persistent state.
Password changes require updating the service account through Windows Services.

WinSW recovers crashes after 10/30/60 seconds and rotates stdout/stderr logs in
`.local/windows-service/logs`. Normal source outages use runtime reconnect/backoff
instead of a process restart. The stop helper reads the private ephemeral admin
token and calls the authenticated loopback-only `/internal/shutdown` route. Common
shutdown has a 65-second drain deadline and WinSW allows 90 seconds; forced exit
retains durable recovery records. Desktop and the shared daemon are not stopped.

Do not forward `/internal/` through HTTPS. Never automatically replay uncertain
commands after restart/reconnect. Use existing exact delivery reconciliation.
Hosted CI uses synthetic tests only, with no service account or real PC access.
Actual service-profile access and installation are local acceptance, not implied
by a passing package validation. No dedicated RDP acceptance is required here.
