# ChatGPT Android Remote composer: source and partial runtime reference

Inspected on 2026-10-29. This records facts from the signed Android package and
four user-supplied original screenshots, confirmed as version 1.2026.293.
It is not a claim of candidate equivalence. The owning
[maintenance procedure](../original-composer-maintenance.md) and
[state matrix](composer-state-matrix.md) still require runtime comparison.

## Package and evidence boundary

The fresh APKPure download listed as latest was version **1.2026.293 / 2629319**.
Its XAPK SHA-256 is
`38cd3cbec61a59da3a4c7b2c6d7242dcabaaa2fb04245810d0510369012df892`.
The base APK and three splits match the previously pinned bytes. The offline
inspector verified every APK's package, version and accepted signing fingerprint;
its comparison was `unchanged`. See [the pinned inventory](chatgpt-android.json)
for hashes and acquisition URLs. Local inspection evidence is
`.local/upstream/latest-20261029/verified.json`.

Selected DEX classes and resources were inspected read-only, using JADX 1.5.6.
Complex methods required fallback instruction output; decompiler-inferred
variable names and broken reconstructed branches are not treated as behavior.
The class/method and resource identifiers below refer only to this pinned build.
Extracted code, assets and package files remain outside Git. No extracted code
or assets are incorporated in the companion APK.

## Composer and model control

| Source identifier | Confirmed static fact |
| --- | --- |
| `e191.a`, `l0l.a` | The Remote prompt component is marked `CodexRemotePromptComposerContent` and delegates its editor/control slots to the shared composer. |
| `gpm.a`, `gpm.b` | The component contains a model settings chip, marked `CodexRemoteComposerModelMenu` / `CodexRemoteComposerModelMenuChip`, with current-selection information. This supports a discoverable current-value control; it does not establish two permanently separate model and effort chips. |
| `gpm.b`, `bbv0.u` | The chip uses a 34 dp minimum height, 12 dp horizontal / 4 dp vertical inner padding, and 2 dp spacing in its content row. These are source constants, not measured screen bounds or touch-target measurements. |
| `gpm.c` | When supported, reasoning-effort choices appear first, followed by a divider, then a `codex-remote-model` submenu. A separate `codex-remote-speed` submenu is conditional. Service speed is distinct from reasoning effort. |
| `gpm.c`, `gpm.f`, `apm` | Model choices come from the actual catalog. Hidden entries are filtered; preferred entries can be grouped separately, with an `Other models` submenu for the remainder. Selection compares model IDs, not labels. |
| `w60` case 10 | A model selection emits the selected model ID and context through the model-change action (`hfk`). This callback alone does not establish popup dismissal or keyboard behavior. |
| `plk.a` | An alternative reasoning slider is feature-gated. It requires an enabled selection, a current model/effort, more than one supported effort, and membership of that effort in the supported list. Otherwise the menu control is used. |
| `plk.c`, `olk`, `nlk.invokeSuspend` | The slider commits a changed pending effort through `jfk`; duplicate values are suppressed. The deferred commit path uses a 1,500 ms delay. This does not prove that the slider is enabled for the user's account. |

Useful string-resource anchors in `res/values/strings.xml`:

| Resource | English value |
| --- | --- |
| `_58d` / `0x7f1305aa` | Loading model |
| `_58e`, `_58f`, `_590`, `_591`, `_592` | Effort; Intelligence; Model; Other models; Speed |
| `_593`, `_594` | Remote reasoning effort; What should we code next? |
| `_664`, `_665` | Select model; Select reasoning level |
| `_51c` | Remote model settings: %1$s |

The four captures establish compact active input, expanded input above the IME,
the effort-first popup, and the recording strip. They disprove the earlier extra
model footer and recording-above-editor implementation. Full gesture traces,
viewport density/font scale, expansion limit, dismissal and effective catalog
remain unverified. These constants do not establish those missing facts.

### Service speed trace

These paths refer to the same pinned base APK. They are source evidence, not an
original submenu recording or proof of its dismissal gestures.

| Path | Confirmed behavior |
| --- | --- |
| `gpm.c` → `epm`, `jpm.c/d` | Speed follows Model. It is enabled only when settings are editable, a fast/ultrafast choice exists and the current tier is not `flex`. An unavailable current fast/ultrafast tier can keep the entry visible but disabled. |
| `jq0` case 22, `L129`–`L1ef` | Orders nullable Normal, fast, ultrafast; advertised or currently selected speeds determine the additional rows. Speed levels do not come from reasoning effort. |
| `fm2` case 3, `L31b` | Selecting the same abstract speed does nothing; a different nullable `kol` value reaches the callback. |
| `az81.j/n/q/B` | Maps catalog IDs/names (`fast` or `priority`, and `ultrafast`) to abstract speeds and back to the model's actual tier. `flex` is distinct; ordinary/default maps to Normal. |
| `k6c`, `Ld5`, `hpm` | Dispatches NewThread to `efk` and OpenedThread to `kfk`; this is a settings-context distinction. |
| `omm.z`, `kfk` branch | Rechecks editability, constructs changed settings with `az81.B`, suppresses equal values, updates local state and chooses the local `Z` path or `sp` case 12. |
| `sp.invokeSuspend`, case 12, `L54d` | Calls `omm.R` with an `rki` operation, then `omm.H` for the opened-thread settings. This identifies the remote-settings continuation, not a message send. |

The companion uses a separate authenticated partial-settings operation verified
against the installed Desktop owner, rather than transmitting Android's internal
actions. Its catalog/current-tier observation and live HTTP evidence are in
`../codex-audit.md`. The original's full submenu capture, pricing text, exact
selection/dismissal and keyboard gestures remain UNKNOWN. Source-confirmed order
and a passing candidate interaction do not close matrix row M06.

### Permission picker and submission trace

These references were traced in the same verified 1.2026.293 APK on 2026-10-29.
The required APKPure `.com` version page could not be opened during this follow-up;
that failure is not evidence of an unchanged latest version. The pinned verified
package remains the audit target, not a newly accepted runtime baseline.

| Path | Confirmed behavior |
| --- | --- |
| `ov81.a`, tag `CodexRemoteComposerPermissionPicker` | Enables the picker when at least one available choice differs from the current selection. FullAccess has distinct tinting. |
| `gtk` / `itk` | Define Default, AutoReview, ReadOnly, FullAccess, and CustomConfig. These are permission presets, not collaboration modes. CustomConfig carries an `ftk` value. |
| `nc0.invoke`, case 4, `L66b` | Prepends a current choice absent from the available list as a checked disabled row, then preserves the supplied list's order. Selection calls `v31`, case 21. |
| `bz81.f` | Labels come from `0x7f1305f9` (Auto-review), `5fb/5fc` (Custom/Custom config), `5ff` (Default permissions), `601` (Full access), `603` (Read only). The custom label tests whether `ftk` contains explicit configuration. |
| `ftb.invoke`, case 5, `L1a0` | Wraps the chosen `gtk` in `ifk` with `hpm.b` (OpenedThread). |
| `ksm.z`, `ifk` branch, `L4c1`–`L50a` | Rechecks membership in `isl.n`. For OpenedThread it resolves the chat ID and applies `h76`, case 5, to local state; it does not call a permission-update RPC here. |
| `h76.invoke`, case 5 → `msm.u` | Updates the selected chat's entry in a host-scoped local permission map. Changing hosts cannot reuse the old host's map. |
| `k2b0.k`, `gak.a` | Resolves the locally chosen or remembered available preset before the fallback current selection; an unavailable custom current profile is not automatically converted to Default. |
| `tnm.z`, `L231`–`L260` → `lnm` → `tkj` → `ijj.d0/e0` | Submission uses an explicit selection or an available remembered chat selection. `ijj.e0` constructs `uqm` and dispatches `turn/start`; permission selection travels with submission. |
| `c091.f/h/i` | Default and AutoReview use on-request approval with workspaceWrite; their reviewers differ (`user` / `auto_review`). ReadOnly uses on-request/user/readOnly; FullAccess uses never/user/dangerFullAccess. Workspace and custom policy construction retain additional details, not just these labels. |
| `ijj.e0`, `L1a6`–`L2db` | CustomConfig compares approval, reviewer and sandbox against current values and can omit unchanged overrides. Workspace comparison includes roots, network and temporary-directory flags and read-only access. Do not replace a custom policy with a coarse preset inferred from one field. |
| `ijj.t`, `L1a0`–`L239` → `K/L`, `c091.c` | The local-host branch reads `config/read` and `configRequirements/read`, filters the standard presets by allowed approval policies, reviewers and sandbox modes, and appends an explicitly configured custom entry if allowed. The other branch returns the fixed standard list. These branches must not be conflated. |
| `c091.p` | Normalizes the older reviewer value `guardian_subagent` to `auto_review` for these comparisons. Do not infer availability by comparing only one spelling. |
| `ttm(List)` | Default/Auto-review workspace policy carries cwd roots, type workspaceWrite, a default `qfl` read policy and three false booleans. The installed native schema has false defaults for networkAccess/excludeTmpdirEnvVar/excludeSlashTmp; its older shape lacks readOnlyAccess. Do not fabricate support for that field. |

Implementation consequence: do not copy the immediate speed-setting route for
this control. The audited OpenedThread permission choice is editor state first;
its send path carries the override. NewThread uses a separate branch. The APK
falls back to Default if its filtered list is empty, and its requirements reader
has an error fallback; those paths are not evidence that a managed PC accepts
Default. For our BFF, missing requirements must remain unknown and cannot authorize
a speculative permission change. Bounded current-owner observation is now verified
against the installed Desktop: one dedicated test chat classified as Custom and
this active work chat as Auto-review. The new API exposes only enums. The
installed Desktop's `_ke` resolves latest permission overrides and
named profiles; its `allowedPermissionProfiles`/newer `autoReview` requirements
extend the APK's older filter grammar. These are conservatively unavailable for
legacy choices until audited. An isolated existing-owner idle submission of the
ReadOnly mapping returned PERMISSION_OK on GPT-6 Luna/low; its saved turn context
confirmed on-request/user/read-only. Original settings were restored. The following
implementation adds the native shield with local per-chat intent, a bounded
message field, dispatch validation and queue/retry preservation. A real loopback
BFF request separately confirmed the same actual execution policy and restored
the test baseline; eight candidate composer scenarios include permission selection,
retained IME and read-only display during queued-text editing. These checks do not
establish original menu gestures/geometry. Changed permission steering is refused;
shared native queue integration remains disabled. Matrix P01 is not MATCH from
candidate tests alone. No permission field was written to a work chat during this
audit. The separately inspected Desktop
`updateThreadPermissions` API is not proof that Android calls it on selection.

### Shared layout and recording trace

`e191.a -> sht.e -> pup.h -> vzd0.a -> lzr.h` identifies the shared multiline
layout. `lzr.h` uses a `TextFieldAlpha` transition, supporting a retained input
connection when another state replaces its pixels. It does not by itself prove
every focus/IME branch. The user captures show the keyboard still open in both
the effort popup and recording state.

`r8w.a` is `DictationSimpleActiveContent`, with a 44 dp source height
(`bbv0.q`). `r8w.b` delegates to `rw81.g` (`RecordingWaveform`). Cancel is
`hn81.e`; trailing controls are `r8w.e`. The square uses resource `0x7f1320e8`
(Stop recording); the arrow uses `0x7f1320e9` (Tap to send recording).

The callbacks are distinct: `w9` case 19 emits false; `l46` case 21 emits true.
`g6c` case 1 retains and forwards the value. Through `tn81.f`, `fq7` case 25
creates `g5w`, gating its send flag on the supplied readiness callback.
`uaw.F -> dp` case 7 / `n3a` case 3 forwards that flag through `z0w.a` to
`wxv.v`. The success path distinguishes the corresponding
`ChatgptDictationEndAction` values SEND_PROMPT and INSERT_TRANSCRIPT; the finish
triggers distinguish SEND_BUTTON and STOP_BUTTON. This confirms that treating
both buttons as the same Finish action would be an interaction difference.

The candidate therefore keeps Stop as insert-only and gives the explicit arrow
the ordinary composer send/queue path after a successful transcription. Cancel,
failure, retry, target changes and overflow clear that intent. Question answers
and queued-text edits retain insert-only dictation. Original retry/error flows
are not yet observed; these recovery choices remain explicitly candidate behavior.

## Pending-message rows and actions

`yz81.a` is marked `CodexRemotePendingReplyContainer`. An empty supplied list
produces no rows. A nonempty list is iterated into individual pending-reply pills
(`yz81.b`, `CodexRemotePendingReplyPill`). The container applies 16 dp horizontal
padding and 4 dp spacing between rows. This component does not implement a
collapsed count or a local row-count limit. Upstream list limits and runtime
clipping remain unverified.

The row body (`xrk`) renders a text preview, conditional `Failed` / `Sending…`
status and a 16 dp overflow icon with `Pending reply actions` accessibility text.
The icon is placed in a 32 dp box (`bbv0.o`); the icon size is not the entire
touch-target size. Row content has 6 dp vertical padding. Horizontal padding
varies with its interaction state. A conditional row gesture and the overflow
share a callback; no separate preview-editor interaction is established.
The exact preview line limit, corner radius and minimum row height remain
unverified.

The popup builder (`yz81.d` → `zrk.invoke`, case 0) inserts the following actions
in this order. Each entry is conditional on the supplied row-action state
(`urk`). A false flag skips the menu-item insertion entirely; it does not create
a disabled row. Unsupported Edit and Cancel entries are therefore absent.
`yz81.a` computes reorder flags from the row's position in its eligible reorder
group: Move up requires an index greater than zero; Move down requires a valid
index below the group's last index. The first eligible row omits Move up, the
last omits Move down, and a sole eligible row omits both. Other state/capability
conditions can omit additional actions.

| Order | Label | Static mapping / condition |
| --- | --- | --- |
| 1 | Edit message | `bv71.b` → `sln` case 3; `urk.b` |
| 2 | Steer instead | `bv71.d` → `iln` case 8; `urk.d` |
| 3 | Retry or Resume queue | `e2` case 8; shown for `urk.g || urk.h`; Retry when `urk.h`, otherwise Resume queue |
| 4 | Move up | `bv71.f` → `tkn` case 9; `urk.e` |
| 5 | Move down | `bv71.g` → `aln` case 7; `urk.f` |
| 6 | Cancel message | `bv71.i` → `tln` case 3; `urk.c`; destructive menu styling |

Corresponding string IDs are `_6fc` (Edit), `_703` (Steer instead), `_702`
(Retry), `_701` (Resume queue), `_700` (Move up), `_6ff` (Move down), and `_6fb`
(Cancel message). `_6fd`, `_6fe` and `_708` identify Failed, Pending reply
actions and Sending respectively. `_709` / `_70a` identify Queue / Steer.

`wqp0` contains separate queue removal, reordering and editing paths with
source-state revalidation. The edit-state transformation (`rj2`, case 4) replaces
the matching queued item while retaining the other rows.

The entry and submission paths now establish that Edit uses the shared main
composer, not a separate text dialog:

| Source path | Confirmed behavior |
| --- | --- |
| `mz81.b` (`CodexRemotePendingReplyOverlay`) → `p60`, case 5 → `fdk` | The queued row ID enters the edit action through the pending-reply overlay. |
| `yz81.f`, `fdk` branch | Looks up that row in `jfy0.W`, rechecks its edit capability, reconstructs its draft and emits `shp0(chat, row, draft)` to establish an edit context. It writes the queued text into the shared `tbo.a` / `d03` input state using `oyy0`, with the text selection at its end. |
| `yz81.f`, `hgk` submission branch | Reads the shared input, emits the draft update, and consults the chat's entry in `bvp0.l`. An existing edit context produces `mjp0` for the selected queued row instead of an ordinary new-message action. |
| `wqp0.q` → `rj2`, case 4 | Applies the edited queued row while retaining the other rows. |

The selection operation is explicit: the edit handler calculates the queued
text's length and passes that same value as both selection endpoints through
`h8p0.a(length, length)` into `oyy0`, then updates `d03`. This is a collapsed
cursor at the end of the queued text, not a selection of the entire message.
The companion's first shared-composer implementation changed only the String
value of `BasicTextField`. That overload retained its existing internal cursor
when the independent draft was replaced by queued text, so it did not reproduce
the source's explicit selection change. A candidate behavioral check confirmed
the mismatch: opening a 24-character queued message from cursor zero retained
`TextRange(0, 0)` instead of `TextRange(24, 24)`. The native reconstruction needs
an explicit editor-value selection for each edit context while preserving the
independent draft's selection separately. This candidate regression is not an
observation of original-runtime focus or keyboard behavior.

These are verified static callback/state paths in this pinned package. They
supersede the earlier provisional separate-dialog interpretation. Selection at
the text's end does not prove an IME focus request. Original Cancel-edit behavior,
restoration of an independent draft, effective per-row model/effort restoration
and focus/keyboard transitions remain UNKNOWN. The companion's explicit Cancel
and independent-draft preservation are safety requirements, not claimed original
runtime observations.
`Cancel message` is a queue action; it must not be confused with cancelling an
editor or recording. Original `Steer instead` naming does not establish that the
companion's separate Mobile queue has identical dispatch semantics.

## Runtime availability and remaining evidence

Complete original-runtime profiles inspected: **none**. Four user captures supply
partial runtime evidence for the compact/expanded input, effort menu and recording
strip. The user confirmed version 1.2026.293 and later corrected the profile to
Nubia Z60 Ultra, font size Large, weight Default and system-default display size;
exact density/numeric font scale and gesture traces were not read. Agent-operated
original installation/launch, menu selection,
queue editing and acoustic checks: **NOT RUN**. Candidate emulator tests belong
to candidate evidence and cannot fill these original rows.

This downloaded split set supplies native libraries for **arm64-v8a**. The
existing isolated project emulator uses the API 35 default **x86_64** image,
without Play Store. No compatible ARM translation or ARM emulator profile was
established. The downloaded set is therefore not a demonstrated runnable
original reference on the current emulator.

A practical next observation target is a separately authorized ARM64 reference
device, or a separately verified compatible isolated emulator profile, with the
original app and an authenticated account that exposes Remote/Codex. Record that
profile and the opened menus before comparing against the candidate. No personal
app reset, credential handling or device installation was performed in this audit.

The manifest exposes a `com.openai.chat` / `codex` / `/open` deeplink through
`ChatGptDeeplinkActivity`. Its existence does not bypass authentication or prove
that a disconnected, unauthenticated composer preview is available. Shared
Desktop queue integration remains subject to its independent live-source gate.
