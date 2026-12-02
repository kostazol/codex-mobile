# Conditional Push registration recovery — 2026-11-08

## Owner scope and delivery hold

The owner requested explicit registration checks and a recovery button only when
re-registration is needed. The later instruction explicitly defers publication
until the owner authorizes it again. This is a local Android change: no app version
bump, tag, remote source push, release, PC BFF restart or relay change is authorized
by this work. The currently published APK remains 0.11.38/code51.

## Behavior

The settings route schedules a paired-device status read when resumed and every
30 seconds while resumed. WorkManager retains its connected-network constraint,
closed current-intent/host/device admission and serialized registration worker.
Disabled or mismatched records do not issue status HTTP requests. Status reads
refresh only temporary access, preserving the permanent pairing and UI snapshot.

A confirmed current registration hides Retry setup. Pending registration keeps
its ten-minute proof window plus the PC client's bounded 25-second request
allowance. Setup errors, expiration or server-confirmed loss of registration make
recovery available. An Android permission denial leads to system settings.

Status-read and test-send errors are distinct from setup errors. A failed status
read keeps the last known registration and does not claim that a working device
must re-register. A successful status GET establishes server registration state,
not end-to-end FCM receipt; Send test remains the separate delivery check.

Explicit recovery rotates only the notification encryption key and local intent,
requesting a fresh challenge instead of reusing an outstanding pending proof.
Permanent pairing and seen-event deduplication remain intact. Healthy, disabled,
ordinary pending or foreign bindings cannot rotate a key from a stale retry tap.
A GET describing an old server registration cannot acknowledge an unsubmitted
new local key. Registration/confirmation results retain the existing source and
intent guards before updating local state.

## Verification

Ten JVM state regressions cover healthy/lost/expired/pending registration, fresh
proof, stale taps, Android permission, separate status/test errors, legacy records,
old server identity and acknowledgement of a new local key. The focused native
child-control test asserts recovery visibility and unchanged test/system actions.
Local verification passed 400 JVM cases (including the 10 new cases), lint and
56 strict specifications. A local copy of the established owned-emulator runner
passed three child-control methods, one notification rendering/dedupe/tap method
and the vertical setup method against the minified local preview. This diagnostic
uses the pinned Node synthetic source; it does not send real FCM or establish
physical-phone acceptance. The healthy-state screenshot hides recovery as expected.
Bound raw outputs and hashes are in `.local/push-recovery-controls/verification-summary.json`.

Full release validation and physical-phone acceptance of this local candidate
remain separate and are not implied by these focused checks. Publication is held.
