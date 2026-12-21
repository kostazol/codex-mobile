# Windows shared-mode acceptance for App Server 0.179.0

On 21 December 2026 UTC, installed Bridge `0.11.117-preview.5` from source
`22f5e0c1132f181809cde0571990fbff5161d65e` passed the Windows x64 checks below
with ChatGPT Desktop `26.1215.5372.0` and managed App Server `0.179.0`. The
running App Server executable matched SHA-256
`a6820f2e507da17ca63f7d27b0ab1dae8481895f99f8f3192924c6c0fddd2213` from the
[official Windows x64 release assets](https://github.com/openai/codex/releases/expanded_assets/rust-v0.179.0).

| Check | Installed result |
| --- | --- |
| Bridge update | Setup retained both running Desktop processes, the shared launcher, the managed App Server, startup supervision and permanent pairing. Public HTTPS returned 200 for health, 401 for a session read without credentials and 404 for the internal readiness route. |
| Archive with two Desktop processes | Bridge `0.11.117-preview.4` returned `archive_state_unavailable` for two idle diagnostic chats. After the update, archive requests for both original chats returned HTTP 200. The native catalog confirmed archived membership and absence from the unarchived list. |
| Send, FIFO and reads | Desktop observed three distinct completed turns in order. Each queued message ran once, an acknowledged replay preserved the original two queue rows, and the final queue was empty. History, activity, composer, question reads and the priority catalog transition passed through authenticated HTTPS. |
| Questions and queue controls | The original turn stored one reply matching the exact question and answer. Send Now delivered the selected row to that turn and preserved its neighbor. Stop interrupted that same turn, which Desktop also observed. |
| Composer | Two inputs completed in the same chat and appeared in both clients. Native turn contexts confirmed GPT-6 Luna at low, followed by GPT-6.1 Terra at low. |
| Projects and historical files | All 32 projects loaded across two pages. Five Desktop-only assignments matched their expected projects in Recent and their project folders. An authenticated historical `/C:/…` download returned the expected 6,098,672 bytes and matched the original SHA-256. |
| Cleanup | The diagnostic chats were archived, temporary device access was revoked, and permanent pairing was preserved. |

Impact validation passed 1,601 C# tests, the selected Android API 35 emulator
scenarios with APK `0.11.117`, and the security stage. The
[Windows Bridge release](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.117-preview.5)
ships the shared archive correction.
