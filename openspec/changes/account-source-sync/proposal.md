# Follow the current PC sign-in

## Why
The native daemon retains its startup auth after Desktop changes the managed
sign-in on disk. Local history remains readable, while cloud quota, dictation and
execution can use a revoked credential. The previous account-switch test changed
a mock epoch without exercising the native credential cache.

## What Changes
- Synchronize only the local proxy's native auth from the current PC-managed login.
- Read credentials through a separate native managed-auth reader with no thread access.
- Use the audited external-token native handoff and refresh response, never a mobile token route.
- Include the selected workspace in source identity, retain pairing and receipts,
  and keep existing queue pauses and late-response guards.

## Impact
PC-only adapter change, existing API-v1/APK remain compatible. No Desktop restart,
daemon restart, writer takeover, automatic command replay or account login UI.
