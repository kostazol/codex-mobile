# Branch from an assistant response

The 2026-11-01 request adds ordinary message branching independently of the
deferred goal-resume workaround. Goal API investigation is on hold pending
upstream changes; this feature must not automatically fork to resume a goal.

## Boundary and presentation

The retained Desktop trace in `openspec/changes/branch-from-message/design.md`
identifies `forkConversationFromTurn` and `thread/fork.lastTurnId`. The
[App Server reference](https://learn.chatgpt.com/docs/app-server)
documents an inclusive last-turn boundary and rejection of in-progress selected
turns. The branch includes the selected response's entire turn, excluding later
turns; it is not an arbitrary text cut inside commentary or tool output.

Android adds a 48 dp branch action beside assistant-message actions, including
responses revealed in history groups. Copy remains. Availability requires the
advertised `messageBranching` capability, a canonical assistant item identity,
and a completed/interrupted/failed turn. In-progress turns, fallback identities
and read-only subagent views do not advertise it. Earlier finished turns remain
eligible while newer work continues. The PC revalidates the selected boundary.
Labels use paired English/Russian system-language resources.

## Operation and ownership

`POST /v1/threads/:id/branch` accepts only operationId, turnId and messageId.
The phone cannot supply native RPC, paths or settings/permission overrides.
Source metadata/item reads never resume the source or acquire its writer.
Only the explicit fork creates a new ordinary thread through the managed native
server, preserving project/cwd and native inherited settings. Desktop-owned work
retains its existing command path. Fork ancestry does not imply subagent status.

`branches.json` reserves the account/device-scoped operation before dispatch and
checkpoints the created identity before readback. Same-request concurrent retries
share the operation. A fork with an unknown destination cannot be dispatched
again. A known destination retries only verification, including after restart.
Payload reuse is rejected. Definite refusals remain errors; ambiguous outcomes
remain uncertain. Readback checks ancestry, project/cwd and selected tail.

Creation sends no model message and does not resume the source goal. Sending in
the branch is a later explicit action through the normal native session path.
No PC window switch, source deletion, writer takeover or frontend patch is used.
Visibility, writer ownership and execution remain separate verification layers.

## Android state and compatibility

The pending operation is persisted before HTTP and reused after restart. Late
results after account changes are ignored. Results after a chat switch require
explicit Open. Original and branch drafts have independent identities. Back uses
a bounded parent chain and saved reading positions, with available source windows
retained in memory. Arbitrary old paged windows after process death are not
promised by the existing latest-window disk cache.

History/timeline projection versions advance to 7 because an old APK can keep
an ETag while discarding the new branchable field. The first upgraded read is
unconditional. Additive message/capability fields preserve API-v1 clients.

## Verification

The two focused missing-feature tests failed before the endpoint existed. A
sandbox-only attempt failed on Windows temporary-file rename permissions; the
unchanged focused checks were rerun outside that restriction before the fix.
Logs and native receipts live under `.local/message-branch/`.

The permanent baseline adds named Node, JVM and project-create-profile Compose
journeys without removing an accepted check. The production projection bridge
generates branch-history.json for JVM decoding. The UI journey branches over
authenticated synthetic BFF HTTP, sends only in the branch, and returns to the
original draft. Release requires exact-source signed upgrade and four-profile
receipts, separately from real native-source evidence. Final results are in
docs/handoff.md.

### Real native execution

The production adapter and authenticated BFF HTTP were exercised with native
0.166.0, only against the dedicated synthetic test conversation. One branch
contained the selected first completed turn and excluded the following 65 turns.
Replaying its operation returned the same new identity. Creation admitted no goal
and sent no model message. A text continuation and a separate read-only shell
command then completed in that same branch with advertised `gpt-6-luna`/low.
The source's ordered turn manifest, rollout bytes during continuation and Desktop
owner were unchanged. The test branch was archived after the completed checks;
no Desktop window was switched and no work chat was messaged.

The first live harness mistook the existing message endpoint's HTTP 200 for a
failure and archived the branch before generation completed. That interrupted
test is not acceptance evidence. The corrected checks continued in the already
created branch, waited for actual completion and archived only afterward. No
second fork was created to recover the harness. Private receipts are
native-continue-report.json and native-tool-report.json under the scoped log
directory. These establish native text/tool execution, not physical-phone or
simultaneous-writer acceptance.

The first UI fixture also retained source history IDs but generated event IDs
from the new thread ID, leaving an unavailable inherited turn. The fixture now
preserves canonical inherited identities. The permanent Node and Compose checks
require the inherited timeline to load without a history/timeline error, in
addition to successful navigation, branch-only sending and source-draft recovery.
