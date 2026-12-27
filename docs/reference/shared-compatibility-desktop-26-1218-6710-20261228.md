# Windows shared-mode acceptance for ChatGPT Desktop 26.1218.6710.0

On 28 December 2026 local time, Windows x64 Bridge [0.11.143](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.143)
from source `d28b31b5016d88cdf997d995f0eb76ca9a2c2a6f` worked with ChatGPT
Desktop `26.1218.6710.0` and the shared managed App Server `0.180.0`.
The running executable matched the [official Windows x64 asset](https://github.com/openai/codex/releases/expanded_assets/rust-v0.180.0)
with SHA-256 `1ced3037c27ab68bd7e53e7ef5801293fea743ec7474b6318d2788c8d0bbf9a2`.
The registered app, running Desktop, launcher, proxy, daemon and installed
Bridge agreed on the shared connection. The separate CLI bundled with
Desktop reported `0.180.0-alpha.5.1` and Primary Runtime reported
`26.1130.10127`. Neither supplied the shared executor.

## Installed checks

The checks used authenticated public HTTPS, native App Server reads and
Desktop app tools. The FIFO and older-history results came from the
installation checks on this same package, Desktop and daemon. Fresh
checks covered the other operations. Each diagnostic chat was created
empty and registered for notification suppression before its first turn.

| Operation | Observed result |
| --- | --- |
| Send and queue | Two follow-ups waited behind a running turn. Retrying the first acknowledged operation preserved both row IDs. The three inputs and replies occurred once each in order. Desktop saw the same three completed turns. The final queue was empty. |
| Catalog and history | The running chat appeared in priority without a duplicate in recent chats. On completion the catalog ETag changed and the chat left priority. History older than seven days opened on page four. Search and lookup succeeded. |
| Projects | Five Desktop chats matched their project IDs and labels in the recent list and in three folders. Three depended on Desktop membership because both saved and native assignments were absent. |
| Historical file | The API resolved an existing Windows workspace link. Metadata and downloaded content matched the source file of 6,098,672 bytes, SHA-256 `041280170f1a9d9f14d3f12710dc33157bbad81ac6277f4605b36681159c6f12`. |
| Model selection | One conversation completed a Luna turn and then a Terra turn at low effort. The native contexts matched both selections. Desktop saw both exact turns, each with one input and reply. Idle question and queue reads were empty. |
| Asynchronous question | The first diagnostic finished before an answer could be delivered. A separate bounded turn stayed active. The chosen answer appeared once under the original question ID in that turn. |
| Send Now and Stop | Only the selected row reached the running turn. Its neighbor kept its ID until explicitly removed. App Server and Desktop observed the same turn interrupted after Stop. |
| Computer Use | An isolated Edge window prompted for access. Mobile exposed the application and all three choices. After Mobile sent Decline, the exact native request closed. The receipt remained `uncertain` as described below. |
| Cleanup | Diagnostic chats were archived with native membership readback. Temporary device access was revoked. Existing pairing and running owners were preserved. |

The first Computer Use assertion expected an attributed acknowledgement.
The [shared request contract](../desktop-compatibility.md#shared-app-server-request-and-command-limits)
allows Desktop to answer concurrently. The saved event establishes
closure only. Readback confirmed the original request ID, archive and
temporary credential removal without repeating the response. The client
that resolved the prompt and the winning choice remain unverified.

## Android boundary

The navigation, attachment, project and history regression run used the
Android emulator and isolated fixtures. Its signed Android 0.11.141
(153) APK matched the released bytes, SHA-256
`d819812a20162a3abae41d32e53f3033af60f43486e762f79e4798689aa57da5`.
The installed checks above exercised the Mobile API. Physical phone
operation, other Desktop versions and other host modes are outside this record.
