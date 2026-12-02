# Recorded dictation independent of the phone recognition service

## Why
The physical phone reports Android recognizer client error 5 even though microphone
permission is granted. Previous emulator tests substituted recognition callbacks;
they did not test recording or acoustic transcription. Rewording that error does
not provide working dictation.

## What Changes
- Capture bounded microphone audio directly with Android AudioRecord.
- Transcribe an explicitly finished recording through the authenticated BFF using
  the audited PC-side Codex account path, with no OpenAI credentials on Android.
- Provide recording, transcription, cancellation and explicit retry states for
  both the main draft and question answers; never send recognized text automatically.
- Validate real audio capture separately from real transcription and synthetic UI.

## Impact
Native audio/input state, bounded mobile audio contract, PC-side transcription,
focused regression tests and signed upgrade. Existing conversation execution and
the pending branch-from-message work remain separate.
