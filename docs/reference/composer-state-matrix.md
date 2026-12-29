# Composer and queue acceptance matrix

Current Q01/Q03 candidate target has a user-approved connected-queue exception:
see [connected queue evidence](connected-queue-20261030.md). It does not change
the original Android observation inventory or mark unknown rows accepted.
The later original 14:11 image adds visible Q03 Edit/Cancel menu evidence, with
no new runtime/version or gesture verification.

See [the maintenance procedure](../original-composer-maintenance.md). This is the
required observation/test inventory, **not a claim that these actions exist in
the original**. Discover its actual actions, labels and gestures. Mark N/A only
with observed evidence and a reason; otherwise use UNKNOWN. Do not substitute an
iOS, Desktop, PWA or candidate screenshot for the original Android Remote surface.

Current reference: `chatgpt-android.json`, version 1.2026.293 / 2629319,
with partial user-provided runtime evidence. On 2026-10-29 the user confirmed
version 1.2026.293 for four 1116x2480 captures: C03 (compact active editor), C02/L01
(expanded editor above IME), M03 (effort menu), and I02 (recording strip). Their
visible composition is OBSERVED; the corrected user profile is Nubia Z60 Ultra,
font size Large, weight Default and display size default. Numeric density/font
scale and complete gestures remain UNKNOWN; do not reuse the earlier default-font assumption.
The later original 23:21 capture also establishes Q01's single compact queue pill;
see `queue-feedback-20261030.md`. Queue gestures remain unobserved.
The isolated original APK reaches welcome/login; it supplies no additional Remote
state evidence yet. All other original-runtime rows remain UNKNOWN. Candidate
tests do not establish visual/interaction parity by themselves.

Drift check on 2026-11-02: the required .com version page could not open; the
observed APKPure .net download page lists 1.2026.300. The required .com latest
XAPK endpoint refuses with HTTP 403. Retain the accepted 1.2026.293 evidence;
newer bytes/source/runtime remain unverified. R07 UI-port extraction does not
change the visual inventory or accept a new original baseline.

| ID | State or transition | Required observation and comparison |
| --- | --- | --- |
| C01 | Empty idle editor | Shape, padding, placeholder, current model/effort, attachment/mic controls, disabled send behavior. |
| C02 | Short and multiline draft | Expansion limit, scrolling, focus, keyboard, send target and retained draft. |
| C06 | Oversized paste in chat, new chat or queue edit | Retain complete text in the editor, warn before leaving, offer copy, protect the last valid stored draft and block writes until corrected. Check an emoji across the local UTF-16 boundary. |
| C07 | Clear an edited suggestion | The cross dismisses an untouched offer immediately. After editing, cancel retains the draft and only explicit confirmation clears it. Neither action sends a message. |
| C03 | Active response, empty/drafted editor | Stop, Queue and immediate steering entry points; their exact meanings and transitions. |
| C04 | Confirmed interrupted turn | User-requested Desktop-style Play in the empty editor, a continuation in the same chat with no duplicate input, and ordinary Send when a draft exists. |
| M01 | Open model selector | Discovery path, current selection, model labels, groups/order, dismissal and Back. |
| M02 | Long catalog, model change | Reach last model and effort choices; original selection defaults and draft preservation. |
| M03 | Open/change effort | Available levels per model; current selection; model without effort support. |
| M04 | Next-turn settings | Determine draft/thread/item scope; verify actual model and effort used after send/enqueue/send-now. |
| M05 | Catalog loading/empty/error | Visibility, explanation, retry; plugin load failure must be tested separately. |
| R01 | Conversation read outage/recovery | User-requested single bottom surface, equal causes once, distinct count/details, coalesced read retry, partial success, disappearance after recovery and preserved draft/queue; not an original-parity claim. |
| M06 | Service speed | Original availability/current value/submenu and actual next-turn tier; never equate speed with reasoning effort. |
| P01 | Permission control | Shield entry, current policy, original choices and confirmed effect; unavailable candidate support is a DIFFERENCE, not N/A. |
| Q01 | Zero, one and several queued messages | Position above editor, count/order, compact/expanded states and overflow menu. |
| Q02 | Enqueue while active | Exact payload, settings scope, row identity and cleared/preserved draft; local adding-to-queue row in the connected tray immediately, readable preview, no history duplicate or premature queue actions; accepted row hands off by exact operation ID. |
| Q03 | Queued-item actions | Inventory actual menu and gestures; compare every observed action, including Send now when present. |
| Q04 | Edit and cancel editing | Restore text/files/settings where applicable, preserve unrelated draft and original order. Edit the second row as the first leaves. Preserve input and save once against the refreshed revision. Keep a changed target protected. |
| Q04a | Dictation during a queue refresh | A revision covers all rows, so a revision alone no longer stands for a replaced dictation target. Verify both an unchanged editor receiving its transcript and a changed message rejecting the late result. |
| Q05 | Remove and undo if offered | Correct item identity and payload restoration; no duplicate or reordered delivery. |
| Q06 | Pause/reorder if offered | Source state, ordering, affordances and resume behavior; otherwise record observed absence. |
| Q07 | Send now during active command | Source claim/delivery and UI transition, simultaneous PC action, exactly which item is affected. |
| Q08 | PC-to-Mobile and Mobile-to-PC mutation | Same source IDs/order/content; no Desktop screen switch, cache patch or owner takeover. |
| Q09 | Lost ACK, repeated tap, restart, stale update | Pending/uncertain state survives; no silent replay or deletion; source reconciliation. |
| Q10 | Idle submission versus waiting | Idle ordinary or immediate requests say Sending in history; expected waiting and queue-only submissions say Adding to queue in the connected tray. The reserved placement remains stable until the owner's actual accepted action, allowing an idle/active race to reconcile without replay. If an idle-only attempt races with busy work, the session-owner queue can continue with one waiting row after a confirmed refusal. Ordinary Desktop returns the refusal before queue mutation. Unknown delivery remains unresolved without enqueue or replay. |
| I01 | One/multiple files and plugins | Selection/removal, preview gallery with horizontal paging from the selected file, zoom and pan without paging, failed upload, rich queued payload and retained draft. |
| I02 | Voice recording/Stop/Send/Cancel/error/Retry | Stop inserts text; only explicit arrow requests send/queue; unrelated draft/target preservation and usable recovery controls. |
| I05 | Long recording and silence stop | Speech beyond sixty seconds, short pause reset, a full minute of measured silence, visible completion, complete multipart transcript/retry and temporary-audio cleanup. User-requested exception; original timeout UNKNOWN. |
| I03 | Question answer and microphone | Keyboard/dictation target, dismissal/skip, answered-question lifecycle; compare only where part of the observed flow. |
| I04 | Recording amplitude | Quiet, loud and silent measured PCM, adaptive scale, new-recording reset and cancellation. Check real device acoustics separately from synthetic pixel tests. |
| G01 | Installed goal | Capsule above editor, objective/details/status, confirmed absence, unknown/error and changing chats; observation must not resume a chat or mutate its goal. |
| L01 | IME with long draft, files and queue | Full send/stop touch target above keyboard; reachable queue actions and model/effort. |
| L02 | Read-only, pending send/stop, uncertain delivery | Disabled actions have observable reasons. Review can unlock an idle saved send without losing text or attachments. Cancel keeps the lock. A retry requires separate confirmation. A shutdown error allows receipt checks and manual review only. |
| L03 | Small/large viewport and accessibility | 320/360/412 dp and reduced height; same font scale, locale, theme and IME on reference/candidate. |
| C05 | Suggested next message after a completed turn | At the latest scroll position, the existing message field shows the suggestion with a cross inside the field and the usual send arrow. Scrolling up shows a one-line preview in the editor. Tap it or return to the end to expand the same offer. An explicit request shows progress in the activity row above the editor. Edited text is a local draft and can be cleared with the cross. The composer shows the previous turn's verified model and reasoning effort and uses them to send the unchanged suggestion. When direct send is disabled, Android shows the reason and focusing the field opens normal drafting. A matching completion notification can request the offer for its exact reply. Add to chat requests the offer and moves to the end. |
| L04 | Navigation, rotation/recreation and upgrade | Retained selection, draft, queue/edit state and pairing; stale callbacks cannot modify another chat. A first send immediately has a reachable local chat row, continues after leaving its editor, can be reopened for safe recovery, and hands off to the exact authoritative catalog row without taking over navigation. |

Store one record per profile, with row-level results. Do not mark the whole table
PASS from one happy-path screenshot. Use this compact template in the owning
change's evidence notes:

Additional goal rows (Desktop behavior explicitly requested):
- G02: goal joined below queued rows, above editor, with no standalone floating pill.
- G03: pause/resume/edit/remove; correct state-dependent actions and independent draft.
- G04: stale edit, unknown receipt, restart/review, source change and another-chat callback.
- G05: ordinary Desktop control transport versus direct-server control transport.
  Record each independently; an unsupported Desktop path remains DIFFERENCE.

```text
Reference package/version/inventory digest:
Observed surface and availability:
Device/OS/ABI/viewport dp/density/font scale/locale/theme/IME:
Desktop and CLI versions; capture date:
Row ID; precondition; gesture; observed result:
Original capture/trace (local only):
Native prototype revision/APK SHA-256/capture/trace:
Candidate revision/APK SHA-256/capture/trace:
Geometry/typography/action/semantic differences:
Functional test command/result:
Live-source test command/result, if applicable:
Status: UNKNOWN | OBSERVED | MATCH | DIFFERENCE | N/A with evidence
Remaining gap or explicit user-requested exception:
```

Package updates create a new candidate profile; they do not overwrite accepted
runtime evidence. Revisit affected rows when upstream behavior changes, and run
the full applicable matrix before a composer/queue release. For new semantics,
add a row instead of hiding the change in a generic screenshot or test count.

The 2026-10-29 follow-up evidence is recorded in
[composer-feedback-20261029.md](composer-feedback-20261029.md). The user explicitly
accepts keeping the permission shield visible and truncating the model label
first on narrow rows; retain this exception when comparing L03/P01. It does not
waive the remaining original-runtime comparisons or shared-queue gate.


I01/C02/Q02/Q04/L01/L02 reopened on 2026-10-31 for streamed uploads; see
[attachment transfers](attachment-transfers-20261031.md). Original static inventory
is unchanged. Candidate progress/retry and larger-file checks do not promote
unknown original runtime behavior to MATCH.

G02–G05 reopened on 2026-11-01 for explicit goal creation and detail controls.
See [goal creation](goal-creation-20261101.md). The Android reference listing
now reports 1.2026.300; the required binary endpoint returned HTTP 403, so the
retained verified 1.2026.293 package is not promoted to a fresh baseline. Current
Desktop version matches the goal source audit; its missing forwarding handler
remains DIFFERENCE independently of native server and candidate UI checks.

G06 adds explicit goal creation: enter through chat options with no tray, create
only against known absence, review a concurrent goal without overwriting it,
and retain the independent message draft/queue. Candidate Node/JVM/Compose checks
and production adapter pages are recorded separately from the ordinary-Desktop
forwarding gap and unknown original Android runtime/visual equivalence.

The later 2026-11-01 user correction supersedes G06's entry location and separate
form: Plus → Goal and Edit goal use the same mounted editor. Add G07 for editor
intent selection/cancel/restart, explicit replacement consent, voice Send and
independent draft/files/queue retention. G02–G05 now use compact status/pause/play
and detail edit/delete, without a normal Refresh action. See
[goal editor intent](goal-composer-mode-20261101.md); original runtime parity and
ordinary-Desktop mutations remain separate unresolved rows.

L03/I01/G07 reopened again for the user's attachment-first and system-language
correction. Candidate menu order is Attach files → Goal → Plugins; native checks
cover all menu labels/descriptions, plugin navigation and independent drafts in
Russian/Large text, English and unsupported-language English fallback. Catalog
parity and formatted arguments are checked separately. These native resource
checks do not establish original-runtime fidelity or Desktop goal forwarding.
