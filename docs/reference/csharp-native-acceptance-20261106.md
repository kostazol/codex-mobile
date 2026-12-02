# C# native acceptance harness

ADR067 retains the existing TypeScript Cloudflare Worker/D1/Firebase. The explicit
`ui --csharp-server --push-live-only` diagnostic exercises the real PC PushBridge,
signed HTTP client, retained relay, Google FCM and native background receipt/tap.
Only the event source is fixed synthetic data. Its private Google Play emulator,
single paired test device, source and state are isolated; no sender credential,
VM deployment or Worker update is needed. Normal synthetic profiles clamp the
live switch and relay setting off, independently of ambient environment values.

Owned C# host shutdown must exit0 without a signal before a feature receipt is
published. A failed/unknown/timed-out shutdown invalidates any result and removes
its feature receipt, while the remaining ADB cleanup still executes. Actual
child-process regressions cover pre-existing failure, failed EOF, signal, timeout
and clean idempotent EOF. This closes the independently reproduced P2; it does
not claim any later source tree's native/live results before they run.

The local `ui --csharp-server` option runs the existing APK journeys against the
actual ASP.NET application (`ServerApplication.Build`) and production Core,
authorization, file storage and journals. It uses a separate **test executable**,
`CodexMobile.AcceptanceHost`, on port8788 and runner-owned `.local/ui-bff-*` state.
It never changes production8787, tray8789, preview8792 or the phone binding.

Only the external Codex source is synthetic: a bounded private JSONL peer reuses
the established MockCodex dataset. This peer has no HTTP listener, authorization,
delivery journal or upload store. Node remains test tooling, absent from the
shipped Server/Bridge dependency graph and runtime package. This proves native
client compatibility with the actual C# API/Core, separately from production
native-adapter conformance and real Desktop-source acceptance. It does not prove
real model execution or a closed Desktop launch.

The legacy native assertions remain unchanged. Test-only dependency ports provide
the same controlled private-write failures and low-space/probe outages: selected
queue/upload writes encounter a real EISDIR at the owned marker; the space probe
records the original partial identity/bytes before returning low space or outage.
Successful reads/writes use the production file implementation. These fault
adapters are never enabled or included by the shipped executable.

Before creating a directory or peer, the test host rejects links and overlapping
protected paths. A sent frame that times out or fails parsing retires the owned
peer before another call can acquire its stream. Every checkpoint also carries
its request identity. `tests/csharp-acceptance.test.mjs` reproduces both review
findings and exercises real HTTP reads, queue edit, claim/send and durable journal.

The first native full diagnostic passed31 scenario classes, then caught the peer
replacing a public synthetic missing-file error with a generic error. The peer now
forwards only typed public HttpError messages; unexpected provider/filesystem
errors remain private. The exact missing-file HTTP assertion is also retained in
the acceptance test. This diagnostic is not a completed full-profile receipt.

The next native run passed that missing-file assertion and caught the fixture
normalizing UTF-8 text to application/octet-stream, so Android could not offer
the text reader. The fixture now delegates decoding, validation and MIME selection
to the actual production HistoricalMediaReader with only synthetic-owned roots.
The HTTP regression checks exact text/plain UTF-8 and bytes. External-reader
selection/grant/unique-export assertions and their deadlines remain unchanged.

The isolated attachments-only rerun passed the external reader, exact bytes,
read-only grants, fresh export identity and revocation assertions. The lazy
profile then caught a missing test-source diagnostics port. ReferenceSource now
exposes measured JSONL bytes, reads and elapsed time through ISourceDiagnostics;
IPC bytes remain zero because this peer has no native IPC channel. Grouped-history
counters come directly from the production LazyHistoryIndex. A real HTTP test
asserts closed outlines do not increment group reads and an explicit body does,
without rereading source pages. All four acceptance-host tests pass. Native lazy
and full four-profile acceptance subsequently passed at the frozen source28c443a2
checkpoint (`.local/csharp-native-gate-current.log`, archived through
`.local/csharp-current-checkpoint.json`). Later production-host/auth changes are
separate inputs; repeat final gates after the coherent handoff block, never borrow
that older checkpoint as final production acceptance.

The fresh701-case runtime aggregate exposed two test-orchestration issues. One
relay HTTP assertion crossed a real UTC minute (02:52:57.95 to02:53:00.58), so that
test now injects its existing Clock; the60/61 and next-window assertions remain.
The old110s process wrapper was shorter than the120s individual Fact boundaries
and killed active97–100s conformance tails after build/setup. Independent review
confirmed no shutdown hang in the observed TRX. The bounded aggregate now allows
180s, enclosing stage190s and parent440s; every per-case deadline, required case,
assertion, no-skip rule and zero process exit requirement is unchanged. A killed
runner with passing results is still a failure. Fresh green execution is required.

Run locally through the wrapper, sequentially:

```powershell
./scripts/mobile.ps1 ui --csharp-server
./scripts/mobile.ps1 ui --csharp-server --lazy-history-only
./scripts/mobile.ps1 ui --csharp-server --project-create-only
./scripts/mobile.ps1 ui --csharp-server --pending-confirmation-only
./scripts/mobile.ps1 server-native-check
```

Reports live in separate `artifacts/csharp-ui*` folders and name `serverRuntime:
dotnet`. The server-native gate requires all four existing profiles, matching
current source/baseline/app/test identities and current security. It cannot accept
old Node receipts. This scoped migration gate does not replace release performance,
live source/push acceptance, independent review or explicit production cutover.
The ordinary release gate and GitHub Actions boundaries stay unchanged.
