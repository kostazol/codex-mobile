# Question request and answer history

Question forms lose their structured fields during history projection, while
accepted replies expose their native XML/JSON transport wrapper as user text.
Preserve question identities/options in history, render tappable native cards and
readable replies, and keep authenticated exact-question submission unchanged.
Include old offline snapshots, batched Desktop replies, explicit Skip/reopen,
accepted-answer persistence lag, and bounded history/timeline payloads.

Original reference remains ChatGPT 1.2026.293. Static parser/card/serializer paths
are retraced; emulator checks do not establish original runtime/pixel parity.
