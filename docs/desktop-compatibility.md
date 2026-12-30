# Desktop compatibility checks and owner warnings

Use this procedure with the [PC server lifecycle](pc-server-lifecycle.md).
Server health, a successful history read and a completed build do not establish
that the current Desktop still accepts a message or consumes its queue.

## What the application can establish

An admitted current-owner stream with an unsupported positive integral protocol
version is a confirmed read incompatibility. The observation must match the
local thread, owner, connection generation and accepted follow sequence. Missing,
malformed, foreign or stale frames and an unavailable connection are not this
proof. Keep the issue across ordinary refresh attempts; clear it only after
verified compatible state or a verified owner/connection replacement.

An exact broker no-handler refusal proves that a queue request was not accepted.
Call it a compatibility problem only after read-only discovery/settings checks
confirm that the same owner and generation are still live. An owner shutdown
race is a known refusal, not proof that a protocol adaptation is required.
Never try another mutation version or writer to investigate the refusal.

Confirmed errors carry `requiredAction: "adapt_pc_server"`. Read errors use
`desktop_incompatible`; proven initial pre-dispatch mutation failures use HTTP
422 so compatible installed clients retain their editable drafts without an
unknown-delivery lock. The existing broker refusal keeps `command_rejected`.
Normal errors omit the optional field. Exact-operation stored refusals retain
the same metadata, including after server restart.

The mobile application uses typed error metadata for an explicit localized
warning that PC server changes are required. It is visible without opening
generic error details. The existing foreground activity/queue reads can detect
an unsupported stream without a send; a missing command handler is detectable
on an explicit command or an authorized synthetic acceptance check. No hidden
background message is sent to test it. Keep issues scoped to their connection,
chat and observation/action: an unrelated successful GET cannot clear them.

A timeout, offline Desktop or incomplete check remains unavailable/unverified.
After possible command admission, preserve unknown delivery and its explicit
review fence even if a separate compatibility issue is also visible. A warning
never replays a message, changes ownership or clears the draft.

### Desktop reopens after its own update

Compare the running Desktop's version, launch receipt and executor with the
last shared connection. The Desktop updater can reopen Desktop outside the
shared launcher. In that case the shared daemon remains healthy, but an
ordinary Desktop can hold the writer for individual chats. An exact native
writer refusal before message dispatch preserves the draft and reports how to
switch Desktop back to shared mode. Bridge also reports a newer ordinary
Desktop when it has evidence of the preceding shared exit.

Wait for Desktop work to finish before using **Restart in shared mode…** in
Bridge. The launcher's `--preflight` can verify the route while Desktop runs.
After the switch, require the new Desktop's `connected` receipt and verify
send and queue consumption with a quiet chat under the procedure below.

### Separate local Desktop executor

Windows package `26.1117.3838.0` runs its own local stdio app server. An unloaded
chat in the managed app server can still be active in Desktop. A bounded app-tools
`read_thread` response can establish this only when it identifies the exact
local Codex chat, latest turn and a supported runtime/turn state. Independent
completion observation still checks persisted success and the complete queue.
For queued submission the Bridge can append to the shared queue without taking
ownership, preserving the operation ID and inheriting Desktop's settings.
The app-tools read does not provide settings, immediate send, stop or approval
authority. See the [source and native consumption proof](reference/desktop-shared-queue-20261120.md).

Windows packages 26.1117.4957.0, 26.1120.5083.0 and 26.1120.6357.0 use the
[native app-server queue watcher](https://github.com/openai/codex/blob/rust-v0.171.0-alpha.13.2/codex-rs/ext/queue/src/service.rs#L83-L235)
for external queue writes. The bundled binaries for 26.1120.5083.0 and
26.1120.6357.0 each consumed an external entry once from idle in isolated
two-process qualifications.
For the previously qualified 26.1117.3838.0 package, the Bridge can request
the registered `codex://threads/wake/<threadId>` action after a confirmed queue
add. Verify the current package and its qualified mechanism before use. The
server asks the current-user Bridge control pipe bound to its own backend PID.
The private IPC and the optional Windows activation carry only the native
thread UUID. Desktop owns dequeue and settings. Confirm the exact item runs
and completes after an idle dwell with no manual Desktop interaction, no new
writer and no additional user message. For the watcher, keep the observation
window open for at least one native scan interval and check the stored turn.

The `send_message_to_thread` Desktop tool may steer another turn that starts
between an idle check and the tool call. It cannot implement ordinary queue
submission. On Windows `26.1117.4957.0`, quiet run `33a849fb` called the tool
while the exact test turn was active. The tool acknowledged the chat and the
same turn received the marker once in a `function_call_output`. Native history
had no user item for that marker. Keep explicit Mobile Send now and question
answers tied to a native user or request receipt. The composer reports
`queueOnly` and the mobile client offers the remaining capabilities directly.
Exact Desktop activity augments known catalog rows. An affirmative native turn
sequence supports same-source completion when several follow-ups finish inside
one polling period.

An original Desktop pending row can be steered through its own Desktop UI
button. Quiet run `fd87caf6` confirmed one native user item in the original
active turn, with the other pending row and its payload unchanged. The exact
original row ID is available as `clientId` in native `thread/items/list`.
Compare the client ID and the turn, since the history item `id` is distinct.
The UI observation establishes the action and readback semantics. The Mobile
route still requires a command with exact row and turn identity before dispatch.
See the [current handoff](handoff.md#desktop-pending-row-edit-and-steer-2026-11-22).

On the pinned native server, delivering a message with `turn/steer` and then
enqueueing the same input with the same client ID can execute it twice. A
client ID correlates receipts. For queue Send now, require an acknowledged
claim of the original row before steering. Preserve an unsettled claim after
unknown delivery. An isolated second-client approval check also confirmed
that attaching to the same server's loaded thread replays the exact pending
request. An ordinary thread read supplies activity without that approval
authority. [Isolated command and attachment evidence](handoff.md#same-server-commands-and-desktop-controller-enrollment-2026-11-22)

### Queue recovery after an interrupted turn

The native dispatcher retains queued input after a targeted interruption. An
explicit `thread/queue/start` accepts the original `queuedSubmissionId` on
the app server that still owns the loaded, idle thread. That server starts
the chosen payload and retains the other queue identities. The queue can
drain again after the chosen turn completes. In this version the handler
starts the turn before deleting the selected row. A storage failure after
start can leave the row available to the dispatcher. The direct Bridge
therefore requires confirmed removal before it delivers the saved input.
[Native start handler](https://github.com/openai/codex/blob/rust-v0.171.0-alpha.13/codex-rs/app-server/src/request_processors/thread_queue_processor.rs#L189-L248)
[Native queue service](https://github.com/openai/codex/blob/rust-v0.171.0-alpha.13/codex-rs/ext/queue/src/service.rs#L402-L416)

An isolated two-process test with the Desktop-bundled `0.171.0-alpha.13`
confirmed the separate app server can add and read the stored rows. Its start
request required a loaded thread and a resume reported the existing writer.
The exact owner then started the selected original row. The current Desktop
integration still needs an owner-side command for this action. Route any
future integration through the verified existing owner and keep the original
client message identity for ambiguous-delivery reconciliation.

### Shared App Server request and command limits

On App Server `0.172.0`, a passive `thread/read` or `thread/items/list` reports
the active turn and wait flag without the blocking question's native request
identity. An explicit Mobile observation POST joins the loaded chat through
`thread/resume` and can receive the live request. After an attach, the answer
targets the typed native request ID. A supported MCP confirmation can dispatch
one-time permission, explicitly advertised session permission, or refusal.
The resolution broadcast is identical
when a concurrent Desktop response wins. Check the durable `uncertain` receipt
and that an identical operation cannot send again. The filesystem and command
approval routes also require an exact live request and an explicit choice.
Verify that their complete scope or command is displayed before choosing and
that a closed request rejects stale input. The exact native blocking
question Push proof has to come from the Bridge's subscribed connection. Verify
first observation, quiet suppression, reconnect deduplication and retirement
before outbox admission. A Desktop-origin question in an unobserved chat has
no verified request ID for background Push.

When qualifying a Desktop or Computer Use update, select an owned test browser
window with Computer Use from a quiet Desktop diagnostic chat. Verify that Bridge
observation surfaces the application scope and its advertised choices, then
decline through the paired test client and verify that the exact native request
closes. `SharedNativeQuestionRouteTests` keeps the recorded empty-form shapes
from both `cua_repl` and `node_repl` with an omitted tool name in the normal
`server-source` validation gate. The
route tests verify that session approval sends only the native session scope
and that missing or malformed capability metadata leaves the short choice list.

The pinned schema has no capacity retry with an expected failed/latest turn and
no archive with an expected idle state. In a two-client isolated test,
`turn/start` with the failed turn as parent still started a third turn after
Desktop completed a newer one. In another test, `thread/archive` interrupted a
turn Desktop started after a separate idle read. Keep the Retry action scoped to
its qualified owner and use the established Desktop operation for loaded idle
archive. The shared queue preserves its exact claim and delivery rules.
Direct sending from a suggestion rechecks the completed turn before resuming
and again before `turn/start`. The current native start accepts no atomic
condition on the latest completed turn.

The experimental `turn/settings/update` succeeds only for the exact running
turn with `step_model_switching` enabled. The pinned binary verified it with
an isolated launch flag, a new thread override and an unloaded thread resumed
with the override. It changed the following provider step in the same turn and
left the next turn's defaults intact. Enabling the flag at runtime or resuming
an already active thread did not activate it there. The installed shared
server keeps the flag disabled. The 20 November baseline tracked immediate
queue delivery (`Send Now`), which is a separate action from changing the model
during an active turn.

## Ordered acceptance after a relevant update

1. Capture the registered Windows app package, the running Desktop image and
   its owning app-server process, the bundled native version and binary hash,
   server source/package, and the tested APK/contract. Record the managed CLI
   and any Primary Runtime version separately. Compare the owner and connection
   generation with the last verified evidence. Check for the legacy broker and
   record its admitted stream/method mapping when present. For a separate owner,
   compare the live app-tools catalog by namespace, operation and input fields.
   Evaluate the exact target fields needed by each missing capability. Reuse
   matching lifecycle and unit evidence. A reported update or a change in a
   companion version alone does not establish a change in the owner transport.
2. Verify authenticated reads separately: history, current activity, composer,
   questions and the complete queue. Record each result/cause. An unsupported
   stream must produce the explicit adaptation warning rather than a refresh
   timeout. Unrelated history success must not mask that failure.
   Verify the unfiltered catalog before opening the observed chat or reading
   its selected activity. An independently witnessed running managed or
   separate Desktop chat appears in `priority` with its exact phase and is
   absent from `recent`. Check again after verified completion. Its working
   indicator clears and the new catalog revision invalidates the running ETag.
   In an owned diagnostic chat, use
   `chat.readRunningCatalog({ mobile, readActiveTurn, turnId })` after the
   acknowledged start. Supply an authenticated GET adapter returning status,
   value and ETag as `etag`, and an independent native reader returning the
   currently active turn ID for the given thread. The helper issues one
   exact-ID metadata lookup on a miss, then retries unfiltered reads up to
   five times at 1.5 second intervals. Only a unique running priority row
   on the same turn qualifies. Never repeat a send to refresh the catalog.
   For a pagination regression, exercise a continuation minted before the
   phase changes so exact loaded metadata and an older list row can overlap.
   Include the [project and workspace file checks](#project-and-workspace-file-checks)
   for changes to the running Desktop or native fingerprint, even when the
   repository diff is empty. Repeat affected checks for project, history or
   file-transfer adapter changes.
   An async question in native history for the exact active separate owner must
   appear read-only, with a matching committed reply when available. Otherwise
   the separate-owner question limitation remains retryable. A confirmed idle
   chat with a terminal turn must return a complete empty question page.
   For a managed async question change, run `NativeMessageHttpTests` through
   impact validation. The long-turn case places the form beyond twelve pages
   of native items and also covers the last admitted page. It submits the exact
   proposed choice and verifies the committed reply and operation replay.
   The turn-transition cases verify that a late
   answer cannot start another turn or steer a replacement. Also use a quiet
   Bridge-managed TEST chat to verify a real async form, its native answer
   receipt and archive. The Android `QuestionHistoryScenarioTest` covers the
   source-card interaction with fixture data. Record these results separately.
   For a Desktop handoff change, verify an exact terminal turn through Desktop
   and the managed App Server before testing the connect action. With the
   Desktop writer still held, the request must report the refusal and leave
   both queues, the draft and the turn untouched. With a released writer,
   verify one same-ID native resume, no new turn, and a fresh model, effort
   and queue readback. The Android idle composer must also see a release
   without navigating away or acquiring a writer in the background.
3. For affected send/queue integration, use a dedicated diagnostic Desktop chat
   under the [quiet diagnostic lifecycle](diagnostic-chats.md): create idle,
   persist its ID, register production Push suppression, name and verify it
   before the first turn. Use the existing authorized HTTP path/current client
   payload and clean up in `finally`. Start a bounded
   harmless base task, queue three uniquely identified messages while it runs,
   then repeat only the first **acknowledged** operation with the same ID/body.
   Confirm the approved diagnostic model and effort before every submission.
   Start with the explicit pair. Verify inheritance with null overrides on
   the waiting messages only while the same pair is confirmed on this test chat.
   Use `exerciseWaitingQueue` in `scripts/queue-continuity.mjs` to check two
   identical reads, edit the first message and move the last to the front.
   Recheck the running turn, exact IDs, text, revisions and order. Record
   each intent before dispatch and stop on a lost acknowledgement.
4. Wait for actual Desktop consumption with no early injection, confirmed order, each
   prompt/reply once in distinct completed turns, no retry duplicate and an empty
   final queue. An HTTP 200 or an empty queue alone cannot pass. Retain bounded
   metadata/identities/counts without customer text or credentials.
   Record the private `queueContinuity` proof defined by `requireQueueContinuity`.
   Compare the three observed hashes with the consumed native inputs. Match
   all four turn IDs on Desktop, verify the model and effort per native turn
   and recheck the composer after consumption. Cover changes between distinct
   pairs in the Android and native test doubles under the diagnostic model policy.
   Exercise a mixed native and Desktop pending-only queue in the Android profile
   and the HTTP contract. Verify reachable preview, current move controls, stale
   and unsettled mutation fences, and refusal to mutate a pending-only row.
   For interruption recovery, capture two original IDs and interrupt the exact
   base turn. Observe the unchanged queue across a full native scan interval.
   Start the chosen row by ID using the actual owner. Verify a concurrent active
   turn and a separate app server both refuse the command with the queue intact.
   Check the selected input and sibling identity across eventual consumption.
5. Verify negative controls: unsupported current stream; supported-stream
   recovery; owner/connection replacement; unknown/missing/foreign/malformed
   frames; handler refusal with and without the original live owner; network
   timeout; and lost/partial acknowledgement. Native evidence must show the
   localized warning without opening details, preserved drafts and an intact
   unknown-delivery fence. Use the impact plan for affected feature coverage.
6. After an admitted compatible activation, read back the installed package and
   repeat the required real HTTP acceptance against the existing ingress.
   Verify pairing, startup and protected executors. Do not reuse a consumed
   activation plan or restart Desktop for this check. Distinguish isolated,
   installed HTTP, emulator and physical-phone evidence.

### Shared App Server acceptance

In `shared` observation mode, use a quiet diagnostic chat to correlate the
same native thread and turn from both Desktop and the Mobile API. Verify each
remaining operation against its owner. A pending asynchronous answer must be
present in native history. Send Now must deliver exactly the selected row to
the active turn and preserve its neighbor. Stop must interrupt that same turn.
Archive and temporary pairing revocation require separate readback.

For the idle composer, wait for the first exact turn to finish and verify an
empty question page and complete empty queue. Read the available model and
effort from the Mobile composer, then select values that differ from the
first turn. Send one Mobile message with a fresh operation ID. Require two
distinct completed native turns in the same chat, one copy of the Mobile
input, and the selected model and effort in the second turn's native context.
Confirm that Desktop reads the same second turn. A direct App Server client
can establish an ordinary native user message as a separate test, with
Desktop observing the conversation.

Repeat the public HTTPS project and workspace-file acceptance when changing
the observation mode. A successful project list leaves chat-level membership
unverified. Check the affected chat IDs in the recent switcher and in their
assigned project folders. Download a known authorized file through the same
ingress and compare its length and SHA-256 with the source file.

### Built-in browser with shared Desktop

On Windows Desktop `26.1123.13983.0` with shared App Server `0.173.0`,
the Desktop window could display its embedded tab while the agent's browser
inventory and direct in-app browser lookup both reported
`The browser access host is unavailable`. Browser access requires the host
provided by Desktop. The shared daemon's documented environment comes from its
own startup, and the documented App Server protocol provides no browser-host
attachment for this setup. See the [shared daemon contract](https://raw.githubusercontent.com/openai/codex/refs/tags/rust-v0.173.0/codex-rs/app-server-daemon/README.md)
and the [reported Windows comparison](https://github.com/openai/codex/issues/25914).

For browser automation in the shared session, headless Playwright opens its own
browser context without using the desktop pointer or an interactive browser
window. A separate local page was opened and read this way in the same Windows
session. See [running Playwright in Codex](https://learn.chatgpt.com/docs/browser#run-playwright-tests).

## Project and workspace file checks

On Windows, select this focused regression coverage against the current commit.
The standard change-driven plan still applies to development and delivery. The
fingerprint and installed HTTP checks apply even when the checkout is clean.

```powershell
node scripts/mobile.mjs validation plan --summary --base HEAD --module navigation --module attachments --module server-projects --module server-history
node scripts/mobile.mjs validation run --summary --base HEAD --module navigation --module attachments --module server-projects --module server-history
```

For installed acceptance, use the observed production Bridge and the same
authenticated ingress as the APK. Reuse authorized read-only fixtures and keep
their exact IDs, paths and checksums in private evidence. If a diagnostic chat
needs a turn, use the [quiet lifecycle](diagnostic-chats.md). Verify revocation
of any temporary pairing before closing the check.

| Check | Expected result |
| --- | --- |
| Project catalog | `GET /v1/projects` returns the expected canonical project ID and name across pagination. Verify the name fragment search when catalog search is affected. |
| Exact Desktop assignment | Independently obtain the exact local chat and project from Desktop history and resolve its project ID through the current local map. Match that chat ID, canonical `projectId` and `project` name in authenticated `GET /v1/threads`, then verify the same chat in `GET /v1/threads?projectId=…`. For the Desktop fallback check, use a chat whose native row and saved assignments lack membership. A chat with an existing native assignment can prove general navigation only. |
| Exact workspace download | Use an existing historical link with a single leading slash before the Windows drive letter (`/C:/…`) to an ordinary file inside that chat's working directory. Record the expected file name, length and SHA-256 locally. Verify the exact projected attachment is openable, then fetch its metadata and authenticated `/download` response by turn, item and attachment IDs. Match the metadata name and size, streamed length and SHA-256. |
| Android controls | Check that the switcher shows the label and finds the chat by project name. Check that the historical file action opens the system picker and saves the expected bytes. Record the signed APK hash and whether the run used an emulator or the physical phone. |

Record pass, failure or unverified for each check in the current handoff, with
the Desktop/native fingerprint, installed Bridge source/package, APK hash and
receipt reference. A missing fixture, unavailable authority or incomplete scan
leaves that case unverified. Catalog availability, file metadata and GitHub
download each prove their own endpoint only. Use a fresh exact-case readback to
close any regression after deploying a correction.

## Required agent verdict

Every relevant update/check report must state one of these outcomes explicitly:

| Verdict | Required evidence and owner message |
| --- | --- |
| Compatible | All selected compatibility checks passed for the observed upstream and installed package; state which device/runtime boundary was tested. |
| Needs PC server changes | A confirmed unsupported protocol/handler identifies the affected function. Say explicitly that adaptation is required; include observed/expected protocol, failed check and retained proof. |
| Unverified / unavailable | State the concrete missing check or connectivity/outcome uncertainty. Do not call it compatible or infer protocol drift from a timeout. |

Use the owner's language. A needs-changes report must say, in substance:
"This Desktop version is incompatible with the current PC server for <function>.
PC server changes are required. <check> failed; <draft/delivery state> is retained."
Put this warning in the final report and current handoff even if rollback restored
server health. Restored health does not resolve an external Desktop protocol
change. Do not cycle through reinstall/rollback, downgrade Desktop or reset
pairing to hide the result. Follow the existing authorization boundaries for a
compatible server correction and for APK publication.

The [stream-13 incident](reference/desktop-stream-13-20261115.md) and
[queue-v3 incident](reference/desktop-queue-v3-20261115.md) are the concrete reasons
for keeping read and write/consumption checks separate.

## Publish compatibility evidence

Use [the public catalog](../compatibility/windows-shared.json) to record
verified Windows x64 shared combinations and known incompatibilities. Match
the exact installed Bridge, live Desktop package and managed App Server
version and executable SHA-256. Provide the test date and a permanent link to
the scoped acceptance evidence. A failed operation can name a fixed Bridge
version after the fix is verified and published. Evidence should state which
functions were tested and any separate limitations.

For a catalog-only change, run the focused desktop validation before publishing
the JSON in the public repository. Existing catalog-aware installations refresh
it automatically. Publish a new Windows release when delivering a Bridge or
Setup behavior change. The bundled provisioning baseline, the package
verification and runtime protocol errors continue to use their existing paths.

### Qualify the new Bridge before release

The public catalog matches the exact Bridge version as well as the upstream
versions and executable digest. A new Windows Setup therefore needs its own
qualification even when the owner remains on the same Desktop and App Server.

1. Choose the unused release version, validate the candidate and build Setup
   from its exact admitted source. `deliver prepare` automatically reuses the
   last verified release's combinations when their compatibility inputs are
   unchanged. The source-diff check permits documentation, tests, Android
   and delivery-tool changes. Changes to the Windows runtime, installer,
   native server, protocol contracts or other unreviewed inputs require fresh
   qualification. A prior public report must also identify the current
   queue and model continuity criteria. Never transfer evidence to a different upstream tuple.
2. When fresh qualification is required, use the normal [state-preserving
   candidate installation](pc-server-lifecycle.md#windows-setup-update)
   and the scoped live acceptance above. Provide the existing private
   installed readback and live acceptance JSON files to `deliver retain`
   for later publication, or directly to `deliver prepare`
   using `--bridge-activation` and `--bridge-acceptance`. The release tool
   binds the receipts to the exact candidate source, version, Setup digest,
   owner and verified operations. It generates an immutable public report
   containing only the allowed metadata and outcome.
3. The same `deliver prepare` automatically creates the catalog companion
   commits and binds them to the frozen request. `deliver publish` verifies
   the generated metadata diff, refreshes the required security receipt for
   the catalog commit and reuses the admitted artifact's functional proofs.
   For the exact report and catalog commits it checks the current tree and
   reachable history for secrets again. Source and dependency checks retain
   their original expiry only if the full parent receipt, inputs, history,
   tools and policy match. Otherwise the full security gate applies.
   The release tag identifies the exact Setup build source and main includes
   the companion catalog. The publisher reads back the raw public catalog
   before making the draft release available. No separate functional test
   run, manual catalog edit or second publication request is needed.
4. Read back the live public catalog and the release. For an authorized
   owner installation, confirm the current installed version and the
   verified label in Updates. If Check now changed, exercise the actual
   button with a fresh cache and verify the fetched entry and resulting
   label. Complete this in the same delivery task.

If qualification is blocked by an unavailable owner or an unverified
operation, report the exact missing proof and the applicable compatibility
verdict. Resolve the release decision with the owner when this prevents
qualifying the expected shared combination.

## Current verification record

On 28 December 2026, [Windows Bridge 0.11.144](reference/shared-compatibility-bridge-0-11-144-20261228.md)
passed fresh shared-mode FIFO, priority, archive and authenticated read checks
with ChatGPT Desktop 26.1218.6710.0 and managed App Server 0.180.0.
The Windows UI now checks unverified or incompatible combinations automatically
and revalidates the catalog when the user selects Check now.

On 28 December 2026, Windows Bridge `0.11.143` passed the
[shared checks for ChatGPT Desktop 26.1218.6710.0 and App Server 0.180.0](reference/shared-compatibility-desktop-26-1218-6710-20261228.md).
The record covers sending, FIFO delivery, model selection, questions,
Send Now, Stop, archive, project assignments and a workspace download.
Computer Use reported closure of the exact request after Decline. The
receipt remains `uncertain` because closure cannot identify the winning reply.

On 14 December 2026, ChatGPT Desktop `26.1209.5187.0` connected to managed
App Server `0.177.4` through installed Bridge `0.11.92-preview.4`. The
managed binary matched the official Windows x64 release digest. Authenticated
public HTTPS checks observed two waiting inputs, the same receipt on replay,
three distinct completed FIFO turns and an empty final queue. A second quiet
chat verified Desktop and Mobile observation of the same turn, priority catalog
transitions, an asynchronous answer, selection-preserving Send Now and exact
turn interruption. Both chats were archived, temporary device access was
revoked and permanent pairing was preserved. A historical workspace download
matched the original file's SHA-256. These checks cover shared mode.

On 13 December 2026, ChatGPT Desktop `26.1209.4107.0` connected to managed
App Server `0.177.4` through installed Bridge `0.11.92-preview.4`. The
managed executable matched the Windows x64 digest published by OpenAI.
Desktop and Mobile observed the same native turn. The test read the active
and settled priority catalog, committed an asynchronous answer, delivered
only the selected row with Send Now, and used Stop on the exact native turn.
The TEST chat was archived and its temporary pairing was revoked. The
public HTTPS route returned the expected workspace attachment bytes.

An idle composer retest used a neutral Desktop app-tool greeting. A second
test started with an ordinary `userMessage` through the App Server API and
verified that Desktop and Mobile both read it. Both tests completed the
next Mobile turn in the same chat with a different model and effort. The
exact turn context confirmed both settings and neither test required an
approval. Both TEST chats were archived and their temporary pairings were
revoked.

The previous Windows release pin qualified managed App Server `0.177.1` x64.
The installed executable matched that release's Windows x64 binary digest.
After the Bridge correction, a blocking Code Mode answer returned an accepted
receipt through public HTTPS. The same operation returned the original
receipt on retry, App Server retained one exact answer, and Desktop observed
completion. The diagnostic chat was archived and its temporary pairing revoked.

Windows Desktop `26.1209.2433.0`, managed App Server `0.177.1` and
Bridge `0.11.91-preview.21` passed bidirectional shared sending and FIFO
queue delivery on 12 December 2026. A Desktop turn received two queued
follow-ups through the public HTTPS mobile API in order. Retrying one
operation returned its original receipt and produced one turn. Desktop also
observed a subsequent Mobile send. History, activity, composer and empty
question and queue reads passed for the exact thread.

A separate live choice reached the intended turn once, while the Bridge
returned an uncertain result. The App Server rollout stored a `verified_answer`
with the exact native call ID and turn ID. In Code Mode the outer tool output
uses a different call ID. The Bridge reads the verified answer by the native
identity and compares the stored question and choice. Direct function-call
receipts from earlier rollouts remain supported.

Windows Desktop `26.1123.13983.0` and managed App Server `0.174.0` passed the
shared chat controls on 4 December 2026. Bridge `0.11.91-preview.4` carried
Desktop and Mobile input, two queued turns in order with exact replay,
question response, selected-only Send Now and exact-turn Stop. An isolated
Bridge build carrying the Computer Use fix received a live browser permission,
displayed both choices and sent Decline to the original request. The test
confirmed native resolution. The diagnostic chats were archived and their
temporary pairings were revoked.

Windows Desktop `26.1123.13983.0`, managed App Server `0.173.0` and
installed Bridge `0.11.91-preview.4` passed the live shared chat checks on
4 December 2026. A quiet diagnostic verified exact Desktop and Mobile HTTPS
turns in the same chat and confirmed activity, history, composer, question and
queue reads. A second diagnostic confirmed the exact question answer, Send Now
on the selected row while preserving its neighbor, and Stop on the same turn.
The recorded FIFO run verified two ordered, once-only queue turns, exact
operation replay and an empty queue. Archived native and Desktop history
confirmed those queue outcomes after a synthetic base reply differed from the
test prompt. Diagnostic archives and temporary pairing revocations were
verified. See the [built-in browser result](#built-in-browser-with-shared-desktop)
for the separate browser capability.

Windows Desktop `26.1120.6357.0` and Bridge `2e602ae2` are **compatible** for
the exercised project and historical workspace file paths. Installed readback
`f7789db6` verified seven recovered project assignments, exact folder membership
and the complete historical download with the published APK checksum. Android
`0.11.63` passed the label, search and picker checks on the emulator. The
[current handoff](handoff.md#project-labels-and-workspace-apk-links-2026-11-27)
records the source and installed evidence.

The previous package `bfd32796` on the same Desktop fingerprint was
**compatible** for the exercised separate-owner activity, history, saved context
and shared queue paths. Authenticated public HTTP verified real
admission and exact replay, then the same Desktop owner executed the remaining
rows in the verified order after move, edit and remove. The active catalog
showed the quiet test chat once the Desktop catalog listed it. The installed
send/consumption evidence belongs to that package. Current executor limitations
and the available APK are recorded in the
[27 November restoration matrix](reference/desktop-function-restoration-20261127.md).

The initial 20 November check of Windows Desktop `26.1117.3838.0` found the
Desktop integration **unavailable**. The old IPC endpoint was absent and the
live acceptance stopped before queue admission. Shared history reads succeeded
while current activity and settings were unavailable. The
[20 November investigation](reference/desktop-update-20261120-261117.md)
records the exact failure and confirmed diagnostic archive.

Fresh acceptance after the Windows Desktop update to `26.1111.9664.0` confirms
compatibility with installed package `ad936c93` and managed native `0.170.0`.
Current-owner stream `13`, actual HTTP queue method `3`, exact retry and unique
FIFO Desktop consumption passed. See the [2026-11-20 report](reference/desktop-update-20261120.md)
for read limits, automatic completion observation and preserved runtime state.

The warning implementation is admitted at source
`dcad2e47162fc383a54895104318e0e09bd45de5`. The selected plan passed 1186 C#
cases, Node/JVM/lint, the signed APK build, native APK/composer/queue/lazy/questions
profiles and Live FCM. Framed negative controls, actual ASP.NET error responses,
journal reopen/retry and the localized visible-warning emulator method are
distinct proofs. They do not claim a physical-phone warning was observed.

Installed package `832cf5be-b201-4f12-b36a-f3147514c927` passed real public HTTP
enqueue/retry/FIFO consumption against the actual current Desktop; temporary
pairing was revoked and permanent pairing/startup/executor identities preserved.
Its receipts remain private under `.local/desktop-compatibility/server-update`.
The native candidate is 0.11.49/code62; publication/phone installation have their
own boundary and are not implied by server readiness. Follow the current
[handoff](handoff.md) for the latest publication state.
