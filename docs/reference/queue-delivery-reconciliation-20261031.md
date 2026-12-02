# Queue delivery reconciliation and rich text editing — 2026-10-31

The reported failure is two durable records disagreeing: Android's reviewed
operation is cleared locally, while the private PC claim remains uncertain.
An additional projection rule disables text editing for every image/file input.
Failing behavioral checks reproduced both before the correction.

## Source trace and boundaries

The installed native 0.166.0 schema exposes global read-only thread/items/list
(threadId, limit, sortDirection, cursor). UserMessage.id is the canonical server
item; UserMessage.clientId echoes the submission's clientUserMessageId. The
original Desktop claimQueuedMessage handler returns removed serverSubmission,
previous/next identities and original message/context. The audited Desktop main
source functions pAe and Px preserve serialized attachment context while replacing
the editable text; their editPosition.serverSubmission is retained. Extracted
sources and real session audit stay private under .local/.

The original Android reference remains 1.2026.293/code 2629319. The required drift
check on 2026-10-31 found APKPure advertising 1.2026.300 (XAPK SHA256
c43c1aa47a73de486bff5a91b5c4e4e4f625a17ec4f532186399ce8d2fde7944).
That newer APK has not been acquired/decompiled/runtime-compared for these rows;
original fidelity acceptance is reopened, not PASS. This repair changes delivery
correctness and the existing edit capability; it does not redesign the composer
or claim new original-mobile visual equivalence.
Reference listing: https://apkpure.net/chatgpt/com.openai.chatgpt/download

## Behavior

An uncertain saved claim older than sixty seconds is checked on authenticated
queue refresh. At most two claims per refresh, coalesced with five-second retry
spacing; no scanning when there are no saved claims. Match exact original,
replacement and durable recovery identities. Never match by message text.
Positive queue/history identity resolves the duplicate saved copy. Absence needs
EOF plus an unchanged freshly reread head and complete queue; it makes the
original explicitly recoverable, without dispatching it. Failed/malformed,
truncated, cursor-looping, changed or budget-exhausted reads remain uncertain.
Scan bounds: 200 pages of fifty items, 32 MiB and ten seconds between reads.
This is a bounded observation, not an atomic transaction with remote Desktop.

Exact receipt outcomes persist privately, scoped to paired device, thread and
source. Up to twenty recent outcome identifiers are exposed in QueuePage;
Android clears only its matching uncertain pending mutation and never replays it.
Receipts are capped at 128 and thirty days. In-flight writes cannot be reconciled.
New claims record source identity; legacy unscoped claims require explicit local
PC administration before recovery. Phone credentials are never forged/replaced.

Explicit restore rechecks queue/history immediately before writing and persists
a stable recovery client ID before dispatch. PC-only reconcile/restore endpoints
require loopback plus x-pc-admin and a currently paired device. Restore accepts
only a saved claim, fresh queue revision and one durable operation identity; it
uses the same original Desktop coordinator, never an independent dispatcher.

Text editing supports complete primary text followed by image parts or known
file text/mention pairs. Replace only the first text part; retain image bytes,
model paths, file parts, original context, neighbors and collaboration settings.
Opaque context, transformed/plugin prompts, text-element offsets, truncation and
in-flight submissions remain uneditable rather than silently losing content.

## Verification

The private live read audited all 807 entries across seventeen pages in the
reported adjacent session: no original client/canonical identity or exact text
in history or queue. No read started/resumed a turn or navigated Desktop.
Final recovery, backend/native checks and release evidence are in docs/handoff.md.

Final checks: 344 backend tests, 218 JVM tests, lint zero errors/fourteen existing
warnings and the full signed native upgrade from 0.11.20 passed. Cold start
2475 ms, zero launcher ANR recoveries. Native source is 21f67d8; the
release's later QueueClaims coalescing correction and regression are PC-only. A
slow in-flight scan remains shared until it finishes, then starts its five-second
retry interval. Source and mock fixtures used by the native APK are unchanged.
Live rich edit retained exact Desktop image bytes and the agent read the unique
image/file contents. The actual reported message was restored once with original
text, and the saved claim disappeared. Pairing, push identity, uploads and Desktop
processes were preserved. The before-publication drift check still advertised
1.2026.300; its original runtime has not been accepted for these rows.
