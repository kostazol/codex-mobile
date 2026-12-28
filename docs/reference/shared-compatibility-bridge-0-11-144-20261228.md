# Windows shared compatibility for Bridge 0.11.144

On 28 December 2026, the installed Windows x64 Bridge 0.11.144
from source `cba3962d04293767f61149416061a1334b4aeafe` connected to
ChatGPT Desktop 26.1218.6710.0 and managed App Server 0.180.0.
The [official App Server asset](https://github.com/openai/codex/releases/expanded_assets/rust-v0.180.0)
matched the running executable SHA-256
`1ced3037c27ab68bd7e53e7ef5801293fea743ec7474b6318d2788c8d0bbf9a2`.
The installed Setup matched the [0.11.144 release](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.144)
SHA-256 `63b3e577fbcf5ff7aaa140572bd433ada88b5707f019c4846255ccabd8e58111`.

The update retained Desktop, the shared launcher, managed App Server,
independent executors, permanent pairing and startup configuration.
The previous package and state backup remain available.

The installed release passed fresh authenticated HTTPS reads of projects,
activity, composer, history, questions and the queue. An owned, quiet
diagnostic chat appeared in priority while its initial turn ran. Two
follow-ups waited in order. Replaying the first acknowledged operation
preserved the queue, three exact turns completed once each in order, and
Desktop returned the same three turns. The final queue was empty.
The catalog moved the chat out of priority and changed its revision after
completion. App Server confirmed the archive and temporary access was
revoked while permanent pairing remained intact. All live turns used
GPT-6 Luna at low effort.

This Windows release changes the UI compatibility refresh and its host
catalog reader. The server and Android source are unchanged from 0.11.143.
The server binaries were rebuilt, so the fresh installed acceptance above
checks the current package. The [0.11.143 record](shared-compatibility-desktop-26-1218-6710-20261228.md)
retains the additional operation-specific evidence for the unchanged server
implementation, including the uncertain Computer Use response attribution.
The scope is the exact Windows shared combination.
