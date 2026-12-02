## Implementation
- [x] Reproduce the old sixty-second duration clamp before correction.
- [x] Capture until explicit finish/cancel or sixty seconds of measured near-silence.
- [x] Use owned private temporary audio and bounded, stable multipart transcription.
- [x] Preserve target, retry and Stop/Send intent with no partial insertion.
- [x] Add a visible automatic-stop notice and update contract/spec/reference docs.

## Verification
- [x] Pass JVM long-speech/silence/fragmentation/storage/retry/cancel checks and lint.
- [x] Pass backend/tooling checks and strict OpenSpec validation.
- [x] Verify synthetic long audio through authenticated BFF HTTP and the real provider without Desktop commands.
- [x] Pass native waveform/terminal-state and actual AudioRecord silence checks.
- [x] Pass signed upgrade from 0.11.14.
- [x] Publish the exact tested APK/checksum.
