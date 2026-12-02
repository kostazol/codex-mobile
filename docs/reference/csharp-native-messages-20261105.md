# C# native messages and ordinary answers — 2026-11-05

This slice ports the common native message engine and composes ordinary question
answers into it. It supersedes the earlier sender-port-only limit in the answer
and composer-foundation notes. General `/messages`, queue/connect commands and
composer/speed HTTP remain pending. No complete migration feature is declared:
all 135 requirements remain pending. Production 8787, tray 8789, the stopped
service, proxy/startup and phone pairing are unchanged. Tests use synthetic native
transports and isolated HTTP hosts; no work chat, real profile or model is used.

## Ownership and compatibility

`NativeMessages` is the common adapter for Desktop-owner and direct-session
submissions and the actual `INativeAnswerSender`. `NativeSourceComposition`
connects it to `NativeQuestionAnswers`, and the source facade owns its shared
shutdown. Consent keeps its separate audited MCP response path.

The engine preserves Desktop truthy versus session nullish model/effort defaults,
plugin mentions and labels, image paths versus regular-file text/mentions, explicit
permission overrides, inherited mode settings and optional first-message naming.
Desktop model changes use the current owner's partial model/effort condition;
private instructions and permission settings are not reconstructed or copied.
Explicit mode changes retain their existing semantics. Direct-session mode copies
preserve unknown private fields and UTF-16 strings/keys. An optional naming failure
cannot convert acknowledged input into a delivery retry.

`NativeSessionConnection` resumes only as explicit command preparation. Read-only
discovery never acquires a session writer. It retains at most 32 private settings
entries, observes bounded settings notifications, and fences cache updates by
native incarnation. An active writer conflict is refused without takeover.
The native idle check/owner model condition is not an atomic remote transaction;
the previously documented final cross-client check-to-dispatch race remains.

The device/source authority captured by Core is checked again at the actual IPC
or RPC writer. Guard failures precede `Dispatching` and any bytes. Proven revoked
or expired-device refusal retains its known journal failure. A possible write
whose acknowledgement is lost remains uncertain and is never automatically
replayed. An ordinary answer uses the same stable client message identity and
exact reply envelope as the legacy adapter.

## Atomic transport and cleanup

Every native JSONL writer, including initialization and native server replies,
shares the same writer and failure retirement. A canceled/failed partial write
closes its transport before releasing that writer. A queued request cannot append
to the unfinished line. Pre-wire cancellation/authorization does not retire an
otherwise healthy connection.

Transport retirement and complete handler drain are separate: a server reply
must not wait for its own handler. Retirement is registered before publishing the
disconnected generation. A shared root disposal joins retired Readers/AccountSync
and handlers even when `current` is null. At most 16 unfinished retired
connections are retained; another connection attempt gets a retryable busy result.
Transport cleanup starts synchronously outside the lifecycle lock and is attempted
even if a cancellation callback throws. Every shutdown caller shares completion.

## Evidence and review

`scripts/server-message-fixtures.mjs` executes unchanged `RealCodex.send` and
`ServerCodex.send`: 61 complete submission/outcome cases, with actual catalog
projection, permission behavior and settings notifications. C# compares exact
native payloads, including inherited private mode fields and rich media, plus
the resulting action/error classification.

Real framed IPC tests verify model conditions, owner start and rich input. Real
HTTP/native tests discover forms through `NativeQuestions`, submit ordinary
answers through Core/the native engine, cancel callers after dispatch and replay
accepted or uncertain receipts without another send. When a native proxy drops,
the final source fence can return 503; after reconnect the same operation returns
its durable uncertain receipt instead of redispatching.

Actual Desktop message-owner tests revoke/logout or expire an awaiting writer:
zero extra headers, precise durable 401 failure and one later explicit response
from an authorized/refreshed second phone. The model-update writer and queued
session RPC writer have independent admission checks as well.

Review regressions remain reproducible:

- `.local/csharp-messages-partial-before.log`: 283 pass / two failures, demonstrating
  released JSONL writer on IO failure and missing retirement on cancellation.
- `.local/csharp-messages-drain-before.log`: the first cleanup rewrite broke two
  existing synchronous-cleanup assertions. They remain unchanged; synchronous
  transport-close admission and shared completion restore them.
- `.local/csharp-messages-cancel-cleanup-before.log`: 290 pass / one failure,
  proving a throwing cancellation callback skipped transport disposal. `finally`
  now guarantees the disposal attempt; the regression requires exactly one.

The standalone gate passes 291 C# cases with zero skips and the unchanged
bidirectional 280-command/280-fork receipt bridge, zero redispatch and five known
destination readbacks. Thirteen new named journeys (including two two-case
theories) are mandatory alongside the entire prior baseline. Independent review
found the transport/cleanup gaps above; final static review has no remaining
actionable findings. The reviewer did not independently run tests. Aggregate,
process smoke, cutover refusal and current source-bound security are separate
reports in `.local/csharp-messages-{tests,verify,smoke,cutover,security}.log`.
The aggregate passes 640 Node tests, 291 C# cases with zero skips and 50 OpenSpec
items. Separate process smoke on 8790 passes private authority and graceful exit
while readiness remains incomplete. Cutover refuses all 135 pending parity
requirements. Final security requires a current receipt bound to this source tree.

The later [composer controls slice](csharp-composer-controls-20261105.md) now
composes public options/speed and explicit session-connect. Next: the full general
message/queue API and durable queue coordination. Goals, forks/create/rename,
transcription, push/relay, maintenance, C# tray/native/APK acceptance and explicit
final switching approval remain required by the complete goal.
