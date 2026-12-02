# C# recorded dictation checkpoint — 2026-11-06

`POST /v1/dictation` now composes the existing phone authorization/source fence,
Core volatile receipts, production native account acquisition and a dedicated
HTTP transcription client. Audio remains canonical PCM16/mono/16 kHz WAV, bounded
to one existing sixty-second upload part; this does not limit the total Android
recording. The response remains `{operationId,text}`. Transcription has no message,
answer or queue submission path and does not persist audio or text.

Receipts retain the old audio/language hash conflict, five-minute TTL, 64-entry
budget, one active recording per device scope and two globally. Identical callers
share work; cancelling one does not cancel another. The last caller, account/device
invalidation, timeout or shutdown cancels the owned operation. Shutdown closes
admission synchronously and joins even an uncooperative active source before
releasing the source or state lease. Periodic storage housekeeping prunes expired
receipts; logout/revoke/source changes clear the relevant scope.

Infrastructure obtains only the three fixed native credential/routing reads.
`getAuthStatus` stays outside the public read-method allowlist. HTTP routing uses
the existing HTTPS host/region allowlist, workspace requirements and matching JWT
account/expiry, with redirects and cookies disabled. Requests and response reads
remain bounded and cancellable. The same native account fingerprint now binds
the credential batch to the captured source before HTTP dispatch: a temporary
A -> B -> A cannot pass the later A check with B credentials. Token refresh inside
A and unrelated metadata remain permitted.

## Evidence

The existing attachment API fixture generator also runs the unchanged TS
dictation decoder/cache/native transport and Fastify route. It exports 27 audio/
language vectors, 35 native auth/routing/error/text vectors, five cache results
and ten real route envelopes. There is no production state or live transcription
service in this corpus.

`DictationTests` includes real loopback Kestrel with the production native source
and actual synthetic RPC credential replies, the maximum audio part, per-phone
receipt isolation and assertions that no message/steer/resume occurs or private
audio/text/token is persisted. Other checks cover cancellation/coalescing,
explicit retry after failure/timeout, encoded-text and cache budgets, revocation,
account changes and held shutdown, plus three transient-account/token-refresh
cases. The focused runner passes all 12 cases. The unchanged original Node
dictation/native suites pass all 12 tests.

Independent read-only review found and the implementation corrected UUID URN
validation, clipped UTF-16/deep response handling and raw native auth metadata
serialization. The auth metadata regression was reproduced with the old serializer
(`.local/csharp-dictation-auth-before.log`, eight passed/one failed). A subsequent
source-binding concern was independently confirmed and reproduced for a different
workspace and a different user in the same workspace
(`.local/csharp-dictation-binding-before.log`, ten passed/two failed); the token-
refresh positive case already passed. The extracted normal account fingerprint
fix preserves those assertions. Final focused checks pass; the reviewer reports
no remaining actionable findings for this block and did not run tests independently.

The final aggregate passes all 565 cases without skips or failures, including all
12 dictation cases. Unchanged legacy readers reopen 111 queue-claim states for
333 reads with no writes, 126 Core queue states plus 39 shared states for 1929
pages and 30 replays without dispatch, and 280 command/280 branch receipts with
zero redispatch (five known branch destinations repeat readback only). Results
are recorded in `.local/csharp-dictation-full-server.log` and the current TRX.
The isolated process smoke also passes on 8790 with graceful exit, private
authority and `migrationReady=false` (`.local/csharp-dictation-preview.log`).
Mandatory migration checks retain all older journeys and require the new named
dictation cases and all three source-binding/shutdown variants.

This is synthetic/contract/server evidence. Full actual native/APK acceptance,
remaining storage/backup/push/host implementation, current final security evidence
and independent migration review remain open. All 135 parity entries stay pending,
readiness stays incomplete and neither production BFF is switched.
