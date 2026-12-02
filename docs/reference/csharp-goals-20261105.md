# C# goal API checkpoint — 2026-11-05

This is a synthetic migration checkpoint, not complete migration acceptance or
permission to switch either running Node host. ADR 065 and the full migration
manifest remain authoritative; all 135 requirements remain pending.

## Composition and compatibility

`Contracts/Goals.cs` preserves the existing goal page and mutation contract.
`Core/Goals` owns query budgets, validated ordered command intents and the shared
operation journal. `Infrastructure/Codex/Composer/NativeGoals` owns read-only goal
observation and explicit native session mutations. ASP.NET endpoints normalize
the established closed Fastify schema before command hashing and capture device
and source authority without retaining an HTTP request in admitted work.

The composed source supports create, edit, pause, resume and remove where the
existing session adapter does. Revision inputs retain the original control
fields, optional createdAt, exact UTF-16 values and property presence; changing
usage counters alone does not invalidate an editor. File-backed or clipped goals
retain their edit restriction and their supported remaining actions. Unknown
source data cannot be reported as an empty/cleared goal.

Desktop-owned goals remain visible with the same unavailable reason and no
mutation actions. Explicit mutation refuses immediately after owner observation,
without reading goal contents or trying to resume another writer. Android retains
its localized PC continuation guidance. No goal fork fallback, prompt substitute,
owner takeover or additional upstream API investigation was added.

Only explicit session mutations reach thread/resume and thread/goal/set or clear.
They serialize per chat under bounded owned admission, compare a fresh goal
revision before and after session preparation, and recheck source/device/lifetime
at the actual native JSON-line writer. Post-dispatch confirmation failure stays
uncertain. The existing command journal controls exact replay, including after a
host restart; a disconnected HTTP waiter cannot abandon admitted settlement.
Goal actions do not submit ordinary messages or modify the saved/shared queue.

## Independent evidence and review regressions

`scripts/server-goal-fixtures.mjs` calls unchanged production TypeScript goal
projection, ServerCodex/DesktopCodex adapters and authenticated Fastify routes.
It supplies 20 projection vectors, 46 native adapter traces and 30 HTTP admission
cases, including ordered/coerced/URN inputs, explicit error bodies, lost readback,
concurrent edits, usage-only changes, file-backed controls and opaque Unicode.

The production C# source and Kestrel serialize 26 goal pages for the Android
contract fixture. The verifier requires those actual public pages to match the
committed fixture; native controller tests consume that same fixture and retain
positive controls, Desktop guidance, the message draft and attachments.
Native command HTTP journeys cover all five supported actions plus known and
uncertain outcomes, exact receipt replay and a fresh host using preserved state.
Both set/clear paths are tested behind the actual queued JSON-line writer with
revoked/expired authority. Bounded shutdown drains held preparation and refuses
late dispatch. These synthetic/JVM checks do not replace Compose, microphone,
physical-phone or real original-owner acceptance for the full migration.

Independent read-only review identified the following reproducible defects:

- An initial Desktop mutation performed an unnecessary goal/get before refusing.
  `.local/csharp-goals-desktop-before.log`: 1 failure, 367 passed. The mutation
  path now refuses before goal/get, including failing/invalid goal sources.
- The new revision parse accidentally used depth 64 rather than the native
  reader's 128. `.local/csharp-goals-depth-before.log`: 3 failures, 365 passed.
  It now uses the existing bounded revision codec; a 70-level opaque createdAt
  retains the old hash and normal public page.
- HTTP error comparison now includes error/retryable on initial and repeated
  requests and exact owned domain error bodies. A nonempty root array must retain
  the legacy invalid_goal pre-validation result rather than invalid_request.
  `.local/csharp-goals-wire-before.log`: 1 failure, 379 passed; the wire
  normalization now preserves that result before validating the root type.

Initial fixture compile/comparer observations are separate from product defects:
JsonElement.DeepEquals cannot compare lone UTF-16 surrogates; exact canonical
LegacyJson comparison retains those values. The custom writer peer must allow
initialize/initialized while refusing unexpected command frames. Those observations
are retained in the private goals fixture logs, not described as runtime fixes.

The current required C# gate contains 380 cases and names each of the eight goal
journeys explicitly. Final slice gates use `.local/csharp-goals-test.log`,
`csharp-goals-verify.log`, `csharp-goals-android.log`, `csharp-goals-security.log`
and `csharp-goals-smoke.log` under `.local`. Require successful terminal results
and current source-bound security/JVM receipts; a source edit invalidates them.
`csharp-goals-cutover.log` must still report all 135 pending requirements.

## Remaining goal scope

Creation/rename/message-fork HTTP composition, PC queue recovery and maintenance,
storage growth, dictation, push/relay, diagnostics, C# tray packaging, complete
durable-state/native/APK acceptance and the explicitly approved final switch are
still separate pending work. Existing 8787/8789, the installed service, proxy,
startup and phone pairing remain unchanged.
