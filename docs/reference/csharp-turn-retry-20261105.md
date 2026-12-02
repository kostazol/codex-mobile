# C# explicit capacity continuation — 2026-11-05

Status: synthetic legacy/native-adapter/framed-IPC/HTTP acceptance. No real
Desktop profile, model, work chat, phone binding or operational cutover is used.
The complete migration still has 135 pending requirements. Question answers/MCP
consent, ordinary messages, queue, goals and other writes are not completed by
this slice. The candidate remains isolated and cannot pass the cutover gate.

## Ownership and durable admission

Core owns TurnRetry, ITurnRetrySource, captured CommandContext and CommandAdmission.
It reuses the unchanged durable CommandJournal and private SQLite archive. The
intent is exactly `{thread,turnId,kind:"retry_turn"}`; its legacy JSON revision is
the operation ID, and the account epoch plus `:turn-retry` is the shared journal
scope. All paired devices share one intent per failed turn. Accepted/uncertain
receipts are returned before new preparation, including after a newer turn or
host recreation. A second replay check closes concurrent device preparation.

Infrastructure independently verifies writable metadata, the current Desktop
owner, a fresh canonical pending-input snapshot and the latest capacity failure.
It repeats the checks after durable admission. The only owner write is the
audited thread-follower-start-turn with empty input, capacity_retry_manual and
inheritThreadSettings; it neither resends user input nor resumes a session through
raw RPC. Preparation is readonly. Session-only sources retain explicit 501.

The captured device token/scope and source incarnation are checked synchronously
at actual frame admission, together with owner and pending-snapshot guards.
HTTP cancellation cannot cancel admitted work. Native action admission is bounded
at sixteen independently of native RPC slots; shared disposal closes admission
and drains owned work. Host cleanup also awaits journal settlement before lease
release, while attempting every other cleanup.

A frame-admission callback distinguishes proven pre-wire refusal from possible
dispatch. Retry opts into this classification; existing ordinary owner commands
keep their previous semantics. A refused guard, canceled writer wait or unavailable
connection before admission can retry the same intent. Once even a header may be
written, cancellation/lost acknowledgement remains uncertain and cannot redispatch.
The owner coordinator still has no atomic compare-and-set; a foreign client can
change state after final observation. No cross-client atomicity is claimed.

## Evidence and review

The initial HTTP regression failed against the previous candidate with 404.
The unchanged TS adapter supplies 21 preparation/dispatch oracles. The unchanged
Fastify route supplies eleven validation/coercion/operation-ID cases, including
number/boolean/singleton-array inputs and harmless extra-field removal. Duplicate
keys, depth, identifier and the original 8192-byte request boundary stay bounded.

The current aggregate passes 257 C# tests with zero skips, 640 Node tests and
50 OpenSpec items. This includes seventeen new mandatory
named journeys, plus the unchanged bidirectional 280-command/280-fork bridge with
zero redispatch and five known-destination readbacks. Tests exercise real framed
IPC and ASP.NET, success/lost ACK, shared device admission, host recreation,
caller cancellation, source/owner/pending changes, real logout during final native
reads, safe retry by another device, writer-time authority checks, pre-wire
cancellation and post-header uncertainty. A full HTTP-to-native writer test logs
out the real device after the final source read while IPC waits for its writer,
requires zero extra frame headers and then admits the same retry from another
authorized phone. The native bound test blocks sixteen
owners before any pending native RPC and verifies no seventeenth metadata read.

Independent review identified the final device-check gap, pre-wire classification
gap and legacy extra-field mismatch. A later review found cross-chat cache
invalidation. History now clears only the selected chat and retains a bounded
fence for each owned reader/build, including detached builds after caller cancel.
Activity/questions keep unrelated caches and prevent an old worker from
repopulating the selected cache. Tests hold chat A while Retry succeeds in B,
verify both A's in-flight read and cached reuse, and verify B refreshes. These
fixes have behavioral regressions. The first aggregate also exposed delayed
facade shutdown: scheduling DisposeCoreAsync on the pool left admission briefly
open after DisposeAsync returned. Closure now runs synchronously up to its first
await, while all owned drains still share completion. A controlled test holding
the context monitor fails against the former Task.Run implementation
(.local/csharp-turn-retry-closure-before.log, 256 passed / one failed) and requires
immediate source refusal before the facade returns. The old shutdown assertion
was retained unchanged. Final independent read-only review has no actionable
findings; the reviewer did not independently run tests. The isolated process
smoke on 8790 passes private-authority and graceful-exit checks and retains
incomplete readiness. The cutover gate refuses all 135 pending requirements as
expected. Security acceptance requires its separate current source-bound report.
Evidence paths:
.local/csharp-turn-retry-{before,tests,verify,security,smoke,cutover}.log.
Missing/failed reports are not acceptance. Hosted CI uses synthetic peers only.

Next: explicit question answer/MCP consent use cases, retaining exact current
request/turn/choice matching and durable one-time consent. All other migration
requirements, native/APK acceptance and final approval remain in scope.
