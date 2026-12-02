# C# source composition and status query

This slice adds an actual native-adapter-to-HTTP path without promoting full
migration parity. Production 8787, Node tray preview 8789, the stopped service,
proxy, startup and phone binding remain unchanged. The isolated candidate still
reports migration incomplete. No real Codex/profile/model was opened during
this acceptance; native transports use synthetic peers.

## Responsibility

NativeSourceContext owns account identity, source-version invalidation, native
connection scope and resource lifetime. Feature adapters share this context;
they do not each implement login, reconnect or account fences. NativeReadScope
and NativeAccountObservation exclude private authority from ordinary JSON and
diagnostic formatting. NativeRpc has an explicit connection generation and
optional generation admission on reads/commands, retaining existing operation
allowlists and non-replay behavior.

IThreadObservations separates Desktop following from session-server measurement
notifications. DesktopThreadObservations adds source-version admission around
the existing owned DesktopSubscriptions. SessionThreadObservations retains at
most 32 threads, 32 usage samples and 32 background reads, with cloned metadata,
version-checked publication and awaited shutdown. No observation can resume a
thread. Source reset removes all cached usage, including untracked notifications.

The Core SessionStatusQuery owns the bounded response contract; Contracts owns
the API v1 DTOs. NativeCodexSource composes the context and observation adapters.
The thin ASP.NET route GET /v1/threads/{id}/status validates the identifier and
closed query before source reads, authenticates the phone, and keeps the existing
pre/post source fence and authorization recheck. There is no generic RPC route.

## Account and measurement safety

Identity comes from the same exact native account reply used to obtain its
workspace identifier. A source scope binds epoch, source version and connection
generation. Disconnect, account change and identity failure invalidate prior
scopes and reset observations. Old reads cannot query a replacement generation
or publish its previous source's counters. Status verifies source identity again
before returning and the HTTP fence independently checks the request scope.

The status query requests metadata without turns (1-MiB metadata bound), measures
Desktop context or uses the latest session notification, and requests quota with
excludeResetCreditDetails. Usage/quota failures are independent; neither invents
a zero measurement or a full quota balance. Context uses current last.totalTokens
and the reported window only. Quota preserves supplied periods, remaining
percentages, reset timestamps, account matching, eight-bucket limit and
128-KiB source bound. No reset balance is inferred from the wall clock. The final
mobile response is bounded to 16 KiB and the requested thread identity.

## Configuration and shutdown

Bff:Native:Enabled defaults to false. Explicit native preview configuration
requires absolute existing CodexExecutable and CodexHome, plus ObservationMode
desktop or session. CodexHome is passed as CODEX_HOME only to owned native
children; no global environment, profile, startup or daemon manager is changed.
The factory composes the existing native auth reader/proxy/account refresh cache,
not Node. Construction alone never starts the executable or reads credentials.
This is a partial candidate whose implemented status capability is truthful;
it does not replace any accepted legacy feature or make the cutover manifest pass.

NativeSourceContext has shared disposal completion, cancels reads and attempts
cleanup of every owned resource even if one DisposeAsync throws synchronously.
ServerLifetime now holds its storage lease until source shutdown finishes, then
removes only its own admin record and lease, including the failure path. It
preserves device data. Host shutdown no longer relies on later DI disposal to
drain the source after releasing storage ownership.

The process smoke command forcibly disables native source configuration, even
if enabled in its ambient environment. The accepted run deliberately supplied
invalid native executable/profile environment values: a separate 8790 process
still proved liveness, private authority, migration-incomplete readiness and
graceful exit, without opening them. See .local/csharp-source-smoke.log.

## Acceptance and limits

The unchanged TS projectContext/projectLimits and actual DesktopCodex.sessionStatus
export 14 context cases, 13 quota cases and 10 complete status-page cases. C#
goldens cover numeric/unknown fields, clamping, counter bounds, object-key order,
multiple quotas, missing/oversized/wrong-account quota, independent failures and
source changes. Complete page comparisons exercise the real NativeRpc transport
and production source adapter rather than a fake positive capability.

Separate tests exercise actual framed Desktop observations, account-switch cache
reset, missing Desktop with readable quota, 32-entry limits, stale metadata,
generation rejection, response budget, private-field omission, shared disposal,
cleanup failures and lease ownership. WebApplicationFactory drives the production
native source through phone pairing, authenticated HTTP, closed request validation,
account change and permanent refresh credential reuse. Access refresh intentionally
replaces the old access token; the test uses the returned token afterward.

All 135 C# cases and the bidirectional legacy receipt bridge passed locally.
Independent read-only source/context/drain reviews returned no actionable findings.
Aggregate and security receipts are recorded separately in docs/handoff.md.

This evidence does not prove full API routing, native Android/Compose acceptance,
real credential/profile integration, public relay or Windows tray migration.
Default preview remains disconnected until explicit native opt-in. Every manifest
entry remains pending until its complete adapter/API/native acceptance exists.
