# Android0.11.36 — build49

The owner authorized publication of the native image-viewer correction on
2026-11-07. This release follows the actual published0.11.35/code48 APK with
SHA2561b93829e963bf901018e018bfe15c68216d379000ea79a8d0e034ab6100c3e40.
Use that downloaded APK and instrumentation built from9582d8b for signed-upgrade
acceptance, preserving the existing package and retained signing key.

Generic file links with PNG/JPEG/GIF/WebP bytes now open in the shared native
image viewer, including application/octet-stream responses. Pinch in/out,
bounded pan, double-tap zoom/fit and four clockwise 90-degree orientations apply
to history images and Viewed an image. Rotation fits the entire image. Explicit
external opening uses the detected image MIME with the original file bytes.
Read authority, decoding/cache limits, source identity and independent drafts
retain their prior boundaries. See image-preview-20261107.md for implementation
and the preceding scoped candidate evidence.

Freeze the source/version before Node/C# aggregate, Android JVM/lint and current
security/APK checks. Require full signed-upgrade, lazy-history, project-create and
pending-confirmation profiles, both controlled performance modes and the final
feature-check for the same source and APK. Rerun affected native C# image scopes
against this release candidate as well. Never borrow the0.11.35 test-version
receipts, silently waive a failed check or replace the phone signing identity.

The release target is v0.11.36-preview.1 in the existing private repository,
with codex-mobile-0.11.36.apk and its SHA256 sidecar. Publish only after the local
aggregate passes. Read back the remote tag target, repository visibility and both
released assets, then compare the downloaded APK digest with the accepted binary.
Private logs and the authoritative publication-result.json stay under
.local/publication-0.11.36; test/signing/source caches and receipts are not assets.

This APK publication does not authorize production Server/Bridge replacement,
phone installation, pairing changes, ingress or external-service changes.
GitHub Actions status is separate from the mandatory local acceptance. The
previous0.11.35 CI failures remain recorded and must not be described as green.

The first full native run at7f469c7 passed both new image tests but failed the
existing MessageAttachmentsScenarioTest at line243: attachment-only thumbnails
returned HTTP429, "Wait one minute before retrying." Its pre-teardown diagnostic
recorded both media errors. The synthetic BFF retains its180 requests per60s
phone budget; question journeys plus the two newly inserted MainActivity image
fixtures shared that budget with the following independent attachment journey.
Keep the failed diagnostics privately under native-full-attempt1. The full runner
now uses its existing force-stop/one-window cohort boundary before attachments;
no server limit, UI assertion, delivery deadline or production behavior changes.
Repeat the complete gate against the new frozen source rather than treating a
passing retry alone as the explanation.