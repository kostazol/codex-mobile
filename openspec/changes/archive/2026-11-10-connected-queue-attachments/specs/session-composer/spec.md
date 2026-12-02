## ADDED Requirements

### Requirement: Connected queue and readable attachment previews
The client SHALL show waiting rows in one connected container joined to the editor,
as the user's explicit exception to the original Android floating-pill design.
Message preview SHALL format authored text and show safe attachment names without
exposing proven Desktop transport wrappers. The native source payload SHALL remain
unchanged. Image context SHALL retain both renderable display bytes and its model
path, with bounded admission and durable claim storage.

#### Scenario: Review an image-bearing waiting message
- **WHEN** the user opens a message queued with images from Mobile or Desktop
- **THEN** the preview shows authored text and attachment names; the action menu
  remains reachable without scrolling through the transport wrapper.

#### Scenario: Deliver a Mobile image through the ordinary Desktop
- **WHEN** Mobile uploads an image/file and explicitly sends the queued message now
- **THEN** the native host retains renderable image bytes and the model receives
  those attachments without restarting Desktop or switching its selected chat.

#### Scenario: Unproven wrapper-like content
- **WHEN** user-authored text resembles a transport wrapper without matching native
  attachment evidence and approved managed paths
- **THEN** presentation preserves that text and does not authorize a file read.

#### Scenario: Rich queue exceeds its bound
- **WHEN** admitting the complete image context would exceed the private queue budget
- **THEN** admission fails before changing the queue, rather than dropping image bytes.
