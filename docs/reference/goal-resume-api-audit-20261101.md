# Goal resume: API, ownership and fallback audit — 2026-11-01

The user requested a deeper trace of Desktop's working Resume control, including
undocumented routes and clearing/recreating as a possible fallback. This is an
investigation, not a new APK or a claim that Mobile's Desktop goal gate is fixed.

## Accepted product decision and recheck policy

After reviewing this investigation on 2026-11-01, the user explicitly deferred
the fork fallback. The final instruction is **do not add it for now**. Keep its
experimental evidence below, without a Mobile action, route or automatic chat
replacement. This does not cancel independent chat/message branching work.

Unsupported goal controls instead explain that the user should open Codex
Desktop on the PC to resume/change the goal, and name the current implementation
limitation. The native API exists; the unsupported connection is the boundary.
Existing supported server controls remain available.

The follow-up [upstream feedback investigation](goal-upstream-feedback-20261101.md)
records official reporting routes, existing open issues and version-bound
Android Pause/Resume code. Its [sanitized draft](goal-owner-forwarding-feedback-draft-20261101.md)
is prepared for review, not submitted. Original Android runtime availability
and this companion's Desktop ownership gate remain separate questions.

Recheck after Desktop/App Server upgrades, local-peer/API changes, or the next
goal-transport change. First compare current versions, schemas and handler/source
provenance read-only. If a promising path appears, prove it in a dedicated
synthetic chat, retaining raw errors, cleanup and loaded-session preservation.
Record new evidence before enabling commands. This is a maintenance policy, not
a scheduled background probe of the user's working chats.

## Correct the scope of the earlier conclusion

The goal API exists. The failure is a server-instance ownership boundary, not
the absence of a goal API and not a blanket prohibition on a second client.
The current BFF connects to the managed native daemon. Desktop's loaded local
work is served by its own native app-server processes, using stdio. Two proxy
clients of the same managed daemon can both mutate a goal. A second server
instance cannot write a thread whose original server still holds its writer.

Do not conflate these operations:

- `thread/resume` attaches/loads a stored conversation for later work.
- `thread/goal/set` with `status: active` resumes the persisted goal.
- `thread/goal/clear` removes the goal, not the conversation.
- `thread/delete` permanently removes conversation history and descendants.

Official references, fetched on 2026-11-01:
[App Server](https://learn.chatgpt.com/docs/app-server#manage-a-thread-goal),
[Goals](https://developers.openai.com/cookbook/examples/codex/using_goals_in_codex).
The App Server reference documents status-only updates as preserving usage and
replacement objectives as resetting usage. Clearing/recreating is not an exact
resume of the old goal's identity/accounting.

## Fresh provenance and UI trace

The running package was independently checked as Windows
OpenAI.Codex_26.1027.3384.0; embedded app package version is 26.1027.30824.
The running embedded CLI reports 0.166.0-alpha.5.1. The BFF's managed daemon
reports 0.166.0. Its experimental schemas were freshly generated from that
executable into the ignored audit directory, not copied from old documentation.

Installed ASAR contents were read without changing Desktop. Raw asset hashes:

| Asset | SHA-256 |
| --- | --- |
| early-bootstrap-339-096ec1020e8592e0.js | 25c8371f76e580829e8f387446901c5f09227fc645a0bce6efbfaaee2946ebc8 |
| early-bootstrap-491-e75c34fa1b2c0832.js | db3fd1590ec3d3c621a85c2cf925785ea6d99df8bc4eaec8bc4b1e974758a8ab |
| early-bootstrap.js | 95314a94cb594f682bdb7b1f52eead05413645f6cf1419b733b4e3c54df14947 |
| app-initial-4267e52fe5b0.js | ba06de8c5418586b49ca7d639ea5ad2af531c1037454ec69b10b9ea11e00992e |

Private formatted copies retain the earlier line references. Composer's status
handler calls `Hg`/`Vbi`, then `setThreadGoalStatus`, then `otn` (renderer) or
`bb` (host). `zsn` maps paused/blocked/usageLimited to active and active to paused;
budgetLimited/complete have no status toggle. Resume waits for pending settings
and sends the following request through the existing owner's request client:

```json
{
  "method": "thread/goal/set",
  "params": {
    "threadId": "<existing thread>",
    "status": "active",
    "origin": "user"
  }
}
```

It does not clear the goal or submit an ordinary message. Objective and budget
are omitted on this path. The fresh goal-set schema accepts only threadId,
objective, origin, status and tokenBudget. It has no owner-forwarding option.
The initialization schema likewise has no thread-writer forwarding capability.

The generic renderer route was traced beyond the follower table:
`mcp-request` reaches `getAppServerConnection(hostId).handleClientRequest` in
the main process. This is Electron IPC, gated by `isTrustedIpcSender` for an
existing WebContents. It is not an additional external local-peer RPC endpoint.
The audited local-peer follower registry still has no goal setter/clearer or
generic app-server request handler. Worker-main RPC is a separate child-worker
channel with a small method allowlist, not arbitrary goal dispatch.

Read-only process/port inspection found no Desktop TCP listener or
remote-debugging-port argument. Existing debugger calls in the bundle are
host-internal; no external CDP listener was enabled. `app-server proxy --sock`
selects a listening control socket; it cannot attach to an existing stdio pipe.
The managed daemon's `remoteControl/status/read` returned disabled. This does
not establish every embedded Desktop process's remote-control state. No remote
control, listener, setting, launcher or service was enabled or changed.

## Fresh native experiments

All goal writes below targeted newly created synthetic chats or the established
idle Codex Mobile UI test. The real work chat's goal was not mutated. The test
catalog was verified to contain gpt-6-luna/low; all new goals stayed paused or
blocked and no model generation or ordinary prompt was requested.

| Case | Observed result |
| --- | --- |
| Two proxy clients of one daemon | Status-only updates, same-objective set, clear and thread/resume all accepted. |
| Standalone owner process versus another daemon | Status-only, same-objective set, clear and thread/resume all rejected with `already has an active writer`. |
| Foreign unsubscribe | Accepted for that client's subscription; did not free the original writer. |
| Foreign archive | Rejected with the same writer error; no unarchive handoff could begin. |
| Ordinary Desktop-owned empty test goal | Paused creation and clear rejected with writer errors. Status-only correctly returned no goal exists. No existing work goal was used as a status-write experiment. |
| Owner status-only | Accepted and preserved objective, creation identity and budget. |
| Owner clear then recreate | Accepted, but creation identity changed. Usage was zero in these tests; nonzero accounting reset is documented API behavior, not measured generation evidence here. |

The raw error retained from goal mutations was:

```text
-32603: failed to record goal instruction: thread <test id> already has an active writer
```

This narrows the issue beyond the BFF's normalized session_in_use message.
Removing the Mobile capability gate would only expose the same rejected command.
Clear/recreate through the other server is blocked before it can be a fallback.

The first Desktop probe stopped before mutation because the historical-question
reader exceeded its source budget. The corrected probe used a fresh live pending
input snapshot for its idle precondition and retained that check. This was a
probe precondition correction, not removal of a pending-input safety assertion.

## Technical fork evidence — product fallback deferred

`thread/fork` can read the original while its separate server retains ownership.
In an isolated cross-server case the source had a paused goal: the fork did not
copy that goal, and the new thread accepted its own paused goal.

The follow-up test used the actual Desktop-owned dedicated test conversation.
It compared the complete paginated history, not only a preview: 66 turns and
122 items matched in the source and new fork. A paused goal could be set on the
new ID. Original history, absent original goal, Desktop owner and loaded-session
set were unchanged. The newly created fork's goal was cleared and that fork was
archived. The older one-turn-only proof remains a separate private receipt.

This proves fork/history/new-goal admission. No model was started, so it is not
an end-to-end acceptance of resumed generation, or a shipped Mobile action.

The following design notes are retained for a possible future explicit request;
the accepted decision above does not authorize implementing them. Such an action
would need to be an explicit **Continue in a new chat** fallback:

1. Preserve the source chat; do not delete or archive it to force a writer handoff.
2. Confirm a quiescent source and snapshot its exact goal/settings; do not clone
   active work or silently discard queued input, attachments or pending approvals.
3. Fork stored history, verify the new ID and inherited project/context, and set
   the objective on that new thread with explicit user origin and settings.
4. Explain that the new goal has its own creation identity and usage accounting.
   Review budgets instead of silently resetting or enlarging a user's allowance.
5. Retain durable operation receipts. An unacknowledged native fork must not be
   replayed automatically, since the native request has no idempotency key.
6. Navigate only Mobile to the acknowledged destination. Keep the old chat
   reachable. Never label this cross-chat operation as a same-chat Resume.

The current Mobile GoalMutation response has no destination-chat contract and
older action enums are strict. This needs an additive capability/route and an
explicit native journey; it cannot be hidden behind the existing resume action.

Exact same-chat Resume still requires either a typed goal forwarding handler
on the running Desktop owner or both clients using that same native server
instance. A cooperative migration to a common server is an architectural option,
not a verified hot migration of existing Desktop-owned sessions. No restart,
takeover, source patch or UI navigation was used to manufacture acceptance.

## Reproduction receipts

Private, ignored evidence is under .local/goal-resume-audit:
inventory.json and schema/, two-clients.json, cross-server.json,
archive-handoff.json, desktop-direct.json, fork-fallback.json and desktop-fork.json.
The matching .mjs files reproduce only their synthetic scopes. They are not
shipped code, automatic work-chat actions or generic public RPC passthroughs.
Do not re-run a probe against another chat by changing its hardcoded guard.
Every created test goal was cleared, created test chats were archived, and
pre-existing loaded sessions were retained. No production BFF restart was needed.
