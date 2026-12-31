# PC server restart and update algorithm

This is the operational entry point for agents. Use the installed production
descriptor and the [current handoff](handoff.md); the current repository's preview
descriptor can point to a different host. Detailed CLI behavior is in the
[Windows Bridge guide](windows-tray.md#cli-for-operational-checks).

## Choose the required action

| Observed need | Action and authority |
| --- | --- |
| Instructions/docs only, or the required runtime is already installed and healthy | Record the result; no runtime action |
| Recovery of the installed compatible package | Restart that package through its exact CLI/settings under standing authorization; no new build/install or confirmation |
| Completed compatible server correction with current impact admission | Preview, bind, install and verify automatically under standing authorization; no additional confirmation |
| Independent Desktop/native work is active | Continue when the established Bridge shutdown boundary and current observations preserve that work; global Desktop idle is unnecessary |
| A Bridge-owned mutation or required delivery is in flight | Drain it; wait for that affected operation if continuity cannot be established |
| Unknown owner, incompatible state, changed/unproven shutdown boundary or missing recovery plan | Keep the working installation, resolve that concrete gap or report it; do not treat all Desktop work as a blocker |
| APK/source publication, cloud/network/startup-policy change or destructive migration | Use the separate applicable authorization |

The owner explicitly confirmed on 2026-11-15 that active Desktop work is not a
reason by itself to defer restarting the mobile interaction server. Existing
authorization persists across turns. Reuse recorded diagnostic/readback permission
within its scope; ask only for a genuinely new, separately unapproved action.

## Ordered procedure

1. **Read back the actual installation.** Resolve the descriptor from the current
   handoff/private activation record and hosting inventory. Read its `cli`,
   `settings`, executable/package identity and live state path. Run that CLI's
   `status` and `startup status`; confirm the actual host incarnation, backend PID,
   production listener, source and enabled/disabled startup policy. The wrapper's
   `desktop-cli` selects a preview and is not the production shortcut. If the
   requested fix is already installed and healthy, finish with readback. For a
   Windows Setup replacement, establish the
   [installer gate and coordinator](#windows-setup-update) here.
2. **Reuse the known lifecycle boundary.** Start with the current handoff and its
   latest successful source-bound activation. Retain the
   [stream-13 lifecycle evidence](reference/desktop-stream-13-20261115.md#installed-correction)
   and [queue update's role-classified transaction](reference/desktop-queue-v3-20261115.md#installed-correction).
   Compare relevant shutdown/hosting code, native
   version and hosting mode with the audited evidence. Matching inputs require
   fresh owner/process/affected-execution observations, not new native lifecycle
   experiments, upstream research or full chat-history catalog scans. Investigate
   only a relevant difference or a missing proof. Historical PIDs and active-work
   flags are evidence context, never current ownership checks.
3. **Classify and drain before switching.** Capture Desktop and independent
   shared/native executors by PID, executable path, creation identity and actual
   ownership. The supported Bridge account-reader `app-server --listen stdio://`
   role, matched to the actual backend parent, and owned connection proxies may
   restart with the backend. Neither a process name nor a common executable path
   establishes that role. Do not protect every `codex.exe`/`app-server` or exclude
   every backend child indiscriminately. Refresh the backend PID used to
   classify children after switching. Preflight the same classification and
   continuity checks used by acceptance before stopping anything. Retain each
   observed role and parent/creation identity in the plan, including permitted
   Bridge helpers; a PID/path-only list is insufficient. Unknown app-server roles
   refuse preflight before stop, rather than becoming assumed independent
   executors and causing a later false rollback. Finish the coordinator's own
   diagnostic child turns normally before a guard that cannot prove their
   independent delivery; do not terminate user work to satisfy that guard.
   Drain admitted
   Bridge mutations/required delivery; inspect affected writer ownership, loaded
   execution, pending operations, queues and goals to the extent that this restart
   can affect them. Capture any active turn identities and retain the established
   shutdown guarantees. Do not cancel, unload, resume or acquire a writer to make
   the check pass. Independent activity is allowed; uncertain or interruptible
   affected execution waits for its own safe boundary.
   A short-lived `app-server --listen stdio:// --strict-config` child qualifies
   as the queue image worker only when its observed executable, backend parent,
   arguments and private scratch profile match the installed implementation.
   Wait for its admitted queue operation to finish or drain through the owning
   backend before classifying the activation boundary.
   A CUA runtime can launch a separate native server beneath its bundled
   `node_repl.exe` and `node.exe`. Establish that ancestry with exact executable,
   creation and argument evidence and preserve the independent process.
4. **Prepare only the chosen action.** A same-package restart needs its observed
   host identity and one recorded operation UUID, not a new release or activation
   package. For replacement, freeze source/docs, complete the normal impact plan,
   reuse matching immutable validation evidence, verify the isolated candidate,
   then bind exact source/package/helper hashes and the observed owner into a fresh
   one-use activation plan. Retain the previous package and create/verify the
   consistent private state backup at the drained boundary. Keep rollback usable
   against current state. Do not change bound helpers after preparing the plan.
   When copying collectors into a fresh generation, check output-root and
   ancestor-name guards against its actual location before binding. Preserve a
   failed collector and its raw evidence when preparing a corrected generation.
   Preserve the launch mode as well as the shortcut: after the old owner drains,
   transfer an existing enabled registration to the sealed candidate before its
   controlled bootstrap. The existing launcher then starts its supervisor.
   Enabling registration only after a direct bootstrap leaves that live host
   unsupervised until a later launch. Keep disabled registration and direct mode
   disabled; this is not authorization to choose a new startup policy.
5. **Execute once through the owned surface.** For recovery use the installed
   CLI's `restart` with the observed host incarnation and recorded operation UUID.
   For replacement use the fresh plan's guarded transaction, which drains only
   the old Bridge and its owned helpers, preserves state/startup policy and starts
   the sealed package. Protect Desktop, shared executors, permanent pairing,
   journals, drafts, uploads, network configuration and rollback packages.
6. **Verify the effect.** Read fresh status/readiness, package identity, source
   connection, local/public API boundaries and authorized authenticated reads.
   Apply the [compatibility gate](desktop-compatibility.md): affected send/queue
   checks require real admission and consumption, not only successful reads.
   Report confirmed incompatibility as requiring PC server changes, including
   after a healthy rollback; missing evidence remains unverified.
   Compare permanent pairing, startup policy and protected process identities;
   read `startup status`'s separate supervision observation. Enabled registration
   requires `protected` with the exact new host PID/incarnation and supervisor;
   a direct isolated preview or disabled policy may correctly report `notRunning`.
   Test the actual supervisor separately in an isolated profile without registering
   preview startup. Registration's legacy `autoRecovery` field is not live proof.
   Reconcile captured turns as continued or normally completed. A turn completed
   before switching is not evidence of a live turn crossing restart. Revoke any
   authorized temporary diagnostic client and verify permanent keys remain intact.
   Record exact timings for a latency correction. Distinguish installed HTTP
   acceptance from physical-phone acceptance. For a package delivery, record its
   source-bound activation/readback with `deliver server-ready --evidence ...`;
   that command records readiness and does not install anything.
7. **Close the operation.** Update the current handoff with the installed source,
   package, result, retained receipt location, known limits and next command. Stop
   or supersede an older waiting worker through its exact observed identity so it
   cannot later apply another package. Do not leave an old waiting status as the
   current result. Server changes are complete only after installation/readback;
   APK/source publication is a separate task.

## Windows Setup update

Use the installer's supported `-Update -NonInteractive` operation. Check the
installed and candidate launcher inventories and qualification to identify the
path that can retain Desktop. When Setup can keep the launcher and the exact running managed App Server
(including reconciling only the packaged App Server pin in `launcher.json` when
the launcher binaries are unchanged and the running App Server already matches
the new pin), use `--check-bridge-retained` with the installed launcher
configuration. The inspector matches active native turns to their current
independent Desktop owner. A stale loaded entry can use the current native
catalog's explicit unloaded status and the latest completed turn for that
exact chat. Setup rechecks the completed turn before proceeding. Setup still
drains the Bridge's admitted work and verifies the retained launcher and App
Server during the transaction. Unverified active ownership blocks replacement.

Use `--check-update-idle` for the path that replaces the launcher binaries or
advances the Desktop qualification. Use Setup's
stopped-owner check when the App Server is stopped. Check early when an
inspector with matching update behavior is available. Repeat preflight with
the candidate immediately before applying it.

If the inspector refuses the update, read bounded thread status from the
verified managed App Server. Compare the coordinating
session's `CODEX_THREAD_ID` with `thread/loaded/list` and
`thread/read(includeTurns: false)`. Use only the status and the identity match
in diagnostics. With a required idle check, an active match means the
coordinating turn holds the gate. With a retained launcher, the exact Desktop
ownership check determines whether that turn can continue. If the coordinating
turn holds the gate, use an independently verified coordinator outside the
guarded daemon if one is available. Preserve the active work.

When this turn itself holds the gate and the update is authorized, a bounded
one-use worker can wait outside the turn's process job and invoke Setup after
the inspector permits the update. Bind the worker to the exact admitted
package hash, installed owner and settings. Give it a deadline and record its
identity, the single activation attempt and the actual readback. A waiting
receipt means production is still on the observed version. Take fresh
readback after the update, including the actual installed window when the
request calls for a UI check. Check the result of a running worker before
starting another attempt.

## Same-package restart command

Run this only after steps 1–3 established the production descriptor and execution
boundary. Set `$descriptorPath` to that observed descriptor, not a guessed file in
the current checkout. Record `$restartOperation` privately before dispatch.

```powershell
$launch = Get-Content -LiteralPath $descriptorPath -Raw | ConvertFrom-Json
$beforeJson = & $launch.cli --settings $launch.settings status
if ($LASTEXITCODE -ne 0) { throw 'Read installed status before restart.' }
$before = $beforeJson | ConvertFrom-Json
if ($before.error -or -not $before.status.hostInstance) { throw 'Unknown owner.' }
$hostInstance = $before.status.hostInstance
$restartOperation = [guid]::NewGuid().ToString()
# Record operation, host identity and continuity observations before dispatch.
$restartJson = & $launch.cli --settings $launch.settings --expected-host $hostInstance --operation $restartOperation restart
$restartExit = $LASTEXITCODE
# Reconcile this result and current status before any further mutation.
$afterJson = & $launch.cli --settings $launch.settings status
$afterExit = $LASTEXITCODE
$startupJson = & $launch.cli --settings $launch.settings startup status
$startupExit = $LASTEXITCODE
# Inspect all three JSON results and exit codes; never retry automatically.
```

Require both exit code 0 and JSON `error: null`; then complete step 6.
Exit codes 2/3/4 mean invalid arguments, unavailable/timeout, or refusal/known
backend failure. A timeout does not establish non-delivery. Inspect status and
receipts first; same-operation reconciliation is valid only for the same action
and host within its bounded receipt window. Do not blindly generate a second UUID.
Source waiting is a successful status observation, not by itself a failed server
start or grounds for reinstalling; readiness and source reconnection remain
separate checks.
`startup status` does not accept operation/expected-host flags. Restart preserves
the tray host; package replacement deliberately has a different host incarnation.

If the installed host is already stopped/crashed, confirm its absence and absence
of a conflicting owner/listener from current process/lease observations. Use that
same installation's CLI `start` with one recorded operation UUID and no stale
`--expected-host`; it can bootstrap the fixed sibling host. This is recovery under
the same authority, not a reason to build/install. An unavailable control pipe
alone does not prove the host is absent. Ambiguous ownership must be resolved.

## Failed attempts and rollback

Before another mutation, inspect the actual descriptor, listener, owner and
activation/CLI receipts. If the intended package is already healthy and preserved
state/continuity checks pass, complete readback instead of installing it again.
A diagnostic mismatch requires bounded reconciliation of its actual cause; never
claim a pass or disable a protection merely to finish. Expected replacement of a
Bridge-owned helper must have been accounted for before the switch.

A confirmed new-package readiness, compatibility, state or continuity failure
uses the matching rollback package against **current state**, never an old backup
restored over new journals. Preserve failed plans, events and consumed locks.
Resolve their outcome before preparing a fresh plan for an actual remaining
replacement. Never delete a lock or replay a consumed plan to retry. A failed
same-package restart does not justify rebuilding/reinstalling it or switching to
an older package without a diagnosed need. Prevent install/rollback loops by
correcting the proven cause and preflighting its check before another switch.

## Existing evidence and private tools

The 2026-11-15 source `34eea48`/package activation established the process boundary
and installed HTTP correction documented in the linked incident. Its review
entry points are `apps/desktop/core/BackendSupervisor.cs`,
`apps/desktop/core/ServerBackend.cs`,
`server/CodexMobile.Server/Hosting/ServerLifetime.cs`,
`server/CodexMobile.Core/Commands/CommandJournal.cs`, and native transport disposal.
The isolated managed CLI lifecycle probe used **0.169.0**, binary SHA-256
`ce1945eb440b5481ed1233ebaf32b7056ee7e4e452fa62ffe1cbfb26103cdee0`;
its metadata/results remain in `.local/thread-owner-probe/results.md`.
It proved active executor survival but also lost dynamic tool delivery after
unsubscribe and a queued item after zero-delay unload. Executor survival alone
does not prove safe Bridge-owned delivery or queued-work continuity. Do not force
unsubscribe, change unload delay or repeat that experiment for a matching routine
restart; drain the affected work through the supported shutdown path.

The private
`.local/read-recovery/server-update` directory retains successful activation,
installed-readback, execution-continuity and delivery receipts, plus the resolved
earlier rollback. Its helpers and one-use plans belong to that source-bound
attempt; they are not an unconditional command to replay for the next release.
The old strict global-idle worker path was superseded. Reuse matching lifecycle
evidence and reviewed transaction design; create fresh current-owner bindings
only when another package replacement is actually required.

The queue-v3 update's current successful role-classified transaction is retained
under `.local/queue-regression/server-update-v2`; the current handoff identifies
its exact source/package and readback. Earlier `server-update` queue attempts are
resolved historical evidence. Reuse their diagnosis, not their consumed plans.
The final helper generation records managed daemon/listener, daemon update loop,
Desktop-owned executor and permitted Bridge helper roles before mutation and
runs its boundary preflight before consuming an activation lock.
