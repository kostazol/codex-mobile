# Lazy completed-history adapter — 2026-10-31

The user requests a PC wrapper: local upstream pagination is acceptable, but the
APK should receive group counts and fetch hidden content only after expansion.
This extends the source-traced hierarchy in desktop-history-groups-20261031.md;
it introduces no new Desktop RPC or renderer reuse. Known completed Terminal,
File changes and Web search titles still define action runs. Other activities,
images, failed/running tools, child links and interactive boundaries retain their
existing identity and components. No final answer means no automatic outer fold.

Implementation: services/bff/lazy-history.ts wraps Adapter.history/events and is
used by grouped views in server.ts. HistoryAdapter summaryOnly avoids the eager
newest-event supplement. Native LazyHistoryRows, controller grouped reads and
HistoryGroupControls replace implicit event draining for completed outlines.
The outer span preserves user/question shadows; loading its body restores their
source positions without duplication. Group content digests scope references;
stable keys preserve disclosure state when an outline changes.

Bounds: 256 source pages, 8 MiB source per index, eight-second indexing loop,
two simultaneous builders/32 unique in-flight builds, 64 entries/32 MiB LRU,
ten-minute TTL, 128 metadata entries, 4.5-second history preparation deadline.
Timed-out builders may finish into the bounded cache. Source requests keep their
existing timeouts. Completed history response/root pages fit 128 KiB/60 nodes;
opened bodies aggregate at most 512 nodes in the same byte bound. Large groups
page only when explicitly opened. Native combined reading state stays within
2 MiB, with at most 2000 cached body events. Ref/source changes discard old bodies;
selection/account generations reject late responses. Cached bodies are volatile.

Regression evidence: .local/lazy-history/before.log records the rejected grouped
query before implementation. action-label-before.log records a separate native
failure where an action descriptor selected the previous-messages header; the
row classifier and actual native label assertion correct it. Initial synthetic
native captures and request metrics are in prototype-result.json and
prototype-requests.json. Those captures were inspected (closed/expanded/detail/
image). They are preliminary evidence, not the final candidate's hash.

HTTP tests cover ten PC pages (270 commands) becoming one 10,027-byte closed
response with zero hidden bodies. One aggregate body serves those short commands
on expansion. Larger text pages by bytes with intact order; group cursors cannot
cross scopes/revisions. Index reuse, restart, invalidation, concurrency, unknown
counts, source transitions and mid-read device revocation have separate checks.
Native checks use real authenticated BFF HTTP with synthetic data, actual pointer
taps, three-pixel asynchronous header-anchor tolerance, cached reopen, command
detail and native image preview. No such synthetic result proves pixel parity
with upstream or physical-phone behavior. Final receipts belong in handoff.

The partial-boundary regression in partial-boundary-before.log failed before its
correction: an opened tail page hid a persistent user shadow before the source
row arrived. Missing known boundaries now precede that tail under the opened
group; once older rows arrive they replace the shadows with the same source key.
The first full upgrade run was deliberately interrupted for this correction and
is preserved as ui-interrupted-for-partial-boundary, never as passing evidence.

Final delivery: 0.11.18/code31, tag 130a80e4b0021a1fe2445b2850a300ba6604d422.
308 backend/tooling checks, 211 JVM tests, 25 strict OpenSpec items and lint passed
(zero errors/fourteen existing warnings). Both the advertised grouped-protocol
signed upgrade and complete legacy signed upgrade passed against the same APK:
1618581b4987741672f9a7dc0abae7d3aa8aa07fb11280c16c905f93e45bb8bf.
The final grouped test waits for actual window glyphs before saving its disclosure
frames; these were inspected. Full cold start 2109 ms, scoped 2190 ms, no launcher
ANR recovery. Real Desktop/production deployment checks passed without restarting
or navigating Desktop and preserved the phone, queue and uploads. Downloaded
release bytes and checksum match. See handoff for private receipt paths and the
separate Linux CI limitations; physical-phone equivalence remains unconfirmed.
