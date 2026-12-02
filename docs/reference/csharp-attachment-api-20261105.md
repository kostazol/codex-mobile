# C# attachment HTTP and native media slice — 2026-11-05

Status: implemented with synthetic Windows acceptance. This does not establish
full migration readiness, APK acceptance or permission to change either running
Node deployment. All 135 migration requirements remain pending.

The shared ASP.NET composition registers the five legacy/chunk upload routes and
authenticated historical binary reads. Storage, capacity and retention remain
portable Core use cases. HTTP owns bounded JSON parsing, legacy normalization,
device/source admission and headers. Infrastructure owns exact native item
acquisition and private no-follow byte reading. No Node runtime is used here.

Uploads retain their permanent PC/device namespace across Codex account changes.
Authorization and the captured source epoch are checked before each admitted write
and before a successful response. A request waiting for capacity cannot write
after source change or device revocation. Metadata failures produce owned retryable
503/507 errors without exception text; the exact operation can recover. Shutdown
drains admitted attachment work before releasing the private state lease.

Historical reads validate exact thread/turn/item identity, generation and budgets
before deriving provenance and retaining paths already owned by the upload store.
The phone cannot select a path or URL. Binary bytes pass device/source checks after
reading and stay out of JSON diagnostics. Two concurrent HTTP reads are allowed;
cancellation and shutdown drain owned work. Real loopback Kestrel tests preserve
item IDs containing encoded slashes/percent signs and reject bare `?`/queries.
Unicode filenames use encoded UTF-8 Content-Disposition.

## Compatibility evidence

The unchanged TS createBff, authorization and store supply seven cases / 80 HTTP
steps through scripts/server-attachment-api-fixtures.mjs. C# compares exact status,
response and durable metadata for transfers/chunks/completion/replay, scope,
raw field order, cancellation, limits, unsupported sources and wire normalization.
Names include Russian, 160 astral characters and lone UTF-16 surrogates.
Case-insensitive UUID URNs remain valid without altering their original receipt
key/hash. Independent review found that positive-input gap; the new oracle must
first fail against the old C# UUID check, then pass against the corrected one.

Fastify/Ajv removes additional fields and coerces supported scalar inputs before
hashing. AttachmentWire keeps this behavior at the HTTP boundary; Core still gets
a validated closed shape, preserving surviving input property order. Duplicate
JSON keys remain refused by the previously accepted C# parser boundary.

One validator hole is explicitly **not** claimed as matching: the old server accepts
the strings `Infinity` and `1e309` as nullable sizes. The oracle records its 200 and
allocation; C# must return 400 with no allocation. Non-finite size must not silently
become a valid null/unknown size. Unsupported content types retain the foundation's
415, while legacy-supported text/plain produces invalid_request. Lone-surrogate
historical header names use a well-formed replacement instead of an encoding throw.
These bounded corrections are separate from accepted positive file workflows.

The 195-case C# suite includes actual NativeRpc framing with synthetic peers,
upload→native item→binary retention across expiry, revocation/account changes,
wrong identities/hash/item count refusal, two-reader cancellation, real Kestrel
2 MiB legacy upload and streamed 512 KiB chunk, unknown-length body limits,
capacity/admission races, 503/507 recovery and source/store/lease drain. Named gates
require these journeys, not just counts. The existing bidirectional journal bridge
still requires 280 commands/280 forks, zero redispatch and five known readbacks.

Current aggregate/security/process evidence is separate in
.local/csharp-attachment-api-verify.log, .local/csharp-attachment-api-security.log
and .local/csharp-attachment-api-smoke.log. Missing or failed receipts do not become
acceptance. Independent read-only review found the UUID-URN compatibility gap;
the actual-TS regression failed against the original check, and re-review closed
the corrected validation. No other actionable findings remained in this slice.
The UTF-16 oracle also reproduced a JsonNode.DeepEquals harness exception; the
reviewed canonical comparison still compares every response/state value, sorting
only object keys while preserving arrays and exact UTF-16 strings.
Full history/lazy acquisition and observation-driven retention/maintenance,
metadata growth, Linux execution and affected APK journeys remain pending.

Primary references consulted:

- [Ajv coercion](https://ajv.js.org/coercion.html)
- [Ajv additional-field removal](https://ajv.js.org/options.html#removeadditional)
- [WebApplicationFactory.UseKestrel](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.mvc.testing.webapplicationfactory-1.usekestrel?view=aspnetcore-10.0)
