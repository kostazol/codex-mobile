# Active Desktop outcome summaries — 2026-10-31

The user's 23:03 phone/Desktop comparison requests the cleaner Desktop hierarchy:
commentary between action groups, without root-level Completed/Failed command
paths. This explicitly changes the active summary presentation accepted in ADR
035. It does not authorize deleting errors or making details non-actionable.

The existing private Desktop 26.1027.3384.0 trace supplies the classification:
agent-activity-item-54cd8ee62ebc.js `lr` makes ordinary exec/patch/MCP/dynamic
calls groupable by type/renderer, with no blanket failed/unknown outcome test.
Image views and interactive/special items have separate cases. In the audited
inline-followup-markdown grouping asset, `M` flushes type-based contiguous runs;
`Ge` unwraps ordinary summary singletons, while `Ke` selects active presentation.
Asset hashes/provenance are recorded in active-history-groups-20261031.md and
desktop-history-groups-20261031.md. No upstream UI code is shipped.

Two Mobile rules caused the visible mismatch: liveCategory excluded failed and
unknown outcomes, and a non-running singleton was emitted as its raw activity
preview. The native row then prefixed that preview with Completed/Failed. These
were deliberate conservative choices, now superseded by the user's later request.

Active Desktop outlines now group the same recognized types regardless of
outcome. A singleton keeps a one-item lazy descriptor: this is the bounded native
representation of a compact summary, not a claim to reproduce Desktop's renderer.
Closed groups send counts/categories and scoped references only. Active child
headers use compact action labels without generic outcome prefixes; actual
status stays in accessibility state and explicit command/output/exit-code details.
There is no text-based classification, status mutation, writer operation or extra
background group-body request. Completed/legacy views keep their existing rules.

The new production HTTP regression fails on the old implementation because closed
outlines leak failed/single/unknown command previews. It uses the production native
timeline/detail projectors and checks exact source ordering/outcomes after opening.
The existing active group test's standalone-failure assertion is intentionally
replaced by a stronger same-identity failed-child assertion. The native lazy
journey likewise checks no closed tool rows, unchanged polling/body-read counts,
explicit failed status/output/exit code and an independently opened singleton.
No accepted test entry point or detail interaction is removed.

The reported neighboring chat was no longer active at the read-only inspection;
it was not resumed. That is not live-active equivalence evidence. Emulator,
synthetic HTTP, source trace, read-only native and deployment results remain
separate in handoff. Original pixel/physical-phone equivalence is not claimed.
