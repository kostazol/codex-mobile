# Shared queue and ordered conversation activity

## Why
The current mobile projection separates messages and work into different arrays,
then regroups them in the UI. It loses source chronology, participant labels and
the visible running command. The separate BFF queue also cannot represent or
control the user's existing Codex queue.

## What Changes
- Add bounded, cursor-backed per-turn timelines that preserve source event order.
- Render named subagent events and running tools in their source positions, with
  child navigation and on-demand command details.
- Use the audited native queue's per-item operations if the installed source and
  Desktop actually support the same queue. Preserve legacy pending operations
  during migration; never replace Desktop queue arrays.
- Add Send now for an existing queued item using its native identity.
- Independently enable Send now for an existing Mobile queue item, preserving its
  original operation identity, neighboring entries and pause state. Keep the native
  shared queue disabled until Desktop refresh and safe owner claiming are proven.
- Preserve existing pairing, drafts, dictation and the current Desktop screen.

## Impact
Native chat, observation and session composer contracts, BFF adapter, Kotlin UI and
tests. Source details and queue feature availability must be verified on the
installed version before activation. No reference-project or Desktop modifications.
