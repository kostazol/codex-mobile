# Permanent device pairing

## Why
The user requires one pairing for the lifetime of the phone credential and BFF
state. A thirty-day lifetime, refresh-token rotation with an in-memory receipt,
and Android clearing credentials on generic HTTP 401 violate that requirement.

## What Changes
- Keep a stable, non-expiring random device credential, hashed on the PC.
- Continue short-lived access tokens, one-use enrollment and explicit revocation.
- Preserve Android credentials/drafts through failed refresh and generic 401.
- Migrate existing non-revoked records without changing their identity or key.

## Impact
API v1 stays compatible. Server deployment precedes the APK update. Already
deleted credentials cannot be reconstructed. No Desktop or proxy changes.
