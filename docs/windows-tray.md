# Windows tray hosting

Use the [Windows installer](windows-installer.md) to set up Bridge on another
Windows PC. Select **Codex Mobile Bridge** from Windows **Start** to open its
window, including when Bridge is already running in the tray.

The native window identifies its source as ChatGPT Desktop and keeps the product
name Codex Mobile Bridge. The executable, title bar and tray use a multi-resolution
icon derived from the existing Android launcher artwork. English and Russian
connection, waiting and activation labels name ChatGPT Desktop.

**Add phone** opens the pairing dialog from the Bridge window. It reads the
phone HTTPS address from Windows Setup and checks the public routes before
requesting a one-use code through local Bridge control. Copy the pairing link
to paste into Android or use the address and code separately. The link and
code expire in five minutes. The Bridge's loopback status address and port
still describe its local listener.

The window opens to **Phones**. Select a device to see its stored name, full
ID and granted access. **Revoke access** asks for confirmation for that device.
Bridge acknowledges a successful revocation and refreshes the list. If the
write cannot be confirmed, the window reports that state even if a refresh
shows the device as absent. The list includes active grants. Registrations with
the same default name `Android` can be distinguished by the device ID. Select
**Refresh** after enrollment if the new phone paired after the dialog closed.
Viewing and revoking access can still work while the server waits for Codex.
The **Connection** section groups the loopback listener, port, restart and
Windows startup controls. The main header displays the saved phone HTTPS
address separately from the loopback listener.

In a Windows Setup profile configured for shared mode, **Start ChatGPT Desktop**
in the Bridge window and its tray menu use the installed shared launcher. It
checks the managed App Server before opening Desktop. A missing shared launcher
is reported in Bridge.

To switch an ordinary ChatGPT Desktop to shared mode, open Bridge's
**Connection** section and select **Restart in shared mode…**. The Bridge tray
menu also offers this action. It can identify a background Desktop without a
visible window. Once the launcher verifies the App Server, confirm that work
in Desktop has finished. The launcher requests a graceful Windows exit and
opens Desktop in shared mode after the original processes have exited. If
Windows cannot close the verified process gracefully, the launcher reports
its PID and leaves it open. It also checks the previous managed launch when
the shared launcher has exited unexpectedly.

A Desktop update can close the shared process and reopen Desktop with its own
App Server. When Bridge observes a newer ordinary Desktop after the previous
shared launch, its notification opens **Connection**. Finish the current work
before using **Restart in shared mode…**. Neither the observation nor clicking
the notification closes Desktop.
The Connection panel reports Desktop mode separately from Bridge readiness.
A background release check leaves the restart controls available.

Bridge checks the managed App Server version in the background. When it sees
an untested version, it names that version in a Windows notification and in
**Connection**. Opening the notification takes you to the version details.
Bridge startup, restart and normal use remain available, and shared Desktop
launch still uses the regular connection checks.

**Update Bridge** is available on installations that were set up using a
versioned release. It looks up the current private GitHub release using the
Windows user's existing GitHub sign-in. **Download updates in the background**
is enabled by default. Bridge checks for updates from the tray, verifies the
downloaded Setup and keeps it ready. Selecting an update reuses that package
and opens the Setup window for confirmation and progress without a console.
Turn off the checkbox to download a missing package when you choose an update.
Bridge remembers the setting after restart. Setup checks affected work before
closing components.
[Installation and update steps](windows-installer.md#install-a-bridge-update)

The window's Port field accepts1024–65535 and Apply port performs the switch.
Production defaults to8787. An occupied port is refused before the current child
is drained. The replacement must reach authenticated storage readiness before
its port and production target are atomically saved to the selected settings file.
Startup, crash recovery, copied addresses and CLI status then use the saved port.
Errors select the previous port and restore the previous running backend when
possible. The status reports any recovery failure. Preview retains its reserved
port and state exclusions. Connection settings, router forwarding and firewall
rules that reference the old port require a corresponding update.
See [the port and branding checks](reference/bridge-ui-port-20261109.md).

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
Logs rotate at 1 MiB with two previous files. The tray offers explicit activation
of `OpenAI.Codex_2p2nqsd0c76g0!App`; it never stores a versioned WindowsApps path
and does not restart an already-running Desktop. Closed-app activation must be
verified separately without closing the user's active work.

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
