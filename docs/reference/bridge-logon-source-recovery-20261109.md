# Source recovery after Windows sign-in, 2026-11-09

## Incident

After a new Windows sign-in, the resident Bridge and C# server were running in
session 8. The existing Desktop was also running there, but readiness reported
`source=unavailable`, `storage=ready` and `codex_unavailable`. The system boot time
was unchanged. Windows also retained an older session 1 in `Down` state.

The configured audited CLI returned connection refused for the local daemon
control socket. An explicit idempotent daemon start from the active user context
restored source readiness in the existing server. Its native reconnect loop
recovered without another backend start. The configured CLI remained 0.166.0 and
the existing selected daemon was 0.167.0. Version admission stays exact.

## Reproduction

Owned diagnostic tasks started the same small executable and attempted read-only
native version queries. Ordinary `Run`, automatic time triggers, the unified task
engine and principal name/SID variants ended before managed entry with
`0xC0000142`. `RunEx` with explicit active session 8 completed the same program and
both native version commands successfully. Desktop Shell activation also worked
in session 8. This isolates a session-dependent task activation failure. The
scheduler's internal token-selection decision and the production native starter's
original private stderr were not retained.
[Windows task session selection](https://learn.microsoft.com/en-us/windows/win32/taskschd/registeredtask-runex)

Desktop availability and the managed daemon transport are separate observations.
The integration retains its existing audited native protocol and Desktop IPC
paths. The official App Server reference describes those client transport
boundaries.
[Codex App Server](https://learn.chatgpt.com/docs/app-server)

## Implementation

`WindowsBridgeStartup` now owns one exact `.lnk` in the current user's Windows
Startup folder. Its target, arguments and working directory bind the fixed
package, supervisor mode and explicit settings. Preview cannot register startup.
Another command in the same scoped shortcut is refused. Registration replaces
the owned shortcut atomically and keeps permanent device data separate.

`WindowsBridgeSupervisor` runs in the signing-in user's Shell context. A
per-session mutex coalesces controllers. It launches the exact sibling Bridge
through the existing desktop Shell broker and binds its process handle and
control incarnation. Unexpected host exit retries after 1, 2, 4, 8, 16 and at
most 30 seconds. A stable host resets the retry delay. Successful Quit ends the
controller. Existing backend Stop and source reconnect behavior remain supported.
The controller never terminates a shared daemon or changes Desktop lifecycle.

The established CLI journey retains command receipts, stale-host rejection,
job-loss controls, preview refusal, exact startup ownership, concurrent bootstrap,
crash recovery and a complete quiet interval after successful Quit. Its task
policy assertions are replaced by exact Startup shortcut/current-session and
single-controller assertions because the task-based mechanism failed the owner's
actual sign-in scenario. No accepted named journey is removed.

## Activation

Freeze source and run the selected impact plan against the prior accepted commit
`5e9e4b4`. Exercise the exact native package on an isolated state and port, then
drain the verified production owner and record an offline snapshot. Disable the
old package's exact tasks with its own CLI. Register the replacement shortcut and
bootstrap its controller against current state. Retain the former package for
rollback against current state. The paired phone keys and existing relay remain
part of the guarded handoff contract.

The actual Windows sign-in reported by the owner reproduced the old failure.
New validation exercises Shell/shortcut activation in that live session without
signing out the user's active work. Private diagnostics and receipts live under
`.local/source-logon-repair-20261109`.
