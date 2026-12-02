# Architecture resilience corrections — 2026-11-19

The owner requested correction of all ten retained findings from the independent
architecture review of source `9776652921442fde625186ae9ef38e61aebbb0f9`.
The three component boundaries remain in place. The withdrawn slow-drain Bridge
hypothesis is not an implemented recovery-policy change.

## Scope and regression ownership

| Finding | Correction | Regression coverage |
| --- | --- | --- |
| S1 Push confirmation | Commit before publishing; retain known relay success for local-only settlement | `PushConfirmationSettlementTests` |
| S2 Queue recovery | Fair inspection scheduling within the existing two-row budget | `QueueClaimFairnessTests` |
| S3 Rename expiry | Durable confirmed effect separate from authorization to return it | `RenameEffectSettlementTests` |
| B1 Windows session | Current-session process discovery with exact executable identity | Desktop `CodexDiscoveryRegression` |
| B2 Supervision visibility | Registration facts separate from exact live supervisor/host observation | Desktop `SupervisionStatusRegression`, startup CLI regression |
| A1 Private intent | Preserve admitted drafts/attachments; refuse lossy and oversized writes | `PrivateStateDurabilityTest`, `PrivateStateDurabilityScenarioTest` |
| A2 Logout failure | Hide UI before persistence, independent revocation and visible cleanup retry | `PrivateStateDurabilityTest`, `LogoutRecoveryTest` |
| A3 Live cache growth | Shared memory/disk admission, expiry and owner-checked background normalization | `PrivateStateDurabilityTest` |
| A4 Main-thread work | Injected computation and stable owner/window admission | `ReadingComputationRegressionTest`, existing history/timeline tests |
| A5 Picker recreation | Serializable request identity, restored current actions and source fencing | `MessageDownloadRecoveryScenarioTest` |

The normal impact matrix declares the new regression consumers. Existing accepted
test names and assertions are retained. Draft/attachment scope count is no longer
silently capped at twenty; the existing five-MiB encrypted-file budget remains
the admission boundary. Pending operations keep their existing limits and exact
payloads. No durable file-schema or wire major version changes are required.

## Reproduction before correction

Private raw evidence is under `.local/architecture-remediation-20261119`.

- Eight focused server cases executed against the original implementation:
  seven failed and the pre-dispatch revocation control passed.
- Five Android retention/cache/logout cases failed against the original code.
- Three original computation cases failed: real-socket large decoding, outline
  admission/sizing, and retired-owner publication. A concurrent-admission control
  was added during implementation.
- Desktop discovery failed its foreign-session assertion; the independent startup
  CLI check failed because no live-supervision fact was available.
- Early standalone native runner attempts refused an unowned evidence directory
  before runtime. They are tooling refusals, not picker regression reproductions.
- The native picker regression then reproduced against the unchanged download
  implementation: Activity recreation and the successful picker return completed,
  but the confirmed request was lost and the exact-byte assertion timed out.
  The earlier `ActivityScenario.recreate()` failure behind the foreground picker
  was a test-harness failure and is retained separately.
- Independent integration checks exposed empty answer-draft normalization, lost
  remote-logout retry after failed pairing, and concurrent history/activity cache
  admission. All three failed before their respective corrections.

The intermediate server correction passed all sixteen focused cases, including
held/failed confirmation commits, background repair, registration replacement,
source/device refusal, fair unresolved predecessors, refreshed retry/reopen and
pre-dispatch revocation. This is unit-level evidence, not phone delivery proof.

## Validation and delivery state

All ten corrections are complete. Normal impact admission passed all thirteen
selected stages at `ed3166e8ccdc1436e2e6324f317f1fdbd4653eee`: strict specifications,
159 Node cases, 1441 C# cases, 456 JVM cases/lint, 27 Bridge checks, the signed APK,
57 ordinary native methods and composer/queue/lazy/questions profiles, real
isolated FCM and security. Existing assertions also caught late-restore scheduling;
restore checks revision before dispatch as well as before publication.

The APK is 0.11.50/code63, SHA-256
`bfc90a38bacbb6690d0c5ffc4603f8371bd52ac3bd9fba863416cdcc6cec0c1e`.
All three real-picker restoration/retired-owner methods passed; each successful
restoration wrote the exact 512-KiB source once. The actual Android encrypted-store
test retained twenty-one drafts and the old-chat attachment after recreation,
and oversized refusal preserved the prior encrypted bytes.

Before the final picker correction, all 452 JVM cases and 27 Desktop behavioral
checks passed, as did the independent startup CLI regression and strict OpenSpec
validation (39 specifications). These are intermediate local checks, not final
impact admission. A security finding in a redundant test-only process-tree
cleanup wrapper was corrected by removing that wrapper; the actual CLI check
remains a directly selected Node test. No rule was suppressed.

The first normal aggregate passed 1440 of 1441 C# cases; the existing large
HTTP corpus method timed out at 120 seconds during concurrent Gradle/lint.
Its unchanged class passed separately (six cases), then the unchanged full
1441-case aggregate passed. The method took 28.949 seconds alone and 64.896
seconds in the successful aggregate. Load attribution is an inference; the
original failed TRX is retained. No assertion or timeout was changed.

The first native impact attempt exposed two fake-store recovery fixtures whose
cache timestamps were `1` (January 1970) under current device clocks. Repository
restore now applies the real store's cache expiry policy, so these fixtures use
the current storage time. Their saved-history and automatic-recovery assertions
remain unchanged. The new CLI test also exercises the existing unsupported-platform
CLI refusal on non-Windows instead of skipping admission there; the portable
observation client's `unsupported` state is not a successful Windows-startup call.

A later packaged-runtime Node attempt retained a real three-second readiness
request timeout during the synthetic production restart. Its test-only poll had
retried I/O failures but escaped immediately on HTTP timeout, before the existing
twelve-second overall deadline. Both readiness polls now classify I/O, HTTP and
inner request timeout as transient within that same deadline; outer cancellation,
process exit, identity, storage, source and state-preservation assertions still
fail normally. The production probe and recovery policy are unchanged.

The first isolated package collector incorrectly expected live supervision after
preview `bootstrap`. Preview has no startup registration, so direct controlled
bootstrap correctly reported `notRunning`. The attempt positively drained and
production remained unchanged. The collector now checks that direct-host result
before explicitly exercising the documented supervisor launch in the isolated
profile. For installed updates, transfer an existing enabled registration before
bootstrap so the existing launcher selects supervision; disabled mode stays direct.

An existing broad synthetic CLI attempt returned control-unavailable without
identifying the command. Its original failed result is retained. Assertion
diagnostics now include sanitized command/refusal labels; the subsequent full
159-case Node stage passed without new retries, timeout changes or weaker checks.

## Installed acceptance

Package `ad936c93-25ce-43d5-9af2-74d832a2c2a6` installed the admitted server/Bridge
once with a verified consistent backup, no rollback and preserved pairing,
startup policy, Desktop and independent executors. Fresh authenticated loopback
and public catalog reads passed. Actual supervision reported `protected` for
the exact new host PID/incarnation and supervisor. Both captured active Desktop
executions stayed active; the compact native reader's documented interrupted
fallback remains distinct from authoritative execution state.

Quiet live acceptance `f611b4c7-68ba-41ca-aec4-76e2ce73db66` passed through the
existing public HTTP ingress: two waiting client UUIDs, an acknowledged exact
retry, three unique FIFO completed turns, each prompt/reply once, no early
injection, unchanged composer settings and an empty final queue. No diagnostic
HTTP ran for 40.495 seconds across final completion; its exact automatic candidate
preceded readback. Quiet suppression prevented owner-phone admission/relay.

The first empty diagnostic `c5297873` failed its own repeated native-caller guard
before any send (not a Desktop handler refusal). The harness now uses the same
fresh exact-owner proof in preflight and before sending. Its original deferred
receipt remains intact; owner-side archive receipt plus native archived/zero-turn
confirmation positively resolve cleanup. Both owned TEST chats are archived and
all temporary clients revoked. No diagnostic cleanup remains deferred.

Compatibility is confirmed for these installed operations with the observed
Desktop and native 0.170.0. Server request
`b4b78b4f-e402-48c6-9d91-d235262385b0` is ready; its recorded PC-delivery interval
is 4,178,975 ms from the explicit local delivery start, not whole remediation
latency. Retained private receipts include admission, immutable raw proofs,
activation, execution continuity, installed/public readback, live acceptance and
positive cleanup under `.local/architecture-remediation-20261119`.

New private-state native coverage exercises the actual Android keystore and
atomic encrypted file on an owned emulator, preserving its original fixture in
`finally`. New picker coverage uses a synthetic source and the real system picker;
it must not be described as physical-phone or real Desktop file acceptance.
No controlled performance benchmark is requested; dispatcher, retained-byte and
ownership checks are functional evidence, not latency/ANR measurements.

APK/source publication, phone installation, startup-policy choice and cloud/network
changes were not performed. The validated local APK and real isolated FCM proof
do not establish physical-phone display; the original reported phone delay is
not claimed fixed. Prior packages remain available for current-state rollback.
