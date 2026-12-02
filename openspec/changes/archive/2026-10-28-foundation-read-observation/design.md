# Design

The accepted decisions are maintained in `docs/decisions.md`. The wire contract
lives in `contracts/`. Adapter evidence belongs in `docs/codex-audit.md`.

Acceptance requires a real Compose navigation path through pairing, list, newest
ten turns, older-page loading, background and recovery. Mock, real HTTP, live
Codex, emulator and physical phone results must be distinguished. Build success
alone cannot close the UI task. Deferred capabilities must be explicit.

Budgets: first recent page 10 rows; newest history 10 turns / 128 KiB; list 64 KiB;
no history request before selection; unchanged conditional response has no body;
at most one in-flight request per resource; automatic backoff stops after three
attempts; warm idle TTL 600 seconds; synthetic local HTTP p95 below 250 ms; emulator
cold launch target 3 seconds, opening/recovery target 2 seconds excluding network.
Report cold upstream cost separately; a missed target is a finding, not a reason
to loosen a test silently.
