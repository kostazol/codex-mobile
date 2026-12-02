# Native image preview correction — 2026-11-07

The owner reported a PNG workspace link opening the generic file screen and
requested zoom gestures and four clockwise orientations. WorkspaceLinks emits
kind=file without an image MIME, and HistoricalMediaReader intentionally returns
application/octet-stream for those bytes. Android previously attempted image
decoding only for kind=image. The supplied screenshot matches that path.

The shared Android preview now recognizes PNG/JPEG/GIF/WebP signatures in already
loaded authenticated bytes, independently of filename and descriptor kind.
ImageDecoder retains eight MiB, source dimension/pixel bounds and a sampled
1024-pixel edge. Existing cache/read lifetimes and source authority remain intact.
Explicit exports use the detected image MIME and preserve original bytes. Text,
unsupported and corrupt files retain their existing file-open fallback.

Pinch zoom ranges from fit to eight times fit; dragging uses screen coordinates
and clamps to image bounds. Double tap toggles fit/zoom. The localized header
action rotates clockwise by 90 degrees and refits the entire image, including
odd orientations. New media starts fitted and unrotated. The same component serves
message images, generic file links and Viewed an image tool activity. Gestures
modify only volatile preview state, independently of drafts and source files.

## Verification checkpoint

382 JVM checks and Android lint, 14 focused Node checks and all 52 strict OpenSpec
items pass. The final native C# attachments and viewed-image profiles pass with:

- APK: a554adec29bcad587ff76ad14abf706871cd37a1f5b7c5515964c7636e6a1863
- Instrumentation: 691ef7c63b4fb63bba2041424b240eb736f650d55257045126ddfc3e39d7d549
- Feature source: acb509ecfd38b6daff8a0a00a2416d6b14ba66324f6879f1981b5a9b90b81a24

The generic PNG journey now uses the real MobileController, AuthorizedSession,
media coordinator and actual link/action touches with a controlled API. It
asserts the exact source item/opaque attachment read, octet-stream input, loaded
byte admission, native image rendering and image/png export MIME. Actual-window
pixel checks require visible Close, Rotate and external-open controls. Text and
invalid-PNG fallback and the independent draft are retained. The gesture journey
uses real pinch in/out, pan, double taps and four button touches; quadrant pixels
verify clockwise rendering. The separate authenticated C# HTTP journey retains
historical images/files, missing-file retry and actual external-reader behavior.
Viewed an image retains disclosure, thumbnail, preview and unavailable-file retry.
These are emulator/controlled-source checks, not physical-phone or original-app
fidelity claims. Security passed before building this exact candidate; this final
documentation update is separate from that source/APK checkpoint.

Reports: .local/image-preview-controller-android-final.log,
.local/image-preview-controller-native-final.log,
.local/image-preview-controller-viewed.log, artifacts/features-jvm.json,
artifacts/csharp-ui-attachments and artifacts/csharp-ui-viewed-image.

## Intermediate evidence retained

Before implementation both regressions failed: generic PNG never rendered and
Rotate was absent. Private red evidence is .local/image-preview-before-fix.txt.
An intermediate post-fix probe failed in minified APK b464903053c14bafd3ac8ed757a646d83c9beaf7ad3f1fe62d52835e74ff66cd.
Adding native descriptor/signature/exact-body assertions changed inferred keep
inputs for MessageMediaKt and MessageMediaUiState.getPreviewAttachment. The two
compiled target.jar inputs were byte-identical (40fbaf51f8151ec69acf35bf7c1f5ba273d0e888e5af5e481ddd0fdcf62c7cba),
while the minified binaries differed. The intermediate7d580ba4 candidate passed
twice, but its unrelated-controller/static-state fixture was superseded by the
normal controller/link journey above. The exact older minifier path was not
isolated; do not label it proven emulator flakiness or reuse that older binary.
No accepted assertion or five-second wait was weakened. Strong native boundary
assertions and bounded pre-teardown diagnostics remain in the final tests.
Artifact inspection uses decoded pixel values as well as inline rendering; inline
image presentation alone is not used to determine whether controls were drawn.

## Continuation and delivery boundary

This is local source work using the existing0.11.35/code48 test version, without
APK publication or phone installation. No production Server/Bridge, pairing,
ingress or external-service change was made. Delivery needs a fresh version and
the existing full exact-candidate release gates; scoped checks are not that gate.

    node scripts/mobile.mjs android-test
    node --test tests/feature-baseline.test.mjs tests/android-localization.test.mjs
    node node_modules/@fission-ai/openspec/bin/openspec.js validate image-preview-gestures --strict --no-interactive
    node scripts/mobile.mjs ui --csharp-server --attachments-only
    node scripts/mobile.mjs ui --csharp-server --viewed-image-only

If inherited NODE_EXTRA_CA_CERTS points to a missing file, remove only that invalid
variable from the test process environment; keep TLS verification enabled.
