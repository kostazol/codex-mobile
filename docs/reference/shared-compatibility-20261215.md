# Windows shared mode acceptance on 15 December 2026

The installed Bridge `0.11.93-preview.8` from source
`52bd9128d187285230a263ca1e6006e80b84d7b5` connected ChatGPT Desktop
`26.1212.2500.0` and managed App Server `0.177.4` on Windows x64. The running
managed executable matched SHA-256
`a7e945068d6eee4c2f6ffbaf0e7532fb1f2fbee787f87c967c0303d81a19b03b`.
The Desktop bundle also included a separate `0.178.0-alpha.5` executable. It
was not the managed daemon used for these shared-mode checks.

| Check | Installed result |
| --- | --- |
| Shared admission | Public and local health reads, App Server control, and authenticated Mobile reads succeeded on the live shared connection. |
| Mobile send and FIFO | Three distinct native turns completed. Two accepted follow-ups each ran once in order, replay returned the original operation, and the final native and Mobile queues were empty. |
| Questions, Send Now, Stop | Desktop and Mobile observed the same active turn and its priority transitions. The exact asynchronous reply appeared natively. Send Now delivered only the selected input and preserved its neighbor. Stop interrupted the original turn. |
| Composer | An ordinary App Server user message and one Mobile follow-up completed in the same chat and appeared in both clients. Native turn contexts confirmed GPT-6 Luna at low, followed by GPT-6.1 Terra at low for the model selection check. |
| Project assignments | Five exact Desktop-only assignments across two projects appeared in the correct authenticated Recent and project results. |
| Workspace download | Authenticated metadata and streamed bytes matched the authorized local file name, length and SHA-256. |
| Cleanup | Exact TEST archives and temporary device revocations were confirmed. The permanent pairing was preserved. |

The verdict covers the shared-mode Mobile operations above. It leaves the
physical phone, Desktop app-tool send and built-in Browser Use outside this
run. See [the shared Browser Use limitation](../desktop-compatibility.md#built-in-browser-with-shared-desktop).
