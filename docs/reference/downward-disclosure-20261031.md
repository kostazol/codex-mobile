# Downward disclosure — 2026-10-31

The user's paired screenshots expose the candidate's preceding-work control after
the content it reveals. The user explicitly requests Desktop-style expansion
below the control. This changes the original-mobile presentation target only for
disclosure direction; it is not a new claim about original ChatGPT gestures.

The original 1.2026.293 reference remains pinned. The required APKPure .com page
was unavailable; its [.net mirror](https://apkpure.net/chatgpt/com.openai.chatgpt/download)
still lists the pinned version. Existing source references `rbk0.l`, `sxk` and
`pkm.b` describe the mobile grouping/action, not acceptance of this Desktop-style
exception. No Desktop bundles or upstream assets are shipped.

Root cause: `conversationRows` inserted the control at `finalIndex`, after the
foldable source events. It now inserts before the first foldable event, keeping
question rows and user boundaries visible and preserving every source event key.
The production screen uses a reverse LazyColumn, so stable-key anchoring alone
retains a lower row and can move the clicked control when content grows below it.
After the rows are recomposed, the toggle retains that control's layout offset with
[`LazyListState.requestScrollToItem`](https://developer.android.com/reference/kotlin/androidx/compose/foundation/lazy/LazyListState#requestScrollToItem(kotlin.Int,kotlin.Int))
for the next remeasure and leaves tail-follow mode. Content boundaries may clamp
scrolling. This changes no server contract, cache projection or execution state.

Regression: `HistoryPresentationTest.disclosureStaysBeforeRevealedWorkAndFinalAnswer`
failed on the previous implementation (167 JVM tests, one failure). The previous
native prototype had asserted the unwanted control-after-tool layout; it now
asserts control -> commentary -> tool. An additional native scenario renders the
actual HistoryScreen with twenty source steps between surrounding turns, measures
the button before/after a real pointer tap, checks first-step geometry below it,
and collapses with the same anchor. Candidate evidence is not original runtime
equivalence. The first native check additionally caught the control leaving the
viewport when a scroll request used the pre-recomposition item provider. Applying
the request after the new rows are composed fixes that pointer/geometry regression.
The six native history scenarios then passed, including a bounded actual-window
glyph check without further input. The saved label band has 3145 foreground pixels
before and after expansion. Reports and synthetic screenshots remain in ignored
artifacts; this is rendering/geometry evidence, not a Desktop pixel-parity score.
