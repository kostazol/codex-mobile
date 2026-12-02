# Independent project review — 2026-11-01

Reviewed local commit **4685413** and GitHub main **81c1067**. The remote repository
is private. Seven local commits are ahead of the inspected main. This records the
audit state at that revision; see [the remediation ledger](review-remediation-20261101.md)
for subsequent fixes. At review time no application, server, deployment, GitHub setting,
credential, work chat or physical device was changed.

The Kotlin/Compose + authenticated PC BFF design is suitable for this product.
The main weaknesses are operation-journal failure semantics, authentication rate
isolation behind a proxy, debug distribution, and growing coordination complexity.
A complete rewrite would introduce unnecessary compatibility risk.

## Findings, ordered by remediation priority

Priorities describe action order: P1 is a correctness issue to fix first; P2 is
important hardening, reliability or maintainability work; P3 is planned upkeep.
They are not CVSS scores or claims that every item is remotely exploitable.

### R01 — P1: a failed journal write changes delivery semantics

**Confirmed by two isolated fault probes.**
[`CommandJournal.execute`](../../services/bff/composer.ts#L30) modifies in-memory
rows before saving. A failed initial reservation leaves an uncertain row in
memory even though dispatch never started. Retrying the same operation returns
that row without retrying persistence or dispatching. Conversely, completion
changes the row to accepted before saving; a generic save failure is swallowed
by the dispatch catch, and the caller can receive accepted while the disk still
contains uncertain.

The probes deliberately made `operations.json.tmp` an owned directory, inducing
EISDIR without filling a real disk. Results:

| Fault | Observed result | Actual dispatch count |
| --- | --- | --- |
| Reservation save fails; obstruction removed; same instance retries | uncertain | 0 |
| Completion save fails after work; journal reopens | caller got accepted; reopened journal returns uncertain | 1 |

No duplicate execution occurred in these probes. They establish inconsistent
durability and a stuck pre-dispatch case, not automatic replay or data theft.
Existing lost-owner-acknowledgement tests cover a different failure boundary.
The upload store already has a persistence-failure regression test; the command
journal needs equivalent coverage.

**Remediation:** distinguish prepared/persisted/dispatched/settled transitions;
do not publish an in-memory-only receipt. Roll back a failed pre-dispatch
reservation or explicitly retry its persistence. A post-dispatch persistence
failure must remain recoverable using the same operation ID, never redispatch
automatically. Add crash/reopen and ENOSPC/EISDIR tests at every save boundary.
Evaluate a transactional journal or a small, fault-tested atomic-store abstraction
with platform-appropriate flushes; an atomic rename alone is not a transaction
between memory, files and the upstream side effect.

### R02 — P2: anonymous login attempts consume the phone's proxy-wide budget

**Confirmed by isolated BFF HTTP injection.**
[`server.ts:36`](../../services/bff/server.ts#L36) disables proxy trust;
[`server.ts:121`](../../services/bff/server.ts#L121) rates pair and refresh by
`login:${request.ip}` before validating a credential. With the supplied nginx
deployment, clients share the proxy's immediate peer address. Nine invalid
refreshes after one legitimate pair exhausted the ten-request bucket: the next
valid refresh returned HTTP 429. An anonymous caller sharing the ingress can
therefore impede legitimate pairing/refresh by renewing that small shared budget.
Existing valid access tokens are not revoked by this condition.

**Remediation:** retain a bounded global abuse budget but isolate legitimate
devices and trusted ingress peers. If forwarded addresses are used, configure an
explicit proxy IP/CIDR allowlist and validate the immediate socket peer; never
enable unrestricted trust or trust arbitrary X-Forwarded-For values. Keep PC admin
authorization tied to the actual local connection and admin credential. Test two
clients behind one proxy, forged forwarding headers, direct origin requests,
invalid-token floods, and a valid refresh throughout the flood.
[Fastify proxy guidance](https://fastify.dev/docs/latest/Reference/Server/#trustproxy).

### R03 — P2: the distributed application remains debuggable

**Verified in compiled APK manifests**, including published 0.11.27 and local
0.11.30: `android:debuggable=true`. The published 0.11.27 asset matches local
SHA-256 `fa250d8a626af28e789f948fcb9df0faa45dec2a6177968c6c42f95773f2ad45`.
[`build.gradle.kts:42`](../../apps/android/app/build.gradle.kts#L42) ships a debug
application variant; release optimization is disabled too.

This increases risk when an attacker has a debugging foothold and does not by
itself establish an unauthenticated network exploit. Android recommends disabling
debugging for shipped applications.
[Android debuggable guidance](https://developer.android.com/privacy-and-security/risks/android-debuggable).

**Remediation:** create a non-debuggable distribution variant and test that exact
artifact. Preserve the installed `dev.codex.mobile.debug` application ID and
signing continuity during migration. Simply selecting the current release variant
would use `dev.codex.mobile`, creating a separate installation and losing access
to the original app sandbox. Do not require uninstalling or silently replacing
the key. Verify signed in-place upgrade, pairing, encrypted drafts/queue, push,
file grants, voice and process restoration before distribution.

The known debug keystore password in Gradle is not a leaked private signing key.
The key file is ignored and was not found in Git history. Secure, recoverable
signing-key custody remains necessary for future updates.

### R04 — P2: large-file verification blocks all attachment-store operations

**Confirmed from locking/data flow, not a large-disk benchmark.**
[`AttachmentStore.complete`](../../services/bff/composer.ts#L277) holds the single
store-wide serialize gate while streaming and hashing the entire uploaded file.
Append, resolve, cancel and metadata operations use that same gate. Verifying a
large file therefore delays unrelated transfers and attachment-backed sends.

**Remediation:** use per-transfer coordination for I/O, retaining a short metadata
commit lock. Validate file identity/length/revision again before commit so moving
the hash outside the global gate cannot introduce a changed-file race. Test a
deliberately delayed large-file verifier while another file uploads, cancels and
resolves. Retain streaming, exact-byte hashing, resume offsets and arbitrary file
sizes; reinstating the removed 2 MiB upload limit is not the solution.

### R05 — P2: storage has a hard stop without a safe maintenance path

[`CommandJournal`](../../services/bff/composer.ts#L36) permanently refuses new
operations at 10,000 rows. No compaction/archive path is present. Each save also
rewrites the complete JSON journal. Retained attachments intentionally bypass
expiry in [`composer.ts:196`](../../services/bff/composer.ts#L196), and chunked
uploads have no aggregate disk reservation budget.

Failing closed protects against duplicates and retaining referenced attachments
protects history; both are correct safety choices. The operational gap is how a
long-running installation avoids the hard stop and unbounded retained disk use.

**Remediation:** expose journal/disk capacity, reserve free disk space, provide
explicit safe archival and source-aware orphan reconciliation. Preserve durable
idempotency tombstones and unresolved commands; do not delete receipts on a blind
TTL, clear an unknown delivery, or remove files referenced by history/queue. Add
capacity and maintenance/restart tests without reducing upload functionality.

### R06 — P2: security scanning is not an enforced delivery check

GitHub API responses explicitly report Secret Scanning disabled (404), Dependabot
Alerts disabled (403), and Code Scanning not enabled (403). Branch protection and
ruleset endpoints require an account-plan upgrade for this private repository.
No such settings were changed. The checked-in workflow pins action SHAs and uses
read-only repository permissions, but contains no secret, SAST or dependency audit
gate. Existing named functional gates are valuable and cover another concern.

**Remediation:** add pinned, local/CI secret scans and dependency/SAST checks even
if hosted features are unavailable. Scan history as well as changed files; narrowly
document the two known scanner matches below instead of excluding all tests or
all configuration. Make high-confidence new findings fail delivery. Enable hosted
features/protection when account capabilities allow it; no public-repository
conversion is necessary for the proposed local checks.

### R07 — P2: state and job orchestration are too concentrated

[`MobileController`](../../apps/android/app/src/main/java/dev/codex/mobile/MobileController.kt#L89)
has 2,142 nonempty lines. It owns authorization, persistence, navigation, separate
pollers, history, media, queue, goals, questions, dictation and many generations
and Jobs. UI components receive the concrete controller. `MobileViewModel` also
constructs platform/data dependencies in MainActivity's source file. UDF and
lifecycle-aware collection already work; the problem is change isolation and the
number of coordinated state transitions, not Compose or single-activity design.

**Remediation:** extract Auth/Session, History, Queue, Attachments and Dictation
repositories/coordinators incrementally behind the existing public behavior.
Represent mutually exclusive operation states explicitly, and give each feature
an owner for cancellation/generation rules. Use narrow UI actions/state contracts
and injected dispatchers. Plain ViewModel plus an application composition root is
an appropriate eventual boundary; Hilt and many Gradle modules are not prerequisites.
Keep the existing controller as a facade until characterization tests prove each
extraction. Profile before assuming that splitting StateFlow alone improves FPS.
[Android architecture](https://developer.android.com/topic/architecture/recommendations),
[coroutine guidance](https://developer.android.com/kotlin/coroutines/coroutines-best-practices).

### R08 — P2: performance acceptance does not exercise an optimized release

The checked-in release build sets `isMinifyEnabled=false`; there is no app-owned
Baseline Profile or Macrobenchmark module. The UI runner uses one `am start -W`
debug-emulator sample with a 3,000 ms threshold. The latest inspected GitHub main
run passed functional journeys but failed that threshold at **3,300 ms**. This is
not the historical billing failure and is not proof of a specific code regression.
[Inspected run](https://github.com/example-owner/codex-mobile/actions/runs/41268912111).

**Remediation:** add repeatable release-like Macrobenchmark startup/scrolling
measurements, then enable R8/resource shrinking with reviewed keep rules and an
app Baseline Profile. Check actual ARM device/API/font-scale behavior in a later
authorized acceptance pass. Retain existing functional and timing gates while
collecting evidence; do not increase deadlines or remove assertions to turn the
current red remote receipt green. Local x86 results cannot stand in for ARM data.
[R8 guidance](https://developer.android.com/topic/performance/app-optimization/enable-app-optimization),
[Baseline Profiles](https://developer.android.com/topic/performance/baselineprofiles/overview).

### R09 — P2: localization tests miss dynamically chosen app-owned labels

[`ChatRecordedDictation.kt:77`](../../apps/android/app/src/main/java/dev/codex/mobile/ChatRecordedDictation.kt#L77)
still contains English recording/transcription status and error-action labels,
including Discard recording and Retry transcription. The native label gate in
[`android-localization.test.mjs`](../../tests/android-localization.test.mjs#L34)
detects direct `Text("literal")` calls, but misses `Text(label)` and
`Text(if (...) "literal" ...)`. Thus green catalog/literal checks do not prove the
requested full system-language adaptation.

**Remediation:** move these app-owned labels, accessibility descriptions and
presentation errors to paired resources. Keep protocol sentinel values and source
messages unchanged. Add RU/EN/fallback native journeys for recording, transcribing,
recoverable failure and transcript insertion, not only the add menu. Prefer
structured error codes for localized presentation over scattered English text
comparisons. Also resolve plural candidates and add explicit Android 12+ extraction
rules; current noBackup/cache placement prevents claiming an observed backup leak.

### R10 — P3: two npm dependencies match moderate advisories

Fresh `npm audit --json` reports **two affected packages**, no high/critical
matches: `ajv@8.17.1` and `stream-json@1.9.1`. `npm ls` confirms Ajv is also used by
Fastify's compiler/stringifier, despite its direct devDependency declaration.

- Ajv's advisory requires `$data`-based validation. No project configuration
  enables it. The fixed version starts at 8.18.0; npm suggests 8.20.0.
  [GHSA-2g4f-4pwh-qvx6](https://github.com/advisories/GHSA-2g4f-4pwh-qvx6).
- The stream-json advisories concern filters, JSONC or Assembler. The project uses
  the raw tokenizer with a custom bounded projection, null-prototype objects and
  rejected prototype keys in `services/bff/codex/stream.ts`. Those advisory paths
  were not found in production calls. npm suggests 3.8.0, a major upgrade requiring
  API/stream/backpressure/IPC-budget tests.
  [Maintainer's Assembler advisory](https://github.com/uhop/stream-json/security/advisories/GHSA-mjw6-4jj6-33hc).

These are confirmed version/database matches, not reproduced exploits in this
application. Update through reviewed compatibility changes; do not run an automatic
major `audit fix`. Querying OSV with **165 resolved releaseRuntimeClasspath Maven
coordinates** returned no known matches on the review date. Database coverage is
not a proof that dependencies are vulnerability-free.

## Secrets and security boundaries

Gitleaks 8.30.1 scanned all 119 local commits, approximately 4.72 MB of diffs,
using 100% redaction. All 40 advertised remote branch/tag refs resolve to commits
covered by those local refs. The scanner found exactly two matches:

| Match | Classification |
| --- | --- |
| `config/push-public.json:6`, gcp-api-key | Firebase client API key, public by design; not a service-account private key or OpenAI credential |
| Historical `tests/shared-transport.test.ts:26`, generic-api-key | Synthetic WebSocket handshake Sec-WebSocket-Key; not an application authentication credential |

No confirmed private signing key, service-account key, OpenAI credential or device
refresh credential was found in this reachable tracked history. A supplementary
history-filename check found no tracked keystore, PEM/private-key or runtime .env
files. Firebase key API restrictions must still be checked in the owning Google
Cloud account; that console configuration was not inspected. Do not assume that
public-by-design means permission to enable paid non-Firebase APIs on the key.
[Firebase's key guidance](https://firebase.google.com/docs/projects/api-keys).

Several important controls are already present and should be retained:

- Android Keystore AES-GCM, AtomicFile, bounded private state in noBackupFilesDir,
  no disk HTTP cache, and no broad storage permission.
- HTTPS-only normal server origins, default system TLS validation, no redirects
  carrying bearer credentials, bounded responses and cancellable HTTP calls.
- SAF-selected uploads; a non-exported FileProvider with read-only, short-lived
  grants; local media provenance, path/realpath/symlink and byte/dimension checks.
- Loopback BFF, private Windows ACL setup, separate PC admin credential, hashed
  high-entropy device credentials, revocation and guarded source changes.
- Durable operation IDs in normal paths, no blind replay of unknown writes,
  explicit queue/approval actions and independent ordinary-message/goal drafts.
- Signed, replay-checked relay envelopes and encrypted notification payloads;
  immutable PendingIntents and private notification visibility.
- Lazy history descriptors, bounded caches/concurrency, lifecycle-aware UI state,
  real Compose journeys and adapter-produced compatibility fixtures.
- Pinned tools, npm lockfile, Gradle dependency checksums, pinned CI action SHAs
  and read-only CI repository permissions.

The PC adapter's upstream local IPC remains a compatibility boundary. Existing
read-only/owner/protocol guards and the deferred Desktop-goal limitation are
intentional constraints, not reasons to bypass ownership or introduce a fork.

## Safe implementation order and acceptance

1. Fix R01 and R02 with named failing tests first. Include pre/post-dispatch disk
   faults, reopen, exact receipts, two proxy clients and spoofed headers.
2. Establish R03 distribution continuity and R06 scanning. Test the exact signed
   non-debuggable artifact; preserve application ID, key and encrypted state.
3. Address R04/R05 with per-transfer concurrency and safe durable maintenance.
   Introduce failure injection for slow hashing, disk pressure and journal capacity.
4. Extract one repository/coordinator at a time for R07. Keep public contracts,
   supported capabilities, queue Edit/save/reorder/remove, attachments, questions,
   goals, forks, lazy groups, voice and independent drafts as compatibility gates.
5. Resolve R09 and R10 in focused changes, then optimize R08 from measurements.
   Do not combine a major dependency migration with a state-machine rewrite.

Keep the named feature baseline additive. Require production adapter projection,
native state and native UI evidence for affected journeys. After source changes,
rerun Node/OpenSpec, JVM/lint and all four matching-source UI profiles. Signed
upgrade and process death are essential for release/journal/storage work. Add
sanitized correlation IDs, error codes and timing/count metrics for diagnosis;
never log tokens, raw tool arguments, private messages or audio.

## Evidence and limits

Ignored local evidence is in `.local/review-20261101/`: redacted Gitleaks JSON/log,
npm audit JSON, Maven graph/OSV JSON, GitHub responses/ref list/CI log, and
`probes.mjs`/`probe-results.json`. The probe uses owned temporary directories,
synthetic MockCodex and Fastify app.inject; it does not connect to the running BFF.
Gitleaks's official archive SHA-256 was verified as
`d29144deff3a68aa93ced33dddf84b7fdc26070add4aa0f4513094c8332afc4e`.

The existing matching-source receipts were checked again with
`scripts/mobile.ps1 feature-check`: all four UI profiles remain accepted for APK
0.11.30 SHA-256 `23b942e102200b97b72c8ce2ab5aae4bd3b038e45b1e3fca40cb06a9aadaa47c`,
feature source `c46f742c1644e62bc903906d63346aa039bf5fb11084c2cfca947d5458691989`.
The prior completed source checks contain 379 Node cases, 235 JVM cases with no
failures/skips, and lint with 0 errors/22 warnings. They were not rerun unchanged
for this documentation-only audit and do not cover the newly discovered faults.
The release Maven dependency task and the isolated probes were run during this
review. Remote main's failed cold-start receipt is reported independently above.

This is source/history/build-metadata review plus bounded synthetic validation,
not a complete penetration test or MASVS certification. Ignored live credentials,
unreachable/deleted Git objects, GitHub account-level history, Google Cloud IAM/key
restrictions, deployed proxy/relay configuration, every old release binary and
physical-device attack scenarios were not exhaustively audited. No production
exploit, token rotation, service restart, APK install, push or publication occurred.

Primary research used Android architecture/security/coroutines/R8/Baseline Profile
guidance linked above, [Android security best practices](https://developer.android.com/privacy-and-security/security-best-practices)
and [OWASP MASVS](https://mas.owasp.org/MASVS/). Recommendations are adapted to this
native companion's ownership, permanent pairing and compatibility requirements.
