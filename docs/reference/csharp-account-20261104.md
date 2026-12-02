# C# managed-account migration slice

Status: implemented infrastructure with synthetic acceptance. This does not
complete native adapter, HTTP route, whole-state, tray or migration acceptance.
The isolated API still uses DisconnectedSource and reports migration incomplete.
Existing servers, stopped Windows service, permanent device binding and current
Desktop process remain unchanged.

## Source and ownership

The compatibility reference is services/bff/codex/local-account.ts, rpc.ts and
history-adapter.ts, plus [the original incident](account-source-sync-20261101.md).
Only a local native proxy receives a LocalAccountAuthority. A remote shared-server
connection owns its account and cannot read this PC's managed credential through
the bridge. There is no generic RPC or credential HTTP endpoint.

LocalAccountSource fingerprints at most 256 KiB of the explicit managed file,
clears the temporary byte buffer, serializes native reads, and replaces only its
owned reader after a changed fingerprint. The file is not parsed for credentials.
The reader uses fixed auth/config methods, cannot load or command a thread, and
retries one changed-file snapshot before returning source_changed. Keyring-only
change detection is not newly established by this slice.

StdioTransportFactory audits the existing native CLI versions accepted by the
reference before starting app-server --listen stdio:// with analytics disabled.
It hides windows, disables shell execution, drains stderr without decoding or
logging it, and owns only that child. JSONL frames are bounded to 16 MiB and handle
split/adjacent frames, LF/CRLF, empty whitespace lines and truncated input. Existing
shared proxy handshakes retain their separately audited version allowlist.

NativeRpc synchronizes one local account snapshot per connection generation.
Unchanged fingerprints take a cheap path until one minute before token expiry.
Changed accounts and same-account re-login hand off validated native tokens via
the fixed native login method, followed by workspace confirmation. A lost login
acknowledgement stays unknown; no automatic replay occurs. Identity reads stay
on that same generation, include the selected workspace and recheck the managed
revision before publishing. Permanent phone authorization is independent.

Native refresh requests run outside the response reader so they cannot deadlock
other replies. Admission is bounded to 16 native requests per connection and 128
shared broadcast results. A matching broadcast shares one managed refresh across
local proxy clients. Completed results expire after ten seconds; an unfinished
refresh remains shared until completion or its 45-second owner deadline. A former
account cannot receive the newly selected account's token. Responses and errors
are generation-fenced; retired callbacks cannot write on a replacement transport.
Credential holders redact ToString and ordinary JSON serialization. Credentials
never enter Contracts, persistence, diagnostics or HTTP success/error bodies.

## Verification and review

server-test generates private synthetic fixtures using the actual unchanged TS
localChatgptCredential and ServerCodex.identity implementations: 17 credential
cases and seven identity cases. C# validates their exact results/error codes,
including missing plan, Unicode and account bounds, mismatched/expired/malformed
credentials, same-email workspaces, fallback identity and missing account modes.
The existing 280-command/280-fork bidirectional persistence bridge also remains
mandatory with zero redispatch. No actual user credential or transcript is a
fixture. Named C# checks are required by tests/server-migration.test.mjs, not only
an aggregate passing count.

Synthetic tests cover concurrent handoff, expiry, re-login, changed-file races,
native confirmation mismatch, lost acknowledgements, broadcast coalescing, reads
while refresh waits, old-account rejection, remote authority, retired generations,
cache saturation/expiry, reader reload/size limits, caller cancellation and safe
credential formatting. The account suite initially extended the total to 75.

Independent review found a sole-waiter cancellation race: no waiter remained to
clear the completed AccountSync task, so the next change could be skipped once.
Completion now owns clearing that slot. The dedicated abandoned-waiter regression
raised the total to 76. Removing only that cleanup reproduced its failure in
.local/csharp-account-cancel-red.log (75 passed, one failed); the fix was restored.
This is distinct from cancellation with a surviving waiter, which was already
covered and would not detect the defect.

A final disconnect probe also failed before correction: cancellation of the
managed reader during proxy loss escaped as TaskCanceledException and would map
to an internal HTTP error rather than a retryable source failure. The owned
synchronization now normalizes connection cancellation to codex_disconnected;
caller cancellation remains independent. The new required regression raises the
total to 77 (.local/csharp-account-disconnect-red.log preserves the original
failure). It does not authorize replaying a dispatched native login or turn.

Independent read-only re-review found no remaining actionable findings in this
account/retirement/host slice, including the final cancellation correction. Its
evidence is static review; executed checks remain separate in the local logs.

The expanded Node run also retained a repeat failure of the existing Android
label scanner (.local/csharp-account-verify-accepted.log). Its former wrapper
discarded the native details, so its exact cause is unknown. The wrapper now
retains rejected completed-scan output only under the owner-restricted ignored
scan directory. The Node runner admits four test workers and owned production
scans use two jobs, avoiding unbounded nested parallelism. Coverage inventories,
strict parsing, timeout budgets and positive/negative assertions are unchanged;
no scanner failure can become PASS. The tooling delta also received independent
read-only review. A passing bounded run is not proof of the earlier failure's
precise cause.

The first expanded run also exposed asynchronous retirement/host cleanup races
in existing tests (.local/csharp-account-lifecycle-red.log). RPC closure now has
one shared completion, and failed requests await retirement before returning.
ServerLifetime.StopAsync awaits its shared private-state cleanup. The
[ASP.NET test-host implementation](https://github.com/dotnet/aspnetcore/blob/v10.0.14/src/Mvc/Mvc.Testing/src/WebApplicationFactory.cs)
and the application entry point both own host shutdown; StopAsync is the awaited
boundary rather than relying on a second DI disposal call. A specific concurrent
stop/disposal regression retains immediate cleanup assertions. No assertion was
removed, softened or replaced with a cleanup delay/retry.

This evidence does not establish real Codex process stdio acceptance, IPC owner
routing, real account switching, quota/transcription HTTP integration or source
cache invalidation for the candidate. Those remain required before native adapter
parity and cutover can pass. No manifest feature/route is promoted from these
infrastructure checks alone.
