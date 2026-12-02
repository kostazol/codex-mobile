# C# answer admission and MCP consent — 2026-11-05

Status: synthetic native-adapter/framed-IPC/HTTP acceptance. This ports the answer
use case and exact MCP response transport. Ordinary answer validation/envelope
and its delivery port are compared with the old adapters, but the general native
message pipeline is not yet ported/composed. That work remains required: no
ordinary answer delivery, APK/native acceptance or full migration completion is
claimed from a fake sender. All 135 requirements remain pending. Existing servers,
service, proxy, startup and phone bindings remain unchanged.

## Portable ownership

Contracts adds AnswerRequest. Core QuestionAnswer owns typed validation, ordered
intent construction and the existing device-scoped durable CommandJournal.
QuestionAnswerRules preserves the exact pending-question/turn/answered/canAnswer
validation and explicit user-question-reply envelope. Blank detection follows
ECMAScript whitespace and ordinary answers retain the original 4000 UTF-16-unit
limit. Transport length validation counts Unicode characters as the old schema
does; the ordinary adapter's tighter UTF-16 check remains a separate rule.

The thin authenticated POST questions/respond normalizes only the four existing
fields in input order, with the old scalar/singleton-array coercion and unknown
field removal. Core verifies that this normalized payload matches the typed
request before hashing `{thread,kind:"answer",...body}`. The original UUID or
case-insensitive UUID URN spelling is retained in identity/hash; surrounding
whitespace and braces are rejected. The body is bounded to 32768 bytes and
duplicate keys are refused, consistent with other migrated routes.

NativeQuestionAnswers owns fresh source/writable metadata checks and bounded
native actions. Supported MCP requests are selected by the same projected
content/source/owner hash as GET questions. Exact turn and offered-choice matching
are required. After fresh device/source admission, a final synchronous guard
checks source incarnation, device, owner and pending snapshot at actual IPC frame
admission. Only the audited elicitation response handler receives request ID,
accept/decline, empty/null content and null persistence metadata. No approval is
sent as text, no grant is remembered, and no transcript/raw app-server mutation
is used for this response. Other approval/form types remain outside this narrow
compatibility path, as before.

Acknowledgement plus a fresh same-owner absent-request check confirms completion.
Transport loss or failed/changed readback after dispatch retains uncertainty in
the original operation, so retries cannot redispatch it. This deliberately fixes
the old post-ACK readback-error classification: an unavailable readback was a
retryable source error despite possible delivery; it is now an uncertain outcome.
The existing original coordinator has no atomic compare-and-set; concurrent
native changes after the final observation remain a documented narrow race.

Answer admission is independently bounded at sixteen. Caller cancellation stops
only waiting after durable admission. Native-source/shared disposal closes all
admissions synchronously and drains owned actions; host cleanup keeps the state
lease until both actions and journal settlement finish. Accepted or uncertain
receipts survive host recreation with the same permanent phone registration.
Conversation caches are invalidated only for the affected chat.

## Evidence and limits

The initial route regression reproduced 404 against the previous candidate.
Actual unchanged TypeScript supplies 19 validation/envelope cases, 30 native
answer cases and 15 Fastify body/coercion/hash cases. These include UTF-16 values,
zero/string/fractional request IDs, changed/removed/unsupported prompts, exact
choices, stale source/turn, child refusal, ordinary Desktop/session sender
contracts, retained requests, lost ACK and unreadable post-ACK state.

Framed tests use the production IPC client, subscriptions, adapters, Core journal
and real ASP.NET host. They exercise Allow once/Decline, exact three-field owner
parameters, private argument exclusion, zero transcript/raw RPC writes, durable
accepted/uncertain replay and real logout after final validation while the IPC
writer is blocked. Zero extra frame headers and an authorized second phone's
single explicit response prove the final admission wiring. Cancellation/stop
keeps the lease until consent settles; reopening returns the original uncertain
receipt without redelivery. The limit test holds sixteen owners before pending
native RPC to exclude accidental satisfaction by the RPC slot limit.

Independent review identified a Guid.TryParseExact whitespace mismatch; anchored
ASCII UUID validation and actual Fastify whitespace/URN/braces cases close it.
Additional review reproduced a pre-wire authentication classification error:
revoked/expired-device guards could become unknown even though zero bytes were
sent. .local/csharp-answer-expiry-before.log has 266 passing tests and the failing
real-writer journal assertion. Local 401 refusals now retain their exact known
failure; expired-token coverage asserts access_expired in the durable row, not
only HTTP 401 (the final HTTP fence can mask a wrong journal outcome). Both logout
and expiry variants require zero extra headers and a refreshed/authorized second
phone's single explicit response. Readback failure after ACK stays unknown.

The current standalone and aggregate runs pass 267 C# tests with zero skips and the unchanged
280-command/280-fork bidirectional receipt bridge, zero redispatch and five
known-destination readbacks. Final independent read-only review has no actionable
findings; the reviewer did not independently run tests. The aggregate also passes
640 Node tests and 50 OpenSpec items. Isolated process smoke on8790 verifies
private authority and graceful exit with incomplete readiness; cutover refuses
all135 pending requirements as expected. Security acceptance requires its own
current source-bound receipt. Separate evidence lives in
.local/csharp-answer-{before,tests,verify,security,smoke,cutover}.log.
Missing/failed reports are not acceptance. All new named journeys stay mandatory
alongside previous tests; no accepted assertion or product flag was weakened.
Hosted CI remains synthetic and carries no real BFF/profile/credential access.

Later progress: [native messages and ordinary answers](csharp-native-messages-20261105.md)
now compose the shared sender and close the ordinary-answer transport limit above.
The earlier verification counts remain historical evidence for this slice.

Next at that stage: the general native message/composer/settings pipeline, then compose ordinary
question answer delivery through that same implementation. Queue, goals, branching,
transcription, push/relay, maintenance, tray/native acceptance and final cutover
approval remain required by the full goal.
