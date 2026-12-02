# Desktop project hooks

These passive diagnostics apply to an independently launched Desktop. The
shared App Server mode reads live activity and asynchronous questions from the
native server. It does not use a hook to infer a pending question, change a
model, interrupt a turn or establish delivery.

Codex Mobile can observe selected lifecycle events through a project
`.codex/hooks.json`. Use the installed PC server executable to print the
definition for review. It does not change any files or grant Desktop trust.
The production settings identify the state directory and packaged server path.

```powershell
& $serverExecutable --codex-hook-definition $stateDirectory $projectRoot
```

Use the absolute working directory of the intended chat as `$projectRoot`.
Review the generated command, merge its handlers into that project's
`.codex/hooks.json` if it already has hooks, then review each definition in
Desktop via **Review hooks** in the composer or **Settings → Hooks**.
Project trust and hook trust are separate. See the
[Codex hook guide](https://learn.chatgpt.com/docs/hooks#review-and-trust-hooks).
The definition points at a specific installed executable. When adopting a new
package for the hook, regenerate the definition and review it again. Keep the
local definition and server state outside version control. The Windows
definition uses the system PowerShell launcher so a path containing spaces
works in both the Windows PowerShell session and the Codex cmd fallback.

The command sends only metadata to the PC loopback administrator endpoint.
It reads the current administrator credential from the protected server state
directory and does not put the credential in arguments or stdout. The Bridge
verifies the exact project's working directory, the live Desktop turn and
source generation. The diagnostic view is bounded to 256 entries for up to five
minutes and is cleared by a server restart. The command fails open if a hook
payload cannot be understood or the local server is unavailable.

The PC-only diagnostic endpoint documents the response
[in the API contract](../contracts/README.md). `PreModelRequest` shows the
model of an observed sampling attempt and its attempt number. The observer
does not update the chat's composer or infer its reasoning setting.
`PermissionRequest` runs before reviewer routing. `PreToolUse` and
`PostToolUse` bracket the blocking question tool, but those timestamps cannot
confirm an actual human wait. The separate Desktop owner needs to expose the
exact current human request before those signals can trigger a new Push.

The [Stop hook](https://learn.chatgpt.com/docs/hooks#stop) can continue a turn
when that turn is about to finish. It cannot wake a running model request or
consume an existing Desktop queue row. Phone submission needs exact active-turn
admission, an operation claim that survives loss of its response, and an
independent continuation receipt correlated with the same request and turn.
The available Desktop owner readbacks have not established that complete path.

## Targeted interruption on Windows Desktop

On 27 November, installed Desktop `26.1120.6357.0` used bundled Codex
`0.171.0-alpha.13.2`. Its live App Tools catalog exposed 61 tools. It had no
same-chat interrupt operation. The Desktop App Server used its parent stdio
connection with no observed TCP listener. Rider owned the `codex-ipc` pipe.
The installed CLI proxy requires a running daemon control endpoint. Daemon
stop affects the entire daemon. [CLI reference](https://learn.chatgpt.com/docs/cli/reference)

Isolated run `native-stop-turn-id-wgtbzf` used the identical bundled binary and
a local synthetic model. A separate server sharing history read the chat as
unloaded and rejected its interrupt. A second client of the owning server
could interrupt the exact active turn. The stale turn ID was rejected, the
later turn stayed active until the exact command, and native history recorded
`interrupted`. A trusted `Interrupt` hook recorded only that exact turn.
[App Server interruption](https://learn.chatgpt.com/docs/app-server#interrupt-a-turn)
· [Pinned turn validation](https://github.com/openai/codex/blob/rust-v0.171.0-alpha.13.2/codex-rs/app-server/src/request_processors/turn_processor.rs#L1463-L1508)

The cooperative inbox test `cooperative-stop-fixture-G9zRAr` verified that a
local flag cannot wake a held model stream. A trusted `PreToolUse` blocked the
next matching shell call, passed the reason to the model as tool feedback and
left the same turn running. The model then finished with `completed`. The same
flag did not affect a newer turn of the same chat. Run
`hook-continuation-evidence-ayPmSB` separately verified that `PreToolUse`
additional context reached the model as developer input. The `Stop` hook ran
at a candidate finish and sent a continuation as model-visible user input.
Native history identified it as `hookPrompt` in the existing turn.
[Pinned stop timing](https://github.com/openai/codex/blob/rust-v0.171.0-alpha.13.2/codex-rs/core/src/session/turn.rs#L800-L846)

A cooperative Mobile action can request completion at the next supported tool
boundary for a trusted project. Scope a request to the exact chat and turn,
expire it, and record hook acknowledgment separately from terminal status.
Only native `interrupted` confirms Stop. A trusted `Interrupt` hook can
report an actual interruption. Model request hooks can report the observed
model and request outcome without changing settings.
