# C# history projection foundation

This slice ports the production metadata/message projection used by history,
future event timelines and queue editing. It does not activate an incomplete
history HTTP route. Native source acquisition, file-byte retention/delivery,
activity details, participant events, timelines and lazy group indexing remain
required before full history/native acceptance. Existing servers, the stopped
service, proxy, startup, phone pairing and APK are unchanged.

## Responsibility

Contracts owns history attachments/messages, questions/replies, published activity,
turn and page DTOs. Optional fields retain presence: workspace links omit size,
ordinary native attachments include size:null, and non-media assistant messages
omit attachment arrays. Message property order retains the original revision
input. Native media references and managed roots stay inside infrastructure and
exclude private paths/values from ordinary JSON and diagnostic formatting.

AttachmentText recognizes only the exact, complete, independently corroborated
Desktop prefix and keeps the authored suffix unchanged. Inline aliases require
the complete native image count and approved managed clipboard/upload provenance.
Existence or arbitrary text never authorizes a source. MessageMedia derives
descriptors/identities from real native inputs, accepted steering follow-ups,
writer text/mention pairs, imageView and published workspace destinations.
It does not read files, test existence or grant filesystem access. A future byte
reader must independently enforce roots, canonical paths, ownership and limits.

Workspace metadata validates Node-style platform absolute paths, strict percent
UTF-8 decoding, network aliases, containment and protected file components.
Drive-relative Windows cwd cannot acquire the process working directory as an
implicit workspace. Source paths remain opaque internal values; only selected
descriptors and explicitly authored link targets are public.

MessageProjection preserves exact question receipt envelopes, bounded forms,
reply display, ordinary literal text, attachments and branch identity. Activity
projection uses published summaries and selected tool fields only, excluding
raw reasoning, tool arguments and running-summary maintenance calls. It keeps
source identity/order, last duplicate value, lifecycle/outcome and truncation.
HistoryProjection retains first/latest user requests and the bounded latest
messages, canonical accepted steering identity, supplemental activity and page
revision. Page budgeting discards supplemental material before essential message
identity; it does not mutate caller arrays. As in the original helper, essential
text alone can still exceed the budget: the later HTTP use case must refuse that
oversized response rather than silently remove messages.

## UTF-16 and review fixes

An actual-TS public descriptor/message vector reproduced loss of a surrogate
when a valid long Unicode filename was cut at 160 UTF-16 units. Utf16StringConverter
now retains those JSON string units in both API contract options and the actual
ASP.NET HTTP options. It escapes JSON syntax/controls/unpaired units and reads
only validated string tokens. Closed DTO fields, strict numbers and depth remain
enforced. Existing native node serialization still separately owns its richer
depth/property-name behavior. Exact serialized page/hash comparisons include the
public clipped filename, not only an internal string comparison.

Actual-TS vectors also reproduced acceptance of Windows C:relative/C: cwd. Explicit
platform absolute checks and a mixed-slash network guard now retain Node behavior.
The independent review identified both issues; failing compatibility checks first
recorded five differences, then passed after these fixes. Review also strengthened
the invalid-string-token test to use a complete valid descriptor with only id
changed to a number, beside the positive closed-descriptor read.

## Evidence and limits

The unchanged TS helpers produce 150 synthetic vectors: 54 media, 26 message, 21 primary
input, 4 safe-name, 6 managed-path, 5 reply, 3 question, 4 prefix, 13 activity, 6 failure, 5 turn
and 3 page cases. Comparisons cover actual descriptors and private identity hashes,
display fields, optional presence, complete serialized turns/pages and revisions.
Contexts are synthetic metadata paths; no real profile/work chat/file is opened.
Additional tests cover private-value suppression, actual HTTP serializer options,
UTF-16 roundtrips, positive/negative closed parsing, immutable page budgeting and
preserved message identity. The current standalone gate passes 159 C# checks and
the bidirectional 280 command / 280 fork receipt bridge without redispatch; only five
known-destination readbacks are permitted. All earlier catalog/subagent/status,
framing/account/journal checks remain mandatory.

Current aggregate/security receipts must independently finish successfully:
.local/csharp-history-verify-final.log and .local/csharp-history-security-final.log.
The candidate is still migration-incomplete. These are projection/HTTP-configuration
checks, not native adapter acquisition, attachment viewing, Android conversation
acceptance or completed lazy history. Every manifest status remains pending.
