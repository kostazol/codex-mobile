# C# Windows host and owned runtime — 2026-11-06

The Windows app now supervises the same published `CodexMobile.Server` executable
as direct console hosting. It contains no BFF business implementation or Node
sidecar. `scripts/server-package.mjs` uses locked restore and separate temporary
obj/bin; the published runtime excludes Node/npm and the synthetic test provider.
This is framework-dependent packaging: Windows Desktop and ASP.NET Core10 runtimes
are required. It is not a signed standalone installer or deployment acceptance.

`desktop-prepare` creates schema2 configuration under
`.local/dotnet-windows-tray`, port8792, with separate private state and release.
It rejects legacy schema1 launchers, existing8787/8789 ports and protected state
overlap. It preflights linked ancestors, realpath aliases and linked files before
ACL/copy/publish/write; the launch descriptor is checked again before replacement.
The existing8787 server,8789 Node tray preview, stopped service, proxy, startup
and permanent phone binding are not changed. Preparing a package does not start it.

## Process and source ownership

The tray starts only its explicit packaged executable with argument-list
configuration, independent state exclusions, native provider/profile and optional
push relay. It never evaluates a shell command. Its readiness probe requires the
C#64-hex private admin token plus matching child PID/port; it ignores ambient HTTP
proxy/cookies/redirects. Missing Codex leaves the same server alive and waiting.

`--hosted` is removed before configuration parsing. Parent stdin EOF requests the
ordinary server shutdown, which closes writer admission and drains existing
Core/source/state ownership before lease removal. Explicit HTTP shutdown works
with the parent input still open. Windows input uses an owned duplicate with
cancellable FileStream reads; it never closes the process-global stdin handle.
The choice follows the [.NET10 Windows synchronous-file cancellation path](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/IO/RandomAccess.Windows.cs)
and was verified with real isolated Windows processes.

Linux hosted input duplicates fd0 with CLOEXEC, polls readiness before its single
bounded reader and uses cancellable50ms waits. It handles EINTR, HUP/error/invalid
events, keeps SafeHandle lifetime across poll/read and never changes the original
open-file-description flags. This branch is compiled and statically reviewed;
Linux runtime/service acceptance was not performed locally.

Supervisor recovery retains the existing bounded backoff and generation guards.
Dispose closes public and automatic recovery admission synchronously, then joins
every retained generation's probes before their shared client is disposed. A
probe that ignores cancellation cannot escape that final drain. A forced stop is
limited to the owned child; it never kills a shared daemon/process tree/Desktop.

Native daemon start is explicit opt-in in Infrastructure, disabled by default in
direct server configuration. It ports only the audited legacy `codex-cli 0.166.0`
version check followed by `app-server daemon start`. There is no daemon install,
bootstrap, update, restart or stop. Version rejection/cancellation cannot admit a
later command. A refused start can still reach the existing native proxy, whose
ordinary audited handshake remains mandatory. Each CLI operation has a10s full
deadline,32KiB private output/error budgets and owned pipe/process cleanup.

## Evidence

- `.local/csharp-host-full-checkpoint.log`: mandatory server migration gate passes
  all690 named C# cases and all reverse legacy readers, plus portable/runtime/path
  tests; zero failed or skipped results. This aggregate preceded the final narrow
  supervisor-admission and Linux input corrections.
- `.local/csharp-host-final-targeted.log`: final13 portable host journeys plus
  three actual packaged-process paths pass: stdin stop, private shutdown while
  the parent pipe remains open, and termination of the owned synthetic parent.
  Each path preserves permanent server identity, releases owner/lease records and
  reopens the same state. All source access is disabled in these process cases.
- `.local/csharp-host-daemon.log`:11 cases pass, including actual test-only CLI
  stdout/stderr overflow, cancellation during version/start, the10s deadline,
  exact audited commands and no surviving owned child. The helper is referenced
  only by the test project and is not shipped in the server package.
- `.local/csharp-host-daemon-legacy.log`: both unchanged original managed-start
  and refused-start/proxy journeys pass.
- `.local/csharp-host-paths-before.log` reproduces mutation admission before link
  validation; `.local/csharp-host-paths.log` passes home/releases/descriptor/runtime
  junction sentinel controls, with zero ACL-command admission or state changes.
- `.local/csharp-host-observation-before.log` reproduces Dispose returning before a
  retired observation finishes. The final portable checks retain that held probe
  and separately reject immediate Start/Restart and automatic recovery after close.

Independent static review closed path-preflight, monitor ownership, real-process
coverage and immediate public/automatic close-admission findings, with no remaining
actionable issue in the reviewed hosting delta. The reviewer did not run tests;
review is not Windows UI, real source or Android acceptance. The final prepared
package is rebuilt after the last fence correction (`.local/csharp-tray-prepare.log`).

## Remaining acceptance

Actual Windows tray UI, source-following preview, real closed-Codex activation,
APK remote activation, complete native/APK/security evidence and the compatible
public relay deployment remain separate work. The migration manifest remains
pending and readiness reports incomplete. Production cutover still requires the
user's explicit approval of a concrete preserved-state switch.
