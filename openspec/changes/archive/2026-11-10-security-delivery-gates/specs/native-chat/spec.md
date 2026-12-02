## ADDED Requirements

### Requirement: Enforced security delivery evidence
Local full verification and CI SHALL require pinned secret, strict source-security
and public dependency-advisory checks before delivery. Evidence SHALL bind current
inputs, full reachable history, policy, rules and inspected APK. Missing evidence
SHALL fail; only exact, reasoned, expiring exceptions MAY authorize reviewed
matches. Raw credentials and private source SHALL remain local.

#### Scenario: A previously deleted credential or new unsafe operation exists
- **WHEN** a pinned real scanner finds an unreviewed secret in current input or
  reachable history, or a high-confidence unsafe product operation
- **THEN** delivery fails and public evidence contains only bounded locations,
  rule identifiers and counters, without matched credential or source values.

#### Scenario: Source coverage or finding classification is incomplete
- **WHEN** a source parser fails, a required product file is unscanned, or an
  unreviewed HIGH warning/error or unclassified error remains
- **THEN** delivery fails; lower-confidence findings remain in the sanitized
  audit list, without a broad path or severity exception.

#### Scenario: Dependency evidence is incomplete
- **WHEN** public package queries fail, paginate incompletely, include unreviewed
  private sources or omit either resolved Android runtime variant
- **THEN** verification fails instead of treating the missing evidence as zero.

#### Scenario: Build inputs or reviewed evidence change
- **WHEN** source, lock/configuration, policy, tool rules or Git history differ
  from a receipt, the receipt expires, or the inspected APK differs
- **THEN** APK delivery/publication verification refuses stale evidence, while
  the existing signed-upgrade and full functional gates remain required.
