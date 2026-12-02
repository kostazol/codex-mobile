# Design

Treat transport uncertainty separately from a confirmed owner rejection. Never
erase or silently replay an uncertain durable operation. Owner dispatch must use
the audited message/file/question contract, with real acknowledgement validation.

Pending questions are read from the existing owner without creating activity.
Expose only the question text, bounded options, stable identities and supported
answer controls. Replies target the exact outstanding question through the owner;
expired/replaced questions must fail safely and never become ordinary chat messages.
No arbitrary RPC passthrough or generated question content is allowed.

Use the user's supplied original Remote screenshots as the direct visual reference:
black dark canvas, floating navigation pills, readable unboxed assistant paragraphs,
and a compact idle composer with optional context controls. Preserve accessibility,
themes, projects, selected plugins, draft identity and real keyboard expansion.

Use the supplied OpenChamber activity reference for compact group and row expansion.
Fetch selected tool details separately from history via an authenticated endpoint.
Read at most twenty source items in the selected turn's tail; a missing old item is
unavailable rather than triggering a history crawl. Project only command text,
readable tool result blocks and file-change text, within a 64 KiB encoded response.
Keep raw reasoning, arbitrary arguments and structured resources out of the DTO.
Android uses a four-entry, 60-second memory-only cache with cancellation and
identity guards. Details are not stored with drafts or offline history.

Multi-selection uses the Android document picker and existing bounded upload path.
Dictation remains explicit, cancellable and draft-only, with provider errors mapped
to actionable messages. Do not claim that synthetic recognition callbacks establish
physical microphone recognition or that different providers are equivalent.
