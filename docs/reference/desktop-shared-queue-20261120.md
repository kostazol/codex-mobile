# Separate Desktop executor and shared queue, 2026-11-20

Windows Desktop `26.1117.3838.0` uses its own stdio app server
(`0.171.0-alpha.13`). The managed app server was `0.171.0`. The old Windows
`codex-ipc` follower endpoint was absent. The
[0.171.0 release](https://github.com/openai/codex/releases/tag/rust-v0.171.0)
and its [proxy refactor](https://github.com/openai/codex/pull/62163) describe the
stdio relay to the app-server Unix socket. A separate local app server still has
its own loaded-session state. The
[remote connections guide](https://learn.chatgpt.com/docs/remote-connections)
describes SSH and paired remote connections.

The Desktop app-tools catalog still exposes `read_thread`. It returned the exact
local chat, latest turn and runtime without selection or a Desktop restart.
The [native queue implementation](https://github.com/openai/codex/blob/rust-v0.171.0/codex-rs/ext/queue/src/service.rs)
persists the queue and wakes a loaded local session. The
[CLI queue contract](https://learn.chatgpt.com/docs/cli/reference#codex-queue)
describes text input with inherited session settings.

Quiet diagnostic `718340ce` verified two direct native queue admissions with
distinct original operation IDs during an active Desktop base turn. The native
queue contained both rows. Desktop finished the base, then answered the two
prompts in separate completed FIFO turns. The queue drained to empty. Native
archive was confirmed and temporary pairing revoked. Receipt and bounded raw
queue evidence are under `.local/desktop-recovery-20261120/live/runs`.
This run did not exercise the candidate HTTP write, acknowledged HTTP retry,
automatic completion publication or a physical phone.

The Bridge correction uses the exact Desktop read only when the native view is
unloaded. An admitted queued submission uses shared native storage and preserves
the existing command journal and delivery fences. Immediate send, stop and live
approval still require a compatible owner command path. The correction rejects
those operations before dispatch. It also rejects explicit settings overrides
instead of silently submitting with different settings.
