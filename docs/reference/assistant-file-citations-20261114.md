# Assistant output file citations

The owner reported an Excel output displayed as literal
`:codex-file-citation{path="..." artifact_kind="workbook" purpose="output"}`
syntax in Android, with no file action. A bounded read of the supplied session
confirmed the assistant directive, and the referenced workbook still existed.
No private transcript, source path or workbook content is included here.

The PC projection previously discovered only Markdown file destinations.
It therefore emitted no attachment for the directive, and Android correctly
left the unrecognized text without a native file action.

The correction belongs to the C# history projection. Supported assistant output
citations become filename Markdown links plus matching source attachment
descriptors. The current APK already understands that contract and offers
preview, path copy and Download with actual-size confirmation and the Android
document picker. No APK version change or API route is required.

Literal source paths are encoded for Markdown destinations so spaces, Unicode,
percent signs and URI punctuation retain their identity. The exact source item,
session workspace, protected-path exclusions, authentication and final stable
file checks remain the authority for metadata and downloaded bytes. Ordinary
user text, code examples and malformed directives remain literal. Revisions
already include projected text and attachment descriptors, so a fresh read
invalidates older cached responses.

## Verification boundary

Before the implementation changed, the new C# suite executed 14 cases:
four failed and ten passed. The failures established absent citation attachment
metadata in projection, history and HTTP, plus an unrelated Markdown destination
incorrectly inferred from punctuation inside a literal citation path. The
original baseline TRX is retained privately under `artifacts/citation-before`.

The final focused citation and existing attachment HTTP suites passed all
30 cases with no skipped tests. Their original TRX is retained privately under
`artifacts/citation-reviewed`. The cases include literal URI suffixes, code
fences, malformed multiline directives, adjacent Markdown, the descriptor cap,
missing files, exact authenticated bytes and stale-item refusal.

Focused regression and final impact results are recorded with the source
change and immutable local validation receipts. The C# regression exercises
projection and real authenticated HTTP against synthetic files. The selected
existing Android download journey verifies native actions, cancellation,
the system destination picker and exact saved bytes with a synthetic provider.
These checks do not establish physical-phone or installed production behavior.

The owner subsequently authorized this PC server installation and standing
automatic activation of completed compatible server fixes. APK/source publication
and external hosting remain separately scoped. Private source-bound package,
activation, backup and installed file-download readback records for this correction
belong under `.local/citation-server-update`; the installed production descriptor
identifies the actual current package.
