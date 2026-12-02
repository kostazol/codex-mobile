# Queue feedback, 2026-10-30

Historical reference: the user's later 14:10–14:11 comparison explicitly selects
a connected Desktop-style queue instead of these floating pills. See
[the current scoped exception](connected-queue-20261030.md); preserve the original
evidence below, but do not treat the former candidate layout as the current target.

Reference remains the verified ChatGPT Android 1.2026.293 / 2629319 package in
`chatgpt-android.json`. The user's 23:21 original capture supplies Q01 visible-state
evidence: one compact right-aligned pill above the collapsed composer, list glyph,
single-line text and overflow. Their 23:20 candidate capture shows the incorrect
full-width Mobile queue header/card. These are different moments, not a paired
pixel oracle. The reported appearance of the original's queued item on Desktop
is user evidence; our own common-server test is recorded separately.

Pinned-source trace: `yz81.a` lays out individual queued pills with horizontal
16 dp / vertical 4 dp container spacing. `xrk` contains queued text/status and the
overflow entry. `wqp0` contains native list/add/update/delete/reorder/start calls;
`h0q0` ensures the remote thread connection for commands and processes queue
notifications. These source paths support native queue ownership, not the earlier
independent Mobile queue. Extracted code/assets remain outside the shipped app.

The candidate removes the persistent header/count/pause toolbar and lays out
short pills at the right edge. Long text ellipsizes; full text, settings, files
and actions remain in overflow. Dispatching/error/stale states stay visible.
Legacy recovery is explicitly separate. While real shared integration is disabled,
the overflow and accessibility semantics disclose Mobile-PC ownership. Pause/resume
are fallback-only actions in that menu; an empty paused fallback retains a Resume
button. No unsupported native pause action is invented.

The dominant interior fill in the supplied original JPEG's queue rectangle is
RGB(33,33,33), sampled within x=760..1030/y=2040..2110 at the original 1115x2480
resolution (16,780 pixels at that value). The dark queue-only token is #212121;
other chat surfaces are unchanged. This color sample does not resolve unknown
dp/font metrics or establish pixel parity for the complete control.

The custom queue fill must explicitly pair with the theme's `onSurface` content
color. The isolated layout capture exposed black text inherited from a light
parent despite a dark pill. A pixel check found no readable light text in that
label; the native text-node capture regression now checks that contrast boundary.
The final signed-upgrade run passed that regression. Its full-app queue capture
also shows the two right-aligned pills, readable text and compact composer.

Behavioral RED: `QueueLayoutScenarioTest` found the old `queue-header` and failed
the absent-header assertion. The compact candidate passes the shape/alignment,
48 dp targets, long-content and actual keyboard checks. A second regression test
found missing Resume after deleting the last paused fallback entry; that control
is retained. Shared-candidate UI tests explicitly verify unavailable active Send
now before Stop, then exercise idle Send now. They do not fabricate a live active
dispatch capability to get a green result.

This is a layout and transport candidate, not an original-equivalence verdict.
Q01 is observed for one original visible state; original Q03–Q09 gestures and
cross-client synchronization still require runtime acceptance. Numeric Nubia
density/fontScale remain unknown. Do not replace original references with our
emulator captures. See `../shared-queue-audit.md` for the separate live boundary.
