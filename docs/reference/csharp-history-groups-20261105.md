# C# native history and lazy groups — 2026-11-05

Status: synthetic Windows adapter/Core/HTTP acceptance, not production or Android
acceptance. All 135 full migration requirements remain pending. Existing servers,
service, proxy, startup and phone pairing were not changed. Native source access
requires explicit opt-in; ordinary candidate smoke remains disconnected.

## Ownership and behavior

Infrastructure NativeHistory reads ten descending turn summaries, reverses them
and optionally merges the newest twenty-item tail. Summary-only Core indexing
does not request that tail. Canonical followups, item replacement, cursors,
UTF-16 values, incomplete-tail fallback and shared attachment retention preserve
the actual legacy adapter. A contradictory tail turn is rejected before retention,
keeping readable summary messages; this corrects the old invalid-turn side effect.
Legacy slicing remains supported when a provider ignores requested item limits.
Sixteen coalesced owned reads, caller-only cancellation and disposal bound work.

Core LazyHistoryIndex consumes projected history/timeline ports. It cannot read
RPC, execute commands or follow child transcripts and has no HTTP/Windows
dependency. Completed turns retain user messages/final output around a closed
work group. Active Desktop views group contiguous tools regardless of outcome,
including singletons, and suppress reasoning rows. Questions/replies and media/
participant boundaries remain distinct. Closed descriptors contain no tool body.
Explicit disclosure reuses the PC index with nested groups and top-only paging.

The index admits 32 readers/builds with two timeline builders, at most 256 source
pages/eight seconds/eight MiB per build, and 64 entries/32 MiB plus 128 metadata
records. Completed/live entries expire after ten minutes/two seconds. A 4.5-second
history deadline returns a readable partial retry descriptor while its bounded
builder continues; retry reuses it. Responses own nested arrays. Envelope clipping
updates both outline and summary message copies. Raw first-page reads have a
cloned, coalesced 32-entry/two-second read-through cache. Active-session background
maintenance/pinning remains pending, including the full old TailCache policy.

Three thin authenticated GET routes compose raw/grouped/desktop history, events
and explicit group pages. Closed query validation precedes source access. Scope/
budget guards, revocation, ETags and conditional304 checks remain active. Timeline/
group capability flags describe the composed candidate modules, not full readiness.

Core SourceSnapshot represents a source incarnation. NativeCodexSource captures
NativeReadScope with its monotonic version. Every index/cache/page check requires
that snapshot to remain current. Same-account reconnect invalidates metadata and
entries too. SourceFence checks the snapshot after the final identity read,
including empty304. Snapshots serialize as empty objects and redact formatting.
Host shutdown closes all index/source/store admission boundaries, awaits every
admitted operation, then releases its state lease, also when cleanup fails.

## Evidence and reviewed corrections

Unchanged TypeScript code supplies 23 native-history cases, 17 pure-group cases
and 15 public LazyHistory case sequences. Comparisons require exact serialized
pages, hashes, group IDs, revisions, cursors, nested hierarchy, 60/512-node pages,
source-call traces, retention paths, cache TTLs, overlap deduplication, readable
fallback and whole-envelope clipping. Production NativeRpc/source composition
also runs through the real ASP.NET host with synthetic native replies. No real
profile, Desktop connection, work chat or model is used.

Independent review identified missing same-account native-generation isolation;
snapshot, populated-cache, late-page and native reconnect regressions close it.
An integrated run failed the unchanged attachment shutdown test: sequential index
drain delayed closing store admission. Concurrent admission closure followed by
all drains fixes the production issue; the old assertion stays mandatory. Exact
oracles also caught grouped TimelinePage field ordering; explicit order retains
both raw and grouped legacy hashes. Clipping preserves shared message identity.

Seven actual AJV cursor vectors and the 23rd native-history case first reproduced
two failures for 4096 astral Unicode characters. Shared Core CursorRules now counts
characters like the legacy schema (valid surrogate pair = one), including the
source nextCursor budget. Whole-response byte and transport request-line limits
are unchanged. This establishes schema/native-adapter parity, not acceptance of
an arbitrarily large percent-encoded HTTP URL. Final read-only independent review
of the index/routes/lifecycle found no remaining actionable findings.

Standalone .local/csharp-history-groups-tests.log contains 227 passing C# tests plus the
bidirectional 280-command/280-fork bridge, zero redispatch and five known-destination
readbacks. New named journeys are mandatory in the aggregate gate. Read current
aggregate/security/smoke/cutover results separately from
.local/csharp-history-groups-{verify,security,smoke,cutover}.log. Missing/failed
receipts are not acceptance. Hosted checks stay synthetic, without real BFF access.
Current aggregate passed 640 Node tests, 227 C# checks and 50 OpenSpec items.
Isolated 8790 smoke passed private authority and graceful exit with migrationReady
false; cutover refused 135 pending requirements. Security remains separately
reported by its current source-bound receipt.

Pending: active observation/pinning, activity/pending-input routes, commands/queue/
goals/forks, maintenance/metadata scaling, actual native/APK journeys, complete
durable/HTTP parity, C# tray packaging and explicit final switch approval.
