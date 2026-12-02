# Native attachment transfers — 2026-10-31

The observed production scope has 32 stored attachments; all scopes together use
about 16 MiB. The BFF's device count limit caused the reported admission failure.
Both the APK and BFF also imposed two MiB per file. These were local product
choices, not server-discovered limits. Retained history must not block new drafts.

Read-only Desktop 26.1027.3384.0 reference: private
`composer-attachment-actions-6f0e4d976331.js` defines its local image admission
predicate as always true and loops selected images without this fixed count.
`load-image-data-urls-c94b3e464acc.js` supplies full display bytes, with a separate
localPath used by native model input. The remote copy path can return
file_attachment_too_large with a source maximumSizeBytes: this is not evidence
of unlimited upstream resources. No Desktop frontend code/assets are shipped.

Original Android reference remains 1.2026.293/2629319: four signed APKs reverified
unchanged in `.local/upload-reference.json`. The
[APKPure mirror](https://apkpure.net/chatgpt/com.openai.chatgpt/download) still
lists that version. I01 is reopened for upload progress/error/retry, alongside C02,
Q02/Q04 and L01/L02. Functional candidate evidence does not establish full original
runtime equivalence. The documented original login/Play Integrity gap remains.

New APKs negotiate fileUpload.protocol=chunks-v1. SAF streams are read in 512-KiB
pieces, independently acknowledged and retryable with the same operation ID and
offset. The phone keeps at most two active transfers, never a full-file byte array.
On resume it reopens and hashes confirmed bytes too. PC append compares overlaps,
flushes each chunk and only publishes an Attachment after full SHA-256 and length
verification. Finalization and its receipt survive restart. Reusing an ID with
different metadata or bytes conflicts. No attachment is sent automatically.

Uploads remain private to the permanent paired device. Every request rechecks
authorization/source; transfer requests have a separate rate bucket, while normal
API polling keeps its original budget. Only server-generated paths can be written.
Abandoned transfers expire after 24 hours, and explicit removal cancels unfinished
transfers. Authenticated disk exhaustion returns an actionable 507. Retained,
pinned and uncertain deliveries keep their files; no quota cleanup deletes them.
The legacy JSON endpoint retains its small transport bound for old APKs. New APKs
honor its reported limit when connected to old servers and request a server update.
Native per-message count now follows the backend's eight-descriptor contract rather
than the old four-file UI cap, and all eight survive saved-state restoration.

No new total-file or accumulated-storage quota is imposed by chunks-v1. This does
not remove finite upstream resources or private queue transport/read safeguards:
the existing rich queue still has a 12-MiB serialized context budget, twenty-row
observation/admission gate, and source read/claim/recovery limits. Large display
data URLs can reach those limits, even though ordinary file content is referenced
by path. Refusals preserve the uploaded file/draft and never silently downsample
images, drop attachments, bypass the shared queue or replay uncertain sends.
History viewing also retains its separate eight-MiB preview bound.

Verification receipts and release results are recorded in docs/handoff.md.
