# Proposal

## Why

An existing HTTPS origin already serves the web companion. Android should use the
same origin without replacing the web app or requiring another certificate.

## What Changes

- Provide an nginx server-level location for the mobile `/v1/` namespace.
- Preserve existing web routes, TLS and network access restrictions.
- Document explicit deployment, authenticated verification and rollback.

## Capabilities

### New Capabilities

- `shared-https`: Route mobile and web requests independently on one HTTPS origin.

### Modified Capabilities

None. The API contract and Android origin-only setting remain unchanged.

## Impact

An optional nginx configuration fragment and operations documentation. Deployment
changes only the explicitly selected existing virtual host. No new dependency,
APK change, passkey migration or Codex protocol change is needed.
