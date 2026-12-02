## 1. Implementation
- [x] Audit the original transcription route and PC account authentication.
- [x] Reproduce provider-dependent failure and capture/request lifecycle regressions.
- [x] Implement bounded AudioRecord capture, target-safe state and native controls.
- [x] Implement authenticated bounded transcription and explicit retry behavior.

## 2. Acceptance
- [x] Run backend/JVM/lint and strict specification checks.
- [x] Verify actual emulator capture and native UI through real BFF HTTP.
- [x] Verify a known spoken recording through the real transcription service.
- [x] Verify signed upgrade and document measured limits for the release APK.
