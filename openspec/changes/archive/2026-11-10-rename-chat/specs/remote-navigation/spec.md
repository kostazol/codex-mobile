## ADDED Requirements

### Requirement: Rename the current chat
Android SHALL offer a localized Rename chat action in the current chat header
menu with an aligned pencil icon. Saving SHALL update the source name and cached
chat titles while preserving conversation identity, project and message draft.
The authenticated BFF SHALL bind the mutation and durable receipt to the captured
account. Repeated checks SHALL retain the same operation identity.

#### Scenario: Save and reopen a renamed chat
- **WHEN** the user saves a valid name and reopens the chat
- **THEN** its header and chat list show the saved name with the same chat ID.

#### Scenario: Cancel or enter an empty name
- **WHEN** the user cancels the editor or enters an empty name
- **THEN** the original title remains and no rename command is sent.

#### Scenario: Recover a lost acknowledgement
- **WHEN** a rename outcome is uncertain after transport loss or recreation
- **THEN** the same saved request is checked and an exact source name match
  confirms it without repeating the native mutation.
