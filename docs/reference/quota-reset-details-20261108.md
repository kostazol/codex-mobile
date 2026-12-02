# Quota reset presentation — 2026-11-08

The owner requests a percentage-only chat overflow menu, with a precise remaining
interval only in full Status and limits details. The existing read-only status API,
context counters, source epoch guards, percentages and quarter icon are unchanged.

The sheet shows days, hours and minutes together for every reported window, plus
its existing absolute local reset date. Only the final partial minute rounds up;
4 days 11 hours 16 minutes never becomes 5 days. A positive subminute interval
shows 0 days 0 hours 1 minute. At or after the deadline, show an awaited quota
update; missing/invalid deadlines remain explicitly unknown. Neither case changes
the reported percentage or fabricates a reset. The live clock uses source
observedAt plus monotonic receipt age, tolerates device wall-clock skew, and runs
only with the sheet. Its existing 15-second read-only refresh remains separate.

The existing accepted test method IDs remain for compatibility with the feature
inventory. Their former menu countdown assertions move to the sheet under this
explicit owner placement change. All quota-quarter pixels, short menu labels,
alignment, action, context/draft and source-clock checks remain. New JVM cases cover
mixed intervals and minute carry. Russian fontScale 1.3 native checks cover all
components, minute changes, subminute expiry, unknown timestamps and unchanged
zero quota. English native checks use actual authenticated BFF HTTP. New bounded
synthetic failure evidence is captured before Activity teardown.

The delivery candidate is Android 0.11.38/code51, following the actual published
0.11.37/code50 APK. Use the resumable release validator with matching baseline
instrumentation and publish the exact admitted bytes through the existing private
repository. Owner verification remains pending until explicitly confirmed.
Production Server/Bridge, permanent pairing, Worker and phone installation are
outside this client display correction.

The first focused native run passed the authenticated English menu/details case
and the Russian detailed interval/minute-update assertions. It stopped at the
existing unknown-icon center-pixel assertion: empty and unknown share the same
unpainted quarters, so their earlier quarter wait could accept the preceding
empty frame while popup/RenderThread drawing caught up. The unknown check now
waits for the actual dash pixels within the existing two-second rendering budget;
the visual threshold and original assertion remain. Capture each root separately
and preserve text independently of screenshot capture. Failed evidence is retained
in the private publication directory before retrying.

## Published verification

Published v0.11.38-preview.1 from 0041a47 at 2026-11-08T04:03:43Z.
The downloaded APK and checksum matched SHA256
c6e1b154bb8230737be38af093e65752b6db9a973d6ebca01bbbe9b97c357dd2.
All local functional, native, signed-upgrade, security and controlled performance
gates passed for the admitted candidate. Owner verification remains pending;
production Server/Bridge and permanent device pairing were not changed.

## Retry provenance

The first native project-create profile timed out after 15 seconds waiting for
nonempty events in an already-created branch. No pre-teardown controller state
was captured by that existing scenario, so its exact cause remains unresolved.
The original failure is preserved privately. With source 0041a47, APK c6e1b154
and its original instrumentation unchanged, a fresh complete project-create
profile passed creation, rename, branch events, independent send and parent-draft
restoration. No assertion or deadline was changed; this does not claim a fixed
branch defect. Completed full/lazy and C# status evidence was reused only after
checking the unchanged inputs and original output hashes.

Both controlled performance modes first completed, but their consumer rejected
reported usable RAM differing by 4096 bytes despite equal emulator settings and
every other runtime control. Reports, traces and the failed comparison remain
private. One complete measure mode was repeated with unchanged inputs; all four
contexts then exactly matched the before mode. The published APK passed the
original strict comparison and full admission before the later tooling-only
comparison correction. No producer record or raw measurement was relabeled.
