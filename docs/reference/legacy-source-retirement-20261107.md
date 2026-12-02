# Retired PC server sources

The owner explicitly requested committing required work and removing the completed
old PC implementation from the source tree on2026-11-07. Production already runs
the portable C# Server under Windows Bridge; a read-only CLI check confirms its
ready backend and the same owner of loopback/LAN8787. Cleanup performs no
production stop/start, journal restore, pairing, router or external-service change.

The67 tracked TypeScript PC files under `services/bff` are removed. Android,
C# Contracts/Core/Infrastructure/Server, Windows Bridge and the existing
Cloudflare Worker/D1/Firebase remain the application. The independently selected
external Worker stays TypeScript. Node/TypeScript remain development tooling.

## Reproducible compatibility reference

The704 pre-existing Node checks, C# compatibility vectors and reverse readers
must survive retirement. They cannot be replaced by mock expectations written
from the new implementation. `contracts/legacy-reference.json` pins the exact
published0.11.35 source commit9582d8b27fc90a09e369f0710ae6c5a4355ce66d.
`prepareLegacyReference()` reads only its allowlisted blobs from local Git.
When that revision is absent, it verifies the checked-in snapshot against the
pinned manifest and exact Git blob IDs. Both routes run without replace objects,
network access or checkout changes. The tooling rejects links and unexpected
or modified files.

Private source reconstruction stays under `.local/legacy-reference`; generated
JS/declarations stay under `dist/legacy`. Neither is committed or shipped with
the C# application. TypeScript test imports use `#legacy-bff`; plain JS fixture
tools use the same generated output. `compileTooling()` prepares it before tests,
fixture generation and security type checking. Existing route-owner strings in
the migration inventory identify historical source, read from the frozen cache.
They do not claim that deleted files are current production components.

Use a Git clone for validation and source identity checks. Test preparation
requires either the pinned Git object or the full verified snapshot. Retain a
suspicious cache for inspection. Owned obsolete build outputs are moved
aside on a legitimate generator/compiler/lock change, never recursively deleted
from an arbitrary path.

## Supported commands and preserved private state

`server-run` and its `bff` alias start the isolated C# development host on8790.
Installed production remains managed through the actual Bridge descriptor.
Pair/devices/revoke/readiness/storage commands are authenticated loopback HTTP
clients, with redirects refused so PC credentials cannot escape to another host.
`storage-backup` calls the existing C# offline backup mode, preserving live lease
refusal. Explicitly choose the state when using offline maintenance.

Legacy service install/update/start commands fail with migration guidance.
Existing stopped-service inspection/removal and synthetic historical lifecycle
checks remain available. Frozen rollback packages and the completed handoff's
evidence remain private; deleting old tracked sources does not authorize deleting
or replaying any state, keys, uploads or installed package.

All required application/tooling sources are committed. `.local` operation
descriptors, signing/device/provider secrets, live data, downloaded tools and test
artifacts intentionally remain local. Reusable setup and operational procedures
belong in tracked scripts/docs, not copies of those private files.

The first retirement check deliberately failed while `services/bff` still existed.
After removal, focused checks cover clean preparation/coalescing, frozen-vs-live
source, tampered source/output, extra files, missing revisions, unsafe paths, Git
symlink objects and real HTTP redirect refusal. The complete existing regression
suite remains required. APK0.11.35 acceptance is bound to its original release
commit; this tooling-only cleanup does not claim a new APK or production rollout.

The first full run retained710/711 passes: its prerequisite-failure fixture did
not copy the new imported preparation module, preventing entry-point execution.
The fixture now includes that dependency; the original false-receipt/no-build
assertions are unchanged. A separate real two-process preparation first reproduced
lock contention. Preparation now waits within a bounded deadline for the owned
writer, without deleting/taking over stale locks; both processes must succeed.

Final verification of code commit6cf3ed5 passes711 Node checks,766 C# checks with
fresh fixtures and reverse readers,51 strict OpenSpec items, security/APK
inspection and the focused native C# pending-confirmation profile. The latter
uses the actual API/Core with a synthetic source, not a physical-phone or live
Desktop acceptance claim. A read-only postcheck through the new administration
client returns production readiness successfully. Bridge retains the same ready
backend PID; no production process/state was replaced. The working tree is clean
after committing code and this validation record. Existing Ubuntu CI failures
from the0.11.35 publication remain explicitly recorded in `../handoff.md`.
