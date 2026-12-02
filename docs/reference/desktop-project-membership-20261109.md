# Desktop membership for APK-created chats

## Cause and original protocol

The owner requested restoration and a lasting correction on 2026-11-09 local time.
The native app-server stores projectId, while the installed ordinary Desktop
26.1103.3517.0 still has a separate explicit thread-project-assignments view.
Duplicate codex webui project records share the same folder; its default inferred
project is different from the explicitly selected Mobile project. The native chat
and general Desktop catalog can both exist while the selected project omits it.
Changing analytics threadSource alone did not fix the observed empty-chat case.

The original private app-tools endpoint uses four-byte little-endian JSON-RPC
frames. Its current-user named pipe is codex-app-tools followed by one UUID.
Read-only tools/list established the exact original schemas. This implementation
permits list_projects, bounded list_threads readback and move_thread_to_project, local Codex source/host,
bounded frames, correlated acknowledgements and a final source guard. It never
exposes generic tools/call through HTTP. Ambiguous local endpoints fail closed.
Current discovery is Windows-specific; the feature's state and recovery remain
portable behind IDesktopProjectTools. Other platforms retain native creation and
pending intents without claiming unverified Desktop endpoint support.

Original source evidence, read only from the installed archive:

- .vite/build/early-bootstrap-133-1c544c3280919085.js: global state holds a memory
  snapshot and atomically publishes it; it does not adopt arbitrary external edits.
- .vite/build/early-bootstrap-715-fa9cbf44c39465d5.js: the app-tools native pipe,
  fixed request schemas and original caller routing. Membership adoption from native
  project metadata is gated by localProjectTaskMembership and migration checkpoints.
- webview/assets/async/497066.b0c33b62ff.js: move_thread_to_project first resolves
  a genuine sidebar task and validates the destination and existing folder access.
  Its exact "The task is not available in the sidebar." refusal precedes mutation.

No original source or assets are copied into the product. No special Desktop
launcher, navigation, restart or additional cloud service is introduced.

## Creation and recovery

NativeChatLifecycle retains its existing authenticated, source-fenced, journaled
thread/start and thread/name/set path. Before acknowledgement it saves a separate
private desktop-project-memberships.json intent. It binds the native chat/project,
explicit Desktop ID when known, original operation ID and stable native account
epoch and the Desktop renderer owner when known. The bounded document retains at
most 1000 intents/one MiB. Malformed data or
uncertain storage publication fails closed and preserves the document for recovery.
An unavailable mapping remains unresolved rather than guessing from names/roots.

The host starts recovery only after acquiring its private-state lease, not while
constructing the source. The owned two-second loop checks at most four rows per cycle
with round-robin fairness. Empty history produces no Desktop write: the original
native listing/sidebar excludes an empty chat even when named and threadSource=user.
After the first real turn, read-only metadata and turn descriptors confirm native
membership; the original tool then updates Desktop's own state. It never resumes
a session, sends a prompt, marks it read or changes execution settings.

Only the captured source epoch may dispatch. Fresh native membership, the current
Desktop mapping and current account are checked again at the writer. The
account-scoped renderer identity must match the native workspace and the original
SHA-256 owner of JSON [userId, accountId]. A changed Desktop user, including within
the same workspace, retains the original owner's pending intent without dispatch.
Explicit Desktop assignment/projectless state or changed native membership takes
precedence.
Close cancels and drains owned reads/writes. Desktop being closed leaves the native
chat and intent intact; no credential or phone re-enrollment is needed.

A durable dispatch reservation precedes the actual native frame. Lost/invalid
acknowledgements retain that reservation for readback only across restart. A fresh
matching saved assignment or exact current Desktop catalog readback settles it.
An explicit user decision also prevents replay. Audited exact pre-mutation
sidebar and requested-ID/local-host lookup refusals retain a prepared intent for
later discovery. Unknown commands and creations keep their replay fence.
The 2026-11-14 follow-up adds current catalog readback for confirmed membership
that no longer appears in legacy profile assignments. Its source/owner/project
guards and three-page/eight-second bounds are covered by regression checks.

## Verification boundaries

The retained private diagnostic covers the original nine accepted Mobile creation
receipts, the additional Push investigation chat and a separate empty regression
chat. Ordinary Desktop list_projects/list_threads and membership commands supplied
actual runtime evidence; the full original JSON profile and native databases were
never directly rewritten. Two older chats already had the correct inferred project;
the differing project memberships were restored through the original tool.
Readback confirmed all nine work chats in the intended original Desktop projects.
The remaining old empty chat has no history; its native project and original
accepted operation ID supply a recovery intent installed while the PC server is
drained, after a verified offline backup. It stays pending until a real first turn.

Sixty focused C# checks passed. A separate native regression chat retained its
empty intent, then received one gpt-6-luna/low response matching
MOBILE_PROJECT_MEMBERSHIP_OK. The new C# component applied the correct original
Desktop assignment and removed its intent. Turn summary and loaded-thread IDs
were unchanged by the membership command. Private receipts preserve these facts;
no existing work chat was resumed for this check.

Required C# checks are DesktopProjectToolsTests, DesktopProjectMembershipTests,
DesktopProjectCreationTests, plus the retained lifecycle, catalog and native HTTP
journeys. They cover durable admission, empty/first-turn behavior, reconnect,
restart, account/source changes, explicit user changes, bounded IPC, bad/lost
acknowledgements, known refusals and shutdown. The accepted native project-folder
and header-menu journey remains in the impact matrix and feature baseline.
That Android journey is a client regression, not proof of original Desktop behavior.

Current terminal receipts and deployment readbacks are authoritative. Do not infer
physical-phone acceptance, closed-Desktop launch or a new APK release from these
server-only changes. The existing external Worker, pairing and production state
must survive the authorized PC package handoff.
