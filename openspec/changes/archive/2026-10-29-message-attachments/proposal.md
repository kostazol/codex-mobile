# Historical message attachments

## Why
The text-only source projection drops image/file parts and exposes Desktop's
generated file-description wrapper as user text. Previously sent attachments from
both clients need visible, source-linked cards and explicit inspection.

## What Changes
- Project the actual user request separately from verified generated file wrappers.
- Preserve image/file metadata in bounded history and ordered timeline messages.
- Add a narrow authenticated binary read for a source-proven message attachment.
- Render native image thumbnails, image preview and explicit file opening.
- Revalidate old saved projections once without discarding offline text or pairing.

## Impact
Additive API v1 fields/capability, source projection, BFF media read, Android message
rendering and private bounded media lifecycle. No Desktop or reference-project edits.
