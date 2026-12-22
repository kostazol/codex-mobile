# Windows shared-mode acceptance for Desktop 26.1215.8310.0

On 22 December 2026 UTC, the installed Windows x64 Bridge
`0.11.117-preview.5` from source `22f5e0c1132f181809cde0571990fbff5161d65e`
passed send, FIFO queue consumption, Stop and archive with ChatGPT Desktop
`26.1215.8310.0` and managed App Server `0.179.0`. The running App Server
matched SHA-256
`a6820f2e507da17ca63f7d27b0ab1dae8481895f99f8f3192924c6c0fddd2213`
from the [official Windows x64 release assets](https://github.com/openai/codex/releases/expanded_assets/rust-v0.179.0).

The run used the installed Mobile API over public HTTPS, the verified shared
Desktop's read-only `read_thread` tool and direct App Server readback. The
projectless diagnostic chat was registered for Push suppression before the
first turn. All four inputs used GPT-6 Luna at low effort.

| Check | Installed result |
| --- | --- |
| Send | The initial Mobile message received an accepted receipt. App Server recorded one matching user input and one matching reply in the completed turn. Desktop returned that same turn ID. |
| FIFO queue consumption | Two distinct follow-ups waited in order while the original turn was active. Replaying the first acknowledged operation preserved both queue row IDs. Both follow-ups completed once in separate turns and in the original order. Desktop returned the same three completed turns. The Mobile and native queues were both empty. |
| Stop | A fourth Mobile input started a separate turn. The Mobile activity read identified that active turn before Stop. App Server and Desktop both reported the exact turn as interrupted and the Mobile queue remained empty. |
| Archive | The archive request returned HTTP 200 with a matching operation and thread acknowledgement. App Server confirmed archived membership and absence from the unarchived catalog. |
| Cleanup | The temporary Mobile credential was revoked and permanent pairing was preserved. The shared Desktop, App Server and Bridge identities matched the start of the run. |

Authenticated reads also confirmed project listing, composer and activity,
questions, the chat history and the transition from Priority to Recent after
queue completion. This record qualifies the installed Windows shared-mode
Mobile API and Desktop behavior exercised in the table.
