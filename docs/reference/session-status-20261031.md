# Context and quota status — 2026-10-31

The user explicitly requests status in the header overflow menu alongside Subagents,
with current summary on opening and a details action. This supersedes original
composer placement for this feature. All UI is Kotlin/Compose in the APK.

Audited source: Desktop 26.1027.3384.0, app-server proxy 0.166.0. Private
composer-content-e36dff9dfe56.js function UI reads modelContextWindow and
last.totalTokens, clamps used tokens to the window and derives remaining tokens.
It does not divide total.totalTokens (cumulative spend) by the current window.
app-initial-4267e52fe5b0.js stores thread/tokenUsage/updated notifications in
latestTokenUsageInfo. The existing read-only thread-stream-state-changed v11
snapshot/patch subscription supplies the same field without navigation/resume.
Only modelContextWindow and last.totalTokens enter our narrow status projection.
Unknown fields and source text remain discarded; disconnect clears observations.

The pinned 0.166 v2 ThreadTokenUsageUpdatedNotification and
GetAccountRateLimitsResponse schemas define these numeric fields and independent
primary/secondary windows. account/rateLimits/read with
excludeResetCreditDetails=true performs no reset-credit redemption and advertises
no automatic reserve capability. Remaining percentage is max(0,100-usedPercent).
Window labels derive from reported minutes; reset seconds become milliseconds.
No five-hour/weekly period, model window or missing one-hundred-percent balance
is hardcoded. A past reset timestamp alone never restores a quota. These values
are advisory measurements, not permission to bypass native usage gates.

A fresh ordinary Desktop read found three sessions with actual windows 475000,
475000 and 258400 and different occupancy; account quota was available. Methods
were initialize, account/read, thread/list, project/list, thread/read and
account/rateLimits/read only. No prompts, resume, writer or read-state changes.
Private receipt: .local/session-status/live.json. The first probe's strict read
allowlist omitted the existing project/list metadata read; preserve its initial
failure in first-read-probe.json, then validate the corrected read-only inventory.

GET /v1/threads/:id/status is device-authenticated and source-epoch guarded.
Metadata is read-only. Direct-server sessions can use observed token notifications;
if none exist, context stays unknown rather than resuming the session or estimating
from history. Account and context errors are independent. Mismatched native
accountId snapshots are withheld. No raw account IDs/credits/banners or transcript
fields are projected. The response is at most 16 KiB / eight quota buckets, with
an explicit omission flag. Status never changes composer model, speed or delivery.

The native menu fetches on opening, displays immediate available summaries and
opens a dedicated sheet. The sheet refreshes on demand and every fifteen seconds
while open/foreground. It shows counts, percentages, periods, absolute local reset
times and observation time. It does not persist quota/context across process death;
selection, source and lifecycle guards prevent stale cross-chat updates. Partial
or unavailable measurements remain explicit; no unknown data is shown as empty
context or full quota. Verification and publication results are in docs/handoff.md.

## Quota-only summary correction

The user's later 2026-10-31 screenshot/request removes context from the compact
menu. Context remains in the expanded sheet, with full counts, percentages,
reported quota periods and absolute reset times. Short rows now use the source
`resetsAt` minus the current source time, rather than labeling a weekly window as a
static seven days. For example, a seven-day window resetting in 3.5 days displays
25% remaining and four days until reset. This is a countdown, not a prediction of
how long the available balance will last.

Use days for at least 24h, hours for at least 1h, otherwise minutes, rounded up.
The controller records a private monotonic receipt timestamp for each response;
the menu advances source `observedAt` by monotonic elapsed device time, independently
of device/PC wall-clock skew. This anchor survives popup reopen for the same
observation and is cleared with status scope. The menu updates every thirty
seconds while composed and is disposed with the popup. Percentages are never changed by this
clock. Unknown reset times and elapsed timestamps show explicit unknown/pending
labels instead of a fabricated weekly interval or recovered balance. Separate
rows retain both supplied windows. The mock fixture keeps its reported seven-day
window but resets in three days, so acceptance detects a static-period regression.

No source projection, account scope, command permission or production backend
changes. Native acceptance includes actual English header/details taps and a
synthetic Russian popup at fontScale1.3, with 25%/four-day, expired/zero-percent
and unknown-deadline states. Its deadline transition controls the Compose delay
scheduler and monotonic clock together; a real wait does not advance that test
scheduler. The English BFF case uses the production clock. This is not a
measurement of the phone's profile.

## Consistent chat options

The later 2026-10-31 menu screenshot requests a short New chat label, matching
leading icons and an outline robot for Subagents. A shared native row now owns
the 24 dp icon slot, 22 dp glyph, body-large label, padding and minimum 64 dp touch
target. Supporting status text can grow at large font sizes. Project creation
still uses its current-project identity and existing capability/busy guards.

The status circle has four independent quarters. Each started 25 percent of
remaining quota lights a quarter; zero lights none. It uses the smaller of the
primary/secondary balances already summarized in the menu, never context usage.
Exact percentages and source-clock reset countdowns remain in the text. Missing
quota has a central dash and an explicit accessible unknown state, rather than
an empty or full balance. The details sheet and all action handlers are unchanged.
This is an independently drawn native approximation of the user's requested
Desktop idea, not evidence of exact original icon/runtime equivalence.

Native checks cover short labels, icon/text alignment, actual painted quarters
at all 25-percent boundaries, exhausted/unknown state, two-window selection and
Russian fontScale 1.3. Project-create and subagent scenarios retain the existing
action and draft checks. See handoff for candidate, upgrade and publication results.

## Detailed reset placement — 2026-11-08

The latest owner instruction supersedes the earlier compact countdown: the menu
now shows percentages only. The full sheet owns a live days/hours/minutes
countdown beside the absolute reset date. See
[the current correction and verification scope](quota-reset-details-20261108.md).
