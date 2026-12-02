# Existing Desktop: original Remote queue and shared-server alternative

Audit date: 2026-10-30. This is a read-only protocol/source investigation, not a
successful third-party Remote enrollment or Desktop transport cutover.

## Result

The original Android app has a full native queue RPC client over Remote Control.
The already-running Desktop's local named-pipe facade is a different, narrower
interface. Its limitations do not prove that the original Remote route is
unavailable. Requiring a replacement Desktop launch before investigating Remote
Control was premature.

Follow-up correction: the user's working local PWA provides a third path. Read
the [codex-web integration audit](codex-web-local-integration-20261030.md) first.
It retains Desktop's native host/coordinator and local peer synchronization,
including queue-cache invalidation. It is broader than the raw named-pipe facade
below. Investigate this established local path before requiring new Remote
enrollment or a special launch. No production transport was changed by either audit.

The Remote alternative still needs a separately authorized controller identity,
legitimate enrollment, handshake and read-only requests before dedicated queue
tests. No such enrollment or remote live probe occurred in this audit. A special
launcher remains another experiment, not the accepted daily workflow.

## Pinned evidence

- Android ChatGPT 1.2026.293 / 2629319, verified original APK.
  Base APK SHA-256: `c4a6ffdde56ee170ef0e7c1152ce7a98bc2d789bb1f30816def470dd3c421630`.
  See [reference inventory](chatgpt-android.json).
- Windows Desktop package 26.1023.6621.0, internal 26.1023.51421.
  Main bundle SHA-256:
  `9a4d60010bcceb6310ef6a357cae924db06df1babe3c4dd91310da2b5f39cf1f`.
- Private decompiler output: `.local/original-composer/cached/`, JADX 1.5.6
  FALLBACK. Obfuscated identifiers below apply only to this APK. They are source
  locators, not a stable integration contract. No extracted code/assets are shipped.
- Private Desktop source: `.local/runtime-repair/source-main-CP9z2iYn.js`,
  `source-src-tOjGKoT3.js` and
  `.local/shared-queue-20261030/application-network-startup-DMyt3FBI.js`.
- Earlier bounded live receipt:
  `.local/runtime-repair/desktop-existing-handshake.json`. Local IPC initialize
  succeeded; zero session requests, owner discovery or queue mutations. Process
  inspection found Desktop's direct app-server child using stdio without a TCP
  listener. A separate managed daemon is not that child.

## Original Android path

The newer Remote implementation traces as follows:

1. `wqp0` constructs native queue requests:
   `thread/queue/add` (258, 1824, 2276), `delete` (709, 2146),
   `reorder` (956), `list` (1231), `start` (1908), `update` (2679).
   Parameters include the thread ID and native queued item IDs; list handles
   pagination. Add includes input and a client user-message identifier.
   The same class contains `turn/steer` (2233), so active steering must not be
   reduced to unconditional `thread/queue/start`.
2. `h0q0.d/e` routes to the selected remote session's `zn30` RPC client.
   `zn30.g/h` tracks request IDs/results and sends serialized messages through
   `gkp0`. `gxu` implements that interface and forwards through `pgp0`.
3. `qne0.c` obtains an enrollment credential from `aep0` and constructs/reuses
   `pgp0`; it opens a channel for the selected environment ID. `fcp0` constructs
   the base path `codex/remote/control`; `fcp0.e` constructs the WebSocket client
   endpoint ending in `/codex/remote/control/client`.
4. `h0q0` handles `thread/queue/changed` (1016). Its `zq` continuation,
   branch 16 (932-962), checks the current session and calls `wqp0.j` to refresh
   its queue. This is a native notification/read cycle, not an independent mobile
   dispatcher.
5. The APK also contains the older `ijj` / `dgj` Remote RPC implementation with
   the same queue method family. Feature selection was not observed live.
   The newer path above must not be described as a captured execution trace of
   the user's phone. Some draft conditions still use local pending UI state;
   that is distinct from the authoritative native queue.

The queue's authoritative execution state belongs to the host session server.
The relay is transport; the presence of a cloud hop does not mean these rows
are merely an account-wide cloud list, nor does a shared history directory make
two independent app-server processes share live caches and notifications.

OpenAI's [Remote connections documentation](https://learn.chatgpt.com/docs/remote-connections)
describes trusted-device pairing, an awake/running Desktop host, account/workspace
authorization and a secure relay without public host exposure. The installed
Desktop also contains a Remote controller implementation: `Kpt` in main
(197842 onward) selects the same client endpoint, backend authentication,
enrollment and device-key challenge handling. Desktop host restart handling can
re-enable native `remoteControl/enable` (157710). This supports the architecture;
the internal relay service and complete host-side delivery implementation were
not traced or instrumented here.

Conceptual path:

```text
Original Android -> authenticated Remote relay -> running Desktop / app-server
                                                       |
                                             native thread queue
                                                       |
                                             Desktop queue view
```

No special Desktop launcher is required by that original remote-host workflow.

## Authorization and feasibility for our client

The inspected `xdp0` enrollment path uses
`client/enroll/start` and `finish`, or `client/refresh/start` and `finish`.
It handles a challenge, account/client identity, a protected device key,
ECDSA P-256 proof, step-up authorization, the
`remote_control_controller_websocket` scope and an expiring Remote credential.
These are protocol fields, not observed user secrets. Legacy and newer enrollment
variants exist; exact account/rollout selection remains unverified.

Therefore:

- The full queue operation protocol is identifiable. No source evidence establishes
  a fundamental need to launch Desktop specially to reach it.
- Implementing the original route requires an authorized Remote controller and
  the relay/session protocol, not just calling queue methods on an arbitrary URL.
- We have NOT proved that the service accepts our independently implemented
  controller, that its enrollment is available to this account, or that reconnect,
  device proof and concurrent queue operations work end to end.
- Do not copy credentials/private keys from an official installation, transplant
  its pairing, bypass device checks, or infer a public third-party enrollment
  guarantee from decompiled client code.
- The existing phone-to-BFF pairing is separate. A possible architecture keeps it
  unchanged and makes the PC BFF an authorized Remote controller. That still needs
  a real upstream enrollment proof; it is not implemented.
- This introduces an upstream host/device authorization requirement, not a
  per-chat execution-owner binding or a requirement to open the chat on PC.

The user's original-app screenshots and cross-device observations establish the
product behavior. They do not establish our client's access to that authenticated
transport.

## What can be used in an ordinary running Desktop

The following distinguishes protocol availability from complete mobile integration.
The local IPC is reachable, but its follower commands route through Desktop's
internal thread owner. They cannot silently replace the user's required direct
session-server architecture.

| Operation | Existing local codex-ipc facade | Original Remote/native path |
| --- | --- | --- |
| Saved history | History entry point exists; saved storage can also be read independently. Live subscription/loading semantics need care. | Session history and event RPC path exists. |
| Send, steer, stop | Follower start/steer/interrupt methods exist; legacy implementation has live evidence for a subset. Availability depends on Desktop's internal routing. | Native session operations are carried over Remote. |
| Model, effort, speed/settings | Read/update settings methods exist; server/model capability still applies. | Native settings/catalog path; no speed entitlement guarantee. |
| Questions and approvals | User-input, command/file/permission and MCP reply methods are present. Full Android coverage is not proved by the method table. | Supported remotely; permissions and session state remain enforced. |
| Queue remove/clear | Entry points exist, but stale owner cache and concurrent actions limit reliability. | Per-item native operations. |
| Queue add/list/edit/reorder with live refresh | No complete safe API found in the audited facade. Full-state replacement can lose a concurrent row; trusted forced refresh is outside that facade. | Full queue RPC family plus queue-changed notifications found in the APK. |
| Queued Send now while active | No safe general queue claim/steer/delete sequence established through the facade. | Active steering and native queue operations exist; concurrent/reconnect behavior requires verification in our implementation. |
| Arbitrary unopened/new session | Do not promise an owner-independent generic RPC endpoint through the follower interface. | The original product can create/continue host chats; our integration is unproved. |
| Generic native RPC / attach by PID | No generic passthrough found. Stdio is not an attachable network listener. | The authenticated Remote session transports native RPC. |

See [existing-server evidence](../session-server.md#reusing-the-already-running-desktop-server)
and [queue cache audit](../codex-audit.md#shared-native-queue-investigation-candidate-disabled).
This table describes the narrow facade, not the complete codex-web application
host. The PWA retains the native coordinator and service bridge, and adds queue
cache invalidation; its working behavior must not be excluded by this table.
`mcp-request` in the Electron view bridge is not the named-pipe protocol.
`app-server proxy` connects to a control socket, not to an arbitrary stdio PID.
Absence of a local listener says nothing about the outbound Remote connection.

## How the special launch actually works

The experiment used `scripts/shared-transport.ts` and
`services/bff/codex/shared-transport.ts`. Both files can be read at the recorded
revision. [Frozen reference pin](../../contracts/legacy-reference.json)

1. A stock persistent Codex app-server daemon is already running. The helper
   currently accepts audited versions 0.165.0/0.166.0 and does not start, upgrade or
   restart it automatically. It is a different process from today's Desktop child.
2. The helper serves a capability-protected loopback WebSocket gateway, default
   port 8789. Each connection runs stock `codex app-server proxy`, forwarding to
   that daemon. The gateway stores no message queue and performs no thread resume.
3. Only after Desktop is closed at an agreed time, the launcher starts the
   unchanged installed `ChatGPT.exe`. It sets
   `CODEX_APP_SERVER_WS_URL` in that child's environment and removes
   `CODEX_APP_SERVER_FORCE_CLI` from that environment.
4. Installed Desktop already reads that variable: `Ss` in
   `application-network-startup-DMyt3FBI.js` (12339) selects the endpoint;
   `J7/Lwt` in main chooses the WebSocket path instead of local stdio for this
   local-host configuration. No patched bundle or custom Desktop build is needed.
5. Our candidate BFF connects to the same daemon through its native proxy (or the
   same gateway). Both clients can consequently address the same native queue.

```text
stock Desktop -- local WebSocket gateway -- native proxy --+
                                                         +-- stock Codex daemon
phone -- HTTPS BFF ------------------------ native proxy --+
```

The launcher refuses while Desktop is running. It does not switch a selected chat
or reconfigure an existing process. Saved-history visibility alone is not proof
of shared execution state.

Operational consequences:

- This variable is process-local. Close Desktop and use the ordinary shortcut:
  the default separate-server path returns. It was incorrect to call the current
  helper a one-time migration.
- Durable daily use would require a separately designed startup integration,
  daemon/gateway lifecycle and recovery strategy. Replacing shortcuts, global
  environment changes or an installer are not implemented or authorized here.
- Windows is excluded from the audited automatic local-daemon selection branch.
  The built-in Local host lacks a saved WebSocket URL in the inspected path.
- Other host types, plugins, Computer Use, browser integration, state restoration,
  reconnects, reboot and Desktop updates require actual Desktop tests. Two raw
  native clients passing does not establish these properties.
- If Desktop closes, a managed daemon may keep ordinary server work available,
  but Desktop-provided tool availability must be tested separately.
- Phone pairing can remain unchanged; sharing an app-server does not require
  resetting its credentials. Rolling back must preserve both queues and state.

The public [app-server documentation](https://learn.chatgpt.com/docs/app-server)
documents bidirectional JSON-RPC and stdio/WebSocket transports, and labels the
WebSocket transport experimental. The environment override and exact routing above
come from the pinned installed Desktop source, not a claimed stable public setting.

## Verification boundary and next acceptance checks

This audit changed documentation only. It sent no live prompt, performed no Remote
enrollment, restarted no Desktop/server, navigated no PC window, and changed no
pairing, queue, account, service or production endpoint.

For the original Remote route, the next bounded proof is an independently
authorized controller enrollment and read-only session/queue access against the
normally launched Desktop. Then use a dedicated Luna/low chat to prove add/edit/
reorder/delete/active Send now, identical IDs/order and notifications on real
Desktop, reconnect, uncertain acknowledgements and ordinary restart. Stop at an
authorization rejection; do not attempt to evade it.

For the special-launch route, retain the ordinary-shortcut/reopen/reboot/update
gate. A successful one-off launch would still not meet that gate. These two
alternatives and the separately audited local PWA path require actual acceptance
of the native client's integration; none was enabled by this documentation audit.
