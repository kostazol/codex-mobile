# C# public push relay — 2026-11-06

The portable server executable now has a separate opt-in `--push-relay` host.
`Core/Push` owns the existing v1 P-256/P1363 protocol, enrollment proof, fixed
payload rules, rate limits and delivery receipts. Infrastructure owns private
SQLite and fixed-origin Firebase OAuth/HTTP v1. The ASP.NET host owns HTTP,
configuration, an exclusive state lease, hourly retention and graceful drain.
This records the relay checkpoint; the BFF bridge/observer is now assembled in the
following [push checkpoint](csharp-push-20261106.md).

Signing uses the original host digest and JS JSON bytes, including duplicate
keys, numeric property ordering, unknown UTF-16 keys/values and signed nested
invalid payloads. Public errors and response headers retain the old contract.
An 8-KiB request and 16-KiB upstream response are bounded through streaming reads;
the parser does not introduce an unrelated 64-level depth limit inside them.

Unknown FCM outcomes retain the durable uncertain receipt and are never resent.
An explicit upstream retry can release that receipt. Token-invalid cleanup and
accepted-token refresh are conditional on the token that was actually sent.
Confirmation still checks the current proof/expiry and per-host device capacity
inside the insert statement. Revocation now removes binding and challenge in one
SQLite transaction: this closes a race also present in the original two D1 calls.

The SQLite file keeps the original five-table D1 logical schema and indexes, so
the old reader can inspect a C# state and vice versa. A crash before the schema
transaction leaves a recoverable empty file. Recovery never adds tables to a
foreign nonempty schema, including user names such as `sqliteXdata` or a view.
Private paths reject links/nonregular files. Writes use full SQLite durability;
network calls never hold a DB transaction. Shutdown closes admission, joins every
admitted delivery/sweep, preserves worker failures and releases only its own lease.

Only the relay loads its explicit private Firebase credential file. The BFF/APK
receive no service credential. OAuth/FCM URLs are fixed, redirects/cookies are
disabled, complete-response timeouts are ten seconds and pooled connections renew.
OAuth authorization coalesces and respects token expiry/401 invalidation. Requests
carry only data messages; Android retains responsibility for decrypting/display.
No raw exceptions, service credentials, device tokens or encrypted bodies are logged.

## Isolated hosting and deployment boundary

### Linux package and deployment discovery follow-up

The user selected an existing Google Cloud VM. Its identity, zone, current
ephemeral address, OS and machine type were confirmed read-only in the authenticated
Cloud Console. These private operational details are in the ignored
`.local/push-relay/gcp-target.json`; they are not shipped in source or packages.
The previously configured Firebase project is a different project from the VM.
The user then explicitly approved one dedicated VM-only SSH key for24 hours.
Its expiry and fingerprint are recorded in the private access plan. The VM's
ED25519 host identity was independently checked against its authenticated serial
boot output before strict SSH authentication. Read-only SSH confirms Ubuntu24.04.4
x86_64 and the existing VPN workload on443; no workload, firewall, API, service or
production relay was changed. Do not extend access or modify that workload as an
implicit deployment step.

`server-relay-prepare` now publishes the same server as a self-contained Linux x64
package, with disabled environment examples and per-file/source hashes. It uses
the pinned SDK and locked dependencies, does not copy private state, and requires
no Node/SDK or installed .NET runtime on the target. Native OS prerequisites remain.
This is package preparation, not public ingress or cloud deployment acceptance.

The new real package test checks ELF64/x86-64, bundled CoreCLR/ASP.NET/SQLite,
every SHA-256, disabled defaults, no private state and refusal to overwrite. Existing
Windows packaged stop/HTTP/parent-loss/Production tests still pass. Independent
review found that deployment templates were absent from the source digest; the
old policy test reproduced identical hashes after a template edit. The digest now
includes `deploy/`, with additive template mutation checks and a mid-build edit
test requiring refusal before a final manifest is written. Logs are
`.local/csharp-relay-source-before.log` and `.local/csharp-relay-package-final.log`.
The final prepared release also ran in the existing local Ubuntu24.04.1 x86_64
WSL: all file hashes checked, a fresh random loopback port returned the disabled
`503 push_unconfigured` contract, SIGTERM exited0, and no state was written into
the release. `.local/csharp-relay-linux-smoke.json` binds this narrow smoke to
its exact source/package. No credentials were supplied. This is disabled local
Linux process evidence, not VM deployment, live FCM or native-phone delivery.

Public trusted TLS ingress, the retained APK/BFF origin, consistent live D1/state
migration, one-writer activation and rollback still require an assembled and
approved cutover. Do not create replacement empty bindings or send through two
relay writers. Existing Worker deployment remains unchanged.

`scripts/mobile.ps1 server-relay` selects loopback port 8791 and
`.local/dotnet-relay-preview`, excluding the production/tray/BFF-preview state.
It defaults to disabled (`503 push_unconfigured`) and accepts no arbitrary wrapper
arguments. Explicit .NET `Relay__Enabled`/`Relay__CredentialFile` settings can enable
an authorized isolated instance. Tests inject a synthetic sender and never load
Firebase credentials. Normal BFF startup is unchanged.

The native host uses the actual socket peer by default and does not trust
client-supplied CF-Connecting-IP or X-Forwarded-For. The opt-in authenticated
ingress below is now assembled, while the candidate remains loopback-only.
Cloudflare's deployed business Worker stays the production/reference runtime
until an approved state-preserving cutover. No production relay, BFF, proxy,
service, startup setting or phone binding was changed by this implementation.

### Authenticated public ingress follow-up

The subsequent [real VM/proxy and transfer checkpoint](csharp-relay-deployment-20261106.md)
records completed isolated runtime checks, consistent-copy tooling, the review
correction and the outstanding bundled-runtime servicing requirement. Earlier
statements below about unperformed Nginx/VM staging are historical.

The current BFF pins its saved relay origin. Preserve that Workers.dev address
with the import-free `services/push-relay/edge.ts` transport, forwarding opaque
bytes once to a fixed HTTPS VM origin. It carries no Node compatibility flag,
DB, Firebase credential, signature/proof/rate, receipt or notification logic;
all business behavior remains in C#. It replaces caller gateway/IP authority,
retains Origin presence, refuses redirects and bounds safe JSON replies to4KiB.
`push-relay edge-check` bundles only an isolated synthetic configuration with the
locked Wrangler; logs stay local and no production config, secret or deployment
is read or changed by that command.

The optional private `Relay__IngressKeyFile` is opened without following links,
bounded and validated before opening state. An enabled gateway requires actual
loopback, exactly one constant-time-checked32-byte credential and one canonical
client IP before Core admission. Direct mode still uses the socket peer. The
separate Nginx template proposes8443 TLS and80 ACME-only, preserving existing443,
streamed signed request bytes and Core's8KiB/body/browser/rate ordering.

The original ingress behavior failed all nine first HTTP regressions in
`.local/csharp-relay-ingress-before.log`. After implementation, the fresh focused
corpus passes45 C# cases, including a real signed status through HTTP/Core/SQLite,
per-client rate isolation, invalid/missing credentials and fail-closed startup.
The four transport behavior tests and three inventory/source checks also pass;
logs are `.local/csharp-relay-ingress-final.log`,
`.local/csharp-relay-edge-tests.log`, `.local/csharp-relay-inventory.log` and
`.local/csharp-relay-edge-bundle.log`. Existing checks remain in the baseline;
the full aggregate additionally requires these methods and theory multiplicities.
All migration statuses remain pending. Independent static backend review found
no actionable defect in the ingress/edge/template/dry-run delta; it did not run
Nginx, TLS, cloud or production processes.

Actual Nginx validation, trusted public TLS and automatic renewal, VM staging,
consistent D1 export/import and one-writer activation/rollback remain operational
work. IP certificates are short-lived and the VM address is currently ephemeral;
do not claim deployment readiness from a local package or self-signed smoke.
Keep the old scheduled writer disabled after the approved switch. Never revert
to an old DB snapshot after C# accepted writes or resent uncertain deliveries.

## Evidence

`scripts/server-push-fixtures.mjs` executes the actual TypeScript implementations
with newly generated synthetic EC/RSA keys and no network. It produces 20 signature
vectors, five enrollment/replay/outcome traces and 11 actual FCM outcome vectors.
The 31 focused C# cases pass in `.local/csharp-relay-targeted.log`, including real
Kestrel ingress/rate checks, legacy SQLite import, concurrent claims, held delivery
shutdown, rotation, interrupted initialization and exact foreign-file preservation.
The unchanged nine Node relay/FCM tests pass in `.local/csharp-relay-legacy.log`.
The reverse old verifier accepts two C# signatures and reads the C# active binding
and uncertain receipt with **zero dispatches**.
The final aggregate passes all 630 C# cases, without skips, and all reverse state
readers: `.local/csharp-relay-full-server.log`. This includes the unchanged
280 command/280 branch receipt bridge, claims, saved/shared queues and restored
backup; none redispatches. These are synthetic server results, not native phone
acceptance or public relay deployment evidence.
The isolated BFF preview still passes graceful exit/private authority on 8790
with `migrationReady=false` (`.local/csharp-relay-preview.log`). The cutover gate
still refuses all 135 pending final parity requirements as intended.

Independent review findings were reproduced before correction:

- `.local/csharp-relay-review-before.log`: 26 cases, three failures for revoke,
  interrupted initialization and shutdown retention/lease cleanup.
- `.local/csharp-relay-wire-before.log`: 28 cases, three failures for UTF-16 and
  nested FCM responses. `.local/csharp-relay-depth-before.log` isolates the latter
  two failures using original TS response bytes, without test reserialization.
- `.local/csharp-relay-schema-before.log`: 31 cases, two failures for the wildcard
  underscore and view exclusion in the initial empty-schema guard.

The reviewer statically closed all findings and found no additional actionable
issue in the corrected delta; it did not run tests. The mandatory migration gate
requires the named relay journeys, theory multiplicities and current aggregate.
Full native/APK/security acceptance, the BFF push bridge/observer and explicit
cutover authorization remain separate requirements. No final parity status is
promoted by this checkpoint.
