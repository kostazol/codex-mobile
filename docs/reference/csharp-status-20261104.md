# C# Desktop subscriptions and owner acknowledgements

This is infrastructure acceptance, not full source, API or APK parity. Production
8787, the Node tray preview on 8789, phone binding, proxy, startup and the stopped
Windows service are outside this change. No real Codex socket, model, credential
or work chat is used by the checks below. Default candidate startup composes
DisconnectedSource and reports migration incomplete. The later
[source slice](csharp-source-20261104.md) adds explicit opt-in native composition
and its first status HTTP route; it does not change this slice's evidence scope.

## Responsibility and bounds

DesktopSubscriptions owns the private DesktopIpcClient observer and its shutdown.
It retains at most 32 chat interests and admits at most 64 ordinary follow/cleanup
workers. One additional shared retirement task is permitted when cleanup is full;
it closes only the captured observer generation instead of dropping an unsubscribe.
Subsequent read-only reconnection uses the existing backoff. Mutations never replay.
There is no process, Windows-service or ASP.NET dependency in this component.

DesktopStatusProjection retains status, turn identifiers/states, permission and
collaboration observations, selected pending fields and current window usage.
It does not load transcript bodies. Invalid revision/partial metadata patches
invalidate the observation and require a canonical follow snapshot. Queue flags
invalidate delayed idle-completion candidates, preserving completion-push safety.
The framed decoder's existing wire/projection/depth limits remain in force.

Owner authority and admitted-follow cleanup are separate state. Losing command
authority invalidates all earlier observations, while the previous native follow
owner/generation remains available for unsubscribe. A replacement follow waits
for that cleanup. Cleanup barriers are keyed by thread across immediate
Unwatch/Track replacement and reset on connection loss, while old workers still
drain. Unwatch cancels discovery and cannot subscribe after detachment.
Shutdown cancels and drains all owned workers and closes the observer, including
blocked unsubscribe writes. Following writes link both caller cancellation and
connection abort, with a 4300-ms write deadline; interrupted frames retire the
connection before another writer can enter. Failed unsubscribe cleanup retires
its captured generation even before writer admission. Canceling an unadmitted
subscribe preserves unrelated owner operations. It never closes the user's Codex
process.

## Freshness and private data

Owner settings bind the discovered owner to the interest identity, connection
generation and ownership token before awaiting the owner-targeted settings read.
The token is checked after that read and again when a mutation obtains the frame
writer. A late reply cannot adopt a newer invalidation. Every command rechecks
authority before its first byte; reconnect never revives an earlier command scope.

Pending observations have cloned data and separate version authority. Editing a
returned clone does not manufacture consent. Detail patches make pending entries
incomplete, requiring a canonical refresh. Concurrent explicit fresh reads are
serialized; each clears the old snapshot, increments the follow sequence and
accepts snapshots only after the new following write is admitted. No request
response is inferred from saved transcript history.

Protocol limitation: Desktop does not correlate snapshot broadcasts to a particular
follow request. A late packet from the same owner arriving after new-follow
admission cannot be distinguished from the new snapshot. The implementation
rejects snapshots arriving before that admission and requires a current exact
request immediately before consent dispatch; it does not claim a stronger
cross-client atomicity guarantee.

Native observation properties are excluded from ordinary JSON and diagnostic
formatting. Rich queue claims retain their original private payload only inside
the existing claim-authorized frame projection. Prototype-named schema root keys
remain absent from the DOM but leave an unknown-root marker, so they cannot turn
an unsupported form into apparently empty consent.

## Owner acknowledgement facade

DesktopOwnerCommands supplies start/interrupt, the narrow MCP response, queue and
composer settings, claim, set and steer operations over the fixed IPC allowlist.
It preserves absent speed versus explicit null and complete claimed rich input,
including restore metadata. Interrupt acknowledgement uses an owned copy of the
sent expected turn, independent from later caller changes.

Only the two previously audited exact start-turn pre-dispatch refusals are known
rejections. Missing/malformed acknowledgements, transport loss, partial stop and
all other possibly dispatched errors stay uncertain. The legacy queue-settings
facade treats absent/non-boolean applied as a known conflict; C# deliberately
keeps those malformed responses uncertain. Explicit false remains a conflict and
true remains success. Accepted positive behavior is unchanged.

## Verification and review

The real unchanged TS StatusFrames plus DesktopStatus.receive export 36 synthetic
snapshot/patch oracle cases. The real unchanged owner facade exports 43 command
cases; C# exercises those through its framed client, not a direct facade stub.
Golden checks cover field presence, settings omission, pending projection, rich
claims, explicit null and every command's method, version, owner and timeout.
The one intentional malformed-queue-ACK difference is asserted explicitly.

Named regressions cover late settings across owner loss, delayed discovery,
pre-admission snapshots, clone isolation, pending patch refresh, reconnect without
mutation replay, blocked unsubscribe shutdown, worker saturation, cleanup after
owner loss, rapid detach/reattach ordering, reconnect after a failed old cleanup,
caller mutation after dispatch and an owner change while waiting for the frame
writer. New asynchronous journeys have bounded test deadlines. The
mandatory wrapper checks each named result as well as the aggregate count.

Independent read-only review identified and corrected ownership-token timing,
worker publication/cleanup, malformed ACK classification, schema presence,
mutable stop validation and old-follow cleanup during rediscovery. The initially
hung fresh-read test was a fixture bug: a null-conditional callback suppressed
the discovery counter increment; the fixture now counts every discovery.
The failed old-unsubscribe reconnect regression then exposed a real missing
connection-abort link in following writes. Its diagnostic failure remains in the
private `.local/csharp-status-reconnect-diagnostic.log`. Subsequent regressions
cover an unsubscribe deadline behind a longer mutation write and cancellation of
an unadmitted subscribe without interrupting that mutation. All 119 C# cases and
the zero-redispatch receipt bridge passed after correction. The final independent
read-only review returned no outstanding actionable findings in this slice.

Final aggregate/security receipts are recorded in docs/handoff.md. Manifest
entries stay pending until full source/API conformance and native acceptance;
these infrastructure tests do not promote any application route or feature.
