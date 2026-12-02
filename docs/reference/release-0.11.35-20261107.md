# Android0.11.35 — build48

The owner authorized publishing the automatic read-recovery correction on
2026-11-07. This version follows the published0.11.34/code47 preview, retaining
the installed package and signing identity. Use the actual published0.11.34 APK
(SHA256511d310b11bb0b4ba20ac5b1fcb84474af20932518f75671d03eb85201d5d6bf)
and matching165ce578 instrumentation for signed-upgrade acceptance.

The APK includes capped automatic foreground reconnection, safe GET pooled-socket
recovery, certificate/hostname versus TLS/EOF classification, retained drafts and
no command transport replay (ADR069). It also includes the existing unshipped
question voice-review correction, header chat rename and Desktop status/launch
controls. The portable C# backend/Windows Bridge source checkpoint accompanies
the client. Publishing this APK does not replace/restart the running backend,
change phone pairing, install a service or alter any external hosting.

Acceptance for the exact frozen release includes Node/spec, C#/Bridge and Android
JVM/lint checks; current security/APK inspection; full native signed upgrade,
lazy-history, project-create and pending-confirmation profiles; both controlled
performance measurements; and the aggregate feature-check. Preserve actual raw
measurements and distinguish emulator/synthetic evidence from physical-phone or
live Codex behavior. No release gate is waived and no production access, device
tests or private signing material is added to hosted GitHub Actions.

The release tag is v0.11.35-preview.1. Publish the inspected APK as
codex-mobile-0.11.35.apk with its SHA256 file; read back the uploaded bytes/digest
and tag target before reporting success. Private release logs and acceptance
receipts stay under .local/publication-0.11.35 and artifacts, outside Git.

The first full native run preserved a SessionBoundaryScenarioTest failure:
the original draft remained visible and no send handler was entered while the
IME moved the button. Its touch now waits for actual keyboard visibility and
closure before resolving the enabled control, without increasing its deadlines
or changing owner/draft/no-replay assertions. Rerun the release gates against
this test-source checkpoint; a successful retry alone is not the diagnosis.
