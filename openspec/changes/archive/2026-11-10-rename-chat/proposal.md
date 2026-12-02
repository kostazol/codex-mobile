# Rename a chat from its header menu

## Why
The current chat menu has no action for changing the chat title.

## What Changes
- Add a localized rename dialog and pencil menu icon.
- Add a source-bound authenticated name command and durable recovery.
- Retain the selected conversation, its draft and its project membership.

## Impact
- Affected spec is remote-navigation.
- API v1 adds the optional renameThreads capability and a name route.
