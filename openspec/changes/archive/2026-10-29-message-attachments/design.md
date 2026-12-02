# Design

Text remains user-authored plain text. Recognized Desktop attachment wrappers are
removed only with matching source attachment evidence; literal Markdown remains
untouched. Both historical and accepted steering messages use the same projection.

Each message carries at most eight attachment descriptors, opaque attachment IDs,
the actual source item ID, safe names and image/file kind. The source is re-read
for the exact thread/turn/item at media access. The API accepts no filesystem path
or arbitrary URL. Remote URLs are not fetched. Authentication and account epoch
are checked before and after bounded reads. Missing or oversized files remain
visible with an explicit unavailable state; no placeholder implies success.

Binary reads are capped at 8 MiB, use no-store and nosniff, and reject unsafe local
path forms and non-regular files. Images require validated media format. Android
loads visible image previews with at most two concurrent requests, bounded bytes
and sampled decoded dimensions. Media is excluded from saved transcript state.

Only explicit Open may stage a bounded private file for a read-only FileProvider
grant. The export survives the handoff to a reader and is cleared after return,
expiry, identity change or next startup. Background/identity changes cancel inline
loads and clear in-memory media; late responses cannot repopulate another chat.

Existing source attachments are never moved or changed. Expired/deleted original
files cannot be reconstructed; any retention change must be explicit and scoped.

Accepted or uncertain owner submissions retain their existing BFF upload files at
the same path. An operation pin protects files until the owner result is known;
confirmed refusal does not retain a new upload. Unsubmitted files still expire
after twenty-four hours. Retained files count toward existing storage bounds, so
capacity exhaustion is explicit rather than silently deleting chat attachments.
Legacy source-backed BFF files need a proven migration before expiry pruning.
