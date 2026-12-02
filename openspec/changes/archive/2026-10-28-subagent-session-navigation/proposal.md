# Preserve native subagent sessions

## Why

Desktop exposes subagents belonging to a parent conversation and lets the user
inspect each agent's separate session. Mobile currently flattens that activity
into generic tool rows and provides no source-backed child-session navigation.

## What Changes

- Expose bounded, authenticated metadata for actual direct child agent sessions.
- Show source names and honest status with explicit loading/error/empty states.
- Open the selected child's existing history without starting or resuming work.
- Return to the parent with its draft and reading position preserved.

## Impact

Additive API capability and DTO, isolated Codex adapter, native navigation/state,
synthetic and read-only live verification, signed APK update. Existing Desktop,
web, proxy, VPN, device credentials and signing identity remain untouched.
