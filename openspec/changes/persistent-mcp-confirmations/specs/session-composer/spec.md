## ADDED Requirements

### Requirement: Explicit persistent MCP confirmations
Supported live empty-form MCP tool confirmations SHALL offer Allow always only
when the current request explicitly advertises the native always persistence
scope. The BFF SHALL forward an explicit selected persistent choice through the
current owner with accept, empty content and native persistence metadata. Codex
SHALL remain the authority for the stored policy and its scope; mobile SHALL NOT
implement an independent approval cache or send consent as chat text.

#### Scenario: Persistent approval is advertised
- **WHEN** a supported confirmation advertises always as a string or in a bounded
  array of distinct recognized session/always scopes
- **THEN** the existing native form offers Allow once, Allow always and Decline,
  and an explicit Allow always sends `_meta: {"persist":"always"}`.

#### Scenario: Persistent approval is absent or unsupported
- **WHEN** persistence is absent, malformed, duplicated, oversized or contains an
  unknown scope, or advertises only session approval
- **THEN** the form retains Allow once/Decline and rejects an unoffered Allow always.

#### Scenario: Persistent approval changes before submission
- **WHEN** the current source, owner, turn or request capability changes
- **THEN** the displayed confirmation is stale and no persistent response is dispatched.

#### Scenario: A one-time or decline choice is selected
- **WHEN** the user chooses Allow once or Decline, including on a persistent-capable form
- **THEN** the original nonpersistent response envelope and acknowledgement checks remain unchanged.
