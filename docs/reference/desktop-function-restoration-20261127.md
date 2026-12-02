# Codex Mobile Desktop restoration, 2026-11-27

This reference records the working 20 November follower and the subsequent
separate-owner recovery. The installed shared App Server and APK 0.11.65 are
covered by the [current shared-mode handoff](../handoff.md#shared-desktop-direct-control-2026-11-27).

## Last accepted follower connection

The early 20 November acceptance at `7ba1643` used Windows Desktop
`26.1111.9664.0`, its bundled native `0.169.1`, and the Bridge-managed
native `0.170.0`. Installed Bridge package `ad936c93` came from `ed3166e`.
The validated local Android artifact was `0.11.50` (63). The owner stream
admitted version 13 and its queue method admitted version 3.

Quiet run `3153b741` used the installed API through the ordinary authenticated
HTTPS ingress. It observed a real active Desktop turn, queued two messages with
their original operation IDs, and replayed one exact request. The same Desktop
executed the base turn and both follow-ups once each in FIFO order. The queue
drained, inherited settings stayed the same, and completion was detected during
an 18.148-second window without Mobile polling. Independent reads confirmed
history and activity. The questions read was valid and bounded, with no visible
question and `truncated: true`. Archive and temporary pair cleanup succeeded.
The check did not exercise a real answer, phone notification display or APK
installation. Earlier records supply the individual edit, move, remove, Send
now and rich-input checks. [20 November acceptance](desktop-update-20261120.md)
· [Earlier live queue checks](../existing-desktop-queue.md#real-evidence-separate-from-mock-ui)
· [Accepted feature and test inventory](../../contracts/feature-baseline.json)

Later on 20 November, Desktop `26.1117.3838.0` ran its own stdio App Server.
The installed Bridge could no longer connect to the follower endpoint. The
first affected diagnostic successfully ran a Desktop turn, while the old
Bridge returned unknown activity and unrelated composer defaults. That run
stopped before queue admission. The replacement uses the local Desktop
app-tools read path for ownership and activity, and the shared native App
Server queue for ordinary Mobile follow-ups. [First failure](desktop-update-20261120-261117.md)
· [Shared queue proof](desktop-shared-queue-20261120.md)

## Current versions and evidence

On 27 November the registered and running Windows Desktop still matched
`26.1120.6357.0`, also listed by the [Windows update manifest](https://persistent.oaistatic.com/codex-app-prod/windows-store-update.json).
Primary Runtime `26.1123.915.0` is a separate component. The initial
Bridge `181a8a9c` reported ready and protected on port 8787. The Desktop
and Bridge process identities changed since 25 November. The 27 November
acceptance uses fresh observations of the exact current executors.

Quiet run `9dbee986` refreshed the pre-correction evidence on 27 November. The
bundled native fingerprint matched the qualified watcher. Authenticated public
catalog, history and compact activity reported the original active Desktop
chat and its exact turn, and the queue was readable. Per-chat status continued
to deliver quota data, with the live context meter unavailable. The active
chat had no observed question, and the questions endpoint returned HTTP 503
`desktop_incompatible`. The temporary pairing was revoked and permanent
pairing was preserved. The bounded receipt is retained under
`.local/desktop-restoration-proof-20261127`.
Quiet run `91551859` refreshed the missing initial-catalog case. The active
Desktop chat was reachable through its direct reads and remained absent from
the initial priority response. The run stopped before any queue writes and
confirmed archive and temporary pairing cleanup.

The 25 November check on the installed combination already proved that the
qualified Desktop watcher drains a shared Mobile queue row from idle without
URI activation. The same Desktop owner started exactly once, the exact HTTP
retry returned its original receipt, and the input, response, completion,
queue drain, archive and pairing cleanup were confirmed. Its `read_thread`
could read an active Desktop-owned turn while the managed daemon reported
`notLoaded`. Windows still attributed `codex-ipc` to Rider and
`codex-app-tools` to Desktop. The Rider pipe rejected legacy initialization.
The 61 Desktop app-tools stayed available. [25 November handoff](../handoff.md#desktop-26112063570-2026-11-25)
· [Rider owner check](../handoff.md#rider-ide-context-ipc-2026-11-25)

Source `8fc41f7` passed normal impact admission with 1,681 passing C# tests,
Windows checks, selected emulator profiles, live FCM on an isolated test client
and fresh security. Bridge `bfd32796` was activated on port 8787 by plan
`43e1b8e3`, preserving the state, pairing, startup and five independently
owned executors. Public readback `d395bc6d` verified priority, current history
and activity, composer, queue and saved context for the exact Desktop-owned
active chat. [Installed handoff](../handoff.md#desktop-feature-restoration-2026-11-27)

Quiet run `10ab51af` established the timing boundary for a newly started
chat. The exact turn was active when both catalogs omitted it at 2.4 seconds.
At 7.9 seconds the Desktop history listed it active and the Mobile catalog
promoted it to priority while it was still outside native recent. Run
`a95c1863` had already reproduced the early omission and stopped before any
writes. Both diagnostic chats were archived and their temporary pairing was
revoked.

Through the public Mobile ingress, run `10ab51af` added four rows while the
original Desktop turn was running. An identical retry retained its receipt.
The test moved the third row to the front, edited the second and removed the
fourth. Desktop consumed third, first and edited second once each and the
removed and pre-edit inputs did not execute. The same owner completed all turns,
the queue stayed empty across a final watcher interval, and permanent pairing
survived cleanup. This is installed HTTP and real Desktop evidence for Bridge
`bfd32796`. The exact read and projection tests cover the new idle-queue badge in the
normal admission. [Installed handoff](../handoff.md#desktop-feature-restoration-2026-11-27)

Source `3b2a8ba` passed admission `b6f55ea6` with 1,688 C# tests, the exact signed
APK on the emulator, isolated live FCM and security checks. Activation
`0f78fcc9` installed Bridge `2e602ae2` while preserving production state,
permanent pairing, protected startup and five independent executors.
Authenticated public run `f7789db6` confirmed all seven affected Desktop
project assignments, the current chat in its exact project folder and the
complete 30-project catalog across two pages. The original conversation
attachment became openable. Metadata and download returned HTTP 200, and the
6,098,672 bytes matched the signed APK. Cleanup revoked the temporary device.
The most recent installed live queue execution proof remains run `10ab51af`
on `bfd32796`. [Project and download handoff](../handoff.md#project-labels-and-workspace-apk-links-2026-11-27)

Android `0.11.63` (76) is the signed restoration APK. It uses Mobile API v1,
renders per-row capabilities, labels saved context explicitly, and distinguishes
a typed incompatibility from unknown command delivery. The local APK and
checksum are in `artifacts/restoration-20261127`. The publication receipt
records `v0.11.63-preview.1` at `97c3614` with APK SHA-256
`041280170f1a9d9f14d3f12710dc33157bbad81ac6277f4605b36681159c6f12`.
The emulator ran those bytes. The remote tags checked on 27 November include
`v0.11.63-preview.1` as the latest restoration release. [GitHub release](https://github.com/example-owner/codex-mobile/releases/tag/v0.11.63-preview.1)

The installed Bridge now reports `f1f1df2a` on port 8787. The running Desktop
is still `26.1120.6357.0`. Normal admission `bd966f1a8d` passed for source
`9be6ee6` with 1,712 server tests, signed Android `0.11.64` (77) emulator
checks and isolated live FCM. The explicit handoff before sending and the
idle composer recheck require that local Android build. The managed question
and project/file fixes are server-side and also work with the published app.
Physical-phone installation and experience remain unverified. [Installed handoff](../handoff.md#idle-desktop-composer-handoff-2026-11-27)
· [APK version](../../apps/android/app/build.gradle.kts)
· [Mobile API contract](../../contracts/README.md)

On the current Bridge, quiet run `cf89cda6` verified four acknowledgements,
an exact enqueue replay and four native executions in original order, once
each. Its reorder request exceeded the diagnostic's 15-second client deadline.
The diagnostic revoked its temporary device while the mutation was settling.
The journal recorded `uncertain` with `device_revoked`. Native history showed
that the reorder had no effect and the run never reached edit or removal.
Android's queue command client allows 55 seconds. The short run supplies
current enqueue and execution evidence. Archive readback `8c7486a4` confirmed
an empty queue, the original test archived and both temporary pairs revoked.

Fresh run `8dd4dd6e` used the Android command deadline and a longer bounded
Desktop turn. Four appends and one identical replay succeeded. Move, edit and
remove returned HTTP 200 in 202, 472 and 667 ms. Desktop completed the third,
first and edited second rows once each in that order. The pre-edit and removed
inputs were absent. Native readback confirmed the original writer and an empty
queue. The collector's post-dwell recheck returned an unclassified read
failure. Before archive, a fresh complete queue read again returned zero rows.
Native archive and temporary pairing cleanup succeeded with permanent pairing
intact. The collector exit remains failed, with command and persisted outcome
evidence recorded separately.

## Capability matrix

Use the follower column as the restoration target and keep acceptance attached
to its recorded runtime and package. The present column records available
paths, known limits and pending verification. The [post-update procedure](../desktop-compatibility.md#ordered-acceptance-after-a-relevant-update)
specifies the checks to repeat for a changed runtime.

All 85 capability IDs from `7ba1643` remain in the current inventory. The one
additional entry records the Desktop queue-only composer and handoff. Runtime
parity within those entries depends on the current owner and available evidence.

| Capability | Through 20 November follower IPC | Present paths and acceptance |
| --- | --- | --- |
| Ordinary send and follow-ups | The 20 November quiet run verified active Desktop admission, inherited settings, exact retry and FIFO dequeuing. The native path already handled Bridge-owned chats. | A separate Desktop consumes shared App Server rows. Preserve the exact Mobile operation ID and inherit the Desktop settings. The installed 25 November run proves an idle append and exactly one execution. Earlier quiet runs prove active-turn admission. Bridge-managed chats use their own writer. [Current queue contract](../../contracts/README.md) · [Installed follow-up](../handoff.md#desktop-26112063570-2026-11-25) |
| Continue the same released chat | The follower handled Desktop-owned chats and the managed server handled released sessions. | A verified released terminal chat with no pending work can resume on the managed writer using the same chat ID. The 24 November installed diagnostic proved ordinary send, receipt and completion through that route. On current `f1f1df2a`, run `7a284508` proved explicit connect before sending, the same terminal turn, a real model and effort change, and managed queue edits. Run `3af88d51` proved a completed Desktop chat can still refuse native resume and keep its queue unchanged. [Current handoff](../handoff.md#idle-desktop-composer-handoff-2026-11-27) · [Ordinary send after release](../handoff.md#resume-a-released-desktop-chat-from-mobile-2026-11-24) |
| Queue display, editing, reorder, remove | The earlier live follower checks exercised these actions, including edit and immediate delivery of selected rich input. | Live run `8dd4dd6e` verified append, exact replay, edit, move, remove and ordered execution of the remaining native rows on Desktop `26.1120.6357.0` with current Bridge `f1f1df2a`. Run `7a284508` independently verified the managed queue actions. Eligible rows keep their original identity and actions use the current revision. [Earlier live queue evidence](../handoff.md#desktop-feature-restoration-2026-11-27) · [Current managed run](../handoff.md#idle-desktop-composer-handoff-2026-11-27) |
| Queue rows created in Desktop's internal store | The legacy follower had a current-owner queue command. The earlier live checks confirmed owner edits, claims and removal. | Shared native rows and Desktop-only pending rows retain distinct authority. Mobile shows pending-only rows and their order when available. Original rows remain read-only. Native history can correlate a Desktop-side Steer to the exact original `clientId`. The observed Desktop UI does support these actions, but its available accessibility properties did not expose original queue IDs. [Pending-row evidence](../handoff.md#desktop-pending-row-edit-and-steer-2026-11-22) · [Owner commands boundary](../desktop-compatibility.md#separate-local-desktop-executor) |
| Send now, Steer, Stop, recovery after interruption | Historical live follower checks prove queue Send now. Framed/native and Android coverage also preserve explicit stop and exact capacity retry contracts where the current owner supports them. | Installed 22 November acceptance proves immediate delivery of one selected shared row to the original active managed turn, preserving its neighbor. Separate Desktop lacks a verified owner command with exact turn and queue identity. An interrupted turn retains its waiting rows. An owner-side native start can run the selected original row, and the managed server cannot start it while the separate Desktop still owns it. Move to front changes the next dequeue. Keep exact retry and unknown-delivery handling. [Managed immediate delivery](../handoff.md#immediate-delivery-from-the-shared-queue-2026-11-22) · [Native interruption boundary](../desktop-compatibility.md#queue-recovery-after-an-interrupted-turn) |
| Saved queues and receipt recovery | The server journal preserved retry identity and guarded uncertain sends. Earlier queue tests exercised durability and claims across BFF restart. | Mobile can explicitly restore eligible saved claims to the shared queue. Exact consumed client IDs can settle late or lost queue acknowledgements. Archived chats return read-only queue display and keep saved rows visible. Unknown delivery still requires source confirmation or user review. [Saved recovery](../handoff.md#return-saved-native-messages-to-the-shared-queue-2026-11-21) · [Receipt recovery](../handoff.md#lost-acknowledgement-after-desktop-consumes-a-shared-queue-row-2026-11-22) · [Archived queue](../handoff.md#archived-queue-display-2026-11-23) |
| Composer model, effort, speed, permissions and mode | The follower exposed the selected owner's settings and recovered missing stream metadata. Applicable owner commands supported overrides. The 20 November FIFO run retained its inherited settings. | The separate Desktop composer displays last saved model and effort when present and inherits live Desktop settings for normal queue append. Owner settings mutation and immediate composer actions remain disabled for that route. Managed composer still has its current settings and controls. [Follower settings recovery](desktop-composer-settings-recovery-20261109.md) · [Post-update saved settings](../handoff.md#read-saved-settings-in-a-separately-owned-desktop-chat-2026-11-22) · [Composer adapter](../../server/CodexMobile.Infrastructure/Codex/Composer/NativeMessages.Options.cs) |
| Images, files, attachment previews and receipt protection | Earlier live follower checks delivered image and file inputs and received the expected reply. The APK baseline covered Android picking, viewing, history export and draft retention. | Shared queued files retain upload names. Shared images use native preparation and enforce the measured byte cap before append. Installed quiet checks cover native image delivery and bounds. Android keeps the existing upload, preview and download contracts. [Desktop attachment names](../handoff.md#shared-queue-attachment-names-2026-11-21) · [Native image sizing](../handoff.md#exact-image-sizing-before-native-queue-append-2026-11-22) · [Native chat requirements](../../openspec/specs/native-chat/spec.md) |
| Download a Windows workspace file from chat history | The APK had a save-through-picker test. The early 20 November live run did not exercise a `/C:/…` history link. | Bridge `2e602ae2` opened and streamed the exact `/C:/…` link through authenticated public HTTP. The download matched the signed APK byte for byte. Windows tests cover both drive spellings and preserve workspace and protected-path checks. Android save through the system picker passed on the emulator. [Installed download](../handoff.md#project-labels-and-workspace-apk-links-2026-11-27) · [Repeat the check](../desktop-compatibility.md#project-and-workspace-file-checks) |
| Active chats, current work, history, subagents and session details | The follower supplied active/waiting state and live owner details. Independent native reads supplied history, loaded managed sessions and observed priority. The baseline included paging, lazy bodies, action details, child navigation and clipboard tests. | Bounded Desktop catalog pages nominate additional running or waiting chats. The Bridge confirms the native metadata and exact current Desktop turn before promotion. A verified idle Desktop chat can also be marked queued after a positive shared-queue read. Browsing stays bounded and recent pagination retains its native cursor. Focused tests cover older active chats and idle queue promotion and clearing. [Earlier priority acceptance](../handoff.md#active-sessions-in-the-initial-priority-catalog) · [Catalog code](../../server/CodexMobile.Infrastructure/Codex/Catalog/NativeCatalog.Activity.cs) · [Navigation requirements](../../openspec/specs/remote-navigation/spec.md#requirement-visible-source-activity) |
| Context meter and session quotas | The follower could supply the selected Desktop owner's context snapshot. Account quota and context remained independent. | Installed baseline readback returned quota data with context unavailable. Bridge `bfd32796` reports the latest valid saved token count and timestamp for the exact Desktop chat. Authenticated public readback confirmed it and both the existing live and saved Russian presentation passed in Android. [Status requirements](../../openspec/specs/read-observation/spec.md#requirement-read-only-context-and-account-status) · [Native saved context reader](../../server/CodexMobile.Infrastructure/Codex/NativeStoredContext.cs) |
| Async questions and reply history | The prior client displayed question forms, accepted eligible answers, preserved drafts and correlated committed replies. The pre-update quiet diagnostic checked only an empty bounded question read. | The managed App Server supports exact answers while the original turn is active. The 27 November long-turn regression tests discovery on page seven, matching receipts and rejection after the turn changes. Separate Desktop questions and committed replies remain readable during the exact active turn, including a validated older page. An exact persisted prompt can drive an input notification. A Mobile answer on an active separately owned Desktop still needs exact owner/request authority. [Managed regression and live answer](../handoff.md#managed-async-question-discovery-2026-11-27) · [Separate Desktop read](../handoff.md#question-discovery-beyond-the-latest-item-page-2026-11-22) · [Answer requirements](../../openspec/specs/session-composer/spec.md#requirement-explicit-pending-question-interaction) |
| Blocking questions and MCP confirmation | The old follower transported the exact narrow MCP request and eligible choices, including advertised persistent Allow always. The evidence includes framed IPC and Android tests. Generic approvals and field-bearing forms already had a narrower compatibility boundary. | Trusted hooks passively observe the same tool invocation while waiting. A hook invocation ID and a pending App Server request ID have different roles. The current Desktop route has no verified live request identifier and response operation for this form. Do not treat waiting flags as permission to answer or grant consent. [Original confirmation support](persistent-mcp-confirmations-20261114.md) · [Hook observation and current limit](../handoff.md#desktop-recovery-and-android-01162-2026-11-23) |
| Completion and input notifications | The 20 November run detected exact completion without polling. The old implementation waited for an empty queue. A physical notification delay was still open. | Separate-owner background completion and verified async question notifications have installed observation evidence. APK `0.11.62` added encrypted received and posted device receipts, tested through isolated live FCM. Exact pending blocking input and physical-phone display still have separate verification requirements. [Separate-owner completion](../handoff.md#background-completion-on-the-separate-desktop-owner-2026-11-21) · [Current Android evidence](../handoff.md#desktop-recovery-and-android-01162-2026-11-23) |
| Project labels, search and folder membership | Project navigation had an accepted Android journey. The early 20 November live run did not exercise Desktop-only project membership in the switcher. | Bridge `2e602ae2` uses exact Desktop history assignments when native metadata lacks a project ID. Public readback verified seven affected labels, the exact chat in its project folder and all 30 projects across two pages. The emulator verifies visible labels and search by project name. [Installed project readback](../handoff.md#project-labels-and-workspace-apk-links-2026-11-27) · [Repeat the check](../desktop-compatibility.md#project-and-workspace-file-checks) |
| Chat creation, project membership, rename, branch and archive | Creation in an existing project and without a project, durable membership intent, rename and branch had accepted tests. A live owner check verified archive and exact cleanup. | A restored worker independently settles verified project membership. Quiet run `78959831` checked it in Desktop Recent and History. A verified idle owner can archive through `set_thread_archived`. A released chat uses native archive. Archive has positive installed readback. Rename and branch use their native routes and have regression coverage. A separate live rename or branch check on the newest Desktop remains pending. [Membership acceptance](../handoff.md#installed-project-membership-recovery-2026-11-21) · [Archive contract](../chat-archive.md) · [Native lifecycle adapter](../../server/CodexMobile.Infrastructure/Codex/Chats/NativeChatLifecycle.cs) |
| Goals | Ordinary Desktop-owned goals already displayed read-only over the old follower. The managed route exercised view, create, edit, pause, resume and remove. | The goal adapter retains those managed controls and uses read-only guidance on Desktop. A live Desktop goal mutation would require a separately verified owner command. This restriction predates the IPC loss. [Original goal boundary](csharp-goals-20261105.md) · [Live owner refusal](goal-controls-20261030.md#confirmed-transport-limit) · [Goal adapter](../../server/CodexMobile.Infrastructure/Codex/Composer/NativeGoals.cs) |
| Pairing, drafts, dictation, quotas, preferences and PC controls | The Android and Bridge baseline covers persistent pairing, encrypted drafts, dictation review, quotas, localization, theme and version, Windows startup, readiness, storage, and explicit Desktop launch. | These retain their owning APIs and existing tests. Follow-up recovery does not require re-pairing or erasing private state. Exact SDK, runtime, test, device and publication evidence applies to its recorded boundary. [Feature inventory](../../contracts/feature-baseline.json) · [Validation evidence](../test-validation.md) · [PC lifecycle](../pc-server-lifecycle.md) |

## Outstanding gaps versus the follower baseline

- Desktop still owns direct settings, immediate send into the current turn,
  exact queued Send Now, Stop and capacity retry. An idle turn is eligible for
  an explicit takeover check when both queues and the goal are clear. Settings
  and full managed queue actions require a successful native resume. Desktop
  can retain the writer after the turn finishes.
- The shared native queue supports edit, order and remove. Original Desktop
  pending rows are visible when their source is available and stay read-only
  in Mobile. After an interrupted Desktop turn, exact immediate execution of a
  selected original row still requires its owner.
- Separate Desktop async prompts and committed replies can appear in Mobile.
  Reply submission and exact pending blocking requests, including the narrow
  MCP consent supported before the update, still require the current Desktop
  writer. The managed async route has installed answer and receipt evidence.
- The separate Desktop context meter has the latest valid saved value and its
  timestamp. Live context remains unavailable there. Account quota reads are
  independent. Newly started chats can appear after Desktop publishes their
  exact turn to its catalog. Run `10ab51af` observed publication between 2.4
  and 7.9 seconds in that scenario.
- An unavailable Desktop owner observation can still make the composer read
  fall back to managed defaults. The installed update briefly reproduced this
  after timeouts. Explicit handoff still requires a fresh owner observation
  and native writer arbitration. A visible model list from that fallback
  does not establish who can change settings.

## Remaining verification and executor constraints

The separate Desktop's bundled App Server owns its stdio connection. The
managed daemon and Rider are different executors. Local app-tools can read
and perform specific catalog operations, including archive. Its observed
`send_message_to_thread` form lacks an expected turn ID and an original queued
submission ID. An earlier active-turn call placed its marker in a tool response.
An isolated App Server test demonstrated that connecting a second client to
the same owner can replay the pending approval and answer it. The installed
Windows Desktop still needs an authorized connection to that owner to use such
operations. [App Server transports](https://learn.chatgpt.com/docs/app-server#transport)
· [Same-server command evidence](../handoff.md#same-server-commands-and-desktop-controller-enrollment-2026-11-22)
· [Upstream companion API request](https://github.com/openai/codex/issues/62919)

Retain the [ordered acceptance procedure](../desktop-compatibility.md#ordered-acceptance-after-a-relevant-update)
after a changed Desktop or native fingerprint. Bind the fresh production check
to the observed runtime, current owner and exact operation receipts. Preserve
separate results for published catalog membership, ordinary queue actions and
actual execution. Rename and branch have regression coverage and need
newest-Desktop live readback. A physical-phone check needs the exact installed
APK, visible composer changes, and notification received/posted receipts. The
current managed handoff run advertised Send Now. Live dispatch was verified
in the earlier managed run. [Managed live Send Now](../handoff.md#immediate-delivery-from-the-shared-queue-2026-11-22)
