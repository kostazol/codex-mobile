# Media-heavy native item pages — 2026-11-08

The reported conversation repeatedly returned source_changed followed by
codex_unavailable. A size-only native probe found a 17,203,763-byte page with eight
imageGeneration items. The 16 MiB proxy ceiling retired the entire observer.
Retry requested the same page again. No transcript or image enters public fixtures.

Only responses correlated to outstanding thread/items/list reads may now use a
bounded 64 MiB native envelope. Other replies, commands and notifications retain
16 MiB admission. The source context halves an oversized page's item count at its
unchanged cursor/direction/chat/turn until it fits the existing 4 MiB source-page
budget. It preserves caller parameters, whole events and native continuation.
Every retry retains cancellation and the captured source generation. Oversized
single events and ignored/invalid limits remain owning-adapter errors.
Public history retains 16 MiB admission; the grouped index retains 8 MiB. The
managed JSONL account reader retains its existing frame ceiling.

Two synthetic cases failed before the fix. The first corrected run passed 35
RPC/history/timeline checks. An isolated live C# server then returned HTTP 200 for
the affected chat's history, activity, status, questions, goal, composer, queue and
subagents, with temporary diagnostic authorization revoked afterward. The final
functional selection passed 105 Node and 202 C# checks, the C# native long-answer
and status methods, and the dedicated C# lazy-history profile. Five new C# checks
cover full media-event continuation, input ownership, source changes, cancellation
and retained ordinary/single-event bounds. A new boundary test initially expected
the internal budget fault instead of the established disconnect result; its
corrected check also requires retirement of the connection. Original failed
receipts remain private. Final security/admission and production activation/readback
evidence are retained under .local/session-read-repair and .local/impact-validation.

Activation preserves current credentials, journals and queue. This server fix
requires no new APK, external relay change, work-chat command, Desktop restart or
rewrite of source history. Physical-phone acceptance remains a separate observation.
