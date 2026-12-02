## ADDED Requirements

### Requirement: Current-engine completion observation
The PC SHALL observe supported CLI/project session newest-turn identity/status
and runtime through the existing read-only native API independently of Desktop
IPC ownership. Observation SHALL retain source-version and ownership fences,
bounded tracking/read concurrency, startup/reconnect baselines and the existing
complete-empty-queue and settling requirements. The source SHALL NOT navigate,
resume, send a prompt, take writer ownership or retain transcript bodies.

#### Scenario: A current-engine session has no Desktop owner
- **WHEN** the observer sees a supported turn in progress and later completed with an idle runtime
- **THEN** the same candidate may pass the existing fresh queue-drain gate and use the existing stable event ID.

#### Scenario: Codex unloads the chat after its observed turn completes
- **WHEN** the newest valid turn is completed and its native runtime explicitly reports `notLoaded`
- **THEN** a current Desktop owner can supply the observed completion transition
- **AND** native baselines cannot erase that transition in either callback order
- **AND** a native poll cannot overwrite a newer Desktop callback received during its authority check
- **AND** independent fresh Desktop reads bracketed by native newest-turn checks must confirm the same completed turn, idle Desktop runtime and unchanged owner after queue acquisition and at durable admission.

#### Scenario: Desktop retains completion only in history
- **WHEN** the idle Desktop snapshot has no current turns and retains the expected completed turn in its history entities
- **THEN** the same turn must still be the newest successful native turn with idle or explicit unloaded metadata
- **AND** history entity ordering cannot establish which turn is newest.

#### Scenario: The unloaded snapshot lacks successful completion
- **WHEN** the newest turn is absent, running, failed or interrupted, or runtime metadata is missing or unknown
- **THEN** native metadata alone cannot authorize completion
- **AND** an initially completed unloaded chat or a completed snapshot after an observation gap remains a baseline.

#### Scenario: Desktop idle metadata changes during settling
- **WHEN** a same-turn idle metadata patch replaces the captured Desktop snapshot
- **THEN** the pending candidate receives the current guarded snapshot without restarting its original settling time
- **AND** fresh proof rejects any newer active or completed turn, pending input, owner or account change.

#### Scenario: Observation starts or recovers after a gap
- **WHEN** the first valid native snapshot is already completed or the source version changes
- **THEN** it is a baseline and no old completion is invented or replayed.

#### Scenario: A new turn starts during delivery checks
- **WHEN** a new turn or non-idle runtime appears after the queue read or while outbox admission waits
- **THEN** a fresh native verification rejects the previous completion before durable admission.

#### Scenario: Runtime and queue are not finished
- **WHEN** the latest turn failed, was interrupted, is not idle, or its queue is nonempty or incomplete
- **THEN** no completion notification is admitted.

#### Scenario: Desktop events coexist with native polling
- **WHEN** both sources see the same completion or Desktop reports a new exact MCP input request
- **THEN** completion is not duplicated and the existing authenticated Desktop input notification path remains available.

#### Scenario: The tracking budget already contains old idle sessions
- **WHEN** a recent session appears after the 32-session budget is full
- **THEN** an old idle or unknown unqueued entry can be retired without invalidating another active session.

#### Scenario: The observer stops during a held native read
- **WHEN** the owning observer closes or changes source while a status or final verification read is held
- **THEN** cancellation fences late results and shutdown joins all owned reads before releasing shared source dependencies.
