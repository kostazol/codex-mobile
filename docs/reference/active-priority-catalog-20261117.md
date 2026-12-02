# Active sessions in the initial catalog

The previous recent-activity correction preserved native phases only when the
stored Desktop phase was unknown. The recurrence exposed three remaining gaps:
priority was assembled before native discovery, Desktop acquisition ran after
the response, and a no-owner discovery reply retained the previous Desktop phase.
An old idle phase could therefore hide current native activity until selection.

A read-only installed-server probe confirmed the reported pair: the migration
session was running in the managed native server without a Desktop owner, while
the access-page session was running in Desktop and not loaded in that server.
The first HTTP catalog nevertheless returned the migration session as idle in
recent and only the Desktop session as priority. Two reads, separated beyond
the catalog cache, agreed. No chat was selected or sent a message. The temporary
diagnostic client was revoked and permanent pairing was preserved.

The catalog now reads bounded loaded native identities before recent pagination,
fetches only their metadata and acquires current Desktop observations before
replying. Running, waiting and queued rows are promoted into priority, including
native-active rows discovered in recent. Native child executions stay outside
the ordinary switcher. A missing Desktop owner invalidates prior authority in
both background discovery and selected owner reads. Native phases never become
stored Desktop snapshots.

Delayed absence replies cannot erase newer same-owner discovery or runtime
snapshots. Background owner discovery has four concurrent slots so catalog
acquisition cannot exhaust the IPC client's sixteen-request admission limit.

Discovery remains bounded and `activityCoverage: observed`: native loaded IDs
describe one process, not every independent executor on the PC. The server does
not scan transcripts or claim globally complete activity coverage. Metadata,
snapshot waits, source fences, the existing wire contract and response limits
remain bounded. The current APK already renders server priority and activity;
this correction requires no APK release.

The new native-promotion and cold-Desktop tests failed before the correction.
Both missing-owner cases also failed, retaining idle/running instead of unknown.
The final focused catalog/Desktop execution passed all 60 cases.
The normal impact run passed all 890 selected C# cases, selected native profiles,
isolated Live FCM and security. Raw regression and phase-only runtime evidence
is retained privately under `.local/recent-activity-20261117` and the linked test
receipts. Synthetic checks remain separate from the installed acceptance below.

## Installed acceptance

Source `dbd0f0461665e44d0a8d5ac15d039ad4282d111a` was installed as package
`bea185e8-1d83-4b0e-b517-d8c539334052` on production 8787, once without rollback.
Preparation established an independently owned VS Code extension executor and
preserved it. A later boundary waited for the specific unmatched native migration
turn to settle; it did not stop that turn. The guarded waiter finished normally.

The screenshot witnesses naturally changed activity during validation, so their
original failing baseline was retained separately. Installation acceptance used
the current native coordinator plus the original Desktop witness with its fresh
actual phase. The first authenticated loopback and public catalog requests
required native running in priority and Desktop idle in recent, or Desktop
running/waiting in priority. No pagination, second catalog request or selected
activity/history read could repair a failed first response. Both origins passed
during installation and again afterwards. Postcheck catalog reads took 61 ms
locally and 59 ms publicly; these are individual observations, not a benchmark.

Permanent pairing, diagnostic registrations, existing startup policy and exact
protected process identities were preserved. Both temporary API clients were
revoked. One captured native turn remained active with the same ID through the
switch; no interrupted turn was observed. Server delivery request
`73959d04-e91c-4bfd-ad29-35e12f6877a9` is ready. The compatibility verdict is
compatible for this current Desktop/native catalog read boundary. No new live
send or queue mutation was used. The physical phone itself was not inspected;
APK 0.11.49/code62 is unchanged. Receipt entry points are
`server-update/installed-readback.json`, `post-activation-readback.json`,
`execution-continuity.json` and `server-readback.json` under the private evidence
directory above.
