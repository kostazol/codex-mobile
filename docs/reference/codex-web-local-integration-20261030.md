# Existing Desktop integration in codex-web

Audit date: 2026-10-30. Scope: upstream and the sibling mobile/PWA fork, read-only.
No reference code was executed or changed; no service, Desktop window, pairing,
session, or queue was changed. This is source evidence and a review of historical
receipts, not a fresh end-to-end acceptance of the Android client.

## Conclusion and correction

The working PWA is an important third integration path. It is neither an
independent message dispatcher nor just a small client of the local named pipe.
It runs Desktop's extracted main-process application on the PC, adapts Electron
IPC/MessagePorts to authenticated browser WebSockets, and retains the native
coordinator and queue actions. That application participates in local Desktop
coordination. The mobile wrapper changes presentation, not queue authority.

The earlier audit of the narrow named-pipe facade was insufficient to evaluate
this complete path. Its limitations remain relevant to a raw RPC adapter, but
they do not prove that ordinary Desktop must be relaunched on a special server.
Remote Control is another route, not a demonstrated prerequisite for our client.
The special-launch candidate remains experimental and is not the default proposal.

The user's observation that this PWA shared the normally launched Desktop queue
is consistent with the traced mechanism and the fork's historical acceptance
notes. Preserve that product behavior when replacing the browser UI with native
Android. A separate mobile queue was not an equivalent replacement.

## Reproducible source boundary

- Upstream: [0xcaff/codex-web](https://github.com/0xcaff/codex-web), inspected main
  commit `2424e8548db3eebeb49eef5057ef750688bb680b` (2026-10-15).
  [Architecture](https://github.com/0xcaff/codex-web/blob/2424e8548db3eebeb49eef5057ef750688bb680b/ARCHITECTURE.md)
  and [main entry](https://github.com/0xcaff/codex-web/blob/2424e8548db3eebeb49eef5057ef750688bb680b/src/server/main.ts)
  describe and implement the extracted-app/shim approach.
- Sibling fork: `../codex-web`, origin `example-owner/codex-web`, HEAD
  `f20d7926761dafcab1bca67b9a4e95b2bfde8294`. The upstream commit above is its ancestor.
  The worktree contains additional changes; HEAD alone does not identify all
  inspected code. Leave that worktree untouched.
- Its prepared Desktop baseline is `26.1021.31345`, CLI `0.164.0-alpha.11.1`,
  per `patches/series.json`. This differs from the installed Desktop pinned in the
  [earlier audit](existing-desktop-remote-queue-20261030.md). Compatibility across
  these versions is not established by reading one bundle.
- Prepared private bundles remain outside this repository and are not copied to
  the native APK or committed as evidence.

Current fork source SHA-256:

| File | SHA-256 |
| --- | --- |
| `src/server/main.ts` | `3f6d68d11c55626ee3bba4b8891eb7e3e0a531533e2e06b4e1291b3775652461` |
| `src/browser/history-follower.ts` | `0cb013488d25100651ba2eb96de11b29c13ced952ec5a065f8ca6d6b7bd59c27` |
| `src/browser/mobile-queue.ts` | `63cd183fde94dad0ef41f0b1b457d07c595589fe7745c0775ceedb122c668ffa` |
| `patches/windows/app-host-queued-messages.patch` | `87703f65edf0d9d5282d542cce51f76364eb0c1bd5685ef7a6d016f07cf7011` |
| `patches/series.json` | `474a70422bb96a3125477933a3942335cf3b8e58ddda903bdb5aee5fa635c3cd9` |

## How it connects without switching or restarting Desktop

1. [Server main](../../../codex-web/src/server/main.ts) registers
   `/__backend/ipc`, handles renderer invokes and transferred MessagePorts, and
   supplies an Electron module shim. Line 953 loads the extracted Desktop main
   entry point. It is a separate host application, not an attachment to another
   process's stdio by PID.
2. `app-host-browser-windows.patch` registers each browser view as an application
   window in that host. `app-host-json-rpc.patch` uses JSON-compatible service
   encoding across the WebSocket. This gives the renderer the broader native
   application services; the raw named-pipe method table is not their whole API.
3. [history-follower.ts](../../../codex-web/src/browser/history-follower.ts)
   discovers an existing local writer for the selected conversation, subscribes
   to it, and waits for a genuine follower snapshot. It retains the selected
   route's interest through component remounts. It does not open or navigate the
   real Desktop window. Failed discovery is not treated as an idle/free writer.
4. [native-history-source.ts](../../../codex-web/src/server/native-history-source.ts)
   observes native `thread-stream-state-changed` and
   `thread-queued-followups-changed` broadcasts on the PC. The source-window
   projection keeps the large original state on the PC and sends requested
   history windows to the phone.

```text
PWA: Desktop-derived renderer + mobile wrapper
                 |
       authenticated WS / MessagePorts
                 |
PC: codex-web Desktop-derived host / native coordinator
                 |
         local peer coordination
                 |
normally launched Desktop / its active session / native queue
```

Internally this uses `owner`/`follower` execution roles. Those are transient
routing and writer-coordination details, not permanent phone/account pairing or
a user requirement to open the chat on PC. A literal ban on all internal owner
discovery excludes this exact PWA mechanism. Do not conceal that distinction or
silently restore legacy production routing: the research corrects an assumption;
it does not change ADR 019's currently selected implementation.

The PWA has its own app host and can handle unowned conversations through native
behavior. Sharing files alone does not synchronize loaded state; the peer
protocol and cache invalidation are essential. The diagram shows the existing
Desktop-owned case, not a claim that every chat always has a Desktop owner.

## The complete queue path

[mobile-queue.ts](../../../codex-web/src/browser/mobile-queue.ts), lines 198-235,
rereads current props and permissions at action time. It calls native
`onEditMessage`, `onDeleteMessage`, `onSendNowMessage`, and `onReorderMessages`.
It retains only selection and transient UI/request state, not a second queue.
The edit path preserves the native draft, attachment, position and Undo lifecycle;
the fork uses `queue-only` for saving a queued edit so an idle queue is not started
accidentally. See [the fork's queue contract](../../../codex-web/docs/queued-messages.md).

The prepared private main bundle `.vite/build/main-BPBEjAxi.js` provides these
locators for future verification, without copying its code:

- Coordinator `lOe`, around 66372: local pending submissions, native server queue
  view, broadcast validation and pending-write reconciliation are separate states.
- `#n`, around 66804: uses native enqueue when applicable; otherwise updates the
  coordinated pending state. An accepted pending submission is not yet proof of
  a persisted queued row.
- `requestFollower`, 68041: sends
  `thread-follower-set-queued-follow-ups-state` to the current writer. The writer's
  `acceptFromFollower`, 67727, participates in the native coordinator lifecycle.
- `wOe`, 71285 onward: native `thread/queue/list`, `add`, `update`, `delete`,
  `reorder`, `start`, notification reload and guarded active Send now behavior.
  Direct server enqueue rejects follower state; peer forwarding is not redundant.
- `loadSubscribedMessages`, 67652, explicitly reloads the server queue.

The decisive local fix is
[app-host-queued-messages.patch](../../../codex-web/patches/windows/app-host-queued-messages.patch):

1. View-only coordinators subscribe to queue broadcasts too.
2. A valid broadcast from the current writer forces reload of an already-loaded
   native queue cache, even if the local pending list just lost its sending row.
3. Source validation, pending-write reconciliation and cleanup remain in place.
   Unopened queues are not eagerly loaded. There is no polling dispatcher.

Therefore copying only `thread/queue/add`, sharing storage, or forwarding a
full-state replacement is not equivalent to the PWA integration. The coordinator,
subscription and invalidation lifecycle must be covered together. Full-state
replacement has no atomic revision condition in the inspected handler; source
availability and successful ordinary interaction do not prove every concurrent
edit/Send now race safe.

The fork records historical real-browser tests on 2026-10-26: Sending became a
normal queued row without navigation, then the row was consumed once; editing,
reordering, saving while paused and deleting were also checked. These receipts
and the user's observed success are stronger than synthetic UI tests alone, but
they are not a fresh physical-phone/installed-Desktop acceptance for this APK.

## Why the PWA can still start slowly

Measured from this fork's prepared `scratch/asar/webview/assets`, not from a new
phone network trace:

| Main module | Decoded bytes | Precompressed Brotli bytes |
| --- | ---: | ---: |
| `app-initial-438d1df57f70.js` | 16,295,712 | 3,314,151 |
| `app-primary-844e405f2b90.js` | 8,116,061 | 1,763,718 |
| `app-shared-955d52676f9c.js` | 8,811,463 | 1,783,941 |
| Total, three modules only | 33,223,236 (31.68 MiB) | 6,861,810 (6.54 MiB) |

The fork already has immutable UI caching, deferred service-worker work,
resumable sockets and last-ten-turn history projection. It does not download
every asset on every open. However a killed PWA still initializes the application,
evaluates its JS and restores authenticated IPC/services/history. Large native
snapshots cost PC-side processing too; ten turns are not a byte-size limit.
See [PWA caching](../../../codex-web/docs/pwa-cache.md) and
[demand loading](../../../codex-web/docs/demand-loading.md).

These are measured asset sizes and traced startup stages, not a timing profile
or proof of one exclusive cause for the user's delays. Diagnose cold, cached,
foreground and network-reconnect cases separately. The opt-in startup diagnostics
in `assets/startup-diagnostics.js` provide a reference measurement approach.

## Native replacement boundary and next proof

The target remains independent Compose UI/resources installed in the APK, local
last-known presentation, and authenticated versioned BFF data/events/attachments.
Do not ship or execute Desktop frontend bundles on the phone. Do not create
another message queue to compensate for a missing upstream integration.

Investigate the proven local peer path before assuming a Remote enrollment or
special Desktop launch is required. There is no ready-made Android REST queue
endpoint in codex-web: its native services/coordinator need an explicit, bounded
adapter or independently implemented equivalent. Its patched main and renderer
also have version dependencies. Reusing that behavior is not a trivial URL change
and is not completed by this audit. No change to the production transport or
the prohibition on loading Desktop frontend bundles is made here.

The first integration proof should use normally launched Desktop and one
dedicated `gpt-6-luna` / `low` session: both-direction queue IDs/order, pending
versus sending versus queued, edit/delete/reorder, attachments, active Send now,
idle consumption, external edits, lost acknowledgements and live refresh without
navigation. Verify ordinary reopen, BFF recovery and unchanged phone pairing.
Keep native UI acceptance and protocol acceptance separate. Recheck the pinned
coordination/queue contracts after Desktop updates.
