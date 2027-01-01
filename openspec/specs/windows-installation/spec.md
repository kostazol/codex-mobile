# Windows installation

## Purpose

Install the current shared Codex Desktop and Codex Mobile Bridge setup for
another Windows user with independent state and phone pairing.

## Requirements

### Requirement: Owner-initiated Bridge update

A supported Windows installation SHALL allow its owning Windows user to apply
a qualified Bridge release while preserving the separately stored private
state, paired devices, settings, Windows sign-in policy and the existing
managed App Server package selection.

#### Scenario: Update from the configured release channel

- **WHEN** the owner selects a newer published release from Bridge
- **THEN** Bridge reads a public channel anonymously or uses the owner's existing
  GitHub sign-in for a private channel. It verifies the configured repository,
  release manifest, asset identity, length and SHA-256 before launching Setup
- **AND** Setup shows the selected operation and the components it may close.
  The owner confirms once in Setup. Setup qualifies the installation and
  affected execution boundary, drains the owned Bridge if running, retains
  the previous binaries, and verifies the new owner.
- **AND** Bridge launches the interactive Setup window without creating a
  console window. Setup still supports command-line validation and preparation.

#### Scenario: Update a stopped or partially stopped installation

- **WHEN** the owner opens Setup and confirms an update with Bridge or the
  managed App Server already stopped
- **THEN** Setup verifies the installed profile, state and absence of an owner
  for the stopped component. It continues the selected operation without
  requiring the owner to start it first
- **AND** Setup reconciles any interrupted transaction with the retained
  package and state evidence before replacing files.
- **AND** Setup rechecks the control channel if Bridge is starting. If the
  installation is stopped and ordinary ownership records name only exited
  processes, Setup archives those records under the server's exclusive
  recovery guard. Records with a verified live owner, an unknown identity, or
  an existing recovery guard are preserved.
- **AND** a recycled PID is eligible for archival when a verified process
  outside the supported Bridge and backend hosts started after both recorded
  file times, allowing for timestamp precision. Setup preserves that process
  and rechecks the evidence under the recovery guard.
- **AND** Setup verifies the installed Bridge and its storage. Setup reports
  when it is still waiting for the App Server.

#### Scenario: Close components required for a confirmed update

- **WHEN** a process from the installed profile or the registered Desktop
  application holds a resource required by the confirmed operation
- **THEN** Setup identifies the exact owner and waits for affected work to
  settle before requesting a graceful exit. It continues automatically when
  those processes and handles have exited
- **AND** Setup shows progress and the outcome in one window. A remaining
  active or unverifiable owner is reported in the log with the component and
  the reason. The window uses the Bridge colors for the current Windows
  theme and respects Windows high contrast.
- **AND** when a Bridge update requires replacing the shared launcher, Setup
  selects only a Desktop owner served by that launcher. Setup waits for the
  exact owner to exit and preserves independently running Desktop sessions.
  Multiple eligible shared owners block the update.
- **AND** a dedicated utility bundled with Setup verifies the update boundary
  and reports the result independently of the installed launcher. Setup reads
  its exit code on Windows PowerShell 5.1, including successful checks that
  emit no diagnostic.
- **AND** after confirmation, Setup records progress, process ownership,
  command outcomes and failure details in a per-run local log. The window
  keeps the inline log collapsed by default, including on failure. The user
  can expand it during or after Setup. The expanded section opens the saved
  log file when available.
- **AND** if the drained Bridge accepts quit but its tray or startup
  supervisor remains, Setup verifies the same processes and stopped backend
  before closing them and checking that they exited. It preserves other
  processes and never sends a start command to a controller that is closing.

#### Scenario: Reconcile a missing Bridge stop response

- **WHEN** Setup sends a stop request to the verified Bridge and its response
  times out, or an earlier Bridge tray still reports the PID of a backend
  that exited during a preceding attempt
- **THEN** Setup verifies that the exact original backend has exited, its
  ownership files and recovery guard are absent, and the configured listeners
  are free. It reconciles the outcome through observations after the single
  stop request.
- **AND** Setup verifies the same tray and, when enabled, its startup
  supervisor before completing their shutdown. It verifies that the processes
  have exited before changing package files.
- **AND** if the backend is still live, another owner appears, or the boundary
  is unverified, Setup refuses the update and preserves the ownership records,
  recovery guard, and staged packages for diagnosis.

#### Scenario: Bridge recovers its backend while Setup stages an update

- **WHEN** the installed Bridge process remains the verified owner but its
  backend changes while Setup prepares the confirmed update
- **THEN** Setup checks the current backend's ownership and readiness before
  draining it, and continues when the normal shutdown checks pass
- **AND** Setup preserves a replacement Bridge owner whose identity differs
  from the original owner. Setup reports a refusal before any shutdown as
  such, without reporting an unverified rollback.

#### Scenario: Preserve the independent App Server during a Bridge update

- **WHEN** the owner chooses a Bridge update with a verified independent App
  Server running
- **THEN** Setup replaces the Bridge package and leaves the App Server process
  and selected native package in place.
- **AND** if the launcher or its required qualification changes, Setup updates
  the launcher, preserves its profile, and retains the previous launcher with
  the rollback package. It closes the verified shared Desktop connection
  when that launcher holds the package.

#### Scenario: Preserve the shared Desktop with an unchanged launcher

- **WHEN** a Bridge update packages byte-identical launcher files and can
  keep the installed launcher qualification and configuration
- **THEN** Setup verifies the affected work boundary, drains and updates the
  Bridge, and leaves the installed launcher files, its settings and any
  verified shared Desktop connection in place.
- **AND** when the exact running App Server and launcher can be retained,
  active native turns with a verified current Desktop owner can continue
  through the update. Unverified active ownership blocks replacement. Setup
  rechecks the retained identities before shutdown and after replacement.
- **AND** an entry that remains in the loaded inventory may be treated as
  terminal when the current local catalog reports it as unloaded and the same
  exact latest completed turn is observed twice. Missing catalog evidence
  requires the ordinary exact thread read.
- **AND** an exact loaded thread in `systemError` qualifies as settled only
  when both reads confirm the same latest `usageLimitExceeded` failure, a
  persistent thread without active flags, an empty queue, and an inactive goal.
- **AND** Setup verifies that the retained launcher files and settings match
  after the update. Rollback and interrupted update recovery verify their
  recorded identity and restore the Bridge without closing the shared
  Desktop or moving the retained launcher.

#### Scenario: Advance the shared Desktop qualification in a Bridge update

- **WHEN** an admitted Bridge release qualifies a Desktop version newer than
  the one in the installed launcher configuration
- **THEN** Setup advances the tested version in the staged launcher while
  keeping the descriptor, App Server pin, and other settings
- **AND** the previous launcher retains its original qualification for rollback.

#### Scenario: Qualify an App Server package already selected on the PC

- **WHEN** the selected and running managed App Server matches the exact newer
  version and digest qualified by a Bridge Setup
- **THEN** Setup verifies the normal update boundary and stages the newer
  qualification with the Bridge and launcher package. The managed App Server
  process and package selection remain in place.
- **AND** a failure restores the original launcher qualification and Bridge
  package against current state.

#### Scenario: Show shared-mode compatibility without interrupting work

- **WHEN** Bridge observes the live shared Desktop owner and managed App Server
  on Windows x64
- **THEN** **Updates** checks the exact installed Bridge version, Desktop
  package version, and running App Server version and executable SHA-256
  against the public compatibility catalog
- **AND** Bridge uses its validated local cache and a conditional download of
  the public catalog. While running, it retries missing or incompatible
  combinations after 30 minutes, subject to failure backoff. A verified
  exact combination remains valid in the cache until a different catalog
  is received or an observed version or executable identity changes.
  It retains the last valid catalog across network or validation failures.
- **AND** a missing entry or an unverified executable identity shows an
  unverified result. A recorded incompatibility shows a warning that may name
  a published fix. The catalog result never authorizes or triggers an install,
  a restart or a change to native package selection
- **AND** the user can copy the observed versions and the separate Setup
  provisioning baseline from **Version details**.

#### Scenario: Check compatibility immediately

- **WHEN** the user selects **Check now** in the shared Windows Bridge
- **THEN** Bridge revalidates the public catalog immediately, even when its
  cached result is fresh, using the existing conditional HTTP request and
  honoring failure backoff. Concurrent checks share a single catalog request.
- **AND** the result updates the status for the current exact combination.
  The manual check reports an unsuccessful catalog refresh and preserves
  the previous valid result. It also checks for Bridge releases independently.

#### Scenario: Check for updates without interrupting work

- **WHEN** a scheduled or manual update check starts
- **THEN** Bridge checks the release channel and applicable compatibility
  catalog in parallel, allowing 90 seconds for release discovery including
  manifests and 45 seconds for the catalog request
- **AND** **Updates** shows results independently in the window, without
  modal alerts or tray notifications. A timeout, rate limit, access problem,
  unavailable service and invalid data have distinct explanations. A catalog
  failure marks any retained finding as cached and shows the retry time.
  A cache hit or deferred retry cannot clear that failure.
- **AND** download, verification, storage, preference and Setup launch errors
  appear inline. Only the user's explicit update action can open Setup for
  confirmation. Closing Setup before applying the update is a cancellation.

#### Scenario: Record compatibility of an existing Bridge

- **WHEN** live acceptance establishes compatibility on an already available
  Bridge version
- **THEN** the maintainer records the exact combination, date and immutable
  evidence link in the public catalog. This catalog change is delivered through
  the repository file and requires no new installer, APK or release tag.
- **AND** an unavailable version observation differs from a confirmed stopped daemon.

#### Scenario: Continue using an untested managed App Server

- **WHEN** a managed Windows x64 App Server version differs from the tested
  pin and its package identity can be verified against the local managed layout
- **THEN** Bridge startup, restart and normal operations remain available.
  The shared Desktop launcher retains its normal preflight and the confirmation
  and activity checks required for the selected action
- **AND** Setup can install, repair or update Bridge while preserving the
  selected package and any independent running daemon. The tested pin records
  the last verified qualification, and the observed version remains a warning
  until its exact release is qualified.

#### Scenario: Offer Bridge updates independently of the App Server baseline

- **WHEN** a verified Bridge release is available to an existing installation
- **THEN** Bridge offers **Update Bridge** independently of any App Server
  compatibility metadata. The App Server display provides version details and
  compatibility warnings. Existing Setup offers the Bridge update, repair and
  address change.
- **AND** Setup preserves a selected managed App Server release and its update
  policy for earlier, matching and later versions of the tested pin. A legacy
  invocation requesting both updates applies the Bridge update within that
  boundary. Native-only requests preserve the existing selection.
- **AND** Setup can reconcile a recorded native package transaction from an
  earlier release using its verified recovery evidence.

#### Scenario: Discover and download a public Bridge release

- **WHEN** a Bridge with a public GitHub channel checks for an update
- **THEN** it reads `bridge-release.json` from the repository's `bridge-updates`
  branch over HTTPS. If the file is absent during bootstrap, it can read the
  same manifest from GitHub's latest release download URL
- **AND** a valid manifest identifies the exact tag, Setup file name, byte
  length and SHA-256. Bridge downloads from that tag and verifies the bytes
  before using Setup. Discovery and download require no GitHub REST API
  calls or user credential in the public channel.

#### Scenario: Advance the public Bridge update channel

- **WHEN** the delivery workflow publishes a public release with Windows
  Bridge assets
- **THEN** it advances the update file to the verified release manifest after
  the release and its assets are publicly available. A retry preserves the
  same manifest and never replaces an already advertised newer release
- **AND** a release containing only APK or macOS assets leaves the Bridge
  update channel at the latest published Bridge. Private channels continue
  using their existing release discovery and authentication.

#### Scenario: Prepare a Bridge update in the background

- **WHEN** an installed Bridge with a configured release channel starts or
  reaches its next scheduled check, even when its window is hidden
- **THEN** Bridge checks for releases and exposes the verified Bridge update.
  With background downloads enabled, it downloads and verifies the available
  Setup once for the exact release and keeps it ready for the selected update
- **AND** an explicit update reuses the verified local package and opens Setup
  for confirmation. Incomplete or invalid bytes require a verified download
  before Setup opens.

#### Scenario: Download an update on demand

- **WHEN** the owner turns off background downloads
- **THEN** Bridge saves the choice across restarts and cancels any background
  download. It continues checking availability and downloads a missing Setup
  only when the owner selects an update
- **AND** the option defaults to enabled for profiles without a saved choice.

#### Scenario: Bootstrap a previous installation

- **WHEN** the owner runs the verified Windows Setup from the private release
  and selects Update Bridge on an eligible previous installation
- **THEN** Setup applies the same guarded update and the resulting Bridge exposes
  the update action for future releases

#### Scenario: Update cannot be applied safely

- **WHEN** the download fails verification, the installed owner changes, or
  affected execution continuity cannot be established
- **THEN** the current installation remains available and the owner sees an actionable result
- **AND** a failure after switching recovers the previous binaries against current state

### Requirement: Per-user shared Desktop and Bridge setup

Setup SHALL install Bridge and its server for the signed-in user and register
**Codex Mobile Bridge** in their Windows Start menu. Bridge startup SHALL use
the current-user supervisor. The Bridge window and tray SHALL launch Desktop
in shared mode.

#### Scenario: First installation on another PC

- **WHEN** the user runs Setup with the required .NET runtimes, the registered
  Codex Desktop package and a free port
- **THEN** Setup initializes an independent Bridge profile and reads back
  the Start menu shortcut, exact logon registration and live Bridge supervision.
- **AND** Setup preserves an existing managed App Server selection. When the
  package is missing, the first installation can offer to install the exact
  verified pin after confirmation.

#### Scenario: Open Bridge from the Windows Start menu

- **WHEN** the user selects **Codex Mobile Bridge** from the Windows Start menu
- **THEN** the shortcut opens the installed Bridge window and brings an
  already-running Bridge to the foreground. An equipped installation launches
  through the current-user supervisor when applicable
- **AND** the Desktop action at the top reflects the current Desktop state.

#### Scenario: Open and resize the Bridge overview

- **WHEN** the installed Bridge opens without a saved placement
- **THEN** it targets a 960 × 640 client area at 96 DPI, scaled to the monitor
  and bounded by its working area. At that size the normal three-phone view
  shows **Phones**, **Connection** and available **Updates** together without
  manual enlargement in English and Russian.
- **AND** the header shows Desktop mode, Bridge readiness and the saved phone
  HTTPS address separately. **Connection** contains the local address,
  **Restart Bridge**, port editing and separate Windows sign-in switches for
  Bridge and shared Desktop.
- **AND** a narrow window opens one section at a time, initially **Phones**.
  The window reflows without horizontal scrolling and keeps **Hide to tray**
  and **Quit** accessible.
- **AND** hiding or closing the window keeps Bridge running. Reopening restores
  the last normal bounds and maximized state when available, adjusted for
  changed monitors and DPI.

#### Scenario: Replace Setup's previous shared Desktop shortcuts

- **WHEN** Setup installs, repairs or updates Bridge for the owning Windows user
- **THEN** Setup verifies the Start menu entry and removes its previous shared
  Desktop shortcut from the user's Desktop folder.
- **AND** Setup preserves existing Startup entries, including the shared
  Desktop launcher. A fresh setup registers only Bridge for sign-in. Setup
  preserves a conflicting Start menu shortcut and creates a distinct entry.

#### Scenario: Opt in to shared Desktop at Windows sign-in

- **WHEN** the installed shared Bridge operator opens **Connection**
- **THEN** the Desktop switch shows whether the exact current-user shared
  launcher is registered and allowed by Windows. Bridge displays a Windows
  block or an unverified registration explicitly.
- **AND** selecting the switch creates or removes only the owned launcher
  shortcut with its logon argument. The running Desktop, the stock Desktop
  startup entry and the Bridge sign-in registration are independent.
- **AND** the launcher waits for Bridge at sign-in and leaves an existing
  Desktop running. The header reports the current Desktop mode separately.

#### Scenario: Keep qualified adopted state at its original path

- **WHEN** a qualified existing Windows installation has the explicit boolean
  `adoptedState: true` in its launch descriptor and its state directory matches
  the protected state directory in Bridge settings
- **THEN** repair and upgrade continue using the same canonical, absolute
  `<checkout>\.local\bff` directory and preserve paired devices and existing
  absolute upload and native attachment references
- **AND** a fresh installation always uses the private state directory selected
  by Setup under the managed Windows installation.

#### Scenario: A prerequisite is missing

- **WHEN** the required .NET runtime or Codex Desktop is missing or
  incompatible, or Setup cannot qualify or install the managed App Server
- **THEN** Setup reports the prerequisite for the user to install separately
  and stops before installation and logon registration.

#### Scenario: Repair an existing compatible installation

- **WHEN** the user selects the default repair action for an existing
  compatible Windows Setup profile in the current user's account
- **THEN** Setup validates the installed layout, shared launcher registration,
  and Bridge CLI schema, and uses the installed files to repair the shortcuts
  and verify supervised Bridge startup.
- **AND** an earlier compatible installation can be repaired by a newer Setup
  build while preserving its binaries, saved address, Bridge state, and paired
  devices.

#### Scenario: Reject an unrelated or conflicting Windows installation

- **WHEN** Setup encounters an unknown target, a port owned by another process,
  or a conflicting shortcut
- **THEN** Setup preserves the other owner's resources and refuses an operation
  that requires replacing them.

#### Scenario: Shared Desktop launch fails

- **WHEN** the per-user shared launcher fails during preflight or while
  starting the Desktop process
- **THEN** the launcher reports the failure stage and available system error
  codes without including credentials or private paths. It stores the report
  when it can write the status file.

#### Scenario: Start the registered Windows Desktop in shared mode

- **WHEN** the registered Codex Desktop package declares its qualified App
  Execution Alias and its Desktop process is closed
- **THEN** the shared launcher uses the package-scoped Windows alias, supplies
  the local gateway address through the new process's environment, and reports
  a connection after the gateway observes a new authorized client.

#### Scenario: Start shared Desktop from the installed Bridge window or tray

- **WHEN** the installed Windows Setup profile uses shared observation mode,
  Desktop is closed, and the owner selects **Start in shared mode** in the
  window or **Start ChatGPT Desktop** in the tray
- **THEN** Bridge invokes its installed shared Desktop launcher
- **AND** if the launcher is unavailable, Bridge reports the installation error
  without opening Desktop.

#### Scenario: Switch an ordinary Desktop to shared mode from Bridge

- **WHEN** the installed shared Bridge operator selects **Restart in shared
  mode…** from the header or the Bridge tray, and the registered Desktop is
  running in ordinary mode, even in the background without a visible window
- **THEN** the installed shared launcher verifies its App Server and asks the
  operator to confirm that work in Desktop has finished
- **AND** on confirmation it requests graceful Windows shutdown of the exact
  Desktop process owned by the current user and session
- **AND** it waits for the ordinary package processes to exit before following
  the normal shared launch and connection checks.

#### Scenario: An updated Desktop starts outside the shared launcher

- **GIVEN** the installed Bridge has evidence that the previous shared Desktop
  exited
- **WHEN** a process from a newer Codex Desktop package starts in the same
  Windows session outside that launcher
- **THEN** Bridge offers a Windows notification that opens the overview with
  **Restart in shared mode…** in the header
- **AND** Desktop continues running until the operator explicitly switches it.

#### Scenario: Keep Desktop open when a shared switch is refused

- **WHEN** Desktop already holds the shared launcher lease, its process
  ownership cannot be verified, shared preflight fails, or the operator cancels
- **THEN** the launcher preserves the existing process and reports the reason
- **AND** installed shared launches record their process identity outside the
  replaceable launcher package so an update or rollback preserves it
- **AND** if Windows refuses graceful shutdown or Desktop stays running, the
  launcher reports that the switch did not finish and preserves the running
  process.

#### Scenario: Restart an already shared Desktop

- **WHEN** the owner selects **Restart Desktop…** in the header or tray for a
  verified shared Desktop
- **THEN** only the installed launcher holding that Desktop process handle
  may accept the request from the installed Bridge in the same Windows user
  session. Acceptance permits a confirmation prompt with **No** as the default.
- **AND** after explicit confirmation the launcher verifies the package,
  Bridge, App Server and live shared connection. It checks a stable inventory
  of loaded chats for idle status, empty queues and inactive goals, then
  rechecks the exact Desktop owner before requesting graceful Windows exit.
- **AND** only after verifying exit does the launcher repeat shared preflight,
  start Desktop with a fresh gateway and check its new connection.

#### Scenario: Refuse an unsafe shared Desktop restart

- **WHEN** the owner declines, work is active or queued, or the launcher
  cannot verify activity, ownership, restart support or the connection
- **THEN** it leaves the running Desktop and its gateway in place. A shared
  restart never falls back to the ordinary Desktop switch or a separate start.
- **AND** an independent exit during confirmation cancels the request.
  If Windows refuses or cannot confirm exit, the launcher stops without
  forcing termination or opening another Desktop.

#### Scenario: Connect an untested Windows Desktop version in shared mode

- **WHEN** the installed registered Codex Desktop version differs from the
  tested baseline and Desktop connects through the shared launcher gateway
- **THEN** the launcher reports the connection and retains the version
  mismatch in its diagnostic status without showing a notification about it
- **AND** Setup keeps the tested baseline.

#### Scenario: The shared connection is not confirmed after Desktop starts

- **WHEN** the shared launcher starts Desktop and the connection check times out
- **THEN** the launcher stores the unconfirmed connection status and warns that
  Desktop could not be confirmed as connected, regardless of its version.

#### Scenario: Opt in to the local codex-lb profile without a ChatGPT account

- **WHEN** the Windows owner selects local codex-lb mode and the managed App
  Server confirms the same Windows Codex home, the qualified `codex-lb`
  provider, and an accountless provider response
- **THEN** Bridge uses a source identity bound to the installed profile and
  provider route, and admits only separately paired devices through the
  existing enrollment and authentication flow.
- **AND** it leaves OpenAI credentials unused and unavailable capabilities
  such as ChatGPT quota and dictation disabled. A changed source invalidates
  old command admission. Unknown provider claims fail closed.

### Requirement: Use the APK's trusted HTTPS and pairing flow

Setup SHALL support a loopback listener behind a local HTTPS proxy or an
explicit listener with allowed HTTPS edge peers. Enrollment SHALL use the
existing private Bridge pairing endpoint and expose only a short-lived
one-use code to the user.

#### Scenario: Pair the APK with the new PC

- **WHEN** a trusted HTTPS origin routes the APK to the installed Bridge and
  the Bridge has a ready source
- **THEN** **Phones > Add** in the Bridge window and the **Pair Codex Mobile**
  shortcut open the same dialog. It uses the saved phone HTTPS origin when
  available and validates HTTPS and the API boundary before generating a
  single-use code.
- **AND** the dialog offers the address and code separately and a copyable
  `codexmobile://pair` link containing both. Windows renders the same link as a
  QR code in memory. An address change, expiry or dialog disposal clears the
  preview. The code and link expire after five minutes and must stay private.
- **AND** Android offers **Scan QR code**, **Paste link** and **Manually**.
  Only scanning requests camera access. The scanner accepts the same strictly
  validated invitation as paste and displays only its HTTPS address. A separate
  confirmation is required before connecting. Camera denial leaves both
  alternatives usable. A rejected scan never opens a URL or sends a request.

#### Scenario: The Windows pairing window opens at a scaled display size

- **WHEN** the user opens the pairing window in English or Russian
- **THEN** the window uses the Bridge theme. **Create QR code** is the only
  initial action beside the editable address. It is fully visible at 100%
  and 150% scaling and gets focus when the address is already present.
- **AND** opening the dialog does not issue an invitation. After creation,
  the QR code and remaining time appear. **Connect without a camera** shows
  the link action and a masked one-time code for the same invitation.
- **AND** switching methods covers the manual code again. Address changes,
  expiry and close clear the invitation and prevent copying a stale secret.

#### Scenario: This PC cannot reach its own public address

- **WHEN** DNS or the first TCP connection to the configured phone origin
  fails before receiving a public HTTP response
- **THEN** Bridge may check the same HTTPS host and port through a local
  interface on this PC, with the same certificate validation and API boundary
  checks.
- **AND** the dialog identifies the check as local, and the pairing link
  retains the original HTTPS origin. A public TLS or HTTP failure does not
  use the local check.

#### Scenario: Change the phone address on an existing installation

- **WHEN** the user selects the address change in interactive Setup or supplies
  a new origin with `-NonInteractive -Origin`
- **THEN** Setup saves the new HTTPS origin in the installation descriptor
  used by the pairing dialog, including while Bridge is waiting for Codex.
- **AND** Setup preserves the Bridge process, settings, startup registration,
  and paired devices.

#### Scenario: Open or cancel the address change

- **WHEN** the user reruns Setup interactively for an existing installation
- **THEN** Setup shows the saved address and offers repair as the default
  action and an address change as a separate action.
- **AND** leaving the new address blank preserves the existing installation
  and pairing shortcut.

### Requirement: Manage phone access in Windows Bridge

**Phones** SHALL list active access grants by stored device name and short ID.
The first device opens initially. Users SHALL be able to expand or collapse
each row by mouse or keyboard. One expanded row shows the full copyable ID,
access until revocation and the revoke action.

#### Scenario: Read or refresh phone access

- **WHEN** the user opens the window or refreshes the list
- **THEN** the app reads the current device list from the verified local
  Bridge. While the backend is waiting for Codex, the app can still show
  device access if the private data is readable.
- **AND** a successful empty list and an unavailable list have distinct states.

#### Scenario: Add a phone and see its completed registration

- **WHEN** the user selects **Add** in **Phones**
- **THEN** the app opens the existing enrollment dialog when the source is
  ready and refreshes the device list after the dialog closes. The app also
  offers an explicit refresh for a phone that completes enrollment later.

#### Scenario: Revoke a selected device's access

- **WHEN** the user confirms revocation for the displayed name and exact device ID
- **THEN** the app reports a successful revocation after the verified local
  Bridge acknowledges the exact device ID and the resulting list no longer
  contains it. If the device is already absent, the app reports that state
  without sending a revocation.
- **AND** cancellation leaves access unchanged. If a request cannot be confirmed,
  the app reports it as unconfirmed even when a fresh read omits the device.
  Refreshing the list does not repeat the request.
