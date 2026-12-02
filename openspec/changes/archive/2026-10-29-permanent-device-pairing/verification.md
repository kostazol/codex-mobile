# Permanent pairing verification

## Reproduced before implementation
- Two BFF HTTP regressions failed: an expired legacy registration and a lost
  refresh response followed by BFF restart both returned 401 instead of access.
- Two JVM regressions failed because generic 401 removed the saved session/draft.
  The original 120 tests passed; the two new checks failed. Private build evidence:
  `.local/permanent-pairing-red-jvm.log`.

## Candidate checks
- `mobile.ps1 verify --bff-only`: 191/191 Node checks and 10/10 local strict OpenSpec
  entries, including the unrelated local branch proposal. No skips/failures.
- `mobile.ps1 android-test`: 122/122 JVM checks and successful Android lint.
- Permanent credential checks cover ten years offline, old schema-1 expiry,
  preserved hashes/scopes, revoked records, restart after lost ACK, superseded
  cached access replies, access expiry, hashed-at-rest storage and invalid keys.
- Android checks cover bounded retries, saved refresh operation, retained draft
  and history, recreation/recovery, and explicit revocation on protected routes.
- Full API 35 x86_64 emulator suite passed, including signed 0.10.0-to-0.10.1
  install with registration/state retained. Cold start 2161 ms; chat open 861 ms.
- PermanentPairingScenarioTest passed using real Keystore/AtomicFile and the
  shipped screen: generic refresh 401 keeps key/draft/history; recreating the
  controller/store then recovers with the same key/operation; explicit revoke
  returns pairing. Both native screenshots were inspected. Full private evidence:
  .local/permanent-pairing-upgrade.log and artifacts/ui/result.json.
- Final Android lint includes the new instrumentation source: zero errors and
  twelve existing warnings. Physical handset checks remain unverified.

## Deployed BFF
At 05:22 UTC on 2026-10-29, the replacement retained the exact host namespace,
existing revoked probe record, empty queue/pause state and eight protected upload
files. A user-only snapshot was taken and verified before stopping the known BFF.
No active phone registration existed before deployment. The previous release's
phone-preservation claim was incorrect: a preserved probe is not a paired phone.

Verified hostname TLS through the existing local nginx passed new registration,
multiple refreshes with the same key, superseded receipt recovery and explicit
revocation. The temporary probe was revoked. No model request, work-chat message,
Desktop navigation, proxy or VPN change was performed. This is local-route HTTPS
evidence, not a physical handset/VPN test. Private receipts:
`.local/routing/preview101-permanent-pairing.json` and
`.local/routing/permanent-pairing-https.json`.

## Recovery boundary
Previously erased server records/phone credentials cannot be reconstructed.
Where already lost, one fresh pairing is required after this fix. Existing valid
credentials migrate in place; users must update the APK without uninstalling it.

## Publication
Published v0.10.1-preview.1 from commit 95d514b. APK versionCode 11 uses the
existing signing identity and is 33,403,128 bytes. Downloaded it and its checksum
back from the private release; SHA-256 matches the exact emulator-tested APK:
`b9efc22f680493934de83d1ab37023044fa8d4ec57db1680433ffad49c8cf8a3`.
Private receipt: `.local/permanent-pairing-publication.json`.
