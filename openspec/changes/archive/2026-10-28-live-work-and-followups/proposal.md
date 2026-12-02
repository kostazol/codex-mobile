# Live work and reliable follow-ups

## Why
The phone hides the published current step and participant links. New messages
are sent immediately during active work. Historical question cards can reappear,
Skip only closes the form, and question answers have no dictation control.

## What Changes
- Show source-published progress and validated current-turn participants inline.
- Retain separate participant history navigation without acquiring an owner.
- Add a bounded durable mobile queue on the PC, with FIFO delivery while idle,
  explicit immediate sending, revision-protected edits and durable receipts.
- Show only provably pending questions, persist local Skip and support scoped
  answer dictation without automatic submission.

## Impact
Additive API v1 fields/routes, native Compose state/UI, regression and emulator
checks. The mobile queue is explicitly separate from the Desktop queue: audited
Desktop IPC replaces the whole queue without a compare-and-swap operation.
No changes to Desktop, reference repositories, proxy or VPN are required.
