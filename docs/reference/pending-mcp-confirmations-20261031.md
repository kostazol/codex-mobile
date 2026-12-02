# Pending MCP input — 2026-10-31

The user's phone showed Needs attention/Waiting for input after an input push but
no answer form. A read-only observation found one live coordinator request and
zero persisted async questions. The request method was
mcpServer/elicitation/request, mode form, empty requestedSchema.properties and
one app display parameter. The pending request later disappeared independently;
no response was sent to the work chat during diagnosis or deployment.

Source: installed Windows Desktop 26.1027.3384.0, inspected privately without
changing/restarting/navigating it. Current original main assets:

| File | SHA-256 |
| --- | --- |
| early-bootstrap.js | 95314a94cb594f682bdb7b1f52eead05413645f6cf1419b733b4e3c54df14947 |
| early-bootstrap-339-096ec1020e8592e0.js | 25c8371f76e580829e8f387446901c5f09227fc645a0bce6efbfaaee2946ebc8 |
| early-bootstrap-491-e75c34fa1b2c0832.js | db3fd1590ec3d3c621a85c2cf925785ea6d99df8bc4eaec8bc4b1e974758a8ab |

The version map specifies thread-follower-submit-mcp-server-elicitation-response
v1. The follower handler passes conversationId/requestId/response to
replyWithMcpServerElicitationResponse and acknowledges ok. Its kc implementation
finds the exact live request, rejects a wrong method, prevents ordinary acceptance
of userVerification, retains isMcpServerElicitationApprovalSafe, dispatches the
response and removes/applies that request. The mcp_tool_call literal comes from
the original bL decoder. No upstream renderer/code/assets enter the shipped app.

The old observer retained only request counts, while question discovery scanned
agent-message questions. The fix retains selected request identity/form/display
fields while streaming and maps supported described empty forms to the existing
QuestionPage. Blocking live confirmations precede transcript discovery, so a
missing persisted turn or large history cannot disable the form. Other async
questions remain available after the blocking confirmation resolves.

IDs bind source epoch, coordinator, chat and selected request content. Exact
choice matching rejects free text and remembered approval. Before dispatch the
BFF obtains a fresh canonical snapshot and rechecks device/source authorization.
Only the audited owner MCP handler receives accept/decline, empty/null content
and null persistence metadata. Acknowledgement plus a fresh absent-request check
confirms resolution; uncertain results retain the original journal operation.
The original coordinator has no atomic compare-and-set: a concurrent native
answer between the final read and dispatch remains a narrow original race, not
proof of a unique applied choice. Never bypass owner guards with raw RPC replies.

Private evidence under .local/input-attention:

- pending-shape.json records the actual request schema without raw arguments.
- baseline-valid-before.log reproduces the valid mcp_tool_call case against the
  released 99c5696 adapter (zero forms, expected one). The earliest draft fixture
  had an unaudited metadata literal; the corrected isolated baseline is the
  authoritative reproduction. no-persisted-turn-before.log independently records
  the disabled-form regression before live-input priority was corrected.
- verify-live-priority-final.log passes 318 backend/tooling checks and 26 strict
  OpenSpec items. Tests include real synthetic IPC + authenticated HTTP, one-time
  replay, source/owner/content/turn changes, unknown forms, projection privacy,
  prototype field presence, revocation during validation and push deduplication.
- native-final.log and artifacts/ui-pending-confirmation/result.json pass the
  actual production native form over synthetic BFF HTTP: offered choices, exact
  response, preserved draft, no ordinary consent message and activity recreation.
  The first UI assertion confused the empty field's placeholder with input;
  native-placeholder-assertion preserves it. The corrected EditableText check and
  inspected native screenshot passed.

This is a server-only compatible fix. The production APK is byte-identical to
released 0.11.18:
1618581b4987741672f9a7dc0abae7d3aa8aa07fb11280c16c905f93e45bb8bf.
No physical-phone or upstream pixel-equivalence verdict is implied by emulator
evidence. Generic command/file/permission approvals, auth/URL, verification and
field-bearing forms are not implemented by this narrow empty-form compatibility
path. A real permission was not granted as an acceptance experiment.
The compatibility path does not synthesize historical MCP question cards. The
existing dialog Close keeps its answer entry available; existing local Skip can
hide it without a history-card reopening path. That MCP-specific reopening UI is
a separate native improvement, not a claim made by this server-only hotfix.
