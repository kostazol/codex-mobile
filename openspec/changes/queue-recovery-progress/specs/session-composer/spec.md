## ADDED Requirements

### Requirement: Queue recovery must progress during ordinary session activity
The verifier SHALL inspect newly appended history until it reaches the complete ordered identity boundary of its previous head. It SHALL match exact user-message identities and SHALL retain source, queue, byte, page and time checks. Mutable tool output alone SHALL NOT invalidate absence. Missing, reordered or incomplete boundaries SHALL remain unknown.

#### Scenario: Agent appends commands while an absent message is checked
- **WHEN** a complete history scan is followed by additional agent events
- **THEN** the verifier checks the new prefix and may confirm absence once the original ordered boundary is reached

#### Scenario: The message arrives in the newly appended prefix
- **WHEN** that prefix contains the original or recovery client identity
- **THEN** recovery is resolved as delivered without sending again

### Requirement: Read-only verification failures must not masquerade as lost delivery
A verification failure before dispatch SHALL return a known refusal understood by v0.11.21 and SHALL permit coalesced read-only retries without adding dispatch quarantine. Potentially dispatched writes SHALL remain nonreplayable until exact evidence resolves them.

#### Scenario: Send now cannot finish its preflight check
- **WHEN** source evidence is incomplete before the adapter send starts
- **THEN** no message is sent, Android clears its pending mutation without manual review, and a fresh read can unlock recovery

#### Scenario: The exact old command is retried after delivery is proved
- **WHEN** a source-scoped receipt resolves that command and the request payload matches its journal entry
- **THEN** the journal returns the current queue state without executing another claim or delivery
