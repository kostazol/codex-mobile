# Shared queue audit

## Current implementation — ordinary Desktop peer, 2026-10-30

The latest implementation/publication request supersedes the earlier cutover
proposals below. Read [ADR 020 and live evidence](existing-desktop-queue.md).
DesktopCodex now uses original coordinator admission, native claims and follower
send/steer, with read-only native queue/history. Actual HTTP, Desktop cache actions,
BFF reconnect and automatic consumption with BFF disconnected passed in a dedicated
Luna/low chat. No Desktop restart or navigation occurred. All direct-server-only
and idle-reconnection proposals below are historical, not current operating steps.
The `shared-transport` launcher described below has been retired from the CLI.

## Previous candidate — server client (superseded)

Latest research correction: the user's working sibling PWA retains the native
Desktop application host/coordinator, local peer routing and queue-cache refresh.
Read the [pinned local-fork audit](reference/codex-web-local-integration-20261030.md).
The narrow IPC audit and two independent direct-server clients do not exhaust
existing-Desktop integration options. Evaluate the PWA path first; Remote Control
and the special launcher are alternatives, not established prerequisites. This
documentation correction does not enable any production routing or queue writes.

The latest user requirement removes owner discovery. `ServerCodex` replaces
`RealCodex` in production startup and exposes the native queue. This supersedes
the old owner-refresh gate below; the legacy adapter stays disabled/unused there.
See [ADR 019](session-server.md) for source names, live 0.166.0 two-client results,
immediate-send semantics, recovery and the remaining non-atomic edit/delete race.
Actual Desktop common-server cache/UI acceptance and production cutover are still
pending. Do not promote native API proof to a Desktop/phone equivalence verdict.

## Earlier investigation (retained evidence)

The original Android Remote route is now traced separately from local IPC in the
[2026-10-30 protocol investigation](reference/existing-desktop-remote-queue-20261030.md).
It exposes full native queue RPC and notifications over an authenticated relay.
Local IPC limitations do not prove that a special Desktop launch is necessary.
Independent controller enrollment and real Desktop integration remain unverified.

The candidate native queue adapter is disabled in `RealCodex`. Native persisted
queue consumption was verified, but synchronization with the Desktop queue view
and owner-side Send now was not established. Existing Mobile queue records remain
separate, paused where previously paused, and are not automatically migrated.

See the [source and live evidence](codex-audit.md#shared-native-queue-investigation-candidate-disabled)
for the exact named-pipe versus trusted MessagePort boundary, cached gate result,
corrected active-turn timing and remaining concurrent manual-send limitation.

## Shared transport investigation, 2026-10-30

The running Windows Desktop has its own stdio app-server; the BFF spawns another.
Their persisted queue storage is shared, but loaded-thread caches and notifications
are not. A separate managed daemon 0.165.0 also exists. Read-only loaded-thread
inspection established that the current work chat is not loaded in that daemon.
Pointing only the BFF at it cannot synchronize the current Desktop.

Installed Desktop 26.1023.6621.0 (internal 26.1023.51421) explicitly supports
`CODEX_APP_SERVER_WS_URL` for a local host. The traced selection is `Ss` in
`application-network-startup-DMyt3FBI.js`, then `J7`/`Lwt` in main. The alternate
`CODEX_APP_SERVER_USE_LOCAL_DAEMON` branch explicitly excludes Windows. Extracted
bundles remain private; no bundle has been patched. The original main bundle hash
is `9a4d60010bcceb6310ef6a357cae924db06df1babe3c4dd91310da2b5f39cf1f`.

Two clients attached through `codex app-server proxy` to the same 0.165.0 daemon
were tested in one disposable, explicitly authorized Luna/low chat. Both resumed
that test chat only. Add returned a native item ID; the second client read the
same ID, deleted it, and both received two `thread/queue/changed` notifications.
A short baseline turn completed. The chat was archived with an empty queue.
This proves common-server delivery, not Desktop UI acceptance.

Two important negative controls:

- Adding to an idle persistent thread automatically starts it. An initial probe
  that requested no explicit turn nevertheless triggered one native turn; it was
  interrupted and the test archived. Never describe that probe as zero execution.
- Native `thread/queue/start` rejects an active turn. Two simultaneous
  `turn/steer` calls with the same `clientUserMessageId` were both accepted and
  produced two user items. That field alone does not supply idempotency. This is
  a raw-RPC result, not a reproduced race in Desktop's guarded Send now handler.
  Its owner cache checks/claim path still need an actual two-client test.

Two earlier ephemeral test threads have no turns or persisted rollouts and remain
loaded until the existing daemon unloads them. No daemon restart was performed
for cleanup. The persistent test is archived; no work chat was resumed or steered.
Private evidence: `.local/shared-queue-20261030/subscribed-clients.json`,
`native-start-active.json`, `native-steer-dedup.json` and `gateway-read.json`.

## Prepared candidate, not enabled

`shared-transport serve` bridges a private capability-protected loopback WebSocket
to the already-running audited daemon's raw proxy. It has no thread lifecycle
logic or queue store. Browser origins, missing capabilities and non-loopback URLs
are rejected. Only per-connection proxy children are stopped on disconnect; the
daemon survives BFF/gateway shutdown. State is private and excluded from Git.
The observer explicitly terminates its own socket on shutdown. A live read probe
exposed an upstream that did not finish a graceful close; a synthetic ignored-close
regression reproduced the leaked connection. This cleanup never terminates the
shared daemon or another client's connection.
The capability and port survive gateway restarts. Do not expose this port through
nginx, publish its endpoint file, or reuse phone pairing credentials for it.

`bff --shared-transport-candidate` opts into this endpoint with the same audited
read allowlist and frame/request budgets. Observation never resumes a thread.
Unknown acknowledgement remains uncertain; there is no automatic command replay.
Normal BFF startup ignores this endpoint and retains its previous stdio transport.
`RealCodex.sharedQueue` remains false even with the candidate transport selected.

The explicit Windows launch helper sets the endpoint for one Desktop process. It
refuses while Desktop is running; it never closes/restarts it, selects a chat,
changes system environment, or patches its installation. A one-time restart needs
the user's separate approval because the original task forbids stopping Desktop.
The helper's running-Desktop refusal was checked with a nonexistent test executable.
Do not infer full Desktop/MCP behavior from the successful observer probe.

An isolated real BFF HTTP probe also passed session, projects, chats, history,
composer, activity and queue reads through this transport. The loaded-thread list
was unchanged; no command or navigation was issued. Its isolated phone credential
was revoked afterwards. The queue correctly still reported `mobile-pc`, because
the capability gate remains off. See private `bff-read.json`. This does not prove
Desktop's post-reconnection tools or queue behavior.

The final read probe exited normally after closing its own WebSocket. The
temporary gateway was then stopped, and only its endpoint/lock files removed;
the stable private configuration remains. Desktop, the existing daemon and the
production BFF stayed running. No listener from this experiment is left active.

### Earlier cutover proposal (superseded by ADR 019)

1. Finish active work; obtain approval for a one-time Desktop reconnection.
2. Start the private gateway with the audited existing daemon; close Desktop only
   at the agreed time, then use the explicit launcher. No navigation argument.
3. Check Desktop login, workspace/tool access and current-thread restoration.
   Confirm its loaded-thread owner and BFF use the same daemon before mutations.
4. On the dedicated Luna/low test chat, prove both directions of add/edit/remove,
   matching IDs/order, live Desktop refresh, reconnect, automatic idle consumption,
   and active Send now including simultaneous Desktop action. Check model/effort,
   retained attachments and unknown acknowledgements. Do not use a work chat.
5. Only then enable the native-queue capability and verify the actual BFF + signed
   Android upgrade. Preserve BFF pairing and legacy journal files; no automatic
   migration or replay of saved/uncertain Mobile entries.
6. If Desktop capabilities or ownership differ, close the candidate at an agreed
   idle point and launch Desktop normally (without the helper). Run the normal
   BFF without `--shared-transport-candidate`. Stop only the gateway/proxy children;
   never stop the managed daemon or erase either queue or phone registration.

The existing 0.10.2 release still uses the separate Mobile-PC queue. A cosmetic
queue change or this transport prototype must not be advertised as the completed
shared-queue implementation.

## Current cutover acceptance and rollback

The 0.11.1 candidate always uses ServerCodex and native queue storage. The optional
gateway changes transport only; it no longer enables an owner-mediated adapter.

**2026-10-30 correction: this checklist is an experimental transport validation,
not an approved production rollout.** The user asked how ordinary daily Desktop
startup would work; they did not approve a restart. The helper sets an endpoint
for one process, so a normal shortcut later restores the separate server. The
earlier description of a one-time transition was inaccurate. First resolve the
[ordinary-startup release gate](session-server.md#ordinary-desktop-startup-is-an-unresolved-release-gate).
No special-launch success alone permits publishing shared Desktop queue support.

1. Finish the verified candidate and retain the installed 0.11.0 APK/BFF build.
   Obtain an agreed idle Desktop reconnection; never stop the current work turn.
2. Snapshot the private BFF state without printing its contents. Preserve phone
   refresh credentials, stable host scope, operation receipts, queue recovery and
   uploads. Point private `sessionServerPath` at the audited 0.166.0 executable.
3. Start `scripts/mobile.ps1 shared-transport serve --codex <audited-executable>`.
   If an older private gateway configuration names another executable, review that
   path migration explicitly while retaining its capability and port. Never expose
   the gateway URL or route it through the phone's HTTPS proxy.
4. Once Desktop has been closed at the agreed idle point, run
   `scripts/mobile.ps1 shared-transport launch-desktop --executable <ChatGPT.exe>`.
   This is a process-local endpoint, no chat selection or global environment edit.
   Start the candidate BFF with its existing state/port and `bff` (native proxy),
   or `bff --shared-transport-candidate` (same daemon via gateway).
5. Verify Desktop workspace/tools/restoration, identical native queue IDs/order
   and live queue refresh in a dedicated GPT-6 Luna/low test chat. Check both
   directions of add/edit/remove and Send now, reconnect, idle consumption,
   model/speed, retained attachments and lost acknowledgements. Then verify the
   phone's unchanged pairing. Publish the matched BFF/APK release only after the
   ordinary-startup gate also passes. A successful
   synthetic Android fixture or two raw RPC clients cannot replace this check.
6. If validation fails, retain both new and old state, return to the saved 0.11.0
   BFF build and normal Desktop launcher at an agreed idle point. Do not merely
   remove the candidate flag: current source still selects ServerCodex. Stop only
   the gateway/proxy children; never erase registration, queues or the daemon.
