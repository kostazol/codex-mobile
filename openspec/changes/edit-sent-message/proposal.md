# Edit a sent message in its chat

## Why

An idle chat can rerun a corrected prompt from a native turn boundary. Mobile
needs a way to correct a previously sent prompt while keeping the preceding
conversation and the same chat.

## What Changes

- Offer an edit action on a supported initiating user message.
- Preview the number of later turns and require confirmation before reverting.
- Resubmit the corrected prompt in the same chat and retain it locally if the
  operation needs review or manual recovery.
