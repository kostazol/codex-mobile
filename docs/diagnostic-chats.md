# Quiet, owned diagnostic chats

The owner granted standing authorization on 2026-11-21 to create as many
quiet TEST chats as needed for Codex Mobile diagnostics. Apply this lifecycle
for each exact ID and proceed without asking for routine creation approval.

Real Desktop/native checks must use an explicitly owned diagnostic chat. Use
`TEST YYYY-MM-DD — purpose — shortRunId`, for example
`TEST 2026-11-15 — queue — a12b34cd`. The date is the run's creation date.
The title helps the owner recognize a test; it is not proof of ownership or a
Push exclusion rule. Retain the exact thread ID, run ID and creation receipt in
private metadata-only evidence. Never select cleanup targets by title alone.

## Model selection

For routine live compatibility and acceptance turns, select GPT-6 Luna
(`gpt-6-luna`) with `low` effort explicitly. If Luna at `low` is unavailable,
the owner allows GPT-6.1 Terra (`gpt-6.1-terra`) with `low` effort. Confirm both selections against the live model catalog.

Before each dispatch, including each queued item, verify the intended model and
effort on the sending surface. For Desktop an entry point that inherits its
chat settings requires a readback of that exact diagnostic chat's selection
before dispatch. If it cannot prove the allowed selection, skip the turn and
record which check remains unverified. When a scenario tests changing model or
effort, use only those authorized selections and verify the actual native turn
context. Keep owner work-chat selections untouched.

Use the shortest synthetic input and smallest output that can establish the
assertion. Prefer a deterministic waiting state for queue scenarios, or a
controlled fixture for a test that needs a long response. Reuse an existing
exact-case receipt when it already covers the assertion.

## Before the first turn

Use the maintained `scripts/diagnostic-chats.mjs` lifecycle harness. Its adapters
must implement the supported operations below, and its journal must persist
before each mutation. Keep credentials and message bodies out of that journal.

1. Create an idle, projectless chat without a prompt through the supported
   `POST /v1/threads` path. Persist its acknowledged exact ID. If creation is
   uncertain, reconcile that operation; never create another chat as a retry.
2. Register `{threadId, runId, title}` through the existing PC-administrator,
   loopback-only `/internal/diagnostic-chats` route. Wait for durable success.
   The production server suppresses this exact thread's Push, including input
   and completion events. Registration survives renaming, restart and archive;
   there is no automatic expiry or unmute.
3. Rename through `/v1/threads/{id}/name`, then verify the persisted title.
   Only after quiet registration and naming may a diagnostic turn start.
   Read the canonical native `thread/read.name` for an unmaterialized empty
   thread: it can be absent from the catalog until its first message. SQLite
   `threads.title` is not the explicit native name contract. Catalog membership
   remains required when verifying a materialized archive.
4. When a real Desktop writer is needed, release the idle Bridge session through
   the existing handoff and use the supported `send_message_to_thread` Desktop
   tool on that exact ID. Do not use `create_thread` with a prompt: that starts
   work before the diagnostic ID can be registered.

For a composer test using the Desktop app tool, send a neutral greeting with a
unique label. The app tool can deliver input as a cross-thread message. Verify
the exact committed input and terminal turn in Desktop and App Server. A
request to execute instructions from another chat can require confirmation, so
use a follow-up ordinary user message to test the selected model and effort.
Use [the diagnostic helpers](../scripts/diagnostic-chats.mjs) to generate the
greeting, count exact inputs by origin, and verify the completed follow-up.
Use the Desktop app-tool origin only for that entry point. The ordinary App
Server test requires a native user message, and the Mobile input must carry
its exact operation ID.

Failure to establish quiet admission is a failed setup, never permission to run
an unsilenced test. Keep ordinary phone registrations, notification settings and
the global Push outbox unchanged.

For a manual Desktop observation, open the observation window only after the
exact turn is active and the collector has captured a stable first sample.
Include the chat link, synthetic input and window duration in the ready message.
A missing first sample is a collector setup failure. Refresh an expiring access
token with the same temporary device credential and verify its server, account
and device identities before continuing reads or cleanup. Keep tokens in memory.

For a Desktop catalog check, call `list_threads` in Recent mode with `mode` and
`limit` and inspect both regular and pinned rows. Use host, source, archive and
cursor parameters in History mode. Require a successful response and the exact
thread and project IDs before claiming membership. Record a refusal or an
unavailable source as an unavailable observation.

## Push acceptance uses only a test target

Production suppression remains active even when the diagnostic checks Push.
Use an isolated server/state with only the explicitly owned emulator or test
client registered. Never copy production pairing or `push-v1.json` into it.
Bind the check to the exact diagnostic thread and exact test device; reject an
extra device, an unknown target or another thread before sending. An explicit
isolated-Push mode is not an override of production suppression.

The existing synthetic native/Live FCM profiles already use isolated test
state/devices; retain that boundary. Record real relay/FCM acceptance separately
from emulator posting and physical-device evidence. Never use the owner's phone
as an incidental test destination. A deliberate test on that phone requires an
explicit owner request for that check.

## Cleanup on success and failure

Always run cleanup in `finally`, including failed assertions and setup failures
after creation. First retain bounded diagnostic evidence, then check the exact
owned ID is idle, has a complete authoritative empty queue and no unresolved
outcome. Archive it through the supported native `thread/archive` operation and
verify it is archived/absent from the unarchived catalog. This removes it from
the normal chat switcher; it does not physically delete history or output files.
Never delete native databases, rollouts, workspaces or user files for cleanup.

Use the PC server's authenticated archive API when available. A completed turn
does not establish writer release: an idle Desktop coordinator can retain its
writer, and native `notLoaded` can coexist with independent live Desktop work.
Check both authorities. The normal Bridge handoff includes a 45-second
completion grace, a two-second sweep and the daemon's existing 60-second unload
delay; allow this full interval before diagnosing a release failure. Keep that
daemon setting unchanged. If a bounded wait ends, continue from the original
receipts and actual state; never rerun the test or create another chat to clean up.

Check archived catalog membership before runtime-dependent queue or goal reads.
An archived test can reject `thread/queue/list`; default counters in a failed
report do not prove an empty queue or identify the failing method. Confirm an
existing archive with positive archived membership and unarchived absence. For
an intentionally unarchived owned test, bind the original pre-archive guards,
label them as historical, and retain fresh metadata, terminal turn, local queue
and owner checks. Once unarchived, require full fresh native queue/goal checks.
Run a read-only preflight before pairing or mutating acceptance. Capture the
exact refused RPC method and a bounded private error before changing a collector.

Do not interrupt active work to clean up. If work or delivery is uncertain,
retain the quiet registration and record cleanup as deferred with the exact ID
and next check. After an unknown archive acknowledgement, read back state before
another mutation. A later cleanup uses the original creation receipt and exact
ID; a similar title does not establish ownership. Report pending cleanup in the
agent's final response and handoff. Keep archived IDs registered so delayed or
replayed observations cannot notify the owner.

Earlier accepted updater helpers are immutable evidence. Apply this harness in
a new helper generation instead of editing a consumed activation plan or its
bound source.
