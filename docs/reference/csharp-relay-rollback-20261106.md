# Current-state relay rollback preparation — 2026-11-06

**Unselected investigation (ADR 067).** The current goal retains the existing
Cloudflare Worker/D1/Firebase. No state transfer, VM installation or relay
replacement is authorized or required. This procedure is historical reference.

The relay's reverse-transfer operator tool is assembled. It prepares private
parameterized D1 input and verifies a still-fenced readback; it never sends the
request, thaws D1, activates a Worker or changes a running service. Node remains
operator/test tooling, absent from the packaged server runtime.

## Approved procedure

1. Close public admission and both business writers/schedules under the concrete
   rollback approval. Drain C# completely and verify the relay service is stopped.
   Do not kill it, remove a lease, or reopen the old Worker to inspect state.
2. Run the existing C# executable's `--storage-backup` with `CODEX_MOBILE_STATE`
   set to the stopped relay directory. It acquires the same exclusive snapshot
   lease as BFF backups, refuses any existing lease and publishes a complete
   `.backups/<uuid>` only after source/readback hashes match. It loads neither
   Firebase credentials nor Codex. Keep the original state stopped afterward.
3. Compare the current original `push-relay.sqlite` SHA-256 with the snapshot
   manifest, independently of the copied directory. Copy the complete UUID
   snapshot directory into private operator storage if preparing on Windows.
   Retain its name/manifest/data unchanged. Linux `sourceDirectory` is provenance,
   not a Windows path to open. A previously prepared pre-switch snapshot is not
   an acceptable substitute: fresh source byte/hash confirmation is mandatory.
4. Run `push-relay capture <fence-uuid>` through the existing configured account.
   The reader uses fixed SELECTs and a private immutable copy of only the D1
   selection; it binds the database UUID/name into the capture. Confirm those
   identifiers against the [hosting inventory](../hosting-inventory.md). It must
   validate all15 exact fences. An unfenced inspection capture cannot authorize
   reverse-transfer preparation.
5. Prepare a new local plan:

   ```powershell
   node scripts/mobile.mjs server-relay-rollback-prepare <absolute-snapshot-directory> <absolute-fenced-capture.json>
   ```

   Inspect `rollback.json`: source snapshot/database digests, exact destination
   UUID/name, previous and target count/hash, and retained-fence requirement.
   `request.json` and `destination.json` contain private tokens/proofs; never print,
   commit, attach to an issue or put their values into command arguments.
6. Actual application is a separate approved operator step, with both writers
   still stopped, the exact selected D1 target and the source original hash
   unchanged. The prepared body uses the REST `/query` batch shape. Do not assume
   remote REST atomicity from the local D1 binding test. A lost acknowledgement or
   partial/error response must not trigger blind retry, thaw or activation. Keep
   both sides closed and inspect fresh state to settle the result.
7. Capture the same D1 again with the same fence and run:

   ```powershell
   node scripts/mobile.mjs server-relay-rollback-check <absolute-plan-directory> <absolute-fenced-readback.json>
   ```

   The verifier rehashes and regenerates the exact prepared request from its
   original snapshot and destination. It then requires the same provider target,
   all15 fences and every current row/count/hash. Its output is token-free and
   still reports `productionActivated=false`. Reconfirm stopped-source hash before
   the separate approved thaw and old admission/schedule activation. Any mismatch
   leaves both writers stopped; do not restore an obsolete DB or auto-resend an
   uncertain notification.

Snapshot publication proves the source was exclusively held during capture. It
does not monitor subsequent operator actions, authenticate a remote REST result,
or prove that an old snapshot is current. The fresh stopped-source checks above
and actual public rollback rehearsal remain deployment acceptance.

## Preservation and refusal boundaries

The snapshot reader accepts only a complete UUID-named C# backup containing one
regular private SQLite file, matching size/hash, no links/hard links or sidecars,
the known schema, rollback-journal header and a clean integrity check. It hashes
the DB and manifest again after reading. It never resolves foreign-platform
source provenance as a local filesystem path.

All destination schema/data/count guards precede dropping any fence or deleting
any row. The request replaces all five business tables, preserving current
revocations, proofs, replay reservations, rate buckets, exact Int64 and every
delivery outcome, including unknown future outcomes. Values stay bound data;
Int64 travels as text and is cast inside SQLite. Bounded JSON chunks avoid large
aggregate parameters; an individual large row uses scalar binding. The request
ends by reinstalling all15 owned fences. No new dispatch occurs in this process.

Preparation refuses overwrite. Verification rejects request/snapshot/manifest
tampering, a different provider target, incomplete fences or any row mismatch.
It neither recreates a missing DB nor repairs an unknown ownership record.

## Actual evidence and limits

`tests/csharp-relay-rollback.test.mjs` builds the real C# executable and exercises
its actual offline-backup command: a held foreign lease is refused unchanged;
after its explicit test-only release a real complete snapshot is consumed after
copying. Actual local workerd/D1 through the declared Wrangler API uses
`remoteBindings:false`, explicit private persistence and no env-file loading.
Guards refuse changed data before mutation; a forced middle failure rolls back
data and schema/fences through documented D1 binding batch behavior. Success
preserves chunked rows, revocations, proofs, all outcomes and full Int64, leaving
the write fence installed. None of these tests contact the cloud or send FCM.

Independent review found a P2: opening read-only SQLite before checking its WAL
header could leave `-wal`/`-shm` in an otherwise immutable snapshot. The real red
test reproduced both files (`.local/csharp-relay-rollback-wal-before.log`). Header
checks now precede SQLite open; the named regression also watches filesystem
events and requires no transient sidecars or changed DB bytes. Re-review is clean.
All8 new rollback plus unchanged forward-transfer checks pass in
`.local/csharp-relay-rollback-tests.log`.

The new identity-bound production D1 capture was read-only and succeeds with the
minimal copied config (`.local/csharp-relay-capture-identity.log`). It is explicitly
unfenced/nonfinal. No production trigger, record, Worker, VM service or BFF changed.
Remote application/rollback, public TLS/renewal/FCM and final current combined
native/security/parity acceptance remain outstanding.
