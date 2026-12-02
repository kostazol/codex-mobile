# Suppress completion pushes while session work remains queued

## Why
The observer emits a completed-turn event using an old queued hint, even when the
native queue or Desktop handoff still contains more messages to process.

## What Changes
- Settle completion candidates and verify the current whole queue before notifying.
- Discard superseded/unknown-source candidates; keep input notifications independent.

## Impact
- Affected spec: native-push.
- PC observer only; no APK or relay wire changes.
