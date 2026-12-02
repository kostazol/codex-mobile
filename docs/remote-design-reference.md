# Native Remote design reference

Reviewed 2026-10-28. This is a source/design audit, not a claim that the reference
applications were run on this device. No reference code/assets are shipped.

Composer/queue correction, 2026-10-29: this historical audit did not establish
original runtime parity. Follow [the maintenance procedure](original-composer-maintenance.md)
and its state matrix for new work. In particular, the unopened original model menu
did not justify hiding model/effort under `+`. That was a local implementation
choice, not a verified original interaction.

## Actual phone references for 0.4

The user supplied phone captures of original Remote and the prior native preview.
These now take precedence over assumptions drawn from the cached APK or PWA:

- Black chat canvas with floating, rounded navigation/title/action groups.
- Compact single-row composer in the supplied captured state. The original
  model/effort menu was not captured. Preview 0.4 put model, plugin and file
  controls in the secondary **+** sheet; that placement was not established by
  the original reference and is not a requirement for future changes.
- Project context beneath the title only when source metadata supports it; no
  invented PC/host label.
- Readable paragraph rhythm, monochrome underlined links, and a question card
  with source prompt, radio choices, an optional text answer, Skip and Send.

The later OpenChamber phone captures show an Activity summary, compact individual
tool rows, and the selected command/output expanded for inspection. Native 0.4
uses that interaction while retaining Codex source status, failure and truncation
semantics. File-diff totals, elapsed durations and other metadata are not inferred
when the source does not supply them. Private captures/transcript content are not
copied into repository assets or test fixtures.

## Desktop subagent reference for 0.5

The supplied Desktop capture shows a parent conversation beside a separate
Subagents panel, a selected child's own transcript, and a Back action. Mobile
preserves the relationship and independent history using a compact header-menu
entry, a native list sheet, and a full-width child conversation with Back to parent.
The child's real name and observed status are shown; unavailable status remains
explicit. Nested inspection keeps a bounded parent path and reading anchors.
This preview permits viewing only, with execution controlled by the parent.
The reference is a supplied screenshot plus a read-only source/runtime audit,
not a claim that Desktop's complete subagent management UI has been replicated.

## Original ChatGPT Android

The existing read-only sibling inventory contains ChatGPT 1.2026.293 (2629319),
downloaded earlier from APKPure. Current SHA-256 was rechecked:

- XAPK: `38cd3cbec61a59da3a4c7b2c6d7242dcabaaa2fb04245810d0510369012df892`
- Base APK: `c4a6ffdde56ee170ef0e7c1152ce7a98bc2d789bb1f30816def470dd3c421630`

The sibling `docs/mobile-upstream.md` records verification of all split signatures
against OpenAI's published association. The mutable latest download URL did not
open in the research browser; this audit uses the pinned cached package, not an
unverified claim about today's latest binary. The original APK was not installed
or run. Targeted decompilation is incomplete and has warnings.

Codex Remote is native Compose: `dol` host identity, `gpm` model choices, `ov81`
permission choices, `ew81` composer status, `apl` project/model/reference refresh.
Resources explicitly distinguish projectless work, project loading, model/effort,
permissions, named plugin references via `@`, and expandable reasoning history.
Internal Default/Plan API modes are not a substitute for the permission control.

## Neighboring PWA

Read-only sources: `docs/mobile-header.md`, `docs/mobile-layout.md`,
`docs/openchamber-mobile.md`, `assets/mobile-composer.css`,
`src/browser/mobile-sidebar.ts`, `src/browser/thread-activity.ts`.

The adapted PWA already separates the compact Priority/recent title switcher from
full project navigation; settings has a separate page. The compact editor expands
in place. Its secondary row is permissions and model/intelligence. Native plugin
search has names, checked selections and honest empty/error states. The activity
catalog alone is not proof of current execution; owner observations are required.
Saved screenshots from October 26 informed layout, not current runtime claims.

## OpenChamber

Reviewed public commit
[`aaf45d94044d0c6810e8c872ff17cdc0ccd195d4`](https://github.com/openchamber/openchamber/tree/aaf45d94044d0c6810e8c872ff17cdc0ccd195d4).
Its mobile app uses Capacitor/WebView. Useful interaction references:

- `packages/ui/src/apps/MobileSessionsSheet.tsx`: projects and settings footer.
- `packages/ui/src/apps/MobileSessionSwitcher.tsx`: bounded recent session switcher.
- `packages/ui/src/components/chat/composer/ui/MobilePillComposer.tsx`: compact
  input/action row separate from secondary model controls.
- `packages/ui/src/components/chat/message/parts/ToolPart.tsx`: collapsible tool
  status with failures visible in the compact state.
- `packages/ui/src/components/chat/message/parts/ReasoningPart.tsx`: bounded
  expandable user-visible reasoning presentation.

Three repository mobile screenshots were inspected. OpenChamber was not launched.
Its global plugins/MCP settings do not equal Codex message plugin references.
MIT, copyright 2025 Bohdan Triapitsyn; no implementation code was copied.

## Data boundary

Desktop exposes `reasoning.summary` for this user-visible display; raw
`reasoning.content` must be excluded. Older Desktop projects can reside in explicit
saved thread assignments while native `thread.projectId` is still null. Native
project metadata maps the saved project identity. Working-directory equality is
not proof of project membership. All reads remain observation-only.

The initial preview used bounded current-turn activity and a twenty-item detail
window. ADR 011 supersedes that implementation: ordered timeline pages preserve
source chronology and exact `thread/items/read` supports an explicitly selected
older tool item. Neither a summary page nor a bounded timeline page claims complete
history. Read the current contracts and ADR 011 before changing projection limits.

Async questions are projected from the native published question structure and
answer receipts. The card never invents a pending question from ordinary message
text. Closing dismisses the card; Skip is persisted locally in the question's
account/chat scope. Neither sends a cancellation to Desktop. Its explicit Send action
uses the existing owner and a separate durable receipt. See
[the question architecture decision](decisions.md#adr-007--phone-reference-questions-and-explicit-tool-inspection-accepted)
for the acquisition and response limits.
