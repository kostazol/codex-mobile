# Projectless chat creation, 2026-11-13

The owner requested New chat in the existing No project folder. The earlier
[project creation record](project-chat-creation-20261031.md) restricted creation
to projects; this change intentionally extends that behavior.

## Behavior and contract

No project offers the existing localized New chat action, including an empty
folder. The header menu also creates a separate chat from a confirmed projectless
chat. Both entry points preserve the former chat's draft and attachments and open
the new empty chat with the ordinary composer. Creation sends no dummy message.

The existing chat summary cannot distinguish unknown membership from confirmed
projectless membership when both project fields are null. In that case the menu
offers the action and the server validates fresh source metadata before creation;
unknown or moved source membership produces a refusal. A displayed project name
without a known project ID keeps the client action unavailable.

The authenticated `POST /v1/threads` request supplies a durable `operationId` and
exactly one of a known `projectId` or `projectless: true`. Optional `fromThreadId`
requires fresh matching source membership. Unknown or changed project membership
is refused. Existing project requests retain their payload and behavior.

Projectless native start explicitly sets `projectId: null` and
`runtimeWorkspaceRoots: []`, omits `cwd` and uses the native server's default
working directory. Readback checks the returned directory and persisted absence
of project membership. A projectless chat does not inherit the former chat's
project or directory. The phone cannot choose native paths or raw RPC arguments.

The projectless catalog recognizes explicit native `projectId: null` when Desktop
has no overriding assignment. Missing project metadata and unknown non-null IDs
remain unknown. Existing Desktop assignments and explicit projectless records
retain precedence, so the new chat remains discoverable through fresh reads and
after restart without deriving membership from its directory.

The existing durable creation receipt, rapid-tap guard and saved pending request
apply to both modes. A lost acknowledgement rechecks the same operation; an
unknown native start outcome never dispatches a replacement start. A late result
does not change a newer chat selection and remains available for explicit opening.

## Validation boundary

The new projectless JVM regression failed before implementation because no
pending request was created. Focused verification then passed 19 C# cases,
10 Android creation-state cases, TypeScript compilation and 5 Node cases.
The selected local functional stages passed 142 Node cases, 954 C# cases,
422 Android JVM cases, lint, the signed APK build, 45 native methods and the
composer, queue, storage-recovery, lazy-history and question profiles. Both the
existing project and new projectless native journeys passed. The latter covers
folder/menu taps, first-message delivery, independent drafts and fresh folder
readback through the isolated C# HTTP host. The project-create diagnostic now
selects that current C# host automatically, leaving the frozen oracle unchanged.

Exploratory attempt `b25508eb-0135-45d8-9818-ca0c7bb5cf9e` retained its original
stage proofs but failed its final source check after the diagnostic harness was
updated during execution. Final validation rechecks the committed source and
reuses only matching immutable proofs. The latest `validation status` is the
authority for execution, security and any pending manual live checks.

The privately retained 0.166/0.167 schema exports permit nullable start projectId
and require nullable Thread.projectId in readback. This supports the explicit-null
contract; it does not establish current live native behavior. All runtime
creation evidence here uses synthetic upstreams and does not establish live
Desktop or physical-device acceptance.

The original implementation completed as a source change. The owner then
authorized publication and a state-preserving PC server update, targeting
0.11.46 preview 1 / code 59 after the verified 0.11.45 preview 1 / code 58.
Delivery request `95fc3fa3-72be-4f2f-9128-0ac010c018e4` retains that request's
start time through validation and retries. Source, documentation and release
version are frozen before final security admission; delivery prepares and
publishes the exact admitted APK and binds server activation to the same source.

Current completion belongs to `deliver status`, the immutable publication
receipt and the source-bound server activation/readback evidence. APK
publication alone does not complete the requested server update. The installed
descriptor and actual endpoint remain the server authority. This record does
not substitute a planned action for an observed production result.
