# Automatic read recovery —2026-11-07

The owner reports that reconnecting is better but still requires pressing Retry.
Source inspection found that primary and feature observers stop after three
failures. All HTTP calls also disabled connection retries, including safe GETs
on an idle pooled HTTP/1 connection. These are confirmed client behaviors;
neither source inspection nor synthetic tests prove the exact physical-phone
failure or attribute every outage to the router.

Foreground primary/feature reads now share a capped recovery policy. Retryable
transport and408/429/5xx failures continue; waits grow1/2/4/8/16/30seconds, with
60seconds for429. Feature polls admit due reads on their existing cadence, so
their next request may be up to five seconds after the backoff deadline. Success
resets the policy and clears that source's error. The one bottom surface remains
usable while offline; recovery does not require tapping it. Certificate/hostname,
malformed protocol, permanent access and invalid bounded responses keep explicit recovery. Returning from
background starts fresh reads; retired work cannot alter the replacement owner.

GET-only pooled-socket recovery uses the same OkHttp connection pool and existing
request deadlines. All POSTs, including auth refresh, session connect, send,
answer, queue changes, upload and dictation, keep transport replay disabled.
Composer recovery only re-reads options and preserves independent settings,
drafts and pending commands. Closed bodies remain closed.

The old scheduler and controller test entry points are retained. Their former
assertion that temporary failures stop permanently after three attempts is
intentionally superseded by this explicit user request. The malformed-response
budget,429 spacing, manual join/partial recovery, revocation, cancellation and
uncertain-command assertions remain. New tests cover a real reused HTTP/1
socket closed after receipt (GET retries; POST does not),100 consecutive failures
with a finite delay cap, a prolonged multi-observer outage, recovery without a
tap, background/foreground and a mounted native chat keeping its draft/content.

Additional red checks reproduced two misclassifications before tightening the
policy: a TLS peer disconnect is not evidence of an invalid certificate, and the
pinned OkHttp fixed-length reader uses ProtocolException("unexpected end of stream")
for a truncated response. Certificate/cert-path causes and hostname/pinning
failures remain permanent; TLS disconnects and this narrow, real-socket-tested
EOF remain retryable. Even valid JSON in a body shorter than its declared length
must fail before publication, then recover on the next complete GET. Malformed
HTTP and strict response bounds remain explicit; TLS verification is unchanged.

The first full JVM run also exposed catalog-first starvation: a fast catalog
error cancelled the parallel history before dispatch. The scheduler now awaits
both guarded read results before reporting an expected failure; lifecycle
cancellation still cancels both. A dedicated test checks six immediate catalog
failures with six independently completed history reads. Existing activity,
network and failed-refresh test entry points retain their draft/permanent-key,
same-operation and independent-progress assertions; only the old finite
temporary-failure counts change under the user's explicit correction.

## Validation

`node scripts/mobile.mjs android-test` passes379 JVM tests, zero failures/errors,
and lint. The new real-socket TLS/EOF checks first failed on their intended
assertions before classification was fixed. The strict read-observation spec and
the UI runner syntax check pass.

The final `ui --composer-reference-only` passes on the hardened, signed preview
APK. Its four application-owner methods include actual mounted no-tap recovery;
session/write ownership, permanent-pairing repeats, editor/queue/goal actions,
feedback and locale checks also pass. JVM and native receipts bind feature source
6d1908586226e6fc30b7df104ce931090fa117522fafcebcefd8448ef79bf180.
The test APK SHA256 is9fa58f31984a2eb71019841364a4bf9ab0bfe366765fae36cd5ae06ec3e2c486;
the product QA APK isb748ef583dbb86234bd81158e24f6f4f28283b73ebe2eff62b0ec5aa37147ac4.
Machine evidence is in artifacts/features-jvm.json and
artifacts/ui-composer-reference/result.json, with the per-class results and
application-owner-automatic-recovery.png alongside it.

`ui --history-reference-only` also passes reading/observation ownership, quiet
refresh, one bottom recovery surface, Desktop groups, timeline, images, paging,
child navigation and live work. That checkpoint is source dea683715014586c7c39ec1692ea0ee5e05aef2e3d9875503ee1038ef125dff8,
before the final HTTP TLS/EOF classification. Its separate evidence remains in
artifacts/ui-history-reference/result.json; do not relabel it as the final source.
The final transport classification has the379-test and current native evidence
above. Security scans, dependency/SDK advisory checks and signed APK inspection
passed for the native QA build before this reporting-only documentation update.

These are synthetic API/fixture and emulator diagnostics, not physical-phone
carrier/VPN acceptance, live Codex commands or full release acceptance. No version
bump/publication was performed: the private QA output still uses0.11.34/code47
and must not be redistributed as a new version. A delivery needs its own unused
version and the exact-candidate aggregate gate, four native profiles, signed
upgrade/performance and current security evidence required by docs/tooling.md.
Production Server/Bridge, pairing, router and external services are unchanged.
