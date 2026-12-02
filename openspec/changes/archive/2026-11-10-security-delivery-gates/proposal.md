# Enforced local and CI security delivery checks

## Why

Review R06 found no enforced secret, source-security or dependency-advisory gate.
GitHub hosted features are currently unavailable or disabled on the private repo;
local verification must still prevent unchecked delivery without changing billing,
repository visibility, account scopes or the existing functional baseline.

## What changes

- Pin and verify Gitleaks, Opengrep and local security rules in user-space tools.
- Scan Git-visible current inputs and full reachable history without uploading
  source or recording raw matches. Keep only exact reviewed, expiring exceptions.
- Require strict source coverage, high-confidence finding review, fresh resolved
  Android runtime coordinates and all public npm lock entries in advisory checks.
- Bind build/publication evidence to current inputs, Git refs, policy, tool/rule
  versions, freshness and the actual inspected APK. Preserve partial diagnostics.
- Keep all established UI, wire, ownership, pairing and storage journeys intact.

## Scope limits

This adds local/CI enforcement, not hosted settings or branch protection. It does
not prove exploitability, whole-device security, external cloud-key restrictions
or original UI parity. R10 owns the separately reviewed dependency upgrades.
