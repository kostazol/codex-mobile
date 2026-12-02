# Desktop project synchronization call identities, 2026-11-17

The owner reported Mobile-created chats missing from their Desktop project.
The owner's latest confirmation places the TEST chats in the general list
without restarts. The reproduced recurrence concerned **Desktop project
membership/materialization**. An earlier owner restart was followed by visible
chats. Follow-up real app-tools recent/history readback returned `project: null`
for the original thread.
Thread, project and diagnostic IDs below use the supplied prefixes.

## Reproduced call-identity failure

The production adapter used the original chat-creation operation UUID as the
Desktop `tools/call.callId` for every membership attempt. An exact missing-thread
or sidebar refusal precedes the project write, so the worker correctly retained
a prepared intent for retry. It nevertheless reused the consumed invocation ID.

A live probe targeted a synthetic nonexistent thread. Its first project move
returned the exact missing-thread refusal in 114 ms. Repeating that call ID
returned JSON-RPC error -32000 in 8 ms. An otherwise identical request with a
fresh call ID returned the ordinary missing-thread refusal in 7 ms. The probe
left existing chats and memberships intact. Desktop logs showed the same
refused-then-repeated call IDs for affected real Mobile creations.

The adapter conservatively treats a JSON-RPC failure after dispatch as unknown.
That left the intent readback-only with the intended membership still pending.
Current catalog reads are required to establish Desktop project membership.

## First correction and its verification boundary

Each admitted assignment attempt uses a fresh Desktop invocation UUID. The
original creation operation UUID remains in the durable document. The worker
persists its existing `dispatched` reservation before the wire write. Only an
exact known no-effect refusal or proven before-wire failure may restore prepared
state. A lost acknowledgement, malformed reply, post-dispatch transport failure
or restart of an uncertain intent retains the readback-only fence.

Regressions cover consumed call IDs, successive known refusals, restart between
safe attempts, preserved creation identity and the no-replay fence. Earlier
tests merely switched off a fake refusal and accepted reused IDs. Before the
implementation change, the updated single-use-ID fake reproduced four failures,
including the existing discovery-retry assertion. After the change, all 26
membership cases passed, including lost-acknowledgement and source/owner/storage
guards. All accepted tests retained their names.

Source `2da8eabcea5e08f07d4ca876ef8d8e02e40aa242` passed normal impact
admission with 894 C# cases, the selected Node/native journeys, isolated Live FCM
and security. Package `56f773ea-cbdf-4457-a2ea-5ed46b1a2dbd` was installed once
under standing authorization. Public and loopback
authenticated catalogs returned the original recovered session in its explicitly
mapped project. Desktop and independent native/DataGrip identities, pairing and
startup were preserved. Nineteen private process-role controls cover the observed
DataGrip ACP ancestry before mutation. Source-bound readback and continuity
receipts remain in `server-update` under the private incident directory.

## Earlier diagnostic observations

The installed live creation checks exposed a remaining project-membership
failure. A newly created, quiet, named project chat completed its one harmless
turn, but repeated project moves returned the explicit sidebar-unavailable
refusal. Every attempt had a distinct call ID. Successive known refusals remained
retryable in this observed path. Bounded Desktop `read_thread` and recent/history
reads left the ordinary project move ineligible. The history catalog could see
the chat with a null project while its native project ID was already correct.

An actual archive/unarchive transition on a settled owned diagnostic was followed
by a successful ordinary project move. A separate already-active-state
`set_thread_archived(false)` check failed.

The second earlier diagnostic continued from its acknowledged creation after a
collector mistook an empty, unlisted thread for an unknown archive state. The
collector was repaired to use affirmative archived-catalog membership and
unarchived absence. Both earlier owned diagnostic IDs were finally archived,
their synchronization intents retired, quiet registrations retained and temporary
API clients revoked. `cleanup-reconciliation.json` records those confirmations.
The latest diagnostic has its own cleanup reconciliation described below.

## Original thread repair and Desktop readback

Original thread `01a1c42f` had native `projectId: null` despite its saved legacy
assignment. The owner's earlier restart had shown chats. Follow-up real app-tools
`list_threads` recent/history results returned `project: null` for that original
thread.

The coordinating agent verified the experimental native schema and sent an exact
`thread/metadata/update` with `projectId` set to original native project
`01a18bde`. Acknowledgement and readback confirmed the native repair, and the
original completed turn was preserved. Desktop's cached project remained null
after this native-field repair.

Supported `navigate_to_codex_page` for the original thread followed by supported
`move_thread_to_project` to legacy project `551a15b2` succeeded. The recent catalog
then returned the intended project and idle state. This sequence records the
original thread's recovery with foreground navigation.

## Fresh diagnostic availability notification

Private live diagnostic `81a05ff4` used thread `01a1e883`. Before notification,
its native project was correct, Desktop returned `project: null`, execution state
was `notLoaded` and its durable membership intent was prepared. Affirmative native
active-catalog membership and a completed turn were established before dispatch.

The owner granted an explicit read-only Desktop frontend exception. Under that
exception, the coordinating agent audited the existing IPC `thread-unarchived`
v1 handler. Its audited effects were thread reads and sidebar-state upserts,
with zero native archive writes. The agent then sent one truthful availability
notification for the affirmatively active thread.

Within two seconds the ordinary installed worker completed the project move and
retired the intent. Recent readback returned the correct project, and the exact
reply was verified. Desktop PID `84404` persisted throughout this check. The run
recorded zero navigation, restart, dummy-turn or archive-cycle operations.

## Cleanup and durable correction

Cleanup initially returned HTTP 409 while the native writer awaited its normal
unload. Exact-ID reconciliation subsequently confirmed the diagnostic archived,
its membership intent absent and its temporary client revoked. The private
`availability-notification/cleanup-reconciliation.json` retains the final proof.

The durable correction uses `NativeChatArchive.IsArchivedAsync` for affirmative
active-catalog evidence, shares the existing IPC generation and excludes Bridge
archive admission while notifying. Fresh source, native-project and Desktop
owner checks precede the persisted notification marker. The ordinary project
move retains its own single-use call ID and unknown-outcome reservation.

The marker is stored in a separate private sidecar before notification, bound
to the source epoch, exact chat and original creation operation. The strict
previous membership document remains readable for rollback. A proven before-wire
failure restores notification eligibility. A restart preserves uncertain
notification dispatch and its independently pending readback. Native archive readback
reconciles an external archive through the ordered `thread-archived` v2 observer.
An archived or ambiguous initial state prevents the availability notification.
Pending archive reconciliation runs before project resolution and retains its
native account and recorded Desktop owner checks. Removing a project or its
mapping therefore still permits the corrective archived notification.
Expanded focused verification passes 79 membership, availability, IPC and project
identity cases.
The owner confirmed the restored original chat inside the intended project on a
Desktop screenshot.

## Installed correction and automatic acceptance

Source `3099b07e0889f29563dd73e7efcb71dec64df3f6` passed final normal impact
admission with all 1374 selected C# cases, the selected native
server/composer/queue/history profiles, isolated Live FCM and security.
The failed intermediate runs retain their original raw evidence. One
subscription test failed while draining a channel without awaiting asynchronous
unfollow delivery, followed by three unchanged 30-case class passes and the full
1374-case pass. A later Android pairing-visibility assertion failed between its
visibility wait and final sample during IME layout. The next normal run
freshly passed that selected profile and the remaining stages. These failures
were not relabeled as successful executions.

Package `aea3d894-a96d-4839-8703-c4e6fc6595b1` was installed once with a verified
state backup and no rollback. The installed descriptor now selects this source.
Authenticated public and loopback HTTP readback confirmed the original chat in
the intended project. Permanent pairing, startup and protected
Desktop/native/DataGrip process identities were preserved. The Desktop stream
confirmed continuity of one current active owner/runtime. Its compact-v13
native turn-ID fallback read as interrupted, retained explicitly in the receipt.
This observation does not establish an interruption-free native history.

Installed diagnostic `4b71ba7e`, thread `01a1e8d3`, used the ordinary mobile
creation API and the installed synchronization worker. After one harmless turn,
its membership intent was retired and the real Desktop recent list returned the
correct project. The same Desktop process persisted. Its test body performed
zero navigation, manual availability notifications, project moves, restarts or
archive cycles. This tests automatic materialization in addition to catalog
membership. Cleanup waited for normal writer release, confirmed the native
archive, published a truthful archived-state observer notification and revoked
the temporary client. All owned incident diagnostics are archived and their
quiet registrations remain durable.

Compatibility is confirmed for the installed mobile-HTTP path with observed
Desktop 26.1111.2228/native 0.169.0. Physical-phone display remains unverified.
The APK bytes are unchanged. Server delivery request `65baedf5` is ready.

Private probe, validation, activation and diagnostic evidence is under
`.local/desktop-visibility-20261117`. The fresh source-bound activation generation
is `.local/desktop-availability-20261117/server-update`. The current handoff
records the installed result and next status command.
