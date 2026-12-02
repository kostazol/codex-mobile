# .NET servicing and packaged runtime evidence — 2026-11-06

The previous SDK10.0.401 published self-contained Core/ASP.NET10.0.12 even when
Windows already had newer shared runtimes. The actual Linux package regression
failed before correction (`.local/dotnet-bundled-runtime-before.log`). NuGet's
PackageReference audit did not establish servicing of these implicit runtime packs;
the old receipt validator also accepted missing runtime evidence. That control
failed independently in `.local/dotnet-servicing-receipt-before.log`.

`global.json` and both archive entries in `scripts/desktop-tools.lock.json` now pin
SDK10.0.403, with a separate10.0.14 runtime policy. Windows ZIP/Linux tar SHA-512
values match the current official [10.0 release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json).
The Windows SDK was bootstrapped into the previously absent project-local
`.tools/dotnet`. System SDKs/runtimes, PATH, Desktop and existing servers were not
changed. The same existing bootstrap and locks apply to Windows and Linux.

`security-dotnet-runtime.mjs` checks the fixed official origin without redirects,
with a complete-body deadline, byte bound, fatal UTF-8 and opaque parse/network
errors. It requires the current supported stable SDK/runtime, coherent release
dates and Core/ASP.NET versions, and both exact locked SDK archive hashes. Missing,
failed, partial, future, unsupported or outdated metadata cannot yield clean
evidence. No stale/offline receipt is substituted. NuGet advisories remain a
separate mandatory check; these controls do not claim exploitability analysis.

Every self-contained server build independently inspects its actual runtimeconfig
and dependency target: both included frameworks and both target-specific runtime
packs must match the lock. Only then is `runtime-components.json` written. Release
manifests hash that descriptor with all other files. Framework-dependent hosts
retain the documented current-platform-runtime prerequisite; this change does not
audit or remove all .NET versions installed on the user's computer.

The central security producer/validator now require source-bound `dotnetServicing`
evidence, current SDK/runtime, both components/archives, supported dates and the
actual metadata digest in addition to the unchanged daily/history/source/tool/
policy/APK controls. An older green receipt without this evidence is refused.
Unavailable servicing or NuGet lookup remains a failure, not PASS.

Independent review found a P2 in the first environment change: a stale managed
SDK could be rejected in favor of a current global SDK while FDD children still
received the stale managed runtime root. The regression mocks only that old SDK's
version reply; global SDK selection/build and a real FDD apphost remain real.
The child originally exited2147516547 (`.local/dotnet-sdk-root-before.log`).
The selected SDK now resolves to an absolute host, including the exact global
fallback, and all environment call sites derive DOTNET_ROOT/X64 from that host.
The same actual child starts with10.0.14 in `.local/dotnet-sdk-root-final.log`.
The global fallback and all previous host assertions remain supported. Static
re-review closed the P2 and found no further actionable servicing/selection issue.

Focused evidence: nine servicing/receipt unit checks,30 security-guard checks,
four actual package/host checks and the real official metadata audit pass in
`.local/dotnet-servicing-unit.log`, `.local/dotnet-servicing-security-tests.log`,
`.local/dotnet-servicing-package-host.log` and `.local/dotnet-servicing-live.json`.
The later full aggregate re-executed those journeys and passed687 Node,734 C# and
50 OpenSpec checks. Actual refreshed Linux SCD14 VM process/Nginx checks also pass.
The complete central security audit passed with the required servicing evidence;
a descriptive README false positive was reproduced and clarified without changing
native rules or adding exceptions. See `.local/csharp-servicing-full-security.log`
and `.local/dotnet-servicing-readme-secret.log`. Later hosting inputs still need
fresh source-bound security, final native and approved public single-writer
deployment. No production parity status is promoted.
