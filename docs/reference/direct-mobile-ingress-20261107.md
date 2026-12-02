# Direct C# mobile listener

ADR068 implements the owner's2026-11-07 instruction to remove the PC Nginx hop
from the mobile public ingress. The router keeps HTTPS and the existing hostname;
the portable C# runtime can serve that edge directly. No Android wire API or
server-state format changed, and no cloud resource or tariff was modified.

## Implementation and checks

`ServerSettings.MobileListener` and the same optional Bridge setting contain an
explicit unicast `Address` and up to16 distinct literal `AllowedPeers`. Defaults
remain loopback-only. Configuration rejects wildcard, loopback, multicast,
nonliteral and ambiguous/duplicate peer choices. The optional edge-facing
listener uses the existing server port; control/readiness still use loopback.

`MobileIngressBoundary` runs before authentication and source/body admission.
Non-loopback requests must match the selected local interface and actual socket
peer, and may reach only `/v1` or `/healthz`. It strips PC authority/web cookies.
Other paths, missing addresses and untrusted peers receive404. Forwarding headers
do not establish authority. The existing PC handler additionally requires both
local and remote loopback plus the existing PC credential.

Full C# regression passed766/766 with zero skipped tests, including32 new direct
ingress/configuration/pipeline cases. The portable Bridge passed21 behavioral
checks. An earlier new configuration test failed because its temporary folder
had not been created; its setup was corrected and a fresh complete legacy corpus
and full C# run passed. No existing assertion was removed or weakened. The shared
HTTP fixture now explicitly supplies both socket addresses, matching real HTTP.

The packaged preview on8796 used separate state and admitted only this PC's own
LAN address for local validation. Actual current-source catalog, Desktop-projected
history, activity, questions, queue, composer and status passed through the LAN
listener. Pairing, private-route denial even with PC credentials, and revocation
passed. Preview was then drained; production8787 remained its original process.

## Deployed production configuration

```json
{
  "mobileListener": {
    "address": "192.0.2.10",
    "allowedPeers": ["192.0.2.10"]
  }
}
```

For direct console hosting the same object belongs under `Bff`. Windows Bridge
forwards it to the same runtime; future Linux service hosting uses that runtime
without platform-specific business logic. The existing firewall is restricted
to the router's TCP access to192.0.2.10:8787; the application enforces its peer
and route boundary independently. Do not replace this with a wildcard bind or
blind forwarding-header trust. The HTTP LAN hop assumes the selected HTTPS edge.

Current topology:

```text
APK -> existing router HTTPS -> C#192.0.2.10:8787
                                PC control127.0.0.1:8787
```

## Deployment checkpoint

Activation completed2026-11-07 after the owner requested another UAC prompt and
confirmed the Windows operation. The initial unconfirmed launch was cancelled
without stopping production. The subsequent transition completed with no rollback.
At postcheck the same C# process81284 owned both127.0.0.1:8787 and192.0.2.10:8787,
under Bridge79796. PIDs are observations; use current CLI status and the stable
descriptor for lifecycle operations.

The private operation plan is selected by
`.local/operator-evidence`, package`ffa9ba16`, with366 hashed
package/configuration files and a successful preview receipt. The stable
`.local/operator-evidence` now selects that package and its production
configuration. Its current-user login startup entry was updated and read back.
Private helpers are
`.local/operator-evidence`, `port-transition.ps1`, `update-startup.ps1` and
`.local/operator-evidence`. They are operation artifacts, not PC business
sidecars or a new service.

The switch used the existing tested handoff transition, verified the known
owner/package, drained that Bridge, took and verified an offline C# snapshot,
started the new controlled Bridge, checked permanent keys and authenticated public
API, and updated the stable descriptor/current-user startup. The snapshot contains
47 files and38 completed attachments with no missing allocations. The original
`operations.json`, `mobile-queue.json` and `queue-claims.json` were byte-identical
at postcheck. Both SQLite archive tables and all ten archived receipts were
logically identical; a SQLite backup can differ in file header bytes. Rollback uses the
old C# runtime with CURRENT state, never a restored pre-operation journal. The
elevated helper can restore only its exact old mapping when activation fails and
no LAN listener owns that address; it never takes over a foreign listener.

After activation, the mobile gateway block and18787 Docker publication were
removed. All42 public health probes succeeded while the now-independent shared
gateway was recreated, proving that the public mobile path does not depend on
that container. Its five other ports, pinned image and applications were retained;
OpenChamber health and DuckDNS/next-nginx mobile compatibility still passed.
The mobile Windows portproxy is absent; unrelated10022/2443 mappings remain.
An external-network check returned health200, unauthenticated session401 and
private readiness404 with successful TLS verification and no credentials or VM
changes. Codex was not restarted, and the frozen Node runtime/service remains
stopped/Disabled.

Private receipts in the selected release include `activation.json`, `result.json`,
`seal.json`, `preview-result.json`, `public-postcheck.log`, `proxy-cleanup.json`,
`archive-preservation.json` and `external-postcheck.json`. The snapshot is
`.local/operator-evidence`. Retain it privately.
The original C# package0166f377 is a runtime fallback against current state;
restoring its old proxy topology is a separate deliberate action, not a reason
to rewind state or execute a historical Node migration rollback blindly.

The separate Android screenshot identified a generic transport `IOException`
("Connection unavailable"), not an HTTP/schema diagnosis. The APK's existing
three-failure read exhaustion and stale/idle mobile connection behavior were not
changed or certified fixed by the listener/decoder tests. Keep that distinction
when accepting a physical-phone return-from-background check.
