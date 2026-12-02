# Question and answer presentation —2026-11-08

The owner requested retaining the clear question/answer card without a duplicate
user bubble, and the same separation after tapping an answered question.

The ordinary question response remains the native user-message envelope described
in ADR025 and questions-1.2026.293.md. No server endpoint, response dispatch,
consent, operation ID, acknowledgement or stored transcript changes. Android can
coalesce the rendering without changing Desktop's source representation.

After disclosure/group planning, a user reply is replaced by its source card only
when that card is in the readable display interval and its exact ID, prompt and
displayed answer agree. Ordinary identical text, quoted/malformed input, different
prompts/answers and uncertain/truncated packets remain visible. A partial batch
retains unmatched answers; an attachment-bearing reply retains the file row. Raw
history, source order, IDs and export/read authority remain unchanged. An unread
history gap or closed source group keeps the answer readable until the source
card is actually available. Flat legacy history uses the same display projection.

Answered details have a localized Question and answer title, independent labeled
question/answer sections and an explicit divider. Prompt/choices remain in the
question section, with answer paragraphs below the divider. Pending questions,
Skip, dictation, read-only old details and independent drafts keep their handlers.

Regression work initially exposed an important fixture error: a cross-turn case
had no loaded timeline windows, so the question was outside the readable interval.
Keeping the reply there is correct. The fixture now explicitly loads both source
windows and asserts source-card visibility, while retaining a negative unread-gap
case. The screenshot's duplicate is covered with actual visible-card evidence;
no assertion or timeout was weakened.

JVM coverage includes matching cross-turn replies, ordinary/unrelated/uncertain
messages, partial batches, attachment retention, end anchors, closed lazy groups
and differing older answers. The existing native QuestionHistoryScenarioTest now
checks one displayed answer, retained raw HTTP source, separate dialog geometry
and both answer paragraphs after Activity relaunch, with pre-teardown diagnostics.
The existing question Send/Skip/draft/source tests remain in the baseline.

The delivery candidate is Android0.11.37/code50. It follows the actual published
0.11.36/code49 APK, SHA256 e77824c9c3f3672ee2b9968cbd0e1c3b5201d6b2ce4c43c732395c31f7ad7cd8,
using original9285811 instrumentation for signed-upgrade preparation. Use the
resumable release validator; publish the same admitted bytes to the existing
private repository and read back the release assets. The owner's standing
publication instruction applies; owner acceptance remains pending until confirmed.
Production Server/Bridge, pairing and phone installation are separate from this
client display correction. No production restart is needed for this APK change.

The first frozen full profile passed the new question history assertions, then
failed the existing dictation connection-replacement test: no capture started
after its second microphone touch. The retained pre-teardown frame shows the
focused draft and open keyboard; the system log records the IME opening during
that transition. Its fixture waited for controller readiness but immediately
tapped after text replacement, without waiting for system window resizing.
The unchanged scoped dictation run passed, showing timing sensitivity rather
than proving the original failure resolved. The fixture now requires the actual
IME, expanded controls and stable microphone bounds before the same physical
touch. Capture/ownership/PCM/send assertions and their deadlines are unchanged.
The failed full-profile evidence remains in the private publication directory.

## Published verification

Published v0.11.37-preview.1 from e61070a at 2026-11-07T20:12:38Z. Downloaded APK
and sidecar matched SHA256
d5f261998b3a440af428feecee3aeefaa92edc84aec307b6337d3ba10e80a12e.
All local aggregate/native/security/performance gates passed. C# question-history
screenshots independently showed the single answer and separated details. The
candidate uses scoped receipts without converting older reports. Hosted CI was
still running at release read-back; owner verification remains pending.
