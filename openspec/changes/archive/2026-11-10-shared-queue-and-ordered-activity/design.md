# Design

## Ordered observation
A timeline page belongs to one thread and turn. Its stable item IDs and order come
from Codex, not from roles, timestamps or activity categories. Source-published text,
tool metadata and participant lifecycle events are separate entries. Raw reasoning
is never exposed. Older source events are loaded only on explicit request, with a
real source cursor and visible gaps; ten-turn summary loading remains bounded.
A running tool is visible without expanding a completed-work group. Adjacent
completed tools may collapse without crossing a text or subagent event.

Subagent labels prefer the source agent path used by Desktop, with metadata
fallbacks. Historical events retain their event identity rather than collapsing to
one latest event per child. Links must retain proven parentage; no synthetic child
history is fetched speculatively.

## Shared queue
Audit native per-item queue operations and Desktop consumer feature availability.
A positive queue/list response alone is insufficient evidence of shared behavior.
Operations must target item identity and preserve concurrent unrelated additions.
Lost acknowledgements remain reviewable and are never blindly replayed. The old
BFF journal is retained until migration is acknowledged; uncertain deliveries must
not be re-enqueued. Reading data never migrates, dispatches or acquires execution.

## Acceptance
The installed owner does not yet provide verified native queue cache refresh or
safe queued-item claiming through the available interface. Real shared-queue
capability stays false; this change remains open for that integration. Mobile
queue Send now is delivered independently: a revision-checked durable claim uses
the original message operation identity. One in-flight submission per thread
prevents its worker and manual Send now from racing across paired devices. Other
entries and pause state survive; uncertain delivery is never automatically retried.

First reproduce ordering, labels and queued-item action defects using synthetic
regressions. Compare the reported current session read-only. Queue mutations use
only the authorized test chat and a cheap advertised Luna model. Verify native UI,
signed upgrade, real BFF and source behavior separately. Do not switch Desktop.

## Common app-server transport candidate
The native queue resides in app-server; notifications are scoped to that running
server. Prepare a capability-protected loopback WebSocket bridge to the existing
audited daemon and use Desktop's traced process-local endpoint setting. No queue
is replicated in the bridge. Reading never resumes a thread. Native command
acknowledgement loss stays uncertain and is not automatically replayed.

Normal BFF startup remains unchanged. The explicit candidate transport flag does
not enable the shared-queue capability. A one-time Desktop reconnection needs user
approval and an idle checkpoint; its launcher refuses while Desktop is running.
No native startup override is installed globally, and the daemon is not restarted.

The 2026-10-30 common-daemon test proved matching queue IDs and both clients'
change notifications. Raw simultaneous steer requests with the same client ID
duplicated the input, so owner-coordinated claiming must still be tested in Desktop.
The native queue start operation is idle-only. These limits cannot be hidden by
enabling synthetic fixture capabilities.
