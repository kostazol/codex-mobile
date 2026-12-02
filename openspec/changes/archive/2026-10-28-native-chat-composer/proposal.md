# Proposal

## Why

The initial observation screen looks unlike the familiar web conversation and lacks
the controls needed to continue work from a phone. The next increment should make
the native conversation familiar while connecting its composer to real supported
Codex capabilities and preserving the installed application's private state.

## What Changes

- Native dark-first chat layout with light/system themes, readable message roles,
  Markdown/code formatting, compact navigation and a rounded composer.
- Persist appearance and per-chat drafts across upgrades and process recreation.
- Add explicit dictation, file selection/upload and model/mode/plugin choices,
  backed by advertised capabilities and the actual catalog.
- Add authenticated, idempotent commands through the existing Desktop owner where
  available; observation must retain its existing read-only ownership semantics.
- Build an update signed with the existing key and verify actual Android screens.

## Capabilities

### New Capabilities

- `native-chat`: Familiar native conversation presentation, appearance and composer.
- `session-composer`: Authenticated supported session commands and composer inputs.

### Modified Capabilities

None. Read observation remains bounded and does not acquire execution ownership.

## Impact

Android Compose, state/persistence, API DTOs, BFF capability discovery and the
version-isolated adapter. Existing devices and API v1 readers remain compatible.
Reference frontend bundles are never imported or distributed in the APK.
