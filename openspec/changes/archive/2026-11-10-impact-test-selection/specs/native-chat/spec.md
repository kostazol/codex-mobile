## ADDED Requirements

### Requirement: Select owner-preview checks from changed inputs
The validator SHALL use a checked source-to-feature-to-test matrix by default, expanding shared or unknown changes to their consumers while preserving the accepted test inventory. Broad server, APK and feature rechecks SHALL require an explicit request.

#### Scenario: Change quota presentation
- **WHEN** only quota presentation and version metadata change
- **THEN** quota/state/native checks, lint, exact APK preparation and short install/restore setup run without unrelated history, queue, audio or performance experiments.

#### Scenario: Request a module recheck
- **WHEN** the owner requests server, APK or a named feature
- **THEN** its declared checks rerun in addition to the current changed-file plan, even when cached.

#### Scenario: Reuse honest evidence
- **WHEN** matching inputs and archived raw reports exist
- **THEN** the validator preserves the original execution provenance; missing, failed, skipped, empty or stale selected checks fail admission and unselected features are not labeled as fresh passes.

#### Scenario: Deliver an admitted candidate
- **WHEN** applicable owner publication authorization exists
- **THEN** delivery checks the exact admitted source, APK, security and signing identity and verifies draft asset readback before publishing, without rebuilding or repeating functional/performance suites.

#### Scenario: Respect publication hold
- **WHEN** the owner has deferred publication
- **THEN** local preparation and validation do not push source or publish an update.
