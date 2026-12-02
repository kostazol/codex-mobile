# C# diagnostics and readiness — 2026-11-05

The portable server now composes authenticated `GET /v1/diagnostics` with actual
HTTP, RPC/IPC, grouped-history and tail-cache measurements, capabilities and the
existing bounded storage/disk snapshot. Source/account incarnation and device
authority are rechecked after asynchronous observation. Aggregate diagnostics do
not contain RPC payloads, credentials, message content, file paths or operation IDs.
`GET /v1/events` retains the existing explicit 501 `not_supported` foreground-
polling contract; this migration does not introduce a global event stream.

`GET /internal/readiness` keeps the local-admin boundary and independently reads
source identity and metadata-index availability. It distinguishes unavailable or
changed source and corrupt/unreadable indexes. Background failure counters and
connection state are included. HTTP 503, `ready: false` and `migration: incomplete`
remain explicit until complete migration acceptance; a partial healthy probe must
not lift the final cutover gate.

RPC metrics count admitted requests and exactly one matched response per request,
including measured elapsed time. Notifications, unknown reply IDs and duplicate
ACKs cannot inflate that response counter. IPC metrics measure actual framed wire
bytes and the selective parser's retained high-water mark, without keeping private
payloads. Group metrics count actual index builds, source pages, group reads and
cache hits. HTTP metrics count requests, conditional 304 responses and completed
body writes without buffering or disposing the borrowed response stream.
An explicit accounting difference: legacy Fastify counts string/Buffer payloads;
the C# counter also includes streaming bodies. These metrics never establish
message delivery or authorize replay, and introduce no transfer quota.

Readiness callers share an owned probe. Cancelling one HTTP waiter does not cancel
other waiters. Independent review reproduced a missing lifetime: a detached probe
could outlive dependency cleanup. The held-identity regression first failed in
`.local/csharp-diagnostics-readiness-red.log`. Readiness now closes admission,
cancels its own lifetime, joins even an uncooperative admitted read and is drained
before index/source dependencies or the state lease are released. The updated
waiter test checks independence from caller cancellation, not an immutable
`CancellationToken.None`. Repeated static independent review has no remaining
actionable findings in this block; the reviewer did not independently run tests.

The existing storage fixture generator executes real Fastify diagnostics and four
readiness states. The focused run in `.local/csharp-diagnostics-targeted.log`
passes 35 cases, including existing HTTP/attachment/storage/lifetime cases. Diagnostics and readiness
use actual isolated Kestrel sockets in the envelope/failure comparisons. Other
checks cover conditional HTTP/group/cache counters, incremental stream/pipe writes,
revocation/reconnect during held metadata observation, cancelled/shared readiness,
live lease retention, real RPC decoding and a 600-KB IPC frame with less than
4 KB of retained projection. Private index bytes remain unchanged.

Fixture preparation initially inherited Node's `--input-type` into its worker
(`ERR_INPUT_TYPE_NOT_ALLOWED`); a file-based focused runner fixes the harness.
The worker's independently recorded observation instant is replayed through the
C# TimeProvider, retaining timestamp assertions. The synthetic adapter explicitly
provides the optional false `sessionConnect` flag for both serializers. These are
harness details, not claimed product regressions or a loss of source capabilities.

The first complete run (551 passed, two failed) additionally caught an unnecessary
asynchronous hop in disposal of an unused readiness probe. That delayed existing
attachment/storage close admission. Calling the async drain directly retains
synchronous completion for an empty probe while still awaiting admitted work.
Both unchanged old regressions and the held readiness case pass the focused run;
the initial aggregate is retained in `.local/csharp-diagnostics-close-before.log`.

A later aggregate passed 552 cases and exposed an existing fixture publication
race in the speed writer-guard test: the synthetic transport could signal entry
before its returned Task was assigned to `blocker`. A publication barrier now
precedes the test's release/await; final-writer, no-write and connection-preservation
assertions are unchanged. Independent static review confirms that synchronization
fix. See `.local/csharp-diagnostics-writer-fixture-before.log` and the focused
passing `.local/csharp-diagnostics-writer-fixture.log`.

The fresh complete C# result is recorded in
`.local/csharp-diagnostics-full-server.log`: 553 passed, zero failed/skipped,
including all nine new named diagnostic journeys. Reverse legacy state/receipt
readers passed without redispatch. Verification completed on 2026-11-06.
The isolated process check in `.local/csharp-diagnostics-preview.log` passes
graceful exit and private authority on 8790, retaining `migrationReady: false`.
All full
migration manifest statuses remain pending. Native/APK acceptance, current final
security evidence, remaining server/relay/tray work and explicit approved cutover
are still required. Android and dependency scans were not repeated for this
server-only checkpoint; no package dependency or running deployment was changed.
