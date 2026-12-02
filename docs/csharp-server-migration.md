# C# server migration

Source retirement2026-11-07: the owner requested removal of the completed old PC
implementation. `services/bff` is deleted from the working tree. Full regression
and reverse-reader fixtures retain the exact old implementation through a pinned
Git oracle, prepared only in ignored test/build directories. Normal `bff` startup
now selects the portable C# preview, and PC administration is a loopback C# API
client. See `reference/legacy-source-retirement-20261107.md`. The external Worker
and already installed production package/state are unaffected.

Status: the selected PC migration is deployed after explicit owner approval.
C# Server now owns8787 and the existing `.local/bff` state, under the thin Windows
Bridge. Existing queues/journals/attachments and permanent phone keys survived;
authenticated API reads through the existing public HTTPS ingress passed.
See `reference/csharp-production-cutover-20261107.md` for exact current operation,
acceptance evidence, rollback and limits. Historical slice checkpoints below
record their development-time remaining work; they are not the current backlog.

The current APK and Bridge share the [active Mobile API](../contracts/README.md).
Turns and root events use the Desktop projection, and activity uses the compact
projection. Earlier public query variants and their negotiation flags have been
retired. The frozen test oracle continues to cover historical behavior and
persisted-state recovery in isolated fixtures.

Scope correction (2026-11-06, ADR 067): the user explicitly limits C# migration
to the PC BFF and Windows Bridge. Keep the existing Cloudflare Worker on its
current code, with the same D1, Firebase, public origin and tariffs. No Google VM
deployment, new service/port/address or hosting move is part of this goal. Earlier
C# public-relay/VM/transfer work is unselected investigation, not a remaining
release requirement. Preserve C# BFF push protocol and actual integration checks.

## Implementation history and acceptance checkpoints

Complete coherent feature blocks with focused implementation checks, then run
aggregate gates at meaningful checkpoints. Preserve full final acceptance and
report concrete results. Do not assign elapsed-time estimates without evidence.

The C# host currently composes authorization, catalog/status/subagents,
Desktop history and compact activity polling, questions/answers, composer controls,
message/queue/stop operations, goals, chat creation/rename/fork, attachment upload
and media reads, dictation/transcription, PC queue recovery, storage maintenance
and diagnostics/readiness, plus authenticated push registration/delivery and its
independent queue-aware observer.
These are assembled implementations with synthetic/contract evidence, not a claim
of complete real Desktop/APK acceptance. Exact aggregate and reverse-reader
results are recorded in the checkpoint notes; test counts are not completion metrics.

The separate C# public-relay investigation has protocol/SQLite/FCM evidence but
is not selected for deployment (ADR 067). The existing Worker remains production.
The Windows host/package now starts the same C# executable, with isolated8792
preview state, parent-loss drain, native daemon start opt-in and owned recovery.
The CLI and narrow APK remote-launch implementation now share its fixed-app
application port. See ADR066 and `reference/remote-desktop-launch-20261106.md`.
The native settings diagnostic passed; the actual C# API/Core has its own
local native harness and runtime-specific four-profile gate. All four profiles
passed on the preceding frozen checkpoint, archived privately before further
hosting changes. See
`reference/csharp-native-acceptance-20261106.md`. Shared daemon0.167 has an exact
schema audit and real read-only preview reconnection proof; see
`reference/codex-protocol-0167-20261106.md`. Finish current native/security
acceptance for the final hosting tree and the guarded handoff package, followed
by the separately approved cutover.
The ordered work list below is the current backlog. Reference notes record the
scope of their historical checkpoint; their old remaining-work statements must
not be treated as additional tasks or as evidence that later composition is absent.

The final PC-only candidate declares all138 parity requirements (including the
accepted remote-launch additions) verified in its inventory. These declarations
describe the assembled, reviewed candidate; final execution acceptance and the
production handoff remain separate. Freeze this metadata before regenerating
the exact-source aggregate, JVM/lint/security and four native profile receipts.
The evidence inventory now names checks for every route and all78 accepted features.
Each feature retains every exact Node/JVM/native check from the baseline, alongside
the relevant C# method names. Additional desktop routes name actual methods rather
than class summaries. The inventory check rejects missing inherited checks and
unresolved C# methods; bindings identify required work and never mark it passed.
The inventory gate can now pass; its independent pending/empty-check controls
remain mandatory. The guarded handoff still refuses missing/stale aggregate,
JVM/lint, native or security receipts. Final fresh combined receipts, explicit approval and
post-deployment acceptance remain necessary.

## Assembled feature checkpoints

The Windows host uses the published C# server without a Node runtime. See
[hosting evidence](reference/csharp-windows-host-20261106.md) for the same-executable
process tests, private shutdown/open pipe, parent loss, permanent identity, native
CLI budgets/cancellation, path preflight and independent-review corrections.
Prepared packaging is distinct from native UI/source/activation acceptance.

The BFF push bridge and observer now compose all five authenticated routes,
permanent signing/phone keys, encrypted outbox and independent native following.
See [push evidence](reference/csharp-push-20261106.md) for actual legacy state/HTTP/
sealing/observer comparisons, reverse old reader, production queue/source cases
and reproduced review fixes. Public deployment and complete native acceptance
remain separate from this assembled runtime.

The public push relay was also investigated as an independent C# mode, with
private SQLite and protocol comparisons. See [historical relay evidence](reference/csharp-push-relay-20261106.md).
ADR067 excludes its deployment from the goal. Keep the existing Worker/D1/FCM;
the selected PC bridge/observer must integrate with that unchanged external API.
`publicPushRelay` acceptance in the manifest means this retained integration,
not replacing the external runtime or transferring its database.

Upload metadata streaming and offline snapshots now share the portable runtime;
see [metadata/backup acceptance](reference/csharp-backup-20261106.md) for actual
old-state snapshots, large-metadata/UTF-16 persistence and restored-state reverse
readers. No production state or hosting configuration is switched by this block.

Recorded dictation now composes volatile receipts, native credentials, bounded
transcription HTTP and the authenticated API. See
[dictation acceptance](reference/csharp-dictation-20261106.md) for actual legacy
comparisons, request/coalescing/lifetime checks and reproduced review fixes.
Actual native/APK acceptance remains separate from this assembled server block.

Public diagnostics, real HTTP/native/cache/group counters, the explicit polling-
only events response and computed private source/storage readiness are assembled.
See [diagnostics/readiness](reference/csharp-diagnostics-20261105.md) for actual
legacy HTTP comparisons, transport/stream privacy checks and the reproduced/fixed
readiness lifetime review finding. The migration readiness gate is still closed.

Background first-page cache maintenance, source-incarnation-fenced unwatch and
the hosted seed/poll/drain cycle are assembled. See
[background history](reference/csharp-background-history-20261105.md) for actual
legacy cache traces, focused runtime checks and the reproduced/fixed independent
LRU review finding. Later diagnostics composition is above; full native/APK
acceptance remains pending and the running server is not being replaced.

Trusted-PC storage status, read-only bounded metadata/SQLite diagnostics and
source-aware attachment maintenance now compose the same C# runtime. See
[storage acceptance](reference/csharp-storage-20261105.md) for real legacy data,
native history retention, timer/drain ownership and reproduced final-writer and
archive review fixes. Dictation and metadata/backup are now assembled as described
above; actual native/APK parity remains pending.

Explicit trusted-PC queue inspection/restoration now also composes the same Core
and native queue modules. See [PC recovery acceptance](reference/csharp-pc-queue-20261105.md)
for actual legacy route/state comparisons, final admin/device/source authority,
owned cancellation/shutdown and attachment-pin preservation. Later storage
composition is above; complete native/APK migration acceptance remains pending.

Portable saved/shared queue coordination now also has an isolated Core slice;
see [Core queue acceptance](reference/csharp-core-queues-20261105.md). Actual TS
storage and coordinator traces, reverse legacy readers and cancellation/durable
publication regressions pass. Its later runtime/native/attachment-pin and HTTP
composition is described below; full native/APK acceptance remains pending.

General message, queue and stop HTTP now also have assembled C# acceptance; see
[chat API acceptance](reference/csharp-chat-api-20261105.md). Actual Fastify wire/
journal comparisons, production-facade synthetic RPC/HTTP, real upload retention
and a C#-output-to-Android controller bridge are covered. Full native/profile/APK,
full PC native acceptance and migration parity remain pending; this does not permit
a deployment switch.

```text
Android / future clients -> versioned HTTP API
                              |
                    CodexMobile.Server (ASP.NET Core)
                              |
                    CodexMobile.Core (features/ports)
                              |
                    CodexMobile.Infrastructure
                     | native Codex | disk | cloud

Windows tray -> supervise the same C# executable
Console     -> run that executable directly
Linux later -> systemd manages that executable
PC push     -> existing Cloudflare Worker (TypeScript) + D1 -> FCM -> APK
```

Historical media byte reading also has an isolated C# implementation with actual
legacy byte/MIME/error comparisons and no-follow filesystem identity checks; see
[media reader acceptance](reference/csharp-media-20261105.md). Native media
acquisition/retention and authenticated binary HTTP have a synthetic
[attachment API slice](reference/csharp-attachment-api-20261105.md); full native
observation, maintenance, Linux and affected APK acceptance remain pending.

## Ownership

Bounded native event acquisition now also has a C# source/use-case module and
shared observed-attachment retention; see
[native event acceptance](reference/csharp-native-events-20261105.md). Native turn
history, Core lazy indexing and authenticated grouped/desktop HTTP views now also
have synthetic acceptance; see [history/group acceptance](reference/csharp-history-groups-20261105.md).
Active background maintenance/pinning is now composed in the later history
checkpoint. Actual native/APK acceptance remains pending; these modules do not
establish full replacement readiness.

Activity and independent pending-input discovery now also have a C# read-side
slice, including published goal observation and prioritized MCP forms; see
[observation acceptance](reference/csharp-observation-20261105.md). Explicit
answer/consent/retry acceptance is described in separate slices below. General
message delivery is now assembled in the chat API slice; actual native/profile
and APK acceptance still remain pending requirements.

The upload store and retention/capacity state machine now also have a C# port;
see [upload storage acceptance](reference/csharp-uploads-20261105.md). Complete
HTTP/native composition and periodic maintenance are covered by later checkpoints;
metadata growth and backup are now composed as described above; full native
acceptance remains pending.

| Project | Responsibility | Forbidden dependencies |
| --- | --- | --- |
| Contracts | API v1 DTOs and wire conventions | ASP.NET, native source, Windows |
| Core | Authorization, use cases, queue/journal semantics, source fences and ports | HTTP, WinForms, service managers, Node |
| Infrastructure | Private storage, Codex RPC/IPC, credentials, cloud clients | UI, platform startup |
| Server | DI, lifecycle, authentication, thin feature endpoints | Windows UI |
| Desktop | Tray, user login startup, explicit Desktop activation, child supervision | Business rules or alternative queues |
| Tests | Synthetic core/persistence and real HTTP integration | Real BFF, user sessions or credentials |

Do not introduce a generic RPC HTTP endpoint, microservices or a general command
bus for this single-PC application. Keep one shared server composition root and
small feature modules. Platform-specific native transports sit behind ports.
Node remains permitted for repository build/spec/security tooling and comparison
fixtures; it must not be needed by the completed production server or tray.

## Compatibility and evidence

`contracts/server-migration.json` inventories the actual legacy routes and every
accepted feature. The route scanner uses the TypeScript AST, including generic
Fastify calls. `server-cutover-check` intentionally fails while any requirement
is pending. Route implementation alone is insufficient: verified entries need
named old/new contract checks and current native acceptance where affected.
Existing TypeScript, JVM and native tests remain mandatory.

Final candidate inventory declarations are distinct from executed evidence.
After promoting the named parity entries, freeze those inputs and rerun all
required gates. The inventory test exercises an all-verified positive copy and
individually refuses every pending/empty-check route, feature and component;
it must not require the real migration to remain pending forever. The handoff
still requires current source/APK/security/native receipts and explicit approval.
See `reference/csharp-final-acceptance-20261106.md`.

Completed implementation slices so far: SDK/solution separation, private atomic
documents and exclusive lease, permanent device authorization, closed request
parsing, opaque-token HTTP authentication, loopback PC authority and source
response fencing. Native RPC has audited shared-version handshakes, a native
process proxy transport, bounded frames/requests, coalesced connection admission,
generation isolation and uncertain-command behavior. The later source composition
connects identity/account/IPC to status and catalog reads. The initial foundation
had 27 synthetic checks; subsequent slices extend the named gate, without implying
complete feature or migration acceptance.

The separate actual C# process on 8790 passed liveness, private authority,
incomplete-readiness and graceful shutdown checks via `server-preview-check`.
This smoke test launches only the candidate, uses no real Codex and leaves both
existing deployments untouched. It is not native-source or tray UI acceptance.

The receipt slice now has C# command/branch journals and schema-one SQLite cold
archives, with hot JSON schemas 1/2 retained. `server-test` generates real legacy
state through the unchanged TS classes, reads 280 commands and 280 forks in C#,
then has those TS classes read the C# state. Both directions require zero owner
redispatch; five known fork destinations may repeat readback only. The wrapper
must run both halves; an isolated xUnit pass is not this compatibility evidence.
See [receipt acceptance](reference/csharp-receipts-20261104.md).

The account slice adds an owned native stdio reader, bounded JSONL framing,
managed-file fingerprints, local-proxy account synchronization and coalesced
native refresh broadcasts. Credentials stay inside PC infrastructure; remote
shared connections retain their account authority. The real TS validator and
identity adapter produce 17 credential cases and seven identity cases for C#.
See [account acceptance](reference/csharp-account-20261104.md). Later IPC/source
slices compose that infrastructure; complete feature routing remains pending.

The IPC transport slice now selectively tokenizes framed Desktop status without
packing hidden transcript strings, and supplies a portable pipe/socket client
with fixed operation/version mappings, bounded request admission, generation-bound
following and non-replayed uncertain commands. Rich queue claim restoration
preserves UTF-16 and accepted nesting. See
[IPC acceptance](reference/csharp-ipc-20261104.md). Stateful Desktop subscriptions
and owner-command acknowledgements now have a separate C# implementation and
real legacy oracle checks; see [status acceptance](reference/csharp-status-20261104.md).
Full source/API composition and application parity remain pending.

The source slice now composes native RPC/account identity and either Desktop or
session observations behind a shared source/version/generation context. The first
feature path, authenticated GET /v1/threads/{id}/status, runs through this real
adapter, Core query and ASP.NET endpoint. Native preview is explicit opt-in and
default startup remains disconnected. See
[source/status acceptance](reference/csharp-source-20261104.md) for actual legacy
page comparisons, phone-auth HTTP integration and source-before-lease shutdown.
Other feature routes, complete Desktop/session command routing and native
acceptance remain pending; the candidate is not ready for switching.

Read-only catalog and subagent slices now add authenticated project/recent/filtered
chat pages and explicit direct-child discovery. Shared NativeReadJson preserves
legacy hash, UTF-8 and cursor conventions without cross-feature cache ownership.
See [catalog acceptance](reference/csharp-catalog-20261104.md) and
[subagent acceptance](reference/csharp-subagents-20261104.md) for actual unchanged
legacy oracles, bounded caches/workers, phone HTTP, account/304 fencing and review.
History and commands are now composed in later checkpoints; native navigation
acceptance remains pending. Route checks
can record these passing synthetic names while their status remains pending;
named checks alone do not establish the complete migration or permit cutover.

The history projection foundation now supplies native attachment metadata/prefix
proof, messages/questions/replies, published activity, bounded turn selection and
page revisions. See [projection acceptance](reference/csharp-history-projections-20261104.md)
for the actual TS vectors and UTF-16/path review fixes. Later checkpoints compose
native acquisition, media-byte authority and timeline/lazy indexing into the HTTP
host. Actual native/Android acceptance remains required; typed projections and
synthetic checks alone do not satisfy it.

Explicit native tool details now have their Core source port/query, scoped bounded
read, whitelist projection and authenticated conditional HTTP endpoint. Progress,
participant and oldest-first timeline projections also have actual TS oracles,
including pinned first-code-unit task-label casing. See
[detail/timeline acceptance](reference/csharp-timeline-20261105.md). Later event,
media and lazy-history composition is recorded in the separate checkpoints above;
complete native/APK acceptance remains pending.

## Execution and verification cadence

The 2026-11-05 approach review identified excessive fragmentation and repeated
whole-project checks after small server slices. Finish coherent features through
the production API instead. Use focused contract, Core and transport tests during
implementation; broaden them for actual dependency changes or new failures.
Run the complete server aggregate at meaningful checkpoints. Repeat Android
checks for changed public payloads/client behavior or acceptance, and dependency
scanning for dependency/security changes or the final frozen candidate. Existing
accepted tests and final exact-source native/security/cutover gates remain intact.
Do not report test counts as a percentage of migration completion. Track assembled
behavior separately from actual native/APK acceptance and deployment approval.

Pre-cutover work sequence (completed for the selected scope; current evidence
limits are recorded in the production operation record):

1. Complete Windows UI/source/activation acceptance and the existing APK remote
   activation requirement through a narrow platform-host boundary. C# packaging,
   owned EOF/drain and recovery are assembled; keep the runtime portable for Linux.
2. Prove old/new conformance for every manifest entry, complete durable/native
   compatibility and all affected actual APK journeys. Keep security, source
   provenance and repeated independent review current for that exact candidate.
3. Obtain explicit approval of the concrete final cutover, preserve state and
   phone binding while switching, then verify the running result. Do not substitute
   synthetic/JVM checks for real native/phone or deployment acceptance.

The legacy PC server remains a temporary comparison reference. The existing
public relay remains the retained external production service, not a port target.
Port feature boundaries, not one giant translated controller.
Do not mark features verified by setting capabilities false, retaining a Node
sidecar, suppressing errors or dropping assertions.

## State and rollout

Keep devices.json schema 1, serverId and accountEpoch stable. Source account
changes invalidate source state, not pairing. Refresh credentials never rotate
or expire. All state formats need bounded readers, durable publication, recovery
semantics and exact legacy hash compatibility before opening a copy of old data.
Never open the real production state in the candidate.

Use loopback port 8790 and `.local/dotnet-preview/state`; exclude both `.local/bff`
and `.local/windows-tray/preview-state` explicitly. Preview rejects production
ports, linked/overlapping state roots and live leases before it writes state.
Private readiness remains HTTP 503 with `migration: incomplete`; /healthz only
asserts process liveness. No production phone should be rebound before approved
cutover; isolated acceptance uses its own temporary test registrations.

The explicit `Production` deployment mode requires a matching
`ProductionTarget` state/port. Only that exact protected root is exempted;
ancestor/descendant and all other state exclusions remain. Bridge production
settings likewise require their declared primary target, reject linked paths
before host logging, and forward the exact target to the same C# executable.
Production readiness returns the actual legacy source/index status and omits
the preview migration marker; it is operational health, never proof of migration
acceptance. The original handoff is recorded in the
[C# production cutover record](reference/csharp-production-cutover-20261107.md).
Current activation and recovery use the installed Windows Bridge.
See [operations](operations.md).

Run `mobile.ps1 server-lock` when reviewing or updating public package locks.
The first-cutover command is retired. The
[original handoff evidence](reference/csharp-handoff-package-20261106.md)
describes that one-time procedure.
`server-build` and `server-test` use the exact .NET SDK and locked dependencies.
Open `CodexMobile.slnx` for the server and desktop projects. `server-run` is a fixed
isolated development launch; `server-preview-check` starts and gracefully stops
an independent process for smoke evidence. `server-cutover-check` is a refusal
gate, not a deployment command.
NuGet audit failure is an error, including unavailable advisory data. Test results
are private artifacts under `artifacts/server-tests`. Hosted CI may run these
synthetic checks, compilation and security only. Real Codex/device acceptance
and operational switching remain local.

The mandatory security gate inventories all C# projects, performs locked restore
with NuGetAudit=all and checks direct/transitive packages through NuGet's public
VulnerabilityInfo provider. Missing reports, warnings, unexpected sources and
findings block clean evidence. C# source rules have real positive/negative
controls for shell launch, certificate bypass and unsafe binary deserialization.
Platform .NET/OS runtime servicing is separate from bundled package auditing.

## Decisions and references

The explicit capacity continuation now has its own
[Core/native/IPC/HTTP acceptance note](reference/csharp-turn-retry-20261105.md).
It preserves shared durable retry receipts, final device/source/owner/pending
admission and the distinction between known pre-wire refusal and uncertain
dispatch. Other command use cases and full native/APK acceptance remain pending.

The [explicit answer/MCP slice](reference/csharp-question-answers-20261105.md)
adds ordered durable HTTP admission and native one-time consent. Ordinary answer
validation/envelope and its sender contract are ported; the later native-message
checkpoint composes the shared transport. This is not full question/native
acceptance or permission to connect the phone to the unfinished candidate.

The [composer catalog/permission foundation](reference/csharp-composer-foundation-20261105.md)
adds bounded model/plugin acquisition and native policy observation/explicit
override rules with actual TS oracles. It intentionally refuses oversized raw
latest policies instead of retaining an older preset. The later message and
composer slices below compose native dispatch and HTTP controls; the manifest
stays pending until complete acceptance.

The [native message/ordinary-answer slice](reference/csharp-native-messages-20261105.md)
now composes the common Desktop/session sender into question answers. It preserves
rich input and private mode inheritance, adds final writer authorization and
atomic JSONL retirement with bounded complete shutdown. The
[composer controls slice](reference/csharp-composer-controls-20261105.md) now
adds readonly options, explicit coalesced connect and journaled partial speed
changes, with actual adapter/HTTP oracles and real framed writer admission.
The [queue recovery journal](reference/csharp-queue-claims-20261105.md) now ports
private original/checkpoint/reconciliation persistence into Core, with actual TS
traces and reverse readers. Native/shared/legacy queue coordination, general
message/queue HTTP, real native/APK acceptance and the remaining goal stay open.
The [native queue foundation](reference/csharp-native-queue-20261105.md) now adds
readonly identity/boundary delivery proof, lossless rich-input edit preparation,
native/Desktop pending projections and no-follow bounded pending-source reading.
Actual TS oracles and a controlled red run preserve supported context and catch
the initial empty-list and UTF-16 regressions. Queue command/coordinator/HTTP
composition and full acceptance still remain pending.
The [queue command slice](reference/csharp-queue-commands-20261105.md) now ports
Desktop/session enqueue/edit/move/remove/Send now/recovery and original
coordinator admission, with actual adapter/checkpoint/native-frame oracles,
private measured image transport, per-chat native mutation lanes and complete
direct/delegated shutdown fences. Shared/legacy Core queue, command/upload
coordination, message/queue/stop HTTP and complete acceptance still remain open.

This follows the official [.NET Generic Host](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/host/generic-host?view=aspnetcore-10.0)
and [ASP.NET Core route groups](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/route-handlers?view=aspnetcore-10.0).
The HTTP error contract stays `{error,message,retryable}` for API v1 clients.
[MTP-mode tests](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-with-dotnet-test)
use .NET 10's explicit runner selection; console host checks still run directly.

The [goal API checkpoint](reference/csharp-goals-20261105.md) composes goal pages
and the five supported session mutations through Core admission, native writers
and the authenticated API, preserving exact receipts and Desktop limitations.
Actual TypeScript oracles, Kestrel pages, Android controller inputs, restart and
writer/shutdown checks supplement the independently reproduced review fixes.
Later PC recovery/storage composition is recorded in the checkpoints above.
Remaining server/relay/tray features and complete native/APK migration acceptance
are still pending.

The [chat lifecycle checkpoint](reference/csharp-chat-lifecycle-20261105.md) now
composes project creation, rename confirmation and canonical message forks through
Core journals and the native server. It preserves ordered UTF-16 receipts,
supported linked project roots, bounded HTTP bodies and known destination recovery.
Actual old-adapter/Fastify comparisons, Kestrel/native/reopen, paired-phone writer
authority, bounded close and public-contract-to-Android checks cover the corrected
independent-review findings. This is still synthetic/JVM evidence; full manifest,
native/APK parity and final switch approval remain required.
