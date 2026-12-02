# Source authority before request body parsing

Independent senior backend review identified a source-change window in the
HTTP composition. Command body-normalization filters ran before SourceFence's
first source capture. A request that began on A could finish uploading on B,
capture B and then pass the existing final writer fences for B. This affected
normalizing command routes, not a missing final native writer check.

`RequestSourceCapture` now runs after HTTP authentication/authorization and
before mutation endpoint binding/body reads. Explicit `WithSourceFence()` metadata is
applied to every previously fenced endpoint/group. It captures the original
epoch and native source incarnation. The endpoint filter verifies that original
authority, generation and phone again before entering a mutation handler and
after the handler; the final native writer checks remain. Read-only GET/HEAD
retain source capture at their existing endpoint filter after closed-query
validation, avoiding native reads for invalid queries and extra polling reads.

The source-independent Desktop controls, configured refresh, login/logout and
private liveness/devices/revoke/storage/readiness/shutdown paths keep their
existing policies. Trusted-PC storage maintenance retains its special
source-aware conservative-pass semantics. Group metadata covers push and
diagnostics without treating unrelated routes as children of those groups.

The actual Kestrel test holds the server-side request body before its first read.
Before the correction, account and same-account generation changes both returned
200 instead of409 (`.local/csharp-source-body-red.log`). After correction they
refuse without dispatch or even a journal reservation. Revocation still returns
401; an unchanged held request succeeds and dispatches exactly once. The
published endpoint inventory separately requires metadata on all sensitive
routes and its absence on intentional exceptions. All four theory rows are
mandatory in the aggregate.

The targeted `.local/csharp-source-body-focused.log` passes10 cases, including
the five persistence cases. Its added C# lease-recovery case uses an actually
exited synthetic provider and concurrent starts, then checks snapshot exclusion,
foreign-owner preservation, abandoned snapshot refusal and recovery-guard
retention. This closes the previous TS-only positive recovery coverage; it does
not relax live-owner safety or remove a production lease.

Senior backend re-review found no further actionable issue in this delta.
Independent Android review found no actionable issue in its current changed
coordinator/voice/DTO/queue/history scope. Both reviews were static, not substitute
native/runtime evidence. The mandatory full C# aggregate now requires at least719
passed cases with the named new checks and all four held-body outcomes. Final
parity, security, native and deployment acceptance remain separate requirements.

The canonical fresh-corpus aggregate now passes all719 C# cases and every legacy
reverse reader, alongside host/CLI/package/path and handoff tests (30 Node runner
results, none failed/skipped): `.local/csharp-current-runtime-aggregate.log`.
The earlier five invalid-GET native-read regressions are fixed without changing
their assertions. Reusing the mutable corpus was rejected as invalid evidence;
the accepted run regenerated it through the canonical runner.

The current isolated8792 Bridge release also reports ready through CLI and real
Desktop reads: session, thirteen catalogued chats, projects, one quota bucket and
known context. Permanent preview keys survive, the temporary device is revoked
and its subsequent request gets401. No model/consent command, Desktop launch or
production cutover occurred. See `.local/csharp-preview-current-real-read.json`.
This is real-source read acceptance, not final native/security or production proof.
