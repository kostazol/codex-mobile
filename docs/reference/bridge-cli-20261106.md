# Bridge CLI — 2026-11-06

The user selects CLI for operational automation and keeps the GUI for human use.
`apps/desktop/cli` is a console executable packaged beside the thin Windows app.
It uses the same `BackendSupervisor` and `IBridgeApplication` as the GUI; no BFF
business logic, native session writer or Node runtime is added to the host.
See [commands and exit codes](../windows-tray.md#cli-for-operational-checks).

The local control server binds current-user-only named pipes for the selected
state root, signals readiness before starting its backend and fences mutations
to the observed host incarnation. Frames are closed JSON with an8KiB bound,
four clients and5s read/write deadlines. Only status/start/stop/restart/quit and
Codex status/start are accepted. Native paths, device/admin credentials and
arbitrary process/session commands are absent from the protocol.

The supervisor captures each operation's outcome before releasing its command
semaphore. CLI receipts therefore cannot borrow a later command's state. UUID
replay is bounded to256 entries in the current host; it is not the durable BFF
receipt store. Owned work drains after caller disconnect and before control
disposal. Quit returns the drained result and signals GUI exit once.

Bootstrap activates the fixed sibling Windows executable with hidden background
and controlled-start flags. It uses GUI activation rather than inheriting the
automation caller's standard handles. A concurrent launcher's duplicate exit
does not hide the winning owner. The original mutation/UUID starts the backend
once after control is bound. Normal user/login startup still starts the backend
automatically. Missing launcher/native refusal returns JSON and a nonzero exit,
without dialogs or reflected exception text.

## Verification

- `.local/csharp-bridge-cli-final.log`: all four mandatory Node entry points pass,
  covering20 portable host/control journeys, the actual console CLI, all three
  packaged-server process shutdown paths and linked-path sentinel controls.
- `desktop-cli.test.mjs` publishes independent temporary CLI/peer binaries. It
  verifies JSON/exit codes, missing sibling, start/stop/restart/quit, exact replay,
  changed-action conflict, fake Codex activation and Windows concurrent bootstrap
  with one host/backend and released caller output streams. Linux does not run
  the Windows bootstrap branch; source/native acceptance is not claimed there.
- `.local/csharp-bridge-cli-refusal-before.log` reproduces false startup success.
  `.local/csharp-bridge-cli-missing-before.log` reproduces an unhandled launcher
  error; `.local/csharp-bridge-cli-concurrent-before.log` records inherited-output
  hang. The current CLI test retains these negative/concurrent controls.
- `.local/csharp-bridge-cli-outcome-before.log` reproduces a later host command
  replacing an earlier failure receipt. The held-factory test retains64
  interleavings and verifies original failure/replay after the later Stop.
- `.local/csharp-bridge-cli-live.json` records real8792 source/storage readiness
  after upgrading only the owned candidate from its old no-CLI build.
- `.local/csharp-bridge-cli-lifecycle.json` records real8792 stop/start,
  restart/exact replay and quit/bootstrap through CLI. Permanent server/account
  identity survives; final backend is ready and Codex remains running. Existing
 8787/8789 retain PIDs64748/61740. Proxy, service, login startup and phone binding
  were not changed; no chat/model/approval command or Codex activation was sent.

Independent static review closed the startup-result, concurrent bootstrap,
launcher-error and exact-outcome findings, with no remaining actionable issue in
the reviewed delta. The reviewer did not execute tests. Framework-dependent
packaging, final native/APK/security acceptance, remote activation from APK and
the separately approved production cutover remain distinct.
