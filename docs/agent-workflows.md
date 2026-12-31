# Domain workflows for agents

Read the section for the code you are changing, alongside the affected
[OpenSpec capability](../openspec/specs/), [API contract](../contracts/README.md)
and [accepted tests](../contracts/feature-baseline.json). Keep the latest
decision and its evidence distinct from earlier experiments.

## Test delegation

Follow [the shared test defaults](../AGENTS.md#test-runs-in-every-session)
for every task. The coordinator starts the [compact runner](test-validation.md#compact-agent-output)
and waits for its result. A long runtime alone never needs a second agent.
For a focused command without a summary mode, capture both output streams
in a private task log, preserve the exit code and report only the outcome.
Apply [workspace cleanup](tooling.md#workspace-cleanup) to temporary logs.

When independent test work needs reasoning, use `gpt-6.2-sol` with `xhigh`
if the client supports it. Start with a short, self-contained task when
possible. Include the relevant command and flags, failing check or expected
behavior, local evidence path, allowed files and who owns the shared run.
Leave normal logs and unrelated chat history out of the handoff. If the
requested model is unavailable, handle the focused work in the current
session. The [live diagnostic policy](diagnostic-chats.md#model-selection)
still governs turns submitted to a real chat.

Ask the worker to return the outcome, any change and the evidence path.
For failures, include the first actionable error and the smallest useful
reproduction. Expand the excerpt only if the cause remains unclear. Keep
secrets and private content out of the response. The coordinator reuses
matching evidence and owns any necessary retry.

## PC host, API and storage

- Use [operations](operations.md), the [installed C# host record](reference/csharp-production-cutover-20261107.md)
  and the exact local Bridge descriptor for current production. The
  [direct-ingress record](reference/direct-mobile-ingress-20261107.md) covers
  the router-facing LAN listener and loopback-only PC controls. Preserve
  socket-peer admission and the separate shared proxy setup.
- Use the [Windows Bridge guide](windows-tray.md) for isolated previews and CLI
  automation. Test the native UI only when appropriate. Never restart the
  user's Desktop to test launch. Preview must not register login startup,
  follow linked state paths or replace another owner. Keep process supervision
  platform-neutral and Windows-specific hosting in the Windows host.
- Source-sensitive ASP.NET endpoints and groups need `WithSourceFence()`.
  Admit mutations after authentication and before body binding. Capture
  GET/HEAD after closed-query validation. Keep the original source, device and
  native generation through post-body/filter and final writer checks. Preserve
  intentional source-independent auth, Desktop and maintenance routes. Route
  metadata and held-request positive/negative tests are required.
  [Hosting and source fences](reference/csharp-production-hosting-20261106.md)
- Keep Preview guards, explicit isolated state/ports, no-links validation and
  live-lease refusal. Production-mode testing uses owned synthetic state until
  the source-bound activation plan is ready. The owner's standing authorization
  covers automatic compatible PC server updates after completed server changes;
  do not request another confirmation. Follow the canonical
  [restart/update algorithm](pc-server-lifecycle.md), including same-package
  recovery, evidence reuse, process ownership classification and failed-attempt
  reconciliation. Reuse matching lifecycle evidence with current owner/state
  observations; do not repeat research or wait for unrelated Desktop activity.
  Drain affected Bridge work and verify continuity, retained state and endpoints.
  If safety cannot be established, report the concrete blocker instead of
  treating a staged package as completed delivery.
- Test the C# server with its [native acceptance profiles](reference/csharp-native-acceptance-20261106.md).
  Their synthetic upstream does not replace actual Desktop or FCM checks.
  Recreate the mutable legacy comparison corpus for each full C# aggregate.
  Reuse only vectors whose readers leave them untouched. Keep the
  [frozen oracle](reference/legacy-source-retirement-20261107.md) separate from
  production and retained rollback state.
- Follow the [quiet diagnostic chat lifecycle](diagnostic-chats.md) for every
  real Desktop/native test chat. Exact-ID production Push suppression and a
  dated TEST title precede its first turn. Push acceptance targets only isolated
  test devices. Retain ownership receipts, archive settled chats in `finally`
  and report deferred cleanup; never infer ownership from a title.

## Shared App Server account changes

When changing account discovery, readiness, or source authorization, run
`AccountSourceTests` and `LocalCodexLbRpcTests` through the server-source
impact plan. Keep the same phone pairing across ChatGPT account changes
and the OAuth → accountless codex-lb → OAuth transition. Exercise the
transition on one native connection with the previous OAuth session still
stored. The active App Server selects authority. Keep provider verification,
restricted commands, and invalidation of prior in-flight work in that test
boundary. For installed readback, verify readiness and check the paired catalog
against known IDs from the current native listing. In managed account-following
mode, verify IDs from at least two providers when the profile contains both.
Use a continuation or exact lookup for chats outside the first page. Report the
installed mode separately from the isolated transition test.

## Desktop history and read recovery

Chat archiving uses the [server-native archive contract](chat-archive.md).
Do not equate native `notLoaded` with absence of an independent Desktop writer.
Use exact receipts and affirmative archived-state confirmation; active or
unverified authority never authorizes takeover or a UI fallback.
For a verified idle Desktop owner, use the documented `set_thread_archived`
app-tools operation through the server adapter. A refusal for a different tool
name does not establish that owner-side archiving is unavailable.

- Start with [history maintenance](original-history-maintenance.md) and its
  versioned source matrix. Preserve original text, linked attachments, ordinary
  commentary, live progress and child destinations in source order. A read
  must never start or resume a chat, take a writer lease or mark it read.
- Keep the [Desktop hierarchy](reference/desktop-history-groups-20261031.md)
  and [lazy disclosure](reference/lazy-history-groups-20261031.md). Closed
  descriptors are intentional spans. Load a body on explicit expansion and
  reuse it. Keep earlier-turn paging at the top, group paging and retry local
  to the group, and the original reading anchor stable. Use the current
  Desktop view for active and completed outlines. The retired grouped HTTP
  view is historical.
- Preserve [live action grouping](reference/active-history-groups-20261031.md)
  and [typed outcome handling](reference/active-history-outcomes-20261031.md).
  Failed, unknown and singleton tools stay lazy in active work. Retain exact
  failure and exit information in explicit details, and preserve boundaries
  for pending input, media, messages and subagents.
- Keep [routine polling quiet](reference/quiet-history-loading-20261101.md).
  Show the floating initial spinner only when the reading window is absent.
  Use a fixed loading slot at the group arrow, retain cached bodies and avoid
  shifting headers. Ordinary failures share [bottom recovery](reference/conversation-read-recovery-20261101.md).
  Deduplicate equal causes, count distinct ones and retry failed reads without
  fetching closed bodies or replaying writes.
- Continue [automatic foreground read recovery](reference/automatic-read-recovery-20261107.md)
  with capped backoff and retained windows. Keep GET-only pooled-connection
  recovery, TLS negative controls and POST no-replay behavior. Retain lifecycle
  ownership and prove a mounted chat can recover without a tap.

## Composer, queue, pending input and goals

- Follow [original ChatGPT maintenance](original-composer-maintenance.md) and
  its [state matrix](reference/composer-state-matrix.md) for every bottom-block
  change, including styling, IME, voice and state. Verify the original APK and
  trace the actual components and handlers. Reconstruct in native Compose and
  test behavior before visual comparison. Record exact version/class/resource
  and action references. Keep extracted code/assets outside the shipped app.
  Screenshots and candidate-only tests cannot establish fidelity.
- Use the ordinary running Desktop's audited local peer. No special launcher,
  restart, navigation or binding footer is required. An unloaded chat can use
  the direct server fallback. A writer conflict fails without takeover.
  [Owner routing and protocol](existing-desktop-queue.md)
- Keep new writes on the shared native queue. Preserve older stored rows for
  explicit recovery. Use the connected queue tray with formatted previews,
  independent drafts, exact model/plugin context and complete file/image
  delivery. The ordinary Desktop remains responsible for its live queue and
  dispatch. Native image context keeps both display bytes and model path.
  [Queue layout](reference/connected-queue-20261030.md)
- Use the [audited queue protocol mapping](reference/desktop-queue-v3-20261115.md):
  admitted stream 13 selects queued-state method version 3; stream 11 retains
  version 1. A fast GET or owner discovery does not establish write compatibility.
  Verify actual active HTTP enqueue, exact-operation retry and subsequent Desktop
  consumption; do not probe mutation versions or replay an ambiguous result.
- Use fresh reads, per-chat serialization and durable source-scoped receipts.
  Verify an active history prefix against an ordered immutable item boundary.
  Keep pre-dispatch refusal separate from uncertain delivery after dispatch.
  A lost acknowledgement is never authority to replay. Preserve the documented
  cross-client race where there is no atomic revision condition.
  [Recovery](reference/queue-recovery-progress-20261031.md)
  · [Transport audit](shared-queue-audit.md)
- Keep current questions and [narrow empty-form MCP confirmations](reference/pending-mcp-confirmations-20261031.md)
  independent of persisted transcript rows. Revalidate current source, owner,
  turn and request. Consent is explicit; offer persistent consent only when the
  current request advertises it, and forward the selected native persistence
  metadata to the owner. Never invent a local remembered grant. Do not send consent as
  a message, auto-approve or disclose raw tool arguments. A shared native
  filesystem permission grant lists every exact path and access mode and applies
  to the current turn. A command approval displays the entire action, its
  working directory and the supported one-time choices. Keep unsupported
  approval, verification, authentication and field-bearing forms with their
  native owner.
- Goals use the mounted editor through Plus or Edit with explicit goal intent.
  Keep independent drafts, attachments/settings, replacement consent, receipts
  and the compact pause/play status row. Keep separate creation and revision
  checks. Supported server actions remain available. For Desktop-owned goals
  without a verified forwarding handler, show localized continuation guidance.
  The fork fallback remains deferred until explicitly reopened.
  [Composer mode](reference/goal-composer-mode-20261101.md)
  · [Goal resume audit](reference/goal-resume-api-audit-20261101.md)

## Android Settings design

- Keep Settings as a set of focused sections with centered screen titles.
  Place each new control in an existing section by the user's task and the
  scope it affects. Give it one canonical home. A summary or shortcut can
  link there when helpful. Use the shared settings rows, cards and controls.
- In Computers, use one card per saved PC. Put verified connection status
  first after the name. Keep it distinct from the running state of Codex
  and the active PC for chats. Show dictation support only when confirmed.
  Put addresses and less common actions in the PC details.
- In Notifications, let users scan delivery for every saved PC, including
  disabled PCs. Name the affected PC before a delivery change, setup or
  test action. Inspecting or changing notifications for a PC preserves the
  current chat PC. Keep PC reachability, delivery preference and delivery
  problems distinct so a status can lead to the right action.
- Group the shared vibration preference and Android system controls under
  a clearly named phone scope. Show the selected preset in one row and
  reveal the choices on demand. Keep Android app permission and category
  settings distinct from the app preference. Surface actual blocks with the
  relevant Android or PC recovery action. Use one shared notice for a
  phone-wide issue and keep a PC-specific problem with its affected PC.
- Keep the daily Quiet hours switch and its phone-local start and end times
  in the Notifications phone section. Keep the schedule independent of the
  selected PC and vibration preset. Apply quiet hours to each eligible alert
  on its existing channel at the time it is posted.
- When adding or moving a setting, review the whole section and the path
  from the Settings home. On a narrow layout and with enlarged text, check
  that the scope, current value and blocked-state action remain evident.
  For notification layout changes, check one and multiple PCs, both themes,
  English and Russian labels, and the return from Android settings where
  affected. Follow [remote navigation](../openspec/specs/remote-navigation/spec.md)
  and [native notification behavior](../openspec/specs/native-chat/spec.md).

## Pairing, live probes, dictation and localization

- Pairing belongs to the PC host, independently of the native account. Preserve
  stable host scope and the permanent refresh credential. Keep short-lived
  access tokens, one-use enrollment, explicit revoke and TLS. Account changes
  invalidate source caches and pending replies and pause saved queue rows.
  A source change, network failure or generic HTTP 401 must not erase pairing.
  [Account and source sync](reference/account-source-sync-20261101.md)
- For native auth changes, verify the credential cache, same-email workspace
  identity and the relevant live quota, transcription or execution boundary.
  Keep local native auth separate from remote shared-server authority.
  Use a dedicated test session and the
  [diagnostic model selection](diagnostic-chats.md#model-selection) rules.
  Report unavailable model checks and continue independent work.
- Stop in recorded dictation inserts editable text. Only the separate explicit
  recording Send action can request delivery after transcription. Preserve
  independent answer/queued-text review, retry and error states. Test actual Stop
  touches, including a repeated touch in its former hit area. Admit Skip before
  cancellation or close and retain the form and audio if refused.
  [Session composer](../openspec/specs/session-composer/spec.md)
  · [Question dictation](reference/question-voice-review-20261104.md)
- Keep Attach files, Goal, Plugins in that order. Pair English and Russian
  resources for app-owned labels, actions and accessibility descriptions,
  inheriting system locale with English fallback. Preserve source text and
  sentinel values. Retain native RU/EN/fallback and static mutation/coverage
  tests. Review helper-return labels where static analysis is bounded.
  [Locale evidence](reference/system-locale-goal-followup-20261101.md)

## OpenSpec closeout

Keep unfinished changes under `openspec/changes` and use the pinned OpenSpec
CLI to archive completed work. Compare every delta with its live capability
before applying it. If the live requirements and scenarios already match, use
`openspec archive <name> --skip-specs --yes` and verify the live spec bytes are
identical afterward. If the delta differs, reconcile it against the accepted
behavior before archiving. Run strict validation after either path.

## Security and verification evidence

Use the [validation policy](test-validation.md) and [security tools](tooling.md#security-delivery).
Require current secret/history/SAST/advisory evidence for exact admitted bytes.
Keep exceptions narrow, reasoned and expiring. A failed parser, scanner, advisory
lookup or missing coverage fails admission. Keep raw source and internal-use
rules private. Preserve the owned scan parent, exact-ref local mirror and the
real ordinary/current/history fingerprint positive and negative controls.

Report timing, environment and evidence provenance. Reproduce behavior against
the real serialized adapter output and native consumer when replacing a
transport. Keep positive text/file/image and negative unsafe/in-flight cases.
Verify actual unique delivery and retained drafts/state instead of only UI
visibility. An accepted check stays named unless a replacement is explicitly
reviewed. Keep historical experiments and authorization records in
[the archive](agent-instructions-history-20261109.md).
