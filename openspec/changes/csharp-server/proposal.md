# One portable C# server

The user requests complete server migration to C# with a portable core, Windows
tray host, direct headless hosting and future Linux service support. Preserve
the versioned API, all accepted features and durable state. TypeScript remains
the compatibility reference and tooling during migration, not a backend sidecar.

The user's explicit2026-11-06 clarification (ADR067) scopes C# to the PC BFF and
Windows Bridge. The existing Cloudflare Worker stays on its current code, with
the same D1, Firebase, origin and tariffs. No VM/service/IP/hosting move is part
of this change. Preserve and verify the C# PC client's existing push integration.

Develop candidate 8790 independently. Keep production 8787, tray 8789, proxy,
bindings and installed stopped service unchanged until explicit cutover approval.
Read ADR 065 and docs/csharp-server-migration.md for ownership and parity gates.
