# C# historical attachment byte reader

This slice ports the legacy historical-media byte reader and its private storage
authority. It does not yet expose the attachment HTTP route, acquire native media
identities, retain uploaded files or complete history/lazy-group acceptance.
Those dependencies remain required before composition. Existing production 8787,
tray preview 8789, stopped service, proxy, startup and phone pairing are unchanged.

## Source authority and compatibility

The reader accepts infrastructure-only NativeAttachment provenance resolved by
MessageMedia, not a filename/URL from an HTTP request. Public metadata alone is
insufficient authority. Private sources, roots and bytes do not serialize or
format as diagnostic records. File failures return the same path-free errors as
the legacy implementation.

Supported storage remains uploads, the native Codex/project managed UUID layout,
the exact Desktop clipboard filename under its temp directory, a published safe
workspace link, and native imageView provenance under that thread's workspace.
Ordinary localImage provenance does not grant workspace access. Remote URLs,
network namespaces, traversal, alternate data streams and unsupported paths do
not become file reads. Explicit data URIs retain canonical base64 validation.

The existing eight-MiB **historical viewing** budget is retained, separately from
file-upload limits. Content signatures, PDF and UTF-8 text detection preserve
legacy behavior. Actual TS comparisons caught trailing-root separators and deep
managed Windows paths; canonical root normalization and extended Win32 paths fix
both positive cases. Another golden regression preserves Buffer ASCII's high-bit
mask in the legacy signature predicate without changing the returned bytes.

## Filesystem boundary

StableMediaFile walks every absolute path component and holds its identity until
the read finishes. It only opens existing objects: no source ACLs, directories or
files are changed. Reads are chunked and cancellable; ordinary directories and
special files cannot become attachment data. Length and modification time are
checked before/after, and a second path walk verifies the visible object identities.
Hardlinks retain the existing supported behavior.

Windows opens reparse points themselves, rejects their attributes, pins directory
and file names against rename/delete while held, checks disk-object metadata with
the full 128-bit FileIdInfo identity and 64-bit volume serial, and checks
the resolved root/file path, and permits ordinary concurrent write sharing with
the same before/after stability checks. Linux uses descriptor-relative openat for
each component with no-follow/close-on-exec, nonblocking final open, regular-file
validation and statx identity/size/mtime on the held descriptor. The statx struct
uses the documented fixed Linux UAPI layout rather than architecture-specific
libc fstat layout. Native interop stays in Infrastructure.

This is a stable bounded read, not a snapshot against a malicious local writer
that can restore timestamps and bytes between observations. It does not claim
to sandbox an adversary already controlling the trusted user's filesystem.

Primary API references checked for this implementation:

- [Windows CreateFile sharing and reparse flags](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)
- [Windows full file identity](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_info)
- [Linux openat flags](https://man7.org/linux/man-pages/man2/open.2.html)
- [Linux descriptor statx](https://man7.org/linux/man-pages/man2/statx.2.html)
- [Fixed statx UAPI layout](https://github.com/torvalds/linux/blob/v6.12/include/uapi/linux/stat.h)

## Evidence and limits

The unchanged TS readHistoricalMedia/sourceAttachments produce 72 byte/error
cases, eleven signature cases and thirteen Windows path cases in an isolated
synthetic compatibility directory. Cases cover all supported roots, inline
images/files, exact bytes/SHA-256/name/MIME, unavailable paths, unsupported formats,
size/canonical-base64 boundaries, managed depth, hardlinks and directory junctions.
Original production attachment projection is compared before byte reads; three
helper-level inline-file cases explicitly exercise the reader's file-data branch.

Named C# regressions additionally check early cancellation/private serialization,
same-length in-place file modification with a changed mtime, held-name replacement prevention/detection, successful
reads after failure, handle release and an explicit high-word identity collision.
They remain mandatory named journeys in
the migration gate, beside the unchanged earlier checks.

Current evidence is synthetic Windows execution. Linux interop is compiled but
has not been executed in this Windows acceptance turn; future Linux synthetic
CI/native execution must validate that branch. No ReFS volume was exercised;
the full-ID requirement is checked against the native API contract and a synthetic
collision regression. No real Codex profile, work chat,
model call, APK or production attachment route was used. Complete endpoint
authorization, source fencing, retention and native/UI delivery remain pending.

Independent read-only review found the original 64-bit Windows identity weakness
and a same-size-edit coverage gap. Both were fixed, the high-word collision case
was made a required named regression, and the final re-review returned no
outstanding actionable findings in this slice. The current aggregate gate passed
640 Node tests, 170 C# tests and 50 OpenSpec items, with no skips/failures. Current
aggregate, separate full-security and isolated-process evidence is recorded in
.local/csharp-media-verify-final.log, .local/csharp-media-security-final.log and
.local/csharp-media-smoke.log. These logs must be checked separately; none
constitutes full migration readiness or an authorization to switch deployments.
