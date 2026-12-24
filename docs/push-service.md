# Shared native push service

## Ask an agent to set up Push

Open the Codex Mobile repository with an agent on the PC that runs the Bridge.
Use this request.

> Set up Push notifications for my Codex Mobile Bridge using the instructions in
> `docs/push-service.md`. Reuse my relay if it is already configured. Otherwise,
> create and deploy the Firebase and Cloudflare resources for my installation.
> Configure the Bridge to use the relay and verify delivery on the isolated
> Android emulator. Prompt me when I need to sign in or make an account decision.

Android APK 0.11.117 receives its Firebase configuration from the paired Bridge.
For a first installation or an older Bridge, use the published
[Windows Setup v0.11.117-preview.2](https://github.com/kostazol/codex-mobile/releases/download/v0.11.117-preview.2/CodexMobileSetup.exe)
and follow [the Windows installation guide](windows-installer.md).
Configure a compatible Push relay and the Firebase settings after installation.

The agent identifies the installed Bridge, the exact APK package and any existing
relay. For a working relay, follow [the Bridge configuration steps](#configure-an-installed-bridge).
For a new relay, follow [the provisioning steps](#provision-a-new-relay).
The account owner completes Google and Cloudflare sign-in, chooses the intended
account when needed and accepts any provider terms. Report a required plan
change or organization policy block to the owner before proceeding.

End by reporting the paired Bridge configuration read and the emulator delivery
result. The phone owner pairs with the Bridge and enables notifications for that
PC, including the Android permission. The same signed APK supports both modes.

## Historical deployment notes

The [hosting inventory](hosting-inventory.md) describes where each installation
keeps its settings. The historical production relay used Cloudflare Workers
with D1 and Firebase on Spark.

The C# migration candidate now implements the protocol in the portable server's
separate `--push-relay` host. It has not replaced the deployed Worker. See
[relay implementation and deployment boundary](reference/csharp-push-relay-20261106.md).
The deployment snapshot below is historical evidence, not live verification.

On 2026-10-30, the maintainer's Firebase and Cloudflare resources were deployed.
The relay passed a public health check. The first configured GitHub prerelease
was `v0.11.7-preview.1`, which bundled the Firebase options in the APK at the
time. Real FCM receipt and routing passed in the Google Play emulator.

The [2026-11-14 reliability correction](reference/completion-push-reliability-20261114.md)
records local source fixes for automatic observation, durable admission, known
relay rejection and Android notification posting. It distinguishes reproduced
failures and candidate verification from activation of the existing PC/Worker
and installation of the Android candidate. That source record does not update
the historical deployment checkpoint below.

### Deployment snapshot (2026-10-30)

- Firebase project `example-value`, sender number `example-value`, Spark plan.
  Analytics is off; FCM HTTP v1 is enabled.
- Registered preview package `dev.codex.mobile.debug`, Android app
  `example-value`. Register the production package
  separately before changing the shipped application ID.
- Dedicated sender `codex-mobile-push@example-value.iam.gserviceaccount.com`
  has only Firebase Cloud Messaging API Admin for sending. Its private JSON is
  the Worker's `FIREBASE_SERVICE_ACCOUNT` secret, never client configuration.
- Worker `codex-mobile-push`, D1 `codex-mobile-push`
  (`00000000-0000-4000-8000-000000000001`); migration `0001.sql` applied.
  Deployment `00000000-0000-4000-8000-000000000001` enables delivery. Request
  observability remains off; hourly retention cleanup runs at minute 17.
- No paid plan was activated. The obsolete, unused Google-generated key was
  deleted with owner approval. The active locally generated key expires on
  **2027-10-30**; rotate it before that date using the procedure below.

## Deployment ownership

One maintainer operates a Firebase project and Cloudflare Worker/D1 instance.
Users install the native APK, pair with their PC, allow notifications and enable
them in Settings. They do not create cloud projects or handle sender credentials.
The PC must remain running and online; Android force-stop requires reopening.

Firebase Cloud Messaging is a no-cost product. Worker/D1 hosting has independent
quotas and billing. No paid plan is required by this implementation or activated
automatically. Confirm capacity/billing before public launch.

## Configure an installed Bridge

Use the same signed APK for a Bridge with or without Push. The phone receives
its public Firebase options from its authenticated paired Bridge when it
discovers notification support. The network path for chat, history, file
downloads and suggestions does not depend on the relay.

With a deployed relay, save the relay origin and the four public Firebase
Android fields in ignored `.local/push-public.json` or another operator-owned
file with that format. The Firebase app registration must match the installed
Android package. Use the existing Bridge owner to stage the client descriptor.

```powershell
.\scripts\mobile.ps1 push-client-config
```

The same command accepts an absolute source file as its first argument. An
operator or agent can run it on the PC. A Bridge with an existing matching
launch relay serves the descriptor without a restart once it runs this
version. To enable Push on a Bridge that has no launch relay, stage the
configuration and follow the existing
[Bridge restart procedure](pc-server-lifecycle.md#same-package-restart-command)
when the command reports that a restart is required. An existing relay identity
is preserved. A deliberate migration to a different relay requires the
existing notification re-enrollment procedure.

In Android, enable notifications for that PC and grant the system permission.
Several saved PCs can use the same Firebase project. The Android notification
settings identify a conflicting Firebase configuration before enrollment so it
cannot replace the configuration used by other enabled PCs.

## Provision a new relay

Use the repository wrappers for Relay commands. Run `scripts/mobile.ps1` on
Windows or `scripts/mobile.sh` on Linux. Configure the installed Windows Bridge
on its PC.

1. Run `bootstrap` and `push-relay prepare`. The first installs the locked tools,
   including Wrangler. The second prepares `.local/push-relay/wrangler.json` and
   preserves an existing file. Before writing to either provider, verify the
   signed-in account and identify any resources already in use. Reuse resources
   confirmed to belong to this installation.
2. Use the [Firebase CLI](https://firebase.google.com/docs/cli) or Firebase
   console to create a project with Analytics off and register the exact APK
   package. The current preview package is `dev.codex.mobile.debug`. Register
   `dev.codex.mobile` separately if the installation uses that package.
   The Firebase CLI supports `projects:create`, `apps:create`, `apps:list` and
   `apps:sdkconfig`. Save the matching Android SDK configuration locally.
3. Enable the [FCM HTTP v1 API](https://firebase.google.com/docs/cloud-messaging/send/v1-api)
   and create a dedicated service account scoped to the Firebase project with
   [Firebase Cloud Messaging API Admin](https://docs.cloud.google.com/iam/docs/roles-permissions/firebasecloudmessaging).
   Use the Google Cloud console or the Google Cloud CLI. With the CLI, target the
   selected project explicitly when enabling the API, creating the account,
   granting `roles/firebasecloudmessaging.admin` and running
   `gcloud iam service-accounts keys create`. Write the sender key directly to
   private local storage. Prepare a private Wrangler secrets file with one
   property, `FIREBASE_SERVICE_ACCOUNT`, whose
   value is the entire service-account JSON as a string. Pass the file path to
   the wrapper and keep the key out of chat, logs, screenshots, Git and the APK.
   If [Google Cloud policy](https://docs.cloud.google.com/iam/docs/keys-create-delete)
   blocks creating the key, report the exact policy or permission to the owner.
4. Run `push-relay login` and have the owner open the authorization URL when
   sign-in is required. Run `push-relay whoami` and set `account_id` in the
   private Wrangler configuration to the intended account. The wrapper requests
   Account Read, User Read, Workers Scripts Write, D1 Write
   and Background Access. Missing default Wrangler scopes are expected. If the
   account needs its first [`workers.dev` subdomain](https://developers.cloudflare.com/workers/configuration/routing/workers-dev/),
   set it up in the selected Cloudflare account. Run `push-relay create-db`, put
   its D1 ID into the private configuration under the `DB` binding, then run
   `push-relay migrate` against that database.
5. For a fresh Worker, run `push-relay check` and `push-relay deploy` with
   `PUSH_ENABLED` set to the string `"false"`. Run
   `push-relay secrets <absolute-private-file>` against that Worker. Set
   `PUSH_ENABLED` to the string `"true"`, then run `push-relay check` and
   `push-relay deploy` again. Keep Worker request observability disabled. Use
   the deployed HTTPS origin and check its `/healthz` response.
6. Write `.local/push-public.json` with `relayOrigin` and the public Firebase
   values below as JSON strings. Use the SDK config `client` entry matching the
   APK package.

   | Bridge field | Firebase Android SDK config field |
   | --- | --- |
   | `firebaseProjectId` | `project_info.project_id` |
   | `firebaseSenderId` | `project_info.project_number` |
   | `firebaseApplicationId` | `client_info.mobilesdk_app_id` |
   | `firebaseApiKey` | `api_key[].current_key` for the selected client |

   Apply [the Bridge configuration](#configure-an-installed-bridge) and verify
   that a paired client receives these options. Preserve existing pairings and
   follow the documented restart procedure if `push-client-config` requires it.
7. Check the deployed sender with `push-relay cloud-check <absolute-private-file>`.
   Verify real enrollment, delivery and opening the paired chat with
   `ui --push-live-only --csharp-server` on the isolated emulator. The phone owner
   enables Push for their paired PC and grants Android notification permission.
   APK publication is a separate operation from provisioning the relay.

### Key rotation and download failures

If a console-generated JSON download is lost, do not generate repeated unused
keys. Google IAM also supports uploading an existing RSA public X.509 certificate.
Generate a new RSA-2048 PKCS#8 private key locally in ignored private storage;
create a self-signed X.509 v3 certificate (`CN=unused`, SHA-256) with a bounded
validity, and upload only that public certificate to the dedicated account.
PowerShell 7/.NET's `RSA.Create`, `CertificateRequest`,
`ExportPkcs8PrivateKeyPem` and `ExportCertificatePem` are sufficient. Never copy
the private key into browser input or terminal output.

Assemble the standard service-account JSON locally with the uploaded key ID,
project ID, dedicated account email and private PEM, then use `push-relay secrets`
to replace the Worker secret. Verify real FCM registration and event delivery
before deleting the previous working key. Retain only the approved active key;
record its expiry in the maintainer handoff. PC signing identities and permanent
phone pairing are independent of this sender-key rotation and must be retained.
See [Google's public-key upload procedure](https://docs.cloud.google.com/iam/docs/keys-upload).

## Protocol and trust

The BFF persists a P-256 private key in private state next to existing device
records. Requests sign the protocol version, public-key hash, timestamp, nonce,
action and exact JSON payload. The Worker accepts a two-minute clock window;
nonce receipts remain ten minutes. Only POST `/v1/push` and GET `/healthz` exist.
Browser Origin requests are refused. There is no passthrough to arbitrary FCM
payloads, URLs, projects, topics or service accounts.

Actions: `register(deviceId,token)`, `confirm(bindingId,challenge)`,
`status(bindingId)`, `send(bindingId,eventId,sealed)`, `revoke(bindingId)`.
The Worker sends a random 256-bit challenge to the claimed token. The phone only
confirms it through its paired BFF if both binding and expected host identity
match its saved enrollment. The relay stores only a hash of that proof. Pending
enrollment cannot replace a confirmed token until proof is returned. Challenges
expire in ten minutes. A changed Firebase token does not rotate PC pairing.

The BFF coalesces repeated registrations for the same token/key while its
accepted challenge is pending, including across a BFF restart. An explicit
registration failure can retry immediately; an expired challenge can re-enroll.
A delayed replaced challenge leaves the binding inactive and completes that
confirmation attempt, so it cannot block a newer valid proof in Android's work
queue. No registration becomes active without a relay-validated proof.

The phone creates a separate AES-256 key and shares it only through its existing
authenticated BFF connection. The BFF encrypts `{v,kind,threadId,eventId,serverId,
expiresAt,threadTitle,occurredAt}` with AES-GCM, a random 12-byte nonce and AAD containing binding/event
IDs. The relay and Google receive only encrypted content plus routing IDs. No
message text, file path, command or account credential enters push payloads.
The user's 2026-10-31 request permits the observed chat title inside ciphertext:
single line, controls removed, at most 240 UTF-8 bytes. Android shows it as the
heading and completion/input as the reason, with PC observation time rather than
retry delivery time. This timestamp is not a guarantee of the source's exact
completion time. Existing v1 events without these additive fields remain valid;
matching cached metadata or a short session ID identifies an unavailable title.
No Firebase/Worker changes or push re-enrollment are needed for this addition.
The APK decrypts against the matching enabled saved connection and verifies its
current pairing and event expiry before posting a native notification. This lets
alerts arrive from PCs the user is not currently viewing. Each notice identifies
its source by the saved server name or address. Its immutable PendingIntent
selects that exact pairing before opening the matching chat. Foreground and
background receipts share the same validation and use the originating PC's
credential. The last 256 event IDs per connection suppress duplicates. Switching
PCs retains other registrations and notices. Disabling notifications or removing
a pairing clears only that connection's notices and pending authority.
The one-hour future-lifetime bound allows two minutes of PC/phone clock skew.
Already expired events are still rejected; the allowance does not extend their
signed expiry or change pairing, ciphertext or replay validation.

Chat notifications follow the underlying result or question. Viewing the
current completed result retires the corresponding completion notice, and
answering or authoritatively resolving a question retires its input notice.
The Bridge can deliver an encrypted silent `dismiss` event when Desktop or
another client resolves the original event while Android is in the background.
The phone retains bounded private evidence so a delayed original alert or local
retry cannot restore a retired notification. Other saved PCs and chats keep
their own notices. Delivery of background invalidations uses the existing
relay and Firebase path and depends on their delivery and Android availability.

In Settings → Notifications, the vibration preference applies to all saved PCs
on that Android device. Choose System default, Short, Double pulse, Long, or
Silent. The default enables the phone's standard vibration for newly configured
channels. Silent starts with sound and vibration both off. The other choices
follow Android sound behavior, including the phone's vibrate mode.
Android's notification permission, Do Not Disturb and channel settings apply.
The existing test notification uses the same channel as completed work.

Android fixes a channel's vibration pattern when the app creates it, so each
preset has a stable channel ID for each of the two notification categories.
The app creates the selected preset's channels when needed and keeps Android
settings for previously used presets. A category blocked before upgrading stays
blocked. The app links directly to the original Android channel settings for
that block. An enabled category can still show notices with vibration suppressed
by its Android importance or vibration setting. With a vibrating preset
selected, the app flags the affected category and links to its current Android
channel.

Quiet hours in Settings → Notifications applies one daily schedule to the
phone and all its saved PCs. It starts off with suggested hours of 22:00 to
07:00 in the phone's local time. The start is inclusive and the end is
exclusive. Overnight ranges are supported and an enabled range needs distinct
start and end times.

During that window, completion, input and test notices are posted when ready
with sound and vibration suppressed for each notice. The selected Android
channel still controls delivery, and notices keep their normal tap targets.
Outside the window, the configured vibration preset applies. Android evaluates
the current phone-local schedule at each post attempt, including a delayed
retry of the same encrypted event.

FCM OAuth credentials stay in the Worker secret. OAuth goes only to Google's
fixed token URL; the sender endpoint is fixed to the configured project. Access
tokens are cached in isolate memory. Upstream data and errors are bounded and
never reflected. Only explicit FCM UNREGISTERED removes a token, not generic 400s.

## Limits, retention and recovery

Completion pushes wait for the whole session queue to drain. The observer checks
the current native queue and Desktop pending/handoff rows after at least five
seconds of settling; catalog queued flags alone cannot authorize delivery. It
rechecks the same idle completion after the read and suppresses intermediate
turns, unknown/incomplete queue state, new turns and outstanding input. A transient
read failure can retry for thirty seconds without inventing an event after restart.
Input requests still notify independently, including when other messages wait.
This is a PC-only update; no APK or Firebase re-enrollment is required. Events
already accepted by the relay are not recalled by later submissions.

- 8 KiB request, 3000 encoded bytes of ciphertext, 32 confirmed phones per BFF.
- 60 requests/minute/IP, 1000/day/BFF; enrollment 3/hour/token and 10/hour/IP.
- Shared enrollment budget 2000/day; notification budget 10000/day and 200/day/binding.
- D1 stores tokens, host hashes, challenge hashes, rate buckets and receipts.
  Hourly cleanup removes expired rows; inactive bindings expire after 90 days.
  A working phone renews enrollment after seven days when registration runs.
- The BFF outbox holds at most 256 encrypted events for one hour, with bounded
  exponential retry. Seen-event receipts last two days, capped at 10000.
- The relay claims an event before FCM. Accepted or unknown outcomes are not
  resent. Known OAuth failure before FCM, explicit rejection and unregistered
  tokens release the undelivered event claim for bounded retry. A crash between
  claim and upstream acknowledgement can lose one notification; delivery is not exactly-once.
- Revoke/disable blocks new local events immediately. A notification already
  accepted by FCM cannot be recalled; local disabled/mismatched phones discard it.
  The BFF serializes relay revocation with re-enrollment of the same binding.
  Push writes recheck the request's account and device after entering that queue.
  Failed relay revocation leaves an inactive remote binding until its retention
  expiry, but the BFF no longer has an authorized local target to send to it.
- Source-account changes clear pending events and observation baselines while
  retaining permanent phone pairing and push keys. The BFF checks the source at
  outbox admission and again before background relay dispatch. A delayed
  question read or Desktop callback from the previous source cannot refill the
  cleared outbox.

Rate limits reduce misuse; they do not replace platform DDoS protections or cost
monitoring. Add an account-level ingress rule before large-scale public exposure.
Signed open enrollment is not app attestation; modified clients may enroll their
own tokens. They cannot confirm another phone's challenge through an unrelated BFF.

## Observation and current limits

The deployed2026-11-08 PC package combines bounded read-only native turn/runtime
polling with the retained independent Desktop IPC subscription. Current CLI/project
sessions without a Desktop IPC owner can now produce completion transitions.
Native status owns completion after a valid baseline; Desktop input events and
unknown-native fallback retain their original paths. No Desktop navigation or
restart is required. See [the correction and deployment evidence](reference/current-engine-completion-push-20261108.md).

The current source also retains independently observed native same-turn progress
when Desktop publishes runtime before turn metadata. Unloaded native metadata
still cannot assert idle: fresh current Desktop proof is required at both
admission boundaries. Cold subscription retirement protects active/input/queued
work and recent completion, and failed final admission can retry within the
original verification window. See the [2026-11-14 evidence](reference/completion-push-reliability-20261114.md).

After this source is activated, `scripts/mobile.ps1 push-status` reads bounded
PC-only stage diagnostics. Set `CODEX_MOBILE_STATE` to the installed private state.
The command does not send or retry anything. The record contains only event
hashes and closed stage/reason labels, with no message content or phone material.
It is process-local and is cleared by restart.

The observer retains at most32 sessions,64 pending reads and four concurrent
reads, with an eight-second read/verification budget. Successful same-turn
inProgress → completed transitions still require runtime idle, five-second
settling and a fresh complete empty native/Desktop queue. Fresh idle/turn reads
run after queue acquisition and again at durable outbox admission. Failed or
interrupted turns do not notify; stable event IDs preserve durable deduplication.

The first snapshot after startup, source change or a status gap is a baseline.
These explicit bounds may miss events during disconnect, startup, overflow or
work that starts and finishes before observation. The native completion correction
does not claim new ownerless MCP-input coverage. The PC-only update was explicitly
authorized; APK/tag/release/source-push publication remains held.

## Verification and release gate

Local tests cover signature/expiry/tamper/replay, delivered proof, foreign-host
denial, token rotation, revoke, quota, SQLite migrations, durable encrypted BFF
outbox, event classification and a server-produced Kotlin decryption fixture.
`push-relay check` bundles the actual Worker. `push-relay runtime-test` additionally
runs workerd/D1, enrollment, dedupe, revoke and the FCM OAuth signature against a
local synthetic upstream. Android instrumentation checks native notification
rendering, dedupe, session routing, the selected channel's vibration pattern,
and silent posting during the quiet-hours schedule.
These tests exercise the notification software. The vibration motor and real
FCM delivery require separate checks.

Before accepting an enabled version as stable, verify on a paired physical phone:
permission denied/granted, test notification, screen off, app background and
process recreation; completion and input in dedicated test chats; native tap to
the right session with another saved PC selected; independent notifications with
the same event ID on two saved PCs; duplicate and expired data;
token renewal; BFF restart; logout/revoke; saved pairing survives APK upgrade.
In Android's vibrate mode, use the test notification to check the selected pulse
pattern and verify that Silent stays quiet. For quiet hours, check that a test
notice arrives silently inside the window and uses the configured preset after
the window ends.
Use GPT-6 Luna/low for live test prompts. Do not restart or switch the user's
Desktop, and do not bypass Android force-stop or notification permission rules.

A clearly labelled prerelease APK may be published for this phone acceptance
after cloud, emulator and ordinary-Desktop checks pass. Its release notes must
list the unverified physical-phone cases; publishing it does not close this gate.
The Google Play emulator is not evidence about Nubia battery management or Doze.

The current Desktop can keep `turns` empty and store turn metadata in
`turnHistory.history.entitiesByKey`. The observer projects only `turnId` and
`status` from both layouts. Completion still requires the same observed turn's
`inProgress → completed` transition; snapshots after a gap are baselines.
Transcript bodies are discarded during streaming JSON parsing.

References: [FCM server environment](https://firebase.google.com/docs/cloud-messaging/server-environment),
[HTTP v1](https://firebase.google.com/docs/cloud-messaging/send/v1-api),
[Android receipt](https://firebase.google.com/docs/cloud-messaging/android/receive-messages),
[Firebase pricing](https://firebase.google.com/pricing),
[Cloudflare pricing](https://developers.cloudflare.com/workers/platform/pricing/).
