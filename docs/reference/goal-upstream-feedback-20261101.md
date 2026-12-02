# Goal continuation: upstream feedback routes and Android evidence

Investigated on 2026-11-01. No issue, comment, reaction or feedback was submitted,
and no work-chat state changed. The [fork deferral](goal-resume-api-audit-20261101.md)
remains in effect.

## Recommended destination

OpenAI's [open-source inventory](https://learn.chatgpt.com/docs/open-source)
explicitly directs Codex bugs and feature requests to
[openai/codex/issues](https://github.com/openai/codex/issues) and lists App Server
in that repository. The
[contribution policy](https://github.com/openai/codex/blob/main/docs/contributing.md)
accepts issues, reproduction details and root-cause analysis. It asks reporters
to add evidence to an equivalent existing issue. External pull requests are not
accepted under the current policy.

| Existing issue | State on this check | Relevance |
| --- | --- | --- |
| [#33954: mobile cannot resume a blocked goal](https://github.com/openai/codex/issues/33954) | Open; no comments | Exact blocked-goal recovery symptom. Mobile build not captured; does not prove every current build lacks Resume. |
| [#57637: Android Remote lacks Resume after a manual pause](https://github.com/openai/codex/issues/57637) | Open; created 2026-10-28; no comments | Recent Android report with successful recovery on macOS. Reporter did not inspect backend state or distinguish task versus goal lifecycle. |
| [#41766: durable Goal continuation and owner-synchronized external changes](https://github.com/openai/codex/issues/41766) | Open; app/app-server enhancement | Best match for the external API requirement: apply the command in the loaded Desktop owner and acknowledge it there. Its older persistence-divergence observation is separate from our writer-lock rejection. |
| [#54683: local tools posting to Desktop-owned threads](https://github.com/openai/codex/issues/54683) | Open; app/app-server enhancement | Related owner/transport gap, about message delivery rather than goal lifecycle. |
| [#56148: conditional resume preserving a concurrent pause](https://github.com/openai/codex/issues/56148) | Open; app/app-server enhancement | Related atomicity requirement; does not itself provide owner routing. |

The older [#23202](https://github.com/openai/codex/issues/23202) was closed after
an OpenAI contributor announced Desktop goal support. A
[later Android comment](https://github.com/openai/codex/issues/23202#issuecomment-4881149221)
still reports Edit/Clear without Resume. Closing that broad request does not
establish that mobile recovery is fixed.

For a distinct proposal, the current
[feature-request template](https://github.com/openai/codex/blob/main/.github/ISSUE_TEMPLATE/5-feature-request.yml)
asks for variant, requested behavior and additional information, and explicitly
prefers supporting an existing equivalent request over creating a duplicate.
[Open the form](https://github.com/openai/codex/issues/new?template=5-feature-request.yml)
only if the final scope is not already covered.

For private diagnostics, the official
[feedback procedure](https://learn.chatgpt.com/docs/reference/troubleshooting#feedback-and-logs)
uses the composer's slash menu. Sharing the session is optional; submission
returns an identifier that can accompany a public issue. The documented
`feedback/upload` RPC is another reporting operation, not a goal-control API.
No logs or conversations were uploaded in this investigation.

## Actual open-source API boundary

The native goal API already exists. The
[App Server reference](https://learn.chatgpt.com/docs/app-server#manage-a-thread-goal)
documents get/set/clear and status-only updates preserving usage. Asking OpenAI
to add `thread/goal/set` would misstate the problem.

Upstream source was read at commit `67f0994b532b8740f14b5b738af7b7b2a915b1d6`.
This is not a claim that upstream main equals the installed Desktop binary:

- [ThreadGoalSetParams](https://github.com/openai/codex/blob/67f0994b532b8740f14b5b738af7b7b2a915b1d6/codex-rs/app-server-protocol/schema/typescript/v2/ThreadGoalSetParams.ts)
  has threadId, origin, objective, status and tokenBudget; no owner route or
  expected-revision parameter.
- [record_user_goal_update](https://github.com/openai/codex/blob/67f0994b532b8740f14b5b738af7b7b2a915b1d6/codex-rs/app-server/src/request_processors/thread_goal_user_context.rs)
  uses a live thread from that processor's manager when available. Otherwise it
  acquires the rollout writer before recording the explicit user's instruction.
- [WriterLockCoordinator](https://github.com/openai/codex/blob/67f0994b532b8740f14b5b738af7b7b2a915b1d6/codex-rs/rollout/src/writer_lock.rs)
  uses an exclusive file lock and reports `already has an active writer` when
  another process retains it.

This explains the [local reproduction](goal-resume-api-audit-20261101.md): two
connections to one daemon can mutate a goal, while a separate server cannot
mutate the first server's owned thread. Desktop's IPC/forwarding surface is
another layer. Open-source App Server does not imply that Android, the Desktop
renderer and the remote relay are all published in this repository.

The request is for a supported, authenticated goal command through the current
Desktop owner, preserving thread identity, accounting, approvals and writer
protection. It need not relax the single-writer invariant. There is no evidence
here that the missing integration is an intentional security policy.

## Original Android: Resume code is present

The retained authentic APK **1.2026.293 / 2629319** was inspected again read-only.
Base APK SHA-256:
`c4a6ffdde56ee170ef0e7c1152ce7a98bc2d789bb1f30816def470dd3c421630`, matching
the [verified inventory](chatgpt-android.json). This is not a fresh latest Play
Store download or a live check of the user's signed-in application.

Targeted Android SDK 36.0.0 `dexdump` disassembly and `aapt2` resource inspection
establish the following version-bound facts, without reconstructed Java branches:

| Anchor | Confirmed static observation |
| --- | --- |
| `d5m.<clinit>` | States include Active, Paused, Blocked, BudgetLimited, Complete, Unknown. No separate UsageLimited entry in this build; its runtime mapping was not established. |
| `z4m.c`, `CodexRemoteThreadGoalPanel` | Target is Paused for Active and Active for Paused/Blocked. BudgetLimited/Complete/Unknown have no toggle target. |
| `y4m.invoke` | Renders the status action when a target exists and passes the target to a callback. Enablement also depends on an incoming availability boolean; a pause target has a separate branch. Runtime values were not read. |
| Resources `0x7f1306e3` / `0x7f1306e4` | Pause / Resume labels are present next to goal states and Edit. |
| `w4m.d` | Constructs `thread/goal/set` with optional objective/status, including active/paused strings. `w4m.a` clears and `w4m.c` reads. These are request implementations, not only protocol type names. |

The original Android application therefore does implement conditional goal
continuation. This does not prove that it is enabled for this user's host,
account, connection, status or installed build, or that the request succeeds
across a Desktop ownership boundary.

The official [Remote article](https://developers.openai.com/blog/mastering-codex-remote-for-engineering)
(2026-06-23) describes mobile `/goal` management in an iPhone-oriented workflow.
The current [mobile guide](https://learn.chatgpt.com/docs/mobile) specifically
describes iOS setup. Neither establishes current Android recovery for every
host/status. Keep documentation, public reports, static implementation and live
runtime acceptance distinct.

Private receipts are under `.local/goal-feedback-audit/`: selected class
disassemblies, manifests with APK hash/DEX provenance and a bounded extractor.
No original code, APK or private chat content is included in this change.

## Prepared contribution and recheck

The [English draft](goal-owner-forwarding-feedback-draft-20261101.md) is a
technical addition to #41766, linking #33954/#57637 for the mobile symptom.
It separates reproduced ownership behavior from unverified Android runtime.
It has not been submitted; publication requires an explicit user instruction.

On the next goal transport review, recheck these issues, native schemas/handlers
and the actual Android package/version/availability. Do not lift our Desktop
capability gate based only on a closed issue, a label or protocol types. This
research adds no fork, automatic resume, background schedule or production write.
