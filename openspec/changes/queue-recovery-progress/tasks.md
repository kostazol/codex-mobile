## Implementation and evidence

- [x] Audit the reported session, durable queue/command state and server logs.
- [x] Reproduce growing-history and pre-dispatch failures with behavioral tests.
- [x] Inspect new history prefixes without matching message text or requiring idle.
- [x] Preserve uncertain-write quarantine only for potentially dispatched writes.
- [x] Settle exact old queue commands from source-scoped delivery receipts.
- [x] Verify the HTTP contract and existing Android controller compatibility.
- [x] Complete backend/native checks and read-only live-source verification.
- [x] Deploy the PC fix, verify permanent state and publish the focused change.
- [x] With explicit user approval, verify native Send now/lost-ack resolution and exact retry without a duplicate in the dedicated gpt-6-luna/low test chat.
