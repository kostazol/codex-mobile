# Verification checkpoint — 2026-10-29

Status: in progress, **not original-equivalent and not published**. The user
confirmed original version 1.2026.293. Four private 1116x2480 captures establish
visible compact/expanded, effort-menu and recording states, but not complete
gestures or density/font scale. The signed APK source trace is documented in
`docs/reference/chatgpt-composer-1.2026.293.md`.

## Reproductions and fixes

- Compact/expanded layout and recording with an open keyboard failed before
  the retained-editor implementation. Private RED evidence: `red-layout.txt`,
  `red-recording.txt` under `.local/continuous-composer/`.
- The recording arrow's distinct send path failed with expected one dispatch,
  actual zero. `voice-send-red.log`; the Stop path remains insert-only. Controller
  checks cover duplicates, error/retry, cancellation, retargeting and questions.
- The original menu overlaps the IME; the first candidate constrained it above
  the keyboard. `menu-overlay-red.log` reproduced that mismatch. The native popup
  now uses full screen bounds, retains input focus and wraps its content width.
  All five composer scenarios passed after correction; final pixels were inspected.

## Current checks

- Node: 196/196 passed (`bff-unsandboxed.log`); the first sandboxed attempt failed
  Windows atomic-file rename permissions, not assertions about the changed UI.
- JVM: final post-menu run passed 124/124 and Android lint, recorded separately
  in `android-post-menu.log` (zero errors, twelve existing lint warnings).
- Strict OpenSpec: 10/10 passed after restoring the canonical scenario name.
- Evidence-gate negative controls: 5/5 passed. Candidate-only captures, unknown
  states, missing rows, mismatched profiles, stale checks and changed evidence
  cannot establish fidelity acceptance.
- Complete API 35 x86_64 run: all functional scenarios passed; actual BFF HTTP
  used a synthetic Codex source. Signed candidate installation over released
  0.10.1 preserved pairing/draft/state. Both package version names are 0.10.1;
  this is a compatibility checkpoint, not a published new-version upgrade.
- Overall UI result: **FAIL**, cold launch 3429 ms exceeds the 3000 ms target.
  Baseline launch 5947 ms, chat open 894 ms, recovery 469 ms. Further controlled
  startup evidence is needed; do not rerun until green or raise the budget.

Candidate SHA-256:
`ed811b7abbcc4d759efcf43ab8bc43acc8be74add3b8e96bd2029382789cf4de`.
Private APK: `.local/continuous-composer/candidate-ed811b7a.apk`.
Full run: `.local/continuous-composer/upgrade-candidate.log`, `artifacts/ui/result.json`.
Candidate profile: 1080x1920, density 420 dpi (2.625), font scale 1.0,
Android 15/API 35, LatinIME. The comparison fixture localizes composer resources
to Russian; dictation's broader synthetic chat fixture remains English.

## Acceptance and continuation

`review-20261029-partial.json` and `acceptance-20261029-partial.json` under the
private evidence directory retain 26 rows. The result correctly rejects the
incomplete review. Original captures are independent from candidate/prototype
captures; none were promoted into accepted goldens.

At that checkpoint, visible differences included the permission shield, Speed submenu and the shared
Desktop queue. Original profile and interaction gaps remain UNKNOWN. Acoustic
recognition on the user's phone was not exercised. The refreshed installed
Desktop source exposes setting mutations, but its model-read method omits tier
and policy; missing mobile controls must not be described as no upstream API.
Implement bounded observation and verified scoped updates before enabling them.

Next: complete those contracts, inspect small-window menu bounds, investigate
startup with paired baseline/candidate measurements, then bump version and verify
the exact release artifact. Production BFF, pairing store, nginx/VPN, existing
work chats and the selected Desktop screen were not changed in this checkpoint.

## Speed increment, 2026-10-29

Static trace: `epm → jq0/22 → fm2/3 → k6c → kfk → omm.z → sp/12`, with
abstract/catalog mapping in `az81`. Details and remaining original-runtime
uncertainty are in the pinned reference document. New code supplies actual tier
choices and current-value observation, not a screenshot-only cosmetic control.

RED: the native sixth scenario failed specifically because `speed-menu` did not
exist; the other five passed (`speed-native-red.txt`). Earlier attempts failed
before this assertion: one compile signature error and one vertical IME fixture
gesture. The vertical test now taps the editor before injecting text; its existing
visibility/retention assertions remain. A later run hit the test BFF's five-second
readiness wait. Its bounded readiness now requires both an admin file and a healthy
response within 30 seconds; the app's three-second cold-start budget is unchanged.

GREEN: `speed-verify-final.log` has 202/202 Node, 128/128 JVM, 10/10 OpenSpec,
lint 0 errors / 12 existing warnings. `speed-ui-green-2.log` has the vertical
scenario plus 6/6 native composer scenarios: real menu taps, Normal/Fast selection,
no invented Ultra choice, unchanged draft and no message send. State checks cover
duplicate taps, blocked concurrent send/settings, lost ACK, refresh without replay
and late completion after changing chat. Serialization preserves explicit null
for clearing a tier and unknown old-server state.

APK SHA-256: `f94b27e01d50af85f069ac23efe7a82718640429751ff6f3ec508a21b5feda8c`.
Private candidate: `.local/continuous-composer/candidate-f94b27e0.apk`.
Profile: API 35 x86_64, 1080x1920 / 420 dpi, font scale 1.0, LatinIME; Russian
composer resources. `composer-reference-speed.png` was inspected. These are
candidate fixtures, not a paired original-runtime comparison or a new-version
signed upgrade. The earlier full-suite cold-start failure remains unresolved.

Live isolated BFF HTTP changed a dedicated GPT-6 Luna/low chat to priority and back
to Normal, confirmed readback and repeated operation receipts. A separate message
returned `SPEED_OK` and recorded Luna/low execution. The saved turn schema has no
service-tier field; a later owner snapshot contained no turns. Therefore the
effective execution tier is UNKNOWN, not a failed or confirmed priority turn.
Settings were restored; no work chat, Desktop selection, production BFF or phone
enrollment was modified. Private evidence: `speed-live-route.json`,
`speed-live-turn.json`, `speed-test-turn-tier-observed.json`.

Permission UI and shared Desktop queue remain incomplete. These partial results
do not establish equivalence or complete the checks required for publication.

## Resizing an opened settings menu, 2026-10-29

RED: a real Activity window resized to 320x300dp retained a 1212px-tall menu in
a 787px root. Six existing scenarios passed; the seventh failed at the overflow
assertion. Evidence: `.local/continuous-composer/window-native-red.txt`. The
initial report used popup-local bounds; the final test uses `positionOnScreen`
and measured size so comparisons share coordinates. The original measured
height alone already exceeded the entire window, independently of that correction.

The product now measures and positions within the current system-bar-safe bounds,
observes layout changes without replacing Compose's inset listener, and retains
the non-focusable popup's keyboard overlap. The regression also shrinks width
below the former 256dp minimum, to 240x220dp; the last of 40 models remains
scrollable/selectable. Browsing Speed/Model and choosing a model retain the draft
and produce no send. No original-runtime small-window behavior is inferred.

PASS: `mobile.ps1 ui --composer-reference-only`, 7/7 composer scenarios and the
vertical scenario; `mobile.ps1 android-test`, 128/128 JVM tests, no skips/failures,
0 lint errors / 12 existing warnings; strict OpenSpec 10/10. The UI capture pass
was repeated because the first successful runner had not yet included the new
small-window image in its artifact list. Both passed with the same APK hash.
Final log: `.local/continuous-composer/window-ui-reviewed.log`; final images and
report: `artifacts/ui-composer-reference/`. Inspected `composer-reference-small-window.png`
and `composer-reference-original-menu.png`: final rows are visible, the reduced
popup fits the small window, and the portrait menu still overlays the visible IME.

APK SHA-256: `863a41058d6f8c21d425808987fc90b62d2a70fa3beda17644e493a03b3e95d4`.
Profile remains API35/x86_64, 1080x1920, 420dpi, font scale1.0, LatinIME. The small
test changes only the synthetic Activity window, not emulator or host settings.
Version unchanged; no full signed-upgrade, cold-start acceptance, production
deployment or publication in this increment. Permission source tracing is recorded
separately; it did not add an enabled shield or write permission settings.

## Permission observation increment

The new behavioral test first failed because currentPermissions was discarded.
Outside the Windows Temp sandbox, 202 existing checks passed and that one failed
(`permission-observation-red-reviewed.log`). The first sandboxed attempt also hit
unrelated atomic-rename EPERM errors; do not attribute those to this change.

The bounded policy projection, source-owner checks, requirements filter, profile
precedence, invalid/custom state and read-only adapter checks passed: 209/209 Node
and 10/10 strict OpenSpec (`permission-observation-green.log`, final tightened
validation rerun `permission-observation-final.log`). Raw policies/roots/profile
names stay private; an incomplete object patch requests a fresh snapshot. The API
explicitly reports canSelect false, so this is not completed permission editing.

Real read-only probe `permission-live-read.json` observed the dedicated test chat
as Custom and this active chat as Auto-review. No turn, resume, policy write or
Desktop navigation occurred. No production deployment, Android rebuild, new
original-runtime observation or publication was part of this increment.

### Follow-up permission submission probe

One private owner-transport send in the existing dedicated test chat returned
PERMISSION_OK. Saved turn context confirmed gpt-6-luna/low, approval on-request,
reviewer user and sandbox read-only. The original full permission fields were
restored after owner idle and confirmed by readback. No work-chat policy, Desktop
selection, production BFF or phone pairing changed. This is not a product HTTP
or native-picker test; canSelect remains false in the shipped contract candidate.

The independent read transport reported interrupted while the owner remained
active, so the first script's restore precondition refused. A read-only continuation
observed the actual reply/owner idle and restored once; it sent no second message.
Reports: permission-live-turn.json, permission-live-recovered.json and
permission-turn-context.json under .local/continuous-composer. Restoration complete.

## Permission selector and BFF submission increment

RED: the new explicit-preset adapter test failed while 209 existing Node checks
passed; the native original-row assertion failed for missing permission-picker
(six of seven composer cases passed). GREEN after implementation: 213 Node checks,
10 strict OpenSpec checks, 133 JVM checks without failures/skips and lint zero
errors/twelve existing warnings. Eight composer scenarios plus Vertical passed on
the isolated API 35 x86_64 emulator. Reports are permission-send-red.log,
permission-send-green.log, permission-android-final.log, permission-native-red.log
and permission-native-green.log under .local/continuous-composer; runtime artifacts
are artifacts/ui-composer-reference. Candidate APK SHA-256 is
70a7d290b1c5e11847b028f2be613a9933266ff74d85dac4c378c799d839e07f.

Cases cover local selection without a write, per-chat intent, missing/disallowed
source, retained draft/plugins/keyboard, exact pending retry, inherited wire
compatibility, active-turn refusal and queued text editing without changing the
chosen policy. Captures were visually inspected for the expanded row and both
menus; no control overlap or keyboard dismissal was observed. Original permission
popup geometry/Russian strings are still not runtime-verified, so P01 is not MATCH.

Real loopback HTTP through the new BFF endpoint used one short dedicated Luna/low
message with Read only. The actual saved execution context confirmed the model,
effort and on-request/user/read-only policy; the expected reply was observed and
the same operation ID returned the same receipt. All prior test policy fields
were restored after the owner became idle. Private report:
permission-live-http.json. No Desktop navigation, production deployment, phone
pairing change, upgrade acceptance or release was performed. Shared queue and
active changed-permission steering are not established by this idle test.

### Full signed candidate follow-up

After commit 0100783, `mobile.ps1 ui --upgrade-from
artifacts/codex-mobile-0.10.1-debug.apk --baseline-modern-ui` passed 26 instrumentation
invocations across 24 classes, including eight composer and two recovery cases.
Pairing and saved state survived the same-version signed candidate reinstall.
Cold start was 2809 ms (budget 3000), baseline 3305 ms; chat open 784 ms and recovery
556 ms. No ANR recovery. APK bytes match the scoped candidate above. Earlier failed
full evidence is preserved under .local/continuous-composer/pre-permission-full;
no threshold was relaxed and no cause for the earlier variance is asserted.
The new evidence is artifacts/ui/result.json and permission-upgrade.log.

The user separately confirmed system-default font and display size for the four
original screenshots. The manifest records the report; numeric device metrics
were not measured. This improves provenance without proving a matched runtime
profile. Shared native queue, effective execution tier and full original/runtime
comparison remain unresolved; no release/deployment follows from this test alone.

### Original APK compatibility, separate Google APIs image

`reference-bootstrap` verified official Google APIs API 35 x86_64 revision 9.
`reference-runtime` independently reverified all original APK signatures/hashes,
installed 1.2026.293 unchanged and launched its MainActivity. The separate AVD
advertises ARM64 translation via libndk_translation.so. A 12-second capture saw
the splash; the subsequent 60-second run reached welcome/login with a Pixel
Launcher ANR overlay. No ChatGPT crash was established. Private evidence:
.local/continuous-composer/original-runtime-api35[-settled]/.
This proves install/launch compatibility only. No login, Remote composer gesture,
queue mutation, prompt or fidelity acceptance occurred. Emulators/ADB exited;
original AVD data is retained. The owner has been asked whether they can log in
directly in a visible original-app emulator; no password is requested in chat.

After tooling/provenance updates, 213 Node tests and all 10 strict OpenSpec checks
passed again (reference-tooling-verify.log). The Android product/APK is unchanged
from 70a7d290...; no new Gradle run is needed for this optional reference tool.

### Reference keyboard and corrected phone profile

The user authorized interactive login but could not type through RDP. The owned
AVD's generated config had `hw.keyboard=no`. It now sets keyboard=yes, lid=no
before launch and enables the software IME while a hardware keyboard is present.
The same AVD was stopped/restarted without clearing app data. Android's fresh
`am get-config` reports `keysexposed-qwerty`; the software-IME setting reads 1.
This proves guest keyboard configuration, not actual Windows/RDP keystrokes.
User typing/login confirmation is still pending; no login form was captured.

The user corrected the phone to Nubia Z60 Ultra, font size Large, font weight
Default, display size default. This supersedes the earlier default-font report
above and is now recorded in all current reference documents. The reference
emulator's measured resolution is 1116x2480 after the new --display-size option.
Its density remains 420dpi and fontScale 1.0, explicitly **not matched to the phone**;
Nubia's numeric Large coefficient and logical density are still unmeasured.
Do not equate the manufacturer's 400 physical PPI with Android logical density.
Official panel reference: https://eu.nubia.com/products/nubia-z60-ultra.

Private interactive evidence: original-interactive-nubia-20261029-02/control.json
and avd-config-before.ini. The runner is intentionally still open for user login.
17 reference/acceptance tooling tests and strict validation of this change passed;
script syntax and diff checks passed. Product APK/BFF were unchanged.

### Full Play reference environment and remaining authentication failure

The subsequent owner screenshot showed Play Store error -9. Read-only diagnosis
found com.android.vending was LicenseChecker1.8 in the Google APIs image. A new
optional Google Play API35 x86_64 revision9 image was downloaded from Google's
repository with SHA-1 2f0054868e6aab3c098acd3decba17a82aed4176 verified.
Its unique cache filename preserves the previous archive. The old reference AVD
was stopped and retained; the separate codex-original-play-api35 uses port5584.
The runner rejects --interactive without --google-play before touching paths and
checks that the selected guest has a full Play Store before launching the app.

The unchanged original1.2026.293 installed and launched. Initial store was
Phonesky41.3.25. The owner's next screenshot reports
`Preauth PlayIntegrity verification failed`, before passkey selection.
Read-only checks on 2026-10-29 found active Play Store53.7.23, services26.42.31,
Chrome124, correct automatic UTC time, user/release-keys Android with security
patch2024-09-05. Original installer is com.android.shell (ADB). No individual
Integrity verdict was available: device integrity and store entitlement remain
hypotheses. No authentication bypass, credential extraction, app reset, login
submission or modified original APK was used. GUI inspection stopped when user
input was detected. Private control/profile evidence is in
.local/continuous-composer/original-play-interactive-20261029-01/.

All18 tooling/reference/acceptance tests and syntax checks passed; the manual
negative check rejects the stub image before resolving paths. Product APK/BFF
remain unchanged. Original Remote gestures and fidelity remain unverified; a
successful package install is not proof that the reference can authenticate.

The owner's subsequent Play Store check on 2026-10-29 reported "Device is not
certified". Record this as owner-observed certification evidence, not a decoded
ChatGPT Integrity verdict. No further login attempt, image replacement or passkey
change was performed. This image is not an authenticated-original baseline;
original runtime acceptance needs an authorized certified physical device.

## Current scope

The recorded goal and measured PCM checks establish candidate behavior. The
native-chat delta adds those two requirements alongside its recorded-dictation
update. Their original interaction and profile evidence stays in the independent
comparison.

The earlier idle-submission experiment documented in
[Composer feedback follow-up](../../../docs/reference/composer-feedback-20261029.md)
covered an idle-only attempt, a known busy refusal and an uncertain receipt.
It also described paused rows in the former Mobile queue. The current
[native follow-up queue contract](../../specs/session-composer/spec.md#requirement-native-server-follow-up-queue)
owns the direct-send path, queue ordering and unknown-delivery protection. The
historical paused-row behavior applies to that earlier experiment.

Original/prototype/candidate comparison still needs an authenticated original
Remote session, measured matching profile and the missing interactions. The
Speed setting was read back, while the effective tier of the executed turn
remains unknown. The dedicated Luna/low test observed a permission preset on an
idle turn. Original permission-menu gestures and geometry, and preservation of
a changed preset through ordinary Desktop's shared queue and execution, still
need evidence. The ordinary Desktop path currently refuses waiting submissions
with an explicit preset.
