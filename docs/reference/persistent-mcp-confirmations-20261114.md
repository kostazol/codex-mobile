# Persistent MCP confirmations — 2026-11-14

The owner reported repeated Computer Use confirmations with only Allow once and
Decline and requested Allow always. The server projected a fixed pair of choices,
dropped persistence capabilities from private status observation, and always sent
null response metadata. Android already renders the complete server option list
and sends its exact selected string, so the compatible fix is server-only.

The native protocol was verified against the public
[Codex CLI 0.167.0 source](https://github.com/openai/codex/blob/rust-v0.167.0/codex-rs/core/src/mcp_tool_call.rs):
request metadata advertises session and/or always persistence; an accepted
response with `_meta.persist: "always"` selects the native persistent policy
amendment. No Desktop frontend bundles were inspected for this change.

Only the advertised always capability enables the new choice. Supported input is
the scalar always or one/two distinct recognized session/always values including
always. Malformed, duplicated, oversized and unknown values retain the existing
choices. Streaming preserves an invalid third array member so truncation cannot
turn an unsupported advertisement into a grant. Pending-request patches retain
the existing invalidation requirement. The opaque question ID binds the retained
capability; changed source, owner, turn or content still prevents stale dispatch.
Codex owns persistence and grant scope, with no separate mobile approval cache.

## Focused evidence

- Before the production edit, `NativePersistentConfirmationTests` reproduced
  seven failures from 25 cases: persistence was dropped and Allow always refused.
- The final focused suite passes 26 cases, including a framed IPC check of exact
  native metadata, snapshot privacy, malformed capabilities, stale request
  refusal and unchanged once/decline envelopes. No consent is sent as chat text.
- The existing NativeQuestionAnswerTests, NativeObservationTests,
  DesktopStatusProjectionTests and DesktopOwnerCommandsTests pass all 22 cases
  against the frozen synthetic comparison corpus. Accepted tests are unchanged.
- Strict local OpenSpec validation passes all 39 items.

Raw TRX evidence is under `.local/persistent-confirmation/{before,after-framed,compatibility}`.
These checks use synthetic native/owner peers, including actual framing. They do
not grant a real app permission or prove physical-phone behavior. The final impact
plan uses pre-task source `4617e20ba54147ac192f0d3dd5fb63f0c37df3df`; it selects
the shared source consumers and their native journeys, with no APK release or
performance diagnostic. Read the final source-bound result with
`node scripts/mobile.mjs validation status`.

No publication, production replacement, restart or startup change is performed
by this source task. Applicable owner authorization and a state-preserving plan
are required before activating the updated PC server.
