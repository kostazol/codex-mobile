# Desktop goal intent and compact controls — 2026-11-01

The user's latest correction and supplied Desktop capture explicitly replace the
previous placement: Plus → Goal, the ordinary editor, a Goal footer indicator,
and goal-row state/pause/play. Details must offer Edit goal (back to that editor)
and Remove goal rather than a normal Refresh action. This is an intentional
entry-point/presentation change; it does not retire any supported goal action.

## Desktop source trace

Running Windows package remains OpenAI.Codex_26.1027.3384.0 with 19 processes.
Read-only private copies retain the provenance recorded in goal-controls-20261030.md.
In composer-content-e36dff9dfe56.js:

- Oq around 29332 interprets explicit goal intent independently of the ordinary
  composer mode and reads the existing promptRaw. Goal selection is not a normal
  model message with a magic textual prefix.
- The submit path around 29405 calls Oq, obtains the current goal, and requires
  confirmation for a changed objective or goal attachments before Eq sets it.
- AL around 9988/OL around 9930 render the Goal footer and its clear-intent action.
  Clearing that intent is distinct from deleting the active goal row.
- hTc in app-initial around 550570 uses goal intent to prefer multiline input.
- dN around 2639 retains the connected goal's native status and action mappings.
  Bbi/Vbi around 268850 in app-initial use setThreadGoal/setThreadGoalStatus;
  these remain the native goal operation, not ordinary message submission.

The new user capture is independent reference evidence for the requested layout;
candidate screenshots are not a substitute for original gesture/runtime parity.
Android version check on this task again finds the .com page unavailable and
[the .net listing](https://apkpure.net/ru/chatgpt/com.openai.chatgpt/download)
at 1.2026.300. The retained 1.2026.293 binary is not promoted to that new version;
the required XAPK endpoint was already recorded as HTTP 403 in the preceding
same-day audit. No original binary/runtime equivalence is claimed.

## Native reconstruction

One BasicTextField remains mounted across normal, queue and goal input. Goal intent
stores its own bounded draft/context/revision, so cancellation, restart, voice
insertion and accepted submission preserve the message draft/files/settings.
Normal Send and recorded Send route to the goal API only while that explicit
intent is selected. Goal text never becomes a queued/ordinary message.
Goal replacement uses the existing edit operation after explicit confirmation;
known-empty creation retains its existing revision guard. An uncertain operation
can leave goal intent while retaining its exact receipt and objective for review.

The tray retains its joined position. Pause/play always conveys the known native
state; supported actions remain enabled only against a fresh goal page. Delete
moves to details, and Edit preloads the normal editor. Only recovery errors expose
read/receipt retries. Existing stable interaction test names retain their complete
action assertions at the newly requested entry points; the unsupported test now
asserts a visible disabled state icon rather than an absent icon.

## Transport remains unresolved

The current app-server proxy help exposes only socket/config/feature options.
There is no documented owner-forwarding goal option. The audited IPC handler
table still omits goal commands and a generic app-server request handler. Native
goal writes on a different writer remain refused as recorded by the earlier
dedicated probe. No Desktop patch, navigation, restart, lease takeover, consent
reply or textual prompt is used as a substitute. Layout fidelity is not evidence
that this ordinary-Desktop mutation gap is solved.
