# C# trusted-PC queue recovery checkpoint — 2026-11-05

The isolated C# candidate now composes the existing `/internal/queue/reconcile`
and `/internal/queue/restore` workflows. The complete migration remains active:
all 135 manifest requirements stay pending. No production host, service,
proxy, startup or phone binding is changed by this checkpoint.

## Authority and recovery

PC maintenance requires both a loopback peer and the private PC administrator
credential. It names an existing, unrevoked paired device and captures that
device's permanent host scope and current source snapshot. It never borrows or
mints a phone token. An expired or unrelated additional phone Bearer does not
invalidate authorized PC maintenance; missing/incorrect admin credentials,
non-loopback peers, revoked devices and changed sources remain refused.

`CommandAdmission.CapturePairedDevice` supplies that authority to the same
`ChatQueues`/`SharedQueue`/`QueueClaims` composition used by mobile commands.
The explicit PC lane permits inspection of old claims lacking a source epoch.
Only complete, fresh queue/history evidence can bind them to the current source
and settle delivery or permit explicit restoration. Unknown evidence preserves
the original without another delivery. Restoration retains the exact private
native input, rich context, recovery client ID and operation receipt.

The route normalizes the legacy closed schema, scalar/one-element-array coercion,
UUID forms, ASCII identifiers, 8192-byte body and ordered restore intent. The
device/thread selectors are removed before appending `action: migrate`, exactly
as in the TypeScript route. This PC compatibility parser accepts JSON.parse's
last-value duplicate semantics, normalizing to one value before choosing scope
or hashing. Other bounded request readers still reject duplicates by default.

Owned queue work survives a disconnected HTTP waiter. Synchronous close blocks
prepared native writes and drains before releasing shared state. The existing
native coordinator supplies the final authority check; PC maintenance does
not add another raw queue writer or background dispatcher. Rearmed attachment
pins are confirmed only after the native acknowledgement. Unknown/refused writes
keep the saved original and its file bytes. The documented Desktop full-state
queue race without atomic CAS remains; these tests do not establish atomicity.

## Evidence

`scripts/server-pc-queue-fixtures.mjs` executes the unchanged TypeScript Fastify,
authorization, claim and shared-queue implementations with generated synthetic
credentials and messages. Thirty-five comparative cases cover old unbound and
other-source claims, all four delivery evidence states, admin/peer/device gates,
expired and unrelated Bearers, rich input, known refusal, lost acknowledgement,
same-operation replay, ordered hashes, coercion, duplicate keys and both sides of
the body limit. The C# test reopens their actual private state and compares HTTP
pages, errors, native calls and journal hashes. No work chat/model is contacted.

Six Kestrel-to-production-NativeCodexSource/NativeQueues cases use a synthetic
Desktop coordinator. They hold its final write while revoking the actual paired
device, changing the native account source, closing queue admission, expiring the
phone access token or canceling the HTTP caller. They assert no prohibited write,
one successful write despite replay, original rich context and private upload
pin/byte preservation after two days. They establish assembled synthetic/native
module behavior, not a live Desktop, emulator or physical-phone acceptance.

The first red run contained 433 cases: five production failures (four extra-Bearer
authorization paths and duplicate-key parsing), plus one oracle mismatch where
its synthetic native queue incorrectly returned another chat ID. The latter was
corrected in the comparison seam, without changing product behavior. The second
run retained the duplicate rejection until the narrow PC parser option was added.
The expanded run passed 439 cases, zero skips, all legacy reverse readers and
280 command/280 branch receipts without redispatch. Private logs retain those
observations separately as `csharp-pc-before.log`, `csharp-pc-test.log` and
`csharp-pc-native-test.log`. Independent repeated static review found no remaining
actionable issue in this slice; the reviewer did not run tests or certify the
whole migration.

The aggregate gate retains all previous required names and now requires at least
439 passed C# cases, including all 35 PC wire and six native PC boundary cases.
Use the current terminal `csharp-pc-verify.log`, `csharp-pc-android.log`,
`csharp-pc-security.log`, `csharp-pc-smoke.log` and `csharp-pc-cutover.log` plus
source-bound receipts for final checkpoint verification. Full migration/native
acceptance and any production switch remain separate requirements.

Next: bounded storage diagnostics/maintenance and background retention, then
dictation/transcription, push/public relay, remaining diagnostics, portable tray
packaging, complete state/native/APK parity and the explicitly approved final
data-preserving switch. Do not interpret this slice as goal closure.
