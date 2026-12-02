# Portable BFF service hosting plan

Superseded for the current Windows rollout by ADR 063 and
[the tray preview](windows-tray.md). Shared runtime/service tooling remains
available. Actual Session-0 source acceptance failed at daemon start; the
installed service is stopped and the ordinary production BFF remains active.
Do not resume activation without the user's explicit production-switch approval.

Status: shared runtime and Windows packaging/control implemented; local service
installation/profile acceptance requires Windows credentials. See
[the operating guide](windows-service.md). Linux service installation and
acceptance are deferred. Package verification alone does not prove an installed
service or a deployed backend.

## Shared runtime and platform boundaries

Keep one foreground Node.js BFF entry point, usable manually or under a service
manager. Authentication, source/account fencing, routes, operation journal, queue,
attachments, push and connection recovery stay in the common runtime. These
modules must not invoke WinSW, SCM, PowerShell or systemctl.

Use small injected functions or existing adapter seams for actual OS differences:

| Boundary | Windows first | Future Linux deployment |
| --- | --- | --- |
| Process hosting | Pinned WinSW release and SCM configuration | systemd unit; choose user/system scope explicitly |
| Local IPC discovery | Existing named-pipe transport | Existing Unix-socket transport, subject to upstream support |
| Private file access | Windows SID/ACL policy | POSIX ownership and permissions |
| Paths and native credentials | Explicit account profile, Codex home and executable | Explicit home, runtime directories and native credential provider |
| Stop notification | Wrapper stop mechanism calls common shutdown | Process signal calls the same shutdown |

The service manager owns OS startup and recovery after process crashes. The BFF
owns reconnecting to an unavailable source while it remains alive. Deployment
scripts and service descriptors stay outside application/domain modules. Avoid
a generic plugin framework or speculative Linux implementation in this change.

## Common lifecycle and recovery

1. Resolve and validate explicit configuration, secure persistent storage and
   acquire the existing single-instance state lease before accepting traffic.
   Separate configuration, persistent state, logs and runtime-only files from
   the release directory; an update must not create a new host or phone pairing.
   Preserve the existing manual launch path and private-state migration rules.
2. Start the loopback HTTP listener without requiring Desktop to be available.
   Keep liveness separate from authenticated readiness; source-dependent requests
   return the existing recoverable error contract until the source is ready.
   Storage or configuration failures must remain explicit and fail closed.
3. Give source connection recovery one owner. Invalidate closed transports and
   cached initialization, then rediscover and reconnect with bounded exponential
   backoff and jitter. Coalesce attempts, bound timeouts and reject stale callbacks
   from previous connection generations. Cancellation must stop future attempts.
   Independent IPC/observer channels retain their interests and resubscribe once
   per connection instead of creating competing reconnect loops.
4. Revalidate account and source identity after reconnection before publishing
   data or admitting commands. Preserve permanent device credentials and stable
   host identity; invalidate source-specific caches and pause affected queue
   operations according to the existing account-change policy.
5. Preserve command IDs, original payloads, claims and durable receipts. A lost
   acknowledgement remains uncertain until exact source-scoped evidence settles
   it. Reconnection must not blindly resend a message, resume a goal, approve a
   request or acquire another process's session ownership.
6. Route every stop notification to one idempotent, bounded shutdown: stop new
   command admission and background attempts, drain/settle work through existing
   journal rules, close owned resources, then release the state lease. Only owned
   proxy children may be closed; do not terminate Desktop or the shared daemon.
   Preserve recovery records if the service manager must force termination.

Use portable connection states such as waiting, connecting, ready, retrying and
stopping internally. Keep OS-specific errors at the hosting boundary and map
source failures through the existing API. Routine reconnect attempts must not
reintroduce blinking loading bars or duplicate Android recovery messages.

## Windows implementation sequence

- [x] Add the common lifecycle/reconnect owner and extract only necessary
  platform functions from startup and transport initialization.
- [x] Keep existing authorized manual launch and native source behavior working.
- [x] Package the BFF and pinned dependencies with WinSW configuration, explicit
  working directory, executable/config/state paths and delayed automatic start.
  Run under the intended Windows account with access to the existing Codex
  credentials. Actual service-profile validation remains a local deployment step.
- [x] Add the wrapper stop bridge, crash recovery policy and bounded log rotation.
  Keep any shutdown/admin command authenticated and loopback-only; never forward
  it through the phone's public route. Redact tokens and private message content.
  Store service credentials through Windows facilities, never Git, XML or logs.
- [x] Add install, update, status, start, stop and uninstall operations through
  repository tooling. Preserve data by default, detect an occupied port/state
  lease, and prevent a manual instance and service from sharing one state root.
  Uninstall must leave persistent data unless removal is separately requested.
- [x] Update platform-scoped bootstrap/doctor prerequisites, integrity/version
  locks and operating instructions. WinSW is a Windows deployment dependency;
  manual BFF and future Linux bootstrap must not require it.
- [ ] Install with local Windows credentials, switch from the manual instance and
  verify actual service-profile source access and state preservation.

## Verification scope and future Linux work

Use deterministic connection-loss/startup/shutdown tests with synthetic transports
for the common lifecycle, including stale completions, cancelled backoff,
source/account changes and uncertain delivery. Preserve positive feature-baseline
journeys through the production adapter boundary. Locally verify the Windows
service can wait for Desktop, attach when available, stop cleanly and retain its
pairing, state and receipts. No dedicated RDP switching matrix is required by the
user's latest scope. Do not restart the user's active Desktop merely to test it.

Hosted GitHub Actions stays limited to secret-free synthetic checks, build, lint
and security. Real Desktop/BFF, service installation, credentials and local
acceptance remain outside hosted CI.

Later Linux support should reuse the same entry point and recovery logic, adding
the systemd deployment and any missing OS boundary implementations. Choose user
versus system scope based on actual Desktop/session and credential availability.
Do not assume an interactive shell environment, unlocked credentials or a desktop
runtime socket at boot. Missing user-session resources must lead to bounded waiting,
not unsafe permission widening or another session-server writer. Linux support
requires its own platform and upstream-protocol evidence before being advertised.
