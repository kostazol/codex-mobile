# Branch from a conversation message

## Why
Desktop offers a new chat branching from an earlier assistant response. Mobile
currently only copies message text, so the user cannot continue from that point
with the preceding conversation context.

## What Changes
- Offer a native message action for source-supported branch points.
- Add a narrow authenticated, idempotent branch operation using the audited native
  fork boundary; preserve earlier context and omit later conversation turns.
- Open the resulting chat while preserving the source draft and reading position.
- Preserve an uncertain creation result without automatically creating another chat.

## Impact
Native message actions, saved operation state, mobile contracts, the BFF command
boundary and regression/emulator verification. Observation stays read-only. The
feature does not copy Desktop UI or modify source-session history or project files.
