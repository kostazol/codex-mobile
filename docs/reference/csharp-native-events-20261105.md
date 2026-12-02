# C# native event acquisition — 2026-11-05

Status of this earlier slice: synthetic Windows source/use-case acceptance.
The later [history/group slice](csharp-history-groups-20261105.md) adds synthetic
history, lazy indexing and grouped/desktop HTTP acceptance. Actual native APK
acceptance and all 135 full migration requirements remain pending. No existing
Node deployment or phone binding changed.

NativeTimeline now reads explicit 30-item native event pages, preserving their
order, exact cursors, messages, tool summaries and directly linked participants.
It resolves at most 20 source-linked children with a combined 1 MiB metadata
budget; it does not read/follow a child transcript, resume a session, acquire an
owner or execute commands. Its 4 MiB source and 60-event/128 KiB mobile budgets
remain separate. The Core port/query is independent of HTTP and platform hosting.

Per-source caches hold at most 32 pages (2 seconds), 64 child records (30 seconds
positive/5 seconds negative) and 32 workspace contexts (30 seconds). Timeouts use
monotonic time. Sixteen owned reads are admitted, same-page reads coalesce and
caller cancellation does not cancel another reader. Account/generation checks
guard cached and fresh returns; old completions cannot overwrite a replacement
source. Returned nested graphs are copies, and disposal shares/drains owned work.

NativeHistoryAttachments shares provenance/context lookup and observed-upload
retention with historical binary reads. The binary path still forces fresh thread
metadata. Observation uses permanent PC/device upload namespaces, not a mutable
Codex account epoch; the store retains only exact paths it already owns. Explicit
turn contradictions are now rejected **before** child metadata and retention.
This deliberately corrects the old adapter's invalid-turn retention side effect.

## Evidence and reviewed corrections

The unchanged TypeScript Desktop adapter supplies 24 cases / 30 event reads via
scripts/server-native-events-fixtures.mjs. The C# test drives real NativeRpc framing
with synthetic replies and compares exact pages/revisions, native request arguments
and observed paths. Cases cover paging/caching, missing/invalid linked children,
metadata budgets, published fallback labels, source errors, workspace contexts,
UTF-16 cursors/messages/nicknames/task paths and bounded deep metadata. No real
Codex profile, Desktop connection, work chat or model is opened.

Independent review found and closed pre-validation retention, incomplete cache
regression coverage, two UTF-16 label roundtrips and a combined-depth edge. The
regressions first reproduced their failures. Additional tests cover account change
with populated page/child/workspace caches, late replies, cancellation, defensive
copies, admission, drain and Core scope/size guards. A real private upload test
checks byte-identical metadata after a rejected foreign turn and subsequent expiry.

The cursor oracle also exposed NativeRpc's second serialization replacing/rejecting
valid UTF-16 values. Native JSON elements now use the existing JS-compatible writer
with the complete envelope depth. Both JsonElement and JsonNode reject containers
at depth 128 while permitting a scalar at that depth. Boundary tests include empty
arrays/objects. RPC slots are released even if initial parameter serialization
fails; 16 such failures cannot starve a subsequent valid read. No malformed request
is published or replayed during this recovery.

One strict Kestrel overflow test exposed a real connection-reset race: the parser
hard limit could reject an unread final chunk before the application returned its
error. LimitedJson retains its exact application budget and Content-Length check,
rejecting an overflow chunk before storage or JSON parsing. Its parser hard limit
has exactly one fixed 16 KiB reader-buffer margin. This does not increase the API,
chunk or file quota and adds no drain loop or cancellation bypass. Owned errors
use complete UTF-8 framing with explicit Content-Length. Ten small-overflow requests
require exact 413 JSON/code and unchanged upload metadata. A much larger/advertised
chunk overflow can still trigger a legitimate transport reset; this evidence does
not promise TCP delivery under every invalid request.

Current standalone evidence: .local/csharp-native-events-final-tests.log contains
205 passing C# checks and the unchanged bidirectional journal bridge: 280 commands,
280 forks, zero redispatch and five known-destination readbacks. Aggregate/security
and isolated-host evidence are separate in .local/csharp-native-events-verify.log,
.local/csharp-native-events-security.log and .local/csharp-native-events-smoke.log.
Missing or failed receipts cannot be treated as current acceptance.

Primary references checked for the overflow correction:

- [ASP.NET Core Kestrel upload limit behavior](https://learn.microsoft.com/aspnet/core/mvc/models/file-uploads#kestrel-maximum-request-body-size)
- [HttpResponse.CompleteAsync](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.http.httpresponse.completeasync?view=aspnetcore-10.0)
- [Kestrel HTTP/1 body drain implementation](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Servers/Kestrel/Core/src/Internal/Http/Http1MessageBody.cs)
