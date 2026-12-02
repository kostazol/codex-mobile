# Design

Read selected pending fields from ordinary Desktop's v11 snapshot. Retain request
identity, thread/turn, form kind, prompt, schema shape and human-facing metadata;
discard raw tool arguments, ambient workspace metadata and transcript bodies while
tokenizing. Changed request patches invalidate retained detail and require a new
snapshot. Only described empty object schemas with mcp_tool_call metadata become
confirmations. Verification, auth/URL and arbitrary field forms remain unsupported.

The wire contract remains QuestionPage/AnswerRequest, using opaque content/epoch/
owner-bound mcp-confirmation IDs and exact choices. Submission re-reads the source,
checks the turn/source/owner/content, invokes only follower MCP response v1 with
no persistence metadata, and confirms removal. Retain the existing journal for
replay/uncertain delivery; no send/steer or raw server-response endpoint is added.
The owner keeps its own safety/user-verification checks. Native confirmation
pushes use the existing request transition, not a second question-poll alert.

This is a backend compatibility hotfix for the installed native APK. Verify
failing regression, strict projection/scope/choice tests, synthetic IPC and HTTP
replay/revoke behavior, real read-only source diagnostics and actual native form
interaction. Do not approve the user's pending work request for testing.
