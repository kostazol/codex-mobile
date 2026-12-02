# reference-fidelity Specification

## Purpose
Keep native composer and queue changes traceable to a verified original Android
package and observed Remote/Codex behavior. Separate static provenance, original
runtime observation, native prototype comparison and live integration evidence
so candidate-only tests cannot be mistaken for original-app equivalence.

## Requirements

### Requirement: Traceable original composer reference
Composer and queue fidelity claims SHALL identify an immutable original Android
package and an observed runtime profile. Static APK inspection, a PWA screenshot
and candidate-only emulator screenshots SHALL NOT establish original UI parity.

#### Scenario: Package is authentic but was not run
- **WHEN** all package signatures and hashes verify without original runtime capture
- **THEN** static identity is verified while UI and interaction parity remain unverified.

### Requirement: Read-only upstream package inspection
The project SHALL provide an offline command that checks the base and every APK
split against a pinned package/publisher, consistent versions and actual bytes.
It SHALL compare inventories without downloading, installing or promoting a new
trust or UI baseline. Invalid identities SHALL fail before a verified report.

#### Scenario: Upstream package changes
- **WHEN** a signed candidate has different verified bytes
- **THEN** the report identifies a changed candidate requiring state comparison,
  without claiming unchanged appearance or overwriting the accepted baseline.

#### Scenario: One split belongs to another publisher or version
- **WHEN** any supplied split violates package, publisher or version consistency
- **THEN** inspection fails and no new verified report is published.

### Requirement: State-matched prototype and release evidence
Composer/queue redesign SHALL start with original state/interaction capture and a
native prototype. Acceptance SHALL compare the original and candidate under the
same viewport, typography, locale, theme, IME and semantic state, including model
and reasoning selection and every observed queue action. Unknown evidence SHALL
remain a visible gap. Functional tests SHALL remain separate from visual parity.

#### Scenario: Candidate functional checks pass without an original model menu
- **WHEN** a test locates a candidate model control but no original menu was observed
- **THEN** its functionality may pass while discovery, layout and interaction parity
  remain unverified and cannot be reported as original-equivalent.

#### Scenario: Original observation conflicts with an earlier local layout rule
- **WHEN** the observed original requires a different composer layout or entry point
- **THEN** the owning capability specification and ADR are revised with the
  implementation, rather than silently overriding them or preserving a disproven assumption.

#### Scenario: Queue works only in a separate Mobile store
- **WHEN** cross-client synchronization or native queued-item actions are not proven
- **THEN** original queue equivalence remains incomplete even if the tray looks similar.
