# Complete history messages — 2026-11-08

The owner supplied a final-answer screenshot ending inside a table with
"Preview shortened. Full output remains on your PC." The owner explicitly rejects
information loss and selects complete final messages, independently of lazy groups.

## Origin

Git commit 9a5645a (2026-10-28, familiar native chat/composer) already projected
messages through domain.clip, whose default was 2048 UTF-8 bytes. Later ordered
events used 8192 bytes; page and lazy-group fitting reduced messages again.
The Android notice only reported an already shortened server payload and offered
no continuation for that text. The C# port in 1698a7e preserved this legacy behavior.
This evidence establishes implementation history, not an owner request for clipping.

## Correction

History message text is complete in summary and ordered/grouped projections.
Soft group pages still target 120000 bytes, but split between whole events and
admit a larger single message whole. Earlier events remain available through the
existing scoped cursor. Closed groups still contain descriptors only.

The response envelope has a 16 MiB hard admission limit, separate from existing
4 MiB native event-page and 8 MiB aggregate indexing bounds. Exceeding a source
or transport safety bound returns an explicit error; it cannot produce a successful
shortened answer. Android applies the larger response bound only to successful
history/event/group reads. Other endpoints and errors retain 128 KiB admission.
A 64 MiB combined reading window accommodates complete responses plus their
history/outline/timeline representations. Durable cache admission still keeps
whole snapshots or omits them; it never cuts message text.

History/timeline projection versions increase to 8, forcing a full revalidation
instead of preserving an older partial body through 304. Structured-card count
and field limits stay in force; a reply that would lose text remains its complete
ordinary source envelope. Existing activity/command summaries remain separate.

The pinned legacy oracle remains unchanged. CompleteHistoryExpectations changes
only the explicitly superseded message/page fitting expectations; refusal controls
move to the new hard admission limit. Identity, scope, read-only behavior, source
calls, lazy disclosure, cache ownership and every other accepted assertion remain.

## Verification

Before the fix, four new C# cases failed: message roles lost their tail, large
group messages were shortened, and HTTP rejected a complete response. The
original failing receipt remains .local/complete-history-before.trx.

The completed impact admission has twelve passing selected stages, including
202 C# cases, 299 JVM cases and lint, security/APK, native UI, separate composer,
question and queue journeys, C# native/lazy-history profiles and live C# FCM.
The long final-answer native method renders its tail and copies its exact full
source. Lazy-group assertions retain HTTP/cache, nested disclosure, reading
ownership, anchors and media behavior.

The earlier alphabetical runner failures came from shared fixture state: Composer
stops chat-01 and selects chat-03; restoring Android alone cannot reset the server.
Independent methods now start from the encrypted paired baseline after the
established restore journey returns to the current turn. State-changing composer
and queue journeys use fresh server fixtures. Answer verification retains its
question preparation. Dedicated profiles use their actual instrumentation records
and raw files instead of assuming a legacy aggregate report exists. Accepted
assertions remain unchanged. A transient image-render timeout was retained; the
unchanged full selected native stage subsequently passed. Older failed aggregate
and diagnostic records are not publication receipts.

Candidate: 0.11.39/code52, APK SHA-256
8b3c9731b77f54e8f0915b9b9e11f9cbe1eb24cd94a966a909232d91eb7646f8;
test APK 480534405efba358a9c38fafd92e803a957bc5c311a2c8cf247f56f40fa225e7.
The owner explicitly lifted the publication hold. Delivery preparation froze these
accepted bytes for v0.11.39-preview.1. Current admission and delivery readback are
under .local/impact-validation; the documentation closeout refreshes source/security
identity without relabeling original code/native proof or rebuilding the APK.

The C# activation uses the existing state-preserving private handoff, with an
offline backup, owner/package checks, rollback and permanent-key preservation.
Its activation and authenticated public-readback records under
.local/complete-history-server-update are the operational authority. The public
check logs sizes/counts only and revokes its own temporary verification device.
The existing external relay and running Codex Desktop are preserved.

Synthetic C# source/Core/authenticated HTTP/emulator evidence, live FCM and public
production reads remain separate. Physical-phone verification or original Desktop
UI parity is not claimed. Older APKs still enforce the former 128 KiB history
transport bound; install the new APK with the updated C# server.
