# Question history reference — 1.2026.293

2026-10-30: the required APKPure .com page was unavailable. Its .net mirror still
reported 1.2026.293 and archive SHA-256 matching `chatgpt-android.json`. The local
four-package inventory and publisher signer were verified unchanged through
`mobile.ps1 reference`; private report `.local/question-reference-package.json`.

Retraced with the existing verified JADX 1.5.6 installation, without copying
upstream code/assets into the APK:

- `ru81.n` recognizes an exact trimmed `send_user_message_question_reply` envelope,
  decodes either one object or a list through the `zmj` serializer, and catches
  malformed input. It does not treat arbitrary code examples as question state.
- `ru81.q` emits `questionItemId`, `question`, `answer` records inside that same
  envelope. `c8q.a` is another native serializer path for the closing wrapper.
- `qu81.a` reads selected question `anj.n`, selected answers in `anj.d` and
  source choices. `qii.invoke` contains `CodexRemoteAsyncQuestionCard`, a 16dp
  outer inset, an 8dp spaced content column, question text and selectable choices.
  Its card callback uses `zt(8)` and choice callback `jh6(4)`. Obfuscated callback
  branches are static evidence; their complete runtime gestures remain unobserved.

The ordinary Desktop's existing synthetic test chat was read without mutation.
Its agent item contained both structured `questions` and generated text of the
form `title\n- option`. Exact duplicates are suppressed; independent prose stays.
The screenshot's raw reply also has the exact wrapper and a batch of records.
The earlier native implementation discarded the form metadata and rendered the
reply as normal user text. Existing pending-form tests did not exercise history.

| State | Candidate behavior / checks | Original evidence |
| --- | --- | --- |
| Pending source question | Native history card opens that exact form; source-current validation still gates Send | Static card/selection paths |
| Accepted reply, batch reply | Readable user answers plus stable question links; no JSON wrapper in display | `ru81.n/q`, screenshot of regression |
| Accepted before transcript persistence | Scoped durable acknowledgement keeps the card answered | Independent native implementation, not a new original-runtime observation |
| Skip / explicit reopen | Refresh preserves Skip; a deliberate card tap reopens the source form and draft | Existing Skip behavior preserved; new native interaction test |
| Old/answered history | Read-only details; current-form validation cannot be bypassed | Parser and selection paths; exact original gesture not observed |
| Old offline snapshot | Display-only parsing, unchanged cache source; projection generation 3 forces fresh online reads | Native regression; no upstream cache implementation claim |
| Code/malformed/oversized text | Literal text retained, bounded projections explicitly marked shortened | Original parser guard plus native/backend tests |

Continuing maintenance: recheck the required version page and verified packages,
retrace these parser/card/serializer paths, then repeat native history tapping,
batched replies from Desktop, Skip/reopen, dictation, stale-question rejection,
relaunch/offline snapshots and signed upgrade. Preserve exact source IDs and
durable answer operations. Do not use a text prompt to imitate a question reply.
Original login remains blocked by emulator Play Integrity; candidate screenshots
prove the shipped component's behavior, not original gesture or pixel parity.
