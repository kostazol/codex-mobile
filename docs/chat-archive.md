# Server-native chat archive

The PC server exposes `POST /v1/threads/{id}/archive` with the existing device
Bearer authentication and source fence. The body contains only a UUID
`operationId`. Capability `archiveThreads: true` advertises the implemented
server operation; availability is checked for the exact chat on every request.
Android menu wiring is a separate client change.

```json
{"operationId":"00000000-0000-4000-8000-000000000001"}
```

The result contains `operationId`, `status`, `threadId` and nullable `archived`.
An accepted result has `archived: true` only after positive native archive-state
confirmation. An uncertain result has no positive archive claim. Native
archiving removes the chat from the unarchived catalog and preserves its
history and related files. This operation never substitutes permanent deletion.

## Ownership and current availability

Both archive-state lists use the same history scope as the paired PC's
feed. Changing the Codex login preserves visibility of local chats still
listed by the current source. A chat must match its exact ID and working
directory in exactly one of the two lists. Request that ID with
`includedThreadIds` and its recorded native model provider in each list.
Require a complete response with no other
rows and an explicit null continuation. Unrelated history cannot exhaust a
page scan or turn a partial result into permission to archive.

The server verifies account/generation, runtime, latest turn, complete native
and Desktop queues, pending input and goals before dispatch. Running work or an
incomplete observation blocks the operation. It releases only a Bridge-owned
idle subscription on its original native connection generation, preserving the
normal completion grace and managed-daemon unload delay.

Archive holds a shared same-chat exclusion through its final readiness check,
native acknowledgement and catalog verification. Existing send, queue and goal
holds prevent archive; an archive hold refuses a new native writer before its
first command. Other chat IDs remain independent. The hold exists in both
observation modes; only the optional Desktop handoff scheduling depends on mode.

Desktop coordinators can keep writer ownership after a turn completes. For a
verified idle Desktop owner, the server invokes the documented
`set_thread_archived` operation through the existing local `codex_app` app-tools
channel. It verifies the exact thread acknowledgement and native catalog state.
The captured owner, source, device and pending-work guards apply before dispatch.
Desktop-routed Bridge mutations share the same chat exclusion, including consent
and retry commands. This exclusion covers Bridge operations. Manual Desktop
actions remain governed by Desktop's own command handling and current-owner
checks.

When the follower connection is unavailable, require an exact local app-tools
reading for the latest terminal turn, complete empty queues and no active goal.
An idle Desktop owner uses `set_thread_archived`. When both app servers report
the exact chat unloaded, use `thread/archive` through the managed connection.
A fresh readiness check gates each route. The native writer lock protects the
unloaded route if another app server acquires a writer during dispatch. A
tracked idle Bridge subscription may request its normal release while holding
the archive exclusion. An unknown or changed owner state leaves the operation
unavailable. Only positive native archive readback settles the effect.

A missing local app connection or target returns `archive_unavailable`. An exact
unsupported `set_thread_archived` response returns `desktop_incompatible` with
`requiredAction: adapt_pc_server`, retaining the known refusal in the operation
receipt. A pending Bridge release returns `archive_release_pending`. The caller
can explicitly retry the same operation after normal unloading. An absent owner
and a disconnected or malformed discovery remain distinct observations.

Released native writers use `thread/archive`. Both execution paths require
positive archived membership and complete unarchived absence. An incomplete
bounded lookup remains unknown. Test-chat quiet registrations persist after
archiving.

The earlier `archive_thread` app-tool refusal established that this tool name
was unsupported. The documented `set_thread_archived` command is a different
operation and has succeeded on the existing owned tests. Discover current
documented capabilities before concluding that a writer cannot archive its chat.

## Shared App Server

With the qualified shared Desktop launcher and Bridge `shared` mode, archive
reads the exact runtime, latest terminal turn, complete queues and known goal
state before it dispatches. Loaded idle chats use `set_thread_archived` after
the Desktop tool confirms that same turn is idle. Only a chat that both reads
confirm is unloaded uses `thread/archive`. App Server 0.172 can shut down a
loaded conversation during `thread/archive` and accepts no expected turn or
idle condition. Both routes still require affirmative native catalog readback.

With multiple Desktop processes, the Bridge verifies the shared Desktop
process for both the readiness read and the archive command.

## Retry and compatibility

Keep the operation ID for retries and outcome checks. An accepted durable receipt
does not dispatch again. If acknowledgement was lost, read actual archive state
and confirm the matching intent only; never replay a potentially sent command.
Pre-dispatch readiness refusals do not reserve a command, so waiting for a
writer release does not poison the operation ID.

The private command journal retains its existing settings action representation
with a distinct archive intent/hash. It does not introduce a new persisted enum
value that an existing rollback package cannot read. The new capability is
omitted when false; existing clients and stored credentials remain compatible.
