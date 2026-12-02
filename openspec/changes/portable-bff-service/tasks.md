## Implementation
- [x] Reproduce unavailable-source startup, stale RPC initialization and offline stop failures.
- [x] Add cold startup, source/account-preserving recovery and generation-fenced reconnect.
- [x] Restore IPC subscriptions and stop reconnect attempts after shutdown.
- [x] Add source-independent authenticated stop and preserve graceful queue drain.
- [x] Isolate OS permissions/IPC and package pinned Windows service deployment.
- [x] Complete backend checks, Android JVM/lint and local package/runtime acceptance.
- [x] Record installation status, remaining user credential step and evidence.
The original service-context activation task is superseded by the owner's later
per-user Windows app decision (ADRs063/065/067). The installed service is retained
stopped/Disabled after the approved C# tray cutover; do not activate it beside the
current owner. Future Linux service hosting remains a separate deployment of the
same portable C# runtime, not an outstanding Windows-service rollout.
