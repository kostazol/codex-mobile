# Question voice completion review — 2026-11-04

The user requires stopping transcription to leave the exact question open, with
editable text and support for additional recordings. Only explicit Send submits
an answer. Existing source/turn expiration and pending-operation safety remain.

## Evidence before the fix

The first native Stop/correct/second-clip journey passed on the existing layout.
The added coordinate check then failed: the lower valid touch region of Stop
became Send after the recording row disappeared and the centered dialog shrank.
This is a repeat-touch path, not proof of what the user's physical phone did.
The user described an apparent Skip; automatic submission can also hide the form.

The coordinator test independently failed because a retained Skip callback could
dismiss a question during recording. UI disabled state alone was insufficient;
the old UI also cancelled recording before invoking Skip, bypassing any later
capture admission guard. Keep both the command admission and UI result handling.

Private reproductions: `.local/question-voice-unit-red.log` (358 tests, one failure)
and `.local/question-voice-geometry-red.log`, with the native failure saved from
`QuestionScenarioTest`. The initial answer fixture failure after extending the
voice test was caused by replacing its shared expected answer; preserve the
original cold-launch input after testing correction rather than weakening its
assertions. A temporary TouchInjectionScope compile error was corrected before
the behavioral red run; compilation failure is not defect reproduction.

## Reference boundary

ADR 010/017 already require insert-only question dictation. The pinned original
1.2026.293 handler separates INSERT_TRANSCRIPT from SEND_PROMPT; this fix uses the
same visual-editor replacement approach already present in the main composer.
On 2026-11-04 the required APKPure .com version page could not be opened; the .net
page listed 1.2026.300 (2630015). The original baseline remains 1.2026.293, with
newer binary/runtime and physical-phone interaction unverified. No original
parity claim or upstream assets accompany this defect fix.

## Acceptance

Require the named JVM starting/recording/finishing/transcribing admission check
and native `closeRetainsQuestionSkipPersistsAndDictationTargetsOnlyAnswer`.
The latter retains the old checkmark path, performs actual Stop touches, verifies
Send/Skip never cover the former touch point, taps that point after insertion,
checks zero skipped/pending/acknowledged answers, corrects text and records again.
It also invokes an old Skip semantics callback during capture and requires the
same open question/audio to survive. Preserve explicit Skip, cold-launch actual
answer delivery and readable question history through the companion tests.

Use `.local/question-voice-unit-green.log`, `.local/question-voice-native-green.log`
and `artifacts/ui-question-answer/result.json` for final current results. A native
synthetic BFF run does not prove physical microphone/provider behavior or original
UI equivalence. Production servers 8787/8789 and phone binding are unchanged.

Final affected acceptance passed: 358 JVM tests with lint and mandatory JVM
receipts; 633 Node tests, all Node feature checks and 49 strict specification
items; native Vertical, Question, cold-launch QuestionAnswer with actual token
rollover and QuestionHistory over isolated authenticated synthetic BFF HTTP.
The retained native red assertion is `.local/question-voice-geometry-red.txt`.

The tested local candidate remains version 0.11.34 (47), with APK SHA-256
`90d7e1fe9df860822ea46dc4f432e0fe5f6455d7003e348679fb374e2802b114`.
It is distinct from the published APK carrying that version. No publication,
phone install, production restart or hosting cutover was performed. This focused
acceptance does not replace the full current delivery gate before a new release.
