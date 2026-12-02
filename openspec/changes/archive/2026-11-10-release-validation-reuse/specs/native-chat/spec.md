## ADDED Requirements

### Requirement: Reuse current release evidence without repeating completed work
The release validator SHALL reuse completed work only when its relevant input
identity and retained output hashes remain unchanged, preserving original producer
provenance, exact APK/test identities, required methods and security freshness.
Publication of an already admitted APK SHALL deliver those exact bytes without
implicitly starting another version, device suite or performance experiment.

#### Scenario: Resume after a diagnosed failure
- **WHEN** validation is invoked after a failed phase
- **THEN** unchanged successful phases are reused, the failed phase is executed, security expiry is rechecked and final admission independently runs.

#### Scenario: Preserve unrelated native evidence
- **WHEN** only C# implementation inputs change
- **THEN** matching scoped reference Android and performance evidence may be reused, while C# native/server/security evidence remains sensitive to that implementation; old global-only receipts are not converted into new proofs.

#### Scenario: Reject changed evidence
- **WHEN** an APK, test package, retained output, relevant input or required method differs
- **THEN** stale or incomplete evidence does not admit delivery and the affected work is required.

#### Scenario: Keep reading diagnostics separate
- **WHEN** the benchmark driver alone is checked through the explicit reading-only command
- **THEN** its unchanged repeated gestures, visible-content assertions, JSON and traces are checked on the owned emulator, but its separate incomplete report cannot replace either full controlled mode.