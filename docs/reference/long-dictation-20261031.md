# Long recorded dictation — 2026-10-31

The user confirmed the apparent frozen waveform starts at about one minute and
explicitly requested no total-time auto-stop, only sixty seconds of full silence.
This is an accepted behavioral exception; no original silence timeout is claimed.

Original reference remains ChatGPT Android 1.2026.293 / 2629319. APKPure's observed
download page still lists this version on 2026-10-31. The four pinned signed APKs
were rechecked unchanged (`.local/long-waveform/silence-reference.json`). The
existing offline `rw81.g`/`r8w.b` amplitude-scale trace remains applicable; capture
timing is not confirmed by that renderer trace. No new original Remote runtime
evidence is available; physical microphone sensitivity remains unverified.

## Cause and behavior

The old AudioRecord loop stopped at sixty seconds or 1,920,000 PCM bytes. The
controller also clamped duration to sixty seconds; recorded and recording UI had
the same still strip/buttons. A failing controller check observed 60000 for a
65000ms measured update before the correction. Baseline renderer pixel checks
responded after 64 values and at 55 seconds, isolating the hidden capture cutoff.

The shared capture loop now reads until explicit finish/cancel or sixty seconds
of measured near-silence. Twenty-ms PCM windows qualify as near-silent only below
peak 128 and RMS at most 16 in PCM16 units. This conservative floor counts near
zero input; quiet speech and many ambient sounds reset it. It is not semantic
speech recognition and cannot promise stopping in noisy surroundings. Missing
reads never establish silence. The last silent minute is trimmed to a 250ms tail
for transcription. Capture duration still reflects the actual recorded interval.

Audio is streamed to app-private, non-backed-up cache. No new total duration/byte
cutoff is substituted. Disk/device/permission/lifecycle failures remain explicit
errors/cancellations, not completed recordings. Completion and cancellation clean
up files; process startup removes only owned crash remnants.

The BFF endpoint, authentication, per-call bounds and transcription routing do not
change. Android balances long audio into canonical WAV parts no longer than sixty
seconds and at least 250ms, without omitting or duplicating PCM at boundaries.
One part is loaded/uploaded at a time. IDs are stable, successful text is retained
for explicit retry and no partial transcript is inserted/sent. Existing draft
capacity still applies; combined text has an additional 256KiB resource bound.
Segment boundaries can affect transcription of a word spanning a boundary; this
is a known difference from uploading an unlimited single recording. The server
does not advertise an audited unlimited-file transcription operation.

## Evidence

Verification and published APK receipt are recorded in `docs/handoff.md`. Synthetic
PCM/level checks, real emulator AudioRecord, real BFF/provider transcription and
physical-phone acoustics are separate evidence layers. None establishes original
Android equivalence or physical-phone acceptance by itself.
