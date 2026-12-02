# Persistent MCP confirmations

The native form currently exposes only Allow once/Decline even when Codex offers
persistent approval. The owner requested the same Allow always choice as on PC.
Extend the narrow existing confirmation route without changing the Android API
or storing a separate mobile permission policy.

Only explicitly advertised persistent approval can add Allow always. Forward its
native metadata through the current owner handler, retaining fresh content,
source, turn, device and acknowledgement checks. This intentionally extends the
earlier one-time-only baseline; once and decline keep their original envelopes.
