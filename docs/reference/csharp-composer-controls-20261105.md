# C# composer controls — 2026-11-05

This slice composes GET `/v1/threads/:id/composer`, POST
`/v1/threads/:id/composer/speed` and POST `/v1/threads/:id/connect` through
Contracts, portable Core use cases, native infrastructure and thin ASP.NET Core
endpoints. It does not close the complete migration or authorize deployment.
General message/queue HTTP, goals/branch commands, transcription, push/relay,
maintenance, native/APK acceptance and host packaging remain separate work.

`server-composer-control-fixtures.mjs` executes unchanged production
`RealCodex`, `ServerCodex`, owned `DesktopCodex.connectSession` and the Fastify
speed route. Its synthetic fixtures contain 70 complete adapter cases and
22 HTTP/coercion/order/hash cases. C# output and partial native writes are compared
to those values. Native private modes retain unknown fields and UTF-16 keys but
are excluded from public options. No real Codex profile or model is used.

Reading options never resumes a session. Explicit connect coalesces only current
source work and preserves ownership when a caller abandons its wait. Native
settings populate the subsequent options read; upload capabilities append the
same unlimited chunk protocol without changing the legacy bounded upload field.
Connect keeps the legacy default 8192-byte JSON limit; speed uses 4096 bytes.
Extra connect fields are discarded, while extra speed/expected fields fail before
AJV-compatible scalar coercion. Ordered normalized bodies remain journal-bound.
Direct nullable values and singleton `[null]` have different legacy coercion.

Speed retains Desktop and direct-session selection differences, inherited opaque
mode settings and partial writes. Acknowledgement requires a fresh matching
readback; absent/changed readback stays outcome-unknown and cannot redispatch on
the same device/operation. Receipts remain device-scoped as in the existing BFF;
another phone performs its own native precondition check. Host recreation keeps
accepted and unknown results. Caller cancellation cannot release journal/state
ownership before settlement.

Review/regression evidence:

- `.local/csharp-composer-controls-before.log` reproduced stale Desktop speed
  admission after a cold catalog read. The source now reobserves owner settings
  after that read, before checking the expected selection and flex restriction.
  Other initial failures corrected new-test assumptions using actual Fastify
  coercion and the existing device-scoped journal contract.
- `.local/csharp-composer-controls-budget-before.log` isolates the connect body
  budget regression; the endpoint uses its original route budget.
- The real framed HTTP speed test blocks the Desktop writer, logs out/expires
  the actual phone, and requires zero extra headers plus durable known failure401.
  A valid second-phone intent then proves the exact three-field partial update,
  model/effort CAS, matching source readback and absence of turn/session commands.
- Nine new named journeys are mandatory alongside the prior 291 C# cases. The
  aggregate proves all 300 without skips; generic counts cannot substitute for
  these entries. The initial standalone300 preceded the body-budget regression;
  current aggregate evidence includes its fix and the unchanged required assertion.
- Independent read-only review found the stale-owner defect and missing real
  speed-writer coverage. After both fixes it reports no remaining actionable
  findings in this slice; the reviewer did not independently execute the suite.

Use `.local/csharp-composer-controls-{tests,verify,smoke,cutover,security}.log`
for separate evidence layers. Security requires its current source-bound receipt.
The current aggregate passes 640 Node tests and 50 OpenSpec items. The isolated
8790 smoke builds without warnings, verifies private authority and exits cleanly
with migration readiness false; cutover refuses 135 pending parity requirements.
The manifest remains pending until full native and compatibility acceptance;
cutover must still refuse all remaining required entries. Ports 8787/8789,
service/proxy/autostart and the phone binding are unchanged.
