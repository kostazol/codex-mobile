# C# composer catalog and permission foundation — 2026-11-05

Later progress: [native messages and ordinary answers](csharp-native-messages-20261105.md)
now reuse this foundation in the composed common sender. The implementation and
evidence below describe the earlier foundation stage; composer HTTP stays pending.

This is a private infrastructure slice for the general message pipeline, not
complete composer, send, queue or ordinary-question-answer acceptance. Composer
HTTP, settings updates and native message dispatch are not composed. All 135
migration requirements remain pending. Candidate 8790 stays isolated; production
8787, tray 8789, the stopped service, startup/proxy and phone bindings are unchanged.
No real Codex profile, work chat or model is used here.

## Implementation and comparison

`Contracts/Composer.cs` contains catalog/permission DTOs. Native policies remain
private to `Infrastructure/Codex/Composer`. `NativeComposerCatalog` uses scoped
native RPC, one coalesced current read and at most four outstanding incarnations.
Canceling a caller abandons its own wait; owned work stays bounded until completion
or shared shutdown. Closing refuses new reads before awaiting the drain. Returned
arrays are deep copies. Models expire after 60 seconds; plugins after 60 seconds
on success or five seconds on failure. Plugin failure preserves readable models
and explicitly marks availability false. Failed model reads publish no complete
cache. Same-account reconnect invalidates the catalog. Final identity refresh
guards cached and newly acquired output.

`NativePermissions` preserves owner-policy/profile precedence, host requirements,
custom policies, inheritance and explicit overrides. An unchanged preset produces
no overrides. Unknown requirements/profiles/grammars and invalid workspace paths
refuse changes. No config or another owner's snapshot supplies missing settings.
`configRequirements/read` is audited readonly RPC; the managed-account reader
still cannot call it. Native writes remain a later slice.

`scripts/server-composer-fixtures.mjs` calls unchanged production TS
`observePermissions`, `permissionOverrides` and actual `RealCodex.choices()`:
558 policy vectors (55 deliberately oversized latest policies), and 25 complete
native catalog/error vectors. Tests compare exact Unicode/UTF-16 output, clipped
labels, omitted versus empty tiers, deduplication order, limits, unusual effort
values, plugin failure and native read parameters. Nine named C# journeys are
mandatory alongside every previous check. Expectations come from the actual
implementation, not a test-side recreation.

## Explicit safety difference and review regression

TS's pure permission helper has a sentinel ordering hole: an oversized raw latest
policy becomes `permissionObservationInvalid`, but the merged marker is not checked
again before the older preset is classified. Some inputs retain known old rights
and permit overrides. C# reports unknown current rights and rejects all four
overrides. The 55 inputs retain literal legacy results and are asserted separately
by `OversizedLatestPermissionCannotReuseAnOlderPresetOrGrantAnyOverride`; they are
not claimed as exact positive parity. Desktop's bounded status projection already
exposes that invalid marker before policy observation. Valid policies retain exact
comparison tests.

Independent review also found null model responses/rows/effort rows were silently
dropped into successful empty/partial catalogs. Actual TS throws for those forms.
`.local/csharp-composer-model-before.log` reproduces the defect with 275 passes and
one failing assertion. C# now returns bounded 502 `composer_source_invalid` and
recovers on the next valid read without caching malformed output. Plugin failure
is intentionally separate. `.local/csharp-composer-before.log` records the initial
unported requirements read: 267 passes / one failure.

## Verification and continuation

Run `mobile.ps1 server-test`, `verify --bff-only`, `server-preview-check`,
`server-cutover-check` and final source-bound `security` sequentially. The first
standalone run passed 276 C# checks, zero skips, and the unchanged bidirectional
280-command/280-fork receipt bridge: zero redispatch and five destination readbacks.
The final aggregate passes 640 Node tests, 276 C# tests with zero skips and 50
OpenSpec items. Isolated process smoke passes private authority and graceful exit
on 8790 with incomplete readiness. Cutover correctly refuses 135 pending
requirements. Independent static rereview has no actionable findings; the
reviewer did not run tests. Reports are separate in
`.local/csharp-composer-{tests,verify,smoke,cutover,security}.log`; the final security
gate must produce its own current source-bound receipt. Old source receipts do
not accept a changed tree.

The new reconnect test initially failed on the existing native admission delay,
because its controlled clock did not advance after disconnect. It now first
asserts codex_unavailable with no additional catalog RPC, then advances the fake
clock through the first 750ms plus at most 250ms jitter and proves fresh reads
with the same account epoch. No production backoff or deadline was changed.

Next: integrate the components into native Desktop/session composer and the shared
message/settings engine, then connect ordinary answers through that same engine.
Queue, goals, branches, transcription, push/relay, maintenance, C# tray hosting,
full native/APK acceptance and final cutover approval remain required by the goal.
