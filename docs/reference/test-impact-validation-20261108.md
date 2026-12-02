# Impact validation implementation — 2026-11-08

The owner selected impact planning as the normal workflow and broader server,
APK or feature checks only on explicit request. See [the policy and commands](../test-validation.md).
All accepted checks remain in the feature inventory and explicit full workflows.

The independent read-only reviewer checked the matrix, relevant-input keys,
immutable raw results, failed-recheck invalidation and delivery boundaries. The
reported critical defects were fixed and re-read: draft-tag baselines, changed/deleted
tests, stale TS output, empty Node suites, executed C# identity, C# native/live
scopes, overwritten APK cache, strict origin, complete admission proof binding,
checksum/assets and draft readback before publication.

Local verification:

| Check | Result |
| --- | --- |
| Real selected Node executor | 86 checks, 17.038 s; includes 36 new orchestration invariants |
| One selected C# class, actual MTP/TRX | 46 passed; 3.404 s test execution, 79.256 s including fresh mutable fixtures |
| Strict specifications | 58 passed |
| Matrix native selectors and accepted methods | 24 selectors resolve |
| CI YAML | Parsed; manual module input and read-only permissions verified |
| Real minified APK, selected native executor | Five passed, 70.418 s including owned emulator setup/teardown |
| Snapshot APK/security/instrumentation preparation | 465.300 s; includes full fresh security scanning and build preparation |

Two original-tree attempts stopped correctly because another task changed Push
documentation during security verification. No admission was issued. The limited
Android run then used an isolated local Git/source snapshot and the existing test
signing identity, shared pinned tool cache and owned API35 emulator. Functional
inputs matched the current tree at closeout. Its raw outputs preserve the original
producer and remain in the snapshot; they were not relabeled as a full release.

Evidence: `.local/impact-implementation/verification-summary.json`, selected Node
JSON events, fresh C# TRX, independent review closeout and the frozen
`artifacts/ui-impact/result.json` plus individual instrumentation outputs.
The diagnostic application APK hash is `00f284b4b3b057d54617c659dbdb2c5a9f7a98130cb5867d37463c3e05b9157b` and its application version remains
0.11.38/code51. It is a local diagnostic artifact, not a published update.

These are orchestration/limited functional diagnostics, not full-current-candidate
admission, live FCM, physical-phone, hosted-CI or production acceptance. The new
publisher was not invoked against the remote service. Initial candidate security,
build and environment preparation still take time; this is not a measured promise
for every future release. Delivery of admitted bytes does not repeat them.
The publication hold remains active. Production Bridge, pairing and external relay
were not modified by this task; concurrent Push source work was preserved.
