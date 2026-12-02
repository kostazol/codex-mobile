# Queue recovery during active work — 2026-10-31

Read ADR 040 and the earlier queue-delivery-reconciliation note. This correction
keeps the ordinary Desktop coordinator and the shipped v0.11.21 native APK.

## Observed failure

A read-only audit of the reported session found both reported messages already
present exactly once, with an empty native/shared queue and no current saved
claim. The rollout log confirms subsequent processing. They were not resent.
Private audit: .local/delivery-loop/audit.json and history-matches-private.json.

Replaying the old verifier against this actively changing session alternated
between absent and unknown even though the queue revision stayed unchanged.
One scan changed its head during 376 ms of reading; full scans were about 7.5 MB.
The old verifier hashed all head fields and did not inspect the new prefix.

The explicit recovery path then classified an incomplete second inspection as
command_outcome_unknown despite not yet calling the send adapter. It stamped a
write attempt before that read, causing another sixty-second quarantine. Android
correctly guarded that falsely ambiguous result. Finally, CommandJournal could
continue returning an old unknown result after QueueClaims had resolved it.

## Correction and safety

Inspect all old history and the fresh prefix up to the complete ordered identity
boundary of the old head. Mutable output updates are irrelevant to client-ID
absence; new user identities in the prefix are checked before allowing recovery.
Reordered/missing boundaries, malformed pages, cursor loops, changed or incomplete
queues, source changes and exhausted budgets remain unknown. An initially empty
history still requires a complete fresh prefix. All history reads together stay
within 200 pages, 32 MiB and ten seconds.

Recovery saves a verificationPending marker before its read-only phase. Clear
that marker and persist lastAttemptAt before invoking the writer. A preflight
failure returns HTTP 409 queue_conflict, saying nothing was sent. The v0.11.21
controller already clears that known refusal. Coalesced verification can resume
after five seconds; it does not wait for a nonexistent dispatched write. A crash
during verification is likewise distinguishable from a possibly dispatched write.
Actual ambiguous dispatch retains the existing sixty-second quiescence.

An exact source-scoped receipt can settle an uncertain queue journal entry only
when its original payload hash matches, no known refusal exists and no command
is running. No other operation or different payload is acknowledged. This closes
the duplicate-prone retry loop without weakening delivery identity protection.
No text matching, independent dispatcher, Desktop restart or chat navigation is
introduced. The final remote concurrency race remains non-atomic, as before.

## Verification

Behavioral tests first failed on the old implementation for active-prefix
verification, delivery in a new prefix, pre-dispatch recovery and exact old
command retry. The actual HTTP route now returns the known refusal before send,
and a later attempt plus repeated same-ID retry results in one delivery.
The Android controller test preserves the independent draft and never converts
saved recovery into a composer send. Existing unknown-write tests still require
review and prohibit replay. All accepted checks remain registered in the feature
baseline; these scenarios extend its queue-delivery group.

Final verification/deployment results belong in docs/handoff.md. Private native
mutation verification is separate from synthetic transport and read-only audits;
do not describe a blocked or unexecuted live test as passed.

The deployed fix passes 362 Node/220 JVM checks and all four native UI profiles.
The post-deployment native audit finds one copy of each reported message and an
empty queue/saved-claim list. Permanent pairing, push identity, uploads and Desktop
processes are preserved. The shipped APK is byte-identical to v0.11.21.

The initially blocked native Send now probe was later explicitly authorized by
the user and completed. Before either prompt it verified the dedicated test chat
title, current gpt-6-luna/low catalog entry, idle/empty state and ordinary Desktop
route. Two prompts were sent only to that test chat. After real native Send now
admission, the probe deliberately dropped the acknowledgement. The saved uncertain
claim resolved automatically after the existing sixty-second quiescence (checked
at 66 seconds); an exact request retry returned HTTP 200 without a second steer.
Complete native history contained exactly one target UserMessage.clientId copy.
No work chat, Desktop restart or navigation was used. This is real native mutation
evidence through an isolated local BFF test state, separate from the production
phone credential and from emulator/synthetic HTTP checks. It does not remove the
documented non-atomic remote concurrency race. Private receipt: .local/delivery-loop/live.json.
