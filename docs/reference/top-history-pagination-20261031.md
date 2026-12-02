# Top-only history pagination — 2026-10-31

The user's three candidate captures show summary turns above incomplete event
pages, with Show conversation events / Load earlier events embedded in the middle.
Clicking grows an internal interval rather than the upper reading boundary.

The source offers two independent bounded read cursors: history supplies ten turn
summaries and timeline supplies at most sixty events within 128 KiB per turn.
`olderCursor` is real source continuation, while `truncated` can also indicate a
shortened preview. Neither summaries nor a local preceding-work count establish
that missing events have been loaded. See ADR 011 and the versioned contract.

The native `historySlice` walks backwards from the latest readable turn and
stops at the nearest incomplete event page or unloaded turn. Earlier summaries
stay in the metadata cache, but are not rendered across that gap. A single top
boundary loads the missing events, the next older turn, then older turn metadata.
Before a turn's first event page arrives, only its known source tail is previewed
under the same event key. Rendering its user/final summary together would recreate
an internal gap and insert missing events in the middle when the page arrives.
No bulk prefetch loop, writer acquisition, BFF API or cache projection change is
introduced. History+timeline reads retain the shared 2 MiB admission bound.
If activity exposes a live turn before summary metadata catches up, revalidate
latest metadata before joining it to predecessors; do not invent adjacency.
When the reader is away from the tail, retain the contiguous segment containing
the saved source anchor instead. An unloaded/disjoint new tail must not replace
that segment; the explicit latest action remains reachable even in a short list.
Fully contiguous new pages can join below the existing source keys without moving
the reader. Explicit latest/send changes reading mode before selecting the tail.
Existing keys anchor the reader while older rows are prepended. The selected
Desktop-style downward disclosure remains a distinct local presentation action.
The reverse list explicitly uses bottom alignment so prepending to a short
window consumes empty space above, rather than shifting its existing response.

Actual drag interactions arm a single automatic page request. Reaching the edge,
including fling overflow, consumes that allowance; programmatic restoration and
layout changes do not initiate paging. Explicit button/retry remains available.
Automatic retry stops at an error; the existing source-cursor backoff and request
deduplication remain in force. Read failures do not replace the readable window.

The original reference remains 1.2026.293. The required APKPure .com page was
unavailable; its [.net mirror](https://apkpure.net/chatgpt/com.openai.chatgpt/download)
still listed that version. Prior source traces `lmm`/`ac1` describe asynchronous
aggregate loading, not this exact implementation. This correction implements the
user's explicit paging requirements; complete original gesture/pixel equivalence
remains unconfirmed. Extracted upstream code/assets are not shipped.

Regression before the fix: 169 JVM tests, two failures for inline controls and
showing older turns across an unloaded interval. New checks cover nearest-gap
ordering, source-preserving merges, bounded retry and duplicate requests. Native
checks must exercise the production HistoryScreen, actual edge gesture, explicit
button, visible top progress/retry, preserved source-message coordinates and the
existing history/question/attachment/upgrade scenarios. Keep reports synthetic
and private; a structural or semantic check alone is not visual acceptance.

Final verification passed: 174 JVM tests, Android lint, 288 backend tests and
strict OpenSpec validation. The full signed upgrade from 0.11.9 passed on API 35
x86_64 with production Compose and authenticated BFF HTTP against synthetic data.
Eight history scenarios include top progress/retry geometry, one-page real
gesture loading, stable source coordinates and retaining an anchored old window
when a new incomplete tail arrives. Questions, historical attachments and the
existing queue/composer/push/pairing checks also passed. Private report:
`artifacts/ui/result.json`; final candidate SHA-256:
`145ffdc0c4b94b89fac66ad3b960f070ee3091f393dc5db56d1071e5db00e82d`.
No physical-device or original-runtime equivalence is claimed by these checks.

## Current C# follow-up, 2026-11-10

The Desktop history response carries grouped root outlines for the turns it
admits. A closed group is a loaded span. The top control fills a real root
event or turn-outline gap first, then follows the earlier-turn cursor.

The current Android scenario starts with the real grouped window and scrolls
to its upper edge. The older APK loaded the correct page with stable source
keys, but the button-to-spinner transition shifted a visible message by 73 px.
The loading row now shares the button's 48 dp minimum height.

The offline-built signed pair passed the exact button and real edge gesture
scenario against the isolated C# host on API 35. The button prepended one page
with the same source-message position within 2 px. One gesture loaded one page.
The top-progress/shared-retry and incomplete-new-tail cases also passed. The
upstream data was synthetic. This run measured the current history behavior on
the emulator.
