## ADDED Requirements

### Requirement: One portable C# server implementation
The migrated server SHALL implement all current BFF behavior in C# with separate
contracts, application core, infrastructure and HTTP hosting. The Windows app
SHALL supervise the same executable used by direct console hosting and future
Linux service management. Core SHALL NOT depend on Windows UI, ASP.NET, Node or
an OS service manager. Node MAY remain repository tooling and a migration
comparison reference, but SHALL NOT implement migrated production business logic.

#### Scenario: A platform host changes
- **WHEN** the server runs directly or under a supported platform host
- **THEN** authorization, queue and receipt behavior use the same core and private-state implementation without an alternative platform-specific backend.

#### Scenario: Retired PC sources are removed after the approved cutover
- **WHEN** the owner requests cleanup of the old PC implementation
- **THEN** normal startup and administration use C# and the retired TypeScript BFF is absent from the working source tree
- **AND** existing compatibility checks reproduce an integrity-checked exact Git reference in ignored test directories without unpinned downloads or production state access.

#### Scenario: Existing state is migrated
- **WHEN** a verified candidate opens an explicitly approved copy of existing state
- **THEN** it retains host identity, permanent device refresh keys, queue positions, uncertain operation identities and retained files
- **AND** source account changes do not revoke device pairing.

### Requirement: C# migration has explicit parity and isolation gates
The migration SHALL inventory every legacy HTTP route and accepted feature. Build,
liveness and authentication tests alone SHALL NOT establish replacement readiness.
Unverified routes/features, pending durable-state bridges, incomplete native
acceptance or missing security evidence SHALL block final cutover. Preview SHALL
use independent process, port and private state, keeping existing deployments
unchanged until explicit final user approval.

#### Scenario: Only the foundation has passed
- **WHEN** C# build and synthetic authorization/transport tests pass while native features remain unported
- **THEN** private readiness reports migration incomplete and cutover-check fails
- **AND** current production and tray servers continue serving their existing bindings.

#### Scenario: An uncertain command loses its transport
- **WHEN** a dispatched command loses confirmation and native RPC reconnects
- **THEN** the command remains uncertain and is not automatically resent.

#### Scenario: C# dependency advisory lookup fails
- **WHEN** locked restore or the public NuGet vulnerability lookup is incomplete
- **THEN** security cannot publish clean C# dependency evidence or authorize APK delivery.
