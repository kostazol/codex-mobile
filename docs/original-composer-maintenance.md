# Original ChatGPT composer and queue reference

Current transport correction: [ADR 019](session-server.md) supersedes the earlier
Desktop-owner requirement. Compare original UI independently of this integration.
Every future upgrade check must include a cached old activity response with the
same ETag but missing goal fields, normal/priority speed readback, immediate send
versus native waiting queue, and no Desktop-binding footer. Production cutover
and real Desktop cross-client acceptance remain distinct from candidate tests.

Owner: the agent changing the native composer or queue. Read this document before
designing, changing or releasing either component. It supersedes earlier local
design choices where they were incorrectly presented as original-app behavior.
It does not silently rewrite the owning capability specification. The
`continuous-composer-reference` change corrects the earlier assumption that a
source-confirmed model chip requires a permanent extra row. The original exposes
it on the expanded action row and collapses the empty editor to one row. Change
the owning OpenSpec requirement and ADR with runtime
implementation; do not preserve a disproven assumption merely to satisfy an old
test, or bypass a conflict through documentation alone.

## Scope and present status

User-approved exception (2026-10-29): keep the approval shield reachable when the
expanded row is narrow; truncate the model name before removing that control.
Do not undo this preference during later upstream refreshes. The new phone
captures also reopen typography/icon weight, goal visibility, signal-responsive
recording and sending-versus-waiting state. Include these checks in every update.
Record goal/no-goal/cleared/stale and silence/quiet/loud/cancel/new-capture states;
an animated strip without measured audio feedback does not satisfy dictation.
See [the feedback audit](reference/composer-feedback-20261029.md).

The user-confirmed scope is the entire bottom chat block: queued messages, editor, attachments,
plugins, microphone, model and reasoning-effort selection, Send/Queue/Steer/Stop,
and the menus and editing flows reached from that block. Do not reduce this scope
to the queue or editor alone.
Activity/subagent history is adjacent functionality, not evidence for this block.

**Current status: NOT ORIGINAL-EQUIVALENT.** The pinned original package is an
authentic static reference, not an accepted visual or interaction baseline. Its
Remote/Codex compact, expanded, effort-menu and recording states are now visible
in four user-supplied captures; the user confirmed version 1.2026.293 on 2026-10-29.
The user's corrected profile is Nubia Z60 Ultra, font size Large, font weight
Default and system-default display size. This supersedes the earlier report of
default font size. Exact device density/numeric font scale and gesture traces
have not been read. These
captures contradict our permanent model footer and recording-above-input layout.
An isolated native prototype exercises production components, but there is no
complete accepted original/candidate runtime comparison. See the
[pinned static analysis](reference/chatgpt-composer-1.2026.293.md) for the exact
facts used and the remaining unknown behavior.
The current PC Bridge uses the native Codex queue. Candidate UI tests cover its
integration with a synthetic Codex source. Ordinary Desktop cross-client behavior
still requires independent live evidence.

Use the user's explicit requirements first. The requested primary method is to
decompile the verified original APK and reconstruct its Remote/Codex components,
action handlers and state transitions in our native implementation. Trace the
actual callback/state path instead of inferring interaction from screenshots.
Runtime observation and visual comparison supplement this analysis and resolve
ambiguity; they do not replace it. Official documentation and Desktop source
explain integration, while the sibling PWA and OpenChamber are
secondary references; they cannot establish Android menu placement or semantics.

## Continuing update loop (mandatory)

Preservation of accepted functionality is a separate gate from upstream visual
fidelity. Follow `feature-regressions.md` and `contracts/feature-baseline.json`.
An upstream/reference/transport update must not silently narrow existing actions
or treat a previously supported input as unsupported. Compare positive user
journeys across representations before replacing an adapter. Keep independent
negative cases for genuinely opaque/truncated/in-flight input. Replacing an
accepted true expectation with false requires an explicit user-requested behavior
change, never merely the new implementation's restriction. Green candidate-only
UI mocks cannot establish adapter compatibility or replace either gate.

The goal is to keep the **whole bottom block** aligned with the current original,
not to finish one redesign and freeze it. The agent changing any dependency of
this block owns the following loop; no separate reminder from the user is needed.

1. **Check for drift before coding and before publication.** Read the APKPure
   version page below without downloading. Record the date, version and source.
   Download from the required XAPK endpoint when it changed or the stored package
   cannot be verified. Also revisit runtime states after host/catalog changes,
   changes to shared theme/typography/insets, and every user report of a mismatch.
   An unchanged version does not waive this check: flags can change independently.
2. **Create a candidate reference, retain the accepted one.** Verify package and
   signer, pin hashes, and compare inventories. Never overwrite an accepted
   reference, import arbitrary APK assets into the product, or auto-accept latest.
3. **Trace what changed.** Map original entry points, layout slots, feature flags,
   resources, handlers and resulting state/payload. Use FALLBACK/call sites for
   failed decompilation. Record uncertainty; do not reconstruct a guessed callback.
4. **Reopen affected matrix rows.** Obtain original captures AND gesture traces,
   matching profile, all opened menus and queue actions. Retain old evidence.
   New original evidence outranks an older candidate test's layout expectation.
5. **Reproduce, prototype, implement.** First add a failing check for the reported
   difference. Use production composables with synthetic data in the native
   prototype. Compare the complete block side by side, then fix and rerun affected
   interactions. Do not hide mismatches in a crop, new golden or wider tolerance.
6. **Accept the exact release candidate.** Run the evidence gate described below,
   regression and signed-upgrade checks. Keep the candidate APK hash with results.
   A code/build change after acceptance invalidates it. Publish only the checked
   artifact; missing evidence blocks a fidelity acceptance and must be named.
7. **Leave one concise handoff.** State accepted original version/profile, changed
   states, tests, release hash and remaining differences. The next agent resumes
   this loop from those records, not from claims in the previous conversation.

Stable behavior checks remain in CI between reference updates. Original images
stay independent and private. Reference updates are reviewed changes, never an
"update goldens" step performed because candidate tests failed. This procedure
does not create a scheduled monitor or promise instant detection of remote flags.
Implement the result in Kotlin/Compose. Do not ship extracted OpenAI code or assets.

Keep a native resize regression for opened settings: shrink the real Activity
window, verify the popup against screen coordinates (a Popup has its own window),
scroll to the final model and preserve the draft. Bound both measurement and
placement by the current system-bar-safe window, while allowing the original's
IME overlap. A fixed height and a clamped position alone still clip a menu taller
than the available window. Recheck this when changing menu rows, typography,
insets or window handling; a portrait-only capture cannot cover it.

## Where to obtain and follow the original

Sources checked on 2026-10-29; recheck when updating:

| Purpose | Source | How to use it |
| --- | --- | --- |
| Required version check | [APKPure download page](https://apkpure.com/ru/chatgpt/com.openai.chatgpt/download) | User-selected page for checking the current listed version before downloading. Record the observation date; search-engine caches are not current-version proof. |
| Required binary source | [APKPure latest XAPK](https://d.apkpure.com/b/XAPK/com.openai.chatgpt?version=latest) | User-selected source for the latest reference package. Save the resulting exact version, archive hash and download date. |
| Publisher identity | [ChatGPT by OpenAI on Google Play](https://play.google.com/store/apps/details?id=com.openai.chatgpt) | Verify the publisher/package, not a substitute download source for the user's APKPure requirement. |
| Public publisher fingerprint | [ChatGPT Digital Asset Links](https://chatgpt.com/.well-known/assetlinks.json) | Compare the public package's certificate SHA-256 against `docs/reference/chatgpt-android.json`. A changed signer requires independent publisher verification; never trust a downloaded APK by copying its certificate into the baseline. |
| Android app changes | [ChatGPT release notes](https://help.openai.com/en/articles/6825453-chatgpt-release-notes) | Check Android-specific composer, selection and attachment changes. Ordinary ChatGPT chat, Work and Codex can differ; do not apply one surface's change to another without observation. |
| Codex changes | [Official Codex changelog](https://learn.chatgpt.com/docs/changelog) | Look for Remote, composer, model, reasoning and queue changes. Check platform labels and dates. |
| Installed app version | [Official mobile FAQ](https://help.openai.com/en/articles/8142208-chatgpt-ios-and-android-app-faq) | Android: sidebar, profile Settings, About. Record the displayed version together with manifest versionCode. |
| Remote availability and workflow | [Mobile documentation](https://learn.chatgpt.com/docs/mobile) and [Remote engineering guide](https://learn.chatgpt.com/blog/mastering-codex-remote-for-engineering) | Availability may depend on rollout/workspace. Queue defers to the next turn; Steer affects active work. An iOS walkthrough does not prove Android layout or available actions. |
| Model capabilities | [App-server documentation](https://learn.chatgpt.com/docs/app-server) | Use the actual model catalog and supported reasoning efforts. Do not hardcode a screenshot's model names as the available catalog. |

The user-supplied [APKPure XAPK endpoint](https://d.apkpure.com/b/XAPK/com.openai.chatgpt?version=latest)
is the required download source, not the publisher or an immutable version pin. Record the final
download URL/date and archive hash, and verify every contained APK. A `latest` URL
must never become the immutable reference identifier. If retrieval is blocked,
record that result and the last verified package separately; do not label cached
bytes as newly downloaded or latest without evidence.

On 2026-10-29 the requested `.com` URLs returned a browser challenge. The live
APKPure `.net` download page identified version 1.2026.293 / 2629319 and linked
`d-ru.apkpure.net/b/XAPK/com.openai.chatgpt?version=latest`. Its newly downloaded
112,813,365-byte archive and all four signed APKs matched the pinned hashes.
The manifest records requested and observed URLs separately. Do not persist CDN
temporary access tokens in tracked provenance. This verifies the latest package
listed on that observed page/date, not runtime feature availability.

Check these sources before every composer/queue release, after an original app or
Codex host update, and whenever the user reports a difference. The same APK can
expose different server-enabled features or catalogs; an unchanged hash does not
waive runtime comparison. This is a development/release procedure, not a scheduled
monitor; no background automation has been configured.

## Acquire and pin a package without altering the user's app

1. Use an explicitly selected reference device or isolated compatible emulator.
   Do not uninstall, clear or replace the user's ChatGPT installation. Account
   sign-in and access to the actual Remote/Codex surface may need the user.
2. For an existing authorized install, use `adb -s <serial> shell pm path
   com.openai.chatgpt`, then `adb -s <serial> pull <returned-apk-path> <local-path>`
   for **every** returned base/split. Save them in a new ignored `.local/upstream/`
   directory. Do not edit the sibling reference project.
3. For an XAPK, retain its original hash and extract into a new local directory
   only after checking archive paths stay inside that directory. The inspector
   accepts extracted APKs; it neither downloads nor extracts archives.
4. Run the offline inspection using the existing project toolchain:

```powershell
.\scripts\mobile.ps1 reference --package-dir .local/upstream/candidate/package --baseline docs/reference/chatgpt-android.json --output .local/upstream/inspection-YYYYMMDD-01.json
```

```sh
./scripts/mobile.sh reference --package-dir .local/upstream/candidate/package --baseline docs/reference/chatgpt-android.json --output .local/upstream/inspection-YYYYMMDD-01.json
```

The command checks signatures using the existing Android Build Tools, the public
package ID, exactly one base, unique splits, matching versions/signers, and SHA-256
of every APK. It reports added/removed/modified files and an inventory digest.
It is offline and read-only toward its inputs. Output must be a new JSON path
outside the package directory and baseline; an existing report is rejected.
It does not prove that the supplied split set is sufficient for a given device.

`changed` means a candidate needs review, not that it is bad or accepted.
`unchanged` means matching recorded bytes/version, not unchanged runtime behavior.
Both results retain `runtimeObserved: false` and `uiEquivalence: unverified`.
Do not overwrite the baseline or promote trust automatically. Review the package
diff, observe the runtime states below, then commit the new neutral metadata and
the accepted behavior changes together. Keep old reference metadata recoverable
in Git. Keep APKs, extracted source, private screenshots and account data ignored.

## Isolated original runtime

The default AOSP acceptance image has no usable ARM64 translation. Keep it for
the companion tests. The optional Google APIs API 35 revision 9 image is pinned
separately in `toolchain.lock.json.referenceImage`; install it with
`mobile.ps1 reference-bootstrap` (or the same `mobile.sh` command).

Run `reference-runtime --package-dir <verified-apk-directory> --output
.local/<existing-parent>/<new-directory> --settle-seconds 60` through the wrapper.
This verifies the package again, starts the separate `codex-original-api35` AVD,
records its real ABI/bridge/display/font/IME values and captures the screen.
It preserves app data and stops only its own emulator and isolated ADB afterward.
Each run needs a new private evidence directory. Do not claim that installation
or a live process proves Remote availability or interaction equivalence.

On 2026-10-29 this exact signed 1.2026.293 package installed and reached its
welcome/login screen. The image reported `x86_64,arm64-v8a`,
`libndk_translation.so`, 1080x1920, 420 dpi, font scale 1.0 and Gboard. These are
the reference emulator's measurements, **not the user's phone profile**.
The first 12-second capture showed the splash screen; the later 60-second capture
showed welcome behind a Pixel Launcher ANR dialog. Preserve that system failure
as evidence rather than interpreting the overlay as a ChatGPT failure. Original
Remote/Codex has not been opened, and no original gestures have been accepted.

The Google APIs image subsequently failed login with -9 and the message to
update Google Play Store. Its `com.android.vending` is LicenseChecker 1.8, not
the full store. Google defines Integrity -9 as CANNOT_BIND_TO_SERVICE; do not
attribute this failure to the entered email, passkey or account sign-in method.
Use the separately pinned full Google Play image for owner login:

```powershell
.\scripts\mobile.ps1 reference-bootstrap --google-play
.\scripts\mobile.ps1 reference-runtime --google-play --package-dir <verified-apk-directory> --output .local/<existing-parent>/<new-directory> --interactive --display-size 1116x2480
```

It creates/reuses only `codex-original-play-api35` on port 5584, retaining the
old AVD. The runner checks full Play Store presence before opening the app.
This is an environment prerequisite, not proof that Integrity or login will pass.
Do not patch the original package, spoof integrity or disable account protection.

On 2026-10-29 the full Play AVD launched the original, but the owner's next login
failed with `Preauth PlayIntegrity verification failed`, before passkey selection.
Play Store had updated to 53.7.23 and Play services to 26.42.31; automatic time
was correct. The original remained the verified 1.2026.293 installed by ADB.
The owner subsequently confirmed Google Play reports "Device is not certified".
This confirms a reference-environment limitation. The generic ChatGPT error still
does not expose the particular rejected verdict; Play app entitlement has not
been independently established.
Google documents [emulator/device and licensing verdicts](https://developer.android.com/google/play/integrity/verdicts)
and [legitimate remediation](https://developer.android.com/google/play/integrity/remediation).
Do not ask the owner to add more passkeys or repeat login to diagnose this error.
Do not repeat login on this known uncertified image or replace more images solely
because they include Play Store. A future reference environment must establish
certification and actual original login separately. A store update changes the
runtime reference and must be recorded separately from the retained APKPure
package. Obtain the missing original gestures from an authorized certified
physical device; continue static reconstruction and companion tests independently.
Remote acceptance remains blocked, even when the companion emulator passes.

After the owner agrees to sign in themselves, `--google-play --interactive`
opens this separate AVD visibly. This mode makes no automatic screenshot, hierarchy or app-log
captures during login and waits for the owner to close the emulator window.
Do not extract/reuse Desktop credentials or bypass original-app integrity/login.
After the owner confirms login is complete, observe only the authorized test chat
and the required original states. Use the same profile for the companion captures;
retain the distinction from user-phone screenshots. Do not publish private captures.

## Reconstruct the original, then verify the native prototype

For offline analysis, the audited optional decompiler is JADX 1.5.6 from its
[official release](https://github.com/skylot/jadx/releases/tag/v1.5.6); verify the
archive SHA-256 in the [historical tool registry](tooling-history-20261109.md)
before reuse or extraction. It is not added to
the normal bootstrap/build. Use the existing JDK and project-local
`JADX_CONFIG_DIR`, `JADX_CACHE_DIR` and `JADX_TMP_DIR`. Bound the Java process to
2 GiB and one decompiler thread, skip resources unless specifically needed, and
extract only the identified classes. The audit used `JadxDecompiler`/`JadxArgs`,
`searchJavaClassByOrigFullName` and `getCode`, with anonymous/method/Kotlin-lambda
inlining and inner-class movement disabled. Use FALLBACK instruction output for
unreliable reconstructed methods. Do not index or publish the entire upstream
application, and stop the analysis process before performance measurements.

1. Trace the verified APK's Remote/Codex entry component, shared editor slots,
   model/effort catalog and selection callbacks, pending-reply state, queue action
   visibility/order, enqueue/edit/cancel/steer handlers, attachment/dictation
   targets, and IME/inset handling. Record version-bound class/method/resource
   identifiers and a concise state/action table, not copied upstream code.
2. Cross-check decompiler output with bytecode/instruction output and call sites
   where reconstruction has errors. Feature flags, alternate implementations,
   server-driven branches and missing callbacks remain explicit unknowns. Never
   turn a guessed decompiler branch into a product requirement.
3. Reimplement the confirmed contract in Kotlin/Compose with our own assets and
   versioned BFF boundaries. Write behavioral regression checks for both state
   changes and actual request payloads, then run the production components in a
   deterministic native prototype. Static-only implementation may be delivered
   with its limits stated; it cannot be called visually identical.

Supplement that primary method with runtime observation when available:

1. Record a runtime profile: package version/code and inventory digest; Android
   version and ABI; viewport in dp, density and font scale; locale, theme and IME;
   Remote/Codex surface; host Desktop/CLI versions and observation date. Record
   feature availability without credentials or personal chat content.
2. Use the [state matrix](reference/composer-state-matrix.md). For every applicable
   state record the precondition, gesture, labels/menu order, current selection,
   focus/keyboard behavior, Back/dismiss behavior and resulting state. Capture
   before/after images and an interaction trace. Unknown is not PASS or N/A.
3. Inspect opened menus. A screenshot showing a compact editor does not establish
   that model/effort belongs under `+`. Measure component bounds, padding, corner
   radii, typography, icon sizes, queue anchoring and touch targets in the same
   dp/font/IME profile. Wait for animations before stable visual comparisons.
4. Build an isolated native prototype using the production composable and
   deterministic synthetic state. Provide idle, draft, active, queue and picker
   states before changing production behavior. A second web frontend is not the
   prototype. Keep the original, prototype and candidate captures side by side
   with matching profile/state IDs; do not crop out the queue or model controls.
   Record source revision and APK SHA-256 for both prototype and candidate so
   evidence from an older build cannot pass for the current implementation.
5. Verify tap, long-press if present, scrolling, dismissal, editing and keyboard
   transitions in that prototype. Resolve differences against observed behavior.
   Record deliberate user-requested exceptions explicitly instead of silently
   creating a new design. Unobserved behavior remains an open evidence gap.

Use a dedicated authorized test chat for real sends and short synthetic prompts.
Always select `gpt-6-luna` with reasoning effort `low` for these tests. On
2026-10-29 the user explicitly authorized this standing test-model policy after
the actual ChatGPT-account backend rejected GPT-6.1 Luna, despite the Desktop
tool accepting that name. Do not request the same model approval again within
the authorized test scope. Verify the live catalog and the resulting turn's
actual model/effort; request parameters alone are not execution evidence. If
GPT-6 Luna or `low` is unavailable, report the blocked live check and continue
independent checks. Do not silently fall back to GPT-6.1 Luna, Astra or any other
model, or change the model of a work chat. Never use work chats or switch the
selected Desktop screen. A compatible device and an authenticated launch are
prerequisites, not proof that the relevant Remote/Codex features are available.

## Preserve interaction semantics, not only appearance

- Model and reasoning effort are separate controls from permissions/approval and
  plan modes. Preserve the original control's discoverability, current-value
  display and menu order. Retrieve available models, defaults and supported
  efforts from the source. Check the full long-catalog interaction, not just two
  fixture models. Loading, empty, failed and read-only states need an explanation.
- Establish whether a selection belongs to the draft, next thread turn or an
  individual queued item. Verify the settings on the resulting real turn. Do not
  invent per-item model/effort fields when the original uses thread settings, or
  silently discard user selection during enqueue/edit/send-now.
- For the shield, retrace the preset catalog, requirement filters, current-policy
  precedence and selection-to-submit callback in each new original version. In
  1.2026.293 an OpenedThread choice is local until submission. Do not turn a menu
  tap into an immediate permission write. Test inherited/custom/unknown state,
  removed choices, queue text edits, pending retries and refusal during active
  work. Verify actual execution permissions in a dedicated Luna/low turn and
  restore its prior settings after authoritative owner idle. Keep native policy
  JSON, named profiles and workspace roots on the PC. The candidate shield/menu
  is still subject to P01 original-runtime comparison; English source strings
  and translated Russian labels do not prove original Russian menu geometry.
- Inventory the original queue's actual actions and gestures. Match its entry
  points, compact/expanded layout, ordering and Send now behavior. Do not replace
  an observed overflow menu with a row of invented buttons. Test edit/cancel/undo
  where available, preserving text, attachments, unrelated drafts and order.
- A shared queue requires the same source IDs, order and payload on PC and Mobile,
  including mutations from both sides. Separate durable BFF storage is not shared
  Desktop queue equivalence. A matching tray cannot hide that difference.
- Send now during active work, lost acknowledgements, duplicate taps, restarts,
  simultaneous PC actions and stale responses require live contract evidence.
  No silent replay or dropping uncertain messages. Do not acquire ownership,
  navigate Desktop, replace its queue array or modify Desktop to force a pass.
  Ordinary Desktop uses its native queue. Keep original interaction parity
  and execution with a changed permission preset through that queue open until
  each has its own evidence. The current Desktop path refuses a waiting
  submission with an explicit preset before creating a queue row.
  See [shared queue evidence](shared-queue-audit.md).
- Trace the distinction between Stop recording and the explicit Send arrow.
  Stop inserts draft text; only the arrow requests send/queue after successful
  transcription. Starting recording, Cancel, error and Retry must not send or
  erase text. Question/queued-edit dictation stays insert-only. File/plugin and voice failures
  must not silently obscure the model controls or discard a queued payload.

## Release gate and evidence record

Create a new review (never overwrite the accepted review):

```powershell
.\scripts\mobile.ps1 composer-acceptance --init .local/reference-update/review.json
```

Create the ignored parent directory first. The command copies all required matrix
IDs as UNKNOWN and pins the current reference manifest; it accepts nothing.
Fill original/candidate profiles, source-trace evidence, and each state separately.
Every evidence entry uses `{ "path": "project/relative/file", "sha256": "..." }`.
Each MATCH needs independent original/prototype/candidate captures, original and
candidate gesture traces, a written paired review, and both review flags. The
review states measured bounds/typography, predeclared tolerances and differences.
The original capture must have a different digest from both other captures.
M04/M06/P01/Q02/Q07/Q08/Q09 also need real-Codex evidence. For M06, record the
effective tier from the executed turn. For P01, record the permissions observed
at execution, including preservation through the Desktop queue when claiming
that path.
N/A needs an original interaction trace and an observed-absence explanation.
Density, font scale, Android version, locale, theme, IME and pixel size must be
known and match. Do not infer missing profile values just to make the gate pass.

After regression/upgrade tests, record their result file, the candidate APK hash
and the version-page check (at most seven days old; still recheck before release):

```powershell
.\scripts\mobile.ps1 composer-acceptance --record .local/reference-update/review.json --apk artifacts/codex-mobile-candidate.apk --output .local/reference-update/acceptance-01.json
```

The same arguments work through `mobile.sh`. A nonzero exit blocks acceptance;
missing states, changed files/APK/manifest, stale checks and mismatched profiles
are reported individually. Output is create-only. Include the successful verdict
and exact APK hash in the release evidence before publishing a composer/queue
update. Local builds and unrelated fixes do not claim composer acceptance.

**This gate verifies evidence integrity/completeness, not pixels.** Human/agent
visual and gesture review remains necessary. It cannot certify that a written
review is true, nor make unknown backend capabilities available. Its negative
controls run in `verify`/CI; private original captures are never uploaded to CI.

For each change keep one compact record beside its OpenSpec change: reference
version/profile, affected matrix rows, original/prototype/candidate evidence
paths, measured differences, test commands/results and unresolved gaps.

| Evidence | Establishes | Does not establish |
| --- | --- | --- |
| Offline package inspection | Identity, publisher, versions and bytes | Original layout or interaction |
| Original runtime capture and trace | Observed behavior in that exact profile | Behavior on other accounts, platforms or rollouts |
| Paired native prototype/candidate comparison | Appearance and gestures for the observed states | Real queue/owner integration |
| Unit/contract/native UI tests | Tested logic and synthetic integration | Original equivalence without an independent original reference |
| Dedicated live Codex test | Actual settings, queue and delivery semantics | Untested races or physical-phone behavior |
| Signed upgrade/device test | Retained draft, pairing and pending state on that device | Unmeasured viewport or acoustic behavior |

Candidate test tags are not a visual oracle. Do not bless candidate screenshots
as original goldens, raise tolerances after a failure, mask mismatching controls,
or weaken ownership/security assertions. New functional regressions start RED.
Use neutral synthetic fixtures in Git/CI; private original captures stay local.
Declare measured geometry/typography expectations and any rendering tolerance
before running the candidate comparison. The current CI checks logic and our
implemented UI; it does not yet enforce original-image parity automatically.
Partial original evidence now exists, but incomplete rows still block acceptance.
The file-integrity gate does not constitute a completed automated screenshot gate.

Release as original-equivalent only when the applicable original state inventory,
paired visual/interaction checks and integration checks are complete. Otherwise
describe the result as incomplete and name the missing states. This gate prevents
unreviewed drift; it cannot promise that an external app will never change.

## Known gaps at this checkpoint

The subsequent goal instruction extends the connected-tray exception to the goal
row and Desktop goal actions. Follow [goal-controls-20261030.md](reference/goal-controls-20261030.md).
Re-audit goal get/set/clear schemas, the Desktop follower handler table, state
transitions and editor behavior at every relevant upstream change. A shared read
or working queue is not evidence that a goal write can reach the current session
connection. Verify ordinary Desktop and direct-server sessions separately. Never
remove the unsupported-action gate based on mocks or a different writer.

The later connected-queue instruction supersedes floating-pill fidelity for Q01
only; see [the recorded exception and attachment trace](reference/connected-queue-20261030.md).
Repeat source/version checks and behavioral evidence for that target. A successful
candidate must not be relabeled as an exact original Android reproduction.

| Gap | Evidence / next required action |
| --- | --- |
| Direct model/effort selection | The candidate now uses the verified original's model-chip entry and effort-first menu. Synthetic tests cover long catalogs and preservation; selected values still require a successful live turn before claiming actual execution proof. |
| Independent catalog availability | Plugin errors no longer suppress models or erase selected references; behavioral tests cover refusal before dispatch. Original runtime error presentation remains unobserved. |
| Shared queue | Production DesktopCodex uses ordinary Desktop's native coordinator/cache; see existing-desktop-queue.md and the current connected-queue attachment checks. Future host versions and the remaining full-state cross-client race still require separate checks. |
| Partial original runtime evidence | User captures, version 1.2026.293, Nubia Z60 Ultra, corrected font size Large / weight Default / display size default establish visible compact/expanded/menu/recording states and a single compact queue pill (Q01, later 23:21 capture). Numeric density/font scale and queue gesture traces are missing. The separate emulator is not Play-certified and cannot authenticate; do not retry login or treat its welcome screen as Remote evidence. |
| Existing tests do not prove parity | They exercise our implemented controls and fixtures, not a state-matched original oracle. Preserve their functional evidence but add the missing comparison. |

For the next agent: read this file, the pinned manifest, state matrix, owning
OpenSpec changes and shared-queue audit. State what is actually observed. Reuse
the production-component prototype, obtain the missing original states, and
verify the smallest matching change. Report static, original runtime, prototype,
synthetic UI, live integration and physical-device evidence separately.
