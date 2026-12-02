# C# Desktop IPC framing and connection slice

Status: infrastructure implementation, not full Desktop adapter or route parity.
Existing production 8787, tray preview 8789, stopped Windows service, Codex process
and phone bindings remain unchanged. The candidate API is still disconnected and
reports migration incomplete.

## Ownership and compatibility reference

services/bff/codex/stream.ts and ipc.ts define the retained protocol. C# now has
DesktopProjectionPaths, DesktopStatusFrames, DesktopIpcTransportFactory and
DesktopIpcClient. The latter owns only one private connection, never the Desktop
process, a daemon, a session writer, a service or account credentials. Platform
selection is confined to a local Windows named pipe or a Unix-domain socket under
the explicit Codex home. Windows pipe clients require the same user. No TCP or
generic IPC/HTTP passthrough was added. Synthetic tests use a unique pipe name;
they never open the real codex-ipc endpoint.

The projection uses an incremental UTF-8 decoder and a small explicit JSON token
grammar. A complete-frame DOM or ordinary Utf8JsonReader awaiting a complete huge
string token cannot satisfy the accepted no-transcript-packing contract. All
input syntax is checked, including ignored subtrees, escapes, number grammar,
headers, adjacent frames, trailing input and incomplete EOF. Only selected string
values accumulate. The wire limit remains 64 MiB; retained status is 512 KiB;
depth is 128; keys are 256 UTF-16 units and ordinary scalars 2048. Collaboration
scalars keep their separate 65536-unit bound. Prototype names are discarded while
their presence still makes an MCP schema nonempty.

Original queue context is retained only for a response to a pending dispatched
remove-queued-message operation, identified before its body. That response has a
24-MiB projected bound. The final envelope must still have the authorized request
identity/method/type. Unsolicited packets, late claim metadata and broadcasts
cannot borrow the retained body. NativeJson and the existing LegacyJson canonical
writer preserve unmatched UTF-16 units in queue strings/keys on restoration;
ordinary STJ string serialization would replace them. These are private native
codecs; the API v1 serializer remains unchanged.

The IPC client has a single shared initialize handshake, fixed audited operation
names/versions, required owner targets, at most 16 pending requests and a bounded
16-entry discovery-response queue. It always declines execution ownership.
Broadcast callbacks and following changes use their current generation. Previously
discovered owners do not authorize automatic mutation dispatch after reconnect.
Lost replies, interrupted writes and method-mismatched mutation replies remain
uncertain; no command is automatically replayed. Reconnect admission is monotonic.
Disposal has one shared completion and drains only owned connections/work.

Every writer uses the same frame-writing gate. An interrupted started frame is
retired and closed before releasing that gate, so an already queued writer cannot
append its header to an incomplete frame. This covers requests, following changes
and native discovery replies. Read cancellation remains distinct from uncertain
dispatched mutations.

## Evidence and review corrections

server-test invokes the unchanged TS StatusFrames for 158 private synthetic
fixtures. C# checks exact projections and retained-byte accounting, including
fragmented Unicode, scalar types, large discarded text, policy observations,
pending forms, property presence/prototype rejection, rich image-bearing claims,
late metadata, scalar overflow, malformed syntax and 128 heterogeneous structures.
Small frames are also read at single-byte boundaries. An additional 32-MiB ignored
transcript check measures allocations on the feeding thread, not merely final
output length; its retained projection stays below 4 KiB and allocations below
2 MiB. The input buffer is deliberately created before that measurement.

Connection tests exercise shared handshake, audited versions/targets, saturation,
caller cancellation, lost acknowledgement/no replay, pending-claim scoping,
discovery refusal, mismatched replies, generation-bound following, observer
retirement and concurrent disposal. A separate synthetic OS pipe/socket exchanges
framed bytes in both directions. On Windows both read and write are posted
concurrently; the original sequential fixture waited for an unposted read and
timed out. Its eight-second deadline was retained, not extended.

Independent review identified and corrected these cases:

- Dropping a selected descendant scalar could truncate a replacement permission
  policy while leaving its top-level value present. Such selected replacements
  now become incomplete, including nested unknown policy and developer-instruction
  values. This is an intentional fail-closed improvement over the TS reference;
  it does not alter accepted positive projections.
- Escaped lone UTF-16 units needed oracle cases and a preserving native writer.
  Both values and rich-claim keys now have explicit roundtrip checks.
- Cancellation after a frame header originally left a reusable stream. The
  dedicated read/mutation regressions failed before the closure correction
  (.local/csharp-ipc-partial-frame-red.log). Re-review found the narrower queued
  writer window; all write paths now retire while still holding their gate and
  a concurrent queued-writer regression checks that no later header is admitted.
- WriteRawValue validation has an independent default depth 64 despite serializer
  MaxDepth 128. The accepted 70-level claim regression failed before correction
  (.local/csharp-ipc-depth-red.log). Only JSON generated by the bounded canonical
  writer bypasses that redundant reader; writer.CurrentDepth participates in the
  owning bound, and a 130-level restore still fails. See the
  [official writer source](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Text.Json/src/System/Text/Json/Writer/Utf8JsonWriter.WriteValues.Raw.cs).

All new journeys have required names in tests/server-migration.test.mjs. Counts
alone cannot admit missing/skipped tests. Existing receipt/account compatibility
checks and accepted Node/native entry points remain intact. Local red evidence
is retained, and current aggregate/security results are separate artifacts.
Final independent read-only re-review found no remaining actionable findings in
this infrastructure slice; it did not execute tests or access production.

## Remaining work

Stateful subscriptions, status summaries/patch application, fresh pending-input
guards, owner command acknowledgement checks, token-usage projection and source
cache invalidation still need their migrated application layer. Full API/native
acceptance is not inferred from these lower-level checks. No route or accepted
feature in server-migration.json is promoted from this slice alone.
