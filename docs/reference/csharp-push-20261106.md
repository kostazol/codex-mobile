# C# BFF push bridge and observer — 2026-11-06

The portable runtime now composes the existing five authenticated push routes,
permanent PC signing identity, phone enrollment proof, encrypted durable outbox
and independent background observer. The public relay implementation is recorded
separately in [relay evidence](csharp-push-relay-20261106.md). All final manifest
statuses remain pending; this checkpoint does not authorize a deployment switch.

## Registration and delivery

`Core/Push/PushBridge` retains `push-v1.json` version 1, the exact configured relay
string, PKCS8 signing key, phone cipher keys, pending proofs, seen IDs and encrypted
rows. Unknown private fields/UTF-16 survive save/reopen. A source-account change
clears only the pending outbox; it never rotates PC identity or phone pairing.
The source boundary advertises push only when configured. The default isolated
server does not create a push file or contact a relay.

Duplicate registration preserves a delivered pending proof across restart. A new
cipher key replaces its pending proof and removes stale encrypted rows. Re-enroll
waits for the previous revoke. Late invalid-token receipts cannot deactivate a
replacement registration; device revocation during source verification prevents
dispatch. Stale challenge rejection remains inactive and permits a later proof.
Public status uses an immutable read snapshot and stays responsive during revoke.

The outbox saves before starting a relay request. Retries keep original ciphertext,
chat title and observation time; accepted/uncertain receipts remove only that row.
Uncertain delivery remains a visible status, without replaying a relay attempt.
Existing capacity, dedupe, TTL and backoff rules are unchanged. AES-GCM retains
the original AAD and single-line 240-UTF8-byte title inside the ciphertext. The
relay/Google cannot read chat identification or transcript text.

`HttpPushRelayClient` owns a fixed HTTPS-origin endpoint, no cookies/redirects,
25-second complete-response deadline and 4-KiB streamed response cap. HTTP routes
retain Fastify's 8-KiB body boundary, coercion, phone isolation, exact closed-body
errors and explicit unconfigured behavior. Nonempty root arrays fail at the same
prevalidation boundary as the original; empty arrays remain schema errors.

Shutdown closes outbound admission before another held save/source check can
start HTTP. Already admitted operations drain before the signing key is disposed.
Normal `server_closing` refusals settle without failing shutdown; real owned
worker/storage faults remain observable.

## Independent observation

`PushWorker` uses the standard hosted five-second loop. Its own
`DesktopPushSubscriptions` owns a separate native IPC client and interests;
foreground history eviction/unwatch cannot remove those subscriptions. Native
following is read-only and retains the existing projected status fields, not
hidden transcript bodies. A source incarnation change replaces its subscription;
source/generation/ownership guards reject late observations. Owner ABA is fenced
by the captured ownership version, without invalidating ordinary status patches.

Completion needs an observed in-progress-to-completed transition, five seconds
of settling, current idle native state and a fresh complete native/Desktop queue.
Any native, handoff, paused or recovery row suppresses it. Optional `legacyItems`
is preserved through the typed queue boundary; nonempty arrays suppress completion,
malformed/null evidence does not imply an empty queue. Missing stays absent in
ordinary API JSON. Transient unknown queue reads may retry the same candidate for
30 seconds; a new turn, owner loss, account change or disconnect invalidates it.
Catalog `queued` hints cannot override this authoritative proof.

Ordinary unanswered questions notify only after a baseline; MCP confirmations
retain the IPC request-transition path and are not duplicated by polling. An
unrelated question-read failure cannot hide a separately verified completion.
Observer stop closes native following and joins held reads/input persistence
before source disposal and lease release. Native callbacks/authority checks do
not acquire the observer's gate in reverse native-client lock order.

## Evidence and remaining acceptance

`scripts/server-push-fixtures.mjs` executes actual TypeScript implementations with
synthetic keys/data, without Firebase, production state or test model messages:

- Eight sealing vectors and five durable bridge traces cover title encoding,
  restart/dedupe, proof/key changes, source change and delivery outcomes.
- Actual Fastify cases cover all five routes, authentication, phones, capability,
  body coercion, root arrays and exact 8192/8193-byte boundaries.
- Ten transition vectors and 17 observer traces cover queue/recovery evidence,
  questions/MCP, runtime idle, pending reads, source changes and loss of following.

Focused bridge 19/19 and observer 30/30 pass in
`.local/csharp-push-bridge-targeted.log` and `.local/csharp-push-observer-targeted.log`.
The unchanged 24 Node BFF/queue push tests pass in `.local/csharp-push-legacy.log`.
The final aggregate passes 679/679 with no failed or skipped case, including all
reverse legacy readers (`.local/csharp-push-wire-full-server.log`). The bridge
reverse reader verifies the same permanent signing identity, original ciphertext
and observation time, one send and zero duplicate sends.
Native cases use the production RPC/IPC/queue projections: independent history
unwatch, owner ABA, account/same-account reconnect, five actual native/Desktop
queue states, and held hosted question read/state lease. They issue no native
mutation. The old bridge reads the C# signing state/ciphertext and sends the
original event once, retaining observation time and refusing a duplicate.

Independent review findings were reproduced before correction:

- `.local/csharp-push-bridge-review-before.log`: body limit and held-save shutdown
  failures; `.local/csharp-push-bridge-array-before.log` also records four array
  prevalidation failures against actual Fastify.
- `.local/csharp-push-observer-review-before.log`: nonempty/malformed legacy queue
  and native owner ABA failures. The remaining question-trace difference there
  was test-only object-key order and was normalized without dropping event fields.

An additional raw `legacyItems` wire case reproduced System.Text.Json rejecting
escaped lone UTF-16 in an old row's key/value (`.local/csharp-push-legacy-wire.log`).
A converter scoped to this parsed opaque field preserves the original valid JSON
with raw-value validation still enabled; ordinary DTO/string serialization is
unchanged. The same test and complete 679-case aggregate pass after the fix
(`.local/csharp-push-legacy-wire-fixed.log`); independent static review reports no
actionable issue in this narrow correction.

The independent reviewer statically closed the corrected findings and reported no
remaining actionable issue in the reviewed delta; it did not run tests. Complete
native/APK/security acceptance, C# Windows packaging, compatible public relay
deployment and the explicitly approved final cutover are still outstanding.
The isolated8790 smoke passes graceful exit and private authority, with
`migrationReady=false` (`.local/csharp-push-preview.log`).
