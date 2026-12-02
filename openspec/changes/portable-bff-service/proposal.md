# Portable BFF lifecycle and Windows service hosting

## Why
Manual startup does not survive PC restarts. Initial source absence prevents the
HTTP server from starting, while stale initialization promises prevent recovery
after a transport closes. Hosting must remain reusable by a future Linux service.

## What Changes
- Keep source-independent liveness and private administration available offline.
- Reconnect RPC and Desktop IPC with bounded shared retry policy, generation
  guards, retained subscriptions and unchanged command uncertainty semantics.
- Add authenticated local graceful shutdown and isolate OS permission/IPC policy.
- Package Windows WinSW hosting, explicit profile/state paths, locked dependencies,
  integrity-checked versions and guarded install/update/control operations.
- Keep permanent pairing, source/account fencing, queue payloads and receipts.

## Impact
Existing API v1 and APK remain compatible. Windows credentials are entered only
in the native installer; no secrets enter XML, Git, CI or process arguments.
Linux service installation and dedicated RDP acceptance are outside this phase.
Desktop, reverse proxies, VPN and unrelated services remain untouched.
