# One conversation read-recovery surface — 2026-11-01

The user requests one bottom Retry, optionally a problem count, rather than a
screen full of repeated errors that remain after recovery. Their two APK captures
show the same DNS error in history, activity, questions, queue and composer, plus
an image preview caption. This is an explicit custom placement requirement.

## Evidence and cause

The new actual MobileScreen/Compose test reproduced five Retry nodes for the same
cause on 0.11.29. Private evidence is retained at
.local/conversation-recovery/red-five-retries.txt. Source inspection traces the
individual error surfaces in MainActivity, ChatActivity, ChatQuestions, ChatQueue
and ChatComposer. Their successful reads mostly already clear their own fields;
the UI never deduplicated them, while each observer can stop after three failures.
Retrying a single section cannot establish that every other section recovered.

The original-reference drift read of the required APKPure version URL on
2026-11-01 returned a non-retryable browser error. The pinned original package
1.2026.293 and original-runtime UNKNOWN states remain unchanged; no new original
equivalence or current-upstream version is claimed. This scoped user correction
does not depend on copying an upstream layout or downloading another APK.

## Behavior

The conversation host owns one bounded, localized surface above its editor.
Underlying failed read targets remain distinct for recovery; equal normalized
causes appear once. Different causes have a count and scrollable details, while
the main surface stays compact. Pending recovery retains the last cause and
disables its button. A source success removes only its current error; successful
recovery removes the surface. Nothing is appended to transcript history.

The owning host suppresses duplicate observation banners in its child sections,
including earlier-page/open-group errors and failed image captions. Standalone
components and explicitly opened dialogs retain their contextual feedback.
Source tool exit failures, missing-file provenance, recording recovery, command
uncertainty, question answers and queue mutation consent remain separate stateful
actions. A generic Retry must never become a Send, answer, approval or mutation.

The read-only recovery pass restarts the ordinary observers with their existing
authentication/generation guards and backoff. It preserves the reading window.
It also retries failed explicit earlier pages, visible expanded groups, command
details and images from the current reading projection. Closed body descriptors
and their cached images are excluded. Repeated taps join the same pass; queued
image reads are awaited, and lifecycle/source changes release busy state without
replaying retained commands or discarding the draft.

## Verification inventory

- The named native outage journey covers one cause across observers, one Retry,
  bottom placement, details, distinct count, partial success, retained pending
  surface and automatic removal with the same draft/content.
- The named controller journey exhausts the normal retry loops, verifies no
  further reads, restarts them through the one action, joins repeated taps and
  preserves a remaining queue failure before the final successful retry.
- A second controller journey retains an uncertain command's exact saved bytes
  through recovery/background/reopen and verifies no send/stop dispatch.
- Pure projection checks retain every failed read target while deduplicating the
  visible cause, and exclude closed groups/media from recovery.
- Earlier-page and group retry journeys keep their stable baseline names. Their
  former inline/top retry-position assertions move to the requested footer;
  downward disclosure, source continuity, raw error details and enabled recovery
  stay asserted. The prior quiet-loading checks remain required.
- The signed-upgrade outage journey keeps its entry point, offline state, cached
  ten turns, exact draft and navigation assertions. Its candidate-specific
  visible status check now requires the one enabled bottom Retry; legacy
  instrumentation retains its original status label. The first broad run caught
  that still-old placement assertion before the test was updated.

Final candidate identity, signed-upgrade and exact-source receipts belong in
docs/handoff.md. The running BFF/Desktop and paired physical phone are untouched.

Window-capture diagnostics caught Android's clipboard preview, left by an earlier
copy journey, covering the new surface. Clearing primary clipboard data did not
dismiss that separate system window. The retained hierarchy identified
com.android.systemui:id/clipboard_ui and its enabled dismiss_button. The failed
frame had 9124 light pixels over the 10434-pixel label rectangle while its header
was present (2273 glyph pixels). The capture helper now uses the actual system
dismiss action, waits for that window to disappear, and retains the same bounded
label-pixel checks. It saves coordinates, hierarchy and frames on failure; a
passing retry alone is not treated as the explanation. No product workaround or
longer delivery deadline was introduced for this test-isolation issue.
