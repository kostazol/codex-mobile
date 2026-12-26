# Third-party notices and project credits

The [Codex Mobile Noncommercial License](LICENSE.md) applies to original Codex Mobile
contributions. Third-party components retain the terms provided by their
authors and distributors.

## Gradle Wrapper

The checked-in [Gradle Wrapper](https://docs.gradle.org/current/userguide/gradle_wrapper.html)
uses Apache License 2.0. The launch scripts
[`apps/android/gradlew`](apps/android/gradlew) and
[`apps/android/gradlew.bat`](apps/android/gradlew.bat) carry their original
copyright and license notices. The
[`gradle-wrapper.jar`](apps/android/gradle/wrapper/gradle-wrapper.jar)
contains the full Apache License 2.0 text in `META-INF/LICENSE`.
[Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0)

Codex Desktop, Codex App Server, build tools and dependencies follow the terms
of their own distributions.

## QR pairing

The Android scanner uses [ZXing Android Embedded](https://github.com/journeyapps/zxing-android-embedded)
and [ZXing Core](https://github.com/zxing/zxing) under the
[Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0).
The Windows dialog uses [QRCoder](https://github.com/codebude/QRCoder)
under the [MIT license](https://github.com/codebude/QRCoder/blob/master/LICENSE.txt).
Copyright © 2013-2025 Raffael Herrmann. Copyright © 2024-2025 Shane Krueger.
All rights reserved.

## Frozen compatibility reference

The [frozen test oracle](test-oracles/legacy-reference/README.md) keeps the
exact allowlisted source from the revision pinned in
[`contracts/legacy-reference.json`](contracts/legacy-reference.json).
Its bytes and existing notices are retained for compatibility testing.

## Project history and acknowledgements

Thanks to [0xcaff/codex-web](https://github.com/0xcaff/codex-web). The local
Codex WebUI based on that project was the starting point for Codex Mobile.
[Historical integration review](docs/reference/codex-web-local-integration-20261030.md)

Thanks to [OpenChamber](https://github.com/openchamber/openchamber) and its
contributors for the example of a convenient Android app, including compact
chat controls and expandable activity.
[Design reference](docs/remote-design-reference.md#openchamber)
