# Running, updating and recovering

Locate the existing resources through the [hosting inventory](hosting-inventory.md)
before deployment or network changes. It distinguishes the live Windows BFF and
Cloudflare Worker/D1 from the separate Google VM/C# staging environment.
Check the [current handoff](handoff.md) for the published APK, staged package and
activation evidence. Historical deployment notes do not authorize new changes.
The current standing authorization for compatible PC server updates is described
below and in [the agent instructions](../AGENTS.md#scope-and-authority).

## Current C# production host

The approved C# cutover is complete on8787, preserving `.local/bff` and phone
pairing. Use the thin Windows Bridge/CLI described in the
[production record](reference/csharp-production-cutover-20261107.md).
The local `.local/csharp-production-launch.json` descriptor supplies its exact
`cli` and `settings` paths; pass `--settings` explicitly. Development
`desktop-prepare` and default preview commands target an isolated host on 8792.
Use the installed CLI to confirm actual startup and backend status. The former
Node service is retired. Never start it beside the current owner.
The later [direct-ingress update](reference/direct-mobile-ingress-20261107.md)
selects the current package and adds router-only LAN8787 beside loopback PC
control. The public mobile path has no PC Nginx or Windows portproxy hop.

The owner's later source retirement removes `services/bff`; `bff` now aliases
the protected C# development preview, not production. Administrative wrappers
call the existing loopback C# endpoints; they do not rebuild a Node server.
Read [source retirement](reference/legacy-source-retirement-20261107.md) before
running an old service/migration instruction. Existing private rollback releases
and live state remain protected. The current Bridge update procedure uses
the prior C# package for recovery.

## Automatic compatible PC updates

The owner instructed on 2026-11-14 that completed compatible PC server changes
must be applied automatically, without another confirmation, and clarified the
independent Desktop execution boundary on 2026-11-15. Standing authorization also
covers recovery restart of the installed compatible package. It does not extend
to APK/source publication, cloud/hosting/network changes, startup-policy changes
or destructive/incompatible migrations.

Follow the [restart/update algorithm](pc-server-lifecycle.md) in order. It defines
action selection, matching-evidence reuse, production CLI commands, process
classification, drain/continuity checks, one-use replacement plans, state-preserving
rollback and final readback. Independent Desktop/native work does not require
global idle. Only affected work with unproven continuity requires waiting.
An already correct package is restarted directly when recovery requires it;
documentation-only changes require no runtime action. Packaging alone is not an
installed correction. Preserve the current state, permanent pairing, Desktop,
startup, network configuration and rollback packages throughout.

## Isolated tray development

The [Windows tray guide](windows-tray.md) covers the selected per-user host.
Prepare/test future candidates separately on8792 with private preview state.
Keep the current C#8787 owner, proxy, phone binding and startup protected until
a verified state-preserving activation is ready under applicable authorization.

## Historical Windows service

The selected Windows host is Bridge. The former Node service procedures remain
in the [historical service guide](windows-service.md). A future Linux host would
use the portable C# runtime. [Historical portable service plan](bff-service-plan.md)

## Security verification before delivery

The final `validation run --summary` includes the required security stage and binds
its immutable report to the frozen source and exact delivery candidate. Use
`security` when you need a separate fresh scan. Bootstrap and doctor manage the
pinned scanners. `verify --bff-only` and `android-test` are focused diagnostics.

Freshness is at most 24 hours, shorter at a reviewed exception's deadline.
Rerun validation for expired or changed security inputs. Unchanged compilation
and functional stages can reuse matching immutable evidence. Prepare and publish
perform admission and artifact checks after validation. [Release workflow](test-validation.md)

Unreviewed matches and incomplete scans stop delivery. Inspect only sanitized
location metadata in artifacts/security.json. Do not print native scanner reports
or add blanket path/severity ignores. Review false positives with exact rule,
repository path and value/file digest plus a reason and expiry in
security/exception-policy.json. Public identifiers are not private credentials;
their external restrictions remain separately verified. Actual exposed private
credentials require owner-led revocation, not a scanner exception.

OSV receives only already-validated public package coordinates. Private sources,
unknown runtime resolution, service outages and incomplete pagination fail closed;
retry the fresh check when the dependency service/source is available. Read the
checked-in policy for the exact reviewed exceptions and expiry. Lower-confidence
SAST findings remain visible for review. HIGH warnings/errors and unclassified
errors block.

Do not upload .local/security, downloaded rules, raw scanner output, Git-private
data or live state. Generated source snapshots are removed on normal completion
and handled failures; a hard-killed process may leave owner-only ignored data.
Do not remove any live scan's directory or a caller-supplied path. Existing BFF,
Desktop, proxy, pairing and uploads are unaffected by the gate. Hosted GitHub
settings/scopes/billing are not changed by bootstrap or verification.

`scripts/mobile.ps1 storage-status` reads the
selected BFF's authenticated loopback diagnostics without a Codex connection.
It reports disk headroom and bounded journal/upload/claim counts; it does not
compact, delete, repair, send or resume anything. An unavailable section is not
an empty index. Diagnostics run in a read-only worker with a 32-MiB per-index
inspection budget and bounded memory; larger indexes remain usable by the core
stores and report unavailable counters. SQLite lock waits stay off the BFF event
loop. Counters are observations, not a whole-state snapshot.

The default upload reserve is 64 MiB of currently available disk space, plus
in-flight growth reservations and a small allocation allowance. Set
`CODEX_MOBILE_UPLOAD_RESERVE_BYTES` before BFF startup to another safe integer
of at least 1 MiB; empty/omitted uses the default, malformed/zero values fail
before a state lock or authorization write. This is metadata headroom, not an
individual-file or accumulated-history quota. Another process can consume disk
between probe and write, so actual ENOSPC recovery remains necessary. On 507
upload_storage_reserve or 503 storage_capacity_unavailable, free/check the PC
disk and retry the same selected transfer. Existing bytes, IDs, completed files
and queued/history references remain. Identical overlap retries write no new
bytes and need no successful capacity probe.

Current integration: [ADR 020](existing-desktop-queue.md). Launch Desktop from its
ordinary shortcut and run the BFF normally. DesktopCodex connects to its existing
local session coordinator; no special launcher, restart or selected-chat change.
Native history uses an audited read proxy. Current C# hosting reads Native source
settings through the exact production package configuration linked by
`.local/csharp-production-launch.json`; its runtime is not configured by the
legacy Node `CODEX_MOBILE_PORT`/`CODEX_MOBILE_STATE` environment. The old
`.local/server.config.json` remains a rollback/reference input. The0.167 protocol
audit is in `reference/codex-protocol-0167-20261106.md`; do not revive the old0.164
independent reader. Bootstrap does not alter Desktop or the daemon.
Before replacing BFF, follow the state-preservation procedure below. Restart only
BFF, preserving `.local/bff`, permanent device credentials, host scope, uploads
and command receipts. The BFF follows the ordinary Desktop owner.
Unloaded sessions retain the direct server fallback; a writer conflict fails
without takeover. See ADR 020 for that fallback's verification limit.

PC administration uses loopback. The deployed mobile listener also binds the
explicit LAN interface on port 8787 and admits its configured router peer.
Use separate C# preview commands and state for development. Never stop an
existing web, Desktop, proxy or VPN service to free a port.

## HTTPS on a LAN or VPN

The public Netcraze ingress configured2026-11-07 now reaches C# directly through
the router's HTTPS edge; see its [current operation record](reference/direct-mobile-ingress-20261107.md)
for explicit socket/peer admission, preserved state/startup and rollback. The
earlier [intermediary proxy record](reference/public-netcraze-ingress-20261107.md)
is historical. The existing DuckDNS LAN/VPN configuration below remains a
compatibility path and is independent of the direct public entry.

Use a domain you control, for example `mobile.example.com` (or your own DuckDNS
hostname), with a valid certificate. DNS can resolve to a private LAN/VPN address;
the BFF need not be publicly reachable. A DNS-based ACME challenge can issue a
certificate without exposing this BFF publicly. Configure and reload your existing
proxy only as a separate explicitly authorized deployment action.

The proxy should forward `/v1/` and optionally `/healthz` to the loopback BFF,
restrict inbound networks to the intended LAN/VPN and avoid logging Authorization
headers or request bodies. Do not forward `/internal/` or expose Codex IPC/RPC.
The BFF does not trust arbitrary X-Forwarded-For headers for rate-limit identity.
Unknown login credentials consume a failed-attempt budget per socket peer. Valid
phones/live enrollments use independent credential-scoped admission, so failures
from another caller behind that proxy cannot block their pair/refresh operations.
Native account reads happen only after local login admission. Forwarding headers
remain irrelevant to PC admin authorization; do not enable unrestricted proxy trust.
All private paths are authenticated even when reached directly on loopback.

Set the Android server field to the HTTPS origin only, with no credentials, path,
query or fragment. Release Android requires normal platform certificate/hostname
verification. The non-debuggable preview distribution retains only the existing
exact loopback/emulator cleartext origins; all remote origins still require HTTPS.
For tests, `adb reverse tcp:8788 tcp:8788` reaches an isolated synthetic BFF; it is
not a production tunnel to Codex.

### Optional shared web origin

This example is for a separately authorized deployment. The same origin can
serve the web app at `/` and this BFF at `/v1/`. Enter `https://companion.example.com` in Android,
without a `/v1` suffix. The web app keeps its own passkeys and cookies; Android
continues to use its separately paired device session.

After explicit deployment authorization, add
[`deploy/nginx/mobile-location.conf`](../deploy/nginx/mobile-location.conf) inside
the existing HTTPS `server` block. The example assumes Docker Desktop can reach
the PC's loopback BFF at `host.docker.internal:8787`; verify that from the actual
proxy container first. Do not add a trailing slash to `proxy_pass`, because it
would remove the API prefix. Preserve the existing root location, TLS certificate,
LAN/VPN restrictions and web authentication locations. Do not route by User-Agent.
The fragment forwards Bearer credentials and strips unrelated cookies/admin headers.
It publishes only `/v1/`; PC administration and health remain local to the BFF.

Back up the current virtual-host file outside the nginx `*.conf` include pattern,
validate a candidate with `nginx -t`, install only the added location and reload
gracefully. Test the root against its previous response and `/v1/session` without
a token (expected 401 from the BFF), then pair a temporary device, verify a
query-bearing API request and revoke that device. Never log the enrollment secret
or returned tokens. An nginx 502 on `/v1/` means the BFF upstream is unavailable; it must
not redirect to the web sign-in page. Remove the location and reload to roll back.
An nginx reload does not start either upstream server. Existing BFF and web
launchers must still be running; host reboot/startup management is separate.

When recreating a shared proxy, preserve the BFF `/v1/` location and any internal
Docker DNS alias used by the existing VPN route in the deployed runtime definition.
An omitted alias can resolve through public DNS to the LAN address, outside a VPN
outbound's permitted internal network. Verify that original VPN path separately:
a successful loopback HTTP probe does not establish phone/VPN reachability. Restore
the proxy identity before replacing working VPN rules or restarting unrelated VPN
connections. Keep deployment backups outside nginx's `*.conf` include pattern.

For an authorized proxy deployment, allow the current chunk requests to reach
the server. Uploads use resumable 512 KiB chunks in bodies below 1 MiB. The
server keeps its separate limits for ordinary bodies and message requests.
The single-request JSON upload route was retired. Download streams through the
current authenticated metadata and body routes. [API limits](../contracts/README.md)

## Native chat and composer

Appearance defaults to dark. Settings offers dark, light and system themes; changing
appearance preserves the selected chat, credentials and drafts. Install signed
updates over the existing package, without uninstalling or clearing application data.
The BFF refreshes capabilities for already paired devices; no new enrollment is
needed solely for a compatible backend/APK upgrade.

The dark chat uses a black canvas and floating header controls. Tap its title to
switch recent chats, or the left navigation control to browse projects and open
Settings. A project subtitle appears only when explicit source membership exists;
the app does not invent a host name from the connection URL.

Open an existing chat and tap the current **model · effort** below its input.
The contextual menu lists supported reasoning levels first; **Model** opens the
model catalog. The displayed values apply to the next submission. Use **+ →
Plugins** for up to eight installed enabled plugins. Named plugin chips can be
removed individually. A plugin-catalog error leaves model selection available and
keeps selected plugins visible; remove unavailable selections or retry loading
before sending. The input expands in place when the keyboard opens.
New messages inherit the session's collaboration mode. There is no
Default/Plan switch in the Android composer.
Sending, stopping and queue changes use the existing Desktop coordinator when
present. Opening settings reads its current values. For an unloaded session
explicit settings interaction may connect the direct fallback. History and
background refresh never resume a session. No permanent Desktop-binding footer
or manual chat opening is part of this workflow.

Message, queue mutation, answer and stop requests use a dedicated 50-second read /
55-second total Android timeout, with connection retries disabled. The BFF grants
55 seconds of socket inactivity only after command authentication and validation,
then restores its 15-second ordinary timeout. Request-body, authorization and
observation budgets are unchanged. A timeout remains an unknown outcome with the
same operation ID; it never implies permission to send again automatically.
The current sample proxy uses a 60-second read timeout. Previously deployed
30-second configurations still impose that shorter ceiling until their owner
updates them; installing an APK or restarting this BFF does not change nginx.

The microphone records audio directly in the app with Android microphone permission.
An Android speech recognition provider is not required. **Finish** stops recording
and sends the bounded WAV to the paired PC BFF, which uses the signed-in Codex
ChatGPT account's transcription service. PC account credentials stay on the PC.
The result is inserted into the editable message or question answer; it is never
sent as a chat message automatically. This is dictation, not a voice conversation.

Recording lasts at most sixty seconds. At that limit capture stops and waits for
**Finish** or **Cancel**. **Cancel** preserves the original draft. A transcription
failure offers explicit **Retry** of the same recording or **Discard**. Audio stays
only in bounded memory and is discarded when leaving its chat/question, switching
accounts, backgrounding or closing the app. Successful transcripts enter the normal
draft. The BFF keeps short-lived in-memory receipts, not audio files; restarting it
can make an explicit retry transcribe again but cannot send a message.
If the draft is too long, shorten it and tap **Insert transcript**. The completed
text stays in memory and this action does not request another transcription.

The PC needs the current BFF and a usable ChatGPT sign-in. Unsupported capture
formats return a specific error. The fixed transcription route
is version-sensitive and may be unavailable under managed network requirements.
Other local microphone/file errors offer **Dismiss** without initiating a request.

Tap **+ → Attach files** to open Android's document picker. Select multiple files
there, then confirm the selection once. Upload progress and failures remain
visible beside the draft. Android permits eight attachments per message. The
current APK and BFF stream files in 512-KiB chunks without a total-file upload
quota. Too many or unreadable selections produce a visible message;
successful files do not erase those selection errors. Unsubmitted private copies
expire after 24 hours and are removed by a periodic sweep. Copies associated with
accepted or uncertain sends remain at their original path for chat history.
Sent history no longer consumes a draft quota: the former 32-file/32-MiB and global 256-file limits are removed. A failed upload offers Retry; confirmed chunks resume with exact-byte verification. Explicit removal cancels unfinished bytes. An expired file must be selected again. Actual PC disk exhaustion reports 507 and never deletes sent files. The shared Desktop queue still has independent serialized-context and row observation bounds; upload success is not a promise of unlimited native queue capacity. See reference/attachment-transfers-20261031.md.

Historical images appear outside the user text bubble, with consecutive images in
two-column rows. A single image uses a larger trailing tile. Tap an attachment to
preview it. **Open in another app** shares a local copy of the loaded preview with
an installed reader. Preview is limited to 8 MiB.

For an available attachment or file link, select **Save to phone**. The matching
PC server provides the filename and exact size. Confirm with **Choose folder**
and select a destination in Android's document picker to stream the file there.
Saving streams the complete file independently of preview and requires an
authorized, readable source file. Updating the APK refreshes older cached
projections so existing chat attachments can appear without pairing again.

If acknowledgement is lost, Retry checks the same recorded operation. A command
with an uncertain outcome requires checking the chat on the PC and explicitly
confirming that review before another send. Do not clear app/server state merely
to retry: it contains the pending operation's duplicate-prevention identity.
The durable journal is bounded to 10,000 operations and fails closed when full;
it is not automatically reset in a way that could replay old messages.

### Server queue and Stop

New busy follow-ups use the native session-server queue. An empty idle queue
delivers immediately and reports **Sending**, then history after acknowledgement.
Waiting rows share one container joined to the editor. Tap a row for the message
and its attachment names. The row menu offers eligible actions to edit text,
change order, remove the row or send it now. During active work Send now steers the
observed turn; while idle it starts the next turn. Acknowledgement uncertainty
requires explicit review and never triggers automatic resend.
**Edit message** opens that row in the main input with an editing indicator.
The send control saves the edit; **Cancel** returns to the independent draft.
Native queue rows do not snapshot model/effort/permissions: those selections update
the session's subsequent-turn settings. Pause is not supported by this native
contract and must not be simulated with an independent Mobile dispatcher.
**Stop** interrupts the observed active turn on the server. It is not a promise
to pause all queued work. Preserved older Mobile rows remain an explicit recovery
lane and are never silently migrated or replayed. Clients must share one server
for live shared queue state. See ADR 019 for the remaining non-atomic edit/delete
race; two raw clients do not prove real Desktop UI acceptance.

### Questions and activity details

When a current active-turn question has adequate receipt coverage, **Answer question** opens its
card. Select a choice, enter optional answer text, or enter a freeform answer.
The draft is saved separately from the chat message. **Send** submits that answer
through the session server; it requires a current readable active-turn question.
**Skip** persists a local dismissal for this account, chat and
question, so refresh or app restart does not restore it. **Close** only hides the
card and allows reopening. Neither sends an answer or cancels a server request.
The question microphone fills its editable answer, leaves the main composer alone
and requires explicit **Send**. A failed read preserves saved content and disables answering
until refreshed. Answer delivery has its own durable retry/uncertainty review;
**Refresh questions**, **Retry answer** and the explicit delivery-review action
are available inside the question card. Do not create a new answer to work around
an unconfirmed receipt.

Question discovery checks only the current active turn, not old unanswered forms.
The mobile page contains at most twelve questions and twelve choices per question,
with a 4,000-character answer limit. Missing/unsupported forms are not invented.
Clipped form text or options requires answering on the PC. The leading thirty and
trailing twenty source items may leave a gap; then only tail-local forms have
adequate later-receipt coverage. Older forms may be omitted and the page indicates
incomplete coverage, rather than resurrecting a question already answered in the gap.

Published current-step text appears above the composer when the source provides
it. In the ordered timeline, named participant events appear alongside the actual
comments and tools. Tap a participant to inspect its view-only child chat; Back
restores the parent draft and reading anchor. The event label and last observed
runtime status are distinct.

Current timeline rows show source status directly. Use **Show conversation events**
for a summarized older turn, then **Load earlier events** for an older window. A
disjoint new tail leaves the reading window intact and offers **Load latest**.
Published reasoning summaries appear as ordinary inline text. Completed turns
fold contiguous preceding work behind a count before the final answer; expand or
collapse it without starting execution. Counts cover the loaded events and carry
a plus sign when the source window is partial. Expanded groups and the reading
anchor are retained when returning from a child chat. Active/unknown turns are
not folded. A tool row opens that exact command and available published result. Only one
tool detail is open at a time; command/output sections scroll separately and have
Copy actions. **Refresh** explicitly checks a shown result again. Read errors,
unavailable source data and truncation remain visible.

Each detail response is at most 64 KiB. The adapter reads the exact selected item
with `thread/items/read` and verifies its turn and item identity. An older command
loaded through timeline paging remains inspectable without scanning the turn.
Raw reasoning, arbitrary tool arguments and non-text resources are excluded.
Android retains at most four recent details in memory and clears them on chat,
account or background transitions; command output is not saved in the encrypted
history cache. This inspection never executes the displayed command.

## Pairing and revocation

Start the BFF, then use `scripts/mobile.ps1 pair` (or `scripts/mobile.sh pair`)
on the PC. For an isolated `server-run`, set `CODEX_MOBILE_STATE` to the exact
preview state path before pairing. The default preview uses
`.local/dotnet-preview/state`, while the admin command defaults to the installed
state. Enter the one-use secret into Android within five minutes and keep it
outside APKs, URLs, screenshots, Git commits and support logs.

Pair once. The device credential has no lifetime and does not rotate during
refresh. Restarting/upgrading the BFF, changing the Codex login, long phone offline
periods and lost refresh responses must not require pairing again. Keep the entire
private state directory across deployments. Android retains its encrypted key on
generic authorization/network errors and offers Retry. Explicit logout/revoke,
erasing app data or a full BFF state reinstall intentionally ends access.

Use the current APK with the matching Bridge. Existing non-revoked records keep
their credential hashes and device IDs when the stored state is upgraded.

`scripts/mobile.ps1 devices` (or `scripts/mobile.sh devices`) lists paired devices
on the PC. `scripts/mobile.ps1 revoke <device-id>` revokes one. Android logout
revokes its own session and clears local private state. A lost device should be revoked
from the PC. The local administrative token is separate from mobile credentials.

Windows BFF state is restricted to the current user with an ACL. Unix state is
created with user-only directory/file modes. Store the state on a local trusted
filesystem, not a shared or synchronized project folder. Override its location
with `CODEX_MOBILE_STATE` when necessary.

## Inspect subagents

Open a parent conversation, choose **Subagents** from its header menu, then select
a source-listed child. Each child has its own transcript and activity details.
**Back to parent** or Android Back restores the parent draft and reading position.
Nested inspection retains at most four parent frames; ordinary chat selection
leaves that path. Children are view-only: send instructions in the parent chat.

The list uses actual parent links, not all chats created by an agent. Status can
remain unknown when no current server status has been observed. Refresh updates the list;
the More action follows a real bounded source cursor. Old backends without the
capability show an explicit unavailable message. Reopening the app restores the
selected child and parent metadata, but only the normal bounded saved history,
not every expanded parent page. Changing the phone's server/registration clears
the path; changing the native Codex login preserves this host-scoped saved view.

## Signing, updates and rollback

Private preview builds use `dev.codex.mobile.debug` and the persistent ignored
`.local/signing/debug.keystore`. Rebuilding on this checkout updates that package
without changing its signature. Back up the key outside Git if continuing to use
preview builds on a device. A new machine's newly generated key cannot update
an APK signed on the previous machine.

The separate Android release variant uses `dev.codex.mobile`. Its signing requires
`CODEX_MOBILE_KEYSTORE`, `CODEX_MOBILE_STORE_PASSWORD`, `CODEX_MOBILE_KEY_ALIAS` and
`CODEX_MOBILE_KEY_PASSWORD`. Keep the key and recovery backup in secure storage.
Never regenerate a release key casually. Debug and release packages intentionally
coexist; moving between them is a new enrollment, not an in-place signed update.

Increment versionCode for installable updates. Pair the current APK and PC
API for releases that change both. Roll back a BFF only when the selected
executable can read its matching private snapshot. Auth schema 1 fails closed
on an unknown schema. Preserve compatible Android encrypted snapshots and the
permanent key. Test stored-state upgrades and rollback whenever the schema changes.

Pairing authorizes this PC BFF independently of the current Codex account, per
user instruction on 2026-10-29. Use the current native account; do not block startup
or delete device credentials merely because it differs from the previous reader.
The API's `accountEpoch` identifies the stable PC pairing namespace. Private
`sourceEpoch` metadata tracks native account changes. Existing phone registration
and refresh tokens survive a change. Source-scoped caches and pending replies from
the previous account are invalidated. Saved Mobile recovery rows are paused for
explicit recovery. Short access expiry and explicit revoke remain enforced.

Before a production replacement, verify the intended executable/environment and
fresh read-only native connection. Keep a durable, user-only private snapshot of
devices.json, mobile-queue.json, operations.json and uploads.json, with file hashes
and hashes of retained/pinned attachment bytes. Verify no state changed between
snapshot and stop. Keep snapshots outside Git and never print credential hashes,
tokens or account identifiers. Verify the new lock/listener, stable host namespace,
credential records, queue and protected files after startup. An unavailable source
is a startup error; a different available account is allowed. Do not roll back to
an older account-bound BFF without an explicit migration: it can erase pairings.

Preserve the entire private state, including queue claims, branches, indexed
receipt archives and upload deletion/retention metadata. A SQLite archive needs
a consistent database snapshot. The older schema-one readers reject newer
markers. Keep the last compatible executable with its whole consistent snapshot,
including archives, deletion plans and version markers.

### Source-aware attachment maintenance

`scripts/mobile.ps1 storage-maintain` uses the selected running BFF's loopback
administrator key. It joins the same coalesced pass as the minute timer and
prints only examined/released/retained counts. A pass checks at most 64 refusal
origins and two confirmed source identities, rotating through later passes.
The CLI allows 60 seconds for bounded history verification; if observation times
out, inspect status/retry maintenance rather than treating it as a send operation.
It never sends, resumes, re-enqueues or resolves an unknown message by assumption.

Exact durable refusal can release an orphaned pin left after failed cleanup.
Queue disappearance alone cannot: a completed send may have moved to history.
Stable full-history evidence retains delivered bytes or proves absence before
expiry. Queued/claimed/active, changed source and unavailable/incomplete evidence
keep protection. Observed exact paths are retained even when a different client
references the file. Failed metadata commits preserve pins; recovery's newer
token cannot inherit old proof. Untracked files, old unconfirmed pins without
origin proof and retained history remain protected. This is a conservative
reconciliation tool, not a force-delete or time-based retention override.

### Offline private-state snapshots

`server-backup` and its alias `storage-backup` run the C# offline backup
operation. Both select `CODEX_MOBILE_STATE` and default to
`.local/dotnet-preview/state`. Set the state path explicitly when taking an
authorized production snapshot. The installed binary supports
`CodexMobile.Server --storage-backup` with the same state variable. Set it
explicitly because direct invocation has a different default. Neither operation
starts a server or stops another process. [C# backup evidence](reference/csharp-backup-20261106.md)

Cleanly stop only that BFF first; keep Desktop/proxy/VPN running. A live, stale,
malformed or symlinked `instance.lock` is a refusal, not permission to delete it.
Inspect a leftover lock and its actual owner separately. The command occupies
the same canonical lock while copying, excluding ordinary BFF startup and other
snapshots. Never start an older incompatible executable during this maintenance.

If startup and backup report `.instance-recovery`, a launcher or snapshot may
still be acquiring ownership, or it may have stopped abruptly. Disable any
automatic restart and confirm that all BFF launchers and snapshot processes for
the resolved state directory have exited. The guard's age is insufficient proof.
After confirming exclusive offline access, inspect the exact
`<state-directory>/.instance-recovery` path. Remove it only if it is an empty
ordinary directory. Use a non-recursive directory removal (for example,
`rmdir -- /absolute/state/.instance-recovery` in a POSIX shell). Leave
`instance.lock` for its own recovery checks. If ownership cannot be established
or the guard is a link, a file or nonempty, preserve it and investigate offline.

The output names a generated user-only `.backups/<UUID>` directory and bounded
summary counts. Its private manifest lists exact hashes and logical archive
checksums; do not print or upload it. No credentials/payloads/hashes appear in the
CLI summary/errors. SQLite archives use the backup API after private rollback
recovery/integrity checks; copying a live SQLite file remains forbidden. Completed
attachments must match indexed sizes/available digests. Missing reserved but not
yet allocated transfers and finished deletion plans are recorded explicitly.
Untracked old-account files, pending claim originals and empty directories remain.
No automatic expiry or orphan removal occurs during backup. Existing reserve
configuration also applies to copied growth; disk failure leaves the source and
an unpublished `.incomplete` attempt for inspection. It does not remove old backups.

Accept a snapshot only when its directory has no `.incomplete` suffix and its
manifest says complete. Before rollback, stop the replacement BFF, preserve its
entire state separately, validate every snapshot file against that private
manifest, and restore the whole `data` tree to **the exact original directory**
named by the manifest. Absolute upload paths cannot be relocated by copying.
Never merge with newer state or delete archive/schema markers to make an old
reader start. Pair the snapshot with its compatible executable. `admin.json` and
`instance.lock` are runtime-only and are generated by the new instance, not restored.
Validate host namespace, permanent device records, claims/queues and protected
bytes before allowing writes. No automatic restore, native session backup or
production replacement is provided by this command. Windows directory-rename
power-loss durability remains limited by Node's unavailable directory fsync.

### Historical update incidents

An initial preview 0.10 deployment
used the old account-bound authorization and cleared two registrations after a
fresh native reader reported a different epoch. There was no durable auth backup,
so preservation failed. A later report incorrectly identified the one preserved
record as a subsequent phone pairing. Inspection found that it was an already
revoked temporary probe, with no active phone registration remaining. Neither
migration can recover the erased records. Existing upload files and the queue
pause state were not lost. Count active and revoked probe/phone records separately
when validating deployment; a preserved row count does not prove phone access.

Preview 0.6 adds a schema-1 `mobile-queue.json` in the private BFF state directory.
Keep this file and `operations.json` during upgrades. The queue survives a PC BFF
restart; a dispatch reservation without a recorded outcome becomes uncertain and
is never replayed. A rollback to 0.5 leaves this separate queue unprocessed; return
to 0.6 to inspect its entries. Do not downgrade an APK with unresolved operations.
These incidents explain why current upgrades preserve stored pending payloads
and permanent pairing. Explicit Send now remains a distinct user action.

The first online activity refresh after updating from 0.5 requests a full response
to recover fields the older APK could not retain. Older snapshots remain available
offline; this migration does not erase history, drafts or enrollment.

### Upstream upgrades

For a managed installation, the PC server follows the active Codex executable
when it opens a connection. Run the read-only smoke in isolation after an upstream
protocol change. Reconnection validates the Codex handshake and the responses used
by the adapter. A failed or incompatible exchange keeps source readiness
unavailable. [Earlier native protocol audit](reference/codex-protocol-0167-20261106.md)

## Background and provider configuration

The PC maintains observed active tails without a phone socket. Android suspends
polling below STARTED, then requests current bounded snapshots when visible again.
There is no guarantee of Android work after force-stop; launching the app restores
its private saved state. Doze and physical Wi-Fi/VPN transitions need device tests.
ADB transport-loss tests establish a different, explicitly named boundary.

The BFF connects to the existing native peer under ADR 020. The
[historical transport experiment](tooling.md#optional-shared-app-server-transport-candidate)
records the retired process-local launcher.

Native push uses the maintainer relay configured in `config/push-public.json`.
Each user's PC creates its own signing identity automatically; users need no
Firebase console account or sender key. Preserve `push-v1.json` with the permanent
pairing files during BFF upgrades. Enabling notifications is explicit in Android
settings and requires OS permission. See [push-service](push-service.md) for
deployment, current verification, limits and recovery.
