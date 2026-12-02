# Design investigation

## Native boundary
The audited Desktop flow uses `forkConversationFromTurn`, which selects
`thread/fork.lastTurnId` for an assistant response. This includes the entire selected
turn and excludes later turns. It is not an arbitrary byte/text-message cut. The
selected turn cannot be in progress; an earlier completed turn can remain eligible
while later source work is running. Native UI also excludes read-only, ephemeral
and unsupported host/thread kinds.

Creation is only the first native step. Desktop then registers the new conversation,
resumes it under the execution owner, applies project placement and projectless
workspace metadata, and adds source ancestry. A known created ID survives later
synchronization failure.

## Existing implementation constraint, not a fork API restriction
The installed Desktop follower IPC supports existing-owner commands but exposes
neither fork nor adoption/resume of a newly created chat. That constrains the
current mobile send adapter; it does not require new chats to be owned by Desktop.
The native app-server can provide explicit execution for a new branch. Saved
thread identity/history and active execution ownership are separate concerns.

Prefer server-side branch creation and explicit server-side continuation without
switching the PC's selected chat. Existing Desktop-running conversations must
retain their current owner path. Only newly created, explicitly registered mobile
branches may use the new execution path; background history reads remain read-only.
Runtime tests must separately cover visibility, execution, settings/tool context,
and a later Desktop continuation without simultaneous writers. Automatic Desktop
navigation is not a prerequisite and the earlier preference question no longer
defines the implementation direction.

## Proposed mobile boundary
The request contains only operation ID, source turn ID and source message ID.
Source-derived eligibility must be explicit: current projected message IDs may be
synthetic fallbacks. Native target identity and turn membership must be revalidated.

A durable reservation precedes creation. The response keeps a created thread ID
independently of summary or setup readiness. A lost creation acknowledgement never
causes automatic re-creation. A known ID with incomplete setup remains recoverable.
Android stores the exact pending request before HTTP and ignores stale responses
after account changes. Navigation after a chat switch requires explicit Open.

New history eligibility fields require a local history projection version: older
APKs can preserve the server revision while discarding unknown fields. The first
refresh of that cached projection must be unconditional.

Branch origin is separate from subagent parentage; a branch must not inherit the
subagent read-only flag. Source drafts and bounded in-memory history/anchors stay
available on Back. Exact restoration of an older paged window after process death
requires additional bounded semantic-anchor recovery and cannot be claimed from
the existing latest-ten-turn disk cache alone.

## Runtime evidence
A single isolated CLI 0.164.0 fork of the authorized test chat passed the boundary
probe: the source had nineteen turns, the branch contained exactly the selected
first turn and assistant answer, and later answers were absent. Source metadata
and the complete bounded source-history hashes were unchanged. Source linkage,
working directory and canonical project ID matched. Creation used explicit
read-only/never overrides; full settings inheritance was not tested. No model
turn, resume or Desktop navigation ran, and the owned process was closed.

After that process closed, one Desktop owner query returned
`409 desktop_owner_unavailable` despite available IPC (655 bytes, 17 ms). Thus
successful history copying does not establish a Desktop execution owner, but this
is not proof that server-side continuation is unavailable. Desktop's own read tool
subsequently read the saved branch by ID without UI navigation, returning its
completed inherited turn and `notLoaded` state. An initial fifty-row sidebar tool
listing did not include it; a subsequent listing after server continuation did.

Independent continuation also passed: a dedicated app-server explicitly resumed
only the already-created test branch with read-only/never settings, submitted one
text-only turn to advertised GPT-6 Luna with low effort, and received the expected
exact response. After that writer closed, a fresh read-only process verified one
saved prompt/answer and unchanged source history/metadata. Desktop then listed the
branch and its own read tool returned that same new completed response, still
without UI navigation or a Desktop owner. No new fork was created. The report is
`.local/branch-audit/report-continuation.json` with durable operation identity in
`continuation-reservation.json`.

This proves explicit server execution and subsequent Desktop visibility without
a forced PC screen switch. It does not yet validate simultaneous writers,
Desktop tool-context parity or the production Android branch feature.
Private scripts, the durable creation reservation and both reports are under
`.local/branch-audit/`. Do not repeat the fork reservation or create another branch
when continuing this audit.

## Production feature acceptance

The implementation uses the normal native server for new branch execution and
retains the existing Desktop owner path for the source. Read
docs/reference/message-branching-20261101.md for the later native 0.166.0 BFF HTTP
proof, including completed text and read-only shell turns in one isolated branch,
source/owner preservation and final archive cleanup. Signed upgrade from 0.11.27
and all four exact-candidate feature profiles passed for APK 0.11.28 (build 41).
The owned PC BFF was updated with permanent state and Desktop processes preserved.
These checks do not claim physical-phone or simultaneous-writer acceptance.
