# Native push transport investigation — 2026-10-30

The user requests notifications when any session finishes work or needs input,
including while the phone app is closed. They asked to compare the previous
local web fork and OpenChamber before provisioning a Firebase project. They prefer
notifications delivered by the native APK rather than by Chrome. No push transport
has been implemented or deployed by this investigation; the 0.11.4 capability
remains false. Do not advertise a working feature from this reference alone.

## Local codex-web fork (read-only inspection)

`../codex-web/src/server/push.ts` generates and persists VAPID keys in a private
SQLite database and uses `web-push`. `src/browser/push.ts` registers the browser's
PushSubscription after explicit permission. `docs/push-and-warm-history.md`
describes its independent IPC observer and generic payloads. There is no Firebase
project setup for the end user: the browser is the push receiver. Reusing that
transport would make Chrome the notification application; it would not provide
native Codex Mobile FCM delivery. No sibling source or configuration was changed.

## OpenChamber source trace

Inspected upstream revision `703d98b788756d1ae4721ca30f75b705f6c9e564`:

- [Native registration](https://github.com/openchamber/openchamber/blob/703d98b788756d1ae4721ca30f75b705f6c9e564/packages/ui/src/apps/useNativePushRegistration.ts):
  requests notification permission, calls the Capacitor push plugin, and sends
  the token/platform plus an optional encryption key to the connected server.
- [Android Firebase configuration](https://github.com/openchamber/openchamber/blob/703d98b788756d1ae4721ca30f75b705f6c9e564/packages/mobile/android/app/google-services.json):
  Firebase project `openchamber-8bf7e`, Android package `com.openchamber.app`.
  This is their app's client configuration, not permission to send with their
  server credentials or register a different application under their project.
- [Server delivery](https://github.com/openchamber/openchamber/blob/703d98b788756d1ae4721ca30f75b705f6c9e564/packages/web/server/lib/notifications/apns-runtime.js):
  despite its legacy APNs name, it records Android FCM tokens too. The default
  relay is defined in the upstream server configuration. Servers sign registration
  and delivery requests using their generated ECDSA identity. Tokens are bound
  to that identity. No requests were sent to this relay during inspection.
- [Architecture](https://github.com/openchamber/openchamber/blob/703d98b788756d1ae4721ca30f75b705f6c9e564/packages/web/server/lib/notifications/APNS.md)
  and [mobile handoff](https://github.com/openchamber/openchamber/blob/703d98b788756d1ae4721ca30f75b705f6c9e564/packages/mobile/HANDOFF.md):
  the operator's relay holds the FCM service credentials. End users therefore
  do not create Firebase projects. The relay implementation itself was not
  inspected; its role is supported by these sources and the server client.
- [Android receiving service](https://github.com/openchamber/openchamber/blob/703d98b788756d1ae4721ca30f75b705f6c9e564/packages/mobile/android/app/src/main/java/com/openchamber/app/SealedPushMessagingService.java):
  receives FCM data messages, decrypts optional notification text, creates a
  native NotificationChannel and NotificationCompat notification, and attaches
  an immutable PendingIntent to MainActivity. Its existing plugin handles other
  messages and foreground delivery. This is native push, not browser Web Push.

The mobile handoff contains older visibility-suppression descriptions; do not
copy those as requirements. Current APNS.md/server code explicitly avoids relying
on a background WebView reporting visibility. Our app is Kotlin/Compose and must
remain so; Capacitor and their web renderer are unnecessary for FCM.

## Recommended Codex Mobile architecture

The user's later 2026-10-30 clarification targets a public application used by
many independent users. End users must not create Firebase projects or install
FCM sending credentials. This supersedes the earlier single-PC recommendation.

Use one product-owned Firebase project and a shared HTTPS push relay, with a
native Android FCM receiver and authenticated per-device registration in each
user's existing BFF. Delivery is: user's PC BFF → product relay → FCM → APK.
The APK includes the public Firebase client configuration; FCM sending authority
stays only in the trusted relay environment, never in the public repository, APK,
or every end user's BFF. Ordinary use is install, pair and allow notifications.
Google Play distribution is not required for an APK to use FCM; compatible Google
services on the phone remain a delivery prerequisite.

Each BFF must be authorized only for its paired devices, with automatic server
identity enrollment, signed bounded requests, replay protection, quotas and
revocation. Encrypt optional notification text between BFF and phone so the
shared relay does not need conversation contents. Session/connection navigation
must remain unambiguous when a phone has multiple servers. Own-relay configuration
can be an optional advanced path for independent deployments/forks.

One-time maintainer prerequisites are Firebase project/app registration, relay
hosting, private sending authority and build configuration for the actual package
(`dev.codex.mobile.debug` for the current preview APK). Google/hosting login and
account verification may require the owner; no credential should be pasted into
chat. No project, billing account, relay or credential was provisioned here.

## Cost and source refresh — 2026-10-30

The upstream mobile HANDOFF, notifications APNS.md and Android receiving service
were fetched again. They still describe product-operated APNs/FCM forwarding;
APNS.md identifies a Cloudflare Worker relay. This checks the documented/client
architecture, not the relay deployment or its current operating bill.

- [Firebase pricing](https://firebase.google.com/pricing) lists Cloud Messaging
  as no-cost. The Spark plan requires no payment method. FCM itself does not
  require buying a per-user notification subscription.
- [FCM server environment](https://firebase.google.com/docs/cloud-messaging/server-environment)
  allows a trusted app server to send through Admin SDK or the server protocols;
  paid Firebase Functions/Firestore are not necessary for this architecture.
- [Cloudflare Workers pricing](https://developers.cloudflare.com/workers/platform/pricing/)
  offers a free tier with 100,000 requests/day and CPU limits; paid Workers has a
  $5/month base plus applicable usage charges. Storage and other services have
  separate limits. These are hosting options, not an estimate or a guarantee of
  zero total cost for our as-yet unimplemented relay.
- [Android FCM prerequisites](https://firebase.google.com/docs/cloud-messaging/android/get-started)
  explicitly allow distribution outside Google Play.

Maintainer operation of the shared relay is required for the default zero-setup
user experience. Source availability alone does not operate that service. End
users need no separate Firebase account for push.

Keep the existing permanent phone pairing. FCM token rotation is separate from
pairing. Deliver minimal event/navigation data, deduplicate real completion and
input requests, distinguish interruption/disconnection from completion, and avoid
old-event floods on registration/restart. Observe Desktop independently of any
phone screen. Taps must open the correct session without sending a prompt. Add
settings, permission recovery and an explicit test notification.

Validation must distinguish source/unit checks, actual FCM provider acceptance,
and receipt/tap on a backgrounded physical phone. Force-stop from Android Settings
is a separate OS state that requires reopening the app; do not promise push then.
See [Firebase receiving guidance](https://firebase.google.com/docs/cloud-messaging/android/receive-messages)
and [delivery prerequisites](https://firebase.google.com/docs/cloud-messaging/flutter/receive-messages).
