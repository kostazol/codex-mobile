# Host-bound device pairing

## Why
The user explicitly requested on 2026-10-29 that pairing authorize this PC BFF,
independently of the signed-in Codex account. Restarting with another native
account must not erase the phone's registration.

## What Changes
- Preserve device credentials, server identity and operation scopes on source changes.
- Track native source identity separately; invalidate pending reads and pause queued
  instructions without automatic replay or loss.
- Remove the account-mismatch startup prohibition and document state preservation.

## Impact
Affected capabilities: read-observation and remote-navigation. Auth storage remains schema 1 with an
optional sourceEpoch; API v1 keeps its legacy accountEpoch field as a stable host
namespace. Device authentication, expiry, refresh and explicit revocation remain.
