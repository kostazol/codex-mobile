# Remote Codex activation through the C# Bridge

The accepted Windows-host requirement includes explicit Codex launch from the
phone when the user-session Bridge is running. This block adds a narrow Core
application-host port; no process-control business logic enters the Windows UI.

`GET /v1/desktop` returns schema1 support, running/unknown state, the opaque host
incarnation and start availability. `POST /v1/desktop/start` accepts only
`operationId` and `expectedHost` UUIDs, JSON <=1024 bytes. Both require existing
phone authentication and API-version validation. Activation additionally limits
each device to six requests per minute. No process IDs, native paths, credentials,
arbitrary commands or arguments cross this public boundary.

Infrastructure talks to the selected state's current-user-only bounded pipe.
Windows permits only its fixed registered Codex activation through the existing
CLI/tray launcher. Direct hosting defaults to unsupported; only the Windows-owned
server enables host control. Shared framing/DTOs live in Contracts; Core has no
pipe, process or UI dependency. General backend lifecycle commands stay local.

Actions are scoped to permanent PC identity, device and operation UUID. Immediately
before dispatch, admission rechecks device authority, host incarnation and closing
state. Concurrent requests coalesce; admitted work survives caller cancellation
and is joined at shutdown. Lost replies after possible dispatch become retained
`uncertain` outcomes rather than silent retries. The256-entry result cache is per
running backend; Bridge also deduplicates the derived scoped UUID. This is not a
durable native session-command receipt. Activation never closes/restarts Codex.
A new host must be explicitly observed before another Start action.

In configured host mode, refresh validates the permanent phone credential against
the PC store without awaiting the unavailable Codex source. Server/account/device
and permanent refresh identities stay intact; access tokens stay short-lived.
Source-sensitive endpoints retain native/source fences. Default/direct hosting
preserves its legacy source-dependent refresh behavior. Normal first enrollment
still requires pairing. Unknown/revoked phone credentials gain no offline access.

APK settings use a separate coordinator and localized EN/RU child UI. Reads never
launch Codex, poll chats or fetch hidden history. Only explicit Start dispatches.
Unknown delivery, stale host, stop, logout and late outcomes retain generation
fences; recovery only reads status. Old servers returning404/501 render truthful
unsupported state. Backend error text is not injected into localized UI. Chat
drafts and message state are outside this feature.

## Verification boundary

`DesktopApplicationTests` covers offline authorized refresh/start, unchanged
direct-server behavior, closed/bounded bodies, coalescing/cancellation, revocation
at final admission, draining, status coalescing, actual production pipe client and
server interoperability, missing host and lost replies. Its synthetic launcher
emits normalized public data compared with `contracts/fixtures/csharp-desktop.json`
by the aggregate reverse-reader gate. Android JVM tests decode that fixture and
cover lifecycle/unknown delivery. `DesktopLaunchScenarioTest` checks native action
controls; `ui --desktop-launch-only` is a local diagnostic, also in the full UI run.

These checks do not close/restart real Codex, stop production, change proxy or
autostart, rebind the phone, publish an APK or deploy the public relay. Closed-app
launch remains synthetic under the user's stated boundary. Real running Codex
can be inspected with CLI status without activation. Current results and final
remaining native/APK/security gates are tracked in handoff.

## Shutdown regressions reproduced during the aggregate checkpoint

The first aggregate caught the old synchronous maintenance-admission assertion:
awaiting a desktop drain before closing storage left new work admissible during
shutdown. Independent review then identified a synchronous throwing reader that
could bypass cleanup when drain tasks were captured directly. The unchanged old
failing-reader journey reproduced it. Capturing through an async wrapper closes
admission inline while retaining even synchronous exceptions in the joined task.

A later701-case run passed700 and caught the old attachment-admission assertion.
An unnecessary idle `Task.Run` barrier, and awaiting source-independent desktop
work before store closure, delayed attachment rejection. The final ordering closes
all dependent read admissions inline, joins their admitted work, closes every
source/store, and then joins desktop pipe replies before releasing the state lease.
Desktop has no dependency on those stores/source. Every failure is retained while
later cleanup still runs. The new held-desktop test asserts maintenance rejection,
attachment rejection and retained lease together; the existing tests remain intact.

Final focused evidence: `.local/csharp-desktop-launch-lifetime-final.log`,
11 desktop +7 storage +6 attachment cases, no failures/skips. Independent static
re-review reports no remaining actionable shutdown finding. These focused results
do not substitute for the fresh full aggregate or current native/security gates.
