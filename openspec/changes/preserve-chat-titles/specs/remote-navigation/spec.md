## ADDED Requirements

### Requirement: Stable source chat metadata
The BFF SHALL preserve source chat titles and update timestamps during subscription,
send and queue/activity refresh. An unseen chat SHALL use a bounded source metadata
read before subscription. Routing placeholders SHALL NOT overwrite known metadata.

#### Scenario: Send while viewing a named chat
- **WHEN** a user sends repeatedly and the active priority list refreshes
- **THEN** the chat retains its source title and update timestamp, and the client
  does not replace its cached title with a routing placeholder.

#### Scenario: Open an unlisted chat
- **WHEN** coordinator discovery starts for a chat not yet in the observed set
- **THEN** it obtains source metadata without resuming or writing the chat and
  preserves a concurrent catalog registration if one arrives during that read.
