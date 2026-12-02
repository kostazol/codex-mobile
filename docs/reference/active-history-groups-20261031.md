# Active Desktop conversation groups — 2026-10-31

The user's active-session captures extend the selected Desktop hierarchy to live
work. Source: installed Windows Desktop 26.1027.3384.0, privately read from its
unchanged ASAR. Existing grouping/renderer hashes remain in the Desktop hierarchy
note. Additional asset `agent-activity-item-54cd8ee62ebc.js` SHA-256:
`00af9f2e03df11896b3fdd152d06877872b896e67d132d53edd3ace4c175185d`.

Its `lr` classifies exec/patch, ordinary MCP and dynamic calls as groupable,
image views and assistant/user messages as standalone, and reasoning as null.
Special renderer/approval exceptions exist. In inline-followup-markdown, `M`
flushes contiguous runs using `N`'s first source ID; `Ke` selects the latest
active item for the last live group, otherwise summary. `Ge` unwraps ordinary
completed singletons. Mobile uses published metadata only; it does not import
upstream renderers, infer private arguments or claim unsupported special widget
parity. The initial implementation kept failed/unknown tools standalone. The
later 23:03 comparison explicitly supersedes that active-tool exception; see
active-history-outcomes-20261031.md. Questions, images and child links remain
standalone, while ordinary tool outcomes remain available in expanded details.

Opt-in `activeHistoryGroups` with `view=desktop` preserves old grouped/legacy
routes. Active outlines exclude reasoning headings and carry counts/categories
for known commands, edits, web searches and explicitly typed MCP/dynamic tools.
Running singletons retain a disclosure. A separate `activity?view=compact` sends
the published footer/phase/participants/goal without its twenty tool previews.
Bodies load only while expanded. Hash references version content; first-event
keys survive append. Unchanged reachable body windows survive root refresh.
Changed bodies are fetched by the existing expanded-row effect, never by a
background traversal of closed groups. Completion uses the existing outer fold.
Pending/error windows have no body yet. Their invalidation uses the previous
outline's scoped references, so refreshing another turn cannot erase a loading
indicator, while obsolete references in this turn are still removed.
Changed action references carry their previously rendered flat children as a
stale window until the expanded body's refresh arrives. The new source reference
is never marked current from those old bytes. Closed groups do not refresh; an
older-page click on a stale reference refreshes the body before using a cursor.
Queued reads recheck selection/reference validity after acquiring a request slot.

Active PC indexes have a two-second TTL even when the turn summary is unchanged;
completed indexes retain their ten-minute bound. Existing page/byte/concurrency,
source-generation and authenticated-read guards apply. PC-only source scanning
can still use multiple small pages; the APK never drains those hidden pages.
This is behavioral/source fidelity, not measured pixel or physical-phone parity.

## Verified delivery

0.11.19/code32 is published at 5e9eec4972014da73a4de925c9ff6a6b41dae0dd; SHA-256
882f1f61e8fdb0c749424d3ab5a42c743e1b77979eea43f6bbd4d28b4cde0836. The final grouped and complete signed upgrades match
that APK. Grouped cold start 2462 ms, full 2239 ms, no
launcher ANR recovery. Delayed growing bodies preserve old source rows through
polling until new bytes arrive; unchanged sibling and pending windows remain
scoped. Actual Desktop and served-BFF read checks preserve sessions and credentials.
See handoff and the private active-history receipts for provenance and limits.
