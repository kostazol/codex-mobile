# Verification — 2026-10-29

The requested policy is host-bound pairing. It supersedes the former account
revocation rule; device authorization and explicit revocation remain enforced.

- RED: two synthetic HTTP scenarios returned 401 after a native account change
  instead of preserving registration and queued instructions. Evidence:
  `.local/composer-fidelity/host-pairing-red-behavior.log`.
- Additional RED: changing source during the worker's idle lookup dispatched one
  selected row instead of zero. Evidence:
  `.local/composer-fidelity/host-pairing-race-red.log`. An earlier compile failure
  is not counted as behavioral evidence.
- GREEN: all 189 Node tests pass. The three new scenarios cover stable pairing,
  legacy schema-1 records without sourceEpoch, unchanged credential hashes and
  expiry, refresh after restart, durable operation receipts, queue pause/restart,
  and the claimed-row race. Existing JSON/304/binary/dictation and command tests
  still reject stale source responses; device-revocation tests retain HTTP 401.
- Strict OpenSpec validation passes all ten local items, including the separate
  untracked branch-from-message change. That unrelated change is not published
  as part of this delivery.
- Production startup at 04:52 UTC used the current native source and preserved
  the existing phone record and host namespace. The empty queue plus saved pause
  state matched its snapshot; all eight protected attachments matched pre-start
  SHA-256 hashes and metadata. Private backup and reports remain outside Git.
- Verified-hostname TLS through existing loopback nginx returned session/model
  and queue data. Unauthenticated/revoked requests returned 401. The temporary
  probe registration was revoked. No work-chat messages or Desktop navigation.

This does not restore the two registrations erased by the earlier account-bound
deployment. The subsequent phone registration is the one preserved by this
migration. The TLS check is not physical-phone/VPN evidence. Queue storage remains
the separate Mobile-PC implementation; this change does not enable the shared
Desktop queue or promise atomicity in its legacy owner dispatch protocol.

Correction (permanent-device-pairing audit): the single preserved device was a revoked temporary probe, not the phone. The previous phone-preservation claim above was incorrect; no active phone registration remained. The synthetic upgrade results are unchanged.
