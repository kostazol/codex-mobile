# Observe completion from the current native engine

## Why
The deployed PC observer requires a Desktop IPC owner. Actual codex-tui 0.167.0
project sessions have no such owner, so their completions never reach the outbox.
Manual notification tests bypass this missing event-creation path.

## What Changes
- Independently poll the existing read-only native newest-turn summary and runtime APIs.
- Retain Desktop MCP input events and the Desktop fallback for unsupported native status.
- Preserve bounded tracking, startup/reconnect baselines, epoch guards, queue drain and stable event deduplication.
- Freshly verify idle after the queue read and inside outbox admission.
- Admit new recent sessions after the 32-entry budget fills with idle/unknown sessions.

## Delivery
The owner asked to fix this after a read-only diagnosis. The existing explicit
publication hold remains: no APK publication, production restart/replacement or
external relay change occurs in this local task.
