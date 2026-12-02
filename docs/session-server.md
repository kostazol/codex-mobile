# ADR 019 — One session server, independent clients

The latest 2026-10-30 implementation supersedes this document's direct-only
production routing and special-launch gate. See [ADR 020](existing-desktop-queue.md)
for the verified ordinary Desktop peer queue. The direct adapter remains a fallback
for sessions without a Desktop coordinator; its limitations are not a reason to
restart an already-running Desktop.

The user explicitly removed Desktop ownership from the product on 2026-10-30.
This supersedes the owner-command parts of ADRs 003/017 and the old native-queue
gate. Production uses `ServerCodex`; `RealCodex` remains a legacy test adapter.
No command discovers an owner or opens/navigates a Desktop window.

## Protocol and state

`ReadRpc` connects to an installed persistent app-server using its native proxy.
The proxy carries a WebSocket handshake/frames over stdio, not JSONL. Audited
initialize versions are 0.165.0 and 0.166.0. Unknown versions fail closed. The
optional loopback gateway lets another local client use that same server; it
does not store a queue, forward phone credentials or change global configuration.

GET history, activity, catalog, queue and maintenance reads never resume/start.
Opening the settings/permissions menu explicitly calls authenticated
`POST /v1/threads/:id/connect` (empty body). It loads that session with native
`thread/resume`, without submitting a turn. Foreground/history refresh is read-only.
Send/stop/speed/queue mutations also prepare the session on this same server.
There is no mobile RPC passthrough. Source-epoch checks invalidate stale operations
without revoking permanent device pairing.

Idle sends call `turn/start`; active immediate sends call `turn/steer` with the
observed turn ID; stop calls `turn/interrupt` with that ID. Confirmed server
rejections differ from lost acknowledgements. The durable BFF operation journal
does not replay uncertain submissions. `clientUserMessageId` alone is not global
native deduplication. A writer conflict never triggers forced takeover/fallback.

Speed uses the server's settings and actual model catalog. Normal null is read
back as native `default`; it is normalized to null. Partial updates preserve
unrelated mode instructions/permissions. Model/effort changes carry the existing
mode instructions. Readback is required; there is no atomic settings CAS.

The queue is the server queue. An empty idle queue sends immediately and returns
`action: send`; active submissions return `queue` only after native acceptance.
Edit/remove/reorder use per-item native operations and recheck the observed
revision. Send now reserves a durable recovery record, rereads the item, deletes
that exact native ID, then steers/starts. Unknown deletion/delivery remains
uncertain. The native delete reply is only a boolean: an external edit between
the final read and delete is not protected by an atomic payload revision. Do not
claim exactly-once cross-client races are fully solved. Pause and per-item model/
permission snapshots are not supported by this native queue contract: choices
update the session's subsequent-turn settings, not each saved row. Legacy Mobile rows
remain visible only for explicit recovery and are never automatically replayed.

## Deployment boundary and evidence

Current Desktop and old BFF each spawned an independent stdio server. A third
persistent daemon does not share their loaded-thread cache/writer lease. Read-only
inspection and a refused resume of the dedicated old test chat confirmed this.
No work chat was resumed or interrupted. For this direct ServerCodex transport,
both clients need the same running server for shared live queue state without an
additional coordination layer. This is not a universal architectural requirement:
the [local PWA audit](reference/codex-web-local-integration-20261030.md) traces
Desktop's peer coordination and queue-cache invalidation across application hosts.
That established path must be evaluated before requiring a special launch or
Remote enrollment. It is not implemented by the current native adapter.
The current experimental launcher supplies that
endpoint to one Desktop process only; calling it a one-time migration was incorrect.
Launching Desktop later from its ordinary shortcut restores its separate server.
There is no per-chat ownership or account binding in the candidate mobile protocol.

### Ordinary Desktop startup is an unresolved release gate

The user's 2026-10-30 clarification requires ordinary daily Desktop startup, without
remembering a special script. Do not treat their question as approval to restart
Desktop. A process-local launch override is only an experiment, not the deployment.

Read-only inspection of installed Windows Desktop **26.1023.6621.0** found:

- The built-in Local host is a fixed object without a saved WebSocket endpoint
  (`startup-requirements-Cn9_CoZa.js`, `ui`).
- `application-network-startup-DMyt3FBI.js`, `Ss`, reads
  `CODEX_APP_SERVER_WS_URL` or the host's `websocket_url`. `vc.connect` explicitly
  excludes Windows from the automatic local-daemon branch, even when
  `CODEX_APP_SERVER_USE_LOCAL_DAEMON=1`; its default is stdio.
- `main-CP9z2iYn.js`, `J7`/`Lwt`, has distinct remote-control/SSH/WSL/cloud routing.
  A global endpoint override must not be assumed to affect only the local host.

Private formatted evidence is under `.local/shared-queue-20261030/` and
`.local/runtime-repair/`. This is pinned source evidence, not a successful normal
launch test. No persistent supported local-host setting was found in the inspected
paths; that bounded finding is not proof that no integration path exists. Do not
set global environment variables, patch Desktop, replace shortcuts or change
services as an unreviewed workaround.

Before production acceptance, prepare and verify a durable integration that keeps
the normal shortcut usable after closing/reopening Desktop and reboot, handles
server reconnects, and is rechecked after Desktop updates. Verify other host types,
tools, selected-chat restoration, pairing and both directions of queue changes.
Any required one-time setup must be documented separately from daily use. Until
then, shared Desktop queue support remains incomplete and the matched release is
held. Two raw clients or a special-launch experiment do not satisfy this gate.

### Reusing the already-running Desktop server

Also see the [original Android Remote transport trace](reference/existing-desktop-remote-queue-20261030.md).
It reaches a fuller native queue interface through an authenticated relay; the
local IPC constraints below apply to that facade only. A separately authorized
Remote controller is a candidate normal-startup integration, not yet a verified
connection. The special launcher is not established as the only possible path.

The user's next question explicitly asks whether the current Desktop server can
be reused. Keep this path under consideration before requiring a replacement
launch arrangement. Read-only checks on 2026-10-30 found the installed Desktop's
direct app-server child using the default stdio transport, with no listen/WS
argument and no TCP listener. Native `app-server proxy --help` connects to an
existing control socket; it does not attach to an arbitrary stdio process by PID.
The separate managed daemon is not the existing Desktop child.

A live `codex-ipc` named-pipe initialize succeeded and the audit connection was
closed immediately. It issued zero session requests, owner discoveries or queue
mutations; private receipt: `.local/runtime-repair/desktop-existing-handshake.json`.
This proves the Desktop facade is reachable, not that it exposes generic native
app-server RPC. Its pinned `src-tOjGKoT3.js` method table exposes follower commands
for send/steer/stop/settings and queue remove/clear/full-state replacement. The
queue handler `kCe` and `acceptFromFollower` in `main-CP9z2iYn.js` still have the
previously audited replacement/concurrency limitation. No complete per-item
enqueue/list/refresh interface was found there. Generic `mcp-request` forwarding
belongs to the internal Electron view bridge; it is not the named-pipe API.

Thus some existing-process operations are available without a special launch, but
complete shared queue integration is not established. Do not describe this as
either a fully usable existing-server endpoint or proof that such integration is
impossible. No endpoint, source, launch setting, running process or queue was
modified; no live test prompt was sent. The production adapter remains unchanged.

0.166.0 native verification in a dedicated GPT-6 Luna/low session confirmed:
speed priority/default; send and active steer with an actual final reply; two
clients seeing identical native queued IDs; edit/reorder/remove/Send now/stop.
The test session was archived with an empty queue. Private receipts live in
`.local/runtime-repair/adapter-live.json` and `queue-live.json`. These are native
API checks, not a real Desktop reconnect or physical-phone acceptance.

Before cutover: resolve the ordinary-startup gate above, finish candidate/upgrade
checks, privately snapshot persistent state, agree any necessary idle Desktop
reconnect, then verify actual Desktop queue updates and sending in a dedicated chat.
Never stop Desktop during the current work turn or change its selected chat.
Retain refresh credentials, host scope, receipts, queued rows, upload bytes and
signing key. Rollback is the unchanged Desktop shortcut and preserved BFF state.

## Goal and file-link repairs

Android projection version 2 forces a full activity/history read on upgrading an
old decoder snapshot, even if its retained server ETag matches. This repairs goals
and new file descriptors discarded by the old decoder without erasing pairing.

Assistant Markdown file links become server-issued attachment descriptors with
an exact `linkTarget`. Only published destinations within the session workspace
are eligible; plain paths, user markup and fenced/inline code do not grant access.
Protected state and outside-workspace paths are unavailable. The existing binary
endpoint rereads the exact thread/turn/item/attachment; no arbitrary path route is
introduced. Canonical path, no-symlink, size, authorization and source checks apply.
The phone opens actions (Preview file / Copy path), previews bounded UTF-8 text,
and retains the existing read-only external app handoff for other files.

The file-action pattern is inspired by OpenChamber source at commit
`703d98b788756d1ae4721ca30f75b705f6c9e564`,
`packages/ui/src/components/chat/markdown/MarkdownLink.tsx` and
`markdownFileReferences.ts`. It is an independent implementation, not a claim
of exact OpenChamber or original ChatGPT menu equivalence. Revisit this reference
and `original-history-maintenance.md` when changing path/line parsing or actions.
