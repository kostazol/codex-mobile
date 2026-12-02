# Approved C# PC production cutover

The owner approved switching the checked PC package, retaining port8787, state,
phone pairing, and enabling Bridge login startup while disabling the old service.
The selected scope is ADR067: C# PC BFF and thin Windows Bridge; retain the existing
Cloudflare Worker TypeScript service, D1, Firebase, origin and tariffs. No Google
VM relocation or external deployment is part of this migration.

## Current operation

The stable private descriptor is `.local/operator-evidence`.
The initial cutover selected package0166f377. A later approved
[direct-ingress update](direct-mobile-ingress-20261107.md) now selects package
ffa9ba16 and adds router-only LAN8787 while preserving the state and loopback
control. Use the descriptor's exact current executable/CLI/settings paths;
default `desktop-prepare` and development CLI wrappers still select isolated
previews. The initial cutover evidence below retains its original source scope.

```powershell
$bridge = Get-Content .local/csharp-production-launch.json -Raw | ConvertFrom-Json
& $bridge.cli --settings $bridge.settings status
# Explicit owner actions use the same command with start/stop/restart/quit.
```

The HKCU `CodexMobileBridge` Run value invokes that GUI executable with its exact
production settings. No Node runtime is involved in the production host/server.
The installed CodexMobileBff service is stopped/Disabled, preserving its existing
credentials and installation. The current Bridge/C# process pair at acceptance
was40208/84480. PIDs are observations, not a future identity check; use CLI status
and matching private admin/lease authority. State remains `.local/operator-evidence`.

The portable Contracts/Core/Infrastructure/ASP.NET Server projects provide the
same direct console executable independently of Windows UI. Future Linux service
packaging remains outside this goal. Node is repository/comparison tooling and
the separate retained external Worker implementation, not a PC business sidecar.

## Acceptance and data preservation

Frozen feature inputs6ed4ea5d passed704 Node,734 C# and50 OpenSpec checks,
JVM/lint, security, all four actual C# API/Core native profiles and their combined
gate. Every132 route/feature binding has current named evidence. Full native
profile recorded123 passing cases and zero launcher-ANR recoveries. Static senior
review closed the acceptance-child drain and final aggregate/JVM guard findings;
the original checks and all78 accepted features remain.

Actual live source checks include current-account catalog/status/limits, real
dictation/provider replay, and one previously authorized gpt-6-luna/low test prompt
with exact replay in the dedicated test chat. Real retained Worker/D1/FCM receipt,
notification tap, re-enrollment and revocation passed at the frozen final source.
One failed live-push attempt is retained: Android logs independently confirm GMS
installation/frozen-process failures during the delivery window. The identical
test passed after update, without source/assertion/deadline changes. Exact loss
location of that one event was not established; do not erase that distinction.

Guarded `server-handoff apply` completed with its exact approved plan ID after
current inventory/aggregate/JVM/security/native and package/owner checks. It
gracefully drained the known legacy owner and created a verified45-file offline
snapshot before starting C#. No rollback or old-state restore was needed.
Post-handoff checks establish:

- Original operations.json, mobile-queue.json and queue-claims.json are byte-identical.
- All original attachment bytes survive; no original snapshot file is missing.
- Original active-phone permanent keys and server/account namespace survive.
  devices.json changes include an access-token refresh and pruning an already
  revoked old record; no revoked credential was resurrected. Original root
  properties are unchanged. Logical preservation is checked separately from
  serialized bytes and temporary auth-verification writes.
- Source/storage readiness succeeds and CLI identifies the actual new backend.
- Existing public HTTPS ingress returns authenticated session/catalog/projects,
  Desktop status, current grouped history/queue/goal and remaining-limit data.
- The temporary postcheck binding is revoked; public API access then returns401.
- HKCU login startup is verified; the old service is independently stopped/Disabled.

Private evidence: `.local/operator-evidence`,
`.local/operator-evidence`, `.local/operator-evidence`,
`.local/operator-evidence`,
`.local/operator-evidence`, `.local/operator-evidence`
and `.local/operator-evidence`. The verified snapshot
remains under `.local/operator-evidence`; never publish private state or credentials.

## Recovery and evidence limits

Retain the frozen legacy runtime and the checked package/plan for explicit
current-state rollback. The rollback tool first drains only its known new owner,
then starts the old runtime against CURRENT state; it never rewinds a journal or
restores a pre-delivery queue. Do not start the old service, an arbitrary Node BFF
or a second server against an occupied lease. Startup changes are separate from
the one-use handoff/rollback transaction; adjust the exact current user's Bridge
entry deliberately if rolling back, preserving other owners' entries.

No current work-chat/model/consent command or Desktop restart was needed during
cutover. HTTPS checks came through the existing proxy from the PC; this is not a
claim of a manual physical-phone session or every VPN/network path. Actual closed
Desktop launch, OS login/reboot and Linux deployment were not exercised here;
their synthetic host/native contracts and explicit implementation limits remain
separate. Existing unsupported Desktop goal mutations retain PC continuation
guidance. The independent static reviews and passing tests do not promise absence
of every future upstream or platform defect.
