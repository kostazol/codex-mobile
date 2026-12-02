# Reviewed Node dependency update — R10

R10 is locally accepted after R09 7fcf123. The focused dependency/API change
preserves the former behavior and passes exact-source static, security,
four-profile native and signed-upgrade acceptance. Production rollout and
publication remain separate.

## Evidence and implementation

Fresh public registry metadata identifies Ajv 8.20.0 and stream-json 3.8.0, with
SHA-512 values matching the installed lock. stream-chain changes from 2.2.5 to
4.4.1 as the tokenizer dependency. Every other lock entry is unchanged; the package
root retains Ajv as a dev dependency while Fastify also consumes it in production.
The installed tree has no remaining nested Ajv 8.17.1 or stream-json 1.9.1 entry.

Before updating, OSV reports four actual advisory/version matches for those two
packages. This is database evidence, not a reproduced application exploit.
The new versions yield zero matches across all 202 public npm coordinates in
fresh OSV and npm bulk checks, with no advisory exceptions. The queries send only
public name/version coordinates, never the private manifest/lock/source or account
metadata. The two unrelated historical public/test secret exceptions remain exact
and unchanged. Proof: .local/review-remediation/r10-new-dependency-proof.json.

The existing CJS factory compiles but fails on the installed major update:
this.stream.on is not a function. All four real production-parser characterization
methods reproduce that failure. The adapter now imports the supported ESM parser
entry and uses parser.asStream with byte-mode writes/readable object tokens.
Raw projection, null-prototype objects, allowed fields, input ordering, callbacks,
original error/depth/key/scalar/frame/projection/claim limits and ownership policy
remain unchanged. No JSONC parser, filter or Assembler was introduced.

## Compatibility admission

Four new methods characterize actual StatusFrames before replacement, reproduce
its API incompatibility and pass after adaptation. They exercise adjacent frames
at 1/2/3/7/64/65536-byte boundaries, Unicode/escaped scalars and native types,
unretained multi-MiB transcript content, null-prototype filtering, malformed JSON,
original admission budgets and exact rich pending text/image/file context.
The existing 63 IPC/queue/permissions/speed/confirmation/quota/push journeys pass
both before and after the update. No old assertion or deadline was changed.

Baseline 471 adds four new methods, retains six original IPC methods and the
versioned Android-fixture schema method beside all 460 accepted feature objects.
Independent comparison confirms every previous behavior/check object is verbatim.
Current scoped logs are r10-{old,new}-tokenizer-characterization.log and
r10-{old,new}-affected-journeys.log. The deliberate four-failure old adapter run
is r10-new-library-old-adapter-red.log. Old source/dependency/policy files remain
in r10-before-update. Complete static acceptance passes 542 Node tests, 341 JVM
methods, lint and 43 strict OpenSpec items. The 18 production queue fixtures retain
their exact former hash; the seven goal projection fixtures also export normally.
All four matching native profiles pass: 122 full, five lazy-history, three project
creation/branching and two pending-confirmation method executions. Independent
read-back matches each raw native record multiset to its receipt and current
source/APK/test/baseline. Signed upgrade from the checked 0.11.30/code43 artifact
preserves state and file bytes. Cold launch is 786 ms under the unchanged 3000 ms
budget; no launcher ANR recovery was used. The security gate covers current inputs
and all reachable history, with zero advisory findings or advisory exceptions.

A separate read-only observer using the current compiled adapter connected to
the already-running ordinary Desktop and observed the current active chat. It
received 8,148,119 bytes with a 2,098-byte peak retained projection and no observed
parser failure, then disconnected. It did not acquire a writer, start/resume a
chat, send model commands, mark messages read or change queue/settings/goals.
This establishes the scoped live framed-observation path, not live command/cloud,
physical ARM, original UI or production rollout acceptance. Sanitized proof is
.local/review-remediation/r10-live-readonly-proof.json.

The existing BFF was not restarted and remains healthy on its already-loaded
code; Desktop, the daemon, proxy and VPN were not changed. Final production
rollout and APK publication remain separate gates.

## Accepted artifact and continuation

Feature source is d36817583c327f1908acbc042a9e0acbecd395c08d823b56c6ceb029ae4c3946.
Product APK is 804f50c5b0c06fad07dff848dfd638dbef2ad3c99663590c80fb1771c7c68f0a;
instrumentation is 76a3be289d4ca7858a9c92060bb43190d43fb2d31c6e55d6d48d5deb8400fe55.
Those Android binaries are byte-identical to R09: this change updates the PC
adapter/dependencies and its compatibility admission, not Android production UI.
The inspected package/signature/version remain dev.codex.mobile.debug, the
retained signer, 0.11.31/code44; debuggable/testOnly/allowBackup/global cleartext
remain false.

Independent checker/proof are .local/review-remediation/r10-check-final-evidence.mjs
and r10-final-evidence.json. Final logs use r10-final-*; postcommit security,
aggregate and independent logs use r10-postcommit-*. The immutable local
r10-final-accepted/archive.json binds the focused commit, input bytes, exact
binaries, raw profiles, old-adapter failure and current results. Refresh security
and aggregate after a commit or input change; never borrow R09 receipts for R10.

These are local synthetic authenticated BFF/API 35 x86_64 emulator acceptance and
the separately scoped read-only live Desktop observation. They do not establish
live command/cloud, original UI, physical ARM, deployment or publication parity.
R08 release-like repeated performance measurement and optimization is next;
its read-only preparation and current APK characterization are preserved in
.local/review-remediation/r08-readonly-research.md and
r08-before-optimization-apk.json.

## Primary sources

- [Maintainer parser API](https://github.com/uhop/stream-json/wiki/Parser): ESM
  parser.asStream and packing/streaming options; confirm against installed 3.8.0.
- [Ajv advisory](https://github.com/advisories/GHSA-2g4f-4pwh-qvx6).
- [Tokenizer Assembler advisory](https://github.com/uhop/stream-json/security/advisories/GHSA-mjw6-4jj6-33hc).
- Public npm registry metadata/integrity is preserved privately in r10-registry.
