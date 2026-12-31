# Architecture decisions

## ADR 087 — Follow the paired PC's history when the Codex login changes

The phone pairs with a computer. Changing the Codex subscription on that
computer should leave local conversations accessible. The indexed feed in
0.11.134 applied a creator-account filter to the native listing and could
hide even running chats. This revises the visibility rule in ADR 084.

For an identified sign-in, request the interactive history available to the
configured local App Server with `currentAccountOnly=false`. Use that scope
for the index, direct reads, project folders, search, exact lookups and both
archive membership checks. Managed account-following profiles with a verified
Codex home explicitly request every provider for browsing, including while a
qualified accountless `codex-lb` route is active. Dedicated provider-only
profiles and unidentified accounts retain restricted listing. Provider-specific
command checks and archive membership keep their operation scope.

The source epoch still changes on sign-in. Discard old observations and
cursors, then verify the new listing. Never merge saved catalogs across
profiles. Project assignments, command ownership, pending operations,
account limits and saved model preferences retain their existing checks.

## ADR 086 — Keep catalog progress and recovery scoped to the read

The Bridge issues a new cursor timestamp even for an unchanged indexed
generation. Comparing that cursor alone caused background refresh to
replay pages and move deep folders back to the fifth continuation. Reuse
the current indexed head revision for ordinary browsing. Keep the existing
five-page automatic refresh budget. An explicit continuation can skip
overlapping retained rows or rebuild the requested depth once after expiry.
Always follow the new cursor chain when a generation or search changes.

Carry the catalog failure from the saved PC to the feed, project list and
search. Treat network failure, server load and authorization separately.
An unrelated transcript failure no longer determines the catalog banner.
Only explicit project IDs qualify labels for local search, consistent with
the PC catalog. Name the searched scope on a confirmed empty result.

After a failed scan the next synchronization must rebuild the full catalog.
Coalesce routine metadata events during the 30-second retry delay. Preserve
immediate membership invalidation, overflow recovery and source changes.

## ADR 085 — Separate account verification from catalog load

Shared observations used to request the same chat metadata again after a
page had acquired its phases. Concurrent pages could consume all 16 RPC
slots. A refused account check then retired an otherwise valid catalog.

Publish page observations directly in shared mode. Limit simultaneous page
metadata reads to eight across pages. Catalog refresh, push reads, history
warm-up and shared observation work share four permits within the ordinary pool. Hold each
permit for one RPC so nested operations can progress. Recheck queued work
before dispatch. Keep one extra slot for internal identity operations.

Retry a local capacity refusal of a read-only identity check once after
25 ms. Exhaustion fails verification for that request and preserves the
source generation. Credential synchronization, failed authentication and
real changes keep their existing safety checks. Bounded diagnostics live
only in memory on the authenticated PC readiness endpoint.

## ADR 084 — Maintain one account-scoped chat catalog for browsing and search

Opening a folder used to wait for every metadata page and any missing Desktop
assignments after a short cache expiry. A single worker now reconciles current
account, interactive, unarchived chats. An immutable in-memory generation
provides recency order, ID lookup, project buckets and full name search. Activity
and queue state still come from live observations. Neither a search nor an
ordinary folder open needs to walk all native pages when a generation is ready.

Schema 2 extends ADR 083 with explicit titles, creation and update timestamps,
source, native membership evidence and automation names. It excludes message
previews, bodies, attachments and activity. At startup up to 24 saved IDs are
checked against the current account and current project evidence before showing
a provisional head. The full generation is published only on exhaustion. The
writer applies differences transactionally within the existing file cap and
profile limits. An old binary may rebuild the disposable cache on rollback.

Coalesce native events by ID. Hard invalidations hide the old generation
immediately. A missed event, a broken delta chain or a reconnect requires full
reconciliation. Scan every five minutes during mobile demand and every thirty
minutes when idle. A failed scan keeps its last verified generation provisional
for a bounded period and retries. The live feed revision covers older pages too.
Large, unavailable or legacy catalogs retain the native read path.

## ADR 083 — Cache verified project membership separately from write intents

Native lists decide which chats exist. The Bridge joins current rows to
explicit profile, native and verified Desktop evidence. A bounded RAM index
serves ordinary reads. A single background writer coalesces updates to
`project-membership-cache.sqlite` in the private server state directory.
SQLite is already packaged and can commit a move, removal or directory update
atomically. The cache contains IDs, project labels and aliases, evidence kind
and times. It excludes conversation text. Its profile digest binds the Bridge,
source mode, home, workspace and renderer identity. Only display hints survive
a restart. Operation journals and pending Desktop intents remain independent.

Use the 8 MiB page cap, DELETE journaling and full auto-vacuum. A transient
journal can require additional space. The cache and its exact SQLite companion
files are outside state backups. Corruption allows rebuilding this cache only.
Keep at most four profiles, 400 projects per profile and 10,000 associations
overall. Prune by last native visibility after 90 days and evict oldest first.

Native callbacks fence pending reads and enqueue bounded invalidations. The
worker updates the catalog revision and wakes observers. A reconnect requires
indexed reconciliation because events can be lost. Visible metadata refreshes
on demand, with retries after 5, 15, 30, 60 and then 300 seconds. Background
Push polling does not renew mobile demand. Full folder scans and search retain
their own coverage checks. A shared, verified Desktop owner can reuse a pipe
for one sequential cursor chain with ownership checks around every page.

## ADR 082 ? Open the conversation feed and draft first messages locally

Chats is Home as well as the conversation switcher. All gathers the newest
rows from reachable saved PCs. Scoped navigation supplies older pages and
Projects. Keep the existing conversation mounted behind the switcher while
the user browses. Projects chooses its initial PC once from the currently
available feed summaries. Pin order belongs to each PC's Projects list.

Project and No project histories keep the PC and folder in the header.
Rows can show two lines of title and use secondary text for the last local
activity. The date headings remain separate, collapsible groups.

Local search keeps the loaded catalog immediately usable. An explicit PC or
folder search traverses the authenticated native catalog with its own cursor
and terminal coverage. History pagination stays independent.

New chat keeps input on the phone until Send. The authenticated draft composer
is a read-only host catalog. The first message carries a visible model and
reasoning effort. Android suggests a supported pair from the most recently
active chat in the chosen project. A PC-specific preference and the catalog
provide defaults if that pair cannot be used. The client
records creation and the first message as separate operations. Between them
it durably records the created
thread and checks that thread's composer. Unknown message delivery is settled
with an exact receipt. A failure after successful creation retains the same
thread and input for recovery.

The draft editor uses the theme's foreground and keeps its centered title
above the scrollable content. The PC and project sit directly above the
composer as the keyboard changes the available height.

This decision supersedes the overview entry point and immediate creation
described in ADR 081.

## ADR 081 — Keep project and chat entry points together on Android

The previous drawer replaced the visible list when a user switched between
Chats and Projects. The overview keeps both in view. All always opens the
project catalog, even after creating a chat in a folder. An expanded row
offers the direct path to that folder. Keep the conversation mounted behind
navigation and hide its controls from accessibility until it is visible.
The active chat screen uses a folder in the header to keep full-height lists.

Settings uses one expanded section at a time, starting with Notifications.
Reuse detail actions and their scope checks for inline shortcuts and search.
Keep PC reachability, Desktop process state and notification delivery separate.
The phone can show a saved catalog during refresh without reporting a new
request for a reply.

## ADR 080 — Separate Android update preparation from installation

The previous Android flow checked GitHub on entry, briefly offered a link
to Settings and downloaded a temporary APK only after an install request.
The owner wants a ready-to-install notice on entry with optional preloading.
Keep the existing release selection, download policy and installer. Share
one private cache and one lock between foreground work and a unique
WorkManager job. Publish the receipt last and recheck the APK on reuse.
A cached release survives a process restart and installer cancellation,
subject to Android cache eviction. An accepted installation or obsolete
release invalidates it. The worker never requests installation permission
or opens an installer. A direct user action remains mandatory.

## ADR 079 — Group work and scheduled runs by their actual source

The owner prefers the low detail of Desktop history. Adjacent action groups
interleaved with agent progress previously repeated the same work at full
height. Summarize these siblings in the Android presentation and expand
in place. Preserve each child, message, significant outcome and compaction
boundary. The server still owns detailed action pages.

A chat title cannot identify a scheduled run. Combine the originating PC
and the exact local Desktop automation ID. Use the profile database only
for bounded, read-only snapshots and verified run membership. A missing
snapshot leaves ordinary chat navigation available. Desktop owns scheduling
and edits through its discovered app tools. Explicit one-off runs create
a local chat with the task instructions. Retain the acknowledged link in
private Bridge state, scoped to the source, without changing Desktop's
scheduler or inferring a run from a matching name.

## ADR 078 — Keep context markers and identify Desktop actions

The previous projection discarded native compaction and grouped browser
steps with anonymous tools while giving child sessions dedicated labels.
Use the ordered item feed for compaction and display it once through the
existing persistent-boundary mechanism. Treat the identified browser step
title as display metadata. Separate those steps from other actions so a
command cannot inherit a browser caption. Preserve typed outcomes, child
links, exact details, opaque group references and the compact activity poll.
The supplied Desktop captures guide typography and grouping. A saved start
or a token-count change cannot establish live compaction.

## ADR 077 — Require a separate action for interactive HTML files

The PC server sends ordinary workspace HTML as `application/octet-stream`.
Readers need to try local controls while retaining a safe way to inspect the
file. Keep the initial preview inert and offer an explicit action for eligible
HTML links under the existing 8 MiB preview limit. Reuse the isolated viewer
with external resources blocked. System Back returns to the file and reopening
requires fresh consent. Keep the direct visualization button and Download
behavior unchanged.

## ADR 076 — Use the available screen for quick chat switching

The inset panel left a second header above the list and reserved space for
an inactive composer. Stacked PC and project labels plus wrapping titles made
an attention row four lines high. The owner requested the compact Android
Codex layout on 2026-12-12. Keep the title as the entry point, cover the
mounted conversation and give each chat one title and at most one context line.
The PC filter supplies the computer name when a single source is visible.
Show availability only from the current catalog read. The wire contract has
no unread flag, so the attention indicator describes waiting for input.

Split Recent by the phone's local calendar using the existing millisecond
timestamp. Keep the first-page cap after filtering and priority exclusion.
Full browsing still uses an explicitly chosen PC. The implementation and
verification scope are recorded in the [switcher reference](reference/chat-switcher-20261212.md).

## ADR 074 — Durable outcomes, fair recovery and explicit platform lifetimes

Keep the existing C# layer boundaries, thin Windows Bridge and native Android
feature coordinators. The architecture review found boundary defects rather
than a reason to replace these components. A successful private-state commit
must preserve admitted user intent; disposable reading snapshots may be evicted
under a shared memory/disk policy, while lossy durable writes are refused.

Retain known external effects independently of local settlement and response
authorization. Push confirmation retries finish a failed local commit without
repeating relay work. Verified rename effects settle before a final token check.
Bounded queue-claim reconciliation schedules surviving rows fairly so unknown
predecessors cannot starve later proof.

Android's production graph injects computation separately from owner publication.
Large decoding, validation and window sizing run there, followed by exact owner
and immutable-input checks. Logout hides private UI before local clearing and
tracks remote revocation separately; retry is visible. External picker requests
retain serializable source identity rather than controller references.

Windows process discovery includes the current session. Startup registration
and current supervision are distinct observations; only verified exact current
supervisor/host attachment reports protection. The additive read-only observation
does not change startup, retry, shutdown or Desktop activation policy.

Evidence and retained regression scope:
[architecture resilience](reference/architecture-resilience-20261119.md).

## ADR 073 — Independent semantic titles after accepted input

An empty default-named conversation receives a concise generated title after its
first acknowledged send. Use a bounded, source-scoped native ephemeral thread
with gpt-6-luna/low, structured output and disabled tools. Never put a metadata
prompt in the work chat or delay/retry its acknowledged message. Preserve manual
names through a fresh expected-name check and drain background jobs on shutdown.
See [the audited protocol and limits](reference/automatic-chat-titles-20261109.md).

## ADR 072 — Foreground Desktop settings before queue preparation

The 32-interest observer is a bounded background cache, not permission to leave a
selected chat permanently without collaboration settings. After real owner
discovery, admit the requested chat and yield the least recently foreground-read
interest, retaining the same bound and cleanup/source guards. Serialize a bounded
read-only fresh-follow recovery only when its accepted snapshot is missing.
Healthy reads reuse their snapshot. Preserve the actual mode and custom
instructions; never manufacture a default, resume work or replay a message to
repair observation. Existing uncertain Android operations retain explicit review.
See [the reproduction and verification boundary](reference/desktop-composer-settings-recovery-20261109.md).

## ADR 071 — Durable Desktop membership for Mobile-created project chats

The owner requested restoration of earlier APK-created chats and correction of
future creation on 2026-11-09 local time. Native projectId is durable but is not
sufficient for the installed Desktop's legacy membership view. Do not edit its
global-state JSON: Desktop owns a memory snapshot and can overwrite external edits.
Use the original current-user app-tools pipe and its fixed list_projects and
move_thread_to_project operations, with exact local/native project ID mapping.
No Desktop bundle, navigation, restart, model turn, pairing or relay change is needed.

An empty native chat is intentionally absent from the original sidebar until its
first real turn. Save an account-scoped intent in the PC private state before
creation acknowledgement; the owned background component applies it after that
turn, including after a server restart or Desktop reconnect. Preserve native
creation when Desktop identity is not yet resolvable. Never infer it from cwd/name,
overwrite explicit later membership/projectless decisions, or replay an uncertain
Desktop mutation. The exact original pre-mutation sidebar refusal can retry later.
The source/account is rechecked at the actual Desktop writer. See
[protocol, recovery and verification](reference/desktop-project-membership-20261109.md).

## ADR 070 — Retire PC TypeScript sources without losing compatibility tests

The owner requested source cleanup after the approved C# cutover on2026-11-07.
Remove `services/bff` from the working tree, keep production C# and the independently
selected external Worker. Exact old behavior remains a test oracle pinned by
commit in `contracts/legacy-reference.json`, reconstructed only from local Git
into ignored private source/build directories. Preserve all accepted regression
entry points, comparisons and reverse readers; never substitute candidate-derived
expectations or silently fetch/skip the old implementation. Normal PC startup and
administration no longer invoke it. Keep existing private rollback packages and
live state untouched. See `reference/legacy-source-retirement-20261107.md`.

## ADR 069 — Automatic foreground read recovery

On2026-11-07 the owner requested automatic reconnection instead of a mandatory
Retry after temporary connection loss. This supersedes the three-failure stop
for retryable transport/HTTP observation outages in ADR049. Keep successful
five-second cadence, independent feature ownership, quiet refresh layout and
the one bottom problem surface. Retry pauses grow1/2/4/8/16/30seconds and remain
capped;429 waits at least60seconds. Returning to foreground restarts observation;
background, navigation and revocation still retire old requests and timers.

Only read GETs may transparently reconnect a stale pooled HTTP socket. Preserve
existing deadlines, byte/schema limits, redirect/TLS policy, cancellation and
authorization. Commands/auth refresh/uploads/dictation remain non-replaying.
Certificate/hostname, permanent access and malformed protocol failures stop
automatically; TLS peer disconnects and truncated bodies remain retryable. Invalid responses
retain bounded attempts and explicit recovery. Retry failed composer observation
through its read path without replaying session-connect. Never replace this with
restarting all features on every poll or loading closed history groups.

See `reference/automatic-read-recovery-20261107.md` for regression evidence and
the intentional baseline changes; keep older manual recovery entry points.

## ADR 068 — Optional direct mobile listener behind the owner's HTTPS edge

On2026-11-07 the owner selected removing the PC Nginx hop from the public mobile
chain. The portable C# Server may bind an explicitly configured additional
unicast interface on its existing port, with a finite allowlist of immediate
socket peers. Defaults remain loopback-only. Windows Bridge forwards the same
optional `MobileListener` configuration; direct console and future Linux hosts
use the same server implementation.

Keep `/internal` on a loopback local interface AND a loopback remote peer with
the existing PC credential. Before authentication/source dispatch, non-loopback
requests must match the selected interface and a configured socket peer, and
may reach only `/v1` or `/healthz`; other requests receive404. Forwarded headers
never grant authority. Strip PC-admin headers and web cookies on the mobile
listener. Existing Bearer/source/receipt/body-limit behavior remains in the
owning pipeline. HTTPS terminates at the existing router; the selected Windows
firewall continues to admit only that router. No general public wildcard socket,
new cloud service or change to Worker/D1/Firebase is part of this decision.

Prepare/test the additive listener independently, retain permanent phone keys
and current queues/journals, take a verified offline snapshot during the approved
switch, update the exact Bridge startup descriptor, and remove only the mobile
Windows portproxy and mobile Nginx configuration/publication. Shared proxies for
other applications and the compatibility DuckDNS origin remain independent.
An existing Android network read error still needs its own recovery diagnosis;
removing this hop does not certify that every physical-phone connection is fixed.

## ADR 067 — Keep external hosting and the existing Cloudflare Worker

On 2026-11-06 the user explicitly clarified: C# applies to the PC BFF and Windows
Bridge; keep the existing Cloudflare Worker on its current code. Worker/D1,
Firebase, public addresses, resource locations and tariffs stay unchanged. This
supersedes ADR 065's extension of the migration to a C# public relay deployment.

The PC backend still owns all of its business logic in portable Contracts/Core/
Infrastructure/ASP.NET Core layers, with no Node backend sidecar. Its push client,
encrypted outbox, queue-aware observer, permanent keys and protocol must work with
the retained external Worker. Keep existing push acceptance and real integration
evidence. Retention is not permission to drop behavior or claim an untested port.

Do not deploy to Google VM, reserve an address, open ports, install services,
introduce containers or change billing plans to satisfy the language migration.
Previous C# relay/VM/transfer work remains unselected investigation; it was never
production activation. It is not a prerequisite for the PC cutover. The existing
PC server, proxy, startup, service and phone binding still require the concrete
final switch approval after current parity/native/security checks.

## ADR 066 — Source-independent explicit remote desktop activation

The enrolled phone may inspect and explicitly start the fixed Codex app through
its current Windows Bridge. Use a Core application-host port and current-user
private transport. Keep general backend lifecycle commands local. Authenticate
against permanent PC/device authority, recheck dispatch, require operation/host
UUIDs and retain unknown outcomes without replay. Configured-host refresh remains
available while Codex is down; source-sensitive APIs keep their native fences.
Direct hosting defaults to unsupported and preserves legacy refresh behavior.
APK settings use localized explicit action and read-only recovery. Track this
additive API separately from exact legacy parity. See
[the implementation and acceptance boundary](reference/remote-desktop-launch-20261106.md).

## ADR 065 — One portable C# server, independent platform hosts

The user's 2026-11-04 instruction supersedes the Node runtime choice in ADR 063.
Move all BFF business logic to C#/.NET 10. Keep Contracts, application Core,
Infrastructure and ASP.NET Core Server separate. Core does not reference ASP.NET,
WinForms, an OS service manager or a process supervisor. Infrastructure owns
Codex native transports, account synchronization, cloud clients and private disk
state. API feature modules own HTTP validation and authorization composition.

The Windows app supplies tray UI, user-session startup and explicit Codex launch;
it supervises the same headless C# server executable. Direct console hosting and
future Linux/systemd hosting use the same executable and business logic. Do not
embed Node, bridge to the legacy BFF or duplicate the backend inside WinForms.
ADR 067 supersedes the earlier extension to a C# public push relay: retain the
existing external Worker and prove the new PC backend's protocol compatibility.

API v1 and accepted positive journeys remain compatible. Preserve host/device
identity, permanent refresh credentials, exact operation receipts, uncertain
delivery, attachment retention and source-epoch fences. Replacing the auth store
or using different JSON hashes is not an acceptable migration shortcut. Keep
the TypeScript runtime and checks as the comparison reference while porting.

Candidate 8790 uses independent state. Production 8787, tray 8789, the stopped
service, proxy and phone bindings remain untouched. Migration readiness is
explicitly incomplete until every route/feature, persistent-state bridge, native
journey, platform host and security check has current evidence. Only then may a
concrete final cutover be presented for the user's confirmation. See
[the migration inventory](csharp-server-migration.md).

## ADR 064 — Question voice completion keeps review and separate action targets

Question recording replaces the answer editor's visual slot while the field
remains mounted. Removing a separate recording row previously shrank/recentered
the dialog and placed Send inside the former Stop hit area. A native coordinate
check reproduced that overlap; a repeat touch could submit an answer and hide
the form. Stop/checkmark remains insert-only, with review, edits and another
recording before explicit Send. Retain choice, independent main draft and the
existing error/overflow recovery controls. Hide only the replaced field semantics
while recorded controls are visible.

Question Skip returns admission. Starting, recording, finishing and transcription
reject a retained Skip callback in the coordinator. UI must not cancel recording
before asking admission or close/advance a refused form. Explicit Skip after
recording review, explicit Close/cancel and source/turn validity stay intact.
See [the reproduction and acceptance note](reference/question-voice-review-20261104.md).

## ADR 063 — Per-user Windows tray host with explicit production cutover

The user selects a Windows app in the signed-in user's notification area as the
preferred BFF host. It supervises its own foreground Node runtime, reports bridge
and Codex availability and offers an explicit launch of the registered Codex app.
It does not depend on a Windows service account, Session 0 or a service password.
Login autostart is a per-user setting; this does not run before Windows sign-in.
Common BFF reconnect, source/account fencing, journals and shutdown remain shared
and suitable for a future Linux service deployment.

The user explicitly requires parallel acceptance before any production switch.
Keep the working port-8787/.local/bff server, proxy, phone registrations and startup
settings untouched. The candidate uses a separate port/state/process and test
binding. Production cutover and retirement of the installed stopped service need
the user's explicit confirmation after the candidate is concrete and reviewable.
Do not close the active Codex merely to test the closed-app launch case.

Windows service experiments remain documented under ADR 062. Installation and
Session-0 startup succeeded, but source readiness failed before proxy connection
on daemon startup. The production reference was restored to its healthy ordinary
user process. Service hosting is not accepted as the active production mode.

## ADR 062 — Portable BFF lifecycle with platform service hosting

The accepted service plan keeps one foreground BFF runtime for manual launch,
Windows service hosting first and a future Linux systemd deployment. Source
waiting, reconnect/backoff, account fencing, command reconciliation and graceful
shutdown belong to the shared runtime. OS-specific service installation, stop
notifications, IPC discovery, credentials, paths and file permissions use narrow
platform boundaries. Business logic must not depend on WinSW/SCM or systemd.

WinSW is a deployment dependency for Windows, not a mandatory BFF runtime mode.
No speculative Linux service is implemented or claimed supported in this phase.
Preserve permanent pairing, state leases, journal guarantees and existing
feature journeys. Service recovery must never replay an uncertain command or
restart/take over the user's Desktop. See [the implementation plan](bff-service-plan.md)
for sequencing, scope and future Linux requirements. The common runtime now
supports cold startup, generation-fenced reconnect/backoff, retained IPC interests
and authenticated graceful stop. Windows tooling prepares and validates an
isolated pinned runtime; installation requires local Windows credentials and
separate service-context acceptance. See [operations](windows-service.md).
The service opts into audited idempotent daemon start, never daemon bootstrap,
restart, update, stop or Desktop lifecycle changes.

## ADR 061 — Explicit chat renaming

The header menu calls an additive authenticated name route. Native adapters use
the narrow thread/name/set method and verify the persisted name. The existing
command journal binds the operation to its captured account, device, chat and
payload. A matching source readback can settle an uncertain rename receipt.
Android persists the request before dispatch, retains it after a lost response,
and updates selected, recent, project and parent titles after confirmation.
The rename editor has its own lifecycle owner and localized labels. Message
drafts and project membership retain their existing ownership.

The upstream naming API has no compare-and-set precondition. Explicit concurrent
renames follow the native last-write policy. The source handler is
[ThreadSetName](https://github.com/openai/codex/blob/main/codex-rs/app-server/src/request_processors/thread_processor.rs).

## ADR 060 — Admit the complete controlled performance pair at delivery

The measurement runner preserves its exact tool APK alongside the original
shipping/target APKs, mappings, resolved configuration and raw AndroidX output.
feature-check now requires both before and optimized modes for the same current
source, test APK, shipping candidate and performance tool. It rereads every raw
JSON/trace, checks complete per-method inventories and native completion, and
recomputes sample statistics. Retained native artifacts are inspected again by
the pinned official profile/R8 tools, independently of later build outputs.
Paths remain within their owned cohorts, including resolved directory boundaries.

CI performs both controlled modes after all four existing native profiles and
before aggregate admission. Its job allocation includes these additional serial
experiments; method deadlines, iteration counts and the 3000 ms functional
budget are unchanged. Only owned synthetic artifacts are uploaded. Emulator
measurements are diagnostics; they do not establish physical-device speed or
original UI parity. No speedup claim can follow from APK size alone.

Seven additive mandatory controls retain all previous 511 checks and exercise
modified traces, incomplete native output, stale summaries, mismatched payloads,
missing/failed modes and path escapes. Full current measurements and native/
security/upgrade acceptance remain required before R08 completion.

## ADR 059 — Infer exact native test references for the optimized distribution

The first actual R8 native runner crashes before any method because the app's
Trace API was inlined away. AGP does not infer androidTest usages for app R8;
applying its mapping afterward cannot restore removed members. Keep testing
the real shipping preview, with the unchanged identity/signature and all
accepted scenarios. Do not replace it with a less optimized test-only target.

Use public ScopedArtifact.CLASSES inputs and task-backed Variant.proguardFiles
to retain precise referenced app/library members. The existing checksum-pinned
AGP builder's R8 TraceReferences/CheckConsumer produces the rules. No private
AGP hook or additional plugin/tool download is needed. The initial obfuscatable
format remains readable. Production now preserves the exactly referenced API
names: the next real run shows R8's synthesized DefaultImpls bridge renamed to
c while test applymapping retains releaseInterceptedContinuation. Stable names
repair this actual cross-APK ABI failure. Unreferenced code still obfuscates;
the change is not a label/profile-coverage workaround.
No wildcard class/member, foreign holder or global optimization bypass is admitted.
Apply the same generated file to preview, release and optimized benchmark.

Each invocation compiles an isolated positive fixture and a missing-method
fixture and verifies that the checking consumer detects the latter. All native
diagnostics are retained and independently checked before an atomic accepted
rules/receipt write. Only five exact MonitoringInstrumentation calls to its
ExposedInstrumentationApi hidden platform bridge are reviewed SDK-stub gaps;
missing classes, other methods/callers, duplicate or incomplete results fail.
The host JDK supplies classfile/desugaring and JVM-only helper symbols for this
inference, not Android runtime compatibility evidence. Actual native gates remain
mandatory. The source graph aligns Espresso 3.7.0 with Test core/runner 1.7.0;
all old verification entries remain, and four new hashes match Google Maven.

Security's fresh schema-3 inventory includes the entire AndroidTest runtime
alongside all existing app/performance variants. Schema-1/2 readers remain
compatible, but a fresh production export may not omit instrumentation.
See reference/optimized-native-performance-20261102.md and the primary
[Keeper analysis](https://slackhq.github.io/keeper/),
[AndroidX releases](https://developer.android.com/jetpack/androidx/releases/test).

## ADR 058 — Verify optimized native artifacts before measured execution

R08 retains separate shipping, measured and profile-producer roles. Shipping
preview/release use full-mode R8, optimized default rules and resource shrinking.
Only the explicit before experiment disables optimization in its benchmark
target; the readable profile producer remains unoptimized. Fresh resolved Gradle
configuration must bind these roles, main compiler modules and actual APK/
mapping/configuration hashes before booting the owned measurement emulator.

Profile byte presence is insufficient. Existing pinned AGP profgen decodes the
actual APK and matches every profile DEX checksum. Existing pinned R8 verifies
the mapping-file hash and resolves exact residual signatures/positions to the
generated startup, HistoryScreen and MessageView anchors. A small text selector
only locates candidate queries; official Retrace owns inline/overload semantics.
Do not retain names with broad keep rules to satisfy a label heuristic. Method
coverage includes compiled inline bodies, not proof each branch was executed.

Bootstrap and Gradle verification pin all three existing tool JARs; no extra
global tool or app dependency is installed. Failed, incomplete, warning-bearing
or changed tool/input evidence cannot create acceptance. Persist exact APK and
mapping copies before a later experiment overwrites build outputs. Keep every
former feature/identity/private-state/native/security gate and the 3000 ms
functional budget. Emulator measurement remains diagnostic; final aggregate
performance/native delivery admission is still required for R08 completion.

See reference/optimized-native-performance-20261102.md and the
[official R8 mapping semantics](https://r8.googlesource.com/r8/+/refs/heads/main/doc/retrace.md).

## ADR 057 — Extract native ownership incrementally behind the stable facade

R07 retains UDF, lifecycle-aware collection and the controller's established public
behavior. SessionRepository and PrivateStateRepository own captured authorization
and durable private data. History/window/media/activity/subagent, queue/command,
attachment and dictation coordinators own their actual jobs, caches, operation
states and cancellation rules. Components receive narrow context/storage/update
ports, not the facade or a mutable API lookup. A late completion/finally can retire
only its original owner or exact registered Job; old requests cannot use a newer
host's credentials. Failed commits never publish credentials or ready attachments.

Plain MobileViewModel receives MobileGraph dependencies. The application graph
constructs platform/data services; injected MobileExecution keeps blocking work
off Main. Owned network subscriptions reject late callbacks after clearing.
ReadObservationScheduler owns visibility/loop identity, parallel first reads,
first-read settlement, unchanged cadence/backoff and explicit recovery through
read-only callbacks. Stopping before dispatch must settle its original waiter.

Shipped child UI receives focused immutable data and narrow actions for editors,
queue/goals/questions, voice/media, history/activity/paging/recovery, status,
navigation and push. Deferred permission/export/disposal callbacks inspect only
live public ownership. Root routes retain the facade; forwarding source entry
points keep accepted callers. No duplicate credential-bearing UI flows, Hilt or
extra Gradle modules are required. Splitting files/StateFlows is not performance
evidence. Snapshot-cache save feedback remains distinct from real network failure;
strict credential/command/attachment durability remains unchanged.

Preserve production serialized projections, all rich text/image/file queue Edit/
save/cancel/reorder/remove paths, independent drafts, lazy closed-body behavior,
questions/answers, goals/forks and voice targets. Add named checks per boundary;
retain positive journeys beside known unsafe/in-flight negatives. R07 local final
acceptance passes 338 JVM/lint, 535 Node, 41 strict specs, four same-source native
profiles (115/5/3/2 executions), signed upgrade and the security/APK aggregate.
All former baseline behavior/check objects remain. Detailed hashes, raw evidence,
red failures and scope are in reference/native-controller-boundaries-20261102.md.
Original UI, cloud, ARM/acoustic, production rollout and publication are separate.

This follows [Android architecture](https://developer.android.com/topic/architecture/recommendations),
[coroutine guidance](https://developer.android.com/kotlin/coroutines/coroutines-best-practices)
and [state hoisting](https://developer.android.com/develop/ui/compose/state-hoisting).

## ADR 056 — Enforce private, source-bound security delivery gates

R06 adds Gitleaks 8.30.1 and Opengrep 1.33.1, with executable hashes, versions
and a pinned 327-file security-rule tree checked before use. Bootstrap installs
them privately; doctor verifies them. No global tool, Docker, hosted license or
new account permission is required. Rule snapshot/license provenance is recorded
in scripts/security-tools.lock.json; retain notices and use it only for internal
analysis, never APK/source/artifact redistribution. See the
[rule license](https://semgrep.dev/legal/rules-license/) and
[Opengrep installation](https://github.com/opengrep/opengrep/blob/v1.33.1/INSTALL.md).
This native Opengrep no longer has Semgrep's metrics option; it uses local rules
and disables version checks, with ambient scanner overrides removed.

Current inputs come from tracked and untracked nonignored files, including tracked
ignored files and unstaged removals. Full reachable Git history is a separate
mandatory scan; shallow clones fail. Ignored private state is not copied. Raw
scanner output remains in memory; only location/rule/count metadata is retained.
Generated private source snapshots are removed within their verified boundary
after each completed attempt. Inline scanner allows and repository fingerprint
ignore files cannot bypass the reviewed policy.

The provider adds SOURCE/.gitleaksignore even with an explicit different ignore
flag. Current files therefore sit below an owned empty scan root, with finding
paths mapped back to the input tree. History uses an owner-only local shared-object
Git mirror and verifies every copied ref/HEAD against the source; no checkout,
remote fetch, hook or source write is performed. Real native controls prove a
valid exact fingerprint suppresses both ordinary current/history scans before
the gate independently detects the same secrets. A wildcard is not that proof.

SAST scans original JS/TS/Kotlin/Java/XML/workflow/build source in strict mode and
requires coverage of every expected product file. Parse errors/timeouts fail.
HIGH-confidence WARNING/ERROR findings block, as do ERRORs without a recognized
confidence. Other findings remain in the sanitized audit list; no severity-wide
exception is added. Only exact rule/file/current-file-hash exceptions are allowed.
The valid TypeScript inline import types and Kotlin soft-keyword local `open`
required conventional type imports and a descriptive local variable name for
this parser. All 137 emitted server/test JavaScript files were byte-identical
across the type-import refactor; affected native permission journeys remain a
separate required check. No source transpilation or partial-parser pass is used.

Dependency queries disclose only public ecosystem/name/version coordinates, not
lockfiles, source, private packages, credentials or account identifiers. Every
public npm lock entry, including dev/optional/nested packages, and both freshly
resolved Android preview/release runtime variants are checked. Unresolved edges,
unreviewed repositories, stale exports, malformed replies or exhausted pagination
fail closed. Pagination follows the [OSV batch API](https://google.github.io/osv.dev/post-v1-querybatch/).
Package matches are database evidence, not proof of an application exploit.

Full verify always runs a fresh security gate. `verify --bff-only` remains a
server-only check, without Gradle or a claim of full delivery acceptance. `apk`
requires a matching receipt or runs a fresh gate, validates before/after building
and binds it to the inspected APK. `feature-check` requires that exact binding as
well as the four existing native profiles. Receipts bind all Git-visible bytes,
feature inputs, Git refs/history, policy and tools/rules; freshness is at most
24 hours and ends earlier at an exception deadline. A fresh failed/interrupted
scan invalidates the previous green report before doing work.

Two public/test secret matches are exact rule/path/value-digest exceptions, not
whole-file exclusions. Four exact known dependency advisories expire 2026-11-09
pending R10 updates. Dependabot alerts were subsequently enabled through the
existing admin/repo permission and read back as HTTP 204; four matching known
alerts appeared. The earlier admin:repo_hook warning did not prevent this action.
Secret/code hosted features remain disabled or unavailable. No billing, visibility,
token scope or branch protection changed; local scans are not hosted CI results.
See reference/security-delivery-20261102.md.

## ADR 055 — Snapshot private BFF state under exclusive offline ownership

Source-aware attachment maintenance additionally uses exact immutable pin origins
(operation ID/payload hash) to query only committed command refusals, including
cold receipts. In-flight, unsaved, accepted, unknown or mismatched outcomes cannot
release a pin. Recovery changes its token and removes the previous origin; a late
proof cannot affect that new reservation. Failed cleanup rolls back its metadata.
Refusal scans rotate through at most 64 candidates and stop repeated waits after
an archive error. No new raw message/credential material is stored in pin origins.

The old confirmed-pin criterion (idle plus absence from queue) could erase a file
already referenced by delivered history. Production maintenance now inspects two
rotating confirmed identities per pass using the existing complete/stable native
history proof. Queued/claimed/active/incomplete/unsupported-source evidence keeps
the pin. Delivered evidence retains exact bytes before removing that pin; only
verified absence permits expiry, independently of any other proven retention.
History scans protect exact observed paths, including another client referencing
the same file, before returning absence. Observation batches remain at most 256
paths each, but no longer discard paths after the first batch. The native reads
keep existing time/page/byte budgets and never acquire a session writer.

`POST /internal/storage/maintain` is loopback/admin-only and source-authorized;
`storage-maintain` selects that existing BFF. Timer/manual callers share one
coalesced pass; shutdown stops new background admission and waits for storage
maintenance, queue settlement and push persistence before closing the adapter
and releasing state ownership. Output contains only examined/released/
retained counts, not message/file/device IDs. This is not an override for unknown
delivery, a session mutation, or permission to remove untracked/old-account files.
Existing retained history without complete origin proof remains protected.

Use `storage-backup` only after cleanly stopping this BFF, leaving Desktop and
its native session database alone. BFF starts and snapshots serialize
`instance.lock` acquisition through the same short-lived
`.instance-recovery` directory. The launcher can reclaim a valid BFF lease
only after the operating system reports that its PID no longer exists.
Snapshot leases, malformed or linked locks, and an interrupted recovery guard
are preserved for inspection. Before removing an interrupted recovery guard,
verify that both the BFF and snapshot processes for this directory have stopped.
Each owner releases only its own lease.

Preflight rejects linked state/sidecar paths. Recover only the two private BFF
receipt archives under that ownership, verify DELETE/schema/kind/quick_check and
every record checksum, then use Node's [SQLite backup API](https://nodejs.org/download/release/latest-jod/docs/api/sqlite.html#sqlitebackupsource-db-destination-options)
into exclusively reserved, generated files. The source remains open until each
copy finishes. Ordinary state and opaque legacy bytes are copied exactly; hot
overlay snapshots remain independent from older cold copies. Completed upload
references must exist with exact size and any stored SHA. Pending allocation or
already-unlinked deletion plans remain explicit, not synthesized or discarded.

Store snapshots under the user-only `.backups` subtree, excluded from recursive
inventory. Preserve all other files/directories except the canonical runtime lock
and ephemeral admin key. Recheck the source inventory and ownership, flush each
file/nested directory and the private manifest, then rename the generated
`.incomplete` directory. Only a final directory with a complete manifest is a
published snapshot. Failed attempts, previous snapshots and source bytes remain.
Windows cannot expose directory fsync through Node; do not claim directory-rename
power-loss durability. Source exclusion assumes cooperating BFF writers, not a
hostile process running as the same user.

The snapshot contains permanent credentials/private recovery payloads and must
never enter Git, CI artifacts or terminal output. The CLI prints only generated
location/counts; failures hide parser/filesystem text that may contain secrets.
Restoration is offline and at the exact original state directory: upload metadata
contains absolute paths. Do not guess a rebase, merge snapshots, migrate through
initialization, or restore only JSON without matching archives/retained bytes.
This tool is a BFF snapshot, not a backup of native Codex sessions or a production
rollout. Those operational evidence boundaries remain separate.

## ADR 054 — Publish committed private state and archive exact receipts

Upload growth now has one shared asynchronous capacity coordinator per BFF.
It measures unprivileged available blocks with BigInt, admits only growth beyond
the configured headroom and pending reservations, then releases the reservation
after real I/O. It never holds AttachmentStore's metadata gate through the probe
or write. The default 64-MiB floor is configurable before startup, not a total
file/history limit. Zero-growth retries and existing verified files stay usable.
Filesystem changes by other processes remain outside this best-effort admission.

Authenticated storage diagnostics read durable JSON and indexed counts in a
bounded worker, opening SQLite read-only. They do not migrate indexes or query
native sessions, and an unreadable/missing required archive remains unavailable.
The PC-only status route bypasses source synchronization after existing local
administrator authentication, so an unavailable native source cannot hide disk
status. This route cannot mutate or repair anything. Phone diagnostics retain
the normal host/source authorization. These counters are not a backup boundary.

AttachmentStore now uses immutable staged metadata and flushed schema-two writes.
It reserves a durable transfer path before creating data, keeps transfer identity
stable during unrelated metadata work, and persists scoped deletion plans before
unlinking. Interrupted unlink/finalization is retryable. The real e950af6 reader
refuses schema two; existing schema-one IDs, bytes and pins migrate unchanged.
Observed/explicit proven retention has a separate pending protection set, flushed
by the next successful maintenance/write, so a failed retention save cannot turn
known history into expired draft garbage. Untracked legacy files remain untouched.

Only the pre-owner resolution/pin guard emits attachment_admission_failed. Android
may clear that refused intent while retaining its rich draft for a fresh explicit
send. The generic AttachmentStorageError deliberately is not HttpError: accidental
post-owner propagation cannot become a known journal refusal. Explicit post-owner
retention/confirmation guards preserve outcome-unknown; cleanup failure cannot
mask a definite source refusal. A conservative pin left by failed refusal cleanup
requires durable/source proof before release, not a blind TTL or new send.

R05 extends R01 settlement ordering to Auth, BranchJournal and QueueClaims.
Successful credentials/reply-cache entries, branch checkpoints and queue receipts
become visible only after flushed private-file replacement. Unsaved settlements
stay separate from committed snapshots. Revocation also has a transient denial
set so a failed disk write cannot issue another credential while awaiting retry.
Queue claims preserve original rich input and source/operation identities; an
inactive abandoned reservation stays eligible for source proof after a failed
write. Failed initialization can retry after file repair on the same instance.

Only queue_storage_unavailable proves a claim/cancellation write failed before
any new native action. Its cached refusal needs a fresh explicit Android intent,
while preserving queue content and the independent draft. Post-owner storage
errors remain command_outcome_unknown. Missing/corrupt command or fork archives
use retryable same-operation storage errors, never empty-history fallback.

The hot command/fork journals keep 256 ordinary rows plus protected active or
uncommitted settlements. Full older records move to an indexed SQLite archive
before the schema-two hot marker is replaced. Unknown records have no TTL.
Older schema-one code rejects that marker; an immutable test fixture from
e950af6 verifies downgrade refusal. Hot records take precedence over older cold
copies, preserving a reconciled receipt during the next compaction/restart.

SQLite is the existing Node runtime's experimental API, isolated behind worker
RPC rather than blocking the BFF event loop or adding a native addon. Compatibility
and real crash recovery pass on Node 22.18.0/SQLite 3.50.2 and Node 24.0.0/3.49.1.
Connections verify DELETE/FULL, disable extensions and use bound values/checksums;
WAL is excluded. Required existing archives open writable to recover their hot
rollback journal. This touches only private BFF metadata, never native Codex
session writer ownership. Workers close their connections before replies and
are released on BFF shutdown, including an adapter-close error.

These changes do not complete R05 by themselves. Disk reserve/diagnostics,
source-safe orphan/pin maintenance, fresh native file-fault acceptance and
preserved-state rollout remain required. Existing R04
per-file I/O coordination and all accepted public actions must remain intact.

## ADR 053 — Keep large attachment I/O outside the shared metadata gate

R04 reproduced unrelated operations waiting behind one large verifier and file
replacement/growth at the final publication boundary. Serialize by the existing
device/operation key for complete, append and cancel; keep only bounded selection
and commit work in the shared metadata gate. Stream SHA-256 through a pinned
descriptor outside that gate. Before publication, recheck transfer revision,
expiry, descriptor/path identity, size and high-resolution modification/change
timestamps. Same-name/same-size replacement cannot inherit another file's hash.

Expiry skips active file keys without waiting for their I/O; completion rechecks
expiry and cannot revive the transfer. Failed verification releases its key and
keeps the resumable original. Preserve exact overlap/offset checks, fsync before
chunk acknowledgement, retained/pinned bytes, device scope, negotiated 512-KiB
chunks and the absence of a total-file quota. Metadata write durability remains
the separate R05 task, not a property inferred from this concurrency change.

Nine named Node checks, including actual loopback HTTP with verification paused,
are mandatory feature receipts. Native acceptance reuses the full suite's real
SAF multi-file/upload/send/retention journey through --composer-send-only; an
in-memory composer fixture cannot substitute for it. Read-only history and native
execution ownership are unchanged.

## ADR 052 — Harden distribution without changing its installed identity

R03 reproduces FLAG_DEBUGGABLE on the installed APK. The wrapper now distributes
the non-debuggable preview variant, inheriting release rather than debug. Retain
dev.codex.mobile.debug and the existing private signing key: a suffix or key alias
does not set debugger access. Do not generate a replacement identity for upgrades.
Keep developer builds separate and exclude ui-tooling/ui-test-manifest from the
distribution. Instrumented fixtures replace content in MainActivity rather than
shipping a generic test Activity. Existing journeys and assertions remain required.

Local transport resources are shared explicitly by debug and preview. This keeps
only the same 127.0.0.1, localhost and 10.0.2.2 exceptions; global cleartext stays
disabled and remote origins retain system certificate/hostname verification.
No test CA, TLS bypass, new origin exception or simulated native transport is added.
The external release identity remains separate, not an in-place migration path.

Inspect real APK flags and verified signer metadata with the pinned SDK/JDK tools.
The full installed-target tests reject debugging, backup, test-only and developer
activities; signed-upgrade and all four existing profiles prove data continuity.
Bind receipts to actual current files, including unstaged deletion/replacement;
staging alone must not change the source digest. R8/profile optimization is R08.

References: [debuggable guidance](https://developer.android.com/privacy-and-security/risks/android-debuggable),
[test build variants](https://developer.android.com/studio/test/advanced-test-setup),
[signing continuity](https://developer.android.com/studio/publish/app-signing).

## ADR 051 — Isolate login admission by recognized credentials

The R02 shared-proxy probe exhausted one socket-peer budget with invalid tokens
and denied a valid phone refresh. Keep Fastify proxy trust disabled. After normal
body/schema validation, local Auth admission classifies a live enrollment, exact
cached pairing/refresh reply or non-revoked device credential. Each recognized
credential has a bounded budget, independent of failed anonymous attempts. Reject
unknown credentials under their socket-peer budget before native account reads.
Then perform the existing source synchronization and serial pair/refresh issuance,
which revalidates the actual credential. No device key, host scope or on-disk
schema changes; short access expiry, one-use enrollment and revoke remain intact.

Five mandatory checks include two phones through a real local HTTP proxy, invalid
floods, per-device limits/recovery, exact acknowledgement retry and forged address
headers with an otherwise valid PC admin token. A malicious forwarding header
neither changes the failed-login peer nor grants administration.

## ADR 050 — Commit command receipts before exposing outcomes

The R01 review fault probes showed phantom uncertain reservations and accepted
results that existed only in memory after a failed save. Treat the durable rows
as immutable snapshots. Admit dispatch only after a reservation commits; coalesce
the active task while holding admission coordination. Keep known but unsaved
settlements separately and let exact retries commit them without calling the
owner. Storage failures cannot pass through the owner-error catch as success.
Queue receipt reconciliation uses the same commit boundary and payload/device
binding. Confirmed refusals are persisted too. Schema 1 and API result shapes stay
compatible; restart with only an unknown reservation still cannot replay.

Write and flush the private temporary file before atomic replacement, and flush
the containing directory on POSIX. Node does not provide directory fsync on
Windows; do not claim stronger power-loss guarantees than the platform provides.
Disk-full, ambiguous replacement, concurrency, refusal, reconciliation and reopen
checks are mandatory additions to the feature baseline. No journal cleanup or
upstream ownership bypass is introduced by this correction.

## ADR 049 — One recovery surface for conversation observations

The user's 2026-11-01 retry correction supersedes per-section and top-boundary
error/retry placement. Retain top/group loading controls, but aggregate current
read failures above the composer, deduplicate equal causes, count different
ones and expose details on demand. The conversation host suppresses duplicate
observation feedback in its children; standalone components and explicit dialogs
retain their contextual recovery. Do not collapse command uncertainty, question
answers, recording or queue mutation consent into an automatic write retry.

One coalesced read-only pass restarts failed observers, retains the reading
window and retries only already-requested open groups/pages/media. Clear each
error on its source's success, hold the surface during pending recovery, and
cancel its busy state on lifecycle/source change. Preserve all accepted journeys,
including the stable paging/retry test names; their placement assertions change
under the user's explicit instruction, not to hide a failure. Read
reference/conversation-read-recovery-20261101.md.

## Chat list status correction — 2026-11-09

For the exact selected chat, current activity is authoritative over a catalog
phase in both priority and recent lists. A cached or mismatched activity cannot
override a row. Preserve weighted two-line names and separate status space.
See [the regression and evidence boundary](reference/chat-list-status-20261109.md).

## ADR 048 — Quiet polling and an initial floating read indicator

The user's 2026-11-01 correction removes technical read progress from the header.
Keep network/controller busy flags and actual fetching unchanged. Presentation
must distinguish an absent reading window from a saved/empty response: only the
first case shows a circular overlay, using the existing latest-button surface
and size. Background revalidation cannot insert header clearance or a progress
strip. Keep errors/offline recovery, explicit top/group paging and the agent
progress footer. See reference/quiet-history-loading-20261101.md for the failing
layout reproduction and state matrix; this is an explicit user correction, not
an original-Android pixel-parity claim.
The follow-up also chooses the fixed disclosure-arrow spinner over a skeleton
for lazy groups. Do not insert a Retry row before the request effect starts or
replace it with a full-width bar. Preserve loaded rows and the header anchor;
new keyed rows use a short fade without placement/height animation.

## ADR 047 — Follow the PC sign-in without replacing native execution ownership

The local proxy daemon deliberately retains auth from startup across managed
account changes. Follow the user's explicit Desktop sign-in using a thread-free
native managed-auth reader and a bounded native external-token handoff/refresh.
Keep secrets on the PC, remote server authority separate, host pairing permanent,
source identity workspace-aware and existing command receipts unreplayed. Do not
restart Desktop/the daemon or seize an existing writer to repair cloud auth.
Authenticated requests capture the observed source before body parsing.
Revalidate it before routing a write and use the captured source for subsequent
route checks. A request spanning a source change cannot join the new source
merely because the device pairing remains valid.
Command and branch journals also check the captured source inside serialized
admission, after asynchronous lookup and before a new durable reservation.
Once admitted, an operation keeps the existing receipt and dispatch rules.
Read reference/account-source-sync-20261101.md for exact upstream provenance,
the failed native-refresh probe and separate quota/transcription/send evidence.

## ADR 046 — Explicit message branches through the native server

The 2026-11-01 user request adopts Desktop's inclusive completed-turn fork
boundary. Add an assistant response action with canonical source identity,
authenticated scoped durable creation and independent native branch execution.
Never take over the source writer, navigate Desktop, dispatch a model turn during
creation or confuse fork ancestry with subagent parentage. Checkpoint a returned
destination before readback; an unknown fork cannot be repeated. Preserve source
drafts, Back navigation and available history anchors. Keep the established
feature checks and add a production projection/JVM/Compose branch journey.
See reference/message-branching-20261101.md. Goal-recovery forking remains deferred.

## ADR 045 — Defer the goal fork workaround and explain Desktop continuation

After accepting the 2026-11-01 API investigation, the user explicitly chose not
to add a fork-based goal continuation fallback for now. Preserve the research
and existing chats; do not expose a fork action or silently replace goal Resume.
This decision concerns goal recovery, not independent message branching work.

For an unsupported Desktop-owned goal, native EN/RU guidance names Codex Desktop
on the PC as the place to resume/change it and identifies the current Mobile
implementation limitation. Keep state readable and supported server actions
available. Do not describe the native goal API itself as absent.

Repeat the audit after Desktop/App Server upgrades, peer/API changes or the next
goal-transport change. Start with read-only version/schema/source inspection,
then use only dedicated synthetic chats for any required command proof. Record
the new versions, raw outcomes and cleanup before changing capability gates.
See reference/goal-resume-api-audit-20261101.md.

## ADR 044 — System-language labels and attachment-first menu

The next 2026-11-01 user correction places Attach files before Goal, then Plugins.
App-owned interface text uses paired default-English and Russian Android resources,
including descriptions, common actions, states, navigation and accessibility labels.
Keep Android system language selection and fallback; do not add a forced locale.
Source conversation/model/plugin content and controller observation sentinels are
not translated or mutated. Localize sentinels only at presentation boundaries.
Resource parity/format and direct-literal checks supplement native RU/EN/fallback
menu interactions, with Large-text Russian coverage and draft preservation.
The exact blocked work chat is Desktop-owned and its command connection has no
goal forwarding handler. Show actionable PC guidance and preserve the actual
capability gate; ordinary-Desktop resume remains an unresolved integration task.
See reference/system-locale-goal-followup-20261101.md.

## ADR 043 — Goal is an explicit editor intent

The latest 2026-11-01 user correction supersedes ADR 042's chat-options entry and
standalone goal form. Plus → Goal selects the existing mounted editor; editing
from goal details preloads that editor. Keep a visible Goal intent, independent
message/goal drafts and files/settings, durable receipts and explicit replacement
consent. Pause/play belongs to the compact goal row; Delete moves into details.
Refresh is recovery only. A visible state icon does not advertise an unsupported
command: the ordinary-Desktop transport gate remains until actual authenticated
forwarding is proved. See reference/goal-composer-mode-20261101.md.

## ADR 042 — Create a goal independently of the connected tray

Chat options always expose Goal. A known empty writable session advertises the
additive canCreate flag, keeping old v1 action lists compatible. Create uses a
distinct goal mutation with an empty-goal revision, explicit user origin and
durable receipt. It must not overwrite a concurrent goal or become a chat prompt.
The editor and existing detail actions preserve the independent message draft,
queue and attachment state. Existing activation/pause semantics remain unchanged.
The installed ordinary Desktop still has no goal forwarding handler; do not
remove its truthful capability gate or claim parity from synthetic checks.
See reference/goal-creation-20261101.md and ADR 023.

## ADR 041 — Active action summaries do not split by outcome

The user's later 23:03 Desktop comparison supersedes ADR 035's conservative
standalone exception for ordinary failed/unknown tools in active Desktop views.
Group by the existing trusted tool type/marker, independently of outcome. Keep
singletons behind a descriptor as well so a closed summary does not send command
previews. Preserve first-event keys, content-bound references, bounds and explicit
body loading. Images, questions, user/commentary and child navigation remain
separate boundaries; unsupported types are not guessed from command strings.

Active native tool headers omit generic success/failure prefixes. Actual status,
command/output and exit code stay in the existing independently opened details
and accessibility state. No event is deleted or outcome rewritten. Completed
legacy grouping, composer/queue, pending input and the separate live footer keep
their existing behavior. See reference/active-history-outcomes-20261031.md.

## ADR 040 — Recovery verification follows a growing history without dispatch ambiguity

Do not require an idle transcript to recover a queue message. After a complete
identity scan, inspect the fresh prefix until the previous complete ordered head
is reached. Compare immutable item/user identities, not mutable output bodies.
Keep the 200-page, 32 MiB and ten-second bounds and fresh complete queue checks.
This is a bounded observation, not an atomic cross-client transaction.

Persist a verification-only recovery phase before inspection, then clear it and
stamp the attempt before calling the delivery adapter. An incomplete preflight
returns the existing known queue-conflict refusal; v0.11.21 clears it safely.
Only a potentially dispatched write needs delivery-unknown quarantine. Exact
source-scoped queue receipts can settle the matching uncertain journal entry;
payload conflicts, other commands, active writes and source changes cannot.
See reference/queue-recovery-progress-20261031.md for evidence and boundaries.

## ADR 039 — Accepted user journeys are an independent regression baseline

Transport changes must preserve accepted actions across supported input shapes.
A capability flag or negative test reflecting a new restriction cannot silently
retire an existing positive workflow. Require production-adapter contract outputs
in native state/Compose tests, exact executed-case receipts and a versioned feature
baseline checked against the change's base. Full CI uses the shared queue and
also checks lazy-history, project-create and pending-confirmation profiles for the
same APK/source. Preserve separate gates for unknown contexts, live integration
and original reference fidelity. See feature-regressions.md for the incident and
the check commands. This changes test policy, not production behavior.

## ADR 038 — Reconcile queue claims before explicit recovery

Queue refresh uses exact native queue and UserMessage.clientId evidence to
resolve saved uncertainty. Negative evidence needs complete stable history and
fresh complete queue; incomplete reads never authorize replay. Receipt metadata
is scoped to paired device/thread/source and lets Android clear the matching
uncertain operation without posting it again. A sixty-second quiescence period,
bounded/coalesced reads and explicit recovery preserve the existing writer path.
Legacy source-less claims require authenticated local PC maintenance; no phone
credential is forged. Explicit restore rechecks evidence and persists its recovery
identity before writing. Supported image/file text edits retain all trailing
native input, original context, neighbors and collaboration settings. Opaque
context and in-flight messages stay protected. See
reference/queue-delivery-reconciliation-20261031.md for provenance and limits.

## ADR 037 — Completion push only after the session queue drains

A completed turn is a candidate, not proof that queued session work is finished.
The Desktop/catalog queued hint can lag the native queue and coordinator handoff.
The PC observer holds a bounded per-chat candidate for at least one five-second
poll, then uses the existing read-only shared-queue operation, including native
and Desktop pending/dispatching rows. Only a known empty, complete queue and the
same completed idle state permit enqueueing a completion event. A subsequent turn,
input request, lost subscription, source change or stop invalidates the candidate.
Queue read failures may retry the same candidate for at most thirty seconds;
restart does not replay candidates. Completion/status patch ordering is retained
until runtime becomes idle. Multiple quick completions coalesce to the latest.
Input notifications never wait for queue verification. Existing ciphertext,
relay/FCM behavior, permanent pairing and APK remain unchanged. The fresh queue
read and remote Desktop enqueue are not atomic; this does not promise to cancel
a notification already handed to the relay when new work is submitted afterwards.

## ADR 036 — Explicit project chat creation

Native New chat actions in project folders and the current chat header call only
POST /v1/threads. Its additive createThreads capability is independent of history
and commands. A fresh native project/read and existing project catalog resolve the
project ID and trusted roots; an optional source chat must still belong to that
project. The first existing local root becomes cwd; all native project roots are
sent as runtimeWorkspaceRoots. The phone supplies neither paths nor permission or
model overrides. Only this explicit action reaches the narrow thread/start method.
No turn is started, existing chat resumed, or Desktop window navigated. A narrow
thread/name/set writes the default New chat name and materializes its empty
rollout, with project/name readback before acceptance. This makes an empty chat
resumable after the creating connection closes, without a dummy user prompt.

The durable operation journal saves the resulting thread summary. Android saves
the creation ID before dispatch and reuses it after a lost HTTP acknowledgement
or app recreation. A lost native acknowledgement cannot be correlated by an
upstream nonce and remains uncertain without redispatch. A different project
cannot replace that unresolved operation. Known refusals can be dismissed, and
ending an uncertain check explicitly permits a new operation after list review.
Prior per-chat drafts/attachments stay under their original IDs. A late result
offers Open rather than overriding a newer selection.

Creation uses the existing persistent session-server fallback. This does not
establish cross-process writer sharing for a subsequently Desktop-opened chat;
existing Desktop sessions keep the already accepted coordinator path. See
reference/project-chat-creation-20261031.md for audit and acceptance boundaries.

## ADR 035 — Live Desktop action outlines

On 2026-11-09 the owner retired `view=grouped` from the mobile HTTP contract.
The current Desktop view covers both completed and active turns.

Extend the PC wrapper with capability-gated `view=desktop` for active turns.
Keep the existing `view=grouped` contract unchanged for older APKs. Follow the
audited Desktop grouping taxonomy: omit reasoning from the transcript while
keeping published current progress; separate assistant commentary and interactive
boundaries from contiguous known tool runs. Ordinary typed MCP/dynamic tools
carry an additive `groupable` marker; unknown/failed tools remain standalone.
No private arguments, upstream renderer or new writer operation is introduced.

Use content-bound group references and first-event live keys. Refresh active
indexes within two seconds even if summary metadata stays unchanged. Retain
unchanged reachable native bodies across root updates; changed references load
only through expanded rows. The compact activity view excludes tool previews so
polling cannot bypass lazy bodies. Existing budgets, source/device guards,
top-only history paging and completed hierarchy still apply. See
[source/evidence](reference/active-history-groups-20261031.md).

## ADR 034 — Live MCP confirmation through the existing native form

Pending coordinator requests can block an agent without a persisted async
question. Read their bounded human-facing fields from Desktop v11 snapshots and
give described empty-form MCP tool confirmations priority in QuestionPage. The
installed native UI already handles that contract. Keep raw arguments, ambient
metadata and transcript bodies out of the projection. Preserve schema-field
presence even for rejected/prototype names so a required-input form cannot be
misclassified as empty consent. Invalidate request details on patches.

Use epoch/owner/content-bound opaque IDs and exact Allow once/Decline choices.
Revalidate against a fresh owner snapshot, verify device/source immediately
before dispatch, and invoke only follower MCP-response v1. The original owner
keeps its own safety and user-verification checks. Confirm acknowledgement and
request removal, retain the existing operation journal and never send consent as
chat text or persistent permissions. Native request-transition push already
covers these forms; question polling must not duplicate it. Generic approvals,
verification, auth/URL and field-bearing forms remain outside this scoped fix.
See [trace and evidence](reference/pending-mcp-confirmations-20261031.md).

## ADR 033 — PC adapter wrapper for lazy history groups

Move completed-turn projection to a generic read-only LazyHistory wrapper around
the existing adapter. The PC reads small source pages locally, deduplicates them
and caches completed-turn outlines/bodies. Advertised grouped history embeds
closed counts, visible user/question boundaries and final answers. Each opened
work/action group uses a separate authenticated scoped read; no raw hidden pages
are requested by the APK for closed spans. Active work and legacy routes stay
compatible. Bodies aggregate up to 512 nodes within 128 KiB; root/legacy pages
remain 60 nodes. Both caches and simultaneous index builders are bounded.

Content-version opaque references plus stable disclosure keys separate identity
from presentation state. Epoch/generation guards reject stale source/selection
replies. Unknown/partial descriptors remain explicit when a PC index cannot be
prepared, with no eager hidden-body fallback. Global older-turn paging remains
top-only; only a deliberately opened body can expose an internal continuation.
Native body caches are volatile and reused on reopen. Saved outlines and bounded
disclosure keys support offline/restored presentation without persisting a second
full transcript. Tests must cover advertised real HTTP, reverse-list asynchronous
anchors, nested media/detail identity, closed request counts and legacy upgrade.
See [implementation/evidence](reference/lazy-history-groups-20261031.md).

## ADR 032 — Native Desktop conversation hierarchy

The user selects Desktop history hierarchy: completed request/final answer,
downward work disclosure, nested contiguous tool groups and per-command details.
Derive groups from the existing adapter's known titles and completed status,
preserve source keys/order, keep standalone interaction/error boundaries and use
source timestamps only. Save both disclosure levels within the existing bounded
reading state. Existing reverse-list anchor restoration applies to either header.
No wire/cache migration, writer access, Desktop frontend or diff-undo authority
is introduced. Source taxonomy not available in Mobile remains ungrouped. Keep
top-only paging and explicit partial counts; do not imply whole-turn completeness.
See [source trace](reference/desktop-history-groups-20261031.md).

## ADR 028 — Source imageView activity and scoped media

The user's Desktop reference selects a viewed-image disclosure and thumbnail.
Keep imageView as activity with one optional opaque image descriptor. Reuse exact
authenticated item reads and native preview, never synthetic messages, raw paths,
tool argument dumps or Desktop renderer code. Native imageView provenance permits
workspace images in addition to managed roots, under existing path/signature/size
checks. Missing images stay visible. Advance lossy projection markers while
retaining source keys, read positions, pairing, drafts and private byte limits.
See [source and evidence](reference/viewed-images-20261031.md).

## ADR 027 — Encrypted chat identification in native push

The user's 2026-10-31 request supersedes the earlier generic notification label.
Include the source chat title (single line, 240 UTF-8 bytes) and PC observation
time inside the existing AES-GCM event. The notification heading identifies the
chat, its body explains completion/input and its time survives transport retries.
No transcript text is sent, and no title is visible to the relay or Google.
Missing metadata falls back to matching local metadata or a short session ID.
Keep v1 backwards compatibility, expiry, dedupe and exact paired chat routing;
retain separate accumulated notifications rather than replacing other chats.

## ADR 026 — Contiguous native reading window and top-only paging

The user's 2026-10-31 paging correction supersedes ADR 011's inline per-turn
loading controls. A native reading slice stops at the nearest unloaded source
interval; older summaries remain cached metadata rather than misleading visible
continuity. Event pages, older-turn event reads and older metadata are sequenced
through one top boundary with progress/retry and one request per actual gesture.
Stable event keys preserve the reader while rows are prepended. Requests retain
their existing authenticated, bounded, read-only protocol and selection guards.
See `reference/top-history-pagination-20261031.md`.

## ADR 025 — Source question cards and readable answer history

History exposes optional bounded `questions` and `questionReplies` on messages.
Exact native reply envelopes are display-projected into human answers and source
question links; ordinary examples and malformed content stay literal. Pending
question authorization, durable operation IDs and server reply protocol remain
unchanged. Cards open that exact pending form; answered/old cards are read-only.
Skip remains persistent until an explicit card reopening. Scoped acknowledged
answers cover source persistence lag. One controller field owns the open modal.
The native regression caught selectable Markdown intercepting card taps after
Skip; the card preview now uses non-selectable inline text within its click target.

History/timeline cache generations advance to 3, while old offline reply text is
display-normalized without rewriting cache source. Exact generated question-text
duplicates are removed; independent agent prose and source event order remain.
See [the source/evidence matrix](reference/questions-1.2026.293.md). Native tests
and the pinned original's static trace do not establish original runtime parity.

## ADR 024 — Maintainer-operated native push relay

The public native APK uses one product Firebase project. Individual users keep
their own PC BFF and permanent pairing; they do not configure Firebase credentials.
A Cloudflare Worker/D1 relay owns the FCM sender secret. Each BFF signs bounded
requests with its own P-256 identity; an FCM challenge proves phone possession
before that host can send to the token. Event content is separately encrypted
between paired BFF and APK. The relay cannot read session IDs or message content.

Notifications are native and navigate only within the current paired server.
The BFF observes Desktop independently of the phone foreground, without navigation,
restart or writer takeover. Observation limits and uncertain delivery are explicit;
neither initial snapshots nor disconnects fabricate completion. This change does
not imply general background history streaming or Web Push support.

The owner authorized deployment and dedicated sending credentials on 2026-10-30.
The maintainer relay and preview Android client are now configured. Cloud setup,
Google transport and physical-device acceptance remain separate evidence layers;
do not infer receipt from a successful deployment. No paid plan is selected
automatically. See [deployment, retention and test gates](push-service.md).

## ADR 023 — Joined goal row with truthful control capabilities

The user requests Desktop goal behavior within the connected native queue.
The goal becomes the last fixed row of that tray, sharing its frame with waiting
messages and the composer. It does not become a synthetic queue item and is never
reordered, sent as text or replayed with queue messages.

Goal mutations use audited native thread/goal/set and clear through an authenticated
bounded API, control revisions, per-session serialization and the existing durable
command journal. Editing preserves usage/budget and activates the goal. Pausing
does not interrupt the current command. The ordinary message draft stays independent.
Errors retain the editor; unknown outcomes retain the operation ID across restart.

The current ordinary Desktop IPC supports queue commands but no goal set/clear
handler. A dedicated live probe confirmed session_in_use on a direct goal write
to a Desktop-served session. Do not restart/navigate/patch Desktop, hijack its
writer, or substitute agent text prompts. Advertise the limitation and keep those
sessions read-only for goals. Successful direct-server tests are not Desktop
control acceptance. The requested full Desktop functionality remains blocked on
an authenticated native forwarding path. Re-audit after a Desktop update.

## ADR 022 — Project migration membership and complete catalog search

The 2026-10-30 empty-project regression comes from a staged Desktop migration:
native project IDs have changed, project metadata no longer carries the legacy ID,
and saved thread assignments still use legacy IDs while thread/list.projectId is
null. Resolve this through Desktop's explicit
app-server-project-id-by-legacy-project-id-by-host map for the local Codex home.
Ignore other hosts and deleted projects; reject malformed or conflicting local
mapping data. Never infer membership from a matching name or working directory.

Projects search is a bounded server operation before pagination, exposed through
the additive q parameter. Android debounces typing, rejects obsolete responses,
keeps query-bound paging separate from chat selection, and preserves the saved
unfiltered catalog. Read-only live verification found all 43 selected-project chats
across five pages and a project outside the first 20 catalog entries. This requires
no model prompt, Desktop navigation/restart, ownership transfer or phone re-pair.

## ADR 021 — Connected queue exception and image representations

The 2026-10-30 user comparison explicitly prefers a connected Desktop-style queue
over original Android's floating pills. Preserve this scoped exception in the
continuous reference process; do not silently replace the original evidence.
Queue preview uses the native formatted renderer and source-proven attachment
projection, while actions remain separate from message content.

Original Desktop image src is display data, not a filesystem path. The BFF
retains both renderable bytes and localPath and bounds their private admission
and claims separately from the phone response. Queue presence alone cannot prove
attachment delivery: use a new image value and file marker in a dedicated Luna
low test. See reference/connected-queue-20261030.md for source and test evidence.

## ADR 020 — Existing ordinary Desktop peer queue

The latest 2026-10-30 user instruction supersedes ADR 019's direct-server-only
routing. Use DesktopCodex with the existing native coordinator for loaded Desktop
sessions, native Compose UI and bounded session-server reads. No special Desktop
startup, restart, selected-chat navigation or vendor frontend bundles. Retain
direct ServerCodex only for sessions without a Desktop coordinator. See
[the protocol, real evidence and continuing update procedure](existing-desktop-queue.md).

## ADR 019 — Session server authority (accepted design; cutover pending)

The user's 2026-10-30 instruction supersedes owner discovery, Desktop-directed
commands and the separate Mobile queue. See [the current protocol, evidence and
deployment boundary](session-server.md). Earlier ADRs below retain historical
reasoning; they do not authorize using that old production command architecture.

## ADR 001 — Native client and narrow BFF (accepted)

Android uses Kotlin, Compose and lifecycle-aware state. All code/assets ship in the
APK. One TypeScript/Node BFF owns a narrow `/v1` contract, authentication, bounded
projections and a version-isolated Codex adapter. No generic RPC proxy, Desktop
bundle import, web frontend, broker or mandatory container is part of the design.
The first milestone is read-only. Unsupported actions have explicit capability
flags and are not represented by buttons that silently do nothing.

## ADR 002 — Device enrollment before passkeys (accepted for milestone one)

A PC operator creates a random, one-use, five-minute registration secret. Pairing
exchanges it over HTTPS for a device-bound opaque access/refresh session. Access
tokens expire in five minutes. ADR 016 replaces the original rotating, thirty-day
refresh lifetime with a permanent device credential. Tokens are random
platform-crypto bytes; the BFF persists only token hashes.
Revocation is checked on every protected request. Registration and refresh are
rate-limited, including unsuccessful attempts. No credential is embedded in APKs.

Android stores credentials and private snapshots encrypted with Android Keystore
AES-GCM (platform implementation), disables backup and wipes private state on
logout, verified server replacement and explicit revocation. Native account
changes and generic authorization failures preserve pairing. HTTPS certificate
and hostname checks remain enabled. A debug-only loopback transport supports ADB
tests; a release build cannot opt into cleartext or trust-all certificates.

Passkeys are the next authentication change, not a claim of current functionality.
Credential Manager requires an RP domain, HTTPS `/.well-known/assetlinks.json`, the
stable package name, and SHA-256 fingerprints of the actual signing certificates.
The BFF must validate Android's `android:apk-key-hash:` origin as well as RP ID,
challenge, user verification and credential ownership using a maintained WebAuthn
library. Browser registration alone does not establish the Android association.
New credentials still require PC approval or a separate enrollment secret.
See [Android's association guide](https://developer.android.com/identity/credential-manager/associate-apps-and-websites).

## ADR 003 — One bounded cache per boundary (accepted)

Codex owns history. Android has one private cache, scoped by server ID + account
epoch + schema version, with a 24-hour snapshot TTL, at most 20 chats, 10 turns per
snapshot, 5 MiB total persisted state and 2 MiB visible history. Drafts and selected
chat are in the same store; a schema mismatch clears disposable snapshots while
retaining only compatible preferences. Older pages are view-local, not a second
persistent transcript. A snapshot is visibly stale until revalidated.

The BFF keeps one in-memory prepared-tail cache, bounded to 32 sessions / 16 MiB.
Working, waiting and queued sessions stay watched even with no phone connected.
Unused idle entries expire ten minutes after their last activity/reader release.
Eviction never deletes Codex history or invalidates a response already returned.
Full local IPC acquisition, if required, is measured separately from mobile bytes.
History pages contain ten *turns*, at most 128 KiB; per-message previews are capped
and report truncation. Heavy outputs are not silently inlined. A missing upstream
paging capability is reported, never disguised with a fabricated next cursor.

List loading and history are independent. Recent metadata is sorted upstream by
last update and paged ten at a time; priority is deduplicated separately. Native
activity completeness is a capability, not an assumption about `loaded/list`.
Conditional GET avoids unchanged payloads. Reconnect fetches current list/tail,
not a historical event backlog. Requests are deduplicated, bounded and canceled;
late responses are guarded by identity/generation. Automatic retries are finite.

## ADR 004 — Lifecycle and background execution (accepted)

The PC observes Codex independently. Android refreshes only while STARTED; a new
foreground interval revalidates bounded snapshots. Saved selection/drafts survive
process death. Errors retain displayed messages and offer a local retry. There is
no permanent foreground service, hidden audio or always-on phone socket.

Push is an optional future provider integration, configured separately from builds.
FCM requires a project and server credentials; it is disabled without them. Payloads
may carry opaque navigation IDs and event kinds, never chat text. Future recording
uses an explicitly user-started microphone foreground service only when necessary;
deferred uploads use WorkManager. Neither can promise execution after force-stop.
Visible working/loading/recording views can hold the screen with a device setting.

## Scope and compatibility

API major is in the path; additive fields are tolerated. Incompatible schema,
pairing namespace or server identity clears private cached data before rendering.
ADR 015 makes the legacy accountEpoch field a stable host namespace; changing
the native login no longer clears the phone's compatible saved view.
APK versionCode is monotonic. Upgrade/rollback must preserve the signing key;
release signing is external to Git and CI secrets are optional for debug builds.
The Codex adapter detects capabilities and fails closed on unknown IPC versions.
The original observation milestone provided no write access to working sessions.
Subsequent composer support follows ADR 005 and the separate mobile queue follows
ADR 009. Native Desktop queue editing, approvals and push remain separate changes.

## ADR 005 — Familiar native chat and owner-directed composer (accepted)

The native UI follows the web companion's mobile layout: a dark neutral canvas,
right-aligned user bubbles, unboxed assistant replies, native Markdown/code and a
compact rounded composer. Dark/light/system is a persistent device preference.
The app keeps its own identity and ships all UI locally. It does not import or
execute Desktop frontend bundles. Existing signing identity and encrypted schema 1
are preserved; additive defaults allow upgrading without repeating device pairing.

Models, reasoning efforts and installed enabled plugins come from Codex. Selection
is per conversation. Default/Plan was exposed in preview 0.2; ADR 006 removes that
internal control from the native UI. Sending goes through the discovered
Desktop owner; there is no independent resume/start fallback for an unavailable
owner. Stop targets the observed active turn. Read paths remain read-only.
The BFF durably reserves an operation before dispatch. A lost/unknown outcome
never silently replays, including after a process restart. Android persists the
exact pending operation and requires explicit review of uncertain delivery.

Files are explicitly selected with Android's Storage Access Framework, including
multiple documents in one picker interaction, and uploaded
through authenticated bounded requests, and referenced by opaque IDs scoped to
the device/account. Up to four files can be attached in Android, 2 MiB each. PC
copies expire after 24 hours and are not permanent document storage. Expired or
failed files remain visible as errors until removed/reselected; new sends never
silently omit them. The nginx ceiling is 3 MiB; the BFF retains stricter per-route
limits, including 128 KiB and 16,000 characters for a message.

Originally, dictation used Android SpeechRecognizer with the configured system provider first.
An available on-device engine is the fallback when no configured service exists.
The configured provider may perform network recognition. The
user explicitly starts, finishes or cancels it; results enter the editable draft
and never send automatically. No provider means an honest local error. The BFF's
voice capability remains false because it does not provide transcription itself.
ADR 010 supersedes this dictation path after a physical-phone failure despite
microphone permission; the older synthetic callback check did not test real audio.
See [Android SpeechRecognizer](https://developer.android.com/reference/android/speech/SpeechRecognizer)
and [document access](https://developer.android.com/training/data-storage/shared/documents-files).

## ADR 006 — Remote navigation and visible work (accepted)

Use the pinned original Remote, existing PWA adaptation and OpenChamber interaction
patterns documented in [the reference audit](remote-design-reference.md). The header
contains navigation, a compact recent-chat switcher and overflow. Full navigation
owns projects and device settings. A compact editor expands in place; named plugin
chips remain visible and removable, and one sheet owns model/reasoning effort.

New sends omit collaborationMode and retain inheritThreadSettings so the existing
Desktop owner preserves its actual mode. Never reinterpret already pending legacy
requests, whose payload and operation ID must continue to match durable receipts.
No permission control is invented from collaboration modes.

Projects use explicit saved Desktop assignments and native IDs/metadata. Native
projectId is not yet populated for every older conversation; working-directory
inference would misclassify chats. Metadata paging stays bounded and reports source
unavailability or scan limits honestly. Activity consists of source reasoning.summary
and bounded tool statuses; reasoning.content and full outputs are excluded.
Observation retains its no-resume/no-start/no-read-mark boundary.

## ADR 007 — Phone reference, questions and explicit tool inspection (accepted)

The user's actual Remote phone screenshots are the visual reference for the black
canvas, floating header pills, compact input and question card. OpenChamber phone
screenshots define the activity interaction: collapsed status/count, one compact
row per source item, and details opened by selecting that row. No reference code,
assets or private screenshot content enters the APK or fixtures. Project labels
come from actual membership; unavailable host metadata is omitted.

Preview 0.4 placed model/effort, plugins and file selection in the **+** sheet.
This was a local design choice, not an observed original menu. ADR 013 supersedes
it as a fidelity rule. The editable field remains mounted while expanding and
collapsing. Multiple selected files
share the existing four-file, 2 MiB-per-file limits. Selection errors remain
visible after valid files are added. Dictation originally used the phone's
configured speech service; ADR 010 replaces that implementation.

Question discovery follows Desktop's pending-question semantics: only its latest
active turn can supply pending forms. At most ten summary turns identify that
turn; an actual owner active-turn ID or running/waiting phase can override the
independent reader's persisted interrupted status. Completed historical forms
are not pending input. The selected active turn contributes its first thirty
items and, if needed, its latest twenty items, within a combined 4 MiB source
admission budget. Reads are sequential, coalesced and cached for five seconds.
Overlapping windows prove contiguous receipt coverage. If a middle is omitted,
only forms in the tail can remain pending: a head-only form may already have an
answer in the omitted section. The page explicitly reports truncation and does
not claim every unanswered source form is available.

The 64 KiB page holds at most twelve questions with twelve choices; question text
is limited to 2 KiB and each choice to 512 bytes. Clipped form content disables
answering. Answers are at most 4,000 characters, target the existing owner and use
a separate durable operation receipt. Source question IDs resolve accepted user
or steering receipts even when summary/item merging changes their array order.
Skip is local dismissal, persisted on Android within the account/chat/question
boundary; it does not send a cancellation to Desktop. Accepted answers remain
acknowledged while source persistence catches up; uncertainty requires explicit
review before a new submission. Question dictation fills the local answer draft
and never submits automatically.

The newest history page may supplement only its latest turn with one twenty-item
tail read, admitted up to 4 MiB. Source IDs and accepted steering receipts are
deduplicated before retaining at most four chronological text messages, prioritizing
the first and latest user messages and latest other messages. Failure retains the
readable summary and marks truncation. History stays ten turns / 128 KiB; older
pages remain summary-only.

Tool details are a separate authenticated, on-demand read for the exact thread,
turn and item. The adapter searches only that turn's newest twenty items, admits
at most 4 MiB of source and emits at most 64 KiB of JSON. Command text is capped at
12 KiB and published output at 32 KiB, with further clipping for JSON escaping.
Only allowlisted terminal text/exit status, published MCP/dynamic text and file
diffs are projected. Arbitrary arguments, raw reasoning and non-text resources are
excluded. Missing or unsupported detail returns an explicit unavailable state.
Android caches at most four details for sixty seconds in memory, always revalidates
an opened item, and clears them across chat/account/background boundaries. These
outputs are never added to the persisted transcript cache.

The read transport has a separate 16 MiB frame ceiling. The 4 MiB admission
budgets above apply after a source page arrives; they do not assert a smaller
native transport response or a complete source-history scan.

## ADR 008 — Source-linked subagent inspection (accepted)

Use the native direct-parent filter with `sourceKinds: [subAgentThreadSpawn]` and
explicit parent metadata. Validate every returned child's parent and source kind
so an ignored native filter fails visibly instead of leaking unrelated chats into
the list. The runtime behavior is checked separately from the older pinned schema.
Each page is twenty metadata rows / 64 KiB; acquisition admits at most 1 MiB after
the bounded read frame arrives. Source status that is not loaded is unknown, not
idle or completed. Discovery does not subscribe every child or prefetch transcripts.

Child selection uses existing bounded history/activity reads without acquiring
execution ownership. All child commands are denied before owner dispatch in this
preview. Native UI offers an explicit parent return and keeps at most four parent
reading frames within an eight MiB encoded budget. Only bounded parent metadata
and scroll anchors persist beside normal encrypted snapshots. Switching ordinary
chats, logout and account changes drop the obsolete path. Newer API fields remain
additive; older clients keep their normal conversation behavior.

Scroll anchors increase save frequency. Cancelling a superseded save is normal
coroutine control flow, not a storage failure. A real failure remains visible
until a successful save. Every EncryptedStore instance shares a process mutex:
AtomicFile readers can otherwise remove another instance's unfinished `.new` file.
The application is single-process; this does not promise interprocess locking.

## ADR 009 — Published live work and a separate mobile queue (superseded in part by ADR 011)

The selected chat's existing activity snapshot carries an optional compact
progress headline derived only from published `reasoning.summary`, capped at
240 UTF-8 bytes. Current-turn `subAgentActivity` and `collabAgentToolCall` events
provide participant IDs and event kinds; each clickable participant must also
match validated direct-child metadata. At most twenty distinct participants are
returned, with the latest observed event for each ID. Event wording is separate
from current owner phase: a past start event does not establish that the child is
still running. Discovery never loads child transcripts or follows every child.
Missing events outside the newest twenty items, missing metadata or clipping
produce explicit truncation. Activity admits at most 4 MiB of native items plus
the existing 1 MiB child-metadata allowance and emits at most 64 KiB of JSON.

Opening a participant uses the existing child-history navigation. Preview 0.6
retains the child write boundary from ADR 008. The native child panel gates its
composer with `canInteract`; activity-only platform subagents do not establish
that capability, while a legacy explicit collab `spawnAgent` path can. A resumed
owner alone is insufficient proof. No child command is enabled or tested by
assuming all descendants share the parent's write interface.

Activity snapshots have a local projection version independent of API version.
An older APK may retain a full server revision while ignoring newer fields.
After upgrade such snapshots remain available offline, but the first successful
refresh must return a full body before conditional 304 reuse is trusted. Versioning
is per snapshot, so unopened cached chats cannot accidentally inherit the upgrade.
An HTTP 304 validates the cached projection and advances its persisted freshness
at most once per hour during ordinary polling. This keeps the offline cache's
24-hour retention tied to observation without rewriting it on each poll.

The conversation footer reserves the editor's measured height before allocating
space to activity, participants, the queue and question controls. Supporting
content scrolls within the remaining area below the floating header; the expanded
queue has a smaller height cap while the IME is visible. Send and Stop have explicit
48 dp targets. UI acceptance checks full bounds and actual two-line text layout;
partial visibility alone does not establish a usable editor.

`delivery: queue` explicitly stores a follow-up in a private BFF queue identified
as `source: mobile-pc`. `delivery: now` and omitted delivery preserve the existing
immediate owner-directed behavior, including exact older pending requests. The
mobile queue does not read or replace Desktop's own queue. Its follower protocol
accepts a replacement array without an audited compare-and-swap append; applying
a stale copy could overwrite concurrent Desktop changes.

Queue entries retain the exact message selection and attachment IDs. They are
scoped to the host pairing namespace and device; revoked/expired devices lose
their queued content during maintenance. ADR 015 supersedes the former rule that
an account change deletes the queue: it now retains and pauses those rows. A thread holds at most twenty entries,
a device at most eight queued threads; encoded pages are at most 128 KiB, all rows
at most 1 MiB, the on-disk file at most 4 MiB and receipts at most 10,000. Text edits
and reordering require the current revision. Message operation IDs share the same
durable payload binding across queued and immediate delivery, so changing delivery
with the same ID is a conflict rather than another send.

The worker considers at most eight threads per maintenance round with rotation,
requires an authorized device and observed resumed idle owner, and rechecks before
dispatch. Older queued threads acquire bounded status observation after restart;
unknown/busy owners remain queued. A durable `dispatching` reservation precedes
the owner call. Lost acknowledgements and interrupted reservations become
`uncertain`, block later entries for that thread and never replay automatically.
Failed/uncertain entries require user review/removal. Concurrent edits cannot
change a claimed message, and one unavailable owner does not block other ready
threads.

The legacy native start protocol has no serializable atomic idle precondition.
Desktop can start a turn between the final BFF idle check and the targeted native
request; native `turn/start` can then steer that newly active turn. The queue
reduces this window but does not promise atomic after-current-turn delivery or
ordering against independently submitted Desktop messages. Queue acceptance means
durable storage on the PC, not acknowledgement of a delivered model message.

Pause/resume is a revision-protected, persistent queue operation. Mobile Stop
pauses remaining mobile entries before the owner interrupt, even if that interrupt
later fails. Initially Resume required an actual queued row. The 2026-10-30
candidate makes pause/resume thread-scoped so an empty paused queue can resume,
with the same revision and receipt protection. Desktop Stop is not an audited pause event
for the separate mobile queue; pause it explicitly from Mobile when needed.
The pause applies to this account/device's chat queue and cannot withdraw an
already claimed or in-flight owner request; its outcome still requires verification.

## ADR 010 — Recorded dictation through the PC (accepted)

Replace the Android SpeechRecognizer path with foreground AudioRecord capture.
Microphone permission does not establish that an OEM recognition service works;
the physical phone returned ERROR_CLIENT even with permission granted. Earlier
synthetic RecognitionService callbacks tested draft routing but never audio capture.
The main draft and question answer share the same capture and transcription state
machine. Feedback reports recorded duration and measured level. Finish is single
shot. The 2026-10-31 user request supersedes the original total sixty-second cutoff:
capture now stops after sixty consecutive seconds of measured near-silence, or
explicit Finish/Cancel. Long audio uses private temporary cache and bounded WAV
parts through the same API; see [the long-recording audit](reference/long-dictation-20261031.md).
User-initiated recording runs in a microphone foreground service so capture can
continue while the user switches apps. Stop from its recording notification
requests transcription for the original draft. Leaving that target releases
capture and prevents late result insertion.

The sole format is canonical WAV, PCM16 little-endian mono at 16 kHz, 250 ms through
sixty seconds and at most 1,920,044 bytes. A device must support that format; do not
mislabel another sampling rate. This is a per-upload-part bound, not a recording
duration limit. Audio remains in app-private temporary storage through
explicit Retry and is discarded on cancellation. Text is appended only to its
original editable target; transcription cannot send a message or start a model turn.

The additive `dictation` capability exposes `POST /v1/dictation`. Keep API v1's
legacy `voice: false` field for older APK compatibility. The dedicated request has
a longer timeout than history reads. The PC adapter obtains its existing ChatGPT
authentication and workspace routing through audited local reads, then calls the
fixed HTTPS transcription route used by the installed original client. The phone
supplies neither a provider URL nor PC credentials. Managed network requirements
and unknown routing constraints are rejected explicitly until supported. This
version-sensitive adapter is not a generic RPC or HTTP proxy.

The BFF bounds audio, response, concurrency and receipt retention and revalidates
device/account authorization before dispatch and return. Receipts keep a payload
hash and successful text in RAM for five minutes. Concurrent identical requests
coalesce; different payloads cannot reuse the same ID. A failed operation permits
explicit retry, with no automatic provider replay. Restart loses this temporary
deduplication but cannot cause chat delivery. No recording or transcription is
written to BFF storage or logs. Existing three-MiB reverse-proxy limits suffice.

Acceptance separates real AudioRecord transport on the isolated emulator, native
UI and mock transcription over authenticated BFF HTTP, and a known spoken WAV
through the real service. A device microphone and its acoustic environment still
need physical-phone verification; synthetic callbacks cannot substitute for it.

## ADR 011 — Ordered work; native queue integration remains gated

A read-only comparison of an actual conversation reproduced lost chronology:
the four-message projection dropped intermediate commentary, activity was rendered
before all assistant text, and a named child completion became an anonymous event
with unknown status. A child's random nickname also differed from its Desktop
task label. These are projection defects, not missing source events.

The additive timeline capability exposes one source-ordered page per turn. It
reads at most thirty native envelopes (four MiB) and returns at most sixty entries
within 128 KiB. Multiple participants share the available event budget while slots
are reserved for later source entries. Source cursors are bound to thread and turn;
an older cursor means more real events, not a fabricated summary continuation.
Only explicit paging reads earlier work. Initial history remains ten summaries.
Messages, tool rows and subagent lifecycle events are interleaved by source order.
Raw reasoning and arbitrary tool arguments are not exported.

Child labels prefer the source task path. Links require metadata proving the
direct parent relation. Lifecycle events remain distinct from a child's present
runtime phase, and multiple events for one child remain separate history entries.
Exact thread/items/read was verified for an old command and child notification
without changing the reader's loaded-thread set. Command details now use that
bounded exact read instead of searching only the newest twenty items.

Android merges overlapping source pages by stable event identity. It retains an
older reading window when a new tail no longer overlaps and offers Load latest;
following the latest tail permits replacement. Only the bounded latest page is
persisted for offline display. Parent navigation retains the loaded window and
event scroll anchor. Account changes invalidate all pending reads and caches.

The installed native source exposes per-item thread/queue operations. An isolated
test added one message through that API; the existing Desktop owner consumed it
and produced the exact Luna reply without a reader resume, explicit turn start or
Desktop navigation. This proves native consumption on the tested installation,
not synchronization of Desktop's visible queue or its coordinator cache.
It supersedes the assumption that the only available queue operation replaces an
entire Desktop array. Legacy paused records must remain explicitly recoverable;
an upgrade must neither send them automatically nor discard uncertain deliveries.
Active Send now and mutation recovery remain subject to separate behavioral proof.

The subsequent owner-directed claim returned null while a verified thirty-second
test tool was still running; native consumption occurred thirty-four seconds later.
The native item ID was correct. Cached renderer evaluations enabled the queue gate,
but they do not prove its current in-memory value. The installed coordinator can
retain an empty queue until its own transport emits queue/changed or a trusted UI
subscription explicitly reloads it. The named-pipe status subscription does not do
that. No supported enqueue/refresh method on that boundary was found. Consequently
the real adapter keeps sharedQueue false; mock acceptance cannot enable it. Existing
mobile rows and their paused state remain intact. See shared-queue-audit.md.

## ADR 012 — Source-backed message attachments

The real source audit found native local-image parts from both Android and
Desktop, inline image data, and the exact generated Desktop file-description
prefix. The prior projection discarded those parts and exposed that prefix as
user text. User text stays plain: a general Markdown renderer is not the repair.
Only the complete generated prefix with source evidence is separated from the
authored request. Ambiguous text and ordinary file mentions remain unchanged.

Messages carry at most eight opaque attachment descriptors. Binary inspection
re-reads the exact native thread/turn/item, validates its identity and resolves
only the selected source reference. There is no arbitrary file or HTTP proxy.
Local media must belong to supported attachment storage with canonical-path and
reparse checks; inline images use their source bytes without fetching remote URLs.
The response is capped at eight MiB, validates supported image signatures and
rechecks current device/account authority before returning a Buffer. Source
inspection does not resume, start, navigate, acquire ownership or mark a chat read.

Android uses native image decoding with bounded source dimensions and a sampled
1024-pixel edge. At most two reads and sixteen MiB of encoded image/file bytes are
retained in memory; background/chat/account changes invalidate late responses.
An explicit file-open action grants read-only access to one private temporary
export. That file must survive the handoff to a reader; returning, expiry,
identity changes and the next process start revoke or clear it. Credentials and
PC paths are never supplied to another Android app.

Previously sent BFF files must not expire as if they were unused draft uploads.
An operation pin protects them during dispatch. Accepted or uncertain delivery
retains the original file; confirmed refusal leaves ordinary expiry in place.
Retained files count toward existing quotas. A one-time migration grace gives
legacy entries twenty-four hours for source-backed retention, without renewing
that grace on every restart or blanket-retaining all abandoned drafts. Source
observation can retain only an existing upload with matching account and path.
Already deleted originals cannot be recovered by a client presentation change.

Both history and timeline projections have client migration markers. The first
refresh after upgrade ignores a revision saved by an older APK that discarded
attachment fields; saved text remains usable while offline. Tests distinguish
projection/security, native rendering/external-reader lifecycle, verified real
source bytes over HTTPS, and physical-phone behavior.

## ADR 013 — Original composer evidence before fidelity claims

The original Android ChatGPT Remote/Codex composer and queue are the target for
appearance and interaction, subject to explicit user requirements. An unopened
model menu was previously treated as evidence for our `+` menu choice. Candidate
UI checks verified that choice, not equivalence to the original. Those claims are
withdrawn; the cached APK is an authentic static reference only.

The maintenance procedure and state matrix define acquisition, observation,
prototype and release evidence. Pin package bytes, publisher and versions. Capture
the original's opened selectors and all observed queue actions with an exact
runtime profile; build a native prototype and compare matching states before
claiming parity. A package update, PWA adaptation, Desktop source or successful
candidate test cannot silently replace that baseline. Missing original evidence
remains unknown. No extracted reference code/assets are distributed.

The offline `reference` command reuses existing Android Build Tools to inspect
every base/split, reject inconsistent trust/identity and compare inventories.
It never installs, downloads, changes a baseline or claims runtime/UI acceptance.
The real shared-queue gate remains disabled: original queue equivalence also
requires observed PC/Mobile synchronization and queued-item actions without
Desktop navigation or an ownership workaround. This change establishes the
maintenance process; it does not repair the runtime composer or queue.

## ADR 014 — Source-backed composer controls with explicit integration limits

The user explicitly prefers decompilation and reconstruction over screenshot-led
design. Verified package -> component/action/state tracing -> independent native
implementation -> behavioral prototype/tests -> supplementary visual comparison
is the required order. Uncertain decompiler output and server-enabled branches
must be recorded rather than guessed; missing original runtime prevents visual
parity claims, not completion of independently verifiable reconstruction work.

The fresh verified ChatGPT Android 1.2026.293 package contains a current-value
model chip and a contextual effort-first menu followed by a Model submenu.
Implement that discoverability in native Compose, replacing the unobserved
placement under attachments. The chip's visual constants come from the pinned
static analysis; the accessible touch target remains at least 48 dp. Catalog
entries and supported efforts come from the host, not a hardcoded model list.
Failure of the independent plugin catalog must not hide working model choices
or silently drop selected plugins. Selected unavailable plugins can be removed;
otherwise sending fails before dispatch with the draft preserved.

Queued messages appear as compact pills above the editor, with contextual actions
in the source-observed order. Bounded scrolling protects the editor and IME at
small sizes. The existing PC-backed Mobile queue remains honestly identified;
matching its presentation does not establish shared Desktop queue integration.
Text editing preserves the original queued files/settings and unrelated draft.
The traced `fdk` handler writes the selected queued text into the shared input,
and `mjp0` saves through its edit context. Therefore queue editing must use the
main composer, replacing the earlier separate dialog. Keep an explicit edit
context with the row ID and original revision; save/cancel restore the independent
draft. Dictation must target that exact edit context and never spill into the
independent draft after cancellation or navigation. Queue payload editing remains
text-only under the current BFF contract; files and model settings stay attached.

Desktop's inherited collaboration mode can override top-level model/effort. An
explicit send with changed choices conditionally updates those two settings on
the existing owner, preserving its mode, instructions and permissions, verifies
the same owner/account/settings, then dispatches. Observation never updates them.
Known conflicts preserve an editable draft; unknown acknowledgements retain the
operation without replay. The two native calls are not an atomic transaction:
a subsequent Desktop setting change can race dispatch, and an accepted settings
update may remain even if the later send fails. Do not claim stronger guarantees.

The native prototype and emulator checks establish candidate behavior. Original
runtime remains unobserved because the downloaded package is ARM64 and the
isolated acceptance emulator is x86_64. Publish this boundary, and do not label
the result pixel-perfect or interaction-equivalent until matching original
runtime states are actually captured and compared.

## ADR 015 — Pair the phone to the PC host independently of Codex login

The user explicitly removed account-bound pairing on 2026-10-29. Preserve the
existing host namespace, devices, refresh credentials, uploads and operation
receipts when the native account changes, including at BFF startup. The legacy
API field accountEpoch stays stable for old APKs; optional sourceEpoch in auth
schema 1 tracks native changes independently. New installs use a random host scope.

Clear source caches, reject in-flight responses with 409 source_changed and pause
saved mobile queue rows before switching source. A claimed queue row rechecks that
pause before automatic dispatch. Access expiry and explicit revoke remain 401.
Already paired phones are authorized to use this PC's current Codex account.
Deployment no longer aborts merely because the account differs; private backups
and credential/queue/upload preservation checks remain mandatory. Older BFF
rollback is not safe without an explicit migration because it restores revocation.

## ADR 016 — Permanent device credential with recoverable access refresh

The user's 2026-10-29 rule is one pairing for the lifetime of the phone key and
server installation. Retain a random 256-bit device credential, hashed at rest,
without rotation or expiry. Short access tokens and enrollment secrets remain
five minutes; explicit device revocation remains available. Preserve legacy key
hashes and host scopes, including old expired but non-revoked records. Never revive
revoked devices. API v1 uses a year-9999 numeric sentinel for refresh expiry.

Lost refresh acknowledgements can be retried after restart using the same stable
credential. A stale cached reply cannot return an access token superseded by a
later refresh. No plaintext permanent credentials are persisted on the server.
Android retains the encrypted key and pending refresh operation after generic
401/refresh failures. Only explicit revocation or verified server replacement is
terminal; retries remain bounded and command receipts still prevent replay.
Initial pairing must finish saving its response before it counts as established.

R03's native preservation run exposed cancellation while reserving a refresh ID.
A repeated foreground poll can cancel the private write after the ID changes in
memory. Reusing that ID must persist it again before network dispatch; a non-null
in-memory field is not proof of disk commit. Keep the same ID and permanent key,
and gate this boundary with controlled cancellable storage in JVM and native tests.

An older deployment erased real registrations. The later preserved record was a
revoked test probe, not proof of phone access. Do not claim recovery of lost keys:
if either end was already erased, one new pairing is required after the fix.

## ADR 017 — Continuous source and runtime acceptance for the bottom chat block

The user requires continuing alignment with the original, not a frozen redesign.
The entire bottom block and its dependencies follow the recurring workflow in
`original-composer-maintenance.md`. A new APK, rollout or conflicting original
capture reopens affected states even when candidate tests pass. Preserve accepted
evidence independently; bind reviews to package, runtime profile and exact APK.
The `composer-acceptance` command rejects missing/changed proof, unknown states,
stale checks and mock evidence substituted for live queue integration. This checks
record integrity/completeness; human or agent comparison still judges the UI.

The four 1.2026.293 user captures correct an earlier interpretation of ADR 014:
the current model/effort belongs on the expanded action row, while the collapsed
editor has one row. Its popup retains the IME. The recording strip replaces the
visual editor while the same input connection and draft selection stay alive.
Source trace and runtime captures remain separate evidence. Unknown density,
font scale and missing original gestures prevent a complete equivalence claim.

The latest user requirement to reproduce original interaction also corrects our
earlier undifferentiated Finish control. The pinned source distinguishes Stop
recording (INSERT_TRANSCRIPT) from the explicit Send arrow (SEND_PROMPT), through
`r8w.e -> fq7/25 -> g5w -> uaw.F -> z0w.a -> wxv.v`. Stop remains insert-only;
the explicit arrow uses the ordinary send/queue path after successful insertion
for the same main draft. Duplicate taps are ignored. Failure, overflow, retry,
cancellation and target changes clear send intent. Questions and queued-text
editing keep their separate explicit submission controls and insert-only voice.
Original error/retry behavior is not yet observed; record this recovery boundary.

This does not enable service-speed, permission editing or the shared native queue
without their owning source/contract evidence. Do not add cosmetic enabled controls
or publish an original-equivalent verdict while those differences remain.

The next speed increment traces `epm -> jq0/22 -> fm2/3 -> k6c -> kfk` for an
opened Remote thread. Normal is a null selection; Fast resolves to the catalog's
actual fast/priority ID, not a fabricated `fast` transport value. Flex disables
changing speed. The BFF now observes only the service-tier scalar from the matching
owner and offers a separate journaled partial-update endpoint. A dedicated live
GPT-6 Luna/low chat verified HTTP changes to priority and back to default without
navigation or a turn. Model/effort conditions and readback preserve unrelated
settings; there is no native atomic service-tier compare condition. Original
submenu gestures and permissions/shared-queue integration remain separate gates.

Permission observation now keeps the matching owner's bounded current policy and
next-turn overrides privately, with only preset enums exposed to Mobile. Named
profiles and nonstandard policies stay Custom; source/requirement failures stay
unknown. The original's legacy reviewer allowlist is not sufficient to interpret
the installed Desktop's newer autoReview/allowedPermissionProfiles requirements.
Observation therefore filters conservatively and leaves canSelect false. The
original OpenedThread picker stores a local choice and applies it on submission;
do not convert this read increment into an immediate settings mutation.

The subsequent submission increment adds that native per-chat choice and bounded
`MessageRequest.permission`. The owner/requirements are rechecked at dispatch;
inherited/unchanged requests carry no policy overrides. A changed preset explicitly
sets the source-backed approval/reviewer/sandbox and clears a named profile. It
waits for idle rather than changing an active turn by steering. The Mobile queue
retains the selected preset with each message; its text editor cannot change it.
This is still separate from the disabled shared native queue. A real loopback BFF
request on the dedicated GPT-6 Luna/low chat produced the expected reply with
on-request/user/read-only recorded in its saved execution context; the original
test settings were restored without Desktop navigation. This verifies the actual
submission path, not original Android menu appearance or an atomic dispatch race.

The 2026-10-29 feedback follow-up adds a read-only goal pill and measured peak
waveform feedback; see reference/composer-feedback-20261029.md. Idle submissions
now use a claimed, empty Mobile lane without creating a queued row. A definite
pre-dispatch busy refusal may enqueue; lost acknowledgements cannot. The user's
explicit responsive exception keeps the approval control before the model name.

### Shared transport candidate, 2026-10-30

The native source queue requires a common running app-server for timely cache
notifications. Reusing its persisted files from independent stdio processes is
insufficient. A private loopback bridge to the existing managed daemon is prepared,
using Desktop's traced process-local WebSocket override. It is opt-in, rejects
browser origins and unaudited daemon versions, and does not own a queue or restart
the daemon. No Desktop bundle, global environment or phone registration is changed.

Successful native two-client add/delete/notifications and an observer probe are
not Desktop acceptance. The real shared-queue gate stays false pending an approved
idle Desktop reconnection and owner-coordinated Send now/race checks. Same
`clientUserMessageId` does not deduplicate raw simultaneous native steers. Compact
queue rendering is independently testable; its fallback source remains disclosed.
See `shared-queue-audit.md` and `reference/queue-feedback-20261030.md`.

## ADR 018 — Original history before customization

The 2026-10-31 user correction explicitly selects Desktop-style downward preceding
work disclosure. Its control precedes the revealed source events and retains the
clicked viewport position; tail-follow yields to this explicit reading action.
This supersedes the earlier control-after-work layout only. It changes no wire
contract or source ordering. See `reference/downward-disclosure-20261031.md`.

The user's 2026-10-30 priority is the conversation history. Follow
`original-history-maintenance.md`; the shared-queue gate and Desktop-reconnection
decision remain separate. Native source-order projection is retained. A completed
turn can disclose its preceding work before the final answer; running, interrupted
or unknown turns stay explicit. Never hide a later user boundary. Partial windows
use an incomplete count rather than a fabricated original total or duration.
Disclosure keys are bounded and saved with the existing history position so child
navigation/return can preserve the source event anchor. This is presentation state,
not another transcript cache or permission to execute a session.

Source-traced width fraction, separate image tiles and stronger copy control follow
the pinned reference. Native HTTPS links retain exact destinations including
balanced parentheses; nested formatting does not turn into visible markup. The
2026-10-30 user-link regression corrects the earlier plain-user-text decision:
user bubbles use the same native formatted-message renderer, including supported
links and entities. Literal code remains literal; source text is never rewritten.
Files/images retain bounded
authenticated reads and explicit previews. All code/assets are independently
implemented. Original image gestures/context menus and aggregate loading remain
unconfirmed; passing native tests alone cannot close those fidelity gaps.


## ADR 029 — Streaming file admission without accumulated-history quotas

The reported 32-entry device scope confirms that sent history exhausted a Mobile
quota, not an upstream file service. Supersede ADR 004/005's four-file/two-MiB
native admission and the accumulated 32-file/32-MiB/256-file upload ceilings.
Use scoped retryable 512-KiB chunks, overlap comparison and whole-file SHA-256
before exposing an Attachment. Keep source/device checks, server-generated paths,
retention pins, sent/uncertain history, unused-draft expiry and no automatic send.
Native sizes are Long; eight descriptors follow the existing message contract.
Every file remains whole quality for Desktop src plus localPath model input.
The existing private queue/read/claim/recovery budgets remain explicit independent
transport limits, not evidence of an upstream file-size policy. No thumbnail-only
replacement, file dropping or alternate queue may hide a rejected native enqueue.
See reference/attachment-transfers-20261031.md and the streamed-attachments change.


## ADR 030 — Header status with independent context and account quota

The user's explicit placement preference adds native status in the three-dot
header menu beside Subagents, not the composer/model menu. Show a summary on
opening and a separately scrollable details sheet with refresh. The later
2026-10-31 user correction keeps context only in details; the short menu shows
remaining quota. The later 2026-11-08 correction makes this menu percentage-only.
The expanded sheet owns the live reset countdown, showing days, hours and minutes
together beside the absolute reset date. Round only a partial final minute, then
split the full interval; do not round whole days or hours. Unknown/elapsed reset
timestamps stay explicit in details and cannot imply restored quota.
Use existing
read-only Desktop observation for latestTokenUsageInfo.last.totalTokens and
modelContextWindow; never sum lifetime token spend or assume a window by name.
Read account/rateLimits/read without reserve exposure or reset-credit mutation.
Return only bounded period percentages/reset times, never account IDs, credentials,
upsell/reset-credit objects or transcripts. Validate the source account and retain
existing host/source response checks. Context and quota can independently be
unknown. Do not infer permission or reset recovery from a displayed percentage.
Status is ephemeral in Android, cleared on selection/source/lifecycle changes;
late replies cannot overwrite another chat. This is a user-requested custom
header control, not a claim of original mobile layout equivalence. See
reference/session-status-20261031.md.

## Release validation reuse — owner correction2026-11-07

The owner explicitly requested fixing publication taking hours. Publication now
reuses an already admitted APK, while explicit release validation persists phases
with input/output identities and resumes after diagnosed failures. New scoped
native/performance receipts preserve their producer commits; C#-only inputs do not
invalidate unchanged reference Android or benchmark evidence. C# native scope and
server/security admission retain those inputs. Legacy/global-only evidence stays
strict. History identity depends on HEAD and reachable commits rather than tracking
ref names. All required methods, APK/test hashes, iteration counts, raw traces and
final admission remain; a reading-only diagnostic cannot authorize a release.
The measured driver correction preserves identical fast pointer gestures but waits
for stable history instead of a five-second edge event after each gesture. See
reference/release-validation-speed-20261107.md for evidence and limits.
## Question/answer display correction — owner instruction2026-11-08

Retain ADR025's source question cards and durable native reply envelope. In the
Android render plan, show an exact linked answer once inside its readable source
card, rather than duplicating it as a user bubble. Do not infer linkage from text
similarity; preserve unmatched/uncertain/ordinary messages, partial batches and
attachments. A closed or unread source card cannot consume the only readable
answer. Read-only answered details use separately labeled question and answer
sections with a visible divider. The source transcript, API, acknowledgement and
pending-question/draft handlers remain unchanged. See
reference/question-answer-display-20261108.md. Publish the verified client update
under the owner's standing instruction; acceptance remains the owner's decision.
## Impact selection by default — owner decision 2026-11-08

The owner selected the independent testing review's impact matrix as the normal
workflow, with broader server/APK/feature checks only on explicit request. Keep
all accepted tests and widen unknown/shared changes through declared consumers.
Check during implementation; deliver admitted bytes without repeating builds,
functional suites or unrelated benchmarks. Preserve original immutable evidence
and report unselected features as not run. The explicit publication hold remains
active. See [policy](test-validation.md).

## Complete history messages — owner correction 2026-11-08

The owner explicitly rejects unrecoverable message shortening, especially final
agent answers. Remove the inherited 2/8 KiB body previews and page-fitting text
reductions; preserve whole messages across summary, ordered/grouped history and
copy. Lazy groups and top-only paging remain. Read admission has a 16 MiB hard
limit and explicit errors, never a successful shortened body. Existing structured
card limits remain; oversized reply envelopes stay readable as complete ordinary
source text. Projection version changes force fresh reads of older cached bodies.
See [origin, implementation and validation](reference/complete-history-messages-20261108.md).

## Publication resumed and selected native baseline — 2026-11-08

The owner explicitly lifted the publication hold and authorized the current APK
and state-preserving C# PC server update through deliver prepare/publish. Independently
selected Android methods restore a test-only encrypted paired baseline after stopping
the preceding app process. Preserve every selected assertion and each restore receipt.
C# lazy/confirmation selectors retain their dedicated fixture profiles. The delivery
command consumes admitted immutable bytes and does not build or rerun functional tests.

## Bounded media-heavy native pages — 2026-11-08

The reported observer reconnect loop comes from a native item page containing
several inline generated images. Only correlated item reads receive a bounded
64 MiB envelope on the shared proxy; ordinary native frames retain 16 MiB.
Reduce source item counts at the same boundary until the existing 4 MiB page
budget is met, preserving whole events, continuation and source/cancellation
guards. Public history and aggregate index bounds remain. See
[evidence and limits](reference/bounded-native-item-pages-20261108.md).
