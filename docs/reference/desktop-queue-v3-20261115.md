# Desktop queue method version 3 — 2026-11-15

The owner reported that ordinary message submission immediately displayed the
queue's unknown-delivery review card after the read-timeout repair. Read-only
inspection of the reported chat found current running Desktop activity, an
available composer and a complete empty native queue. Those reads took tens of
milliseconds. This was a write-protocol compatibility failure, separate from the
[earlier stream 13 observation correction](desktop-stream-13-20261115.md).

## Reproduction and actual boundary

Dedicated projectless Desktop chats used an advertised Luna model with low
reasoning and harmless marker prompts. No work-chat message was sent or replayed.
The running Desktop was not restarted or navigated, and no frontend bundle was
inspected. Temporary diagnostic phone bindings were revoked and permanent pairing
was checked after readback.

| Queued-state method request | Observed result |
| --- | --- |
| Version 1, current owner target | Broker `no-client-found` in about 1 ms |
| Version 2, current owner target | Same broker refusal |
| Version 1, untargeted | Same broker refusal |
| Version 3, full native-shaped synthetic row | Success with `ok: true` in 14 ms; one synthetic prompt/reply consumed |
| Version 3, existing minimal server row | Success with `ok: true` in 11 ms; one synthetic prompt/reply consumed |

The refusal envelope contained exactly `type`, `requestId`, `resultType` and
`error`, with no `method`. The previous framed client's mutation guard treated
that missing method as an unknown acknowledgement. The journal therefore retained
an uncertain command even though the broker had not found a handler to accept it.

The current method is still
`thread-follower-set-queued-follow-ups-state`; its supported version is **3** for
the observed stream 13 owner. Both successful checks used that Desktop owner and
the same queue payload contract. No direct native fallback, client-type spoofing,
timeout increase or automatic version retry is required for the correction.

Private metadata-only evidence is retained under `.local/queue-regression`:
`raw-owner-wire-result.json`, `raw-owner-wire-v2-result.json`,
`raw-owner-wire-broadcast-result.json`, `raw-owner-wire-full-first-v3-result.json`,
`raw-owner-wire-minimal-first-v3-result.json`, `v3-first-consumption.json` and
`v3-minimal-consumption.json`. Full and minimal payload probes have separate
operation identities. Acknowledgement and actual model consumption are distinct
observations; neither is physical-phone acceptance.

## Correction and refusal semantics

The server selects the queue method from the current admitted owner's status
stream: stream 13 uses version 3, and the existing audited stream 11 path retains
version 1. Selection happens before dispatch and remains bound to the current
owner and connection generation. It does not try another version after sending.
The legacy reference and its existing version 1 assertions remain unchanged.

Known local API refusals before wire admission retain their known outcome.
After possible admission, transport/error/invalid-ack diagnostics use finite
private labels and retain uncertainty. A narrowly recognized raw broker
`no-client-found` reply is a known refusal and maps to the existing HTTP 422
`command_rejected` contract. The current APK understands that refusal and keeps
the editable draft. A new unrecognized 503 code would retain the phone's pending
operation and repeatedly retrieve the same stored refusal, so it is not used as
the public recovery contract.

The raw broker matcher requires the matching request and current connection plus
the complete closed envelope, including unique keys. Recognition cannot rely on
the projected object's field count: selective projection discards unknown fields.
Extra/duplicate fields, lookalike error strings, missing-method success, an owner
error, a mismatched method or lost/partial response remain uncertain. None permits
replay, direct writer takeover or an alternate-version attempt.

An already saved uncertain Android command is unchanged by this server update.
After checking the original result, the existing explicit review action clears
that phone-side intent without sending it again. Routine read recovery and queue
refresh do not silently release that fence.

## Verification state

The framed integration fixture joins a version 13 subscription, current owner
routing, the actual queue command and file-backed pending confirmation. It also
tests known refusal before the first header and finite diagnostics afterward.
That initial red run failed four of five cases; the related focused green run
with existing queue writer checks passed 23 cases. The exact broker-envelope
controls and current-APK refusal correction subsequently passed 45 focused cases,
with none skipped. The version-selection regression separately failed against the
old adapter, which still emitted version 1.

Final focused coverage passed 88 cases, including real production-shaped
owner-settings observations with missing protocol proof and invalidation while
waiting for the writer. Those failures are known 422 refusals only when ownership
still holds; real owner replacement retains its source-change fence.

The selected functional plan passed 689 C# cases, 117 Node cases, and all four
selected native profiles against the C# host. Matching APK compilation evidence
was reused. Security and final source admission were completed separately before
installation.

An isolated native-enabled server on port 8795 accepted two real HTTP enqueues
while the synthetic Desktop task was running. The two POSTs took 326/249 ms;
an exact same-operation retry took 16 ms and returned the original accepted queue
receipt. Readback contained exactly two waiting items in order with original
client identities. Neither appeared as active input before the original task
completed. Desktop then consumed each once in two subsequent turns; the final
queue was empty and Luna/low selections remained unchanged. Temporary preview
pairing was revoked, the preview exited gracefully, and production pairing was
preserved. Queue preview text retained the entire submitted text with ordinary
trailing whitespace; native rows need not advertise model/effort metadata.

Private raw receipts are under `.local/queue-regression`. Initial preview-harness
failures are retained separately: preview readiness intentionally reports
`migration: incomplete`, Windows native metadata can use a local-drive `\\?\`
prefix, and queue-preview rendering can add trailing whitespace. None of these
collector corrections is a production installation/rollback attempt.

Existing ordered-follow-up, rich-input, claim-recovery, revoked-authority,
cancellation and lost-acknowledgement assertions remain intact.

The API, stored credentials, drafts and APK contract remain compatible. The
admitted server update used standing authorization and the
[restart/update algorithm](../pc-server-lifecycle.md), preserving Desktop, pairing,
private state, startup, network settings and rollback packages. No APK/source or
cloud publication is needed for this correction.

## Installed correction

Frozen source `e0c626b7aebcc1bd972e14556f0950ef71dd8e0e` passed the final normal
impact admission and fresh security. Package
`0ab4080f-3c42-4703-82e9-2f22d741699d` was installed on the existing port 8787
on 2026-11-15. Its sealed C# runtime reused the exact already validated candidate
bytes after source/digest/manifest verification. A fresh preview, current-owner
binding, drained state backup and one-use activation preceded acceptance.

Actual public HTTP queue acceptance took 572/275 ms for the two POSTs and 33 ms
for the first operation's exact retry. Each original operation appeared once in
FIFO order; neither was injected before the base task finished. Three distinct
turns completed, with exactly one prompt/reply for each queued message, an empty
final queue and unchanged Luna/low selections. The reported work chat was read
only; mutation acceptance used a dedicated synthetic Desktop chat.

Authenticated public history/activity/questions/queue/composer reads took
75/17/16/40/31 ms. Activity/questions/queue conditional reads returned 304 in
15/14/40 ms. Public health/session/internal-readiness/Push boundaries returned
200/401/404/404. Permanent pairing, state and enabled startup policy were
preserved, and the temporary diagnostic client was revoked. Desktop and the
three confirmed independent executors retained their exact process identities.
The captured native turn remained active after switching. No active Desktop
turn was captured in this final activation; physical-phone recovery is untested.

Two earlier attempts remain retained without relabelling their results. The
first refused preflight while the coordinator's diagnostic child turns were
active and never stopped the Bridge. The second passed real queue acceptance
and execution readback, then rolled back because its broad process capture
included an app-server whose role/parent had not been recorded and which later
disappeared. Its ownership cannot be established from that receipt. The final
transaction classifies actual managed daemon, Desktop executor and Bridge helper
roles before stop, retains parent/creation identities, and refuses unknown roles
during preflight. Diagnostic children finished normally before that check.

Successful source-bound activation, installed HTTP queue/readback, continuity
and server-ready receipts are private under
`.local/queue-regression/server-update-v2`. Earlier consumed plans/locks and
rollback evidence under `server-update` are historical, not retry entry points.
The server-only delivery request is ready. Documentation closeout requires no
runtime action; APK/source publication remains a separate scope.
