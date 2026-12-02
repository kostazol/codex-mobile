## ADDED Requirements

### Requirement: Independent execution and delivery evidence
Validation SHALL bind each execution to its actual inputs and preserve original
raw reports before collection. Delivery and collector-only changes SHALL NOT
invalidate unrelated C#, JVM, native or compilation results. Fresh final security
SHALL be independent of compilation and functional execution identity.

#### Scenario: Repair the collector after a successful child
- **WHEN** the child succeeded and its raw files are intact but collection failed
- **THEN** a repaired collector rereads the original execution without rerunning the child and preserves its producer and raw hashes.

#### Scenario: Renew security over unchanged APK and tests
- **WHEN** only security freshness or reachable history changes
- **THEN** security runs separately and unchanged compiled bytes and functional executions remain reusable.

#### Scenario: Reject incomplete native and unit evidence
- **WHEN** reports are stale, truncated, missing, skipped, altered or bind different app/test bytes
- **THEN** admission fails, and old or failed execution is never promoted into current successful proof.

### Requirement: Measure the complete publication request
Publication timing SHALL start from the recorded owner request and end after all
requested targets pass readback, separately reporting publish command duration.

#### Scenario: APK is ready before the requested server
- **WHEN** an APK and server update were requested but only the APK was read back
- **THEN** the request remains pending until activation and server endpoint evidence pass.

#### Scenario: Original request time is unavailable
- **WHEN** the clock was first created at delivery preparation
- **THEN** the report marks that fallback and does not claim total owner waiting time.
