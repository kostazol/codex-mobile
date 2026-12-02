# Automatic Push reliability audit

## Reported completion and evidence boundary

The reported chat's latest turn had completed. Its event digest was absent from both
stored Push entries' local admission receipts and the encrypted outbox. Both
entries were marked active; one matches the currently authorized paired phone,
and the other is a historical entry with no current device authorization. The
authorized phone's event is absent. This establishes a failure before relay
dispatch for this event, independently of the retained historical entry.
Readiness was healthy and its aggregate Push exception counter was zero.

Read-only probes referenced the exact installed assemblies. The chat was second
in the current catalog, its complete native/Desktop queue was empty, and its
latest native turn was completed with process-local `notLoaded` metadata.
Desktop independently provided a current resumed/idle snapshot containing the
same completed turn. All fifteen retained history turns were completed, without
conflicting duplicates. Two independent exact-event idle verifications passed.
The installed source was `4617e20`, activated on 2026-11-13 at 18:07 UTC; the
reported turn ran well after startup. No prompt or notification was sent during
these probes, and Desktop and production state were preserved.

The production observer did not retain its historical in-memory transition or
callback order. These current reads cannot prove which historical race occurred.
A remote D1 SELECT was attempted but the existing Wrangler session was not
available in this environment. No remote receipt result or phone receipt is
claimed. Private IDs, exact digests and raw diagnostic output remain under
`.local/push-incident`, outside repository fixtures.

## Corrected failure paths

| Failure | Correction and retained boundary |
| --- | --- |
| Completion removed before final proof or durable persistence | Retain the candidate until successful guarded admission. Retry within its original thirty-second window, with fresh queue/source/turn checks. Same-turn idle callbacks can refresh the candidate during admission. |
| Desktop tracking accumulates thirty-two old chats | Reclaim eligible cold idle/unknown interests, invalidate their guards and drain their follows. Prefer cold background interests for retirement, and protect active/input/queued work and the completion verification window. |
| Native tracking evicts a newly completed chat before settling | Protect the recent completion through its existing verification interval, without expanding the observation budget or replaying history. |
| Native progress is hidden by an earlier Desktop frame | Retain the exact observed native turn witness independently of Desktop runtime authority. Unloaded native metadata still cannot establish global idle; admission requires fresh same-turn Desktop proof. |
| Google OAuth fails before FCM dispatch | Typed known non-delivery releases the relay reservation so the PC can retry. It no longer returns an uncertain receipt for an event that was never dispatched. |
| FCM rejection has malformed or unreadable response data | The explicit failure status still establishes rejection; bounded parsing failure cannot turn it into an uncertain success. Network loss after dispatch and malformed success remain uncertain and are not resent. |
| FCM rejects an obsolete token before a replacement is confirmed | Explicit `UNREGISTERED` releases only the undelivered event's claim. A confirmed replacement token can retry that same event; accepted and unknown dispatches remain deduplicated. |
| Same-key token renewal temporarily marks a confirmed phone inactive | Retain encrypted rows through their original expiry, continue observation/admission during the bounded proof allowance, and wait for confirmation before relay dispatch. An inactive head row cannot block another phone. First enrollment and key replacement retain their proof requirements. |
| Remote binding disappears while the PC still reports active | Only explicit `binding_unconfirmed` during send makes the current registration inactive and exposes existing setup recovery. Generic failures retain it; permanent pairing and keys survive. |
| Local outbox or receipt budget is full | Report a retryable `push_outbox_full` admission failure instead of successful queueing. A retained completion can retry after capacity returns; partial per-device progress retains durable deduplication. |
| Android disables only one notification channel | Settings expose each channel's actual system block and its system settings. A blocked completion channel disables its test, while input delivery and registration stay independent. The app does not override the user's choice. |
| An active registration hides an automatic transport failure | A known server-reported delivery problem has its own localized warning. Failed status reads preserve the last known warning; fresh healthy status clears it without requesting new credentials. |
| Android notification posting fails after receipt validation | Store the seen receipt only after posting succeeds. A bounded unique local worker retries the existing encrypted event with the same notification ID; each attempt revalidates pairing, local intent and expiry. It does not resend through FCM or retry invalid ciphertext. |
| Initial receipt cannot read private state temporarily | Stage only a bounded encrypted event envelope. Preserve any captured intent; unknown initial intent still requires full current pairing/key/expiry validation. Enrollment messages are excluded, and no plaintext or key enters the work queue. |

The relay correction applies to both the existing TypeScript Worker source and
the retained C# implementation. It does not authorize a hosting migration.
The intentional internal baseline change wraps bounded OAuth parse/timeout errors
in a typed authorization failure while retaining the original inner cause and
the existing size/time limits. Public relay and encrypted event schemas stay
unchanged. Existing test names and unknown-dispatch controls remain in place.
The frozen `uncertain-invalid` Bridge trace formerly deleted its inactive
undelivered row on the next tick. The corrected assertion intentionally retains
that exact prior row until its original TTL or an explicit removal boundary,
while comparing every other frozen state field, status and call unchanged.
Separate regressions cover successful same-key renewal, continued new admission,
other-phone progress, first enrollment, changed keys and proof-window expiry.

A final publication-order review reproduced eight expiry/frame cases and two
delayed raw-native callback cases before their corrections. Dependent metadata
refresh retains the first monotonic thirty-second window and current frame;
it cannot revive an expired event or replace a newer completion. Genuine raw
completion retires obsolete fusion state. Raw-native callbacks also fence the
completion publication generation, while a same-turn Desktop handoff remains
valid. All 240 final focused Push/Bridge/relay/verification cases passed with
fresh matching fixtures. The owner subsequently requested a combined release
with the Desktop writer handoff. Its final normal validation covers both
changes from one frozen source and records its own immutable execution.

The PC-only `GET /internal/push` route exposes a process-local ring of at most
128 stage/reason observations and aggregate counters, independently of native
source availability. Event identifiers are hashed again; source IDs, titles,
transcripts, payloads, device material and raw exception messages are excluded.
The existing loopback socket and PC-admin authentication are required. Mobile
credentials and the LAN listener cannot read it. Admission refusals and relay
accepted/uncertain/retry outcomes can now be distinguished without enabling
request-body logging. Restart clears this diagnostic ring, not durable Push state.

Android channel controls follow the platform's
[notification channel rules](https://developer.android.com/develop/ui/compose/notifications/channels).
FCM rejection classification follows Google's
[error-code contract](https://firebase.google.com/docs/cloud-messaging/error-codes).

## Verification and operational limits

Failing regression captures precede the observer, Desktop saturation, native
retention, mixed-authority, binding-loss and relay changes. The real API35
emulator also reproduced a notification-post refusal that had already written
the durable seen receipt; its cold restore and fixture controls passed. Focused
execution and the final source-bound impact receipt are separate from live
device acceptance.
The private captures are under `.local/push-background-saturation` and
`.local/push-delivery-audit`; final admission is reported by
`node scripts/mobile.mjs validation status`.

The existing startup/source-gap baselines, same-turn successful transition,
five-second settling, current source/owner fences, complete empty queue,
one-hour encrypted outbox lifetime, quotas and uncertain-dispatch deduplication
remain required. The PC must be running and connected. Android force-stop,
permission/channel choices, OEM battery restrictions, provider outages and
expired sender credentials cannot be repaired by asserting delivery locally.
No software change provides guaranteed physical-phone receipt.

The local Android candidate is 0.11.47/code60, following the verified
0.11.46/code59 publication. The version increment identifies new APK bytes;
it does not establish publication or installation.

The later installed PC package is from source `c1736db`. Its authorized
activation restored the original chat in Desktop and preserved production
state and pairing. The combined candidate includes that writer handoff, the
persistent-MCP correction and the later Push publication-order correction in
`fe2b814`. The incident probes above retain their original `4617e20` source
identity and observation time.

The owner authorized publication of the combined APK and PC server on
2026-11-14. Complete its source-bound impact gate, APK publication and
state-preserving PC activation with endpoint readback. Record the existing
Worker's deployment separately through its delivery procedure. The current
handoff and immutable delivery receipts identify the resulting package and
APK. Verify an automatic completion in a dedicated authorized test chat and
record actual phone receipt. Physical-phone acceptance remains open until
that observation is available.
