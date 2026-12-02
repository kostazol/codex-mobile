# Quiet history loading — 2026-11-01

The user reports top-header flashing during normal observation and requests
initial floating connection progress using the existing scroll-to-latest visual
language. Routine packets must be invisible; agent work already has a footer.
This explicitly scoped correction is based on the user's APK capture and request.
Desktop grouping and the existing original-Android reference inventory remain
unchanged; no new original-runtime equivalence is claimed.

## Cause and reproduction

MainActivity's historyBusy branch inserted a headerInset spacer and a two-dp
LinearProgressIndicator. MobileController sets that flag for every refreshHistory
request, including conditional/saved-window polling. The new production Compose
test failed on the old implementation: the history-list top changed from 0 to
258 px. The separate first-connection check failed because there was no floating
indicator. Private evidence: .local/quiet-loading/red-history-tests.txt.

## State matrix

| State | Presentation and retained behavior |
| --- | --- |
| App private-state startup | Circular loading surface; no navigation strip. |
| Selected chat, first history pending, no snapshot | 48-dp circular overlay below the header, localized loading semantics. |
| Readable or saved history, request pending | No technical progress or layout change; content, draft and scroll stay mounted. |
| Empty history response, later poll | No loading surface; an empty page is still a completed initial read. |
| Initial catalog pending | Circular loading overlay in the catalog. |
| Existing catalog polling/paging | Existing rows remain; paging action disabled while in flight, no strip. |
| Running agent | Existing independent footer, regardless of history request busy state. |
| Idle session | No agent or network spinner. |
| Offline/history error | Existing localized status, error and retry remain visible. |
| Explicit top history/group loading | Existing scoped progress/retry stays at its disclosure boundary. |
| Expanded group before/during its initial request | Fixed circular loader in the arrow slot, no temporary Retry row/strip. |
| Group response or cached reopen | New keyed rows fade in over 160 ms below the anchored header; no placement/height animation. |
| Cached group revalidation/earlier page | Body remains present; header spinner and disabled existing paging button keep their layout. |
| Away from tail/new unread tail | Existing floating downward latest action stays available. |

Transport flags, request cadence and controller recovery are unchanged. Only
first-load presentation is inferred from an absent page; saved data is usable
while its existing freshness/error mechanisms revalidate it. The overlay neither
intercepts navigation nor changes list measurement.

## Verification

Named production Compose checks live in HistoryReferenceScenarioTest and the
history.quiet-refresh feature baseline. They toggle all read busy flags three
times around an idle readable chat, compare viewport/message/header/composer
bounds and retain draft text. They separately retain running-agent progress,
check first-load overlay geometry/removal, empty-response revalidation, error
visibility and the same initial-versus-established catalog distinction. Existing
top-paging/downward-disclosure/latest-action journeys remain required. Final
candidate receipts and limitations are recorded in docs/handoff.md.

The follow-up's new disclosure test independently failed on the old group code:
an immediate Load messages retry button appeared while the effect was still
starting. Private evidence: .local/quiet-loading/red-group-tests.txt. It now
asserts the pending spinner belongs to the header, the same header bounds before
and after loading, downward commands, genuine retry and collapse. Existing live
HTTP lazy-history tests still prove closed groups make no body requests, explicit
expansion requests one body and cached reopening does not repeat that request.

The short-conversation fixture also exposed a real scroll-boundary case: after
the body arrived its header moved from 815 to 518 px. Replacing a deferred scroll
request with an immediate one did not fix it and was reverted. Bottom alignment
had supplied free space above the short list; growing the body consumed it and
the oldest-item scroll boundary clamped the requested anchor. Preserve that
already-visible free space as top scroll padding when the disclosure is tapped,
then retain the keyed anchor while the response is pending. The latest action
clears this reading space. No synthetic message or fetched history is added.
The exact geometry assertion and first-command/downward checks remain intact.

Visual review of the broad-run frames caught an additional duplicated initial
indicator: HistoryEarlier also treated every historyBusy as earlier-page loading.
It could therefore flash during latest polling, even after the top strip was
removed. Retain .local/quiet-loading/initial-duplicate.png as the pre-fix frame.
The earlier boundary now exists only after a history response, and its busy state
uses explicit older-page/required-snapshot work. Strengthen the same Compose
journeys to reject the duplicate and poll-driven earlier spinner; add the named
JVM check latestPollingNeverImpersonatesExplicitEarlierLoading. Exact candidate
verification was restarted after this correction.
