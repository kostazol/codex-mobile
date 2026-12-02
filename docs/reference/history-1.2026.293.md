# Remote history reference — 1.2026.293

Identity: use `chatgpt-android.json` and its verified package hashes. Inspection
uses the unchanged private 1.2026.293/2629319 base APK. The latest APKPure page
could not be fetched in this run; this is a pinned reference, not a new-latest claim.

Confirmed static paths (JADX 1.5.6, classes3/4.dex):
- `pkm.g`: `CodexRemoteStandardMessageContent`; delegates native formatted content,
  attachment footer and a conditional copy control.
- `pkm.d`: `CodexRemoteMessageCopyButton`, standard icon-button callback.
- `zt81.a/b/c`: Remote activity body/content/list item.
  `zt81.b` tests the user role (`bxq0.b`), aligns it to the trailing edge and
  explicitly applies width fraction `0.78f`; assistant content uses `1.0f`.
- `rbk0.l`: distinguishes standard `nxk` and activity `lxk` entries. An `sxk`
  aggregate supplies count, incomplete flags and optional duration; its label uses
  `codex_remote_previous_messages` or resource `0x7f130657` for an incomplete count.
- `pkm.b`: expand/collapse action, resource IDs `0x7f13052a` / `0x7f130588`.
- `lmm` / `ac1`: asynchronous previous-message loading. A local fold is not proof
  of equivalence to that upstream loading protocol.

Four original phone captures supplied 2026-10-30 show expanded work before the
final reply, the collapsed count plus divider, white underlined links, a white
overlapping-squares copy icon, blue user bubbles and separate two-column images.
Profile: Nubia Z60 Ultra, 1116x2480, Large font, Default weight/display. Density and
numeric font scale remain unknown. Original emulator login is blocked by Play
Integrity; do not repeatedly retry authentication or replace this evidence with
candidate captures. Some decompiled Compose branches are incomplete; do not infer
all interaction semantics from synthetic variable names.

State matrix (candidate checks are independent of original confirmation):

| State | Original evidence | Candidate check / remaining difference |
| --- | --- | --- |
| Completed, collapsed, expanded | `rbk0.l`, `sxk`, `pkm.b`; supplied paired captures | JVM projection plus native disclosure/order check; local loaded-event count, not upstream aggregate count |
| Active/unknown/partial | Activity path and supplied active captures | JVM preserves user boundaries and active rows, partial count marked `+`; original paging protocol not reproduced |
| Text, bold, links, copy | `pkm.g/d`; supplied white links and copy glyph | Native actual pointer opens exact HTTPS destination; clipboard readback equals raw answer; nested link-label formatting tested |
| User bubble | `zt81.b` 0.78 fraction and trailing alignment; supplied blue captures | Native production bubble; blue sampled from JPEG, not an extracted palette constant |
| User Markdown links/entities | User reports original shows a hyperlink; new 0.11.2 capture exposes raw link markup and `&#x20;`. Rechecked `pkm.g` delegates both roles to `sm5.E` | 0.11.3 native regression passes readable label/space, actual URI tap and white underlined links in both themes; no new original runtime observation |
| Four images outside text | Supplied two-column capture | Native geometry assertions and synthetic image-grid capture; actual media uses existing authenticated preview |
| Single image, mixed files, missing media | Standard attachment footer path; original interactions unobserved | Native attachment regression covers preview, retry, external read-only file access and revoked grants |
| Child navigation and offline/upgrade | Existing source-backed contract, no new original capture | Persist expansion with reading anchor; native signed-upgrade regression required |
| Complex Markdown, long press, zoom/share | Incomplete source/runtime evidence | Existing bounded native renderer retained; exact equivalence unconfirmed |

Long-press menus, original image zoom/share and exact source aggregate counts are
unobserved. They remain fidelity gaps until captured/traced, not hidden PASS rows.

On 2026-10-30 the requested APKPure `.com` page was unavailable; its
[mirror](https://apkpure.net/chatgpt/com.openai.chatgpt/download) still listed
1.2026.293. Reused the verified local package and private JADX `pkm.java`/`zt81.java`
trace. `pkm.g` routes user/assistant content through `sm5.E`; role-specific gates
control copy/selection, not a separate raw Text renderer. Exact internal parsing
and every original gesture remain unconfirmed. Our direct `Text(message.text)`
user branch bypassed the renderer exercised by the assistant-link tests.

Regression baseline: JVM `completedWorkStartsCollapsedWhileUserAndFinalStayVisible`
failed with all preceding events visible (138 tests, one failure). The native
prototype failed both image-row geometry (first top 207px versus second 812px)
and plain HTTPS annotation (no link). Private logs: `.local/history-reference/`.
The representative flat blue region in the original JPEG measured approximately
`#020562`; this is a capture-derived color, not an extracted palette constant.

The native prototype uses production components and a synthetic source. General
captures come from the committed Compose root (system chrome excluded). The new
user-link captures use the actual Android window and assert text pixels over the
blue bubble before the pointer tap, in dark/light themes including a theme switch.
Presentation is allowed at most two seconds without input. Its 1080x1920 emulator
profile is not the phone's matched Large-font
profile; these captures prove component rendering, not a pixel-equivalence score.
The full regression initially expected a removed reasoning-card tap; that check
now asserts visible inline summary text and opening a tool after disclosure.
The attachment regression also exposed fling overshoot after tile resizing;
viewport preparation now uses actual unclipped layout bounds, retaining full-tile
visibility and real pointer/preview assertions. Earlier failures remain private.
