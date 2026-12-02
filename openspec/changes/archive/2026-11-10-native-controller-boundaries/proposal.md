# Native feature ownership behind the existing controller facade

## Why

R07 found a controller owning nearly every feature, private state and cancellation
generation. Characterization also reproduced cross-host retry, late-revocation
and failed-pair-save errors. Incremental extraction must improve ownership while
preserving every established queue, history, attachment, question and goal action.

## What changes

- Extract Auth/Session and private persistence, then History, Queue, Attachments
  and Dictation into independently testable repositories/coordinators.
- Give each component its request/operation identity, cancellation and generation
  rules; do not use a new facade or capability flag to narrow supported behavior.
- Keep the current controller as a compatibility facade, then expose narrow UI
  action/state contracts and move platform construction to an application root.
- Inject execution dependencies and dispatchers; retain UDF/lifecycle-aware state
  collection, permanent pairing, unchanged private schema and signed upgrades.
- Preserve all named baseline tests and add behavior/serialized-bridge/native
  evidence for each extraction. Do not assume more StateFlows improve performance.

## Scope

This is the whole R07 finding, not only the first Auth/Session component. R08
release optimization, R09 localization and R10 dependency migration remain
separate changes. No Desktop/BFF replacement, upstream mutation or publication
is authorized by an implementation checkpoint alone.
