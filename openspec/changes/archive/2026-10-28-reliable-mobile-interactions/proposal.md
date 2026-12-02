# Complete native Remote interaction paths

## Why

Phone acceptance found that owner send failures become permanently uncertain,
pending user questions are absent, dictation uses an unsuitable provider without
an actionable error, and the file picker cannot select several files at once.
The supplied original Remote screenshots also show a materially different chat
canvas, floating header and compact idle composer.

## What Changes

- Preserve actual owner command outcomes and safe operation replay semantics.
- Expose bounded pending questions and an explicit authenticated owner reply.
- Improve native dictation provider selection and error recovery without losing drafts.
- Allow multiple explicit document selections within existing attachment budgets.
- Match the supplied Remote conversation geometry and appearance more closely.
- Collapse activity into compact rows and load each selected command/output separately.

## Impact

Additive mobile contract and private state, native Android UI/state, audited owner
adapter, regression and live verification, signed APK update. Existing working
chats are observation-only during testing; only the authorized test chat may receive
test commands. Existing proxy, VPN, credentials and signing identity are preserved.
