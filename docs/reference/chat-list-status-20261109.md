# Selected chat status in lists, 2026-11-09

The supplied APK screenshot shows a running conversation without a status in its
selected recent row. The row already reserves space beside weighted two-line title
text. Its phase, however, comes from the slower catalog, whereas current activity
and the selected summary are updated separately. Title length made this look like
a clipping problem; an idle/unknown catalog phase also affects short names.

Both priority and recent rows now project a matching, current selected activity
phase over the catalog row. Idle and waiting replace stale running phases too.
Cached activity, a retired selection and other rows retain their catalog phase.
The projection preserves names, membership and queue markers and never changes
source state. The same list renders project pages and the quick switcher.

Two JVM assertions failed against the original presentation and cover the phase
precedence independently of name length. Native Compose coverage uses long names
and 1.6 text scaling, checks the status bounds in both sections and exercises
running, waiting, idle and stale/mismatched activity without changing selection.
This is APK behavior; physical-device acceptance remains separate from emulator
evidence. Final execution and delivery receipts identify the admitted bytes.
