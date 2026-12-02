# Frozen legacy test oracle

`source/` holds the exact allowlisted files from the Git revision in
`contracts/legacy-reference.json`. The fixture supports compatibility tests in
checkouts without that Git commit. PC runtime and release packages use the C#
implementation.

Run `node scripts/legacy-reference.mjs --check-snapshot` at the repository root
to verify the manifest, original Git blob identities, and exact file bytes
without compiling. The manifest restricts the fixture to the same allowlist as
the Git loader. Keep the fixture bytes unchanged, including line endings.
