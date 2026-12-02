# C# chat lifecycle checkpoint — 2026-11-05

This adds creation, rename and message-bound branching to the isolated C#
candidate. It does not close the complete migration or authorize switching the
running 8787/8789 hosts. All 135 manifest requirements remain pending until full
state, native/APK and deployment acceptance.

## Implementation boundary

`Core/Commands/ChatLifecycle` owns ordered legacy create/rename intents and the
existing command/branch journals. ASP.NET routes preserve authenticated closed
schemas, 8192-byte bodies, native IDs and the old operation identities. The
Infrastructure chat module uses the existing native RPC rather than a Node
business proxy or Desktop navigation. The facade advertises each action only
when that module is composed. The branch journal joins host shutdown before the
state lease is released; the native module closes admission synchronously,
bounds owned work and drains it without disposing borrowed session/catalog state.

Creation takes a current server-known project and optional originating chat.
Only trusted project roots determine cwd/runtime roots. Linked parent directories
remain supported; unavailable folders and changed project membership refuse
before native creation. Explicit thread/start is followed by thread/name/set to
materialize the persistent empty chat. No model turn or source resume is started.
The shared session settings reader remembers the original native result without
dropping private collaboration settings or optional fields.

Rename retains the original identity and project. An uncertain result can be
confirmed by exact name readback and journal settlement without repeating the
native mutation. Cache invalidation is observational: an obsolete source cache
cannot turn an already confirmed create/rename into a terminal command failure.

Branching verifies canonical assistant-item membership with bounded cursor
traversal, preserves the whole selected native turn and rejects invalid source
or destination context. The original branch journal durably records dispatch and
the created ID before later context verification. An incomplete known destination
retries readback only; an unknown native creation never forks again. Source
history, execution ownership and goal controls remain separate. In particular,
this does not add the explicitly deferred goal-fork fallback.

Final device/source/lifetime checks run at the actual native writer. For forks,
`BranchNotDispatched` is constructed only by the initial/local final-check callback
before the RPC marks the frame dispatching. The journal can therefore retain a
known refusal after its durable reservation while leaving real post-send errors,
partial dispatch and lost acknowledgements uncertain. Creation also distinguishes
a refusal before thread/start from uncertainty after its acknowledged first step.

## Comparative and boundary evidence

The unchanged production TypeScript adapters supply 90 synthetic Desktop/session
traces. Actual Fastify admission supplies 80 cases, including original-order
hashes, URN/array coercion, Unicode, domain errors, 8192/8193-byte boundaries,
exact rename confirmation and known-destination recovery. These traces are not
real Desktop ownership acceptance.

Production Kestrel -> Core -> native-facade journeys exercise eight ordinary,
unconfirmed-readback and lost-ACK paths, then reopen the same durable state with
zero repeated native writes. A real native disconnect initially exposes the
existing reconnect gate (503), or the retired rename scope (409); the test
explicitly advances only its synthetic monotonic clock beyond the existing
maximum backoff before checking the same receipt. It does not retry creation.

Queued-fork tests use a real paired phone's authority, authenticated Kestrel,
durable dispatch checkpoint and a held JSONL writer. Device revocation/expiry produces zero
fork frames and a known journal failure. Six further checks capture actual phone
admission and hold the writer before the first create, second materialization,
and rename step. The second creation step remains uncertain after the first ACK;
the original RPC connection stays usable. Three close/admission journeys hold
all 16 prepared workers, refuse excess/late work synchronously, drain with zero
native mutations/checkpoints and retain borrowed read resources.

Actual public native-facade capabilities and accepted HTTP receipts are exported
to `contracts/fixtures/csharp-lifecycle.json`. The reverse verifier requires exact
agreement with that artifact; three native controller journeys consume it for
create, rename and branch/Back, preserving source drafts, attachments and IDs.
These JVM checks supplement the old accepted feature journeys; no existing check
or positive capability was removed. Full Compose/physical/native migration
acceptance is still pending.

Independent read-only review reproduced and corrected:

- Unmatched UTF-16 in a fork request was rejected by ordinary JsonElement
  serialization during hashing. `.local/csharp-lifecycle-utf16-before.log`
  records the HTTP failure; the hash now uses the existing LegacyJson codec.
  The old 280 branch receipts and reverse legacy reader remain mandatory.
- Oversized request whitespace and post-start revocation:
  `.local/csharp-lifecycle-admission-before.log`, 2 failed/382 passed. The old
  8-KiB bound and explicit start-acknowledgement phase are now preserved.
- Confirmed cache invalidation and queued fork refusal:
  `.local/csharp-lifecycle-review-before.log`, 4 failed/384 passed. Both cache
  cases and real device-revoked/access-expired native-writer cases now pass.

Fixture evaluation order, a task-handoff race, and the initial reconnect-status
assumption were test-harness observations, not claimed product fixes. The private
boundary fixture observation log retains them separately. The repeated static
review found no remaining actionable issue in this slice; the reviewer did not
execute gates or certify complete migration readiness.

The first aggregate run canceled its foundation wrapper after120s even though
its TRX contains398 passed results: fixture creation began11:21:31UTC and the
native runner ran11:22:27–11:23:33UTC. Generation and runtime together exceeded
the former shared budget. The existing named foundation entry now awaits three
individually bounded120s subgates (generation, mandatory runtime, reverse readers)
under a370s parent watchdog. The native subprocess still has its110s limit;
all required names, assertions, no-skip checks and reverse-reader checks remain.
No native delivery deadline changed. The canceled aggregate log is retained
privately as `csharp-lifecycle-aggregate-timeout-observation.log`.

The mandatory C# gate now requires 398 cases and the eight lifecycle journey
names. Use current terminal results from `.local/csharp-lifecycle-test.log`,
`csharp-lifecycle-verify.log`, `csharp-lifecycle-android.log`,
`csharp-lifecycle-security.log` and `csharp-lifecycle-smoke.log`, plus current
source-bound JVM/security evidence. `csharp-lifecycle-cutover.log` must continue
refusing the 135 pending requirements.

Remaining full-goal work includes PC saved-queue recovery/maintenance, bounded
storage growth, dictation/transcription, push and public relay, diagnostics,
portable host/tray packaging, complete durable/native/APK parity and the approved
final data-preserving switch. Existing servers, service, proxy, startup and phone
binding remain unchanged.
