# Windows tray hosting

Use the [Windows installer](windows-installer.md) to set up Bridge on another
Windows PC. Select **Codex Mobile Bridge** from Windows **Start** to open its
window, including when Bridge is already running in the tray.

## Bridge overview

The window, executable and tray share the Codex Mobile icon. The English
and Russian overview follows the Windows theme. It starts at 960 × 640
logical pixels when space allows. Bridge remembers the monitor, position,
size and maximized state when you hide or close the window. It fits the
window to the available work area if the screen or scaling changes.

The header shows ChatGPT Desktop mode, Bridge readiness and the phone HTTPS
address. **Phones** appears beside **Connection** and **Updates** where
available. Narrow windows open one section at a time. Closing the window or
choosing **Hide to tray** keeps Bridge running. **Quit** stops it.

### ChatGPT Desktop

On an installed shared profile, use the action at the top or in the tray.
Save changes and finish work in every chat before confirming a restart.

- **Start in shared mode** opens a closed Desktop through the installed
  launcher after it checks the managed App Server. The tray calls this
  **Start ChatGPT Desktop**. Bridge reports a missing launcher.
- **Restart in shared mode…** switches an ordinary Desktop, including one
  running in the background. The launcher verifies ownership and checks the
  App Server, asks for confirmation, then rechecks the exact process before
  requesting a graceful exit. It waits for the original processes to exit
  before starting Desktop in shared mode. A refusal leaves Desktop open.
- **Restart Desktop…** asks the launcher that owns the existing shared
  Desktop for confirmation. **No** is the default. After **Yes**, the launcher
  checks the shared connection and all loaded chats, queues and goals.
  Active work, queued messages or an incomplete check block shutdown.
  A changed owner or an older launcher without restart support also blocks
  the request. The launcher verifies exit before reopening Desktop and
  checking the new shared connection. It never forces a close or falls back
  to the ordinary switch.

A Desktop update can reopen the app in ordinary mode while Bridge stays
connected to the App Server. The notification opens the overview and leaves
Desktop running. **Mode unverified** means Bridge could not establish which
mode the running Desktop uses. The switch still requires proof of an ordinary
owner. **Restart Bridge** in **Connection** restarts the server separately.

### Phones

Choose **Add**, check the address and select **Create QR code**. Bridge
checks the HTTPS routes before issuing the invitation. In Codex Mobile on
Android, tap **Scan QR code** and confirm the address. For a link or manual
code, select **Connect without a camera** on Windows. The same invitation
works once for five minutes. Refresh the list if pairing finishes after
the dialog closes.

Each row represents an access grant. Use the short ID to distinguish devices
with the same name. Select a row to expand it and copy its full ID. The arrow
keys move between rows or expand and collapse details. **Revoke access** asks
you to confirm the name and full ID. If Bridge cannot confirm revocation,
it says so even if a refresh no longer lists the phone. You can still view
and revoke grants while Bridge waits for the App Server if local access works.

### Updates

**Check now** checks the release channel and shared-mode compatibility in
parallel. **Updates** shows the two results separately, including any
download or Setup error. Manual and background checks leave the restart
controls available and never open a notification or an alert dialog.
The public channel reads a static manifest from the repository's
`bridge-updates` branch and downloads Setup by its exact release tag.
Until the branch has a manifest, Bridge can read the manifest from
GitHub's latest release download URL. Private channels use the
authenticated GitHub release workflow.
**Download updates in the background** is on by default. Bridge remembers your
choice, verifies the downloaded Setup and opens it for confirmation when you
choose **Update Bridge**.
[Installation and update steps](windows-installer.md#install-a-bridge-update)

For a managed App Server, **Version details** shows the tested, installed
and running versions. Bridge reports an untested version in **Updates**.
Bridge updates preserve the selected App Server package. Startup,
restart and normal connection checks remain available.

### Connection

**On this PC** shows the loopback address. **Start Bridge at Windows sign-in**
controls the Bridge supervisor for this Windows user. **Start ChatGPT Desktop
in shared mode at sign-in** controls the installed shared launcher separately.
Keep both switches on for automatic shared launch after signing in. The Desktop
switch reflects the exact startup entry and reports if Windows blocked it or
Bridge could not verify it. Use **Windows Settings > Apps > Startup** to re-enable
a Windows-blocked entry. The header shows the current Desktop mode. Copy the
HTTPS address in the header for the phone. To change the local port, choose the pencil beside
**Local port**, enter a value from 1024 to 65535 and select **Apply port**.
The production default is 8787. Bridge refuses an occupied port before
draining the current backend. It verifies authenticated storage readiness
before saving the port and production target together. Startup, recovery,
copied local addresses and CLI status then use the saved port. On failure,
Bridge selects the previous port, tries to restore the previous running
backend and reports recovery failures. Preview keeps its reserved port and
state exclusions. Update any proxy, router or firewall rules that forward
to the old port.
See [the port and branding checks](reference/bridge-ui-port-20261109.md).

## Hosting history

The 2026-11-09 post-sign-in correction uses an exact current-user Startup shortcut
to a native per-session supervisor. Windows starts it in the signing-in user's
Shell context. It retains the exact Bridge process handle, recovers unexpected
exit with bounded backoff and ends after successful Quit. CLI bootstrap uses the
desktop Shell broker. The source remains independent of automation job lifetime
and ambiguous scheduled-task selection of an older Windows logon session.
See [the login failure and recovery checks](reference/bridge-logon-source-recovery-20261109.md).

Approved production cutover (2026-11-07 local time): the thin C# Bridge now runs
the same portable C# Server on8787 with existing state and phone pairing. Login
startup is enabled; the old service is stopped/Disabled. Use the production
descriptor/explicit CLI settings in
[the operation record](reference/csharp-production-cutover-20261107.md).
The later [direct mobile ingress update](reference/direct-mobile-ingress-20261107.md)
replaces the selected package, preserves the same state/startup and adds an
explicit router-only LAN listener to the same C# runtime. That public path no
longer uses PC Nginx or portproxy; private PC control remains on loopback.
The preview commands and pre-cutover evidence below remain isolated development
and historical acceptance, not the current production owner. Closed real Codex
launch, Windows sign-out/reboot and physical-phone acceptance are not inferred
from the isolated launcher/native fixtures or this running-Desktop cutover.

Remote activation is implemented through source-independent authenticated
`/v1/desktop` status and `/v1/desktop/start`, with fixed-app current-user host
control and EN/RU APK settings. See [ADR066 implementation and acceptance
boundary](reference/remote-desktop-launch-20261106.md). Independent server/Android
reviews are static; keep native, package/source and final production acceptance
separate. Operational host checks use CLI; no computer-use permission is needed.

Current C# candidate (2026-11-06): ADR065 replaces the temporary Node backend.
`desktop-prepare` now creates schema2 configuration under
`.local/dotnet-windows-tray`, on separate port8792, with the same C# server
executable as console hosting. It protects both existing8787 and8789 states.
See [C# hosting evidence](reference/csharp-windows-host-20261106.md) for synthetic
process, ownership, package and independent-review results. Native Windows UI,
closed real Codex activation, APK remote activation and production cutover remain
separate acceptance. The following2026-11-04 runtime evidence describes only the
earlier Node preview, which remains untouched.

Local acceptance on 2026-11-04: the parallel tray/BFF reached authenticated source
and storage readiness on 8789. Deliberately terminating only its verified Node
process produced a new ready child while production 8787 remained PID 64748.
Terminating only the preview parent then drained its child through stdin EOF and
released the lease; a newly prepared tray release reached readiness afterwards.
Private proofs are `.local/tray-crash-proof.json` and
`.local/tray-parent-loss-proof.json`. The eight portable host checks passed.
Native window inspection timed out at the computer-use app authorization step;
UI interaction, closed-Desktop launch, login activation and final installation
remain unaccepted. The existing production server and stopped service were not
changed during these parallel tests.

ADRs063/065 select a per-user native Windows tray host. It runs the same foreground
C# server as direct console hosting, inside the signed-in user's session. It has
no service password or elevated resident helper. It does not run before sign-in.
The common backend retains authentication, source/account fencing, queues,
journals and bounded source reconnection; WinForms owns only Windows UI, explicit
Codex app activation and optional current-user login registration.

## Build and prepare

Use the repository wrappers, without changing global PATH or SDK settings:

```powershell
.\scripts\mobile.ps1 bootstrap --desktop
.\scripts\mobile.ps1 desktop-test
.\scripts\mobile.ps1 desktop-build
.\scripts\mobile.ps1 desktop-prepare
```

## CLI for operational checks

The user's2026-11-06 instruction makes CLI the automation surface; the GUI stays
for the user. The console executable `CodexMobileBridge.Cli.exe` ships beside the
Windows app. The wrapper selects only the current C# preview descriptor:

```powershell
.\scripts\mobile.ps1 desktop-cli status
.\scripts\mobile.ps1 desktop-cli start
.\scripts\mobile.ps1 desktop-cli stop
.\scripts\mobile.ps1 desktop-cli restart
.\scripts\mobile.ps1 desktop-cli codex status
.\scripts\mobile.ps1 desktop-cli codex start
.\scripts\mobile.ps1 desktop-cli quit
```

For production, follow the [restart/update algorithm](pc-server-lifecycle.md)
and invoke the observed installed descriptor's CLI with its explicit settings.
Use the captured host incarnation and one operation UUID for a recovery restart;
do not use these preview wrapper examples to target production.

`stop` drains only the backend and leaves the tray resident; `start` starts/reuses
the selected host/backend. `quit` drains the backend and exits that tray host.
`codex start` activates the fixed registered Codex app in the current Windows
session and leaves a running Desktop session alone. Do not close real Codex to
test this action.

Desktop discovery is scoped to the Bridge's current Windows session as well as
the packaged executable identity. A readable Desktop in another RDP/session does
not suppress current-session activation or establish native writer ownership.

`startup status` retains `startup.enabled`, `mode` and `autoRecovery` as facts about
the registered sign-in command. Its additive `supervision` observation describes
current runtime protection separately: `notRunning`, `waiting`, `protected`,
`stale`, `unverified`, or `unsupported`. Only verified current-session supervisor
and host pipes with the same exact host incarnation produce `protected`. Enabling
startup does not attach protection to a directly launched GUI or change the
current startup policy beyond the explicitly requested registration action.
The observation pipe is bounded, current-user only, and cannot issue commands.

Every operational command returns one JSON result. Exit codes are0 success,
2 invalid arguments,3 unavailable/timeout and4 refused operation. Source waiting
is a successful status reading, not a startup failure. `start`/`restart` correctly
report a known backend Error/Conflict. Status contains host incarnation/PIDs,
profile, preview flag, address, backend phase and Codex-running state; it omits
native paths, admin tokens and device credentials.

For recovery, pass `--operation <UUID>` with a mutation. The same ID/action/host
replays the exact result within that host's bounded256-entry receipt window;
changed actions and stale host incarnations are refused. A timeout is not proof
of non-delivery. Read status before taking another action; an expired receipt
must not be treated as durable replay authorization. The CLI error retains its
operation ID. Backend receipts remain the separate durable server mechanism.

Control uses framed8KiB closed JSON on current-user-only named pipes, four bounded
clients,5s frame deadlines and owned admitted-operation drain. There is no public
control listener, arbitrary executable/path command or native session operation.
CLI bootstrap activates the fixed sibling GUI executable without inheriting the
automation caller's output handles or kill-on-close job. Concurrent starts reuse
the same owner. `--background --controlled` binds control before starting its
backend. With startup enabled, `--background --supervise` owns the host lifecycle
in the current session. `bootstrap` returns the exact sibling host's local status
for controlled handoffs. `startup status|enable|disable` manages only this profile's
exact owned Startup shortcut and refuses another executable/settings command.
Repeated enable verifies the existing shortcut and reuses it. First enable
cannot replace a concurrent registration with a different command.

See [CLI evidence](reference/bridge-cli-20261106.md). Automated status/lifecycle
acceptance uses this interface; computer-use approval is not a prerequisite.
GUI visual review remains a separate user/manual activity.

Normal builds/tests use locked NuGet restore. Both supported runtime identifiers
are declared for the portable core, so publishing Windows does not rewrite its
lock file before a portable test run. After an intentional project/dependency
change, run `desktop-lock`, review all lock changes and repeat checks. Do not
disable locked restore to make an ordinary verification pass.

The pinned .NET SDK is 10.0.403. The current preview is framework-dependent and
requires both .NET10 Windows Desktop and ASP.NET Core runtimes;
it is not yet a signed standalone installer. NuGet uses only the explicit
public feed. Host projects have no third-party PackageReferences. Build output is
under `artifacts/windows-host/app`. `desktop-prepare` assembles a private, separate
release with the Windows app and complete published C# server/locked NuGet dependencies.
Node remains build/comparison tooling and is absent from this server runtime.
It reads the existing audited provider path
without copying native credentials into the release.

The private C# launcher descriptor is `.local/dotnet-windows-tray/preview-launch.json`.
Launch its executable with `--settings <descriptor.settings> --show`. Closing
the window hides it to the notification area; Quit drains only this host's BFF.
The C# preview uses port8792 and `.local/dotnet-windows-tray/preview-state`. It never
registers login startup, creates a production phone binding or modifies the
current server. Do not send commands to work chats during acceptance.

## Recovery and safety

An unavailable source leaves the BFF alive and the tray waiting. Source recovery
does not restart the bridge or replay commands. A crashed owned C# process
restarts with 1, 2, 4, 8, 16 and at most 30 seconds between attempts. Failed
recovery starts continue within that bound. Stop cancels pending recovery and
retires the generation before draining the child. Parent pipe loss also uses
the common BFF drain. Last-resort termination targets only the owned C# process;
the supervisor never kills a shared daemon tree or the original Desktop.

The package preflights linked ancestors, hard links and protected-state overlap
before ACL/copy/publish/write. Its build uses isolated temporary obj/bin files;
it does not race the other synthetic CI builders. A schema1 Node launcher must
not be reused for this candidate. Dispose closes start/recovery admission
synchronously and joins all retired source probes before releasing their client.

Status probes use the C#64-hex private admin token, configured loopback address and an
admin record matching both child PID and port. The token is never displayed.
Logs rotate at 1 MiB with two previous files. The standard `codex start` command
activates `OpenAI.Codex_2p2nqsd0c76g0!App` and leaves an already-running Desktop
alone. Verify closed-app activation separately without closing active work.

`host-logs/host.jsonl` records host start, successful stop and failure using UTC,
PID, exit code and exception type. Background UI exceptions reach the host's
failure boundary and exit with code 3. The per-session supervisor observes the
owned host's actual exit and starts it again after failure. Successful Quit remains
stopped until explicit Start or the next Windows sign-in.

## Production cutover procedure (applied2026-11-07)

Keep port 8787, `.local/bff`, the HTTPS proxy, permanent device credentials and
the installed stopped service unchanged until the user confirms the switch.
After preview acceptance and approval, prepare the final stable install path,
verified offline snapshot and rollback command, drain the old owner once, then
start the tray against the same production state and port. Verify host/device
identity, source/storage readiness and queue/journal preservation before enabling
login startup. Never copy preview state over production. Retire the stopped
service and any former startup entries only as part of that approved cutover.

The production UI's login checkbox controls only its exact current-user Startup
shortcut and refuses to overwrite/remove a different command. Preview disables
registration. An older package's scheduled tasks are disabled through that
package's CLI before the approved handoff. The replacement registers its shortcut
and starts one per-session supervisor before source/readiness acceptance.
Native startup/Windows UI, signed packaging, real closed-app activation and
production handoff are separate acceptance layers; compile/synthetic results
cannot mark them complete. Hosted GitHub Actions has no real BFF or Desktop,
service account, emulator, release signing key or production credentials.
