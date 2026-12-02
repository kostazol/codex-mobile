# Observation isolation audit

## Reported event and evidence boundary

The owner reported a completion notification that appeared only after opening
another chat. The confirmed chat completed on 2026-11-19 at 02:15:40.991 UTC.
The installed server recorded its exact completion candidate at 02:15:41.488,
durable admission at 02:15:48.117 and relay acceptance at 02:15:49.873.
The new diagnostic conversation started at 02:19:32. These records establish
automatic server progress before that interaction. They do not establish when
the physical phone received or displayed the notification. The owner's missing
notification remains a separate unresolved delivery/display observation.

The private correlation uses only source completion metadata and double-hashed
event IDs, without transcript text or credentials. Evidence is retained under
`.local/architecture-audit-20261119`. No notification was resent to investigate
the event, and the owner's phone is not an incidental test recipient.

## Architectural findings

Earlier corrections repaired distinct faults: native activity lost when Desktop
had no observation, missing initial active discovery, Desktop project
materialization, and unrelated broadcasts erasing a running Push baseline.
Those fixes retain their meaning. Their successful acceptance did not cover
every scheduling and catalog path.

The remaining shared failure pattern is coupling independent observations:
optional catalog/question acquisition precedes completion settlement and relay
delivery; a loaded chat's metadata precedes the readable recent catalog; and
the filtered and priority catalogs do not carry the same activity and project
metadata as the ordinary recent catalog. An exception test cannot establish
progress while a dependency is still waiting. A successful general catalog
cannot establish the filtered or priority row's equivalent behavior.

The correction isolates optional acquisition from existing follows, completion
admission and encrypted outbox progress, retains single-flight work and drains
all admitted tasks before releasing source/storage ownership. Catalog recovery
preserves valid independent rows while refusing malformed, excessive or
source-replaced data. Moving a row between catalog sections preserves its project
metadata, and project-filtered rows acquire activity without a foreground
history read. Membership snapshots and cursors remain pinned independently.

## Verification boundaries

Regressions hold individual reads rather than merely throwing immediately.
Negative controls retain exact source, turn, current-idle, queue, expiry and
deduplication fences. No completed-history replay, larger observation budget,
notification resend, credential reset or Desktop restart is a repair mechanism.

The original implementation failed twelve scheduling and seventeen catalog
cases. Corrected focused verification passed 254 cases. Normal source-bound
impact admission passed all ten selected stages, including 1425 C# cases,
136 Node cases, selected native profiles, isolated Live FCM and security.
The first FCM attempt confirmed enrollment, then failed at `pressHome()` before
test-event dispatch, although captured system transitions showed Home opening.
The unchanged test passed on the one subsequent fresh-emulator attempt. The
failed raw execution remains failed and retained; no assertion was removed.

## Installed activation and current upstream

Source `28f28338e09d72da53e39db2628ba7a5dc25de2d` is installed in package
`27d6c3de-12ef-469b-99ba-ed2628cbc897` on port 8787. The update applied once,
with a verified state backup, retained rollback package and no rollback.
Authenticated local/public readback and public PC-control exclusions passed.
Permanent pairing, startup and protected Desktop/native/JetBrains processes
were preserved. Both captured active executions continued.

Native had changed from 0.169.0 to 0.170.0. The historical fingerprint was
rejected rather than relabeled. Two isolated stdio servers with a fresh synthetic
profile and a local SSE provider reproduced the current lifecycle boundary:
the active turn survives unsubscribe, but queued work and dynamic tool delivery
need their existing ownership/drain protections. No production chat, external
provider or phone participated in that lifecycle probe.

The first unconsumed activation preflight refused a queue in the independently
owned Desktop witness. Native reported `notLoaded` for that exact thread while
the current resumed Desktop owner was active. The refined helper generation
classifies only stable complete queue snapshots with those affirmative owner
proofs as independent. Changed/unknown/Bridge-owned queues still block. Ten
queue-classification controls and the existing role controls passed. The
post-switch readback confirmed one independent queue's exact digest preserved.
A captured turn positively completed before a newer turn is legitimate progress;
queue advancement is reported separately and never called proof of delivery.

The current compact Desktop stream can omit its active turn ID. Its independent
native fallback read was labeled interrupted while the same authoritative
Desktop owner remained active. The receipt retains that limitation; it does not
claim globally interruption-free native history.

## Live acceptance and remaining diagnosis

Quiet diagnostic `913c944a` used the installed public HTTP API and documented
Desktop sender. Two native queue rows retained exact client operation UUIDs;
an exact acknowledged retry retained its receipt. The base turn and two queued
followups completed once each in distinct FIFO turns, with no early injection,
an empty final queue and unchanged composer settings.

From 03:14:15.718 through 03:15:03.309 UTC the diagnostic made no HTTP requests.
It inspected only its exact synthetic source rollout while the work completed,
then allowed ordinary settling. The first subsequent PC-only diagnostic read
confirmed the exact final automatic candidate had already appeared during that
47.591-second interval. Exact-ID production suppression prevented admission or
relay dispatch to the owner's phone. Native state positively confirms archive;
the temporary client is revoked and earlier quiet registrations are preserved.

Compatibility is confirmed for these observed installed Desktop/native 0.170.0
operations. Unit/synthetic HTTP, isolated FCM, live Desktop observation and
physical-phone display remain separate claims. For the original reported event,
private durable state also confirms admission for the single currently authorized
Push recipient and no remaining outbox row. A separate exact D1 read was
unavailable in the current cloud-authentication context. Neither this nor local
relay acceptance establishes the physical phone's receive/display time.

Server request `3360fd90-8de2-4592-8af8-09cd98aab5c1` reached ready in
3,304,620 ms from the owner message. Raw proofs, activation, current readback and
the quiet test journal remain under `.local/architecture-audit-20261119`;
`server-update-v2` identifies the successful generation. The original rejected
check and unconsumed plan remain intact, with no pending activation worker.
No APK/source publication, cloud deployment, network or startup-policy change
was performed. The reported physical-phone delay remains unresolved.
