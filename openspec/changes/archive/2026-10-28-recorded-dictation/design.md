# Recorded dictation

## Capture and interaction
Use foreground AudioRecord with mono PCM16 at 16 kHz, wrapped in WAV, rather than
requiring an OEM RecognitionService. Limit one recording to sixty seconds and
1,920,000 PCM bytes. Finish is accepted once. Cancel releases capture and drops
audio; backgrounding, changing account/chat or closing the owning question also
cancels and prevents late insertion. Recording feedback is actual duration/level,
not simulated partial recognition.
At the duration limit capture stops and waits for explicit Finish or Cancel;
reaching the limit never uploads audio automatically. A device must confirm
support for the requested capture format instead of relabeling another sample rate.

Finished audio stays only in bounded volatile memory while transcription is
pending or explicitly retryable. Retry reuses the same recording/operation ID;
Discard removes it. Process death does not persist microphone audio. Recognized
text becomes editable only in the captured target and is never sent automatically.
Capture acquisition remains serialized through resource release, including fast
Cancel-to-Microphone taps. If insertion would exceed the text limit, preserve both
the original draft and completed transcript. Shortening the draft and selecting
Insert transcript is local and does not upload audio again. Keep the screen awake
during active dictation even when the general keep-awake preference is off.

## Server boundary
Expose one authenticated transcription operation with a fixed audio format and
strict byte/duration limits. The existing reverse proxy's 3 MiB request ceiling
must not be raised: a maximal PCM recording plus base64/JSON fits it. Bound
concurrency, native response size, operation retention and request time. Keep
credentials on the PC; do not log or persist recordings/transcripts in diagnostics.
Validate account/device identity before dispatch and before returning text.

`POST /v1/dictation` accepts `{operationId, audioBase64, language?}` and returns
`{operationId, text}`. The recording has a canonical 44-byte WAV header, mono
PCM16 LE at 16 kHz, and lasts 250 ms through 60 seconds. Text is at most 16 KiB.
Receipts bind the operation to a payload hash for five minutes in bounded RAM.
Success is reused and concurrent duplicates coalesce. Failure permits an explicit
retry of the same bytes; no server retry or durable audio journal is introduced.
A BFF restart loses these temporary receipts and can cause retranscription, never
duplicate chat delivery because this operation cannot send a message.

Use an additive dictation capability while retaining the existing API v1 fields.
Old BFFs give an actionable upgrade requirement. No automatic fallback replays
audio through another provider. The UI uses a dedicated transcription timeout
without making history requests slower to fail.

## Verification
AOSP documents code 5 as ERROR_CLIENT, distinct from permission error 9. The phone
screenshot alone cannot identify which provider/client condition produced it.
Regression tests must cover duplicate Finish, missing provider, cancellation and
late responses. Native emulator AudioRecord checks must capture actual PCM bytes;
mock HTTP verifies routing and UI. A separate known spoken WAV must pass the real
transcription service. None of these is proof of physical-phone acoustic capture.
