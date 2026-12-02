# Ordinary Desktop shared queue — ADR 020

Current compatibility correction (2026-11-15): an admitted stream 13 owner uses
queued-state method version 3; the stream 11 path below retains version 1.
See [the current correction and HTTP evidence](reference/desktop-queue-v3-20261115.md).
The pinned original protocol and dated research/release procedure below describe
the earlier audit. Current [agent rules](../AGENTS.md) apply, including the ban on
inspecting Desktop frontend bundles and separate publication authorization.

The 0.11.4 follow-up fixes image display context and wrapper previews and adopts
the user's connected-layout exception. See reference/connected-queue-20261030.md.
Its read-only source recheck found Desktop 26.1027.3384.0; the unique image/file
delivery test exercises that already-running host without navigation/restart.

Date: 2026-10-30. Published preview: 0.11.2 / Android code 15.
Server-only title correction follows 0.11.3: the original currentOwner path seeded
`Chat`/timestamp zero even when the session was already tracked. DesktopStatus.track
then replaced real metadata, and active priority rows excluded the native list row
that could have repaired it. Reuse tracked metadata; for an unseen chat read bounded
thread metadata before subscribing, rechecking for concurrent catalog registration.
Regression tests must exercise the real routing/currentOwner/track path; stubbing
currentOwner in queue tests cannot verify catalog correctness. APK/API schema are
unchanged. Existing cached phone titles are corrected by a normal list refresh.

The latest user instruction authorizes implementation, actual Desktop checks and
publication without restarting Desktop or changing its selected chat. This
supersedes ADR 019's direct-server-only routing and special-launch proposal.

## Runtime design

The shipped UI remains Kotlin/Compose. BFF DesktopCodex uses the existing local
native peer socket to find the coordinator of an already-loaded session. It sends
the same narrow follower commands to that coordinator; no window navigation or
frontend bundle is involved. The ordinary Desktop shortcut remains unchanged.
The separately connected native proxy supplies bounded read-only history, catalog
and persisted queue reads. It must never write a Desktop session's queue directly:
that updates shared persistence without updating Desktop's loaded queue cache.

The original host holds both native server rows and pending coordinator rows.
The BFF combines them by client message identity. Pending/sending is displayed as
Sending; only acknowledged waiting entries are Queued. New messages go through
the host's pending-state admission and its own preparation/queue dispatcher.
An idle session with no waiting message is sent immediately. There is no separate
Mobile queue or automatic migration of legacy saved rows.

Edit/reorder claim the original item through Desktop, retain private durable
recovery context, and restage through the host with original neighbor anchors.
An edit gets a new admission UUID: reusing a consumed client UUID was reproduced
as a stuck pending submission. Send now claims once and starts or steers through
the existing coordinator. Native rich input is kept intact. Pending image/file
context is converted only for supported lossless fields; unknown IDE/restored
context remains queued and immediate-send is unavailable before any claim.

The native collaboration-mode snapshot stays bounded and PC-private. Queue
preparation must preserve model, effort and developer instructions; omitting
submissionOptions was reproduced as resetting reasoning. Neither those private
instructions nor opaque recovery objects are added to the mobile API.

No Desktop session coordinator: retain the direct ServerCodex fallback for
server sessions. Writer conflicts fail without lease takeover. Live sharing of
a concurrently active fallback session with a newly opened Desktop is **not
established** by this release; do not infer it from shared saved history. No
fallback is attempted when a discovered coordinator's settings merely fail.

## Pinned original protocol

Installed Windows Desktop package 26.1023.6621.0 / internal 26.1023.51421; audited
private main bundle SHA-256
9a4d60010bcceb6310ef6a357cae924db06df1babe3c4dd91310da2b5f39cf1f.
Native read proxy: 0.166.0. Reference fork remains read-only; see
[the local PWA audit](reference/codex-web-local-integration-20261030.md).

Trace the original main application coordinator, not just Android visuals:
`kCe` follower routing; `acceptFromFollower` pending state admission; `vAe`
preparation; native queue enqueue/remove/restore; `Pke` steer and its receipt.
Pinned methods: owner-discovery v1, stream snapshot v11, set-queued-follow-ups-state
v1, remove-queued-message v1, steer-turn v1, start-turn v2 and settings update v2.
Desktop's follower handler has a five-second internal deadline. A longer BFF wait
does not make an unknown response safe to replay.

## Real evidence, separate from mock UI

Dedicated synthetic test chat only, GPT-6 Luna / low verified from the live catalog.
No work chat was sent to; no Desktop restart, special launcher or navigation.
Private receipts stay under `.local/runtime-repair/`, not in release artifacts.

- `desktop-adapter-live.json`: enqueue three, edit the middle, move the last to
  first, send edited item immediately, remove neighbors; order and low reasoning
  confirmed by the actual host.
- `desktop-http-live.json`: authenticated BFF HTTP, two clients, identical retry,
  external native-follower admission visible on Mobile; BFF item found/claimed in
  Desktop's live queue cache; external removal reflected; BFF restart preserves
  original queue IDs and permanent pairing; mutation retry does not replay.
- `desktop-rich-live.json`: image + text-file context retained in the original
  coordinator; Send now through BFF produces the expected actual assistant reply.
- `desktop-lifecycle-live.json`: two concurrent native claims return one item and
  one null; reconnecting only BFF peer retains the queue; with BFF disconnected,
  Desktop consumes the waiting item and produces the expected reply by itself.

These exercise the running Desktop backend and its live queue, not clicks in its
selected window. Native Android upgrade/UI checks use synthetic fixtures and are
reported separately. Physical-phone visual parity is not claimed.

## Limits and continuing update procedure

The original pending-state admission has no atomic revision predicate. The BFF
serializes its own authenticated chat mutations, rereads complete bounded state,
checks identity/connection/revision and retains recovery receipts. Another Desktop
writer can still append in the final read/write gap. This is not atomic CAS or a
claim of exactly-once cross-client editing. A concurrent native removal was tested;
all possible simultaneous edit/append races were not. Do not hide this limitation.
Native pending/queue state above 20 items or response budgets refuses mutations.
Rich pending reorder waits for native queue admission; opaque context cannot be
edited or manually sent here. Legacy local saved entries require explicit review.

Before each queue release and after an upstream host update:
1. Record Desktop version/hash and actual method/schema versions. Check original
   Android version using the user's APKPure page; use the download endpoint in
   original-composer-maintenance.md when bytes change. Keep signature verification.
2. Trace changed host preparation, queue cache, pending admission, removal and
   send handlers. Never copy frontend bundles into the APK or patch installed apps.
3. Reproduce affected behavior in a regression, including lost acknowledgement,
   old revision, context/effort preservation and bounded status parsing.
4. In a dedicated Luna/low chat repeat both directions, edit/order/remove,
   concurrent claim, rich input, immediate idle send, active Send now, BFF reconnect
   and automatic consumption with BFF disconnected. Never use a work chat.
5. Run verify, android-test and the signed upgrade UI suite. Record separately
   original phone observations, synthetic emulator evidence and live host evidence.
6. Back up private BFF state and the previous build. Replace only BFF; compare
   permanent credential hashes and host scope. Publish the exact verified APK and
   verify its downloaded hash. Desktop restart/reboot and future-version behavior
   need their own evidence, not an invented PASS from this test run.

Upstream check on 2026-10-30: the requested `.com` page could not be opened;
the [APKPure mirror page](https://apkpure.net/chatgpt/com.openai.chatgpt/download)
still listed 1.2026.293. No new package download or new original runtime capture
is claimed. The pinned verified package and native composer reference remain.
