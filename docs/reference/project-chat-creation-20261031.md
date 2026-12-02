# Project chat creation, 2026-10-31

User-requested addition to native project navigation and the top-right chat menu.
It is not a redesign of the accepted composer or a claim of original UI parity.

## Source boundary
The installed session server's exported v2 ThreadStartParams, ThreadStartResponse,
ProjectReadResponse and Thread schemas are retained privately in the existing
shared-queue schema audit. thread/start accepts projectId, cwd and
runtimeWorkspaceRoots; project/read returns authoritative project roots. There is
no start-operation nonce. A narrow internal start method is separate from the
read RPC allowlist, which adds only project/read. No HTTP RPC passthrough exists.
The live 0.166.0 server reports -32600 and an exact thread-scoped "not materialized
yet" refusal for thread/turns/list before the first user message. Only that exact
method/ID/error is normalized to an empty turns page; other read errors remain errors.
thread/name/set with the default New chat title materializes the empty rollout;
the live probe confirms reconnect/resume before a first message. Creation performs
this step and fresh project/name readback before acknowledgement. It never sends
a dummy prompt. The first acknowledged text supplies an interim title when the
source was empty and its name remains New chat. The 2026-11-09 correction adds
[semantic metadata generation](automatic-chat-titles-20261109.md) in the background;
title errors cannot retry input or replace a user-supplied name.

## Behavior
Both buttons use the target native project ID. The existing-chat menu also sends
fromThreadId for fresh membership validation. No-project and unknown-project
contexts cannot create a project chat. Server defaults determine initial settings;
creation does not send a prompt. Android opens the resulting empty chat, preserves
prior drafts/attachments, and uses the existing composer for its first message.
Successful creation clears both the session-side and Desktop-facing project
snapshots, so returning to a previously opened folder immediately shows the chat.

## Evidence
The pre-change authenticated BFF test fails with 404 for POST /v1/threads. HTTP
tests cover repeated/concurrent requests, persisted receipts, project membership,
empty history and uncertain native acknowledgements. JVM tests cover rapid taps,
draft isolation, recreation recovery, capability gating and late selection.
The --project-create-only native gate exercises actual folder/menu taps and a
first message against the authenticated synthetic BFF. Its signed-upgrade run and
the separate full gate must match the published APK hash. Live server and deployed
acceptance are recorded separately in handoff; mocks cannot establish Desktop
writer takeover or the original application's runtime parity.
