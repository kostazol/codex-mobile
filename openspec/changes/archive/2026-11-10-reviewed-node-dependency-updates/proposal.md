# Review and update Node dependencies without changing supported behavior

## Why

R10 identified Ajv 8.17.1 and stream-json 1.9.1 advisory/version matches.
The reviewed production paths do not establish an exploit, but four exact
exceptions expire 2026-11-09. Public registry metadata confirms candidates
Ajv 8.20.0 and stream-json 3.8.0. The tokenizer's major update changes the Node
stream factory to an ESM parser.asStream API and requires behavioral admission.

## What changes

- Pin reviewed direct/transitive versions and remove their exact advisory entries.
- Preserve raw token projection, source order, rich pending claim bytes, Unicode,
  null-prototype filtering, malformed-frame failures and existing memory bounds.
- Characterize real production StatusFrames before replacement; retain all 460
  accepted feature/check objects and existing positive/negative adapter journeys.
- Validate complete Node/JVM/spec/security and exact native/upgrade evidence.

No Desktop restart, writer takeover, model prompt or publication is authorized
by this implementation change. Production rollout remains a separate gate.
