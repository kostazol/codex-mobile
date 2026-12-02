## ADDED Requirements

### Requirement: Protected bounded transcription
The BFF SHALL expose only an authenticated fixed-format transcription operation.
Audio bytes, duration, concurrency, response size and retention SHALL be bounded.
PC account credentials SHALL remain on the PC. Observation and transcription SHALL
not start a conversation turn, and audio SHALL not be retained in diagnostic files.

#### Scenario: Oversized or malformed recording
- **WHEN** a recording exceeds the fixed format/size/duration limits or authentication fails
- **THEN** it is rejected before calling the transcription provider.

#### Scenario: Same recording retries
- **WHEN** a device retries the same operation and audio during the retention window
- **THEN** the BFF coalesces an in-flight operation or returns its retained transcript;
  a different payload with the same ID is rejected.
