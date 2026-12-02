# Authorization and private host compatibility

The new oracle uses the actual old Fastify/Auth implementation with synthetic
upstream capabilities, clock and private state. It records51 HTTP outcomes for
health, PC enrollment/devices/revoke/shutdown, phone pair/refresh/logout/session,
PC versus phone/remote authority, closed invalid fields, exact login replays,
changed-input conflicts, consumed enrollment, old access replacement and revoked
credentials. Only unpredictable generated tokens/IDs are aliased for comparison;
new token/ID formats and actual legacy raw replay equality are also asserted.

A real legacy-issued state/credential is then imported by the C# API. C# refresh
must retain host/PC/device identity, permanent credential, Unicode name and unknown
future fields. The resulting C# state is read and refreshed by the original Auth
implementation. This is a real two-direction state bridge, not parallel fakes.

These oracles reproduced and fixed migration differences:

- JSON Schema name length counts Unicode scalars;80 supplementary characters
  are valid and81 are refused. UTF-16 code-unit counting incorrectly rejected80.
- Old auth schema accepts unambiguous scalar and single-element string coercion.
  HTTP-local normalization retains closed/missing/duplicate field rejection and
  leaves the shared public DTOs unchanged. Overflow numbers become the same
  bounded literal strings; credential minimum lengths still reject those values.
- Pair/refresh bodies accept exactly8192 bytes and refuse8193 before auth. The
  scoped bounded JSON reader now enforces that actual old limit.
- Operation UUID URNs, including uppercase spelling, remain accepted/replayable;
  surrounding whitespace is refused. Use the existing Core operation validator
  here without changing the new desktop host-incarnation UUID boundary.

Failures are retained in `.local/csharp-auth-unicode-red.log`,
`.local/csharp-auth-inputs-red.log` and `.local/csharp-auth-limits-urn-red.log`.
Final focused auth/HTTP suite:18 checks pass, plus the actual old reverse reader,
in `.local/csharp-auth-conformance-final.log`. Existing checks were neither
removed nor weakened; the mandatory full C# aggregate now includes both new
conformance cases and has a minimum712 results. All nine formerly unbound
auth/host routes now have named checks in the migration manifest; final statuses
remain pending until complete exact-input acceptance and approved cutover.

These checks do not read real credentials or change production. Final security,
native/host acceptance, complete manifest audit and the guarded handoff remain
separate requirements. Do not reuse the earlier native checkpoint after changed
inputs as final cutover proof.
