# Viewed-image activity — 2026-10-31

The user selects a Desktop capture with a compact Viewed an image disclosure and
a thumbnail below it. Native source confirms imageView with required id/path/type:
the audited 0.166 `v2/ThreadItemsReadResponse.json` lines 1492–1514 and
`v2/ItemCompletedNotification.json` define ImageViewThreadItem. Three existing
items in the reported session projected successfully; all three exact source
images remained readable. No prompts, resume or Desktop navigation were used.
Private `.local/viewed-image-live.json` records only counts/availability codes.

Previously both activity and timeline ignored this type. Three regressions failed
before implementation (292 total checks). ActivityItem.image now carries one
existing HistoryAttachment descriptor, never a raw path or inline bytes. Source
roles, IDs/order, cursors and preceding-work disclosure remain intact.

The existing exact-item media endpoint re-reads the native source. Only native
imageView provenance additionally permits images inside that thread's workspace;
ordinary user input, arbitrary outside paths and remote URLs gain no authority.
Existing upload/managed attachment/clipboard roots, eight-MiB reads, signatures,
no-follow/realpath checks, scope revalidation and no-store responses remain.
Missing/unsupported files retain the row and explicit failure/retry.

Compose uses a compact disclosure and an independently drawn image glyph.
Expansion starts the bounded media loader; thumbnail tap opens native preview.
Bytes stay in memory. History/timeline markers advance to 4 and activity to 3 to
refresh older lossy ETags while preserving saved text and pairing. Wire fields
remain optional; no new event kind, endpoint or UI dependency is introduced.

Reference inventory was reverified unchanged: four APKs, ChatGPT
1.2026.293/2629319. APKPure .com was unavailable; its
[.net mirror](https://apkpure.net/chatgpt/com.openai.chatgpt/download) still lists
1.2026.293. Prior pkm standard-media/compact-row traces remain reference material,
not proof of exact original imageView interaction. No extracted assets/code ship.
The user's Desktop capture and live native items define this explicit behavior;
candidate emulator checks and original mobile parity are separate evidence layers.

Final verification: 293 backend checks, 178 JVM tests, Android lint and strict
OpenSpec passed. Native focus and full signed upgrade from 0.11.11 passed with
the same APK SHA-256 `52c5b790eb49ccb9b6af4317ade6e8f8da1e366f81c428e9a951d0f46f204dd3`.
Real pointers, compact geometry, preview, missing-file retry and draft preservation
were exercised in production components through authenticated synthetic BFF HTTP.
Settled actual-window captures were inspected; initial fade-in captures are not
treated as stable visual evidence. Reports: `artifacts/ui-viewed-image/result.json`
and `artifacts/ui/result.json`. The downloaded GitHub preview matches this binary.
