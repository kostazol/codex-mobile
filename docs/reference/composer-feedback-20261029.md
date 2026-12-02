# Composer feedback follow-up

Reference remains the verified ChatGPT 1.2026.293 package in the manifest.
The user supplied new physical-phone originals and a candidate comparison at
23:15–23:18 on 2026-10-29. They explicitly prefer keeping our permission shield
and truncating the model label when space runs out. This is an accepted exception,
not a reason to stop checking the other original behaviors.

## Measured microphone feedback

Targeted offline JADX extraction of `rw81.g` (RecordingWaveform, called by `r8w.b`)
shows a sequence of `fl1.b` amplitude values. Its reference scale starts at 8192,
grows when a sample reaches 80% of the current scale, caps at 32767 and decays by
0.98 after ten quieter samples, never below 8192. Display height uses
`sqrt(amplitude / scale) * 0.9`, clamped to [0,1]. Extracted code stays ignored.

The candidate previously drew raw normalized RMS directly, making ordinary quiet
speech fall under the two-dp dot floor. It now accumulates absolute PCM peaks over
each progress interval and independently implements the traced adaptive display
scale. Silent input stays silent. The upstream capture window timing is not yet
traced; the candidate retains its bounded 100 ms updates and 64-value history.
No waveform or synthetic recording establishes physical microphone sensitivity.

## Goal observation

The installed CLI's generated `ThreadGoalGetParams/Response` schema and
`ClientRequest` expose `thread/goal/get`. A read-only probe of five existing chats
included the current goal and absent goals, with identical loaded-thread IDs
before/after. No resume/start/mark-read/navigation was issued. Activity includes a
bounded optional goal projection and a separate `goalKnown` bit. Failed/malformed
reads cannot be represented as a confirmed absence. Existing authenticated
activity/cache/lifecycle boundaries apply; there are no goal mutation controls.

## Sending and waiting

Previously every ordinary submission returned `action: queue`, even to an idle
owner. The server now claims an empty, unpaused lane and uses the existing
idle-only owner dispatch; while awaiting its acknowledgement the phone displays
Sending. Only a confirmed `queue_waiting` refusal may become a waiting row.
Unknown delivery never enqueues/replays the request. Durable operation receipts
still own idempotency. Paused/existing rows retain their order. The separate
Mobile queue is NOT thereby converted into Desktop's shared queue, and the
legacy owner's non-atomic idle race remains documented.

## Visual changes and evidence limits

Composer-only glyph sizing/stroke and model/effort font weight were adjusted from
the supplied original/candidate captures; the shield outline is rounded. These
are independently drawn icons, not exported upstream assets. Numeric phone
density and font scale are still unknown. Full runtime parity remains unverified;
the original emulator's uncertified Play Integrity environment remains blocked.
Keep the previous prototype captures separate from the new candidate captures.

## Follow-up verification, 2026-10-30

Candidate 0.10.2/code12 passed 217 BFF checks, 135 JVM checks, lint (zero errors,
twelve existing warnings), ten strict OpenSpec checks and 27 full-suite Android
instrumentation invocations. Signed upgrade from the preserved local 0.10.1
candidate retained pairing/state. Cold start was 1983 ms under the unchanged
3000 ms target. Separate goal and quiet-input pixel cases passed.

A real isolated BFF HTTP request on the dedicated gpt-6-luna/low test chat returned
accepted/send with zero queue rows and the expected reply. Repeating its operation
ID returned the same receipt. Production BFF replacement preserved the phone's
credential records, paused queue and 17 protected attachments; an authorized
read-only HTTP probe returned this chat's goal and was then revoked.

The maintained matrix now names Q10, I04 and G01 explicitly. The new private
acceptance record remains BLOCKED for incomplete original evidence/profile and
unconfirmed fresh upstream page retrieval. The user-authorized prerelease is for
testing these changes; it is not an original-equivalence acceptance. Physical
microphone sensitivity/transcription and shared Desktop queue remain unconfirmed.
