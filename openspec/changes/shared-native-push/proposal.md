## Why
Public APK users need native completion/input notifications without creating a
Firebase project or sharing a Firebase sender credential with their PC server.

## What Changes
- Add an independently deployable Cloudflare Worker/D1 relay using FCM HTTP v1.
- Automatically generate a private signing identity per BFF. Require FCM-delivered
  enrollment proof, host-scoped bindings, rate limits and durable delivery receipts.
- Encrypt notification data on the BFF; the native APK validates and decrypts it.
- Add native permission/settings/test controls and background registration retries.
- Observe native status independently of mobile foreground use. Preserve pairings.

## Impact
New push service, additive authenticated BFF routes, Firebase/WorkManager Android
dependencies, maintainer deployment/configuration and end-to-end acceptance gates.
The owner approved/configured the Firebase sender and deployed the shared relay.
Current public configuration targets the shipped preview package. Physical-phone
acceptance remains separate from cloud, synthetic-source and emulator evidence.
