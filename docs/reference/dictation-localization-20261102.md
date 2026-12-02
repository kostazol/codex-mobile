# Complete native localization — R09

R09 is implemented and locally accepted for source edaad9ce90d3f792e7a39a4a3ff03d3c26b1e50e9f240ddcc2c964f74c3c2673. All 447 former
feature/check objects are unchanged; 460 mandatory checks are current.
The next findings are R10 dependencies and then R08 release/performance work.

## Implemented behavior

Paired Android English/Russian resources cover voice phases, recovery actions,
duration, structured presentation errors, disclosure/editor/status accessibility,
counts and code-copy actions. Android inherits system configuration with English
fallback. Known protocol codes map only at rendering; controller sentinels,
original diagnostic/exception contracts and exact source/user/model/plugin/
transcript content remain intact. Retrying retains PCM and operation identity;
editing before insertion reuses the transcript and never sends automatically.
File/failed counts use actual Android plurals; lint warnings were not suppressed.

The modern manifest explicitly binds cloud-backup/device-transfer exclusions for
all nine private credential/device-encrypted storage domains. Backup prohibition,
no-backup/cache layout, Keystore alias, package/signing and update data stay intact.
The installed-package test reads the actual compiled manifest/XML through public
AssetManager APIs. This is policy verification, not evidence of an observed leak
or acceptance of every OEM/cross-platform transfer implementation.

## Regression admission and limits

The two former localization Node entry points remain. Added checks validate
resource names/types/required language quantities/format arguments, inventory all
85 main Kotlin inputs and reject incomplete scanner/parser/coverage results.
Pinned Opengrep 1.33.1 follows local literal/variable/conditional/template flows,
including Unicode letters. Ten real mutation positives include Russian and other
scripts; unchanged source/resources/brands/model prefixes/arrow negatives pass.
The current production rule rejects six locations in the actual pre-R09 voice
file that the former green gate missed. Raw scanner source stays private.

Coverage is intraprocedural: arbitrary helper return text is not universally
followed. Keep manual helper review and native system-language journeys. The
intrafile experiment timed out and remains failed; no parser or timeout waiver
was introduced. Candidate-only tests do not establish original UI equivalence.

## Exact local evidence

Final validation passes 538 Node, 341 JVM/lint and 42 strict specs. All four current
native profiles pass: 122 full, 5 lazy-history, 3 project-create, 2 confirmation method
executions. Independent raw record multisets exactly match their profile receipts.
The signed upgrade from 0.11.30/code43 retains state; cold start 838 ms
is within the unchanged 3000 ms budget. Native RU/EN/fallback tests exercise actual
shipped controls/resources and controlled PCM/API with exact retained clipboard/
transcript/draft values and no sends; separate real AudioRecord journeys pass.

APK 0.11.31/code44, package dev.codex.mobile.debug;
APK SHA-256 804f50c5b0c06fad07dff848dfd638dbef2ad3c99663590c80fb1771c7c68f0a;
instrumentation SHA-256 76a3be289d4ca7858a9c92060bb43190d43fb2d31c6e55d6d48d5deb8400fe55.
Signer ffbe3a9ce9c9accd7bd76550bd9720adba207dd4666a1e7939282d0cdc0e0872 is unchanged.
Debuggable/testOnly/allowBackup/global cleartext remain false.
Current security is bound to this APK and the complete reachable local history;
R10's four exact expiring advisory entries remain separate remediation work.
Proof: .local/review-remediation/r09-final-evidence.json and its independent
checker; r09-unicode-final-* logs contain the accepted final runs.

## Reproductions and retained failures

The former two-method gate passed while the mounted RU voice phase displayed
Starting microphone…. Actual visible red and EN/DE full-flow controls remain in
r09-visible-native-red. Extraction red retains the original two passing security
methods and the new failing absent-binding method in r09-extraction-before-binding.
The 319-file r09-ascii-checkpoint retains the earlier fully green ASCII-rule tree,
with fullR09Accepted:false because the Unicode control gap was still open.

Earlier EN insertion admission failures remain archived and causally unexplained;
a later passing run does not explain them. The new presentation test's initial
StateFlow.value lint rejection is retained and fixed with collectAsState without
suppression. One earlier unchanged HTTP test returned ECONNRESET; route-only
tracing and later unchanged full passes are retained without a causal claim.
Original deadlines/assertions/feature entry points were preserved.

This is local exact-source synthetic BFF/emulator/signed-update acceptance.
It does not claim original runtime, acoustic/physical ARM, every OEM backup,
production rollout or publication acceptance.

## Android guidance

Resource/quantity behavior follows [Android string resources](https://developer.android.com/guide/topics/resources/string-resource).
Per-mode exclusions follow [Android Auto Backup](https://developer.android.com/identity/data/autobackup).
