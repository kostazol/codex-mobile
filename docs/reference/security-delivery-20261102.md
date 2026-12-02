# Security delivery gates — 2026-11-02

Owning decision: ADR 056. Review item: R06. This implements independent local/CI
security enforcement while retaining all existing functional gates. It changes
no PC server state, phone pairing, Desktop ownership or upstream permissions.

## Tools and disclosure boundaries

Gitleaks 8.30.1 and Opengrep 1.33.1 are pinned separately for Windows and Linux
x86_64. The archive and extracted executable hashes are independently verified.
327 security rule files from semgrep-rules revision
16b9e6d45f10649f6a531ec4838ed9924372c3bc have a pinned complete-tree digest.
Their original LICENSE remains in the ignored internal tool tree. The snapshot
must not be redistributed in source, APKs or public artifacts. Sources:
[Gitleaks release](https://github.com/gitleaks/gitleaks/releases/tag/v8.30.1),
[Opengrep release](https://github.com/opengrep/opengrep/releases/tag/v1.33.1),
[rule snapshot](https://github.com/semgrep/semgrep-rules/tree/16b9e6d45f10649f6a531ec4838ed9924372c3bc),
[rules license](https://semgrep.dev/legal/rules-license/).

Only already-validated public package ecosystem/name/version coordinates leave
the machine for [OSV batch queries](https://google.github.io/osv.dev/post-v1-querybatch/).
Private source, lockfiles, credentials, account IDs and live data are not sent.
Current source is copied into an owner-only generated directory, scanned locally
and removed on completion/failure. A hard-killed process can leave private ignored
data; do not treat it as an uploadable artifact or delete a live scan's files.

## Enforced behavior

| Boundary | Required evidence |
| --- | --- |
| Secrets | Current Git-visible files, including untracked and tracked ignored inputs, plus full reachable Git history; no inline/fingerprint bypass |
| Source | Strict original JS/TS/Kotlin/Java/XML/workflow/build scan; all expected product files covered; parser errors/timeouts are failures |
| Source findings | Unreviewed HIGH warning/error and unclassified error block; lower-confidence locations remain in the audit list |
| Dependencies | All public npm lock entries, including development/optional/nested, and fresh preview/release runtime Maven resolution with no unresolved edges |
| Advisory service | Bounded requests, response identity/count/schema checks and complete per-query pagination; outages are not zero findings |
| Exceptions | Exact rule/path/value digest, rule/path/current-file digest or ecosystem/package/version/advisory ID; reason and real calendar expiry; no broad excludes |
| Receipt | All Git-visible bytes, functional source digest, policy, Git refs/history and pinned tools/rules; at most 24 hours, earlier at an exception deadline |
| APK/publication | Check before/after build, bind actual inspected APK/signature, then require the four existing source/APK native profiles |

Full `verify` always refreshes security evidence. `apk` can reuse only a current
matching receipt; explicit `security` always checks anew and invalidates old green
evidence before checking prerequisites. `verify --bff-only`/`android-test` retain
their partial meanings. There is no skip/offline-clean mode. The CI full verify
and APK commands consume these same boundaries.

Current exact secret exceptions cover the public Firebase client identifier and
the historical synthetic WebSocket header only, expiring 2027-02-01. External
Firebase restrictions remain unverified. Four exact R10 advisory exceptions for
Ajv 8.17.1 and stream-json 1.9.1 expire 2026-11-09. They do not accept future
versions/IDs or all moderate advisories, and must be removed by compatible updates.

## Parser compatibility and regressions

Actual strict scans initially failed valid inline TypeScript import types and
the Kotlin soft-keyword local variable `open`. Conventional `import type`
annotations produced byte-identical output for all 137 compiled JavaScript files
before/after the change. The Kotlin variable is now `permissionMenuOpen`, with
the same saved keys, actions, conditions, labels and layout. Source is never
transpiled/erased for SAST, no product file is skipped and strict mode remains on.

Named baseline checks exercise real current/deleted/untracked/tracked-ignored
synthetic secret detection, rejected bypass comments/ignore files, real unsafe
TS/Kotlin versus repaired safe alternatives, binary tampering, controlled cleanup,
exact policies/expiry, private-result exclusion, incomplete dependency/SAST data
and source/history/tool/freshness delivery binding. The actual security/APK entry
points are also executed in an isolated script copy with missing prerequisites;
both invalidate a prior PASS and refuse to build. Unstaged removed-file handling
was reproduced as ENOENT before correction, while historical coverage remains.

The fingerprint test was strengthened after the first local commit: its old `*`
fixture was not a valid native fingerprint. A real generated fingerprint exposed
an actual bypass because Gitleaks additionally loads SOURCE/.gitleaksignore even
when --gitleaks-ignore-path names a different file. See the
[pinned provider loader](https://github.com/gitleaks/gitleaks/blob/v8.30.1/cmd/root.go#L279-L299).
The corrected gate scans the owned parent of the copied current tree, retaining
the ignore file as scanned data and mapping locations back, and scans history in
a private local shared-object Git mirror with exact ref/HEAD verification. It
does not edit/rename the caller's ignore files, checkout history, fetch a remote
or invoke hooks. Both current and historical native controls first prove exact
fingerprint suppression, then the gate must detect those same synthetic secrets.
All six actual scanner tests pass with that stronger retained entry point.
A separate production-function probe with detached HEAD detects a synthetic secret
reachable only through a remote ref, preserving the intended CI/history scope.

Private evidence is under .local/review-remediation/r06-*. Public receipts contain
only sanitized metadata. Full Node/OpenSpec, JVM/lint, current online security and
the affected native permission/composer checks are separate acceptance layers;
their final results are recorded in handoff/ledger, not inferred from this source.

## Hosted state and limits

Initial GitHub checks on 2026-11-02 reported secret scanning disabled (404),
Dependabot alerts disabled (403) and code scanning unavailable/not enabled (403).
An earlier CLI warning mentioned admin:repo_hook, but direct readback confirmed
admin repository permission and accepted OAuth repo scope. Dependabot alerts
were then enabled with PUT /repos/example-owner/codex-mobile/vulnerability-alerts and
the independent GET returned HTTP 204. Initial [] was not treated as completed
analysis: a later read produced four medium alerts (#1–4) for the exact Ajv and
stream-json advisories already covered by the temporary R10 policy. None was
dismissed, hidden or turned into an automatic dependency-fix PR.
No token scopes, repository permissions, visibility, billing, paid hosted scanning
or protection settings changed. Secret/code scanning remain disabled/unavailable.
GitHub documents [private code-scanning enablement requirements](https://docs.github.com/en/code-security/reference/code-scanning/troubleshoot-analysis-errors/private-repository-enablement).
Local enforcement does not claim a hosted successful run or prevent an authorized
developer from bypassing repository scripts manually. Branch/server enforcement
remains a distinct repository-administrator capability.

Database matches do not prove an exploitable application path; absence is not a
complete security proof. Unreachable Git objects, external IAM/key restrictions,
every old release binary and physical-device attacks remain outside this gate.
No GitHub push, release, production BFF replacement or phone install follows from
these checks. Original UI/runtime parity remains a separate reference procedure.

## Local acceptance

The final full integrated verify (runner 50548) passes 535 Node checks, all 23 new
mandatory security checks, 40 strict OpenSpec items, 18 production queue projections,
seven goal projections, 238 JVM/lint and actual current/history/SAST/OSV checks.
The final composer diagnostic passes 26 actual instrumentation executions,
including HTTP vertical slice, repeated permanent pairing, permission/queue
composer controls, goals and RU/EN/fallback. All earlier named checks remain.

The final native feature-input digest is
bb4612e2592406a2b51cac0234511c76a6a251b212ef667cff640a402475b1d9;
the inspected APK is
218cb98da9e7b9561d5de0fa515fd0d7128c3e34d6dda5c7d4d0e461a17aaaac.
It retains 0.11.31/code44, installed ID/signature, disabled debugging/backup/testOnly
and existing TLS policy. This is a scoped candidate acceptance, not a fresh
four-profile publication aggregate or a claim of original runtime parity.
Current all-input/history security evidence is regenerated after the focused
commit because documentation and Git-ref changes intentionally invalidate reuse.
