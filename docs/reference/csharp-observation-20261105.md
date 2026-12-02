# C# activity and pending-input reads — 2026-11-05

Status: synthetic Windows projection/native-adapter/IPC/HTTP acceptance. This
is the read side only. Explicit answer/MCP consent, capacity retry, goal controls,
queue and other mutations are still unported. Original capability/permission
values are preserved in the candidate pages; their presence is not evidence that
the corresponding write route works. No APK is delivered or phone bound to this
unfinished candidate. All 135 migration requirements remain pending.

## Portable implementation

Contracts adds typed activity, goal observation and pending-question pages. Core
owns the two source ports and bounded read queries, including compact activity.
Infrastructure owns NativeActivity, NativeQuestions, GoalProjection and
QuestionProjection. The ASP.NET host maps only two thin authenticated GET routes.
No feature runs through Node; it remains an unchanged comparison oracle/tool.

Activity reads the latest published turn/items and goal independently. It retains
failure kind, source-supported capacity-retry hint, published progress and direct
child participant metadata. Unknown goal is distinct from a cleared goal. Private
reasoning content and raw tool arguments do not enter the footer. Raw activity
keeps previews; compact activity removes tool bodies while preserving progress,
participants, goal and failure, with the exact legacy revision. Source reads have
the original combined four-MiB budget and bounded 20-item/64-KiB mobile envelope.

Pending questions first resolve the current source/owner. Described empty-form MCP
confirmations have priority over persisted history. Only the audited method,
approval kind, empty schema and bounded human-facing display fields qualify;
verification/field forms and unknown schema keys cannot become simple consent.
IDs bind account, owner, chat and selected request content. No response is sent.

Ordinary Desktop question discovery reads only the active turn: summary plus
30 leading items and, if needed, 20 trailing items. Overlap proves complete receipt
coverage; a gap hides leading forms that might have been answered in its unseen
middle while retaining tail forms with later-receipt coverage. Existing replies,
accepted steering receipts, independent readonly child behavior, clipping and
overflow reasons match the old adapter. Session mode keeps its fresh native scan.
The public Desktop dispatcher falls back to Session for the same two unavailable
owner errors as before; saved metadata and observed Desktop phase are not mixed.

NativeReadCache coalesces owned reads, deep-clones results and applies source
incarnation plus owner/pending guards on hits and returns. Activity/questions admit
16/four workers and cache at most 32 entries for two/five seconds. Caller cancellation
does not cancel another reader. A resolved/replaced pending request invalidates
its guarded cached confirmation immediately. Session questions are not cached.
Source/owner changes reject late pages, and shared disposal drains all owned work.
HTTP preserves closed queries, auth/revocation, ETags and the final source fence.

## Evidence and independent review

The unchanged TypeScript implementation generates 80 pure projection cases,
21 native activity adapter cases and 25 native question cases. Four cases execute
the actual public DesktopCodex dispatcher with unavailable owners and conflicting
saved/observed phases. Each successful activity case also passes through the
unchanged Fastify route; its exact compact JSON is compared to the C# query.

Additional tests connect the real framed Desktop subscription reader, synthetic
NativeRpc and actual ASP.NET host. A live MCP request appears with no persisted
question and without reading history bodies or sending any command. A subsequent
source removal clears its guarded cache. Tests retain exact UTF-16 values, private
argument exclusion, independent question state, conditional304 source changes,
same-account reconnect, caller cancellation, cache eviction and failed-read retry.
No real profile, Desktop, work chat or model is opened.

Initial comparisons reproduced three failures: nested JsonElement revision/byte
serialization rejected unmatched UTF-16, which could silently fall back from a
valid MCP prompt to transcript discovery. Native projections now use the existing
NativeJson/LegacyJson writer, and Core compact hashing retains the same raw units.
All earlier projection/source/journal checks stay mandatory. A fixture's child
field order was corrected to the actual producer's order, and the HTTP fixture
uses the production UTF-16 serializer rather than replacing its input beforehand.

Independent review found an ineffective activity-admission regression: the native
RPC limit could mask a missing module limit. The test now holds sixteen owners
before any RPC, requires rejection of the seventeenth and checks unchanged RPC
count. Shutdown must wait for these deliberately uncancellable owned waits. Its
parallel fixture counters use Interlocked. Final read-only review has no remaining
actionable findings; the reviewer did not independently run the tests.

The first aggregate run also reproduced a pre-existing real-HTTP fixture race:
UseKestrel(0) allowed the application's later explicit URL to make parallel tests
share 17900. Fixtures now use the callback overload with an explicit IPv4 loopback
Listen endpoint on port zero, letting the OS allocate it atomically. A concurrent
two-factory regression checks distinct real ports, both private authorities and
cross-host key rejection. All three old network tests retain their assertions;
global parallelism and production host settings are unchanged. Independent review
of this fixture-only correction has no findings.

This follows [Kestrel endpoint precedence and dynamic binding](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0).
The [factory's port-overload ordering](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Mvc/Mvc.Testing/src/WebApplicationFactory.cs)
explains the collision; the pinned 10.0.14 runtime is verified by the concurrent test.

Standalone evidence: .local/csharp-observation-tests.log has 240 passing C# tests,
the unchanged bidirectional 280-command/280-fork bridge, zero redispatch and five
known-destination readbacks. All thirteen new named journeys are mandatory in the
aggregate gate. The current aggregate passed 640 Node tests, the required 240/240
C# receipt with zero skips and 50 OpenSpec items. Isolated process smoke on 8790
verified private authority, graceful exit and incomplete readiness. The cutover
check refused all 135 pending requirements as expected. Separate evidence lives in
.local/csharp-observation-{verify,security,smoke,cutover}.log; security acceptance
requires its own current source-bound receipt. Missing/failed reports are not
acceptance. Hosted CI stays synthetic without real BFF access or credentials.

Next: explicit answer/MCP consent and retry command use cases with fresh owner
validation and durable journals. Read-only snapshot consistency is not atomic
consent; no existing narrow cross-client race is claimed solved by this slice.
Actual native/APK journeys and the complete migration/cutover audit remain pending.
