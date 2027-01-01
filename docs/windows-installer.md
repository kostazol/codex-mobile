# Install Codex Mobile Bridge on another Windows PC

Run **CodexMobileSetup.exe** on Windows x64 from the account that will run
Codex Desktop. Compare the EXE with the accompanying SHA-256 file before
running it. Use a regular sign-in session. Optional Windows Firewall setup
requests elevation separately.

1. Install the prerequisites below. For the default account mode, sign in to
   Codex through ChatGPT as this Windows user.
   Setup stops before changing Windows or writing an installation if a
   prerequisite is missing or incompatible.
2. Run Setup. It installs Bridge, its C# server and the shared launcher.
   **Codex Mobile Bridge** appears in your Windows Start menu. Setup registers
   Bridge for Windows sign-in through its current-user supervisor.
   The default Bridge port is 8787. Setup installs under
   `%LOCALAPPDATA%\CodexMobile\Windows` and uses a new private Bridge state
   directory. Rerun the current Setup to repair its registration and shortcuts
   or change the phone HTTPS address while keeping its data and pairing.
3. Open **Codex Mobile Bridge** from **Start**. At the top, choose **Start in
   shared mode** if Desktop is closed. For an ordinary Desktop, finish work,
   save changes and confirm **Restart in shared mode…**. If the header already
   says **Shared mode is on**, continue to pairing. The shared launcher uses
   the package's Windows App Execution Alias,
   `chatgpt-desktop.exe`, and passes its local gateway address to Desktop.
4. Connect the PC to a trusted HTTPS address as described below, then open
   **Phones > Add** in the Bridge window or **Pair Codex Mobile** on the Windows
   desktop. Check the saved address and click **Create QR code**. On Android,
   open Codex Mobile and tap **Scan QR code**. Check the address and confirm.

The code works once for five minutes. Keep it private. Without a camera,
choose **Connect without a camera** below the QR code on Windows. Copy the
link to your phone and tap **Paste link**, or choose **Manually** on the
phone and enter the address and one-time code.

## Start shared Desktop at Windows sign-in

Open **Connection** in Bridge and enable **Start ChatGPT Desktop in shared mode
at sign-in** if you use local scheduled tasks. Keep **Start Bridge at Windows
sign-in** enabled so the launcher can connect. A fresh Setup leaves Desktop
startup off. Repair and updates retain an existing registration.

If Windows blocks the shared Desktop entry, Bridge reports it in **Connection**.
Enable **Codex Desktop - Shared App Server** under **Windows Settings > Apps >
Startup**. If the stock Desktop startup opens Desktop first, the shared launcher
leaves that instance running. Use the header to check the running mode. To use
shared startup on the next sign-in, turn off the stock Desktop entry in Windows.
Local scheduled tasks need ChatGPT Desktop running when the task is due.

## Diagnose a shared Desktop launch

The installed launcher's `--preflight` command checks the local Bridge and
the managed App Server. A passed preflight confirms that route. Launching
Desktop itself is a separate Windows step. A `connected` receipt confirms that
Desktop connected through the launcher's local gateway. A difference from the
tested Desktop version is recorded in `status.json` beside the launcher.
The launcher warns when the connection check times out. For a failing launch,
retain its failure stage and system error codes. If `desktop-alias-registration` fails,
check **Windows Settings > Apps > Advanced app settings > App execution
aliases** under the same Windows account.

If the Desktop updater reopens the app outside the shared launcher, Bridge can
still be healthy while the ordinary Desktop owns a chat's writer. Bridge can
notify you of the changed launch. When the current work finishes, use
**Restart in shared mode…** at the top of Bridge or in its tray menu.
Verify the new launch says `connected` and run the
[live send and queue checks](desktop-compatibility.md#ordered-acceptance-after-a-relevant-update).

To restart a Desktop already in shared mode, save your work and choose
**Restart Desktop…**. The owning launcher asks for confirmation with **No**
selected. It refuses to close Desktop if any loaded chat has active work,
queued messages or an active goal, or if it cannot verify activity, ownership
or the shared connection. **Connection > Restart Bridge** restarts the server
separately.

## Install prerequisites separately

- Install **.NET Desktop Runtime 10 x64** and **ASP.NET Core Runtime 10 x64**
  using [Microsoft's runtime downloads](https://dotnet.microsoft.com/download/dotnet/10.0).
  The SDK is only required on the build machine.
- Install **Codex Desktop** from [Microsoft Store](https://apps.microsoft.com/detail/9PLM9XGG6VKS).
  The shared launcher uses **26.1209.5187.0** as its tested Desktop baseline.
  Other installed versions can launch once the registered app alias and App
  Server preflight succeed.
  See [built-in browser availability](desktop-compatibility.md#built-in-browser-with-shared-desktop)
  when using a shared launch.
- The tested managed App Server for this release is **0.179.0 x64**.
  Setup expects the OpenAI-managed package at
  `%USERPROFILE%\.codex\packages\app-server-daemon\current\bin\codex.exe`
  and checks the tested binary against its exact SHA-256. Setup can use an
  earlier or later Windows x64 release from the same managed package after
  verifying the selected binary. Bridge reports its compatibility with the
  tested release and preserves the installed package.
  [Release compatibility manifest](../config/app-server-compatibility.json)

Bridge follows the active provider of the verified managed App Server in
shared mode. An existing paired phone can use `codex-lb` when the App Server
selects it with its environment credential and `requires_openai_auth=false`.
The same pairing works when the PC returns to ChatGPT. ChatGPT quota and
dictation are unavailable while the provider runs without a ChatGPT account.
For a dedicated provider-only installation, use
`CodexMobileSetup.exe -LocalCodexLb` on first installation. Setup repair keeps
the installed runtime and that mode selection.

For a Windows user without a managed App Server, open Setup and confirm
**Install Bridge and App Server**. Setup uses the verified, pinned OpenAI
daemon-only installer, then installs Bridge and the shared launcher.

## HTTPS for the phone

Use a distinct hostname that reaches this PC from the phone's network and
has a certificate Android trusts. The address is an origin such as
`https://codex-pc2.example.com`. Forward `/healthz` and `/v1/` unchanged.
Keep `/internal/` private. The pairing dialog checks those three route
boundaries. Verify the router or proxy's upstream is this PC before pairing.
If this PC cannot connect to its public address, the dialog can verify the
same hostname, certificate and routes through a local interface. It then
reports that the external route was unverified from this PC. The phone
still uses the saved HTTPS address.

- With an existing proxy on this PC, leave the optional listener blank. Point
  the proxy at `http://127.0.0.1:8787`.
- With an existing router or HTTPS proxy on another device, enter this PC's
  interface IP and the immediate proxy peer IP in Setup. Forward to that
  interface IP on the selected port. Setup can add a Windows Firewall rule
  scoped to that IP, peer, port and Bridge server executable.

Setup configures the Windows endpoint. DNS, TLS certificates, and router or
reverse-proxy routes are configured on the existing HTTPS edge. Select a
separate origin for the second PC to keep the first PC's route intact. Push
uses the existing relay and can be enabled on the phone after pairing.

## Repair or change the phone address after setup

Rerun the current **CodexMobileSetup.exe** from the same Windows account.
Choose **Repair** to repair the existing installation. Setup checks the installed
profile, shared launcher registration and Bridge CLI, then uses that CLI to
verify supervised startup. Setup restores the **Codex Mobile Bridge** entry in
Start, removes its former shared Desktop icon, and preserves the sign-in entry. Repair preserves the
existing binaries, saved address, Bridge state and paired devices. Upgrading
Bridge adds the ability to reopen its already-running window from that entry.

Choose the address change action to enter a new phone HTTPS origin.
The address change updates `%LOCALAPPDATA%\CodexMobile\Windows\launch.json`,
which the pairing dialog reads when it opens. It works while Bridge is
waiting for Codex and preserves the Bridge process, settings, startup
registration, and paired devices. On an already paired phone, open
**Settings → Computers → the saved PC → Change address** and save the new
HTTPS address. Android and Bridge 0.11.173 or later verify it with the existing
pairing. The previous address can be offline.

## Keep an existing checkout's private state

A qualified existing Bridge can use the standard Windows installation layout
for its binaries while keeping its original absolute `<checkout>\.local\bff`
directory. The installed `launch.json` sets the boolean `adoptedState` to
`true`. Its `stateDirectory` and the installed `bridge.settings.json` fields
`stateDirectory` and `protectedStateDirectory` must all identify that same
canonical, existing local directory outside the managed installation tree.

Setup uses that path for repair and upgrades. Keeping the original path and
phone HTTPS origin preserves pairing and existing absolute references in
uploads and native messages. The adoption marker applies only to a qualified
installed profile. Fresh Setup chooses its own private `bff` directory.

## Install a Bridge update

Open your deployment's configured GitHub release repository and download
`CodexMobileSetup.exe` and its SHA-256 file from the same release.
Check the executable hash against the sidecar, run Setup in the Windows
account that owns Bridge, and select **Update Bridge**. Use this once for a
previous installation that has no update button.

Later, open **Updates** in Bridge to see installed and available versions.
Choose **Check now** to refresh the release channel, then use **Update Bridge**
when a newer Bridge is available. Bridge allows up to 90 seconds to check
the release list and verify the release metadata. The compatibility catalog
has its own 45-second limit. The two checks run in parallel.

**Updates** shows results in the window, including timeouts, GitHub limits,
access problems and invalid release data. A failed catalog refresh leaves
the last known compatibility result marked as cached and shows when you
can retry. A failed download, a checksum mismatch, a local write error
and a failure to start Setup each have a separate message. Only **Update
Bridge** opens Setup for confirmation.

Public channels support anonymous reads. For a private channel, sign in through
Git Credential Manager or GitHub CLI with repository read access. Bridge verifies
the Setup asset against the release manifest and GitHub's asset metadata before
opening it. Setup preserves the existing settings, pairing and Windows startup
state and retains the previous Bridge binaries for rollback. The same Setup
works when Bridge or the managed App Server is already stopped.
Setup rechecks a Bridge whose control channel has not responded yet. If the
installed Bridge is stopped and its ordinary ownership records point to dead
processes, Setup archives those records inside the protected state backup
directory. If Windows has reused the PID, Setup compares the current process
name and start time with both file timestamps before archiving the record.
A live or unrecognized owner blocks the update with the exact reason in the
log.

Bridge checks the update channel in the tray. **Download updates in the
background** keeps a verified Bridge Setup ready. With the option off, Bridge
downloads a missing Setup when you choose **Update Bridge**.

After you confirm the selected operation, Setup checks for affected work and
closes the components it needs to replace. It shows progress and the result
in the same window. If Bridge recovers its backend while Setup stages files,
Setup verifies and drains the current backend of the same installed Bridge.
If the tray or startup supervisor stays after quit, Setup verifies the
stopped backend and completes shutdown of the same Bridge processes.
If the stop response times out, Setup checks whether the exact backend has
exited and released its ownership files and listeners. It uses those checks
and the verified tray and startup supervisor identities to finish shutdown.
The same checks handle an earlier tray that still displays an exited backend's
PID. A live or unverified owner blocks replacement and Setup preserves the
ownership files, recovery guard, and staged packages for diagnosis.
A confirmed Setup run saves a log in `%LOCALAPPDATA%\CodexMobile\SetupLogs`.
Setup keeps the log collapsed during progress and after the result. If you
need stage timing, process ownership or failure details, select **Show log**
and then **Open log file** for the saved report.
A Bridge update preserves the selected App Server package and any independent
running App Server. A separate inspection utility bundled with Setup checks
the installed profile and work before replacing the Bridge.
When the packaged launcher files match the installed launcher and its
qualification and settings can stay in place, Setup leaves the launcher
running and the shared Desktop stays open. Setup confirms the current Desktop
owner for active native turns when it can keep that launcher and the exact
running App Server. Verified Desktop work continues while Bridge drains its
own work. If Setup cannot establish the owner of an active turn, it leaves
the installed package in place. Rollback and interrupted recovery also retain
the launcher when its recorded identity matches.

If the launcher package or its qualification changes, Setup closes the
verified shared Desktop session before replacing the launcher. Other Desktop
sessions can remain open. Setup waits for the selected Desktop to exit and
refuses to proceed if multiple roots match the shared launcher.
If App Server was stopped, the update can finish with Bridge waiting for it.
When the selected and running App Server already matches the newer binary
qualified by Setup, the Bridge update records that exact qualification in
the staged launcher. Setup retains the previous qualification with its rollback
package.
Setup verifies the bundled x64 .NET runtime when the installed server is an
earlier self-contained build. The replacement package still checks its shared
.NET Desktop and ASP.NET Core runtime dependencies.

## Managed App Server releases

In **Updates**, select the information icon beside **App Server** to see
the installed Bridge and Desktop versions, the App Server package selected on
disk and the version that the shared daemon reports. In shared mode, Bridge
checks its exact Windows x64 combination against the
[public compatibility catalog](../compatibility/windows-shared.json). An
unlisted combination is unverified. A recorded incompatibility can name a
Bridge release carrying the fix. Startup, restart and the existing connection
continue to use the launcher's ordinary local preflight.

Bridge checks the catalog automatically and caches the last valid response.
It retries an unknown or incompatible combination after 30 minutes,
subject to failure backoff. A verified exact combination uses the cached
result without periodic requests. **Check now** requests
immediate conditional revalidation of the catalog as well as a release check.
It updates the displayed compatibility and reports when the catalog could
not be refreshed. The request retrieves one public file and matching takes
place on the PC. Setup's bundled App Server baseline and checksum support
offline installation and verified package provisioning. An existing App Server
keeps its selected version and update policy. The **Bridge** section verifies
and offers Bridge releases independently.

If Setup closes during replacement, run the same Setup again and select
**Update Bridge**. Setup can restore the recorded previous package when it
verifies the files and confirms the Bridge is stopped. It reconciles the
recorded update before continuing with the selected operation. Setup can also
recover an interrupted native package transaction recorded by an earlier release.
If an older Setup reported `control_timeout_or_cancelled` during Bridge
shutdown and a missing `instance.lock` during rollback, keep the update
directory named in the log. Run a Setup build that includes shutdown
reconciliation in the same Windows account and select the intended update.
Setup verifies the current owner and state before proceeding.

## Command-line setup

```powershell
.\CodexMobileSetup.exe -NonInteractive -Origin https://codex-pc2.example.com
.\CodexMobileSetup.exe -NonInteractive -Origin https://codex-pc2.example.com -MobileAddress 192.0.2.10 -AllowedPeers 192.0.2.10 -ConfigureFirewall
```

For an existing installation, run the address change on its own.

```powershell
.\CodexMobileSetup.exe -NonInteractive -Origin https://codex-pc2-new.example.com
```

Run `-NonInteractive` without `-Origin` to repair the existing compatible
installation with its installed binaries.
`-Port` chooses a different free port for a fresh installation. When
`-Origin` is omitted on a fresh non-interactive installation, the pairing
shortcut asks for the HTTPS address.
`-ValidateOnly` checks the embedded package and .NET prerequisites, then runs
the Bridge CLI help without installing or registering components.

Use `-Update` for the same guarded update of an existing installation.
Add `-NonInteractive` to return the result directly to a calling program.
A legacy invocation with `-Update -UpdateAppServer` applies the Bridge update
while preserving the existing managed App Server package.

Status and startup readback use the installed CLI and settings referenced in
`%LOCALAPPDATA%\CodexMobile\Windows\launch.json`. See the [Bridge CLI guide](windows-tray.md#cli-for-operational-checks).

## Build and test

```powershell
.\scripts\mobile.ps1 bootstrap --desktop
.\scripts\mobile.ps1 windows-installer
node --test tests/windows-installer.test.mjs
```

The build emits the setup EXE and SHA-256 in
`artifacts/windows-installer/setup-*`. It uses the pinned .NET SDK, normal
Bridge/server projects and the Windows inbox compiler for the setup bootstrap.
Windows file properties show the full Setup release under **Product version**.
The payload contains the framework-dependent Bridge, server and shared
launcher. Install the runtimes, Codex Desktop and managed App Server separately.

For target-machine acceptance, verify a new Windows sign-in starts Bridge.
Open it from **Start**, select **Start in shared mode** and verify the shared
connection. From the phone's network verify trusted HTTPS, pair, then reopen the
APK and read a chat from this PC.
