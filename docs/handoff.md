# Local operation

## Model overload retry and provider-scoped archiving in 0.11.175

Bridge retries confirmed model overloads only while the shared machine setting
is enabled: after 30 seconds, then 1, 3 and 5 minutes, then every 5 minutes.
The schedule and exact-turn receipt survive restart. Manual Retry remains
available with the setting off, including for quiet shared sessions. Android
explains the setting and refreshes an open settings screen every 5 seconds.

The first candidate, 0.11.174, passed impact validation and was installed on
the owner's Windows PC with the existing Desktop, App Server, startup and
pairing preserved. Live qualification confirmed four distinct Luna/low turns,
queue edit and move, ordered Desktop consumption and empty final queue. Archive
then returned `archive_state_unavailable`: the current native provider is
`openai`, which its catalog lists only with an explicit provider selector.
Bridge archive now selects the exact provider from native thread metadata for
both membership reads. The focused archive check passed with the local SDK
10.0.405. The 0.11.174 build is an intermediate installed candidate, not a
retained or published release.

Two quiet test chats remain registered without Push in
`.local/model-overload-retry-174/` pending positive native archive readback.
One has no turns; the other has four completed turns and an empty queue. Their
temporary pairings were revoked and permanent pairing was preserved. Reconcile
only their recorded exact IDs after installing the corrected Bridge. The next
command is `node scripts/mobile.mjs validation plan --summary` for 0.11.175.

## Model overload retry in 0.11.174

The shared machine-wide automatic continuation setting now governs confirmed
model overloads as well as usage-limit recovery. While enabled, Bridge scans
eligible interactive chats and retries the exact latest overload after 30
seconds, then 1, 3 and 5 minutes, and every 5 minutes thereafter. The schedule
and exact-turn command receipt survive a Bridge restart. A successful turn,
user Stop, other failure, changed source/writer or uncertain dispatch ends the
chain. Manual Retry remains available while the setting is off, including in
a quiet shared native session. Android settings describe the expanded switch.

Focused `NativeTurnRetryTests`, `NativeObservationTests`, `server-history` and
the isolated Android computer-setting scenario passed during implementation.
The first full impact run timed out while that scenario waited for an external
setting change; the open settings screen now refreshes every 5 seconds and the
same scenario passed in a focused native rerun. Version 0.11.174 passed local
delivery preflight for APK, Windows Bridge and Apple silicon macOS packages.
Final impact validation, package retention and installed Bridge activation are pending.
The next command is `node scripts/mobile.mjs validation plan --summary`.

## Change a saved computer address without an enrollment code in 0.11.173

The Android address editor only asks for the new HTTPS origin. Bridge verifies
it against the existing pairing and its configured phone address before Android
sends its saved refresh credential. The original profile and device ID retain
drafts, pending operations and notifications. The previous address can be offline.
Windows reads the origin from the managed Setup descriptor. The Mac launcher
accepts `CODEX_MOBILE_PUBLIC_ORIGIN` for the same check.

Impact validation passed for `fb8be315`, including the address-only editor on
the Android emulator. The signed `artifacts/codex-mobile-0.11.173.apk` has
version code 174 and verifies against the 0.11.172 signature. Windows Setup
installed 0.11.173 while preserving Desktop, App Server, startup and pairing.
The installed public HTTPS route confirmed the address and refreshed the same
diagnostic device. Temporary diagnostic access was revoked and live Desktop
qualification passed. The laptop and phone with the changed domain were
outside these checks.

The local APK, Windows Setup and Apple silicon packages are retained under
`v0.11.173`. Activation and readback are in `.local/address-change-without-code`.
On a publication request, run `node scripts/mobile.mjs deliver begin --targets
apk,bridge,macos` for the complete set.

## Edit a saved computer address in Android 0.11.172

The computer details screen lets users change the HTTPS address with a QR code,
pairing link or one-use code from that PC. The app verifies the new host with a
temporary enrollment, revokes that device, then refreshes the saved pairing
over the verified address. The original profile key preserves drafts, pending
operations and notification settings. The old URL need not be reachable and
editing an inactive PC keeps the current chat in place.

Impact validation passed for `9729c464`, including the offline address change
on the managed Android emulator. The signed `artifacts/codex-mobile-0.11.172.apk`
uses version code 173 and verifies against the 0.11.170 upgrade baseline.
The APK is retained locally as `v0.11.172`. The owner's phone and replacement
domain were outside the emulator check. On a publication request, run
`node scripts/mobile.mjs deliver begin --targets apk`.

## Settings from resumed rollouts in Bridge 0.11.171

App Server 0.180.0 can report an active rollout with a second UUID after
the thread ID. Bridge now verifies that filename and the exact thread ID in
its header. Prediction and history reads can recover the recorded model
and reasoning effort from the resumed rollout. The Android APK is unchanged.

Impact validation passed for `bd5fd130`. Windows Bridge 0.11.171 installed
with the existing Desktop, App Server, startup and permanent pairing. Live
compatibility passed and the installed history endpoint returned the exact
recorded pairs for the affected chat, including Astra Ultra. Temporary
pairings were revoked and the diagnostic chat archived. The Windows and
Apple silicon packages are retained under `v0.11.171`. Receipts are in
`.local/bridge-resumed-rollout-171`.

## Machine-wide automatic continuation in 0.11.170

Windows Bridge and Android computer settings share a default-off value stored
on the paired Bridge. When enabled, the worker discovers recent and older
eligible quota failures through the active provider's catalog. The exact
manual continuation action remains in the empty composer and shares the
automatic receipt. Native application context tells the model to continue the
remaining task while the input array stays empty.
Reopening a quiet, unloaded stopped chat still offers the empty continuation.
An older paired client's cancellation remains effective for the exact turn
across Bridge restarts. Manual continuation stays available.

On the previous installed build, both observed Stop and Continue cycles
started a new empty turn. Each model completed with an assistant summary
without another native interruption. Isolated native 0.179.0 and 0.180.0
probes delivered the continuation cue and the previously recorded application
context to the model together. The original prompt remained present once.

Full impact validation passed for `43ac38a9`. The signed 0.11.170 APK has
version code 171 and is available at `artifacts/codex-mobile-0.11.170.apk`.
The APK, Windows Setup, and Apple silicon packages are retained under
`v0.11.170`.

Windows Setup installed Bridge 0.11.170 and retained Desktop
26.1218.14179.0, App Server 0.180.0, and permanent pairing. With automatic
continuation off, a live paired test stopped the exact diagnostic turn,
started an empty continuation, and completed its remaining command without a
new user message. Desktop read back the same interrupted and completed turns.
Live compatibility qualification and the authenticated default-off setting
read also passed. All diagnostic chats were archived and their temporary
pairings were revoked. Receipts are in `.local/bridge-auto-quota-170`.

The installed Codex LB profile omits the short pool window. Continuation
after a real quota reset remains unverified on this profile. The Desktop
composer's empty action after an ordinary completed turn also remains unverified.

Use `node scripts/mobile.mjs validation status --summary` to read the local
admission. The retained `v0.11.170` set is available for a later authorized
delivery.

## Continue after a quota reset in 0.11.169

The Android quota-failure banner opens Status and limits and lets the user
schedule or cancel continuation for the affected turn. The Bridge stores the
request and checks the active quota while the phone is away. OpenAI requires
explicit ordinary-usage permission. For the verified Codex LB shared provider,
the Bridge watches for recovery after observed exhaustion on the same key.
When the current owner verifies the unchanged failed turn, the Bridge starts one
empty continuation with the chat's settings. Codex LB pool recovery can precede
availability for a particular model.

An isolated App Server 0.180.0 run reproduced the terminal quota failure in
`systemError`. After the loopback provider recovered, an empty start completed
in the same chat with the original prompt present once in the model context.

The full impact run passed for `8603a508`. The signed Android 0.11.169 APK
has version code 170. The local APK, Windows Setup, and Apple silicon builds
are retained under `v0.11.169`. The signed, versioned APK is
`artifacts/codex-mobile-0.11.169.apk`.

The Windows update retained the running Desktop 26.1218.14179.0, App Server
0.180.0, and permanent pairing. A temporary paired client verified the
continuation and quota reads over mobile HTTPS. Live queue qualification
passed and the diagnostic chat was archived. The installed Codex LB profile
currently reports the weekly window and omits the short window, so the Bridge
waits for a complete recovery measurement on this provider. The temporary
pairing was revoked.

Use `node scripts/mobile.mjs validation status --summary` to read the local
admission. Review the activation and acceptance receipts in
`.local/bridge-usage-limit-169` for the installed readback.

## Automatic My messages paging in Android 0.11.168

My messages reads the next bounded page as the reader approaches the end of
the list. It also fills a short list automatically, keeps loaded messages
selectable, and pauses on a failed read until Retry. The signed 0.11.168 APK is
published on the stable channel.

## My messages coverage and retry in Android 0.11.167

My messages treats a shortened timeline preview as inconclusive coverage while
continuing to show readable user messages. The retry card represents a failed
read or jump. A genuinely unavailable interval is shown as a neutral note in
the list, and older readable pages remain accessible. The signed 0.11.167 APK
is published on the stable channel.

## Earlier My messages pages in Android 0.11.166

My messages keeps known requests from a partial root and continues to readable
earlier turns and metadata pages. The list retains a coverage warning while
allowing earlier paging and exact selection. An outline that remains unavailable
after a direct read does not discard the known rows above it or the available
history below it. The signed 0.11.166 APK is published on the stable channel.

## GitHub releases in Android Settings 0.11.165

The expanded Updates section and the full update page both open the configured
repository's release list in the browser. The link is available during update
checks and for a current installation. It contains only the repository address.
Android 0.11.165 includes the navigation and attachment fixes below.

## Sent attachment history in Android 0.11.164

The temporary outgoing card now recognizes Bridge's managed upload filename
using the exact upload ID. The confirmed history row replaces the card even
when the bridge puts images and files in a different order. Existing attachment
labels and the chat boundary still participate in matching.

The observed production case was an uploaded image whose native history
included the storage filename with its upload ID and the original message text.

## Static public Bridge updates in 0.11.163

The public Bridge reads its release manifest from the repository's
`bridge-updates` branch and downloads the verified Setup by tag. With no
manifest on that branch, the installed client can read the existing manifest
from GitHub's latest release download URL. The private channel retains its
GitHub release API workflow.

The normal public Bridge publication advances the branch only after the
release is visible and the assets match the prepared package. It reads back
the static manifest before completing delivery. The 0.11.163 release includes
the verified Windows Setup and the matching shared-mode catalog entry.

## Active provider usage in 0.11.162

Chat status keeps the native OpenAI quota read and uses the verified
Codex LB route for a key-only usage request when that provider is active.
The existing mobile status shows separate key and pool limits. Pool windows
follow the key's visibility settings. Key limits show reset times supplied by
the provider. The Bridge reads the existing process or profile key locally.

The regression suite covers both sources, a provider change during a read,
an unavailable key or route, and the difference between key and pool limits.
Check the source admission with `node scripts/mobile.mjs validation status --summary`.
Use the 0.11.162 Setup retained-owner procedure for local activation and read
back the existing paired status endpoint before retaining the packages.

## Bridge retained-owner update 0.11.161

The 0.11.160 Setup inspector timed out on a completed chat that was still
present in the native loaded-ID inventory. The same managed App Server
returned an explicit unloaded watch status and the same completed turn
through its catalog and latest-turn APIs. The retained-owner inspector now
uses that exact bounded observation and rechecks it. The active-turn path
still requires the exact Desktop owner and turn.

The Windows installer test runner exercises the stalled terminal thread
alongside a continuing Desktop-owned turn and rejects changed or unverified
evidence. The installed Setup retained Desktop and App Server during
qualification. The mobile HTTPS acceptance confirmed queue edits, ordering,
model continuity and archive with temporary pairing revoked.

## Bridge history across providers 0.11.160

The installed 0.11.159 feed showed the seven `codex-lb` chats on the paired PC.
The verified managed App Server also listed earlier `openai` chats when the
client explicitly requested all providers. The browsing catalog now takes
that local scope through account changes, including in the index, project
folders, search and exact lookups. Dedicated provider-only mode and operation
admission retain their existing scope.

Use the verified 0.11.159 producer as the local impact base. After activating
0.11.160, verify that known chats from both providers appear through the paired
HTTPS origin. The local runtime handoff records the build and readback.

## Bridge provider chat list 0.11.159

With the managed App Server using `codex-lb`, Bridge 0.11.158 could be ready
while returning an empty chat list over both loopback and the paired HTTPS
origin. The matching native `thread/list` returned seven rows when it
explicitly selected `codex-lb`. The source now supplies that provider filter
consistently for foreground and background lists, folders, search, and exact
lookups. Source epochs and the OAuth command boundary remain in force.

Use the normal impact validation and the matching 0.11.159 Setup. Verify an
existing native-visible provider chat on the installed bridge through the
paired HTTPS origin. The local runtime handoff records activation and readback.

## Bridge shared account switching 0.11.158

A shared managed App Server can select ChatGPT or an accountless `codex-lb`
route while preserving the same device pairing. Bridge verifies the live
Codex profile and provider before choosing the latter, even if a previous
OAuth sign-in remains stored. Switching sources fences pending work from
the former account and returning to ChatGPT revalidates the native sign-in.
ChatGPT quota and dictation remain account features. The dedicated
provider-only installation retains its explicit mode.

The local baseline on Bridge 0.11.156 reproduced a healthy listener with
`codex_account_missing` in the same profile that natively confirmed the
accountless provider. Validate the new package with
`node scripts/mobile.mjs validation run --summary` and use the preserved-pairing
readback on the installed profile after the guarded Windows Setup update.

## Android chat navigation and composer 0.11.157

The chat menu owns text search and the user's message index. The latest
scroll action remains visible while reading older history. Selection uses
the exact message identity while retaining the mounted composer and draft.
The model control is centered between the action groups and remains usable
with a generated suggestion. Explicitly changing the suggestion settings
adopts its text as a draft. The unchanged suggestion retains its verified
turn settings. The settings popup tracks the safe rectangle in window
coordinates after changes to the window size and system bars. An active turn
can load its root before history metadata arrives. A late conflicting root
response preserves the metadata outline already installed by the reader.
The accepted preview shows a short sent status. Once the active turn is
available, the timeline renders the confirmed user message and opens its
attachments even while the history read is delayed.
The npm development graph resolves Miniflare to the project's patched
ws 8.23.4. Remove the override when Miniflare pins a patched version.

## Windows Bridge 0.11.156

Bridge checks releases and compatibility in parallel with separate 90 and
45 second deadlines. The Updates section replaces the combined failure
dialog and compatibility balloons. Setup still requires explicit confirmation.
The separate Desktop mode-change alert remains. The retained Windows Setup
comes from `38c192ba`. Its installation preserved pairing, startup and the
running Desktop and App Server. The installed client read both GitHub sources
in 60 seconds. A quiet shared chat confirmed four ordered turns including
the edited and moved queue items. Android and macOS remain at 0.11.155.
See the [Windows release](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.156).
Use `node scripts/mobile.mjs validation plan --summary` for the next change.

## Joint 0.11.155 release

The retained Android APK (versionCode 163), Windows Setup and Apple silicon
preview share producer `d208990e`. The admitted run passed with nine executed
and nine reused stages. The installed Windows Bridge preserved pairing and
the running Desktop. A fresh diagnostic confirmed four exact turns, including
the edited and reordered queue. One earlier attempt missed the running
catalog entry before enqueue. Physical phone and macOS runtime remain
unverified. See the [release](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.155)
for the public assets and `node scripts/mobile.mjs validation plan --summary`
for the next change. Preserve the producer tag when updating download links.

## Chat settings and queue continuity

The local 0.11.155 candidate (Android versionCode 163) keeps explicit mobile
choices until confirmation and follows the chat on later sends. A confirmed
first message now has an explicit historical marker. The three creation
assertions retain their model, effort and destination checks with that marker.
Queue edits retain submitted corrections after a lost reply. The writer
rechecks the revision during admission. Independent native writes can still
race after the final read because the upstream has no conditional update.

Focused Android and C# checks passed for the handoff, receipt recovery and
concurrent mutations. The impact tests cover isolated composer and queue edits.
Run `node scripts/mobile.mjs validation plan --summary` for current admission.
Use the matching installed readback and four-turn Desktop receipt for the
live verdict. Only the diagnostic pair is used live. Distinct model changes
are exercised with test peers. No physical phone result or publication is implied.

## Shared queue edits and model continuity

The local 0.11.154 candidate (Android versionCode 162) compares native queue
metadata maps independently of key order. The installed 0.180.0 executable
returned 20 serializations of one unchanged isolated queue in 20 reads.
Seven server cases reproduced false conflicts before the correction.
Android now keeps recoverable editor text and distinguishes unsent choices
from prior receipts. The dictation test explicitly selects its pair to check
the existing wire assertion. A separate regression covers inherited sends.

Use `node scripts/mobile.mjs validation plan --summary` to select the checks.
The admission, APK inspection, installed readback and quiet TEST chat
receipts establish separate results. No physical phone result or publication
is implied. Never replay a working chat to diagnose an edit.

## Agent development and build migration

The local 0.11.153 candidate (Android versionCode 161) separates the history
index and screen, controller responsibilities and HTTP operations. It bounds
live reads, preserves escaped table separators and uses satellite resources
for the Windows Bridge. The CommonMark comparison stays in JVM tests. SDK
and package changes require a fresh selection. Keep the 0.11.151 joint and
0.11.152 Android receipts separate.

Start a narrow edit with `node scripts/mobile.mjs dev context history` or
replace history with the affected path. Follow [agent checks](test-validation.md#agent-checks)
and use `node scripts/mobile.mjs validation explain --summary` for the
admission forecast. The final impact receipt, signed package inspection and
installed Setup readback establish the respective results. Local measurements
do not establish hosted CI or physical phone performance. Publication requires
a separate owner request.

## Android chat navigation and validation cost

Android 0.11.152 (versionCode 160) adds local text search, previous and next
request navigation and separate activity and contact indicators. One search
uses the existing 48-read, 30-second and retained-window limits. Hidden group
bodies are not searched. Timing describes observations, not an exact event log.
The Android and tooling changes require no PC service or API update.

Focused selection, cache, forecast and Android checks passed during development.
Use the final impact receipt for the signed APK and emulator results. Physical
phone behavior remains unverified. Keep the 0.11.151 joint release evidence.
For a future change, preview reuse with `node scripts/mobile.mjs validation explain --summary`.
On owner request for this APK start `node scripts/mobile.mjs deliver begin --targets apk`
and use the retained 0.11.152 candidate. This task does not publish a release.

## Delivery recovery, chat history and observation

The local 0.11.151 candidate (Android versionCode 159) keeps independent
validation evidence, resumes interrupted draft uploads and adds a bounded
last-request action. It preserves older reading windows, isolates composer
refresh and reconciles uncertain queue edits. The Bridge rechecks late
catalog entries, rotates active question discovery and keeps unchanged
history validators stable. Focused JVM, HTTP, catalog, Push and synthetic
delivery checks passed during development.

Use the final validation receipt for admission and the signed APK digest.
Check the source-bound readback and quiet acceptance under
`.local/reliable-151/` for the installed version and shared Desktop.
Physical phone behavior and macOS runtime remain unverified. Keep the
0.11.150 rollback package and admission evidence. On a later owner request
for all three artifacts, start with
`node scripts/mobile.mjs deliver begin --targets apk,bridge,macos` and
check the retained tag before preparation. This work does not publish a release.

## Reuse verified builds on a later publication request

Delivery tooling now checks proposed versions, retains admitted local
packages and prepares them from the original producer. Local fixtures cover
delayed publication, release link changes, modified artifacts and recovery
of cleaned APK outputs. Catalog security refresh, diagnostic catalog reads
and local emulator reuse have focused coverage. No new release or installed
server change is part of this tooling task. Check the current validation
receipt for final admission. For the next product fix, start with
`node scripts/mobile.mjs deliver preflight --targets apk --tag v<version>`
using its actual version and affected platforms. See
[retention and publication](test-validation.md#retain-a-verified-release).

## Published composer and history recovery release

Stable v0.11.150 publishes Android (versionCode 158), Windows Bridge and the
unsigned Apple silicon macOS preview. Artifact source is `52e75a9b`, public main
is `4037aac8`, and validation attempt `60bf2bc7-be23-4b21-b71b-01f8652b6891`
passed with no pending checks. The release includes independent composer
settings, earlier-history cursor recovery and optional visualization titles.
The signed APK is `artifacts/codex-mobile-0.11.150.apk`. The published release
and updated Wiki links passed readback.

The installed Bridge 0.11.150 retained permanent pairing, startup, Desktop,
App Server and seven independent processes. A live acceptance retry passed the
exact shared tuple and all required authenticated reads, three FIFO turns,
archive and temporary pairing revocation. Check now displayed verified shared
compatibility. The first live attempt after activation did not show the active
chat in priority within 43 seconds. On retry it appeared after 3.3 seconds.
Physical-phone and macOS runtime acceptance remain open. Install the published
APK on the phone for the original model and history scenarios.

Retain `.local/release-150-1230/` for the installed readback, both live attempts
and compatibility refresh, and `artifacts/windows-installer/setup-40yxCc/` for
the published Setup. Keep `.local/release-149-1230/activation/` and
`artifacts/windows-installer/setup-wGXxex/` until the same-version package
identity refusal is no longer needed for diagnosis. Its activation was rejected
before replacement, with the prior package and owner intact. The unpacked
inspectors and unused macOS 0.11.149 package were removed. The delivery request
`82886817-00b1-4028-a706-c3126d04e5dd` reached ready in 61m 14s, including a
3m 40s publish command.

## Independent composer settings

Android 0.11.149 (157) retains the current reasoning effort when another
advertised model supports it. An incompatible effort falls back to the nearest
supported lower level, including Persist to Ultra. Model selection remains a
local draft choice. The composer previews a necessary speed fallback for the
next send, and the PC server applies it when sending or queueing with the chosen
model. Explicit speed changes still use the current-owner confirmation path.
Android also recovers a refused earlier-history cursor by fetching a new outline,
paging back to the previous reading boundary, and keeping the draft and anchor.
An unavailable boundary retains the displayed history and offers a reload.
Impact validation passed on source `e8ac6c5e`, attempt
`8357f00f-346f-480f-b54c-611105476c36`, with no pending checks. The retained
signed APK is `artifacts/codex-mobile-0.11.149.apk` (157), SHA-256
`d79f28c20dcafb228dcb6352b2dc9ef3bfb330bba8125f707d3221913c0c0f37`.
Windows Setup installed Bridge 0.11.149 from the same admitted source, including
the previously installed visualization-title fix. The distinct Setup receipt is
`artifacts/windows-installer/setup-STcji3/bridge-setup-build.json`. Activation
preserved Desktop, launcher, managed App Server, seven independent processes,
permanent pairing, startup supervision and the rollback inventory.

A quiet live chat used GPT-6 Luna at low effort. The immediate message and two
queued follow-ups completed once each in order, and the archived Mobile queue
was empty. Native and Desktop reads confirmed the same three completed turns.
An earlier assertion that the active diagnostic chat appeared in priority did
not succeed; the subsequent read-only reconciliation verified the send and
queue outcomes without another turn. All temporary pairings were revoked.
Retain `.local/composer-preservation-activation/` for the activation, original
diagnostic failure and reconciled receipts. The affected send, queue and history
reads are compatible with Desktop 26.1218.14179.0 and managed App Server 0.180.0;
priority visibility and physical-phone acceptance remain unverified.

The private history diagnostic measured 12 successful earlier pages and later
reproduced `409 group_changed` using a saved expired cursor. After the update,
the original conversation's latest history and a fresh earlier-event page
returned HTTP 200. Its ignored private evidence under `.local/history-diagnostic-*`
is retained until the owner confirms the history fix. Failed/interrupted
generated fixture corpora remain eligible for the maintained
`server-fixture-cleanup` procedure after its retention interval. The private
`cleanup-retained.json` in the activation evidence directory records each
retained item and its removal condition. Install the
retained APK to verify the model switch and earlier-page loading on the phone.

## Background first send and local conversation row

Android 0.11.148 (156) keeps a new conversation reachable from the feed
immediately after Send, while its creation and first-message operation continue
on the captured pairing. Leaving the editor permits other conversations and
new drafts. Pending rows preserve the text and operation state for reopening
or safe receipt recovery. On acceptance a durable shortcut links to the real
conversation until the matching catalog row catches up; background completion
does not change the user's current selection. No PC server change is required.
The complete impact validation passed on the signed APK (156), attempt
`266e4d58-d09f-4310-9b1e-7b917ed7ec18`. The retained artifact is
`artifacts/codex-mobile-0.11.148.apk`, SHA-256
`7db76d4690ccf96ac4c12c4b1cacec3921eb9d311aae250fa6f2a2b81d266dc9`.
The physical-phone experience remains unverified. For the Android-only release,
refresh admission for the publication links and use `deliver prepare --tag
v0.11.148 --notes-file <release-notes.md>` followed by the authorized publish.

## Optional visualization title

The visualization directive now accepts the optional string `title` in both
default and wide mode. A titled directive previously reached Android as a raw
marker and displayed the preview-unavailable status despite an existing HTML
file. The attachment name, opaque identity and same-thread authorization still
derive from the source path. Coverage includes authenticated preview/download,
duplicate and invalid title fields, and source-path isolation.

Normal impact validation passed on the frozen source `b9f58f4a`, attempt
`25a36d46-7092-4018-a1d7-fe8ff28130fc`. The local Windows Bridge
0.11.147 was installed from that source. The retained-launcher update preserved
the active Desktop, managed App Server, seven independent process identities,
permanent pairing, startup supervision and rollback inventory. Public HTTPS
history for the original affected chat now contains an openable opaque link.
The authenticated preview, metadata and download match the original HTML
exactly. The temporary diagnostic device was revoked.

Keep the activation and successful attachment readback in
`.local/visualization-title-repro/`, the source-bound Setup receipt in
`artifacts/windows-installer/setup-m7uIzZ/` and the installed rollback package.
The affected history and attachment reads are compatible with the observed
Desktop 26.1218.14179.0 and managed App Server 0.180.0. Full live qualification
for this new tuple and rendering on the physical phone remain unverified.
No public release was requested. The next user check is to reopen the original
chat on the phone and open the visualization.

## Queue-aware outgoing feedback

Android 0.11.146 places an expected queue submission immediately in the
connected queue above the editor with an adding-to-queue indicator. It shares
the existing readable queue preview and has no mutation actions until the
source returns a matching operation. Idle direct sends and explicit immediate
actions use the conversation history. The local reservation retains the initial
placement through recovery; the actual accepted action determines the final location if the
owner's phase changed during dispatch. Unknown delivery and refusal retain
the existing recovery and draft rules. No PC server change is required.

The original Remote 1.2026.293 static reference includes a pending reply
Sending state. The owner's connected tray exception remains the design target.
APKPure's accessible listing on 2026-12-29 showed 1.2026.349; current original
runtime behavior remains unverified. The complete impact validation passed on
the signed 0.11.146 APK (155), attempt `799b10a5-f13f-465a-9278-4bffdd3e5ccf`.
The artifact is retained at `artifacts/codex-mobile-0.11.146.apk`, SHA-256
`c2ce74e6f81d62abe5ad60735ecb5891a26a5747704765a8864872eaf3bacede`.
The physical-phone experience remains unverified. For the Android-only release,
refresh admission for the publication links and use `deliver prepare --tag
v0.11.146 --notes-file <release-notes.md>` followed by the authorized publish.

## Immediate outgoing message feedback

Android 0.11.145 displays the exact locally reserved message and file names
in a selectable history card during sending, first-chat creation and receipt
recovery. Accepted sends retain the card until a matching timeline row or queue
operation appears. A confirmed refusal restores the editable draft. The local
projection is scoped to the paired source and thread and does not change write
authority. Accepted previews are in-memory until history catches up. The original
Remote reference describes pending text and Sending/Failed states. Current
original first-send runtime behavior has not been verified.

The complete impact validation passed on the signed 0.11.145 APK (154),
attempt `cfaae4b2-b0bb-43ca-a12b-755f6d3917c4`. The artifact is retained at
`artifacts/codex-mobile-0.11.145.apk`. SHA-256:
`9eededa59df96623cd9eef5e845b5bf06baf02f59399a2a21e3b701d6828b6ec`.
The physical-phone experience remains unverified. For the Android-only release,
refresh admission for the publication links and use `deliver prepare --tag
v0.11.145 --notes-file <release-notes.md>` followed by the authorized publish.

## Automatic Bridge catalog publication

The public Windows release now prepares a catalog companion from the existing
candidate qualification receipts or matching verified compatibility inputs.
The release tag retains the exact Setup build commit. The publishing command
checks the generated metadata, obtains the current security receipt, pushes
the catalog companion to main and checks the public catalog before exposing
the release. It does not rerun the functional validation pipeline.

Use the [catalog release procedure](desktop-compatibility.md#qualify-the-new-bridge-before-release).
If the compatibility inputs or the owner's upstream versions changed, pass
the existing candidate activation and live acceptance receipts to
`deliver prepare` with `--bridge-activation` and `--bridge-acceptance`.
Retry the frozen publication after a failed security or public catalog check.

## Bridge compatibility catalog refresh

The shared-mode catalog checks missing or incompatible combinations every
30 minutes. Confirmed combinations remain cached without periodic requests.
Check now revalidates even a fresh result
before querying the release channel, and reports a catalog refresh failure
separately. Conditional requests, exact identity, concurrent refresh
coalescing, rate-limit backoff and the last valid catalog remain enforced.

Run `node scripts/mobile.mjs validation run --summary` on the frozen
candidate. Deliver the Windows UI change through the normal Bridge update
procedure. The published catalog already covers the installed 0.11.143 tuple.
Windows Setup 0.11.144 carries these changes. After updating, qualify the
exact installed 0.11.144 tuple before publishing its catalog entry.
The [0.11.144 installation and shared acceptance](reference/shared-compatibility-bridge-0-11-144-20261228.md)
passed. The new catalog entry is published for this exact combination. Keep Setup,
activation, archive, pairing revocation and endpoint receipts under
`.local/release-144-1228`. The real installed Check now readback started
with a missing row in a fresh cache and fetched the verified entry in
under two seconds. The window displayed the verified status and the host
and backend identities were preserved. Keep the `check-now-*.json` receipt.
Future Windows releases follow the [catalog release procedure](desktop-compatibility.md#qualify-the-new-bridge-before-release)
so the new version's qualification and catalog publication are prepared
before distribution.

## Shared Windows compatibility, 2026-12-28

The [Windows acceptance record](reference/shared-compatibility-desktop-26-1218-6710-20261228.md)
qualifies Bridge 0.11.143 with ChatGPT Desktop 26.1218.6710.0 and managed
App Server 0.180.0. Navigation, attachment, project and history checks
passed on the emulator. Only the exact shared combination is covered.
The installed Bridge retains its existing shared connection and provisioning
baseline.

Keep the original diagnostic results in `.local/shared-verification-20261228`
and the matching installation results in `.local/release-142-1228`.
The first question expired before submission. The bounded follow-up passed.
For Computer Use, retain the original failed attribution assertion and
`consent-reconciliation.json`. Native closure leaves the response uncertain.
All owned chats were archived and temporary pairings revoked.

The catalog-only delivery uses `node scripts/mobile.mjs validation run --summary`,
`deliver prepare` and `deliver publish --confirm-owner-publication`. After
publication, verify the live catalog and the installed Bridge's automatic refresh.

## Server regression pass and 0.11.143, 2026-12-28

The paired server now retires direct recent cursors across logins and
verifies loaded and Desktop additions even when indexing is disabled.
Archive checks require two complete exact-ID replies. On Windows only the
flushed file rename can retry a short access or sharing conflict. The
previous diagnostic archive's storage error has no confirmed root cause.
Keep existing uncertain receipts intact.

The five focused suites passed. Run
`node scripts/mobile.mjs validation run --module server --module apk --summary`
on the frozen source, then verify the installed server with a quiet TEST
chat, queue consumption and native archive readback. Retain the delivery,
activation and live receipts locally. The release updates both servers.
Android stays at 0.11.141 (153).

The first broad emulator pass timed out on the retained chat's model
selection after the notification suite. Separate those device rate windows
in the full runner. Keep the original assertion, timeout and server limits.
The next run passed the picker and all four navigation methods. The runner
expected one navigation test. Use named suite discovery for navigation,
history selection, media downloads, Markdown previews and composer feedback.
The late revocation scenario must wait for the same enabled pairing form
as the dispatch, attachment and dictation ownership tests. The session can
be null before cleanup finishes. Keep the old response suspended until the
new draft exists, then check the new session on screen and disk.

## PC history after a Codex account switch, 2026-12-28

The 0.11.134 index applied a creator-account filter to the feed and folders.
With the same signed-in local App Server, a restricted list omitted three
recent conversations. The PC history listing returned all three with their
current phases. Use the same listing for search, ID lookup and archive
readback. Source changes still retire stale observations and stop old writes.

The focused catalog, project and archive suites passed after the change.
Run `node scripts/mobile.mjs validation run --summary` on the frozen source.
For installed acceptance compare the authenticated feed with local native
metadata before selecting any chat. Do not send to, archive or interrupt
the owner's conversations. The Android package is unchanged.

## Joint 0.11.141 release, 2026-12-28

The download guides target Android 0.11.141 (153), Windows Setup and the
Apple silicon preview. The installed 0.11.141 Bridge still matches the
activated runtime and its HTTP checks passed. Subsequent changes cover
validation tooling and documentation only. The next release check is
`gh release view v0.11.141 --repo kostazol/codex-mobile`. The real speed
check below covers shared Windows Desktop and the managed Android emulator.

## Agent validation defaults, 2026-12-28

The [shared instructions](../AGENTS.md#test-runs-in-every-session) apply to
every session. One coordinator runs the validator and receives one summary.
Use [test delegation](agent-workflows.md#test-delegation) for independent
test design or diagnosis. The next check is
`node scripts/mobile.mjs validation plan --summary`. This guidance changes
neither the validation gate nor the installed applications.

## Compact validation and Desktop speed verification, 2026-12-28

Use `node scripts/mobile.mjs validation run --summary` for a single result.
Use `node scripts/mobile.mjs validation status --summary` after reconnection.
The worker and receipt checks remain part of the ordinary validation path.

Bridge 0.11.141 is installed with its original Desktop and daemon retained.
The signed Android build on the managed emulator selected Fast and Standard.
Desktop confirmed the three test replies. Requested tiers in order were
default, priority, default. The two choices left the draft and turn count
intact. The final archive returned a storage error but native readback
confirmed archived membership and absence from the active list. Preserve
the uncertain operation receipt. All temporary clients were revoked.
No release was published.

## Android and Desktop speed, 2026-12-27

Android 0.11.141 (153) keeps the chat layout and existing picker. Status
separates the observed reply tier, the next-turn choice and an optional
saved model hint. A bounded read-only sampling log lookup can supply a
missing reply tier. Shared Windows Desktop accepts speed changes via its
local app tool with session readback and no turn submission.

Focused Android and server checks passed. The installed Desktop accepted
Fast and Standard on an isolated quiet test chat and the session reflected
both. Only those two speeds are available on the approved diagnostic model.
Use `node scripts/mobile.mjs validation status` for current build evidence.
Keep installed and emulator receipts in the private task directory.

## Confirmed reply settings in history and status, 2026-12-27

Android 0.11.140 (152) groups changes between adjacent verified turns. Status
details show the current or last reply separately from the speed of the chat.
The existing model picker, speed command, draft and queue remain in place.
Bridge reads optional turn settings from the active profile. Missing context
or a missing tier stays unknown. Local speed markers cover confirmed changes
observed while the conversation is open and expire with its bounded snapshot.

All 189 focused JVM tests and 54 server tests passed, including cold lookup
without file observations. Read the final checks and signed build evidence
with `node scripts/mobile.mjs validation status`. No owner chat is used for
test sends. The retained-launcher check must pass before local activation.

## Composer choices across chat creation, 2026-12-27

Android 0.11.139 (151) retains the displayed model and effort across a fork
and the confirmed first message across ordinary creation. Late receipts keep
newer choices in the same pairing. Passive reads no longer pin the observed
pair. Existing local selections remain intact across the upgrade.

The regression reproduced a branch falling from Ultra to Extra High and a
missing native tier appearing as Normal. The focused Android run passed 175
tests. A standalone script allowed the SQLite fixture worker to start after
the stdin launcher failed. All 38 focused server tests then passed, including
composer settings, message submission and handoff. Check the final run with
`node scripts/mobile.mjs validation status`. No diagnostic message was sent
to an owner chat. A missing tier still cannot establish the actual speed.

## Long single-turn history, 2026-12-27

Bridge 0.11.136 returned a partial summary with an old question while the
event route returned 503 `history_index_unavailable` on the same running
turn. Indexing now returns bounded windows with opaque earlier continuations
and retains their groups in the source-scoped cache. The Android contract
and execution paths are unchanged.

The 271-page and slow-source tests reproduced the fallback before the fix.
The focused history run passed 47 cases, including HTTP disclosure, active
appends, scoped cursor rejection, cycle detection and whole-message paging.
Run `node scripts/mobile.mjs validation status` for the final impact result.
Keep installed readback and physical phone observations separate.

## Android queue editing, 2026-12-27

The old editor treated any queue revision as a changed message. Android
0.11.137 (150) now follows an unchanged waiting row by ID across refreshes.
A different or disappearing row blocks saving while retaining the edit.
Only a new tap after a confirmed revision refusal can submit a new edit.
An outstanding request keeps its original ID and revision.

Commit `9ba205f7` passed impact validation against `bb2289c3` including
security, 685 JVM tests, 122 selected emulator scenarios and the additional
composer and queue checks. The Russian active-response fixture edited the
second message as the first left and verified one save and the independent
draft. The initial editor and delayed-refusal regressions failed before
their fixes. Earlier emulator runs stopped on prediction dismissal, goal
editing and a missing validated network for DownloadManager. All passed in
run `701c35eb-d0c3-47d0-a616-530bca6e4079`. Keep that run and the signed
`artifacts/codex-mobile-0.11.137.apk` with SHA-256
`d98adfd2b10c74805167c78ef5c653070f0213d7851d1e2df6184cc8dd7ebe90`.
The static 1.2026.293 reference was unchanged. No physical device, live
Desktop queue, production restart or publication. Run
`node scripts/mobile.mjs validation status` to inspect the application proof.

## Windows phone pairing layout, 2026-12-27

The old fixed rows clipped buttons at 144 DPI. The Bridge dialog now places
one primary QR action below the address. Scanning and manual entry share
one five-minute invitation. Commit `6ece06fd` passed impact validation
against `434bd46a`, including security. The layout fixture covered English
and Russian at 96 and 144 DPI with synthetic invitations and an isolated
clipboard. See `artifacts/phone-pairing-0.11.136` for screenshots.

Windows Setup installed Bridge 0.11.136 locally. The installed pairing window
at 144 DPI showed one enabled QR action fully inside the window. Verified
backup and rollback files, pairing, protected startup, seven retained processes,
HTTP boundaries and authenticated catalog access. The temporary device was
revoked. Keep `.local/phone-layout/activation` for installation and readback
receipts. No publication or Android or macOS update. A physical phone scan
and live message delivery were not tested. Run
`node scripts/mobile.mjs validation status` for the recorded checks.

## Interrupted delivery in an existing chat, 2026-12-27

Android 0.11.136 (149) treats a shutdown reply as an uncertain send and
checks the exact receipt. A saved send without its original error now has
the same manual review path. After checking the chat and queue, unlock to
edit the draft and files without submitting them. Retrying a retryable
request requires separate confirmation. The Android fix kept the existing
Bridge 0.11.135 contract.

Three state cases reproduced the issue before the fix. Commit `252bf56b`
passed impact validation against `5ab964cc` including security, 682 JVM
tests and 126 selected Android cases plus composer, queue and question
checks. The emulator restored a retryable command, cancelled both dialogs,
then unlocked the saved text and file without sending. The signed
`artifacts/codex-mobile-0.11.136.apk` matches the admitted SHA-256
`25b6f239f7d63a389993fa4396fa8c70d0cf6c0c1389d782ec4777682a76adba`
and the signing identity of 0.11.134 and 0.11.135. This used synthetic
peers. Physical upgrade and the original attachment delivery remain
unverified. No live replay, server update or publication. Run
`node scripts/mobile.mjs validation status` to inspect the recorded result.

## Catalog recovery, drafts and QR pairing, 2026-12-27

The Android 0.11.135 candidate keeps the visible history on network changes,
protects unsaved oversized edits and shows localized failure recovery. A
single invitation format serves Windows, Android and the Mac window. Camera
access is optional. The Mac app is new in source and is absent from 0.11.134.

Commit `79fad564` passed the impact plan and security checks. The signed
APK (148) matches the admitted bytes. Setup installed Windows Bridge
0.11.135 locally with backup, startup supervision, pairing, Desktop and
the managed App Server preserved. The public route checks and authenticated
catalog read passed. The temporary client was revoked. Keep the installation
and readback receipts in `.local/pairing-135/activation`. The current App
Server is 0.180.0, beyond the 0.179.0 qualification. Live sends and queue
consumption remain unverified. No release was published.

Mac launcher logic passed its fixture checks. Packaging, installation,
launch on Apple silicon and scanning from a physical phone remain unverified.
Run `node scripts/mobile.mjs validation status` for the application check
and `node scripts/mobile.mjs validation plan --base 79fad564` for later edits.

## Windows validation and macOS delivery, 2026-12-26

The Apple silicon console preview now accompanies Android and Windows in
`v0.11.134`. The four additional files came from the existing tag. Anonymous
downloads matched all nine assets and the bilingual description matched the
published release. The macOS installer is unsigned and unnotarized. Installation
and native operation on a Mac remain unverified. For the next joint release
use `node scripts/mobile.mjs deliver begin --targets apk,bridge,macos`.

The first Windows run capped at four collections still timed out in the
30-host Goal loop and took 510 seconds overall. The six HTTP loops now have
four separately reported ranges each. All 24 ranges, the coverage and
attachment checks and 45 targeted delivery and scheduling tests passed.
The longest collections start early and the full Windows .NET process
has a 600-second guard. The first run with the new ordering passed all 2,164
C# tests in 509 seconds. The enclosing validation found separate drift in
the migration inventory, local generated file endings and Android lifecycle
fixture. The Unicode source now matches Git, the fixture includes the
advertised live event capability and the early inventory checks passed.
With that capability, the Android branch test exposed an immediate return
loop in its fake long poll. The fake now waits on the coroutine test clock.
All 22 tests across the three Android fixture consumers passed.
Run `node scripts/mobile.mjs validation run --base b1365029`
for the final candidate. Keep the diagnostics and publication readback in
`.local/macos-admission-134`. No client or production server changes.

## Joint stable release 0.11.134, 2026-12-26

Android 0.11.134 (147) and Windows Bridge 0.11.134 include the catalog
and observation changes below. The previous public downloads were Android
0.11.129 and Bridge 0.11.128. Use the published main baseline
`node scripts/mobile.mjs validation plan --base f90f2409` and check
`node scripts/mobile.mjs deliver status` for current delivery evidence.
Release receipts and public download checks belong in `.local/release-v0.11.134`.

## Native read capacity, 2026-12-26

Bridge 0.11.134 shares four background RPC permits across observation,
catalog reconciliation, push and history warm-up. Account checks have a
reserve and local saturation cannot retire a verified index. The isolated
catalog load test completed 312 requests without errors after the change.
Android remains at 0.11.133. No publication requested. Use
`node scripts/mobile.mjs validation run --base 1568106d` for the server
change. See `.local/rpc-load-1226` for private measurements, validation
and installation status.

## First-page recovery, 2026-12-26

The first installed-server timing series encountered one transient
`source_changed` on a folder head. Android 0.11.133 retries a live first
page once for that specific response. Bridge remains at 0.11.132.
Run `node scripts/mobile.mjs validation run --base 60477289` for the
Android follow-up. See `.local/catalog-1226` for the private timing
and installation receipts. No physical phone test or publication.

## Shared chat catalog, 2026-12-26

Windows Bridge and Android 0.11.132 use a bounded, event-driven chat catalog
and explicit refresh state. A 65-second interval reproduced multi-second
folder opens on 0.11.131. Targeted JVM and server checks passed for the new
read paths. Private timing series, receipts and the post-install report belong
in `.local/catalog-1226`. Run `node scripts/mobile.mjs validation run --base ba0c90c1`
for current impact status. No publication was requested. Physical phone
acceptance is outside these emulator and HTTPS checks.

## Catalog search latency, 2026-12-26

Bridge search uses the indexed interactive defaults with current-account
filtering and returns a continuation as soon as it finds matches. Sparse
title and task searches check only missing relevant project assignments.
Full folder evidence stays separate. The installed App Server returned the
same set of eligible IDs with both filters. A blocked first page reproduced
the retryable timeout in a controlled test. The original HTTP 503 did not
retain its error code. See `.local/search-1226` for private measurements and
installation evidence when available. Run
`node scripts/mobile.mjs validation run --base 92199458` for the server change.
Android is unchanged. No publication was requested.

## Project refresh and retention, 2026-12-26

The Bridge caches read-only membership separately from pending operations,
handles native project and chat lifecycle signals, and offers bounded exact-ID
lookup. Android refreshes saved PCs independently and reconciles visible rows,
folder and search windows, pins and the current chat. Legacy unknown membership
now omits the ID. The pre-change probes reproduced the stale and contradictory
rows. Focused server and JVM checks passed during development. Local read-only
checks verified the target chat and measured warm decoration and restart
behavior. See `.local/project-cache-1226` for the private evidence, including
the final package and installation readback when available. Run
`node scripts/mobile.mjs validation run --base f0392494` for full impact status.
This change has no publication request. Physical phone behavior is unverified.

## Intermittent project labels, 2026-12-25

Bridge now tries another verified Desktop caller after an incomplete project
history read. When the complete read still fails, recent and priority rows can
recover an exact assignment for up to three unresolved interactive chats within
the existing eight-second budget. Explicit saved and native membership retains
precedence. A single-chat lookup cannot establish a complete folder or write
authority. The focused regression reproduced a lost project after cache expiry.
Read-only checks on the live source reproduced missing membership in seven of
nine installed API responses. The corrected catalog returned the independently
verified project in nine of nine direct adapter reads, including across cache
expiry, and returned the chat in its named folder. This is candidate evidence.
See `.local/project-membership-stability-20261225` for the private diagnostics
and `node scripts/mobile.mjs validation status` for admission and current checks.

## Question answer visibility, 2026-12-25

Android 0.11.129 (versionCode 143) brings the focused free-text question
editor back into the visible dialog viewport when its measured height changes.
The bounded editor retains its internal text scrolling, including while the
soft keyboard stays open. The original implementation reproduced clipping
after a new line in `QuestionImeScenarioTest#growingFreeformAnswerStaysAboveOpenKeyboard`;
the retained diagnostic is under
`.local/impact-validation/runs/question-ime-baseline-20261225/evidence-reference`.
Check `node scripts/mobile.mjs validation status` for current candidate evidence.

## System chat file downloads, 2026-12-25

Android 0.11.128 (versionCode 142) uses Android DownloadManager for the default
Download action on Android 10 and newer. It queues the exact chat attachment
in Downloads with system progress/completion, leaving document-picker Save as
available. Oversized previews still require consent. The matching PC server
issues a 30-minute attachment-specific download ticket bound to its device,
account, source, name and size. The ordinary access token stays in the app.
Android can retry when the PC's concurrent transfer slots are occupied.
An interrupted transfer may require a new tap, and older PC servers or Android
versions use the picker. Check `node scripts/mobile.mjs validation status` for
candidate evidence and the installed Bridge readback for activation status.

## Draft attachment gallery, 2026-12-25

Android 0.11.127 (versionCode 141) opens the selected ready attachment in a
fullscreen horizontal pager, with the current position visible for multiple
files. Swiping switches between the original draft attachments, including locally
staged files for a new chat. A fitted image lets the pager handle a one-finger
swipe; pinching and dragging a zoomed image preserve the image's own gestures.
Closing the gallery keeps the draft, exact file identities and independent
removal controls. The original-app version page remained unavailable on
2026-12-25; this implements the owner's requested gallery behavior. Use
`node scripts/mobile.mjs validation status` for the exact candidate evidence.

## Draft attachment review, 2026-12-25

Android 0.11.126 (versionCode 140) opens ready composer attachments by tapping
their file card. Images use the native zoomable viewer, text and Markdown use
the existing local renderers, and supported files can open in another app.
Existing-chat previews capture only complete bounded bytes consumed by the
upload; new-chat previews read the already staged local file. The private
preview cache is bounded and scoped to the paired account, device and chat.
An evicted or pre-upgrade local preview and files over 20 MiB report their
availability without changing file transfer admission. The separate remove
action still controls the exact attachment, and dismissal keeps the draft.
This is the owner's requested composer behavior; the original-app version page
could not be read on 2026-12-25 and upstream gesture parity remains unverified.
Read `node scripts/mobile.mjs validation status` for the candidate checks.
The earlier local 0.11.125 APK passed functional validation and remains retained.
Version 0.11.126 keeps the same behavior and uses a single exception handler at
each viewer boundary so the strict pinned Kotlin source scanner can parse it.

## Concise release descriptions, 2026-12-25

Release descriptions retain bilingual product changes, installation details and
compatibility limits. Validation reports and test counts belong in the existing
validation receipts and handoff, outside published release descriptions.
`deliver prepare --notes-file` requires substantive Changes sections in both
languages and rejects dedicated validation report headings. The full validation
and security requirements before publication remain in force.

## Markdown response selection, 2026-12-25

Android 0.11.124 (versionCode 138) groups the rendered blocks of one message in
a shared selection container, keeping action labels outside the selection.
The new drag scenario reproduced the clipboard truncation to the first
paragraph on 0.11.123. The current scenarios cover selection across paragraph,
heading and list boundaries, Select all on long content, and the original
list-item behavior. Formatted file preview retains a selectable container for
each lazily mounted block. Use `node scripts/mobile.mjs validation status` to
read the exact candidate validation. The reviewed Gradle shape from the
fully validated 0.11.123 candidate allows ordinary version-only increments
to follow the release-metadata impact rule.

## Install an app update from the Settings overview, 2026-12-25

Android 0.11.123 (versionCode 137) offers installation directly in the expanded
Updates section using the full update page's button and installation flow.
The focused instrumentation scenario reproduced the missing button on 0.11.122
after a manual check completed verification. It now covers the ready action,
disabled states during verification and confirmation, cancellation and reuse of
the verified download. Use `node scripts/mobile.mjs validation status` for the
candidate's exact validation evidence.

## Stable release channel, 2026-12-24

Regular Android and Windows releases use stable tags beginning with
`v0.11.122`. The Android product version is already 0.11.122 (versionCode
136); promotion requires the exact previously published APK digest. Windows
Setup uses the matching plain product version. Delivery defaults to the normal
GitHub release status, retains explicit preview support and enforces the
prepared bilingual description and asset readback. The internal signed APK
build profile retains its established identity. Use
`node scripts/mobile.mjs validation status` for the promotion's current evidence.

## Release descriptions, 2026-12-24

Audited all 37 GitHub releases through `v0.11.122-preview.1`. Replaced the
six validation-only descriptions for 0.11.117-preview.5, 0.11.118-preview.1,
0.11.120-preview.1, 0.11.121-preview.1, 0.11.121-preview.2 and
0.11.122-preview.1 with bilingual notes grounded in the corresponding tagged
changes and validation evidence. Final inventory readback confirmed the other
31 descriptions, release metadata and existing assets were preserved.

Artifact delivery now requires `deliver prepare --notes-file <workspace-md>`.
See [release notes](test-validation.md#release-notes) for the required content
and sections. The publisher verifies the frozen description before publishing
and confirms the exact body afterward. Source-only delivery is unchanged.
Use `node scripts/mobile.mjs validation status` for the tooling check receipt.

## Chat notification lifecycle, 2026-12-24

Android 0.11.122 (versionCode 136) associates completion and input notices
with the paired PC, account and specific result or question. Viewing the
latest current completed result, accepting a send or answer, and observing
resolved questions retire the corresponding notices. The Bridge tracks admitted
chat notices in bounded private state and sends authenticated silent dismissals
when the source confirms that the notice has become obsolete. Android retains
bounded lifecycle evidence across process restarts and checks it before posting
or retrying a delayed alert. The Cloudflare Worker and Firebase configuration
use the existing opaque encrypted transport.

Use `node scripts/mobile.mjs validation status` for the exact candidate's
validation receipt. Background retirement depends on delivery of the silent
event. Existing pre-upgrade input notifications without an event identity in
their Android extras cannot be mapped reliably to an individual question.
The Bridge fences retirement against the native source epoch and encrypts the
paired account epoch recognized by the Android session. An offline phone whose
silent dismissal expires reconciles covered alerts when fresh chat evidence is
available; the retained lifecycle evidence is bounded.
Physical-phone acceptance is separate from the isolated notification tests.

## Publication authority clarification, 2026-12-24

The owner's explicit request to publish the current fix covers the admitted
source push, tag and requested release assets in the established public GitHub
repository. The agent instructions and validation guide now state this scope
and the repository/diff/security evidence to include in publication approval
requests. This instruction-only change follows Bridge `v0.11.121-preview.2`.
Strict OpenSpec validation passed all 41 items. The impact plan selects only
documentation. Run `node scripts/mobile.mjs validation plan` to inspect the scope.

## Computer Use approval through node_repl, 2026-12-24

The recorded App Server 0.180.0 Computer Use confirmation from `node_repl`
omits `tool_name` and identifies `computer-use` in its native connector metadata.
The shared approval projection now admits that exact connector's described empty
form alongside `cua_repl`, preserving the native session choice and request identity.
Focused HTTP route tests cover all offered choices and the connector identity guard.
Run `node scripts/mobile.mjs validation status` for candidate evidence. The private
reproduction records are under `.local/approval-recovery-20261224`.
During impact validation the project-creation instrumentation twice failed its
vertical model/effort check after reopening a draft. The keyboard can move the
composer between separate semantics reads. The test samples both labels on the
same UI frame while retaining its visibility, size and ordering assertions.

## Shared agent instructions

Codex and Antigravity use the root [AGENTS.md](../AGENTS.md). Codex CLI
loaded the full file once from the root, Android and server directories.
Antigravity CLI accepted a byte-identical rule in an isolated validation
fixture. That check covers parsing and size. Live model behavior remains
unverified. When resuming a change, check `git status --short --branch`
and run `node scripts/mobile.mjs validation plan` against the current tree.
The [tool registry](tooling.md#set-up-the-selected-work) covers the verified
process-only SDK selection when `doctor --desktop` finds an older installation.

## macOS console preview

Build the Apple silicon archive with
`node scripts/mobile.mjs server-macos-package --version 0.11.121-macos-preview.2`.
It produces a native Installer package and a portable archive using the same
server files. The launcher checks for the separately installed Arm64 .NET and
ASP.NET Core 10 runtimes and prints Microsoft's download link when needed.
Native macOS installation, launch, pairing and shared Desktop behavior require
checks on a Mac. After installing, run
`/usr/local/libexec/codex-mobile/start.sh run`.
[Operator guide](macos-server.md) · [Agent installation guide](install-with-agent.md)

## Live update retry recovery, 2026-12-23

Bridge coalesces bursts in live-event revision checks and uses a five-second
probe interval without notifications. Android 0.11.121 closes retired streams
even during a blocked socket read and handles stream callbacks on the current
owner dispatcher with automatic retry backoff.

Use `node scripts/mobile.mjs validation status` for current candidate evidence.

## App Server 0.179.0 compatibility pin, 2026-12-22

Updated `config/app-server-compatibility.json` to the verified managed Windows x64
App Server `0.179.0` (SHA-256
`a6820f2e507da17ca63f7d27b0ab1dae8481895f99f8f3192924c6c0fddd2213`, previously
qualified in shared mode with Desktop `26.1215.5372.0` and `26.1215.8310.0`).
Windows Bridge and Setup now recognize installed App Server `0.179.0` as the
tested version without an untested-version warning.

## Event-driven SSE live updates, 2026-12-22

The C# server adds an in-process `LiveEventHub` subscribed to `NativeRpc.Notification`,
`DesktopSubscriptions.Changed`, and command/mutation invalidations, powering both
source-fenced SSE (`GET /v1/events/stream`, `text/event-stream` with `X-Accel-Buffering: no`
and `: keepalive` heartbeats) and event-driven wakeups in `GET /v1/events/wait`.

Android `0.11.120` (versionCode `134`) uses `auto` live transport in
`ReadObservationScheduler`: a persistent OkHttp SSE stream wakes catalog, history,
activity, and questions reads immediately when supported, automatically falling back
to `GET /v1/events/wait` long-poll and then 5-second polling on older Bridges or
buffering proxies.

Run `node scripts/mobile.mjs validation status` for current candidate evidence and
`node scripts/mobile.mjs deliver status` for publication receipts.

## Hybrid live event waiting, split encrypted store and controller refactor, 2026-12-22

The C# server adds source-fenced `GET /v1/events/wait` advertised through
`capabilities.liveEvents`. Android `0.11.119` (versionCode `133`) uses hybrid
long-poll waiting in `ReadObservationScheduler` when supported and falls back
to its 5-second polling cadence on older Bridges or transient wait failures.

`EncryptedStore` now isolates durable credentials, pairings and drafts in
`private-state-v1.bin` from disposable read snapshots in a separate encrypted
fail-open `read-cache-v1.bin` while preserving upgrades from single-file state.
`MessageEditCoordinator` is extracted from `MobileController` and Android
sources are organized into domain subdirectories under `dev/codex/mobile/`.

Run `node scripts/mobile.mjs validation status` for current candidate evidence.

## Android APK build and architecture hardening, 2026-12-22

Android `0.11.118` (versionCode `132`) decouples `release` from
`inferInstrumentationUsage` (`androidTest` R8 rules and Node.js invocation),
restores incremental Kotlin compilation for local development while passing
`-Pkotlin.incremental=false` from reproducible validation and release runners,
adds ETag (`If-None-Match` / `304`) caching to `GitHubAppUpdateReleases`,
skips redundant AES-GCM re-encryption and disk writes in `EncryptedStore` when
canonical plaintext bytes are unchanged, and extracts
`ComposerPredictionCoordinator` out of `MobileController`.

The signed preview APK (`artifacts/codex-mobile-0.11.118.apk`, SHA-256
`a83b97de65cb68301052f3a9f893ebb18e9b5f5815a9b1d7995bd2944cef8459`) retains
`dev.codex.mobile.debug` and the established signing identity for compatibility
with existing Firebase Push and emulator profiles. All JVM unit tests,
`lintPreview`, `inferInstrumentationUsage`, `distribution.test.mjs`, and
`impact-reuse-execution.test.mjs` passed. Full emulator/security release
admission remains a separate step via
`node scripts/mobile.mjs validation run --base 0491e547`.

## Shared compatibility with Desktop 26.1215.8310.0

Installed Bridge `0.11.117-preview.5`, Desktop `26.1215.8310.0` and managed App
Server `0.179.0` passed send, FIFO queue consumption, Stop and archive through
the installed Mobile HTTPS API. Desktop and App Server confirmed the exact
turns, and App Server confirmed the archive state. The temporary credential was
revoked. See the
[acceptance record](reference/shared-compatibility-desktop-26-1215-8310-20261222.md)
and the [shared compatibility catalog](../compatibility/windows-shared.json).
Run `node scripts/mobile.mjs desktop-test` to validate catalog loading.

## Shared Desktop archive with multiple Desktop processes

Bridge `0.11.117-preview.4` returned `archive_state_unavailable` when shared
Desktop `26.1215.5372.0` and a second Desktop process exposed app-tools
endpoints on the same PC. The managed App Server `0.179.0` and the shared
Desktop both confirmed that the exact diagnostic chat was idle. Archive
readiness and dispatch now use the shared Desktop endpoint already verified
for project operations.

Installed [Bridge `0.11.117-preview.5`](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.117-preview.5)
passed the shared-mode checks with both Desktop processes present. The original
diagnostic chats were archived through the updated Bridge and temporary device
access was revoked. See the [acceptance record](reference/shared-compatibility-20261221.md)
and the [public compatibility catalog](../compatibility/windows-shared.json).
Run `node scripts/mobile.mjs deliver status` for the published package and
installation receipts.

## Bridge Setup window

The Setup window follows the Bridge palette and keeps its log collapsed during
progress and after completion. **Show log** expands the captured output and
**Open log file** opens the saved report. The isolated Windows `setup-ui` case
checks the confirmation, progress, failure and success states.
Build a local candidate with
`node scripts/mobile.mjs windows-installer --version 0.11.117-preview.4`.

## Bridge Setup with active shared Desktop work

A Bridge-only update can keep the exact launcher and running managed App
Server. Its inspector verifies ownership of active native turns and Setup
drains the Bridge before replacement. The launcher-replacement path still
checks for idle native work. See the
[Windows Setup update procedure](pc-server-lifecycle.md#windows-setup-update)
for preflight and installed readback.

## Shared Desktop startup in Windows Bridge

**Connection** shows separate sign-in switches for Bridge and ChatGPT Desktop
in shared mode. The shared launcher is opt-in on a fresh install and Setup
preserves an existing registration during repair and updates. Read the
[Windows startup steps](windows-installer.md#start-shared-desktop-at-windows-sign-in)
for the blocked and already-running cases.

## Windows Setup for Push, 2026-12-21

Windows Setup [0.11.117-preview.2](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.117-preview.2)
ships a Bridge that supplies Firebase settings to the paired
[Android APK 0.11.117](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.117-preview.1).
The Setup ships with neutral Push settings. Reuse an existing compatible relay
or follow [Push setup](push-service.md#ask-an-agent-to-set-up-push). Run
`node scripts/mobile.mjs deliver status` for the release readback and
`node scripts/mobile.mjs validation status` for the validation receipt.

## Native Android comparison and Push guide, 2026-12-21

The bilingual [comparison](wiki/Why-Codex-Mobile.md) describes the earlier
codex-web setup and the native Android experience. The [Push guide](wiki/Push-Notifications.md)
covers enabling alerts, deploying a relay under your own accounts, and free
service quotas. Run `node scripts/mobile.mjs validation status` for the
documentation receipt.

## Noncommercial terms and provider setup, 2026-12-21

Original Codex Mobile material distributed with the new [license](../LICENSE.md)
requires the project owner's written permission for commercial use. Rights
already granted under 0BSD are preserved. The bilingual
[API provider guide](wiki/API-Providers.md) and release 1.6.6 notes explain
first-time setup and reusing a local provider profile.
Run `node scripts/mobile.mjs validation status` for the documentation receipt.

## Public wiki and open-source license, 2026-12-21

The bilingual [GitHub Wiki](https://github.com/kostazol/codex-mobile/wiki) and its
[source pages](wiki/Home.md) cover the quick start, benefits,
architecture, providers, troubleshooting and agent development. Original project
material in that snapshot used [0BSD](https://github.com/kostazol/codex-mobile/blob/4338cb2916fa54e03197b28c6007ce2fde25052a/LICENSE.md),
with separate [third-party notices](../THIRD_PARTY_NOTICES.md).
The related [Codex Custom Provider 1.6.6 release](https://github.com/kostazol/codex-custom-provider/releases/tag/v1.6.6)
was built from its public source and verified after download. Run
`node scripts/mobile.mjs validation status` for the documentation receipt.

## Public quick start and demos, 2026-12-21

The GitHub README and its Russian translation explain how to install Bridge,
connect the phone directly over HTTPS, and use an API provider. The linked demos
use rendered WinForms Bridge windows with example settings and footage of the
signed APK on an Android emulator with fixture data. See the [English quick start](../README.md#get-started) or
[Russian quick start](../README.ru.md). Run `node scripts/mobile.mjs validation status`
to inspect the documentation change's validation receipt.

## Android chat download progress, 2026-12-20

Android 0.11.117 shows file save progress in a silent File downloads notification
after the system picker returns a destination. The same notification reports
success, failure or interruption. Android notification settings control visibility.
Run `node scripts/mobile.mjs validation status` for current candidate evidence.

## Android compact suggestion preview, 2026-12-20

Android 0.11.116 shows the start of the suggestion in the collapsed message
field. Tap the preview or return to the bottom to expand the same suggestion.
A suggestion requested from Add to chat uses the activity row above the composer for progress.
Use `node scripts/mobile.mjs validation status` for current candidate evidence.

## Android suggestion in the message field, 2026-12-20

Android 0.11.115 shows the suggestion directly in the existing message field.
The in-field cross dismisses it, or clears the draft derived from it. Scrolling
up collapses the composer and scrolling back restores the offer. The normal
send arrow sends an unchanged suggestion with the displayed prior-turn model
and reasoning effort. Use `node scripts/mobile.mjs validation status` for current
candidate evidence.

## Android inline suggestion controls, 2026-12-20

Android 0.11.114 places the suggestion inline at the end of the chat. The
existing composer send arrow is reused for direct delivery. Tap the pencil or
the text to open the editable draft, or close the suggestion with its cross.
Disabled direct delivery shows the current reason beside the arrow. Bridge
recognizes the native Windows extended-length drive path when verifying the
completed turn's saved settings. Use `node scripts/mobile.mjs validation status`
for current candidate evidence.

## Android direct suggestion send, 2026-12-20

Android 0.11.113 gives the suggestion card a Send button. It submits the
suggested text directly using the verified model and reasoning level of the
latest completed turn. Tapping the text still opens an editable draft. The
paired Bridge supplies the turn's settings and confirms the turn is current
before dispatch. Run `node scripts/mobile.mjs validation status` for current
candidate evidence.

## Android suggestion placement, 2026-12-20

Android 0.11.112 scrolls the suggested next message with the conversation after
the completed reply. Returning to the end reveals the existing offer. Tap it
to edit a local draft or use its close button to dismiss it. An explicit
request from Add to chat takes the reader to the end. Use
`node scripts/mobile.mjs validation status` for current candidate evidence.

## Android Push configuration from the paired Bridge

Android 0.11.111 uses the same APK for direct Bridge connections and optional
FCM notification delivery. The Bridge provides the Firebase Android client
fields to its paired devices. Chats, files and suggestions still use the
existing direct connection. The owner can provision Push for an installed
Bridge using the local client configuration command in the [Push guide](push-service.md).
Run `node scripts/mobile.mjs validation status` for current candidate evidence.

## Workspace links and completion notifications, 2026-12-17

Android 0.11.110 reads a second bounded list of assistant workspace links from
Bridge and revalidates older history and timeline snapshots. The link still
opens through the exact source item and applies the existing workspace checks.
The first eight descriptors remain readable by older Android builds.

Opening a completion notification can offer a suggestion for its exact latest
completed reply. An older notification cannot pick up a newer reply. The
ordinary chat entry point and the explicit Add to chat action still work.
Run `node scripts/mobile.mjs validation status` for current candidate evidence.

## Android suggested next message, 2026-12-17

Android 0.11.109 shows the full suggestion above the empty editor when a reply
completes. Tap the editor to dismiss the suggestion, or tap the suggestion to
fill the editable draft. Sending still requires the explicit composer action.
For a completed chat, open Add to chat and choose Suggest next message.

The feature uses a Bridge that advertises `composerPredictions`. Loaded chats
use `thread/sample`. For an unloaded chat the updated Bridge can answer an
explicit request using an isolated metadata turn based on the saved exchange.
Run `node scripts/mobile.mjs validation status` for current candidate evidence.

## Android attachment preview limits, 2026-12-17

Ordinary files use a 20 MiB Android preview budget on the existing download
stream. Native images and visualization documents keep the 8 MiB budget.
Plain text shows up to 65,536 UTF-16 code units. Markdown initially shows up
to 128,000 in either mode and offers full searchable source on demand. Both
viewers indicate when the preview is shortened. The original remains available
through Open and Save. Check `node scripts/mobile.mjs validation status`.

## Shared Android attachment stream, 2026-12-17

Android now reads exact attachment metadata before preview and uses the existing
download stream for both preview and Save. The local 8 MiB preview budget
selects whether to read the body into the viewer or open download confirmation
with the inspected name and size. An oversized preview selection makes no
body request before confirmation and destination selection.

The change uses the installed Bridge contract. The legacy preview URL remains
available to installed APKs. Check the current evidence with
`node scripts/mobile.mjs validation status`.

## Android Markdown attachment reader, 2026-12-17

The attachment viewer opens UTF-8 Markdown in formatted or source mode. Both
modes search locally and jump between matches. The formatted view has a
heading outline. The existing external reader and save actions use the
original attachment bytes. This change uses the installed Bridge contract.

Formatting starts automatically through 5 MiB. Larger Markdown attachments
open as source up to the existing 8 MiB preview limit. Preview starts optional
formatting while keeping source readable. Documents that exceed the line or
table limits remain readable as source. Full-source clipboard copy stays
within 512 KiB.
The reader keeps a compact search index and highlights only visible rows.
Document rendering makes no requests for linked resources. See
`MarkdownFileDocumentTest` and `MarkdownFilePreviewScenarioTest`. The current
check is `node scripts/mobile.mjs validation status`.

## Android chat recovery feedback, 2026-12-16

The new chat screen used the presence of a durable create or first-message
request to show recovery while its normal attempt was still in progress.
Android 0.11.107 shows progress during active submission and receipt checking.
An unresolved attempt offers recovery for the same stored request.

The conversation footer previously advertised manual retry on the first
background read failure even when a normal read was already scheduled. A
readable chat now gives a transient background failure seven seconds to clear.
The first retry is scheduled after one second for primary reads and ordinary
feature observers can wait for their five-second poll. First-load, explicit
read and permanent errors retain immediate recovery. The supplied screenshot
identifies the aggregate footer. Available host logs and aggregate HTTP
counters cannot identify the failed endpoint for that capture.

The candidate check is `node scripts/mobile.mjs validation status`. The two
focused emulator scenarios cover progress and exact first-message recovery,
then transient and sustained read failures in a mounted conversation.

The first sustained-outage test counted read attempts before a five-second
wait for the footer. Some reads arrived before the presentation deadline.
The test now waits for both outcomes within twelve seconds. The failure
receipt and retained fixture are under the validation run
`1d9bc6c8-7b7b-439f-9084-c6a3ba3ff254` and `.local/ui-bff-LlxPcU`.
The fixture can be retired after the failed run is no longer needed for diagnosis.

## Shared Android composer, 2026-12-16

Android 0.11.106 uses the two-line model and reasoning effort control from the
new chat draft in existing chats too. The full catalog label appears on the
first line. The selected effort appears below it when available. Both open
the same settings menu. The existing chat still collapses its editor when the
keyboard is closed.

The regression checks in `ProjectCreationScenarioTest` and
`ComposerReferenceScenarioTest` compare the positions of both labels. The
standalone baseline run stopped at pairing with the legacy fixture before
reaching the composer check. Its diagnostics are in `artifacts/ui-impact`.
The runner retained `.local/ui-bff-9G53PZ` with its instance lock for pairing
diagnosis. Dispose of the fixture after that diagnosis through the fixture
owner's cleanup procedure. Use `node scripts/mobile.mjs validation status`
for the candidate run with the current C# acceptance host.

## Goal activation and editing, 2026-12-16

The reported thread returned global goal tools enabled and effective thread
goal tools disabled on the installed shared App Server 0.178.0. Its stored
active goal had zero tokens and zero time. Native history showed a later user
message and a completed ordinary turn with no goal completion. The check used
read-only calls against that exact thread.

An isolated native loopback test reproduced the inert goal with the thread
flag disabled. With the flag enabled, the same native binary started a goal
turn, continued into a second turn and accepted the model's completion tool
call. Both isolated threads were archived and their profile was removed.
Evidence is in `.local/goal-lifecycle-native/native-result.json`.
[Native goal runtime](https://github.com/openai/codex/blob/rust-v0.178.0/codex-rs/ext/goal/src/runtime.rs)

The candidate checks the effective thread capability before activating a
goal and retains supported pause and remove actions for a saved goal. Android
0.11.105 preloads the typed draft on Plus → Goal, offers an explicit Cancel
while editing and displays the reason when the thread has goal tools disabled.
A completed or removed goal retires older in-flight reads. The Bridge leaves
goal scheduling, completion and the thread's feature selection to App Server.

The normal impact gate passed for source `e6c42513`. It covered 2,013 C# tests,
607 JVM tests, 101 main Android emulator scenarios, the selected Android
profiles and security. The numbered-list selection case initially encountered
a stale UiAutomator object and passed with the same signed APK on retry.
Retained runs are `.local/impact-validation/runs/41a12647-8a01-44cd-85c4-179a6985dd08`
and `.local/impact-validation/runs/7ef27b51-3725-4233-aa5f-53a918cffbce`.
The local [signed APK](../apps/android/app/build/outputs/apk/preview/app-preview.apk)
has version code 119 and SHA-256
`6d590b2a554f5dad355e1bbd870596f773ee531e1642f3a463e03e735c9bae86`.

The installed Bridge backend on port 8787 runs `e6c42513`. Activation
verified permanent pairing, private endpoint boundaries and continuity of
one independent turn on shared App Server 0.178.0. The authenticated goal page
for the reported thread returned `goal_tools_disabled` with pause and remove
available. The temporary pairing was revoked. Readback is under
`.local/goal-lifecycle-update/runtime-tools/activation-boundary-T9wInC`
and `.local/goal-lifecycle-update/installed-check`.

Two generated synthetic corpora from SDK discovery failures remain under
`.local/server-compatibility/b734ae74-73a2-4611-8e70-d314cc85ad16` and
`.local/server-compatibility/768a53e8-b056-4bb5-9f75-da97b81053b5`. The maintained
`node scripts/mobile.mjs server-fixture-cleanup` preview can select them after
the 48-hour retention window.

## Editing a sent message, 2026-12-16

The Android 0.11.104 candidate adds a pencil to supported initiating messages
in idle chats. The confirmation shows how many later turns the edit will
remove. The Bridge checks the confirmed history, then reverts and starts the
corrected prompt in the same chat. The main draft stays separate from the
saved correction. Local file changes remain.

The signed [APK](../apps/android/app/build/outputs/apk/preview/app-preview.apk)
has version code 118 and SHA-256
`765e97d0bfe03c97bdeccc6fe863ab2bacac4a4aae51fc373791c676309ddd87`.
The APK run `9bffd786-65ce-41f7-a5b2-adf6a3d4c41a` passed 94 Android scenarios,
including editing an unloaded chat and preserving its draft. The final
server impact admission `c6f6f74e-dbcc-467d-b0f0-289b86659b2b` reused the exact
APK, passed 2,007 C# tests, the selected Android profiles and security.
The first attempt timed out in project creation. Both project creation
scenarios passed on the same APK and server source in the retry. Failure
evidence remains under `.local/impact-validation/runs/0693df89-e0d4-4777-b84c-1c2250c41191`.

The shared App Server 0.178.0 loopback check preserved the earlier turn,
reverted across a stored compaction checkpoint and accepted the corrected
prompt in the same chat. The isolated chat was archived and its test profile
was removed. Its evidence is in
`.local/stopped-turn-actions/edit-completed-smoke/edit-completed-full.json`.
A separate Bridge HTTP check verified rollback, replacement and receipt
replay from a second paired client. Its evidence is
`.local/stopped-turn-actions/edit-completed-smoke/combined-final.json`.

The first installed diagnostic replaced the prompt but returned an uncertain
receipt while the native history projection caught up. The correction waits
for the exact initiating input and restores journal access after restart. The
journal reads the original edit action and uses the existing settings action
in the edit scope. Normal journal writes normalized the original saved action
while preserving the uncertain outcome.

The Bridge runs `70790081` on port 8787 with App Server 0.178.0. The installed
readback confirmed permanent pairing, private endpoint boundaries and
continuity of two active Desktop turns. Its receipt is
`.local/edit-journal-fix/runtime-tools/activation-boundary-UyVPN2/server-readback.json`.
The final live HTTP edit kept the original prefix, removed one later turn
and completed the corrected turn once in the same chat using GPT-6 Luna at
low effort. Both the HTTP response and the durable journal confirmed acceptance.
The exact edit evidence and state are under
`.local/edit-journal-fix/installed-check/run-fa819483-ffdd-41ba-8f56-de8c896b7892`
and `.local/edit-journal-fix/installed-check/final-journal-readback.json`.

The two quiet test chats identified in the private readback remain idle with
empty queues. The archive API returned `archive_state_unavailable` and
readback confirmed both remain visible. Their quiet registrations are
retained and temporary pairings were revoked. Resume archive cleanup when
the exact Desktop and native owner states agree. The earlier unconfirmed
creation attempt has no durable reservation or observed chat to clean up.

The native API has no atomic expected-tail condition. The Bridge excludes its
own concurrent writes and rechecks the native history immediately before
reverting. An independent native writer can still race. Prompts with
unsupported structured input are unavailable for editing.

Use the [installed lifecycle](pc-server-lifecycle.md) for a fresh readback. The
pinned .NET 10.0.405 SDK is under `.tools/sdk-10.0.405/dotnet`. Add it only to
the launched process's PATH when running the wrapper.

## Continuing an interrupted response, 2026-12-16

The Android composer offers Play for the latest interrupted turn when its
current owner supports continuation. The Bridge starts one empty turn in the
same chat and keeps a cross-device receipt. The stopped turn and its user
input remain in history.

The focused HTTP regression failed on the previous route, which interpreted
the new request as a capacity retry. Seven focused C# cases passed after the
change. A stock 0.178.0 App Server with a loopback model completed a second turn
in the same thread, saw the original prompt once and recorded only assistant
output for the continuation. Its isolated profile was removed. The local
receipt is `.local/stopped-turn-actions/native-result.json`.

Desktop 26.1212.4238.0 exposed no sent-message editor in its connected
app-tools catalog. App Server 0.178.0 can revert from a selected turn onward,
including during active execution. Revert lacks an atomic precondition for an
idle thread with an unchanged history tail. Version 0.11.103 still showed sent
history as read-only. [App Server revert contract](https://learn.chatgpt.com/docs/app-server#revert-thread-history)

Commit `bbd6ac89` passed normal impact validation against `4bda6c6f`.
The 0.11.103 preview APK has version code 117. All 1,973 C# cases and the
selected API 35 emulator checks passed, including the Russian Play action.
The 0.11.103 APK had SHA-256
`77715eb0cd20149b8efae6754b5534ef04ec58eab49566e1c467fc0a94fc9027`.

The runtime-only transaction installed `bbd6ac89` on port 8787. It retained
the shared Desktop, App Server 0.178.0, startup supervision, permanent phone
pairing and three independent active turns. The installed readback passed
200, 401 and 404 checks and confirmed the candidate bytes. Keep the activation
receipt under `.local/stopped-turn-actions/runtime-tools/activation-boundary-ePYSuY/server-readback.json`
and the matching rollback package until a later verified activation supersedes
them. The continuation evidence comes from the isolated App Server and emulator.
Use the installed CLI's `status` and `startup status` with the settings from
`.local/csharp-production-launch.json` for fresh readback.

The primary checkout is on `codex/stopped-turn-actions`. The pre-existing
tracked and untracked changes from local `main` are recoverable in stash
`d7f2fcc7`. Keep the admitted validation receipts and their reused raw results
under `.local/impact-validation` while they support this installed runtime.

## Automatic new chat model and reasoning effort, 2026-12-16

Android 0.11.102 suggests the latest observed pair for the selected PC and
project. Settings → Computers → selected PC holds the optional fallback choice.
The draft always shows the actual pair before sending.

Run `node scripts/mobile.mjs validation run --base 44bc8c2` for the scoped impact
plan, including the project and projectless fixture journeys.

## New chat model and reasoning effort, 2026-12-16

Android 0.11.101 requires a supported explicit model and reasoning effort in
the draft composer before the first send. A confirmed first send remembers the
pair for that pairing. Pending creation and delivery still use exact receipts.

Run `node scripts/mobile.mjs ui --project-create-only --csharp-server` to check
the visible choices and the first-message request over fixture HTTP. Use
`node scripts/mobile.mjs validation run --base f0402ca` for the scoped impact plan.

## Project history readability, 2026-12-16

Android 0.11.100 shows longer titles and secondary local activity times in
project and No project histories. The folder heading identifies the PC and
project once. The date sections still collapse independently.

Run `node scripts/mobile.mjs ui --project-create-only --csharp-server` to
capture both histories. Use `node scripts/mobile.mjs validation run --base
4ddfdbe` for the scoped impact plan.

## New chat layout, 2026-12-16

Android 0.11.99 restores the visible New chat title and places its destination
selectors directly above the composer with the keyboard open. The project
creation journey checks real IME insets, control positions and rendered text
contrast, along with draft retention and the first send over fixture HTTP.

Run `node scripts/mobile.mjs ui --project-create-only --csharp-server` to
capture the draft screen. Use `node scripts/mobile.mjs validation run --base
a059fc3` for the scoped impact plan.

## Android chat feed and first send, 2026-12-16

The 0.11.98 candidate replaces Overview with Chats. The same list serves the
home and conversation switcher. Projects opens directly on the selected PC.
A scoped search can scan the complete non-archived catalog over authenticated
HTTP and reports incomplete coverage separately. New chat starts as a private
draft. The client reserves creation and the first message separately and saves
the resulting thread before advancing to message delivery.

The new authenticated /v1/composer/new route reads host options. Catalog search
tests cover old matches beyond 1,000 chats, empty continuations and source,
query and filter isolation. Acceptance tests use fixture accounts and devices.

Use `node scripts/mobile.mjs validation run --base f83937c` from the standalone
validation checkout. For signed upgrade coverage, pass the verified 0.11.97 APK
and its matching instrumentation APK as `--upgrade-from` and
`--baseline-test-apk`. Follow the installed Bridge lifecycle only after
current admission and a state-preserving activation preflight.

## Shared command approvals, 2026-12-15

Codex Mobile showed the pending approval wait for the reported tester chat.
Stock App Servers 0.172.0 and 0.177.4 with a loopback model fixture reproduced the same
PowerShell `git ls-remote origin refs/heads/dev` approval in one scratch
repository under Auto-review. App Server offered one-time approval, a policy
amendment and turn cancellation. It replayed the identical request ID after
subscription and resolved the explicitly sent cancellation. The test did not
execute Git against the fake remote and removed its profile.

The Bridge now projects the exact native command with Cancel turn when that
is the only refusal decision. It also negotiates required human approvals
and shows the host and protocol of supported managed network prompts.
Android labels the approval above the composer and localizes the one-time
actions without changing their wire values.

Use `node scripts/mobile.mjs validation run --base 7ee43f5` for current
admission. The original tester request's wire payload and approval result
were not captured. Verify the tester's owning Bridge before activation.

## Windows shared compatibility catalog, 2026-12-15

Windows Bridge reads the versioned public catalog for the exact shared runtime
combination. A catalog update only needs a validated repository change. Setup
retains its local provisioning pin and verifies packages independently.

Installed Bridge `0.11.93-preview.8` passed the scoped Mobile shared-mode
checks on Desktop `26.1212.2500.0` and App Server `0.177.4`. See the
[installed evidence](reference/shared-compatibility-20261215.md) for scope.

Build the Windows Setup with
`scripts/mobile.ps1 windows-installer --version 0.11.93-preview.10`.

## Bridge Setup with a retained shared Desktop, 2026-12-14

Setup uses the bundled `CodexMobileSetupInspector` to check the update
boundary. The shared launcher build is reproducible across Setup staging
directories. Setup leaves a matching launcher and its verified configuration
in place during a Bridge update, rollback and interrupted recovery.

The first update from a previously bundled launcher follows the existing
safe replacement path when its bytes differ. Run
`node scripts/mobile.mjs validation run --base 52bd912` for current evidence.
Build Setup with
`scripts/mobile.ps1 windows-installer --version 0.11.93-preview.9`.

## Bridge Setup with multiple Desktop roots, 2026-12-14

Bridge-only Setup selects the Desktop served by the installed shared
launcher and waits for that exact process to exit. Other Desktop roots
can stay open. The App Server update still requires the full Desktop
exit boundary.

The Windows launcher regression reproduced the refusal with one shared
Desktop and another ordinary Desktop in the same Windows session.
Run `node scripts/mobile.mjs validation run --base 7ee43f50` for current
evidence. Build Setup with
`scripts/mobile.ps1 windows-installer --version 0.11.93-preview.8`.

## Android Home five recent entries, 2026-12-14

The local 0.11.96 test build (110) shows up to five Recent entries. When
a fifth regular row is available, the overview uses one row of space above
Recent where the project section leaves room.
Run `node scripts/mobile.mjs validation run --base 73bcf65` for current
validation against the previously tested Home candidate.

## Android Home project pins and lower Recent section, 2026-12-14

Home fits complete project rows into the space above Recent. The waiting
conversation starts Recent when present. Pin projects in the full Projects
list or use a long press on Home. Pins are stored per saved PC and the
remaining rows use the latest chat activity available in the local catalog.
Run `node scripts/mobile.mjs validation run` for current impact evidence.

## Android dark screen background, 2026-12-14

Home and Settings use the same black dark-theme background as Projects.
Overview cards and the bottom action bar use the theme's charcoal container.
The emulator regression reproduced the gray Home status-bar background on
the previous palette. It checks the background behind content and the status
bar on Home, Projects, Settings and Settings search.

Run `node scripts/mobile.mjs validation run` for current impact evidence.

## Android startup and reading profiles, 2026-12-14

Android 0.11.95 (109) refreshes both generated profiles from the current
startup and conversation-reading journeys. The previous profile carried the
old Compose signature for `HistoryScreen`, which left the current history
renderer without matching compiled profile coverage. Both collection journeys
completed on the isolated API 35 emulator.

Run `node scripts/mobile.mjs recheck apk --module performance` for current
functional and controlled measurement evidence.

## Desktop 26.1209.5187.0 qualification, 2026-12-14

The Windows Setup baseline advances to Desktop `26.1209.5187.0`.
The managed App Server stays on the qualified `0.177.4` Windows x64 build.
The installed Bridge passed shared-mode sending, FIFO replay, asynchronous
answers, Send Now, exact turn Stop, archive and historical file download.
The diagnostic clients were revoked. See the
[Desktop compatibility record](desktop-compatibility.md#current-verification-record).

The full recheck exposed a missing review entry for the self-contained
`VisualizationAttachmentTests` class. Fixture selection now keeps the
original ordered history families and test assertions.

Build the Windows Setup with
`scripts/mobile.ps1 windows-installer --version 0.11.93-preview.7`.

## Managed App Server compatibility notices, 2026-12-13

Bridge offers its own update and reports the observed App Server version.
A verified managed release with a different version stays selected and carries
an untested-version notice. Setup and the shared launcher still verify the
managed package identity and the execution boundary. A legacy combined
request applies the Bridge update. First installation can provision the
managed App Server when the package is missing.

Build the Windows Setup with
`scripts/mobile.ps1 windows-installer --version 0.11.93-preview.6`.

## Windows Setup shutdown acknowledgement, 2026-12-13

Setup `0.11.93-preview.3` aborted a combined update after the installed
Bridge CLI timed out waiting for `stop`. Its rollback followed the tray's
old backend PID and failed reading the already absent `instance.lock`.
The log places the failure before the package switch. The reason the
installed tray held on to the old PID could not be established remotely.

Setup now uses the process exit, ownership records, listeners and controller
identity to reconcile shutdown. It can recover the same legacy tray on a
later run and fences off state acquisition while closing the drained
controllers. The Windows PowerShell transaction fixture exercises recovery
and refuses live, replaced or otherwise unverified owners.

Build the corrected Setup with
`scripts/mobile.ps1 windows-installer --version 0.11.93-preview.4`.

## Model and effort after a completed Desktop turn, 2026-12-13

The shared Desktop app-tool test and the separate ordinary App Server user
message test both passed on Desktop `26.1209.4107.0`, App Server `0.177.4`
and installed Bridge `0.11.92-preview.4`. Each Mobile follow-up used a
different model and effort in the next native turn of the same chat, without
an approval prompt. The earlier test used a cross-thread instruction that
prompted the assistant to ask for confirmation. A neutral greeting now
establishes the Desktop app-tool turn before testing the composer.

The server implementation passed without a change. The two exact-ID test
chats were archived and both temporary pairings were revoked. The
[diagnostic helpers](../scripts/diagnostic-chats.mjs) now keep the greeting,
input correlation and final turn checks together. Use the [shared App
Server acceptance steps](desktop-compatibility.md#shared-app-server-acceptance)
when the Desktop or App Server fingerprint changes.

## Desktop 26.1209.4107.0 and App Server 0.177.4, 2026-12-13

The Windows Setup qualifies the exact managed Windows x64 App Server
`0.177.4` build and sets the tested Desktop baseline to `26.1209.4107.0`.
The installed Bridge `0.11.92-preview.4` passed the live shared-turn,
async-answer, Send Now, Stop and archive checks with those upstream versions.
The Windows qualification update uses the existing Android `0.11.93`
release (build 107).

Run `node scripts/mobile.mjs deliver status` in the release checkout for the
publication receipt. The Bridge-only Setup replaces the shared Desktop
launcher at a verified idle boundary and retains the exact App Server
selection and its running process.

## Windows overview repaint fix, 2026-12-13

The overview now fills owner-drawn button and switch backgrounds before
painting their text or icons. The failure was reproduced with a prefilled
buffer in the 150% layout test. The regression covers the button corners and
switch surfaces with the actual card colors. The English and Russian form
passed at 96 and 144 DPI. `BridgeWindow.Tests.exe --visible --ru` opens the
isolated fixture with synthetic devices and versions for a desktop check.

Run `node scripts/mobile.mjs validation run --base d7a231729ac9f460c6a1eaac74079ea9d5b2490b`
before the current local Setup. Use the Bridge-only transaction when the
installed launcher can be replaced without interrupting an active Desktop.

## Windows Bridge overview, 2026-12-13

The Windows status window shows Desktop mode, phones, connection and both
update targets together. Shared restart is a separate, confirmed operation
handled by the launcher that owns the session. The isolated Windows form
passed English and Russian layout checks at 96 and 144 DPI. Its snapshots
use synthetic devices and versions. Live restart and installed behavior
remain unverified. Keep an active or unverified Desktop running.

Run `node scripts/mobile.mjs validation run --base d85289f9b853e40a3a407b4789256cbf5700e48d`
before the local Setup handoff. Recheck installed versions, the active
owner and idle state before applying Setup. Preserve newer runtime fixes
and existing pairing.
## Android 0.11.93 preview 1, 2026-12-13

Build 107 combines projects and recents on the overview. Open a row for
its chats, use the separate plus for creation, and use the folder in the
multi-PC switcher to browse another computer. Settings includes section
shortcuts and search. Desktop activation still requires an explicit action.

The signed upgrade starts from public build 106. This APK uses neutral
push configuration. The release includes the preceding visualization
source fix. No Windows installer is part of the Android release.
The signed candidate passed 579 JVM tests, lint, 212 Node checks and
1,952 server tests. In the first upgrade run the projectless history
assertion timed out after an accepted send. The focused run passed both
creation journeys, navigation, three-PC settings and HTML previews after
separating the synthetic device rate windows. The APK bytes did not change.
Review of the dark settings capture found a black Back arrow on the dark
background. The corrected candidate sets foreground colors explicitly and
checks the actual pixels in the theme journey. Use the complete signed-upgrade
validation for release admission.
Run `node scripts/mobile.mjs deliver status` in the release checkout for
the delivery result. The emulator cannot establish physical phone behavior.

## Assistant visualization recovery, 2026-12-13

The 0.11.92 server passed raw directives to the Android fallback and treated
linked screenshots as unavailable workspace files. The server now projects
authenticated HTML and image attachments for the source thread. The existing
APK already supports both. Seven of the initial ten regression cases failed
on the release source. The focused HTTP, projection and citation run passed
44 tests after the fix. Desktop's own widget rendering is independent.
Run `node scripts/mobile.mjs validation run --base 5cff95b4bcdc773f47d3a7e89e6fc7fc5f09ed07`
before the local server update. Check the original threads after activation.

## Codex Mobile 0.11.92 preview 1

This release pairs Android 0.11.92 (106) with Windows Bridge
0.11.92-preview.1. It includes the chat switcher, explicit HTML preview,
compact history, scheduled task management and verified Android preloads.
Use **Settings → App updates** to check manually or turn off background
downloads. Android asks for confirmation before installing an update.
The public APK uses the established signing certificate and neutral push
configuration. The public upgrade baseline is 0.11.91 (104).

Run `node scripts/mobile.mjs deliver status` in the release checkout for
the current publication record. Local activation has its own readback.

## Android GitHub preloading, 2026-12-12

The previous prompt sent the user to Settings before downloading anything.
The Android candidate now preloads a verified APK by default and offers
installation on entry. WorkManager requests a six-hour interval with a
connected network and adequate storage. Turning off downloads preserves
foreground discovery. The isolated UI scenarios use synthetic releases
and installer callbacks. No APK was published or installed on a phone.
The public 0.11.91 APK matched its checksum, package and signing identity.
Use a higher version name and code for the next release.

The 15 focused JVM checks and three emulator update scenarios passed.
Two larger runs stopped at the same picker assertion. The 1080 × 1920
diagnostic frames showed the Priority section taking the available height
above the keyboard. The fixture now scrolls to the matching Today row and
checks the project with the keyboard open. This test passed in isolation.
The picker implementation is unchanged.

Run `node scripts/mobile.mjs validation run --base 52396031beefba5a0dc49ce0f4dd41eac7e892dc`
in the isolated checkout. No PC server action is required.

## Scheduled tasks and compact history, 2026-12-12

The previous installed source is `7506cc864f53f826b7dcebbf901bf6cf04742c6d`.
The candidate adds per-PC scheduled runs, Desktop-managed tasks and a
single expandable summary for long mixed activity. Isolated Android
scenarios cover separate machines, task management and compact history.
Check live Desktop capabilities separately. Manual runs create new chats.
No APK or source publication was requested. The next verification is
`node scripts/mobile.mjs validation run --base 7506cc864f53f826b7dcebbf901bf6cf04742c6d`
from the isolated checkout.

## Desktop activity and compaction, 2026-12-12

The previous projection treated context compaction as an unsupported event.
A read of the affected conversation found two native events with IDs and
both timing fields. No content from the conversation is used as a fixture.
The initial focused projection run failed 12 cases. The new authenticated
HTTP cases then exposed missing group captions and the hidden marker.
After both fixes all 66 focused projection and history tests passed.

The Android scenarios use synthetic messages, two named agents and explicit
action disclosure. They cover the running and completed layouts, saved and
undated compaction, and one marker when reopening folded work. See ADR 078.
Validate the combined source against the installed project and queue fix
with `node scripts/mobile.mjs validation run --base 0e04f0b2c69aa52f3a6979fa0f58b1847671e917`.
The integration branch includes the earlier switcher and HTML viewer work.
Production activation and phone acceptance require separate evidence.

## Android quick chat switcher, 2026-12-12

The [Android reference and test notes](reference/chat-switcher-20261212.md)
cover the full-height list, PC filters, compact rows and local calendar groups.
The original two-PC layout reproduced the repeated PC label and four-line
rows. The replacement passed the Russian layout and English month grouping
checks on an API 35 emulator. The source change leaves the PC server and
stored sessions untouched. No release or physical phone test is included.

The follow-up covers the header, overflow and copy commands and the new
opt-in viewer for ordinary HTML workspace links. The first HTML file
reproduced the missing action. Its server media type is generic binary.
Local API 35 tests now check explicit activation, isolated interaction,
system Back, reopening and refusal for unrelated files. No server update
or publication is part of this change.

For the release gate, run
`node scripts/mobile.mjs validation run --base 5758b5cda9cef546b040ee3c3fed718232732d53`.

## Project assignments after Desktop profile migration

The managed App Server can return a null project for a chat assigned in the
local Desktop profile. On Windows the observed profile had moved to SQLite
while the previous JSON file remained present. Bridge reads the current
settings table in a bounded read-only transaction and resolves the local ID
through the existing host map. Pending Desktop messages use the same source
selection. SQLite settings schema 1 with a rollback journal is supported.
An unavailable or unsupported database cannot revive the old snapshot.

The isolated HTTP check with App Server `0.177.3` confirmed the affected chat
in Recent and its named folder and excluded it from No project. Android clears
only a confirmed project rejection before a new attempt. Check
`node scripts/mobile.mjs validation status` for the frozen candidate and repeat
the authenticated checks after installation. Physical phone acceptance is separate.

## Tested App Server and copyable versions

The Windows package marks the verified managed App Server `0.177.1` x64 as
tested. Its existing compatibility warning applies to other observed versions.
The Connection tab allows selecting and copying the version details.
Run `node scripts/mobile.mjs validation status` in the candidate checkout for
the current evidence.

## Shared App Server question answer confirmation

With Windows Desktop `26.1209.2433.0` and managed App Server `0.177.1`, a
Mobile answer reached the active turn while Bridge `0.11.91-preview.21`
reported an uncertain outcome. Read the verified answer in the local rollout
using the original prompt's turn and call identity. Preserve direct answer
receipts from older rollouts and keep unknown outcomes fenced. The
[Desktop compatibility record](desktop-compatibility.md#current-verification-record)
describes the live baseline. Run `node scripts/mobile.mjs validation status`
in the candidate checkout for the release checks.

## Completing an acknowledged Bridge shutdown

After the backend drains, Setup waits for the tray and startup supervisor to
exit. If quit was already accepted and those exact processes are still
present, Setup rechecks the stopped backend and closes the remaining Bridge
processes, supervisor first. The installation proceeds after exit readback.

## Setup window from Bridge

Bridge starts verified Setup directly without a console and waits for the
selected operation to finish. Setup keeps its command-line entry points for
payload validation and background preparation.

## Recycled Bridge ownership PID

Setup checks a running PID's image name and start time against the creation
and write times of each Bridge ownership record. If both timestamps predate
an unrelated process by more than filesystem rounding, Setup can preserve
that process and archive the record. The checks run again under the server's
exclusive recovery guard. Verify the update on the affected Windows machine.

## Bridge ownership after restart or crash

Setup rechecks the installed Bridge control channel before classifying it as
stopped. It archives verified dead-process ownership records under the
server's recovery guard without starting the Bridge or App Server for cleanup.
The log distinguishes a delayed control response, live PID, unrecognized
record and existing recovery guard. Verify installation on the affected
Windows machine after the installer checks pass.

## Bridge backend recovery during Setup

Setup observes the installed Bridge again at the drain boundary. A backend
restart during staging is handled by verifying the current process for the
same Bridge owner before shutdown. A refusal before shutdown leaves staged
files for inspection and lets the next attempt start with fresh observations.
Windows file properties show the Setup release, including a preview suffix.
The confirmed Setup window writes a per-run diagnostic log and offers to
open it after the operation returns.
Run `node scripts/mobile.mjs validation status` in the candidate checkout for
the current evidence. Verify installation on the affected Windows machine.

## Bridge update downloads

Bridge checks the configured release channel while running in the Windows tray.
The **Download updates in the background** setting defaults to enabled and
persists separately from the Bridge profile. Bridge caches the verified Setup
package for its own update, which the user confirms in Setup.

## Windows Setup shutdown readback

Setup holds the shutdown helper's process handle until it reads the exit code.
On Windows PowerShell 5.1 a detached process object could lose that code after
the helper had already completed, causing Setup to report a failed closure.
The regression runs a real GUI helper from Setup's PowerShell path and checks
successful completion, a reasoned refusal and a silent failure.

## Bridge in the Windows Start menu

Windows Setup installs **Codex Mobile Bridge** for the current user's Start
menu. Its shortcut opens Bridge or restores its window from the tray. Start
ChatGPT Desktop from that window. Setup retires the shared Desktop shortcuts
it used to create on the Desktop and at sign-in. The Bridge supervisor
continues to handle its own Windows sign-in startup.
Run `node scripts/mobile.mjs validation status` in the candidate checkout for
the current evidence.

## Windows Setup update recovery

The Setup window shows the chosen operation, its closure confirmation,
progress and the result. The same package can update a stopped Bridge or
managed App Server. Setup verifies process ownership, closes the required
components and reconciles interrupted updates before replacing the package.
Run `node scripts/mobile.mjs validation status` in the candidate checkout for
the current evidence.

## Managed App Server compatibility warnings

Bridge warns in the Windows tray and the Connection tab when it observes an
untested managed App Server version. The shared Desktop launcher and Setup
can use a newer verified local managed package. A Bridge-only change preserves
independent App Server processes and the last tested qualification.
Run `node scripts/mobile.mjs validation status` in the candidate checkout for
the current evidence.

## Managed App Server 0.175.0 on Windows x64, 2026-12-10

Windows Setup `0.11.91-preview.10` qualifies the official managed Windows x64
`codex.exe` from App Server `0.175.0`. The running daemon and the selected
package matched the exact OpenAI release digest. An isolated App Server run
verified scoped MCP approval, including a one-time control and a separate chat.
The installed Bridge sent a diagnostic turn over the authenticated public API,
consumed two queued follow-ups in order, and retained exact-operation replay
without duplicate input. The historical workspace download matched its source
length and digest. Project folders rely on the verified shared Desktop owner.
Builds use .NET SDK `10.0.405` and the `10.0.16` security servicing release.
Run `node scripts/mobile.mjs deliver status` for the release receipt.

## Shared MCP session approval, 2026-12-08

Bridge supplies `Allow for this session` for an exact, supported MCP tool
confirmation that advertises session permission. The response sends the explicit
session choice to the same native request. Codex retains the approval for its
native scope and session. The existing Android client displays the option from
the question page.

Run `node scripts/mobile.mjs validation status` in the release checkout for
available validation evidence. Use the guarded Windows Setup for installation.

## Shared Desktop launch notifications

The shared launcher records a Desktop version mismatch in its launch status.
A verified connection completes without a version notification. The launcher
still reports a failed manual launch or a connection timeout, and Bridge
warns when it detects an updated Desktop running outside the shared launcher.
Run `node scripts/mobile.mjs validation status` in this checkout for validation.
Setup applies the update after Desktop exits and releases the shared launcher
lease. See [the Windows update instructions](windows-installer.md#install-a-bridge-update).

## Desktop ordinary relaunch after update, 2026-12-06

Desktop `26.1201.5006.0` reopened through its updater after the previous
shared launch exited. Its bundled App Server `0.174.0-alpha.17` held the
writer while the Bridge remained connected to the separate managed `0.174.0`.
The Bridge recorded three `session_in_use` queue refusals. A quiet Mobile API
send to a managed-only chat produced one native input and one completed reply.
The updated Desktop passed the shared launcher's preflight while ordinary
Desktop was still running.

The correction reports the verified Desktop mode in Bridge, surfaces a
nonblocking notice of an ordinary post-update launch and keeps the existing
confirmed switch action. An explicit writer refusal before message dispatch
preserves the draft. Earlier operation review states remain in place. See the
[Desktop update check](desktop-compatibility.md#desktop-reopens-after-its-own-update)
and `node scripts/mobile.mjs validation status` in this checkout.

## Project chat creation with two Desktop instances

The managed shared Bridge uses the shared Desktop's verified app-tools endpoint
for project reads and assignment synchronization. A project visible only in that
Desktop's history also supplies the project for a new chat opened from the
existing chat's menu. A stale projectless request cannot override that assignment.
The aggregate deadline allows eight seconds for the bounded Desktop history
scan across both Desktop instances.
Run `node scripts/mobile.mjs validation status` in this checkout for the impact
validation evidence.

## Completed history with late subagent activity

Bridge `0.11.91-preview.7` exposed preceding work and a late subagent status as
root rows when the status arrived after the final answer. Authenticated readback
reproduced both symptoms on the reported completed turn. The server now uses the
explicit final-answer phase to place the disclosure and includes late terminal
subagent activity in its expandable body. The Android app uses the existing
history contract. Run `node scripts/mobile.mjs validation status` in this
checkout for validation evidence.

This tree defaults to the public GitHub release channel and neutral Push
configuration. It includes a verified snapshot of the pinned compatibility test
source for clean clones. Configure private deployments in the local operator
workspace and bind build artifacts to that configuration. See the
[tool registry](tooling.md) and [validation](test-validation.md).

The Bridge window and tray menu in a shared Windows Setup profile open Desktop
through the installed shared launcher. **Restart in shared mode…** switches an
ordinary background Desktop after the operator confirms that its work has
finished. The Windows launcher suite tests graceful exit of an isolated hidden
app, refusal and exact process matching. Run `node --test tests/windows-installer.test.mjs`
on Windows after changing this path. See the [Bridge window guide](windows-tray.md).

## Release transition

The Windows installer qualifies Desktop `26.1123.13983.0` for shared chat
operations with managed App Server `0.174.0`. A Bridge update can adopt the
exact newer managed App Server that is already selected and running. Setup
advances the staged launcher qualification and keeps the previous qualification
in the rollback package. See the [live verification record](desktop-compatibility.md#current-verification-record)
and the [shared browser result](desktop-compatibility.md#built-in-browser-with-shared-desktop).

Computer Use confirmations with a described application and an omitted tool
name have one-time Allow and Decline choices on the existing Android client
after Bridge is updated.

The shared launcher starts the registered Desktop and posts a short Windows
notification when its version differs from the tested baseline. The launcher
records the warning in its status and opening Desktop needs no acknowledgment.
The Bridge update includes the shared launcher, preserves its configured App
Server and keeps the previous launcher with the rollback package. Full
shared-Desktop send and queue readback belongs to a verified shared launch.

Windows Setup 0.11.91-preview.2 supports an existing self-contained Bridge
server by checking its bundled x64 runtime before the update. The new package
still checks its shared runtime dependencies. The Android package remains
available in the 0.11.91-preview.1 release.

Use `node scripts/mobile.mjs deliver status` in the public checkout to read the
current delivery receipt. Release asset upload uses the publisher's standard
GitHub CLI sign-in.

Use an explicit release channel configuration for packaging. Builds that need an
operator's existing Push subscription may use the ignored `.local/push-public.json`
configuration on their private channel. Public release plans require neutral Push
configuration and public-safe Windows source metadata.

For a Windows release with a qualified native package, review the exact version
and binary digest in `config/app-server-compatibility.json`. Setup embeds that
pin and delivery publishes it alongside the Windows release manifest. Check the
bound update paths with the [Windows installer guide](windows-installer.md).

Keep the legacy release channel available while checking installed updater
compatibility. Establish anonymous release reads, signed upgrades and deployment
configuration continuity before moving an existing installation to a public
channel. Inspect the exact repository and attached packages before publication.
