# Completion Push lost through read-state metadata

The reported Desktop chat completed within the receipt retention window. Its
exact event had no candidate in the running process, no durable device admission
and no Cloudflare D1 delivery receipt. The event was within the two-day receipt
retention window. This failure occurred before notification transport.

## Reproduced cause

Three independently owned, dated, durably quiet TEST chats reproduced the
installed failure. Each Desktop turn ran and returned its exact synthetic
marker, but the installed server produced no completion candidate. A separate
read-only observer attached before the second and third turns failed the same
way, ruling out a problem limited to the long-lived production connection.

The third observer recorded only status metadata and closed error details.
At completion, Desktop published `thread-read-state-changed` version 3 from a
publisher different from the confirmed stream owner. Eight milliseconds later,
the first idle/completed status had no previous observation. Native source
version and Desktop connection generation stayed unchanged; no projection
exception occurred.

`DesktopSubscriptions.Receive` checked publisher identity before filtering the
broadcast method. Unrelated read-state metadata therefore reached
`ForgetFollowing` and owner invalidation. That erased the observed running turn.
The subsequent completed snapshot became a new baseline and could not generate
a completion transition. During the real Desktop execution, the independent
native summary reported the turn as `interrupted` with process-local
`notLoaded`, so it could not supply an independent in-progress witness. Its
later completed status alone correctly did not replay history.

## Correction

Only `thread-stream-state-changed` and the audited
`thread-queued-followups-changed` version 2 enter status-owner handling. Other
clients' read/display, membership, archive and follow broadcasts cannot erase
the confirmed owner or running baseline. Stream versions 11 and 13 remain
supported. Real owner replacement and unsupported streams keep their existing
authority and compatibility checks.

The independent Push monitor also refreshes existing follows before optional
catalog discovery. A separate regression reproduced loss of observation during
a catalog outage. Closed diagnostics now distinguish identity, subscription,
catalog, refresh and question acquisition failures without retaining exception
messages, titles or raw source identifiers.

No completed-history replay, timeout increase, credential rotation, APK change,
cloud deployment or notification resend is part of this correction. Current
source/owner, exact turn, queue, fresh idle proof, expiry and deduplication gates
remain required.

## Verification and delivery boundary

The original four foreign-metadata cases failed against the previous handler.
All six corrected cases pass, including the captured read-state version 3 under
both supported stream versions. They require the running owner guard and
summary to survive, no rediscovery/refollow, and one subsequent completion.
The six discovery/failure-phase cases also failed before their correction and
pass afterward. Earlier focused observer, native reader, Desktop verification,
diagnostic and subscription checks passed all 180 executed cases. Normal impact
admission for source `beb769f3a23604659f017b4309e5ca88bbcf813c` passed all ten
selected stages, including 1386 C# cases with zero failures or skips, selected
Node/native profiles, isolated Live FCM and security. Its immutable admission
copy is `.local/push-repair-20261117/admission-beb769f3.json`.

The baseline diagnostic chats are archived, their temporary clients are revoked
and permanent pairing and previous quiet registrations are preserved. Private
raw metadata, unit TRX and helper generations are under
`.local/push-repair-20261117`. Tests never target the owner's phone.

The admitted package `5f840c13-77a5-4295-8f6b-3c48b70ba2b2` was installed on
2026-11-17 at 14:19:02 UTC. The guarded replacement applied once with a verified
state snapshot and no rollback. Current pairing, startup and protected
Desktop/native process identities were preserved. Authenticated loopback and
public reads passed; public health returned 200, anonymous session 401 and both
internal readiness and Push diagnostics 404. A real quiet Desktop turn completed
at 14:21:58.005 UTC and its exact automatic candidate appeared at
14:21:58.043 UTC. Production quiet suppression prevented a test phone admission.

Installed live acceptance `b5d49b09-7246-4da6-a435-02b60979231b` passed through
the current public ingress. The raw complete queue contained two waiting items
with exact client operation UUIDs and distinct native IDs. An acknowledged exact
retry returned the same receipt. Source evidence confirmed three completed
distinct FIFO turns, each input/reply once, no early injection or duplicate, and
an empty final queue. Model, effort, mode, known speed and permissions were
unchanged. The exact final turn produced an automatic candidate; production
quiet suppression prevented matching admission, relay and outbox delivery.
The observed Desktop/native and installed HTTP path are compatible.

All six receipt-owned diagnostic chats have fresh positive native archive
readback and no active turns. Temporary clients are revoked, permanent pairing
and existing quiet registrations are preserved, and no cleanup is deferred.
The server request `069f42da-051d-4b23-b305-ae41b4f8f93c` became ready at
14:51:54.635 UTC. Request-to-ready time is 7,089,146 ms from the actual owner
message; publication-command duration is inapplicable because no APK or source
publication occurred. The installed source and rollback package remain intact.

Earlier collector failures remain failed evidence: the initial input parser missed the actual
app-tools function-call-output input; later strict preview comparison rejected
the native queue preview's one trailing LF. Original executed
helpers and receipts are unchanged. The replacement collector retains bounded
raw synthetic queue responses before assertions and accepts only exact text or
that text plus one LF. Client operation UUIDs, native identities, FIFO and
once-only source consumption remain strict requirements.

The current APK and persistent state remain compatible. Isolated real FCM,
installed automatic observation and physical-phone display are separate
evidence boundaries; physical-phone display was not tested.
