# C# relay deployment preparation — 2026-11-06

**Historical, unselected investigation (ADR 067).** The owner keeps the existing
Cloudflare Worker on its current code, with D1/Firebase/origin/tariffs unchanged.
No VM deployment or public relay replacement belongs to the current PC migration.
The observations below remain evidence of private tests, not active rollout work.

## Real VM and proxy checks

The existing selected Google Cloud VM is accessible using the explicitly approved
temporary key and independently verified SSH host identity. A source/file-hashed
Linux x64 package was staged in a new private user directory. Actual disabled and
enabled synthetic C# processes returned503/403/401 and a signed200 status through
the original protocol and private SQLite; both owned processes drained on SIGTERM.
No Firebase send, public listener, system package install or existing service
change occurred. `.local/push-relay/gcp-stage-result.json` identifies the exact
package and source; its private access metadata is not shipped.

The VM's Ubuntu Nginx package was downloaded, checked against APT's package hash
and extracted under that same private directory without installation. The actual
deployment template was rendered only with owned loopback ports/paths and an
explicitly trusted synthetic certificate with the correct loopback SAN. Actual
`nginx -t` and HTTPS→C# checks passed: signed status200, empty/present Origin403,
wrong key403,8193-byte body413, Core JSON404, ACME-only path200 and two graceful
exits. `.local/push-relay/gcp-nginx-result.json` binds this narrow proof. This is
not public CA trust, Worker egress, renewal, FCM or physical-phone acceptance.

## Actual C# Google provider check

The production `FcmTransport` was separately built and exercised on Windows with
the existing ignored Firebase sender credential. Google OAuth returned200. A
test-only delegating handler admitted only the two fixed Google endpoints and
forced `validate_only=true` on FCM; a deliberately invalid registration token
then returned400 `INVALID_ARGUMENT`, which the production transport reported as
the expected delivery failure. No notification, Worker mutation or D1 write was
performed. The local test evidence records endpoint and status codes plus
assembly and source hashes. The handler and console project are isolated test
tools.

This establishes current C# OAuth/FCM access and error propagation using the
existing account. It does not establish a successful device delivery, VM egress,
public TLS or production activation. The provider's [send API](https://firebase.google.com/docs/reference/fcm/rest/v1/projects.messages/send)
defines the validation-only option separately from delivery.

## Consistent state transfer

`scripts/server-relay-state.mjs` prepares15 specifically owned BEFORE INSERT,
UPDATE and DELETE triggers covering every business table. The plan has a fresh
UUID, explicit install/remove SQL and no automatic execution. A final capture
must verify every exact trigger before it can report `sourceWriteFenced=true`.
Partial, altered or undeclared fences fail. This blocks old scheduled mutations
and late receipt updates at the DB boundary; it does not cancel an already started
FCM call. Preserve its previously reserved uncertain delivery without resend, and
disable/drain the old business Worker and schedule before activating a new writer.

Capture uses only fixed SELECTs and never inherits raw stdout. It casts INTEGER
to TEXT inside SQLite before D1's JSON number codec, preserving the complete Int64
range. The fresh private copy executes only checked-in application schema and
parameterized values, compares all rows after insertion, checks integrity, flushes
the DB and publishes a token-free count/hash manifest. Existing directories are
refused. Unfenced inspection copies remain explicitly nonfinal; copying is not
activation. Source SQL is compared, never executed. The known D1 metadata tables
`_cf_KV`, local workerd's `_cf_METADATA` and `d1_migrations` remain provider-owned;
every other application object must match, including unknown `sqliteX…` objects.

The review's literal-prefix defect was reproduced in
`.local/csharp-relay-state-review-before.log`: LIKE treated `_` as a wildcard and
hid an actual `sqliteXforeign` table. A shared `NOT GLOB 'sqlite_*'` query now
preserves it in the inventory and refuses the transfer. The original checks plus
real table/view/index and unknown-provider-prefix regressions pass. Actual local
workerd initially exposed its different metadata representation; its positive
was reproduced before adding that exact provider table, without a blanket prefix
exclusion (`.local/csharp-relay-state-provider-before.log`).

Four Node transfer journeys pass, along with46 focused C# relay/ingress cases.
The new mandatory C# case consumes the actual transfer tool's frozen legacy-format
SQLite and retains proof/token, request replay, accepted/uncertain/unknown outcome
and Int64 counter semantics with no dispatch. The aggregate requires at least734
cases. Actual local workerd/D1 verifies all15 fences, refusal of late receipt,
scheduled cleanup and enrollment writes, unchanged rows and owned thaw. Proofs:
`.local/csharp-relay-state-tests.log`, `.local/csharp-relay-ingress-final.log` and
`.local/csharp-relay-fence-workerd.json`. Independent static review closed its P2
and found no further actionable transfer defect; it did not run processes or cloud.

The real D1 was also read through the query API and copied locally with exact
row/count hashes, without cloud mutations. Its record in
`.local/csharp-relay-live-copy.json` deliberately says `sourceWriteFenced=false`;
it cannot be used as the production transfer. Wrangler's `--file` selects the
provider import API; the first SELECT inspection was refused there. The dedicated
capture uses `--command` query API and succeeds without changing authorization.

## Remaining operational and release gates

The [servicing block](csharp-dotnet-servicing-20261106.md) updates SDK/runtime to
10.0.403/10.0.14 and closes the missing bundled-component evidence. Current Linux
release2ada91cb contains those serviced components. The preceding runtime12
release is historical and must not be activated. The current full server aggregate
passed687 Node,734 C# and50 specification checks at source157db6d1; central security
passed at the servicing checkpoint and needs refreshing for the later hosting files.

The package now includes separate relay/Nginx units, a private LoadCredential
layout,75-second drain, ACME-only bootstrap, a twice-daily persistent renewal timer
and a lineage-scoped reload hook. See `deploy/push-relay/OPERATIONS.md`. Actual VM
Nginx first reproduced a compiled default dependency on `/var/lib/nginx/body`.
Both configs now give all five temporary directories explicit own runtime paths;
the VM test no longer injects substitute temp directives. Static re-review is
clean, and the updated private VM test passes bootstrap→TLS on the same master,
failed-certificate continuity,4 unit/timer parsing, hook isolation/error status,
credential-path precedence, signed HTTP and two process drains. No service was
installed, and no public certificate, FCM dispatch or production activation occurred.

The existing VM/IP/public Worker address remain selected. The request to prepare
permanent services, a scoped8443 ingress and optional same-IP reservation received
a clarification question, not approval. Do not infer authorization from it.
The [current-state reverse-transfer tool](csharp-relay-rollback-20261106.md) now
consumes actual C# offline snapshots and prepares/verifies private provider-bound
guarded D1 batches. All8 focused transfer/rollback checks and independent re-review
pass, including the reproduced/fixed immutable WAL-snapshot issue. Actual remote
application/rollback and stopped-source freshness remain operational acceptance;
local D1 binding success does not establish remote REST transaction semantics.

Trusted public TLS and automatic renewal, persistent supervised relay hosting,
the narrowly scoped ingress firewall when needed, fixed-origin edge egress,
approved live DB fencing, fresh consistent export/import, one-writer activation
and current-state rollback remain operational work. Production BFF8787, its phone
binding, VPN443 and the existing Worker/D1 remain unchanged. Current final aggregate,
native/security receipts and every migration status remain pending; no scope is
removed because a staging or transfer check passed.
