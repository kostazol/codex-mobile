# Change: Native authenticated read observation

## Why
An Android user needs a fast view of existing PC sessions without taking ownership
or loading the Desktop frontend. Reproducible agent tooling and behavioral checks
must precede broader command features.

## What Changes
- Add pinned bootstrap, doctor, independent Git/CI and concise agent instructions.
- Audit installed Codex read/owner interfaces and expose honest capabilities.
- Add a protected versioned BFF, synthetic mock, pairing and bounded history.
- Add native Compose screens with local snapshots and foreground recovery.
- Verify actual Android UI, live BFF boundaries and read-only Codex behavior.

## Impact
- New repository only; no changes to existing Desktop, web, VPN or reverse proxy.
- Authentication starts with PC-issued enrollment; passkeys are a follow-up.
- No message sending, writer acquisition or account token export.
