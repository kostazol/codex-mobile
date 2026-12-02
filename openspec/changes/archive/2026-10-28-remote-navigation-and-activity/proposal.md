# Align native navigation and work visibility with Codex Remote

## Why

The first composer release exposed internal Default/Plan collaboration modes,
hid selected plugins behind an unlabeled icon, omitted real projects and discarded
reasoning summaries and tool activity. Permanent settings/refresh controls and a
tall idle editor also diverged from the already adapted PWA.

## What Changes

- Separate the full project/chat navigation from a compact recent-chat switcher.
- Move device settings into navigation and use a compact expanding composer.
- Remove the mode picker; new messages inherit the existing owner's mode while
  already persisted commands retain their original retry payload.
- Show searchable plugin choices and individually named selected references.
- Expose authenticated explicit project membership and bounded source-provided
  reasoning summaries/tool activity, without execution or read-mark side effects.

## Impact

Additive API v1 fields/routes, Kotlin state/presentation, mock/live verification,
signed APK update. The neighboring PWA and extracted reference APK stay read-only.
