# Keep message history aligned with original ChatGPT

Owner correction, 2026-11-08: complete final answers and other message bodies are
required. Lazy group disclosure does not authorize byte-clipped messages. Preserve
whole events with explicit earlier continuation; hard admission failures are
errors. See [the correction and evidence](reference/complete-history-messages-20261108.md).

Latest user correction, 2026-11-01: observed read failures share one compact
bottom recovery surface; equal causes do not repeat. This supersedes inline/top
retry placement below, while top/group load progress and source continuity stay
required. Read ADR 049 and reference/conversation-read-recovery-20261101.md.

Lazy adapter correction, 2026-10-31: completed-turn summaries and group counts
are prepared on the PC. The APK receives closed descriptors, not hidden bodies;
outer work and nested action groups load independently on expansion and reuse
their volatile body cache. This explicitly supersedes the requirement to drain
closed spans before showing older completed-turn summaries. Global older-turn
paging stays at the top. Only an opened group may show its own top continuation
and loading state. A group read failure uses the shared bottom recovery surface.
Verify the current Desktop history projection against authenticated C# HTTP and
production Android screens, including closed groups that issue no body requests. See
[the lazy-history contract and evidence](reference/lazy-history-groups-20261031.md).

Desktop hierarchy selection, 2026-10-31: the user's latest four captures select
Desktop history as the interaction reference for completed turns and nested tool
groups. This supersedes the original Android hierarchy for that scope. Preserve
downward disclosure, top-only source paging, questions/media, bounded read-only
details and native APK UI. See [the Desktop trace](reference/desktop-history-groups-20261031.md).
Repeat nested expansion/collapse anchoring and process restoration as well as
existing history and signed-upgrade checks; do not modify composer styling.

Viewed-image correction, 2026-10-31: the user selects Desktop imageView disclosure
with a thumbnail below. Preserve native item identity/order; repeat expansion,
thumbnail tap, native preview, missing-image retry, scope and signed-upgrade checks.
Do not infer media authority from plain text or ship raw local paths. See
[the source/evidence note](reference/viewed-images-20261031.md).

Top paging correction, 2026-10-31: render one contiguous source reading window.
Never show older summaries across an unloaded event interval. Source event paging
and older-turn metadata share a single top load/progress boundary, with failures
in the shared bottom recovery surface. Verify the actual
gesture and button, one page per gesture, failure/retry, source-anchor stability
and signed upgrade. Preserve the downward-disclosure exception independently.
See [the paging reference](reference/top-history-pagination-20261031.md).

Downward disclosure exception, 2026-10-31: the user explicitly selects Desktop-style
expansion below the preceding-messages control. Keep that control before revealed
events and anchor its position in the actual reverse LazyColumn during both
expansion and collapse. Test a group larger than the viewport, with older/newer
turns around it. A vertically scrolling prototype alone does not cover this.
See [the disclosure note](reference/downward-disclosure-20261031.md). This scoped
exception supersedes the earlier control-after-work layout and its old assertion.

Question history regression, 2026-10-30: preserve structured source questions and
render exact native reply envelopes as readable answers, including Desktop batches.
Repeat pending-card tap, Skip/explicit reopen, answer acknowledgement, later-turn
receipts and old offline snapshot checks. See [the question reference](reference/questions-1.2026.293.md).

User-link regression, 2026-10-30: exercise both message roles, not just assistant
answers. Imported `[label](https://...)` must show one underlined, tappable label;
`&#x20;` must display as a space. Inspect the actual production user bubble in dark
and light themes, assert visible glyphs on the actual window frame before tapping,
and tap its link to verify the exact destination. Semantics alone are insufficient.
Preserve the
wire/cache source and literal code; entity decoding is display-only, never HTML
execution. Keep supported local-file actions scoped to server-described targets.

Regression added 2026-10-30: workspace file links must render their label and open
native actions, not expose raw Markdown or send a Windows path to Android's
browser. Trace the OpenChamber reference pinned in [ADR 019](session-server.md),
test exact destination/copy, bounded authenticated preview and denied outside
paths. Verify that Download shows the source size, defers file bytes until the
user confirms a destination and streams exact bytes. The 8 MiB preview budget
applies to previews. Keep the file-action evidence scoped to the native actions
the test exercises.

This is the next product objective, explicitly selected on 2026-10-30. Follow the
package verification/update procedure in `original-composer-maintenance.md` using
the user-selected APKPure download/version URLs. Apply the same source-first and
state-matched evidence rules to history; preserve composer exceptions separately.

For every history/text/icon/media change:
1. Check the version page, obtain/verify changed APKs privately, preserve the last
   reference. Record package/split hashes and publisher before extraction.
2. Retrace Remote standard messages, activity rows, aggregate/disclosure handlers,
   formatted text, copy and media actions. Record exact classes/resources and any
   decompiler uncertainty. Never ship extracted code or assets.
3. Update the history state matrix in `reference/history-1.2026.293.md` (or a new
   versioned note). A conflicting original capture reopens the affected states.
4. Reproduce the mismatch with a failing behavior/layout check, then change the
   production native components used by both app and prototype. Keep projection
   identity, pagination, offline snapshots and explicit actions intact.
5. Run JVM and native prototype checks, timeline/attachment regressions and signed
   upgrade. Compare like states and viewport/font/locale/theme to the original.
   Keep captures private/synthetic; no private transcript enters Git or releases.
6. Record implemented, unit-tested, emulator-tested and original-confirmed states
   separately in handoff/release notes. Unknown source/runtime behavior prevents
   an equivalence claim, not an explicitly labeled test candidate.

Do not reintroduce customized activity cards or message styling until the user
accepts the original-style baseline. Existing command details/child navigation
remain functional but do not establish parity for unobserved original menus.

Run the production-component prototype and the complete signed-upgrade gate from
the repository root (one Gradle/UI runner at a time):

```powershell
.\scripts\mobile.ps1 verify
.\scripts\mobile.ps1 ui --history-reference-only
.\scripts\mobile.ps1 ui --upgrade-from artifacts/codex-mobile-0.10.2-debug.apk --baseline-modern-ui
```

Replace the baseline path with the last published signed APK for the next update;
never install with data clearing on the user's phone. The prototype writes private
synthetic captures to `artifacts/ui-history-reference/`. The full run also checks
those components and records the exact APK hash in `artifacts/ui/result.json`.
Match that hash when packaging; archive failures before rerunning. Keep visual
acceptance separate from the synthetic suite's `passed` field.
