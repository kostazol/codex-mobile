## MODIFIED Requirements

### Requirement: State-matched prototype and release evidence
Composer and queue redesign SHALL trace components, handlers and transitions
in a verified original APK, rebuild confirmed behavior independently in native
code, then use behavioral tests and a native prototype. Original runtime and
visual comparisons SHALL be supplementary. Decompiler errors, feature gates
and unresolved callbacks SHALL remain explicit unknowns.

#### Scenario: Assess visual or interaction parity
- **WHEN** a comparison claims visual parity
- **THEN** viewport, typography, locale, theme, IME and semantic state SHALL match.
- **AND** functional tests alone SHALL NOT establish original visual or complete
  interaction equivalence.

#### Scenario: Confirmed static behavior without compatible original runtime
- **WHEN** verified original code establishes an action or state transition but
  the original app cannot run in the available reference environment
- **THEN** the native reconstruction can be implemented and behaviorally tested,
  while missing original runtime and visual parity remain explicitly unverified.

#### Scenario: Decompiler cannot reconstruct a callback reliably
- **WHEN** a required handler has ambiguous reconstructed output
- **THEN** instruction output and call sites are checked, and unresolved behavior
  remains a documented gap rather than an invented original requirement.

#### Scenario: Original source contradicts an earlier local layout rule
- **WHEN** verified original code establishes a different composer entry point
- **THEN** the owning capability specification and ADR are revised with the
  implementation instead of preserving the disproven assumption.

#### Scenario: Candidate functional checks pass without an original model menu
- **WHEN** a test locates a candidate model control but no original menu was observed
- **THEN** its functionality may pass and confirmed static behavior can be traced,
  while runtime layout and complete interaction parity remain unverified.

#### Scenario: Original observation conflicts with an earlier local layout rule
- **WHEN** the observed original requires a different composer layout or entry point
- **THEN** the owning capability specification and ADR are revised with the
  implementation instead of preserving a disproven assumption.

#### Scenario: Queue works only in a separate Mobile store
- **WHEN** cross-client synchronization or native queued-item actions are not proven
- **THEN** original queue equivalence remains incomplete even if the tray looks similar.
