# Entire bottom composer and queue correction

## Why
The current compact editor hides model and reasoning selection, queue actions
occupy bulky cards, and a failed plugin load removes otherwise available models.
The user confirms the whole bottom block as the original-app reference and asks
for an implemented, tested and published APK using the latest APKPure reference.

## What Changes
- Require the user-selected APKPure page and binary URL for upstream updates.
- Restore discoverable model and effort selection across editor/queue states.
- Separate model availability from plugin lookup failures without losing drafts.
- Prototype the native editor and compact queue interactions from observed and
  source-backed original evidence, recording missing runtime evidence explicitly.
- Preserve rich queued payloads, reliable actions and existing delivery guards.
- Verify signed upgrade, native interaction, keyboard geometry and live settings
  where possible; publish the resulting APK with evidence-bounded limitations.

## Impact
Android composer/queue presentation and state, additive BFF composer availability,
tests, reference documentation and release artifacts. No Desktop modification or
navigation; native shared-queue gate changes require new live proof.
