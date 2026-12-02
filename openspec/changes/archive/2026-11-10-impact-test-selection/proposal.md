# Change: Select validation by impact

## Why
Small owner-preview fixes currently repeat unrelated Android journeys and benchmarks.

## What Changes
- Select checks from source ownership and consumer dependencies by default.
- Make broad server/APK/feature checks explicit and deliver admitted bytes without reruns.
- Preserve the accepted inventory and reject stale or incomplete scoped proof.

## Impact
- Affected specs: native-chat
- Affected code: scripts, test-impact contract, CI and agent instructions
