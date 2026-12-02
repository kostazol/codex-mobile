## ADDED Requirements

### Requirement: Optimized native performance evidence
The distributed native client SHALL use reviewed code/resource optimization and
a generated app-owned critical-journey profile while retaining its existing
identity, signing, private state and supported functionality. A separate
non-debuggable, profileable release-like target SHALL measure repeated restored
conversation startup and bidirectional reading using Android Macrobenchmark.

#### Scenario: Generate real application rules
- **WHEN** the explicit isolated producer runs the actual startup/reading journeys
- **THEN** its generated application rules and provenance are retained for AGP packaging; ordinary builds do not mutate them or launch devices.

#### Scenario: Measure the exact candidate
- **WHEN** a candidate is prepared for delivery
- **THEN** current source/artifact-bound repeated measurements, traces, profile and optimization evidence accompany the unchanged functional timing, signed-upgrade, security and native feature gates.

#### Scenario: Keep diagnostic scope explicit
- **WHEN** measurements use an emulator
- **THEN** they remain non-representative diagnostics and cannot satisfy a physical-device performance claim; missing results and unrelated configuration/device errors fail closed.

#### Scenario: Verify compiled experiment roles and inlined profile coverage
- **WHEN** a measured run is prepared
- **THEN** fresh resolved Gradle flags/output hashes, actual compiler role, official DEX/profile and mapping-hash checks, and exact retraced startup/renderer anchors must pass before device execution; later build output cannot replace its retained original APK/mapping evidence.

#### Scenario: Retain existing native tests on the actual optimized distribution
- **WHEN** native feature checks target the optimized APK
- **THEN** exact inferred cross-APK references and mandatory compiler-backed positive/missing-method controls preserve the accepted methods, without broad keeps or optimization bypasses; unknown diagnostics and incomplete inference fail before app R8, and the complete public instrumentation runtime is included in security admission.

#### Scenario: Independently admit the complete controlled measurement pair
- **WHEN** feature-check evaluates a prepared candidate
- **THEN** both current before and optimized modes, original retained app/tool APKs, raw repeated samples/traces, completed unchanged native preparation and exact compiler/configuration provenance are reread and verified alongside all four native profiles and current security; missing, modified, escaped, stale, failed or falsely representative evidence is rejected.

#### Scenario: Compare kernel-reported memory on the owned emulator
- **WHEN** both controlled modes use the same API 35 emu64x emulator build and all runtime controls match
- **THEN** only an aligned difference of at most 4096 bytes in kernel-reported usable RAM may be tolerated; larger or unaligned memory differences, other changed controls and physical or unidentified devices remain rejected.
- **AND** original context bytes, payload/source bindings, raw samples, trace hashes and all metric budgets remain unchanged and independently verified.
