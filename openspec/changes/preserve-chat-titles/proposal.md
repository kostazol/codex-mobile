# Preserve chat metadata during Desktop routing

## Why
Sending or refreshing a chat replaced its source title with `Chat` and its update
timestamp with zero in the BFF. Android persisted that invalid priority-list row.

## What Changes
- Reuse tracked metadata when discovering the existing Desktop coordinator.
- Initialize unseen chats from bounded source metadata, never a routing placeholder.
- Cover repeated send/queue refresh, priority output and source rename behavior.

## Impact
Remote navigation metadata and the Desktop BFF adapter only. No Android binary,
API schema, pairing, Desktop restart or UI navigation changes are required.
