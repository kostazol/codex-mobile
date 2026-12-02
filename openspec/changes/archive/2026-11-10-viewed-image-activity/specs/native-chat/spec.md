## ADDED Requirements

### Requirement: Source viewed-image activity
Native imageView items SHALL remain activity in source order, with a compact
disclosure, an on-demand thumbnail below it and explicit native preview. They
SHALL NOT invent chat messages or expose raw paths. Unavailable images SHALL
retain a readable row with honest failure/retry.

#### Scenario: Expand a viewed image
- **WHEN** the user expands its source activity row and taps the thumbnail
- **THEN** the exact authenticated item/attachment loads in native preview
  without changing the draft or chat.

#### Scenario: Image source is missing or unsupported
- **WHEN** the file cannot be read within supported storage or media bounds
- **THEN** the row stays visible with an honest failure and cannot expose
  another attachment, arbitrary path or remote URL.

### Requirement: Compatible viewed-image history refresh
The additive descriptor SHALL retain existing wire kinds and private media bounds.
Upgrading a lossy projection SHALL request a full refresh without discarding
saved text, pairing or drafts.

#### Scenario: Old cached revision
- **WHEN** an older APK saved a revision after ignoring the image field
- **THEN** the upgraded APK reads its full projection before trusting the revision.
