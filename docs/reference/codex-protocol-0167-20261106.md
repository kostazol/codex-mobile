# Shared daemon0.167 compatibility audit

On2026-11-06 the existing user daemon answered initialize with0.167.0 while the
registered preview proxy/managed-account CLI remained0.166.0. The unchanged legacy
reference client independently reproduced `codex_version_unsupported`. No daemon,
Desktop, service or production BFF was restarted to diagnose it.

The [official App Server documentation](https://developers.openai.com/codex/app-server/)
states that generated TS/JSON schemas describe the exact exporting CLI version.
Both installed0.166.0 and0.167.0 binaries exported experimental JSON and TS into
a private audit directory using an empty isolated CODEX_HOME. No account/session
or model operation was performed. Generated material stays outside Git.

The470 JSON schema filenames contain43 changed files; most changes propagate a
shared union. TS has16 changed files,73 added/8 removed lines. Changes are:

- `UserInput.audio` and `ContentItem.input_audio` also allow a file reference;
  existing URL variants remain valid. Existing text/image/file writer fields
  and supported lossless queue editing are unchanged.
- Optional initialize `requiredHumanApproval` and the `humanCommand` approval
  kind. The bridge does not advertise the new capability or grant such requests.
  Its existing narrow MCP consent/unsupported-form boundary remains.
- A Guardian review request/response and outcome types, section-change event,
  optional sample cancellation override and nullable OTEL SSE logging policy.
  No new public route, RPC command allowlist or runtime feature is enabled.

Request/response shapes for used reads, messages, queues, goals and lifecycle
retain their previous fields. The C# shared-handshake allowlist now additionally
accepts exactly0.167.0. Managed account-reader/start executable pins are unchanged.
Six named regression cases retain0.165/0.166 support, admit0.167 and reject0.167.1,
0.167 prereleases and0.168. The existing unknown-version refusal remains.

The actual15-case RPC class passed. Only the own8792 release was replaced through
the CLI; source readiness, authenticated real thread/project catalogue reads and
Bridge status passed. The server identity and prior permanent phone keys survived;
the temporary test device was revoked. No launch/model command was sent. Current
proof `.local/protocol-0167-preview-live.json` records the release/host identity.
This is real read-only source evidence, distinct from mutation/model acceptance.
Production8787/8789, proxy/service/startup and phone binding remain untouched.
Reaudit the next unrecognized version before extending the pin.

The protected legacy8787 was subsequently inspected read-only: process health200
but private readiness503, source unavailable. An isolated copy of its RPC module
with only the same exact0.167 admission passed real initialize and thread/list,
without daemon start or session/model commands. The equivalent source correction
and six boundary controls are prepared in the old compatibility adapter so the
phone need not wait for complete C# migration. This does not deploy or restart
8787. That operational restart still requires explicit user approval; do not
confuse it with approval of a C# production cutover. Preserve the whole private
state and permanent keys, use authenticated graceful stop, snapshot offline and
read back readiness/state after any approved restart.

The user subsequently explicitly approved that old-server restart. It completed
with an offline snapshot and the same state/permanent credentials; new Node
PID64308 reports actual source readiness. Public HTTPS `/v1/session`, catalogue
and quota readback pass; the temporary test key was revoked. Proxy/service/startup
and phone binding were not changed. See `.local/legacy-0167-restart-result.json`
and `.local/legacy-0167-readback.json`. This is legacy compatibility maintenance,
not approval or completion of the separate C# production cutover.
