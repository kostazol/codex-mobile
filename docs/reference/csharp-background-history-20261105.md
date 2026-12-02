# C# background history — 2026-11-05

The existing `LazyHistoryIndex` now owns the foreground/background tail cache.
It retains the legacy two-second freshness window, 32-entry bound, active/waiting/
queued pinning, ten-minute grace after becoming inactive, inactive LRU eviction,
byte accounting and independent warm-up failures. It never opens lazy group bodies
to maintain first-page history. Native interests are released only through a
source-incarnation-fenced port; a stale same-account reconnect cannot unwatch a
new interest. Session metadata workers also retain the identity of the interest
they started for, so unwatch/re-watch cannot accept an old metadata completion.

`HistoryWorker` uses the normal ASP.NET hosted-service lifecycle. It seeds the
default catalog without a phone, runs one serial two-second loop, refreshes account
identity at ten-second intervals and keeps native shared queues on their original
dispatcher. The non-shared legacy queue retains its existing tick entry point.
Shutdown stops scheduling and drains the seed before source/store cleanup; owned
tail reads drain under the existing state lease even if the polling waiter cancels.
The maintenance-disabled fixture still starts neither seed nor polling.

The existing legacy-history fixture generator now executes seven actual TS
`TailCache` traces covering TTL, active/queued pinning, idle grace, full-cache
admission, inactive eviction/touches and independent oversized read failures.
Nine mandatory named C# tests cover those traces, native unwatch, caller
cancellation, reconnect, hosted polling, seed failure and seed/read shutdown.
The focused history/storage run passed 24 cases with no failed/skipped tests in
`.local/csharp-background-targeted-final.log`.

Independent review reproduced one positive-behavior regression: ordinary LRU
eviction of a pending foreground entry incorrectly raised `source_changed`.
The unchanged TS cache returns that valid page without publishing the evicted
entry. The actual TS pressure fixture and new C# test first failed with that
production error (`.local/csharp-background-lru-red.log`), then passed after
preserving the source/invalidation/close checks and making publication conditional.
Repeated static independent review has no remaining findings in this block; the
reviewer did not independently execute tests or certify the whole migration.

The first full aggregate passed 540 cases and exposed one further ordering
difference: parallel identity checks changed dictionary insertion order, so equal-
time LRU eviction could release a different chat than the legacy stable Map.
That run is retained in `.local/csharp-background-order-full-before.log`.
Controlled unique-id and same-id reordered reads both first failed
(`.local/csharp-background-order-red.log`). Admission captures the touch timestamp
and logical creation order before asynchronous work; old continuations cannot
rewind a newer touch, and eviction retains the legacy equal-time order.

Earlier compile errors were in new test assertions. One focused run lacked the
existing queue-command fixture required by a storage shutdown test; supplying the
unchanged generator's data resolved that harness failure without a product edit.
Those failures are not claimed as production regressions.

The one fresh full C# aggregate after this completed block is recorded in
`.local/csharp-background-full-server.log`: 543 passed, zero failed/skipped.
Unchanged reverse legacy readers also passed 333 queue-claim reads, 1,929 queue
pages and 280 command/280 branch receipts with zero redispatches. The initial
failed aggregate is retained separately; the repeat follows its reproduced fix.
Final static independent re-review of the ordering fix has no actionable findings.
These checks are server evidence, not complete application acceptance. All full migration
manifest statuses remain pending. Public diagnostics/readiness, remaining server
features, real Desktop/APK acceptance, final security evidence and approved cutover
still remain separate work. No production server, proxy, pairing or startup was
changed by this implementation; the earlier user-requested connectivity repair
is recorded separately in the handoff.
