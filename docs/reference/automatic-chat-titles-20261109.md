# Semantic titles after the first accepted message, 2026-11-09

The mobile session path previously assigned the first input line, capped at 160
characters, and never requested a semantic title. This is useful as an immediate
placeholder, but differs from Desktop's independent metadata generation.

Read-only audit of installed Desktop 26.1103.3517.0 identifies its
ThreadMetadataGenerationService and structured ephemeral generation. The default
metadata model is gpt-6-luna with low effort; title results are limited to 60
characters. A temporary thread uses threadSource=thread_title, no writable roots,
read-only permissions, disabled MCP/apps/tools and JSON output. The conversation
is renamed only if its expected previous title still matches. No extracted bundle
or Desktop implementation is shipped or executed.

Mobile uses the same native protocol and its existing account connection. After
an acknowledged first send into an empty New chat, bounded background metadata
work summarizes the request and attachment names. Text remains an interim title
on the direct-session path; files/images without text can also receive a title.
The dedicated model must appear in the current catalog with low effort. There is
no fallback to a work-chat model, new API key, ordinary chat message, fork or
additional user turn in the conversation. Naming never delays acknowledgement.

Generation has a deadline, two concurrent workers and at most sixteen admitted
jobs. A bounded source-incarnation ledger prevents duplicate attempts, including
after an uncertain rename. Shutdown cancels and joins all workers. Fresh metadata
and captured source/device authority are rechecked before the native name write.
Manual names and source changes during generation are retained. An optional
failure leaves the placeholder and cannot fail or replay accepted user input.
The upstream name API has no cross-client compare-and-set; a simultaneous rename
between final read and write remains a narrow native race. No old chats are
automatically renamed without provenance of their original automatic name.

A dedicated ephemeral live probe on native 0.166.0 verified gpt-6-luna/low and
returned a concise Russian image-viewer title. It never submitted to a work chat.
Synthetic C# checks separately cover metadata commands, notification validation,
manual names, source/device changes, duplicate requests and owned cancellation.
The actual C# message engine also passed a fresh one-turn synthetic request:
acknowledgement took 267 ms and its concise title appeared after 4357 ms. Both
the work reply and independent metadata generation used verified gpt-6-luna/low.
Final impact and production receipts establish delivery of the actual candidate;
the protocol probe alone is not evidence of deployed automatic naming.
