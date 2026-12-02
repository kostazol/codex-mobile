# C# production package preparation

This note records package/guard development before the owner-approved switch.
The actual production cutover and current CLI/startup/recovery state are recorded
in `csharp-production-cutover-20261107.md`; earlier pending statements here refer
to their development checkpoint.

`mobile.ps1 server-handoff prepare` publishes the current C# Server and Windows
Bridge/CLI into a new private UUID release. It prepares production settings for
the exact existing8787/.local/bff target, keeping the three preview state roots
protected. It does not launch that configuration or alter a listener, production
state, phone pairing, service, proxy or login startup.

The package includes a separate rollback runtime copied byte-for-byte from the
previously prepared legacy release manifest. Its changing process log is not a
runtime input and is not copied. The existing private configuration is referenced
by absolute path and hash; neither its contents nor permanent device credentials
are copied into the package plan. Admin credentials are used only for the local
readiness request and are represented in the plan by a hash of the owner record.

Preparation captures the live PID/lease, stable admin record and permanent device
namespace. It refuses a source/configuration/owner change while publishing, stale
rollback bytes, linked paths and incomplete executables. The source input digest
includes unstaged and untracked implementation, test and tool inputs. The plan
records every prepared runtime/settings file and its SHA-256.

`mobile.ps1 server-handoff check <plan.json>` checks the exact target, current
source/configuration, complete package and live ownership again. It does not
start or stop a process. Both operations explicitly return
`productionCutover:false` and `readyToApply:false`. A valid package is not final
migration acceptance or permission to activate it.

The focused tests in `tests/server-handoff.test.mjs` exercise preservation,
absence of secret values in the plan, source/package/config/owner drift, stale
rollback/traversal rejection, an owner replacement during readiness and real
Windows junction/Unix symlink refusal before output. Publishers use synthetic
files in these guard tests; actual .NET publish and packaged-runtime acceptance
remain separate checks. A Windows sandbox denied junction creation; the same
unchanged tests passed outside the sandbox without skipping that assertion.
Independent read-only review found no actionable issue in the prepare/check delta;
it did not run tests or establish production acceptance.

The first actual production-package preparation refused at its initial readiness
read, before publishing or changing state. Current observation found no listener
on8787/8789/8792 and no matching old server processes, while the private owner
files still contained their historical PID. Repeating the read outside the
sandbox produced the same result. Earlier readiness receipts are historical,
not evidence that a server is currently running. No new production plan was
sealed and no activation or recovery was attempted by this preparation command.

## Guarded transition and rollback

`server-handoff apply <plan.json> --confirm <plan-id>` now checks the complete
package, exact confirmation, current parity/security/native gates and live owner
before shutdown. There is no force/bypass option. Pending final migration
requirements still block the command before any production action. The local
command confirmation is not a substitute for obtaining the user's approval of
the concrete plan during agent-operated deployment.

The transition uses the captured admin authority for one graceful stop, then
requires missing admin/lease records, a refused TCP connection and the old PID's
exit. A missing stop acknowledgement is observed rather than resent. The same
C# executable creates an owned offline snapshot and joins its complete lease
cleanup. The snapshot's original-path namespace, completion and every file hash
are checked before starting a controlled Windows Bridge and its C# child.

Bridge CLI now accepts `--expected-host <uuid>`. A mismatched or absent expected
host cannot bootstrap or mutate another host. Both the initial status check and
the actual command retain the expected instance. The handoff captures its own
new GUI process and uses that instance for start/quit. Unknown live launch
outcomes and foreign owners remain fail-closed; a confirmed early owned exit can
roll back only after complete state/port/process/control drain.

Known-owner failure stops the owned new Bridge, observes full drain and restarts
the frozen old runtime against the **current state**. No snapshot is restored or
queue/journal rewound. Permanent active phone keys and namespace must survive;
new devices and revocations are preserved, while legitimate deletion of revoked
records does not resurrect credentials. The settled baseline is captured after
drain, including any final admitted Pair/refresh/revoke writes. Explicit
`server-handoff rollback <plan.json> --confirm <plan-id>` uses the same boundary
after a completed handoff. One-use apply and rollback markers prevent blind
replays; interrupted/unknown outcomes require inspection.

The final focused run `.local/csharp-handoff-focused.log` passes20 checks across
preparation, transitions and compiled Bridge CLI. Its actual-process case uses
a temporary port/state, actual legacy Mock HTTP/auth, actual C# publish/backup
and a deliberately cold production-mode C# source. Both shutdown confirmations
are discarded; rollback still drains fully, and the original permanent phone
refresh token succeeds in the old server. It never invokes the real Codex or a
work session. Generic transition controls cover successful handoff ordering;
they are not real-source or Windows GUI production acceptance.

Independent review identified lost quit acknowledgement, confirmed early GUI
exit and pre-drain key baseline defects. Dedicated positive/negative tests now
cover those cases beside unchanged foreign-owner/unknown-live/held-drain
refusals. Re-review found no further actionable issue; that review was static.

Final current-source parity/security/native acceptance, real-source deployment
and explicit user cutover approval remain outstanding. ADR067 supersedes the
earlier public relay deployment requirement: retain the existing Cloudflare
Worker, D1, Firebase, origin and tariffs, and verify the C# PC integration.
None of this isolated acceptance changes production state, proxy, service,
phone pairing or startup.
