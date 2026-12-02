# Recording until explicit finish or continuous silence

## Why
The native sixty-second capture cutoff leaves a still waveform with the same
recording controls. The user confirmed this is the apparent freeze and requested
automatic stopping only after sixty seconds of full silence, while speech continues.

## What Changes
- Replace the total-duration cutoff with a conservative measured-PCM silence timer.
- Stream foreground capture into private temporary storage, with explicit cleanup.
- Transcribe bounded parts via the existing authenticated endpoint; insert one
  complete transcript and retain successful parts for explicit retry.
- Show a terminal-state notice after silence stop. Keep Stop/Send/Cancel semantics.

## Impact
Native capture/controller/rendering, local resources, regression checks and docs.
No BFF protocol/deployment change, Desktop restart, pairing or push change.
