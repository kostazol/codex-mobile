# Explicit production host configuration

The default remains `ServerDeploymentMode.Preview`. All prior reserved-port,
protected-root and incomplete-readiness assertions remain. Unknown enum values
are rejected. `Production` additionally requires an exact `ProductionTarget`
matching state and port; it exempts only that root, never its parent/child or
another protected deployment. Filesystem roots and linked ancestors remain
forbidden. State lease acquisition and graceful ownership/drain are unchanged.

The Windows host uses its explicitly declared primary target in production and
forwards that target/mode to the same portable server. No-links validation now
runs before host log creation in both modes. Other declared states and runtime
separation remain protected. No public API can promote a preview to production.

Production readiness reports operational source/storage health with the same
HTTP status/body as the actual old BFF oracle. It omits the preview migration
marker rather than claiming migration acceptance from a configuration flag.
Preview still returns503 and `migration: incomplete`. Authentication and the
private PC-only boundary are unchanged.

Focused current evidence: `.local/csharp-production-focused.log` (18 C# checks,
including all four actual legacy readiness outcomes) and
`.local/csharp-production-host-focused.log` (21 portable host checks). The host
test creates a real Windows junction or Unix symlink and requires refusal before
any target log write. The earlier same-input four-profile C# native checkpoint is
archived in `.local/csharp-current-checkpoint.json`; hosting changes require new
final acceptance, not borrowing that earlier receipt.

Independent review reproduced a production-only closing race: command authority
closed at ApplicationStopping before probe disposal, allowing a held healthy
readiness to return200. `.local/csharp-production-closing-red.log` records the
failure. The probe now checks the same CommandRuntime admission and final state;
the new HTTP case passes beside unchanged owned-drain/lease checks. The omitted
Migration constructor parameter also has a null default, matching its wire
optionality under required-constructor deserialization.

The actual packaged executable also passes a fourth owned process mode,
Production, beside unchanged stop/private-shutdown/parent-loss cases. It verifies
mode/target binding, cold-source503, ready storage, omitted migration marker,
preserved identity through restart and released ownership. See
`.local/csharp-production-packaged-runtime.log`. This uses only temporary state
and ports; no user deployment is started or stopped.

These changes do not stage or activate a production configuration. Complete the
guarded handoff package, exact-input manifest/security/native proof and explicit
user approval before touching production state, listener, proxy or startup. Keep
the existing runtime and verified offline snapshot available for rollback.
