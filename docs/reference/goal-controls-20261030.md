# Joined goal and Desktop control audit — 2026-10-30

The deeper 2026-11-01 API investigation is in
[goal-resume-api-audit-20261101.md](goal-resume-api-audit-20261101.md).
It distinguishes two clients of one server (writes work) from two server
instances (the writer conflict), records fresh status-only/clear/archive probes,
and verifies a separate-chat fork fallback without deleting the source.

The latest user instruction extends the connected-queue exception to the goal:
one tray, native edit/delete/pause/resume actions matching Desktop. This is the
target for G02–G05, not a new original Android screenshot baseline.
The pinned Android reference remains 1.2026.293. The requested APKPure .com page
was unavailable; its .net download page still reported 1.2026.293. No new original
Remote runtime observation was possible in the uncertified emulator.

## Read-only source evidence

Installed ordinary Desktop: Windows package 26.1027.3384.0; embedded package
version 26.1027.30824. The current main-process implementation is now in
.vite/build/early-bootstrap chunks, not the old main bundle. Private formatted
copies are in .local/goal-controls. The following hashes identify those formatted
audit copies, not distributable assets or the raw ASAR bytes:

| Copy | SHA-256 | Relevant code |
| --- | --- | --- |
| early-bootstrap-339-096ec1020e8592e0.js | 7327ab5008e73ce42fb470d5464a07c9299563093672d642a38bab12c11c5fcb | Handler table around line 58020: owner discovery, follower turns, settings and queued-state operations; no goal set/clear handler. |
| early-bootstrap-491-e75c34fa1b2c0832.js | c9f0f9acc836491c136f65af6e7c13265c3013cec5314c0f2e8584ca5f73c140 | bv at 37680 edits/activates; status setter at 37793; service setters at 65409/65420. These are host-internal methods, not follower RPC endpoints. |
| early-bootstrap.js | f11702dfe1d37fcb138f2704d935036a263fe67e0c2080f0e5347fd77b30a791 | IPC protocol versions at 12178 expose the same limited follower operations. |

The read-only renderer copies in .local/queue-attachments complete the trace:
- app-initial-4267e52fe5b0.js: atn 130447, otn 130482, stn 130501
  call thread/goal/set or clear with origin=user through the session writer.
  zsn 141506 maps active→paused, paused/blocked/usageLimited→active, and
  budgetLimited/complete→no status toggle.
- composer-content-e36dff9dfe56.js: dN around 2639 joins the goal summary and
  pause/resume, clear and edit actions. Editing uses appendTranscriptItem=false.
- thread-goal-side-panel-content-5cca6590ca2c.js: Save edits/activates the objective.
  File-backed objectives are resolved by the original host; our inline editor
  must not overwrite the reference directive as if it were the objective text.
- app-initial around 269181 identifies the file-backed directive beginning
  "Read the Codex goal objective file at ". This form is read-only in our editor.

Native schemas were read from the private 0.166.0 experimental schema inventory:
ThreadGoalSetParams requires threadId and optionally objective/status/origin/budget;
ThreadGoalClearParams has threadId/origin. Neither accepts an expected revision.
The mobile API deliberately does not expose arbitrary statuses or budget changes.
Pause is not turn/interrupt. A follower user-stop without a turn ID can pause
AND interrupt a turn; that is not a substitute for the goal pause action.

## Confirmed transport limit

The ordinary Desktop coordinator supports the working shared message queue, but
not goal mutations in this installed version. A dedicated Desktop-owned synthetic
chat rejected a direct paused goal write with session_in_use. No goal or turn was
created there. No Desktop navigation, restart, writer takeover or bundle patch.
See private probe.json. A source table alone would not prove runtime rejection;
this probe supplies that independent evidence.

The dedicated direct-server synthetic chat passed resume, pause, edit, pause and
remove. A separate read connection observed each state and the final cleared goal.
Model catalog and settings were checked as gpt-6-luna/low, with a 1,000-token goal
budget. The test goal was cleared. See server-probe.json. The initial immediate
resume of the newly created test thread was rejected; the retry reused that same
dedicated thread and completed. This is direct-server evidence, not proof of
goal action delivery through ordinary Desktop.

## Native reconstruction and verification

Goal is a fixed final row inside the connected tray. Queue rows retain bounded
scrolling; the goal and composer do not scroll away with them. Detail/editor uses
the goal API, never the message composer. Controls are capability-derived.
Editing preserves the independent chat draft and keeps its own draft on error.
A changed goal requires an explicit review before rebasing that editor.

Mutation IDs are saved before dispatch and retained on an uncertain outcome.
Recovery queries the same durable receipt, never automatically replays a write.
Review requires a fresh goal read, including the cleared-goal case. Response
callbacks are bound to the selected chat and account generation.
Control revisions exclude usage-only updates but include objective, status,
budget and creation identity. Fresh checks and per-chat serialization do not
remove the final cross-client race in native set/clear; no atomic CAS is claimed.

Verification records belong in .local/goal-controls and the release handoff.
Native synthetic interactions must remain separate from direct-server and
ordinary-Desktop evidence. G05 ordinary Desktop controls stays DIFFERENCE.
Original visual fidelity and physical-phone acceptance remain unconfirmed.

## Updating this area

1. Recheck the pinned original version using the established composer procedure.
   Record a new reference profile before replacing any accepted baseline.
2. Inspect the installed Desktop ASAR read-only. Follow imports into the current
   main bootstrap and renderer, recording exact handlers, state mappings and
   provenance. Keep extracted code outside Git and the APK.
3. Compare goal get/set/clear schemas and the authenticated follower protocol.
   Do not infer goal support from the shared queue or persisted goal reads.
4. In a dedicated synthetic chat, prove actions reach an ordinarily launched
   Desktop without restart/navigation. Until that passes, preserve the explicit
   unsupported gate. Verify direct-server sessions independently.
5. Re-run G02–G05: joined layout at Large text, edit conflict, pause/resume state
   transitions, deletion, unknown receipt/restart, and preservation of queued
   messages, message draft and permanent pairing.
6. Build and test the exact APK, record its digest, and publish only the claims
   supported by the evidence. A partial candidate must say which transport is
   unsupported; do not mark Desktop goal parity complete.
