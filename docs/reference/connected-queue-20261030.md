# Connected queue and attachment correction — 2026-10-30

The user's 14:10–14:11 captures and Desktop comparison explicitly replace the
previous Q01 floating-pill preference with one connected queue above the composer.
This is a user-approved exception to Android 1.2026.293, not a new original golden.
Keep the original pill captures and trace in queue-feedback-20261030.md.
The supplied original 14:11 capture shows Edit message and red Cancel message
entries. This adds visible-menu evidence for Q03, not a verified gesture sequence;
the package version of that later capture was not independently reconfirmed.
The latest-version page check still reports 1.2026.293; the verified XAPK remains
unchanged. APKPure's requested .com page failed to load in this check; its .net
download page supplied the version. Original Remote login is still unavailable in
the uncertified emulator. No new original runtime or exact pixel parity is claimed.

## Original implementation trace

Read-only inspection found installed Desktop 26.1027.3384.0, newer than the
previous 26.1023.6621.0 trace. Extracted assets remain private in
.local/queue-attachments; none are bundled, patched or loaded by the APK.

| Original asset | SHA-256 | Relevant behavior |
| --- | --- | --- |
| composer-attachment-actions-6f0e4d976331.js | 3be689ff05151ae2f1d938514bee832d9e9137a1af0170d3d39ae8efe1502cfd | File selection constructs image src from bytes, then retains localPath separately. |
| composer-content-e36dff9dfe56.js | 4cc66a80634a012e2d9f71bc17421d0bdc24d41759fc30e6f7b6fda35779e854 | nF selects previewSrc or src for the thumbnail and image viewer. A raw Windows path is not a display URL. |
| load-image-data-urls-c94b3e464acc.js | 80e369ee078d987c194908ca466e75075c7cab7d29664feb9484f568c443dbe6 | Local bytes become a MIME-qualified data URL; model path remains independent. |

Our enqueue used a Windows path for both src and localPath. It now follows these
two original representations. File attachments retain their label/path/fsPath.
Native persisted queue inputs may replace local images with inline image bytes;
presentation must handle both forms, including mixed image/file uploads.

## Candidate behavior and limits

Q01/Q03/Q04 and I01 are reopened. Rows share one frame joined to the editor.
Tap opens a scrollable formatted message preview; overflow contains only actions.
Recognized transport wrappers are hidden using native attachment evidence.
Authored Markdown and entities render in the row/preview; the source payload is
unchanged. Preview attachment names/kinds are metadata, not a thumbnail gallery.
Editing remains disabled for opaque native rich input; Send now/cancel retain
the existing original-context claim path.

Inline image aliases require an exact wrapper, matching native image count,
no other opaque attachment types, and verified managed clipboard/upload paths.
Uploads are scoped to this configured BFF state directory and UUID filenames.
Image reads still use the native inline bytes, never an alias path. Files pass
the independent canonical-root media reader. Unproven user-authored text remains
literal. Mixed and multiple image cases have positive and negative regressions.

Upload limit remains 2 MiB per file. Private coordinator/source context is bounded
to 12 MiB (four maximum-size images plus metadata); a full queue fails before
admission instead of silently dropping files. Claims allow 24 MiB because Desktop
may return both original context and native input; recovery storage totals 48 MiB.
Only an outstanding matching claim retains rich IPC data. Ordinary status stays
512 KiB, and phone queue responses stay 64 KiB without image bytes or paths.
Global state read is bounded to 64 MiB; oversize/growing state refuses mutation.

## Verification evidence

Private receipts: .local/queue-attachments.
Initial backend regressions reproduced raw image src and exposed wrapper text.
QueueLayoutScenarioTest reproduced independent narrow pills instead of a joined
queue. A further mixed-source alias regression failed before its correction.
Composer tests assert equal queue/editor widths, exact touching boundaries,
formatted preview, attachment name, edit/draft preservation and action reachability.

The dedicated live gpt-6-luna/low test uploads a newly randomized image over
512 KiB and a file with a new random marker. The original Desktop peer claims
the item; src bytes and localPath bytes exactly match the upload. Native persisted
preview and restored pending preview are clean. Explicit active Send now produces
the current image number and file marker, then an empty queue. Unique values
exclude previous responses as proof. Desktop was neither restarted nor navigated.
An additional read-only check confirms the delivered history has clean authored
text and both openable image/file descriptors, using the same upload provenance.
This establishes native host cache/content and model delivery, not a pixel capture
of its selected window. Physical phone acceptance remains separate.

For each future change: check the current APK version, retain original source
and user-profile evidence, re-read these three Desktop asset roles after host
updates, compare both image representations, run mixed-source negative controls,
then test connected row/preview/actions and an actual unique attachment delivery.
Never revert this user-approved connected layout merely because the latest
original Android uses floating pills. Other composer states keep their original
fidelity requirements.
