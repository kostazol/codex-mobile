# Connected queue with readable previews and complete image context

## Why
Mobile queue previews expose Desktop attachment wrappers, and mobile-created
images use Windows paths as thumbnail URLs. The user explicitly prefers a
connected Desktop-style queue over the original Android floating-pill layout.

## What Changes
- Join native queue rows to the composer and separate preview from actions.
- Project verified wrappers into formatted text and attachment names.
- Preserve display image bytes independently of model filesystem paths.
- Bound rich queue/claim storage while keeping the phone contract small.

## Impact
Session composer, attachment projection, native IPC claims and Android queue UI.
No Desktop restart/navigation, launcher change, renderer distribution or re-pair.
See docs/reference/connected-queue-20261030.md for source and acceptance boundaries.
