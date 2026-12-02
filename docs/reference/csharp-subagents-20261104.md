# C# direct-subagent discovery

This slice ports metadata-only discovery to the C# native source and authenticated
GET /v1/threads/{id}/subagents. It does not establish native Android navigation,
child-history or command acceptance. Production 8787, Node tray preview 8789,
the stopped service, phone binding, proxy and startup remain unchanged. Tests
use synthetic native transports; no real profile, work chat or model is opened.

## Responsibility and behavior

Contracts owns the typed page/child DTOs. Core SubagentQuery validates input and
guards the requested parent, read-only children and response bounds. Infrastructure
SubagentProjection owns native parent/source-kind validation, projection, cursor
encoding and exact legacy revisions. NativeSubagents owns account-aware metadata
acquisition, cache/coalescing and resource lifetime over NativeSourceContext.
The thin endpoint retains phone authentication, closed query validation, ETags,
pre/post source fencing and authorization checks around both 200 and 304.

Native reads use includeTurns=false for the parent and the audited direct-parent
thread/list filter with sourceKinds=[subAgentThreadSpawn], limit=20 and
useStateDbOnly=true. Every child must independently match its explicit parent
and spawn relationship. Fork ancestry, cwd and equal names imply no relationship.
Conflicting primary/fallback parents fail. Discovery never follows children,
reads their transcripts, starts/resumes a session or acquires execution ownership.
The topology helper retains the existing read-only command refusal for later
command use cases; those routes are not implemented by this slice.

Parent/source metadata together fit one MiB; each mobile response fits 64 KiB and
20 children. UTF-8 clipping, nullable nickname/role precedence, duplicate handling,
unknown phases, truncation and source/mobile cursor bounds retain legacy behavior.
First projection uses native runtime phase when an observed phase is unknown.
A cache hit retains the legacy overlay behavior, including a later observed
unknown phase overriding the cached phase. Cache hits recompute revisions but
preserve their original observedAt. Exact serialized pages verify both branches.

Each source version retains at most 32 cached pages for five seconds. Same-key
pending reads coalesce; at most 16 owned workers are admitted across source
versions. Caller cancellation does not cancel another waiter. Account changes
clear namespace caches, reject late old metadata and retain permanent phone
authorization. Shutdown shares completion, cancels and drains owned read tasks;
it never replays a command. Returned arrays/records cannot mutate cached replies.

NativeReadJson now holds shared JSON/hash/cursor/UTF-8/trim semantics. CatalogCodec
delegates those same helpers; the complete previous catalog oracle remains in the
mandatory gate. No feature module depends on another infrastructure feature's
cache or authority. The completed runtime uses no Node for these operations.

## Evidence and limits

The unchanged TS projectSubagents, parentThreadId/isSubagent/refuseSubagent,
decodeSubagentCursor and DesktopCodex.subagents generate 43 projection cases,
seven cursor cases, eleven topology cases and seven complete adapter-page steps.
The latter compare exact pages/revisions/timestamps and six native requests,
including TTL and live-cache phase changes. The TS observation seam throws if
discovery attempts to follow a child; the C# observation seam records no tracks.

HTTP checks use the production native adapter through phone pairing: positive
200/304, closed invalid queries without native reads, no private-field output,
an account switch after the handler before final304 authorization, and unchanged
permanent refresh credentials. Further checks cover cancellation/coalescing,
source-switch races, cache/worker limits, reply copies, failures and recovery,
wrong/oversized parent metadata, ignored native filters, no partial pages,
Core response guards and shared shutdown. All 155 C# checks and the unchanged
bidirectional 280-command/280-fork receipt bridge passed locally, with zero
redispatch and five known-destination readbacks. Independent read-only source and
coverage reviews found no outstanding actionable findings.

Final aggregate/security receipts are separate:
.local/csharp-subagents-verify-final.log and .local/csharp-subagents-security-final.log.
Require their successful completion for this tree. The default candidate remains
native opt-in and migration-incomplete. All manifest requirements retain pending
status until their complete API/state/native acceptance exists. UI navigation,
history/lazy groups, commands/queue/goals, files/dictation, push/relay, tray hosting
and full deployment acceptance remain outside this narrower evidence.
