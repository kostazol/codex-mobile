# C# tool details and timeline projection

This slice implements explicit authenticated GET /v1/threads/{id}/activity/detail
through the production native source, plus published progress, participant and
timeline projection needed by the later history/lazy adapter. The complete
timeline acquisition/media retention/group APIs are not yet composed. Production
8787, Node tray preview 8789, the stopped service, proxy, phone pairing and startup
remain unchanged. Native tests use synthetic transports; no work chat/model or
real profile is opened.

## Detail responsibility and bounds

Contracts owns the API detail DTO. Core ActivityDetailQuery validates thread/turn
identities, Unicode item length and response scope/64-KiB budget. Infrastructure
NativeActivityDetails uses one fixed thread/items/read request with the exact
thread, turn and one item ID. It validates the enclosing turn/item before passing
data to ActivityDetailProjection. Native replies admit one row within four MiB;
an empty detail window remains an honest unavailable result. No unrelated turn,
child transcript, owner state, resume or execution command is requested.

Only published command/output, recognized MCP/dynamic text blocks, error text,
file diffs and valid 32-bit exit codes can appear. Arbitrary arguments/resources
and raw reasoning never become detail output. Text and block counts are bounded;
escaping-aware reduction retains a truthful truncated flag and revision within
the final 64 KiB response. Missing source and missing readable output remain
distinct unavailable reasons.

Same-key pending reads coalesce with at most 16 owned workers across versions.
Caller cancellation leaves another waiter intact; account/source changes reject
late replies. Disposal cancels and drains all owned reads with shared completion.
The thin endpoint keeps closed query validation before native reads, phone
authorization, ETags, and the existing pre/post SourceFence around 200/304 results.
The source capability is enabled only when this actual feature is composed.

## Progress and event fidelity

Progress uses only the source-published summary/headline with the same heading,
Markdown/HTML-label stripping and byte bounds as the original. Participant events
keep first-key insertion order with last-value updates, explicit parent links,
known lifecycle precedence and truthful incomplete discovery. A lifecycle start
does not imply current running status. No child follow is performed here.

Timeline projection preserves oldest-first source identity/order, accepted steering
IDs, exact source turn scope and duplicate behavior. It reserves capacity for later
envelopes when a multi-agent event expands. Known child links retain task-path
labels; unavailable links remain readable historical activity. Source/mobile
cursors stay chat/turn scoped. Four-MiB/30-row source, 60-event and 130000-byte
projection limits retain event identities: bodies reduce and supplemental fields
drop with explicit truncation; irreducible oversized metadata fails visibly.

The legacy headline uses uppercase on one UTF-16 unit. Actual TS vectors first
failed for sharp-s, ligatures and dotless-i. Generated pinned Node Unicode 16.0
tables now cover every changed BMP unit, including full expansions. A leading
supplementary lowercase letter deliberately stays unchanged, matching the source
code-unit operation. The runtime uses C# tables; Node remains build/oracle tooling.
Freshness checks for the shared casing data remain mandatory beside earlier
project search/cursor vectors.

## Evidence and remaining work

The unchanged projectActivityDetail/projectProgress/participantEvents/
projectParticipants/taskLabel/projectTimeline/decodeTimelineCursor implementations
export 1349 vectors: 24 detail, 8 progress, 1284 label, 4 participant, 4 event-map, 19 timeline
and 6 cursor cases. Complete outputs and revisions are compared. Seven additional
DesktopCodex.activityDetail adapter vectors exercise the real C# NativeRpc/source
path, including exact request parameters, empty source, cross-item/turn refusal,
multiple rows and oversized metadata. The case-data generator uses pinned actual
JS behavior rather than reproducing the C# implementation.

Further tests cover positive HTTP 200/304, anonymous denial, closed malformed
queries before source access, private-field exclusion, an account switch at the
final 304 fence, coalescing/cancellation, delayed old replies, 16-worker admission,
shared drain and Core scope/byte limits. All 165 C# checks and the bidirectional
280-command/280-fork receipt bridge passed locally, requiring zero redispatch
and five known-destination readbacks. Independent source and coverage review
evidence is separate from the aggregate/security receipts below.

Current frozen receipts must independently finish successfully:
.local/csharp-timeline-verify-final.log and .local/csharp-timeline-security-final.log.
These are synthetic projection/native-seam/HTTP checks, not Android/native live
acceptance. Native event acquisition, attachment authority/bytes, history routes,
lazy groups, command/queue/goal use cases, relay and C# tray remain open. All
migration statuses stay pending until their complete acceptance is available.
