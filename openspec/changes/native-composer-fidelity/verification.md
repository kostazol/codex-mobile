# Composer reconstruction evidence

Reference: ChatGPT Android 1.2026.293 / 2629319, freshly downloaded 2026-10-29
from the regional link exposed by APKPure's current page after the requested
`.com` endpoints returned a challenge. XAPK and four signed APK hashes match
`docs/reference/chatgpt-android.json`. See the version-bound static analysis in
`docs/reference/chatgpt-composer-1.2026.293.md`; no extracted source/assets ship.

## Method and comparison limits

Primary method, explicitly requested by the user: decompile verified APK, trace
components/handlers/state, reconstruct independently, test native behavior, then
use visual comparison as an additional check. Model chip and effort-first menu,
queue pills and conditional action order are source-backed. Additional tracing
established that Edit reuses the main composer (`fdk` -> shared input, `mjp0`
save), so the provisional dialog was rejected before release. Exact original
focus/cancel behavior remains unknown; no original runtime was available on the
isolated x86_64 emulator for the ARM64 package. No pixel-parity claim is made.

The separate Mobile queue and its Pause header remain explicit integration
differences. Desktop shared-queue refresh/Send now remain unverified and gated.
Changing presentation does not remove this limitation. Next-turn settings use a
conditional owner update; update and dispatch are separate calls, not atomic.

## Regression evidence

Current checkpoint: **120/120 JVM tests and 186/186 Node tests pass.** Lint has
zero errors and 12 existing warnings. The final native composer prototype is
**GREEN: 4/4 interaction tests**, plus the vertical-layout scenario. Its report is
`artifacts/ui-composer-reference/result.json`, backed by
`.local/composer-fidelity/green-final/` and `composer-final-green3.log`.
Candidate APK SHA-256:
`dbad19151f5f54e368b25ef96cdad03899706110f6b1cb110e060ea88a4e4e5f`.
The report identifies source revision `7f0b2677b91e1d76191179a88b402fb925386db9`
with uncommitted changes, a synthetic in-memory API and no original runtime.
Full signed-upgrade UI acceptance is **still running, not yet green**. This
prototype result must not stand in for the release acceptance or live settings
probe.

- Catalog/owner-resolution tests: ten new behavioral tests; 186/186 Node tests
  pass. Models remain available during plugin failure; unavailable selections
  refuse before dispatch. Mode/instructions/permissions remain inherited while
  requested model/effort are applied. Unknown ACK never starts a second command.
- Android state regressions first failed twice. Final controller/transport suite
  reaches 120 JVM tests and lint passing, including six main-editor/context tests.
  Selected unavailable plugins survive refresh; confirmed plugin/settings
  refusals keep an editable draft without an uncertain operation.
- The first native prototype failed both discoverability tests on the previous
  composer, then both passed after reconstruction. RED images/logs are retained
  separately under `artifacts/ui-composer-reference-red/`.
- Expanded prototype: four tests cover direct model/effort discovery, a 41-entry
  model catalog with exact queued payload, plugin-error recovery, and contextual
  queue edit/cancel/send preserving files/settings/neighbors/independent draft.
  The final four-test run passes, including read-only queued settings and the
  complete model control above the native IME. Final signed-upgrade acceptance
  remains separate and belongs in the release handoff.
- Independent review additionally found the same known-refusal recovery gap for
  queued Send now; both regressions failed before the correction, then passed.
  Unknown delivery review remains distinct.
- The main-composer queue edit assertion failed on the provisional dialog (three
  other prototype tests passed). The corrected editor preserves independent
  draft/files/settings, exact row/revision and unresolved receipts. Per-open
  dictation context tests reject late transcripts and permission callbacks after
  cancellation, same-row reopening, navigation or source revision changes.
  The editor context is memory-only: process recreation restores the independent
  saved draft and any durable pending mutation, without silently resubmitting an
  unsaved edit. A lost acknowledgement retains the exact edit operation; Cancel
  closes the editor but does not discard that receipt. Empty edited text disables
  Save when there are no files, while dictation remains available to fill it.
- The source edit handler sets both selection endpoints to the queued text's
  length. A focused prototype regression failed with `TextRange(0, 0)` where
  `TextRange(24, 24)` was required: replacing a String-valued `BasicTextField`
  retained the independent draft's internal cursor. RED evidence is retained in
  `.local/composer-fidelity/cursor-red3/`. The corrected `TextFieldValue` editor
  passes queued-cursor-at-end and independent-cursor-restoration assertions in
  the final prototype. This does not establish the original app's IME focus or
  Cancel behavior.
- The source popup conditionally inserts actions, rather than rendering disabled
  entries for false `urk` flags. The first eligible row has no Move up, the last
  has no Move down, and unsupported Edit/Cancel are absent. The candidate's
  disabled boundary entries were a confirmed reconstruction gap, reproduced in
  `.local/composer-fidelity/conditional-actions-red/`. The corrected conditional
  menu passes the final prototype assertions.
- Fixture failures are retained separately from those product regressions.
  Earlier diagnostic hosts did not match production's window/IME insets and
  composer-first allocation, leaving queued controls or `queue-edit-settings`
  off screen. The final fixture matches production `adjustResize`, IME handling
  and weighted queue/composer layout; it retains strict visibility and native
  keyboard-boundary checks. An intermediate setup also failed to position its
  starting caret deterministically. These failures are not original-runtime
  comparisons and are not silently counted as successful product checks.
- Real loopback HTTP regressions reproduced premature timeouts: Android cut a
  successful 13-second acknowledgement at 12 seconds; BFF cut a 16-second owner
  acknowledgement at 15 seconds. Both now pass with command-only longer budgets,
  preserved operation IDs and no automatic replay. Ordinary observation, body
  limits and authentication stay unchanged. The existing live reverse proxy
  still has a 30-second ceiling; only the repository's sample changes to 60.

## Live integration

The authorized dedicated test chat was read without navigation. Native and Mobile
queues were empty. The requested gpt-6.1-luna setup failed upstream: that model is
not supported for the current ChatGPT account and is absent from the native
catalog, despite appearing in the app tool's catalog. No BFF message or settings
update ran in those probes. The user subsequently authorized `gpt-6-luna` with
effort `low` as the standing model for short live tests, without repeated approval.
The subsequent authorized immediate-send check passed using the dedicated test
chat and an isolated BFF with temporary test credentials. The raw report remains
in local test evidence.

- The current native catalog advertised `gpt-6-luna` and supported `low`.
- The BFF returned HTTP 200 / accepted, dispatched exactly once, and received the
  exact synthetic marker reply. There were no automatic retries.
- Native metadata and the persisted context for the accepted turn both confirm
  `gpt-6-luna` / `low`; this is execution evidence, not only requested settings.
- The account and the independent reader's loaded-thread set remained unchanged;
  no Desktop navigation occurred. Production BFF/state were not used or restarted.
- The test owner already used Luna/low, so zero settings updates were needed.
  Changing model/effort and shared queue behavior remain separate live gaps.

The preliminary app-tool setup completed on Luna/low but did not return the
requested READY marker: that agent attempted an unauthorized cross-thread relay,
which automatic review rejected. It is not counted as a successful smoke reply.
The later direct BFF marker check above is the successful send evidence.

## Deployment checkpoint and release limits

The initial account-bound replacement cleared two registrations after a fresh
reader saw a different account; no durable auth backup existed. Pairing was not
preserved in that attempt. The user subsequently paired the phone and explicitly
requested that pairing belong to this PC independently of native Codex login.

The host-bound-pairing change implements that revised requirement. At 04:52 UTC
on 2026-10-29, the deployed BFF started with the current account and preserved the
one existing device record, stable host identity, empty queue/pause state and all
eight protected attachments against a private pre-start hash snapshot. This does
not recover the two records erased earlier. Pending old-source responses now use
409 source_changed instead of revoking the device; saved queue rows are paused.
The 189-test BFF regression suite passed, including legacy auth migration, refresh,
receipt replay protection, source races, and explicit revocation.

A fresh hostname-verified TLS probe through existing loopback nginx passed with
eight models and independent plugin availability (composer 570 ms). Absent and
revoked tokens returned 401; the temporary test registration was revoked. No
message or Desktop navigation occurred. The test chat had no ready owner at that
later read; the earlier successful Luna/low send remains the live execution proof.
Phone/VPN routing is not covered. Final signed-upgrade evidence is recorded below.

## Final candidate acceptance

The complete upgrade run against the final host-bound BFF passed with all actual
Compose scenarios and the four-test composer prototype. Version 0.9.0 upgraded to
0.10.0 with its registration/encrypted state preserved. Node: 189/189; JVM: 120/120;
lint: zero errors, twelve existing warnings. No skipped tests are counted as passes.
The final native screenshots were inspected, including queue/keyboard allocation,
conditional actions and model/effort selection. The bounded queue scroll viewport
can show a partial row when the keyboard leaves little height; dismissing the IME
or scrolling exposes the remaining queued content. This is not original-runtime
parity evidence.

Measured on the isolated API 35 x86_64 emulator with synthetic BFF data: cold
start 1894 ms (3,000 ms budget), chat open 653 ms, background recovery
546 ms. AudioRecord captured from the virtual microphone and reached the
synthetic transcription HTTP route; physical acoustic recognition is unverified.

Release APK: 35,298,466 bytes; versionCode 10; prior signing identity retained.
SHA-256: dbad19151f5f54e368b25ef96cdad03899706110f6b1cb110e060ea88a4e4e5f.
Evidence: artifacts/ui/result.json, artifacts/ui-composer-reference/result.json,
.local/composer-fidelity/upgrade-host-pairing-final.log and
.local/composer-fidelity/artifact.json. The reports capture the pre-commit
revision with dirty source and bind the tested candidate by its exact APK hash.

## Reproduction

```powershell
.\scripts\mobile.ps1 verify --bff-only
.\scripts\mobile.ps1 android-test
.\scripts\mobile.ps1 ui --composer-reference-only
.\scripts\mobile.ps1 ui --upgrade-from artifacts/codex-mobile-0.9.0-debug.apk --baseline-modern-ui
```

UI reports record source revision/dirty state and candidate APK SHA-256. Keep
local private live reports separate from synthetic screenshots. Original runtime,
physical acoustic recognition and cross-client shared queue are not emulator
acceptance results.

## Publication

Release v0.10.0-preview.1 was published at 05:04 UTC on 2026-10-29 from commit
edaa05f5d9421d91580606ae5e97ec6449b0def6. Both uploaded assets were downloaded
from GitHub again; the APK size/hash and checksum sidecar match the tested bytes.
Private evidence: .local/composer-fidelity/publication-receipt.json.
Shared queue, changed-settings live execution and original runtime remain the
explicit open gaps above; publishing this preview does not close those tasks.

Correction (permanent-device-pairing audit): the one production record preserved at 04:52 UTC was a revoked temporary probe, not a subsequent phone registration. No active phone registration remained. Synthetic emulator pairing preservation is separate evidence.
