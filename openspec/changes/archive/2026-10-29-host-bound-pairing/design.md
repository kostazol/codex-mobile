# Design

Pairing authorizes the BFF host and its current Codex source. Preserve existing
serverId/accountEpoch and credential records byte-for-value on migration; new
installations generate a random accountEpoch. This legacy wire name is no longer
derived from account identity. The optional persisted sourceEpoch is internal.

Source transitions clear observation/dictation caches and persist queue pauses
before updating sourceEpoch. Requests capture their source and reject stale JSON,
304 and binary responses with 409 source_changed. Native dispatch still checks
its captured source immediately before mutation; real device revocation is 401.
Queue workers recheck a persisted pause after claiming a row. This does not make
the legacy owner's multi-call dispatch atomic; accepted calls cannot be undone.

Receipts, queued rows and upload scopes stay host/device-scoped, so a changed
account cannot replay a previous operation. Already paired phones can access the
host's current account by design. Signing out is not a device-revocation action;
use explicit revoke when access to this PC must end. Downgrading to older BFFs
would restore account-bound behavior and can erase registrations; do not do so
without a deliberate migration and private state backup.
