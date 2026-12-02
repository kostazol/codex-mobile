> Historical record through 2026-11-09. Some dated decisions were superseded. Use [current agent instructions](../AGENTS.md) and [domain guidance](agent-workflows.md) for present work.

# Validation policy — owner decision 2026-11-08

Use impact selection by default: `node scripts/mobile.mjs validation plan`, then
`validation run` during implementation. The checked matrix in
`contracts/test-impact.json` maps changed paths, dependencies/consumers and tests.
Inspect the plan; preserve every accepted test. Unknown/shared paths widen the
plan. Never run all history/queue/audio/UI profiles for a quota-only correction.
Broad `recheck server|apk|<feature>|all` is only for an explicit owner request.
`release-validate --full` retains the legacy full release workflow. Controlled
benchmarks run for relevant performance changes or an explicit all check.

Successful stages reuse immutable original evidence only with matching relevant
inputs and raw hashes. A failed forced recheck invalidates the previous admission.
Keep exact APK/test identities and C# inputs for C# native/live proof; never
relabel old global results. Run one validation/Gradle/UI pipeline at a time.

Execution schema 2 separates each worker's real inputs from report collectors and
final security. Save successful child raw outputs before collection; collector-only
repairs recollect those immutable bytes without rerunning C#/JVM/native/build.
An expired security receipt reruns security alone when functional inputs and both
APK identities match. Never convert older proofs or clear evidence to force reuse.
Use validation run --functional-only while iterating; it cannot admit delivery.
Freeze source, documentation and the source commit before the final normal run.

On an owner publication request, immediately record deliver begin --targets apk
(or apk,server when both are requested). Pass --requested-at with the actual owner
message timestamp when available. Preserve that request through retries. Report
request-to-ready separately from delivery command time. Server readiness requires
activation and endpoint readback, not only an uploaded APK. A prepare-fallback
clock has an unknown owner-request start; never present it as total waiting time.

Delivery of admitted bytes is separate: `deliver prepare` checks locally and
`deliver publish --confirm-owner-publication` delivers the frozen artifact,
without rebuilding or rerunning suites. A source-only fix creates no unrelated
APK version. New APK bytes require an increased versionCode before final checks.
Read [the commands and matrix rules](test-validation.md).

The owner explicitly lifted the publication hold on 2026-11-08 and authorized
publishing the completed fixes using the corrected delivery workflow. This
includes the current APK and the C# PC server update, preserving production state,
permanent pairing and the existing external relay. Complete required validation;
deliver admitted bytes without repeating builds or functional suites at publication.

# Agent instructions

The owner's2026-11-07 source-cleanup instruction retires `services/bff` from the
working tree. Production is C# only. Keep the exact Git test-oracle pin in
`contracts/legacy-reference.json`; `compileTooling()` prepares its ignored
`dist/legacy` output and private source cache. Do not restore a second maintained
PC implementation, silently fetch a reference, weaken its integrity checks or
remove accepted compatibility tests. Old migration owner paths remain historical
inventory IDs. Retained private rollback packages/state are separate from source
retirement and must not be deleted, published or activated by cleanup. Read
`docs/reference/legacy-source-retirement-20261107.md`.

Build an independent native Android client of the Codex session server.
All shipped UI is Kotlin/Compose in the APK. The 2026-11-04 user instruction selects
C#/.NET for the PC BFF server implementation. Read ADRs 065/067 and
`docs/csharp-server-migration.md`. The explicitly approved production cutover is
complete: C# Server runs on8787 under the thin Windows Bridge, with existing
`.local/bff` state and permanent phone keys. Read
`docs/reference/csharp-production-cutover-20261107.md` and the local
`.local/csharp-production-launch.json` descriptor for exact operational commands.
Protect this current C# deployment. The pre-cutover instructions below to preserve
the old8787 owner describe the completed parallel phase, not permission to start
the legacy Node runtime now. Keep that runtime only as the frozen rollback
reference; the old Windows service is stopped/Disabled. New replacement or startup
changes still need applicable user authorization and state-preserving handling.
The later approved2026-11-07 ingress update is deployed: the public router now
connects directly to the same C# process on LAN8787; PC controls remain on
loopback8787. Read ADR068 and `docs/reference/direct-mobile-ingress-20261107.md`.
The mobile PC Nginx hop and its Windows portproxy are removed. Keep explicit
interface/socket-peer admission and do not restore the historical proxy plan
as the current deployment. Shared proxies for other applications remain separate.
Never load, distribute or patch Desktop frontend bundles.

For hosting discovery, tariffs or deployment, start with `docs/hosting-inventory.md`.
Re-observe its account/project/resource IDs and current plans before changes. The
live Windows BFF, Cloudflare Worker/D1 and separately staged Google VM are distinct;
historical discussion or a successful VM smoke is not proof of a production move.

The user's explicit 2026-11-06 scope clarification keeps the Cloudflare Worker
on its existing TypeScript implementation, with the existing D1, Firebase,
public origin and tariffs. C# migration covers the PC BFF and thin Windows
Bridge, not replacement of that external service. Prove C# BFF compatibility with
its existing API; do not waive push behavior. Do not deploy to the Google VM,
reserve an IP, install relay/Nginx/renewal services, add firewall rules, introduce
containers or change plans for this migration. Prior VM/relay packages, transfer
tools and deployment notes are unselected investigation, not rollout tasks or
acceptance prerequisites. Preserve those artifacts; do not execute their plans.

For C# native acceptance use the existing `ui --csharp-server` journeys and
`server-native-check`, documented in reference/csharp-native-acceptance-20261106.md.
The test-only external synthetic source is not production native-adapter proof;
all public HTTP/auth/Core/storage runs in the actual C# app. Keep all four native
profile assertions and separate evidence. Never ship AcceptanceHost or its Node
reference peer, or substitute its receipts for real Desktop/push acceptance.

The server is a portable application core plus infrastructure and a thin ASP.NET
Core API host. Windows tray integration and future Linux service management are
hosts of that runtime, not alternative business implementations. Do not proxy
business logic back into Node to claim a C# migration. Tooling may remain Node.
Keep the C# candidate isolated on 8790 with separate state. Existing 8787 and tray
8789 remain untouched. Never mark the migration done from build/auth-only tests;
every legacy route, accepted feature and durable journal needs parity evidence.
`server-cutover-check` must fail while any required parity remains pending.

Production hosting mode is explicit local configuration, not migration approval.
Source-sensitive ASP.NET endpoints/groups must use `WithSourceFence()`. Its
metadata admits mutations' original source/device context in middleware after
HTTP authentication/authorization and before body binding/normalization. Keep
read-only GET/HEAD source capture after their existing closed-query validation.
Keep
the original native generation snapshot, post-body/filter and final writer
checks; never recapture a newer account after reading a held request body.
Preserve the intentional source-independent auth/Desktop/maintenance paths.
The published-route metadata and held-body positive/negative tests are mandatory.
Keep the default Preview guards and incomplete readiness. Test Production only
in owned synthetic state until the concrete handoff is approved. Match its exact
declared target, retain other state/port exclusions, no-links validation before
host logging and live lease refusal. Operational readiness cannot claim completed
migration. See reference/csharp-production-hosting-20261106.md.

During migration, complete coherent server features rather than making every
helper a separate delivery milestone. Run focused tests while implementing a
feature; repeat broader checks when changed dependencies or a concrete failure
justify them. Do not rerun Android, full dependency scanning or the entire legacy
corpus after each server-only edit. Preserve all accepted assertions and the full
aggregate/native/security gates for meaningful checkpoints and final cutover.
The complete legacy corpus contains mutable owned upload/relay/backup roots and
is one-use for a full C# aggregate. Regenerate it for another complete run; reuse
only known read-only vectors for focused cases, not a previously mutated corpus.
Test counts describe coverage, not completed features or delivery readiness.
Keep the migration scope at existing behavior and the agreed hosts; do not add a
new framework or product requirement as part of the port. Estimate remaining work
from current assembled code and the remaining feature/acceptance list, not from
historical checkpoint prose or the intentionally pending final cutover manifest.
Do not give working-day or calendar estimates without a measured basis.

Before changing behavior, read the relevant `openspec/specs/` capability, active
change, `contracts/`, and `docs/decisions.md`. Read `docs/handoff.md` for verification
status, not as a substitute for the owning sources. Repository prose is English.

For BFF service/startup/reconnect changes, read ADR 062 and
`docs/bff-service-plan.md`. Keep recovery and business logic platform-neutral;
isolate Windows hosting so future Linux/systemd support reuses the same runtime.
Package validation is not evidence of an installed service or actual profile
access. Preserve the service context and deployment evidence separately.

The later 2026-11-04 hosting decision selects a per-user Windows tray app instead
of continuing the Session-0 service rollout. Read ADR 063. The current working
BFF on port 8787 and .local/bff is the production reference. Develop and test the
tray candidate side by side, using a separate port, state, process and test binding.
Do not stop/restart/replace that server, change its proxy/phone binding/autostart,
or activate a production tray/service configuration until the user explicitly
confirms the final switch. Keep the already installed service stopped during this
parallel work. Do not close/restart the user's active Codex to test launching it.
Use docs/windows-tray.md and the desktop-* wrapper commands. Keep portable host
checks mandatory, include apps/desktop in source/security coverage and retain
host pipe-loss drain. Preview must not register login startup or follow linked
state paths. A source-ready parallel process is not native Windows UI acceptance
or authorization to change the production host. Closed-Desktop activation and
remote launch from the APK need their own implementation and acceptance.

The user's2026-11-06 instruction selects Bridge CLI for operational automation;
the tray UI is for the user. Use `desktop-cli status|start|stop|restart|quit` and
`desktop-cli codex status|start` for host checks, through the same supervisor and
allowlisted launcher. Do not make computer-use permission a prerequisite for
status/lifecycle/source tests. Keep GUI behavior intact; visual inspection is a
separate manual/user-requested step. Never close/restart real Codex for a launch
test; use synthetic peers. Keep CLI results structured, user-only control scoped
to the selected state, exact operation replay and all production-switch guards.

Established working behavior is a compatibility contract. Read
`contracts/feature-baseline.json` and `docs/feature-regressions.md` before a
transport migration, adapter rewrite, shared UI/state change or capability change.
Keep the existing positive user journeys working across every supported source
and input representation. Do not hide an action with editable/capability=false,
read-only, unsupported or N/A merely to finish a migration. An intentional loss
requires the user's explicit scope instruction, cited in the change; safer
handling of unknown context is not permission to disable known supported inputs.
Keep known-unsafe/in-flight negative cases beside positive text/image/file cases.

Before replacing an implementation, run the old working journeys against the new
production adapter's output, then exercise that serialized output in native state
and Compose. A mock that independently sets editable=true cannot prove the real
adapter exposes Edit. Preserve independent drafts, attachment payloads, queue
position and settings, not only button presence. Add a baseline feature/check for
each accepted new capability and each new transport/input representation. Keep
stable test entry points through refactors; do not remove/skip/weaken an accepted
assertion or change true to false to obtain green checks. Explain and review any
baseline change against the base commit, independently of implementation tests.

Use the wrapper's mandatory Node/JVM/UI feature receipts, not total test counts.
Full verify and CI also require the pinned security gate (ADR 056). Before APK
delivery, require current secret/history/SAST/dependency evidence bound to the
actual inspected APK; feature-check enforces it alongside the four native
profiles. A server-only --bff-only check is deliberately partial. Never turn an
unavailable scanner/advisory service, parser error or missing source coverage
into PASS. Keep exact reasoned expiring exceptions; do not exclude all tests,
config, moderate advisories or failed native parsing. Raw findings/source and
downloaded internal-use rules must stay out of logs, Git, APKs and CI artifacts.
Gitleaks also loads SOURCE/.gitleaksignore despite a different explicit flag.
Keep the owned current scan parent and exact-ref local history mirror. The real
fingerprint regression must first prove the provider suppresses both ordinary
current/history findings, then prove the gate detects those same values; a dummy
wildcard or flag-presence assertion cannot replace those controls.
Missing, skipped, todo or failed accepted checks fail verification. The full UI
gate uses the production shared queue; legacy queue runs are scoped diagnostics.
Run lazy-history, project-create and pending-confirmation locally.
`feature-check` requires matching APK/source/baseline receipts for all four.
Hosted GitHub Actions runs synthetic Node/JVM tests, lint, build and security
checks only. Keep device tests, performance measurements, production BFF
access and release signing material on the local acceptance path.
Before APK publication, require that aggregate gate for the exact candidate.
Before an adapter/API/capability rollout, also run its positive contract bridge
and affected native journeys; never borrow an older source tree's green receipt.
Run `verify --bff-only` separately from `android-test` when orchestrating checks;
never run two Gradle/UI runners concurrently. A test-only change needs its affected
native checks, not another product APK release or a production server restart.
For asynchronous UI/system actions, wait/assert the actual enabled control before
tapping and verify its external outcome. Capture bounded, token-free state before
Activity teardown on failure. A passing retry alone does not explain a failure;
do not remove assertions or extend delivery deadlines to hide synchronization bugs.

For message history, also read `docs/original-history-maintenance.md` and its
versioned reference note. The user's next objective is original history fidelity,
before customization. Keep shared-queue integration as a separate gated task.
The later 2026-10-31 instruction selects Desktop conversation hierarchy for
completed-turn and nested tool disclosure. Follow its source/evidence note in
`docs/reference/desktop-history-groups-20261031.md`; preserve native UI, downward
expansion, top-only pagination and the separately accepted composer/queue behavior.
The later lazy-history request moves completed-turn indexing to a PC adapter
wrapper. Advertised grouped history sends closed descriptors only; load each body
on explicit expansion and reuse it. Closed descriptors are intentional spans,
not missing pages: do not fetch their raw legacy events to join the top window.
Keep global earlier-turn paging at the top, and explicit continuation/retry at
the top of an opened group. See docs/reference/lazy-history-groups-20261031.md.
The later active-session request extends lazy action outlines to live work.
Read docs/reference/active-history-groups-20261031.md and ADR 035. Preserve ordinary
commentary, independent pending input and the compact live progress footer; do not
send hidden bodies through activity polling. Keep old grouped views compatible.
The later 23:03 Desktop comparison removes noisy outcome rows from active work.
Read docs/reference/active-history-outcomes-20261031.md and ADR 041. Ordinary
failed/unknown tools join the same lazy type-based runs; keep singletons lazy too.
Retain exact failures/exit codes in explicit details, pending input/media/child
boundaries, and all existing actions. This supersedes the active failed-tool
standalone exception in ADR 035, not the completed legacy hierarchy.

The 2026-11-01 loading correction keeps routine history/catalog observation
visually silent. Only an absent initial reading window gets a floating circular
indicator; a saved or empty response must not flash on subsequent polls. Keep
explicit top/group paging, real errors and the separate agent progress footer.
Read ADR 048 and reference/quiet-history-loading-20261101.md; preserve the named
quiet-refresh layout/state journeys in the feature baseline.
Lazy groups use a fixed disclosure-arrow loading slot, including the initial
effect-admission frame. No transient Retry row or loading strip; retain cached
bodies and actual retry/paging actions. Fade new keyed rows without animating
placement or shifting their header anchor.
The later 2026-11-01 retry correction supersedes per-section/top error placement:
current observation failures share one bottom recovery surface. Deduplicate equal
causes, count distinct ones, clear successful sources, and retry the failed reads
without replaying commands or fetching closed bodies. Keep top/group loading,
explicit operation review/recording recovery, drafts and queue actions. Read ADR
049 and reference/conversation-read-recovery-20261101.md. Preserve the existing
paging test entry points while asserting the newly requested bottom retry.

The later2026-11-07 correction selects automatic foreground read recovery (ADR069).
Do not restore the three-failure stop for temporary transport/HTTP outages. Keep
capped backoff, quiet retained windows and GET-only pooled-connection recovery;
never enable command transport replay. Preserve real-socket truncated-body and
POST no-replay tests, TLS disconnect versus certificate/hostname negative
controls, lifecycle ownership and the mounted no-tap recovery journey. A visible
Retry is an optional manual action during temporary outages, not a required step.

For composer/queue work, also read `docs/original-composer-maintenance.md`,
`docs/reference/chatgpt-android.json` and `docs/reference/composer-state-matrix.md`.
The user's preferred workflow is verified APK -> decompile/trace the original
Remote/Codex components and action handlers -> reconstruct behavior in native
Compose -> behavioral tests/prototype -> supplementary visual comparison. Record
exact version/class/resource/action references and distinguish confirmed code
paths from decompiler guesses or feature-gated alternatives. Do not design from
screenshots alone. Keep extracted upstream code/assets outside the shipped app.
Observe the original runtime where available to resolve uncertain transitions
and compare matching states before claiming visual parity. Candidate-only UI
tests, a signed APK, Desktop source or the sibling PWA cannot prove equivalence.
Keep unknown states visible; never silently promote a candidate into the baseline.

This is a continuing product invariant, not a one-off redesign. For every change
to the bottom chat block (including shared styling, IME, queue, voice and model
state), follow the update loop and release gate in that procedure. A newer APK,
server rollout or user-supplied original screenshot reopens the affected rows.
Do not ship another composer redesign based only on candidate tests. Preserve
the last accepted reference and record the original/candidate evidence separately.
Missing evidence blocks a fidelity acceptance; it must not be converted to PASS.

- Reproduce a bug with a failing behavioral check before fixing it.
- Update implementation, contracts, tests and documentation together. Never weaken
  assertions, TLS, authentication or ownership protections to obtain green checks.
- Keep reference repositories, running Desktop, reverse proxies and VPN untouched.
  Reading a session must never start/resume it, acquire a writer or mark it read.
- Pairing authorizes this PC BFF independently of the Codex account, per the user's
  2026-10-29 instruction. Preserve existing credentials and stable host scopes
  across source changes. Invalidate source caches/pending replies and pause saved
  queue rows; never revoke devices or block startup merely for an account mismatch.
  Pairing is permanent until the phone key or server state is deliberately removed.
  Never expire or rotate the stored device refresh credential. Keep short-lived
  access tokens, explicit revoke, one-use enrollment and TLS. Failed refresh,
  generic HTTP 401, network errors and upgrades must not erase the phone key.
  For native account/auth changes, read ADR 047 and
  docs/reference/account-source-sync-20261101.md. Test the native credential cache,
  same-email workspace identity and actual cloud quota/transcription/execution;
  changing a mock epoch or reading local history is insufficient. Keep the local
  native auth bridge separate from remote shared-server authority and never replay
  an uncertain message while synchronizing credentials.
- Do not send test prompts into existing work chats. Use a dedicated test session
  for explicitly authorized future command tests.
- Always use `gpt-6-luna` with reasoning effort `low` for short live test replies
  and smoke tests. The user authorized this test-model policy on 2026-10-29;
  do not ask again for the same model within the authorized test scope. Verify
  the live catalog before sending. If unavailable, report the blocked live check
  and continue independent checks; never silently substitute GPT-6.1 Luna,
  Astra or another model. This policy does not change models in work chats.
- Keep private data, transcripts, extracted bundles, credentials and signing keys
  out of Git, fixtures, screenshots and CI artifacts. Use synthetic fixtures.
- Inspect Git author/committer identity before the first commit. Use a neutral
  project identity or explicitly approved noreply address; never inherit a
  workplace email silently. Configure only this repository, not global Git.
- Use the pinned local OpenSpec CLI (`node node_modules/@fission-ai/openspec/bin/openspec.js --help`); verify its actual
  commands. Never change global agent instructions or global OpenSpec config.
- Use `scripts/mobile.ps1` or `scripts/mobile.sh` for bootstrap, doctor, reference, verify,
  BFF, APK and UI operations. A new required tool must update both bootstrap and
  `docs/tooling.md` plus the integrity/version lock.
- Distinguish unit/mock, real BFF HTTP, live Codex, emulator and physical-device
  evidence. A successful build, JVM test or web preview is not an Android UI test.
- Record measurements with environment and provenance. Do not claim a feature
  works because source exists, because a test was skipped, or because CI is queued.
- Do not install drivers, modify virtualization, system PATH, shell profiles or
  existing services. Report the exact missing prerequisite and finish other work.
- Before handoff, run the relevant checks and leave a short `docs/handoff.md` with
  results, known limits, exact continuation commands and the next small change.

The user's latest 2026-10-30 instruction authorizes the original local-peer path
for the already-running, ordinarily launched Desktop. Production DesktopCodex
discovers its session coordinator internally and uses bounded native IPC commands.
Never require a special launcher, restart Desktop, navigate its window, or show a
Desktop-binding footer. This supersedes ADR 019's blanket owner-discovery ban.
History/background reads remain read-only. Unloaded sessions retain the direct
ServerCodex fallback; a writer conflict must fail without lease takeover. Do not
claim live cross-process sharing for a fallback session without testing it.
See ADR 020 and docs/existing-desktop-queue.md for the audited protocol and limits.

Recorded dictation uses native AudioRecord and
a dedicated authenticated PC transcription operation. Stop inserts editable text;
only the original-style explicit recording Send arrow requests normal send/queue
after successful transcription. Errors, retries, questions and queued-text edits
must not inherit that send intent. See ADR 017 and the active reference change.
For question voice changes, also retain ADR 064 and the 2026-11-04 review note.
Test actual Stop touches and a repeated touch at the same screen coordinate,
not only the checkmark's semantics callback. Stop's former hit area must not
become Send/Skip. Skip admission precedes cancellation/close; a refused callback
must preserve the form and audio. Keep correction, another recording, selected
choice, zero implicit answer/dismissal and the original explicit Skip/answer paths.
New queue writes use the native server queue, with no independent Mobile dispatcher.
Preserve old local rows for explicit recovery; never silently migrate/replay them.
DesktopCodex extends the narrowly audited RealCodex follower operations, while
Desktop remains responsible for enqueueing, its live queue cache and dispatch.
Read docs/reference/codex-web-local-integration-20261030.md for the reference PWA.
Do not send native queue writes through a different server for an active Desktop
session: shared persisted rows alone do not update its loaded queue cache.
The original pending coordinator uses full-state admission without atomic CAS.
The user's 2026-10-30 queue comparison explicitly prefers a connected queue joined
to the editor over Android's floating pills. Preserve that scoped exception and
formatted message preview; see docs/reference/connected-queue-20261030.md. Native
image context needs both display bytes (src data URL) and model path (localPath).
The later goal request extends this connected tray to goal state/actions. Read
docs/reference/goal-controls-20261030.md and ADR 023. Goal support is independent
of queue support: the audited ordinary Desktop protocol lacks goal mutation
handlers. Keep that capability gate until an authenticated forwarding path passes
live checks without restart/navigation/takeover. Never replace a goal action with
an agent text prompt or claim Desktop parity from direct-server or synthetic tests.
The 2026-11-01 request adds explicit goal creation through chat options. Read
docs/reference/goal-creation-20261101.md and ADR 042. Preserve canCreate as an
additive flag, empty-goal revision checks and the full create/control native
journey over production adapter pages. Never treat creation as an edit of an
existing goal or change the ordinary message draft/queue to implement it.
The later 2026-11-01 correction supersedes that placement/form: Plus → Goal and
Edit goal use the same mounted message editor with explicit goal intent. Read
docs/reference/goal-composer-mode-20261101.md and ADR 043. Keep independent drafts,
attachments/settings, replacement consent, receipt recovery and the compact
status/pause/play row. Details contain edit/delete, with refresh only for errors.
The user explicitly relocates these controls; preserve their behavioral test
entry points and full supported actions at the new locations. Do not present a
visible state icon as a working ordinary-Desktop command before transport proof.
The following 2026-11-01 correction orders Attach files → Goal → Plugins. Use
paired English/Russian Android resources for app-owned labels and descriptions;
inherit the system language with English fallback. Never force a locale or
translate source messages/model/plugin content or controller sentinel values.
Owned presentation includes conditional/variable labels, code-copy actions and
TalkBack state/content descriptions across Unicode letters, not only Latin.
Keep the pinned AST mutation/coverage gate
and native language journeys; scanner errors or omitted Kotlin inputs must fail.
Review helper-return labels explicitly because local-flow analysis is bounded.
Preserve native RU/EN/fallback checks and the resource/format/literal gate; read
ADR 044 and reference/system-locale-goal-followup-20261101.md. The exact blocked
Desktop-owned goal remains a transport limitation until authenticated forwarding
passes; retain PC continuation guidance without presenting a fake Resume command.
For further goal-resume work, read docs/reference/goal-resume-api-audit-20261101.md.
The native goal API exists; the confirmed conflict is between server instances,
not between all client connections. Retain raw error evidence in scoped probes.
The user's later 2026-11-01 decision defers the goal-resume fork fallback. Keep
that evidence as research only; do not add a goal fork button, route or automatic
replacement unless the user explicitly reopens this decision. Show localized
guidance to open Codex Desktop on the PC and resume/change the goal there, naming
the current implementation limitation. Supported server goal actions stay intact.
Recheck this audit after a Desktop/App Server update, a local-peer/API change,
or when next changing goal transport. Begin with version/source/schema reads;
mutating probes belong only in dedicated synthetic chats. Record new provenance
before lifting the gate. This deferral does not cancel independent chat branching.
Verify actual unique image/file delivery as well as queue presence.
Use fresh reads, bounded state, per-chat serialization and durable recovery, and
retain the documented final cross-client race rather than claiming atomicity.
Do not claim Desktop integration from two raw clients or mock UI tests. Native
queue mutations have no atomic revision condition; document that remaining race.
For delivery recovery read ADR 040 and docs/reference/queue-recovery-progress-20261031.md.
Active history may grow: verify the new prefix against an ordered immutable item
boundary, not a hash of mutable tool output. Keep pre-dispatch verification separate
from a dispatched write; only the latter can create uncertain-delivery quarantine.
Never replay a command merely because its acknowledgement was lost. An exact,
source-scoped receipt must settle both the saved claim and its command journal.
Read docs/shared-queue-audit.md before a transport cutover. Preparing a candidate
does not authorize interrupting/restarting the running Desktop. Preserve pairings.
The special Desktop launcher remains experimental and is not needed for this
release. Ordinary Desktop already running plus the BFF is the tested path. Reopen,
host reboot and future Desktop-version compatibility require separate evidence;
never restart the user's active Desktop just to produce it. Repeat IPC/schema,
both-direction queue, concurrent claim, rich input, idle/active send and reconnect
checks after upstream changes. Candidate APK tests are not original UI parity.
Approvals, push and passkeys remain separate changes. Capability flags must
accurately expose unsupported behavior.
The 2026-10-31 missing-input fix adds only described empty-form MCP tool
confirmations through the existing native question contract. Read ADR 034 and
docs/reference/pending-mcp-confirmations-20261031.md before changing pending input.
Keep live confirmations independent of transcript persistence, exact fresh-owner
dispatch, one-time consent and durable replay checks. Never auto-approve a work
request, send consent as chat text or expose raw tool arguments. Generic approvals
and verification/auth/field forms remain unsupported by this narrow path.
